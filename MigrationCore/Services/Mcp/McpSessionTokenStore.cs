using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using MigrationCore.Models.Mcp;

namespace MigrationCore.Services.Mcp;

/// <summary>
/// MCP 会话描述与短期令牌存储：
/// 1. 仅写入当前登录用户专属目录并强制设置仅当前用户 SID 可访问的 NTFS ACL；
/// 2. 会话令牌使用 Windows DPAPI（DataProtectionScope.CurrentUser）加密，绝不明文落盘；
/// 3. 关闭 MCP 开关或主程序退出时立即销毁文件。
/// </summary>
public sealed class McpSessionTokenStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MoveFolder.Mcp.SessionToken.v1");

    private readonly string? _customSessionFilePath;

    public string SessionFilePath => string.IsNullOrWhiteSpace(_customSessionFilePath)
        ? GetDefaultSessionFilePath()
        : _customSessionFilePath;

    public McpSessionTokenStore(string? sessionFilePath = null)
    {
        _customSessionFilePath = string.IsNullOrWhiteSpace(sessionFilePath)
            ? null
            : sessionFilePath;
    }

    public static string GetDefaultSessionFilePath()
    {
#if MCP_BRIDGE_STANDALONE
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string newRoot = Path.Combine(localAppData, "ShiftSpace");
        string legacyRoot = Path.Combine(localAppData, "MoveWithSymlinkWPF");
        string baseDir = Directory.Exists(newRoot) || !Directory.Exists(legacyRoot) ? newRoot : legacyRoot;
#else
        string baseDir = MigrationRuntime.IsTestLab
            ? (Path.GetDirectoryName(MigrationRuntime.TransactionDirectory) ?? MigrationRuntime.TransactionDirectory)
            : AppStateDirectoryService.GetProductionStateRoot(allowMigration: false);
#endif
        return Path.Combine(baseDir, "mcp-session.dat");
    }

    public static string GetCurrentUserSid()
    {
        using WindowsIdentity id = WindowsIdentity.GetCurrent();
        return id.User?.Value ?? throw new InvalidOperationException("无法获取当前登录用户 SID。");
    }

    public static string GenerateSessionToken()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes);
    }

    public static string BuildUniquePipeName(string userSid)
    {
        byte[] sidHash = SHA256.HashData(Encoding.UTF8.GetBytes(userSid));
        string shortHash = Convert.ToHexString(sidHash[..6]).ToLowerInvariant();
        string suffix = Guid.NewGuid().ToString("N")[..8];
        return $"MoveFolder.Mcp.{shortHash}.{suffix}";
    }

    public static bool VerifyToken(string expectedToken, string? actualToken)
    {
        if (string.IsNullOrEmpty(expectedToken) || string.IsNullOrEmpty(actualToken))
        {
            return false;
        }

        byte[] a = Encoding.UTF8.GetBytes(expectedToken);
        byte[] b = Encoding.UTF8.GetBytes(actualToken);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    public McpSessionDescriptor WriteSession(string pipeName, string plainToken, string protocolVersion)
    {
        string userSid = GetCurrentUserSid();
        byte[] protectedBytes = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(plainToken),
            Entropy,
            DataProtectionScope.CurrentUser);

        var descriptor = new McpSessionDescriptor(
            PipeName: pipeName,
            ProcessId: Environment.ProcessId,
            ProtocolVersion: protocolVersion,
            ProtectedTokenBase64: Convert.ToBase64String(protectedBytes),
            UserSid: userSid,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            HostExecutablePath: Environment.ProcessPath);

        string? dir = Path.GetDirectoryName(SessionFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = SessionFilePath + ".tmp";
        string json = JsonSerializer.Serialize(descriptor, McpSessionJsonContext.Default.McpSessionDescriptor);
        File.WriteAllText(tempPath, json, Encoding.UTF8);
        ApplyCurrentUserOnlyAcl(tempPath);
        File.Move(tempPath, SessionFilePath, overwrite: true);
        ApplyCurrentUserOnlyAcl(SessionFilePath);
        return descriptor;
    }

    public bool TryReadSession(out McpSessionDescriptor? descriptor, out string? plainToken, out string? errorMessage)
    {
        descriptor = null;
        plainToken = null;
        errorMessage = null;

        if (!File.Exists(SessionFilePath))
        {
            errorMessage = "未检测到正在运行的清移空间助手 MCP 会话，请先打开主程序并在「AI 空间诊断中心 → 外部 MCP」中开启本地 MCP 服务。";
            return false;
        }

        try
        {
            string json = File.ReadAllText(SessionFilePath, Encoding.UTF8);
            McpSessionDescriptor? parsed = JsonSerializer.Deserialize(json, McpSessionJsonContext.Default.McpSessionDescriptor);
            if (parsed is null
                || string.IsNullOrWhiteSpace(parsed.PipeName)
                || string.IsNullOrWhiteSpace(parsed.ProtectedTokenBase64))
            {
                errorMessage = "MCP 会话文件格式无效，请在主程序中重新开关本地 MCP 服务。";
                return false;
            }

            string currentSid = GetCurrentUserSid();
            if (!string.Equals(parsed.UserSid, currentSid, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "当前外部 Agent 的登录用户 SID 与清移空间助手不一致（可能使用了替代管理员账户提权），已拒绝跨账户连接。";
                return false;
            }

            byte[] protectedBytes = Convert.FromBase64String(parsed.ProtectedTokenBase64);
            byte[] plainBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            plainToken = Encoding.UTF8.GetString(plainBytes);
            descriptor = parsed;
            return true;
        }
        catch (CryptographicException)
        {
            errorMessage = "无法使用当前用户 DPAPI 解密 MCP 会话令牌（登录账户不一致或会话已失效）。";
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = $"读取 MCP 会话描述失败：{ex.Message}";
            return false;
        }
    }

    public bool TryReadDescriptorMetadata(out McpSessionDescriptor? descriptor)
    {
        descriptor = null;
        if (!File.Exists(SessionFilePath))
        {
            return false;
        }

        try
        {
            string json = File.ReadAllText(SessionFilePath, Encoding.UTF8);
            descriptor = JsonSerializer.Deserialize(json, McpSessionJsonContext.Default.McpSessionDescriptor);
            return descriptor is not null
                && !string.IsNullOrWhiteSpace(descriptor.PipeName)
                && !string.IsNullOrWhiteSpace(descriptor.ProtectedTokenBase64);
        }
        catch
        {
            return false;
        }
    }

    public void DeleteSessionFile()
    {
        try
        {
            if (File.Exists(SessionFilePath))
            {
                File.Delete(SessionFilePath);
            }
        }
        catch
        {
        }
    }

    /// <summary>
    /// 仅当 mcp-session.dat 归属当前进程（且匹配指定管道名，若传入）或文件已损坏时才删除，
    /// 严禁误删另一个仍在运行的主程序实例的活跃会话文件。
    /// </summary>
    public bool DeleteSessionFileIfOwnedByCurrentProcess(string? expectedPipeName = null) =>
        DeleteSessionFileIfOwnedBy(Environment.ProcessId, expectedPipeName);

    public bool DeleteSessionFileIfOwnedBy(int ownerProcessId, string? expectedPipeName = null)
    {
        try
        {
            if (!File.Exists(SessionFilePath))
            {
                return false;
            }

            if (TryReadDescriptorMetadata(out McpSessionDescriptor? existing) && existing is not null)
            {
                if (existing.ProcessId != ownerProcessId)
                {
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(expectedPipeName)
                    && !string.Equals(existing.PipeName, expectedPipeName, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            File.Delete(SessionFilePath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void ApplyCurrentUserOnlyAcl(string filePath)
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            if (identity.User is null) return;

            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                identity.User,
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            new FileInfo(filePath).SetAccessControl(security);
        }
        catch
        {
            // 部分测试文件系统不支持 ACL 时不阻断，但 DPAPI CurrentUser 仍提供密码学隔离
        }
    }
}

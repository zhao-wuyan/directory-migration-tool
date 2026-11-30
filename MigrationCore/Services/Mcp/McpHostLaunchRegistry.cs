using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using MigrationCore.Models.Mcp;

namespace MigrationCore.Services.Mcp;

public sealed record McpHostLaunchCheckResult(
    bool CanLaunch,
    string? ExecutablePath,
    string ReasonCode,
    string Message);

public sealed record McpHostLaunchOutcome(
    bool Ok,
    string Status,
    bool AlreadyRunning,
    bool HostReady,
    string Message,
    string? ErrorCode = null);

/// <summary>
/// 主程序路径安全登记与受控 UAC 唤醒器（NativeAOT 零反射兼容）：
/// 1. 仅由主程序写入受当前用户 ACL 保护的 mcp-host.json；外部 MCP 严禁传入自定义可执行路径或任意参数；
/// 2. 唤醒前强校验 Enabled、AllowLaunchHost、当前用户 SID、非重解析点、合法 .exe 且排除 Shell/脚本宿主；
/// 3. 固定走 ShellExecute(runas) 触发 Windows UAC 人工确认，并内置 30 秒冷却防死循环骚扰弹窗。
/// </summary>
public sealed class McpHostLaunchRegistry
{
    public const int DefaultCooldownSeconds = 30;
    private const int ErrorCancelledWin32 = 1223;

    private static readonly HashSet<string> ForbiddenFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe",
        "powershell.exe",
        "pwsh.exe",
        "wscript.exe",
        "cscript.exe",
        "mshta.exe",
        "rundll32.exe",
        "regsvr32.exe",
        "conhost.exe",
        "dotnet.exe",
        "shiftspace.mcpbridge.exe"
    };

    private readonly string? _customRegistryPath;
    private readonly TimeSpan _cooldown;
    private readonly Func<string, McpHostLaunchTriggerResult>? _launcherOverride;
    private readonly object _cooldownLock = new();
    private DateTimeOffset _lastLaunchAttemptUtc = DateTimeOffset.MinValue;

    public readonly record struct McpHostLaunchTriggerResult(bool Started, bool CancelledByUser, string? ErrorMessage = null);

    public string RegistryFilePath => string.IsNullOrWhiteSpace(_customRegistryPath)
        ? GetDefaultRegistryFilePath()
        : _customRegistryPath;

    public McpHostLaunchRegistry(
        string? registryFilePath = null,
        TimeSpan? cooldown = null,
        Func<string, McpHostLaunchTriggerResult>? launcherOverride = null)
    {
        _customRegistryPath = string.IsNullOrWhiteSpace(registryFilePath) ? null : registryFilePath;
        _cooldown = cooldown ?? TimeSpan.FromSeconds(DefaultCooldownSeconds);
        _launcherOverride = launcherOverride;
    }

    public static string GetDefaultRegistryFilePath()
    {
        string sessionPath = McpSessionTokenStore.GetDefaultSessionFilePath();
        string baseDir = Path.GetDirectoryName(sessionPath) ?? AppContext.BaseDirectory;
        return Path.Combine(baseDir, "mcp-host.json");
    }

    public McpHostLaunchRegistration? WriteRegistration(
        bool enabled,
        bool allowLaunchHost,
        string? executablePathOverride = null)
    {
        string? exePath = string.IsNullOrWhiteSpace(executablePathOverride)
            ? Environment.ProcessPath
            : executablePathOverride.Trim();

        if (string.IsNullOrWhiteSpace(exePath))
        {
            return null;
        }

        string userSid = McpSessionTokenStore.GetCurrentUserSid();
        var reg = new McpHostLaunchRegistration(
            Enabled: enabled,
            AllowLaunchHost: allowLaunchHost,
            HostExecutablePath: exePath,
            UserSid: userSid,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        string? dir = Path.GetDirectoryName(RegistryFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = RegistryFilePath + ".tmp";
        string json = JsonSerializer.Serialize(reg, McpSessionJsonContext.Default.McpHostLaunchRegistration);
        File.WriteAllText(tempPath, json, Encoding.UTF8);
        ApplyCurrentUserOnlyAcl(tempPath);
        File.Move(tempPath, RegistryFilePath, overwrite: true);
        ApplyCurrentUserOnlyAcl(RegistryFilePath);
        return reg;
    }

    public McpHostLaunchCheckResult CheckLaunchEligibility()
    {
        if (!File.Exists(RegistryFilePath))
        {
            return new McpHostLaunchCheckResult(
                CanLaunch: false,
                ExecutablePath: null,
                ReasonCode: McpErrorCodes.AppUnavailable,
                Message: "尚未找到主程序 MCP 登记信息，请先手动打开一次清移空间助手并在「外部 MCP」中开启本地服务。");
        }

        McpHostLaunchRegistration? reg;
        try
        {
            string json = File.ReadAllText(RegistryFilePath, Encoding.UTF8);
            reg = JsonSerializer.Deserialize(json, McpSessionJsonContext.Default.McpHostLaunchRegistration);
        }
        catch (Exception ex)
        {
            return new McpHostLaunchCheckResult(
                CanLaunch: false,
                ExecutablePath: null,
                ReasonCode: McpErrorCodes.AppUnavailable,
                Message: $"读取主程序登记信息失败（{ex.Message}），请手动打开清移空间助手。");
        }

        if (reg is null || string.IsNullOrWhiteSpace(reg.HostExecutablePath))
        {
            return new McpHostLaunchCheckResult(
                CanLaunch: false,
                ExecutablePath: null,
                ReasonCode: McpErrorCodes.AppUnavailable,
                Message: "主程序登记信息不完整，请手动打开清移空间助手。");
        }

        string currentSid = McpSessionTokenStore.GetCurrentUserSid();
        if (!string.Equals(reg.UserSid, currentSid, StringComparison.OrdinalIgnoreCase))
        {
            return new McpHostLaunchCheckResult(
                CanLaunch: false,
                ExecutablePath: null,
                ReasonCode: McpErrorCodes.Unauthorized,
                Message: "当前外部 Agent 登录用户 SID 与已登记主程序不一致，已拒绝跨账户启动请求。");
        }

        if (!reg.Enabled)
        {
            return new McpHostLaunchCheckResult(
                CanLaunch: false,
                ExecutablePath: null,
                ReasonCode: McpErrorCodes.McpDisabled,
                Message: "本地 MCP 服务在主程序中处于关闭状态，请先手动打开清移空间助手并开启本地 MCP 服务。");
        }

        if (!reg.AllowLaunchHost)
        {
            return new McpHostLaunchCheckResult(
                CanLaunch: false,
                ExecutablePath: null,
                ReasonCode: McpErrorCodes.PermissionDenied,
                Message: "用户已关闭「允许外部 MCP 在未运行时请求启动主程序」开关，请手动打开清移空间助手。");
        }

        string path = reg.HostExecutablePath.Trim();
        if (!Path.IsPathRooted(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new McpHostLaunchCheckResult(
                CanLaunch: false,
                ExecutablePath: null,
                ReasonCode: McpErrorCodes.InvalidArgument,
                Message: "已登记的主程序路径格式无效，已安全拦截启动请求，请手动打开清移空间助手。");
        }

        string fileName = Path.GetFileName(path);
        if (string.IsNullOrWhiteSpace(fileName) || ForbiddenFileNames.Contains(fileName))
        {
            return new McpHostLaunchCheckResult(
                CanLaunch: false,
                ExecutablePath: null,
                ReasonCode: McpErrorCodes.PermissionDenied,
                Message: $"已登记的可执行文件「{fileName}」命中安全排除清单，已拦截启动请求。");
        }

        if (!File.Exists(path))
        {
            return new McpHostLaunchCheckResult(
                CanLaunch: false,
                ExecutablePath: null,
                ReasonCode: McpErrorCodes.NotFound,
                Message: "未找到上次登记的清移空间助手可执行文件（可能已移动或更换版本），请手动打开一次新版清移空间助手以更新登记路径。");
        }

        try
        {
            FileAttributes attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0 || (attrs & FileAttributes.Directory) != 0)
            {
                return new McpHostLaunchCheckResult(
                    CanLaunch: false,
                    ExecutablePath: null,
                    ReasonCode: McpErrorCodes.PermissionDenied,
                    Message: "已登记的主程序路径为符号链接或目录，已安全拦截启动请求。");
            }
        }
        catch (Exception ex)
        {
            return new McpHostLaunchCheckResult(
                CanLaunch: false,
                ExecutablePath: null,
                ReasonCode: McpErrorCodes.AppUnavailable,
                Message: $"校验主程序路径属性失败（{ex.Message}），请手动打开清移空间助手。");
        }

        return new McpHostLaunchCheckResult(
            CanLaunch: true,
            ExecutablePath: path,
            ReasonCode: "Ready",
            Message: "已通过安全校验，可请求启动已登记的清移空间助手（需用户通过 Windows UAC 确认）。");
    }

    public async Task<McpHostLaunchOutcome> LaunchAndWaitAsync(
        McpNamedPipeClient pipeClient,
        int waitSeconds = 15,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pipeClient);

        // 1. 若主程序已在运行且 MCP 管道健康，直接返回，不弹 UAC
        McpIpcResponse probe = await pipeClient.InvokeRawAsync("get_capabilities", null, ct).ConfigureAwait(false);
        if (probe.Ok)
        {
            return new McpHostLaunchOutcome(
                Ok: true,
                Status: "already_running",
                AlreadyRunning: true,
                HostReady: true,
                Message: "清移空间助手已在运行且本地 MCP 服务已就绪，可直接继续调用 shiftspace_init 或其他只读工具。");
        }

        if (string.Equals(probe.ErrorCode, McpErrorCodes.McpDisabled, StringComparison.Ordinal))
        {
            return new McpHostLaunchOutcome(
                Ok: false,
                Status: "mcp_disabled",
                AlreadyRunning: true,
                HostReady: false,
                Message: probe.ErrorMessage ?? "清移空间助手正在运行，但本地 MCP 服务已关闭。",
                ErrorCode: McpErrorCodes.McpDisabled);
        }

        // 2. 校验权限、用户 SID 与已登记主程序路径
        McpHostLaunchCheckResult check = CheckLaunchEligibility();
        if (!check.CanLaunch || string.IsNullOrWhiteSpace(check.ExecutablePath))
        {
            return new McpHostLaunchOutcome(
                Ok: false,
                Status: "not_allowed",
                AlreadyRunning: false,
                HostReady: false,
                Message: check.Message,
                ErrorCode: check.ReasonCode);
        }

        // 3. 30 秒冷却保护，防止外部 Agent 反复触发 UAC 弹窗骚扰用户
        DateTimeOffset now = DateTimeOffset.UtcNow;
        lock (_cooldownLock)
        {
            TimeSpan elapsed = now - _lastLaunchAttemptUtc;
            if (elapsed < _cooldown)
            {
                int remain = Math.Max(1, (int)Math.Ceiling((_cooldown - elapsed).TotalSeconds));
                return new McpHostLaunchOutcome(
                    Ok: false,
                    Status: "cooldown",
                    AlreadyRunning: false,
                    HostReady: false,
                    Message: $"距上次请求启动主程序不足 {(int)_cooldown.TotalSeconds} 秒（还需等待约 {remain} 秒），为避免重复弹出 Windows UAC 窗口已暂缓；若桌面已有 UAC 确认框请先点击「是」。",
                    ErrorCode: McpErrorCodes.Busy);
            }
            _lastLaunchAttemptUtc = now;
        }

        // 4. 发起受控 UAC 启动（不透传任何外部参数）
        McpHostLaunchTriggerResult triggered = _launcherOverride is not null
            ? _launcherOverride(check.ExecutablePath)
            : TriggerElevatedShellLaunch(check.ExecutablePath);

        if (triggered.CancelledByUser)
        {
            return new McpHostLaunchOutcome(
                Ok: false,
                Status: "uac_cancelled",
                AlreadyRunning: false,
                HostReady: false,
                Message: "用户在 Windows UAC 确认框中取消了启动清移空间助手；请告知用户，切勿绕过本工具执行本地命令。",
                ErrorCode: McpErrorCodes.PermissionDenied);
        }

        if (!triggered.Started)
        {
            return new McpHostLaunchOutcome(
                Ok: false,
                Status: "launch_failed",
                AlreadyRunning: false,
                HostReady: false,
                Message: triggered.ErrorMessage ?? "发起启动清移空间助手失败，请手动打开主程序。",
                ErrorCode: McpErrorCodes.AppUnavailable);
        }

        // 5. 轮询等待主程序完成启动并建立 Named Pipe 会话
        int clampedWait = Math.Clamp(waitSeconds, 3, 30);
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(clampedWait);
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(500, ct).ConfigureAwait(false);

            McpIpcResponse ready = await pipeClient.InvokeRawAsync("get_capabilities", null, ct).ConfigureAwait(false);
            if (ready.Ok)
            {
                return new McpHostLaunchOutcome(
                    Ok: true,
                    Status: "launched_and_ready",
                    AlreadyRunning: false,
                    HostReady: true,
                    Message: "清移空间助手已启动且本地 MCP 服务已就绪，请立即调用 shiftspace_init 获取本机磁盘态势与分析准则。");
            }
        }

        return new McpHostLaunchOutcome(
            Ok: true,
            Status: "launched_waiting_host",
            AlreadyRunning: false,
            HostReady: false,
            Message: $"已发起启动清移空间助手，但在 {clampedWait} 秒内尚未检测到本地 MCP 就绪（若桌面上仍有 Windows UAC 确认框请点击「是」，或稍候 2~3 秒后重试 shiftspace_init）。");
    }

    private static McpHostLaunchTriggerResult TriggerElevatedShellLaunch(string exePath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty
            };

            using Process? proc = Process.Start(psi);
            return new McpHostLaunchTriggerResult(Started: true, CancelledByUser: false);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelledWin32)
        {
            return new McpHostLaunchTriggerResult(Started: false, CancelledByUser: true, ErrorMessage: ex.Message);
        }
        catch (Exception ex)
        {
            return new McpHostLaunchTriggerResult(Started: false, CancelledByUser: false, ErrorMessage: $"启动主程序失败：{ex.Message}");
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
        }
    }
}

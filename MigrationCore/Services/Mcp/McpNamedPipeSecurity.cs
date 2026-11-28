using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace MigrationCore.Services.Mcp;

/// <summary>
/// 构造满足跨完整性通信（High Integrity WPF ← Medium Integrity Bridge）安全边界的受限 Named Pipe：
/// 1. DACL 仅允许当前登录用户 SID 完全访问，严禁 Everyone / Users / Authenticated Users；
/// 2. SACL 显式写入 S:(ML;;NW;;;ME)（Medium Integrity Mandatory Label），允许同用户普通权限 Bridge 连接，拦截 Low/AppContainer；
/// 3. 启用 PIPE_REJECT_REMOTE_CLIENTS 彻底禁止跨机 SMB 命名管道访问；
/// 4. 首个实例启用 FILE_FLAG_FIRST_PIPE_INSTANCE 防止同路径管道抢注。
/// </summary>
public static class McpNamedPipeSecurity
{
    private const uint PIPE_ACCESS_DUPLEX = 0x00000003;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const uint FILE_FLAG_FIRST_PIPE_INSTANCE = 0x00080000;

    private const uint PIPE_TYPE_BYTE = 0x00000000;
    private const uint PIPE_READMODE_BYTE = 0x00000000;
    private const uint PIPE_WAIT = 0x00000000;
    private const uint PIPE_REJECT_REMOTE_CLIENTS = 0x00000008;

    private const uint SDDL_REVISION_1 = 1;
    private const uint PIPE_UNLIMITED_INSTANCES = 255;

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bInheritHandle;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSDRevision,
        out IntPtr securityDescriptor,
        out uint securityDescriptorSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafePipeHandle CreateNamedPipeW(
        string lpName,
        uint dwOpenMode,
        uint dwPipeMode,
        uint nMaxInstances,
        uint nOutBufferSize,
        uint nInBufferSize,
        uint nDefaultTimeOut,
        ref SECURITY_ATTRIBUTES lpSecurityAttributes);

    public static string BuildRestrictedSddl(string currentUserSid)
    {
        if (string.IsNullOrWhiteSpace(currentUserSid) || !currentUserSid.StartsWith("S-1-", StringComparison.Ordinal))
        {
            throw new ArgumentException("无效的 Windows 用户 SID。", nameof(currentUserSid));
        }

        // DACL: 仅允许当前登录用户 SID（Protected D:P 阻断继承）
        // SACL: 显式写入 Medium Integrity Mandatory Label (NW = No Write Up)，允许同用户普通权限 Bridge 连接
        return $"D:P(A;;GA;;;{currentUserSid})S:(ML;;NW;;;ME)";
    }

    public static NamedPipeServerStream CreateRestrictedServerStream(
        string pipeName,
        string currentUserSid,
        bool isFirstInstance,
        int maxInstances = 8,
        int bufferSize = 65536)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            throw new ArgumentException("管道名称不能为空。", nameof(pipeName));
        }

        string sddl = BuildRestrictedSddl(currentUserSid);
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SDDL_REVISION_1, out IntPtr sdPtr, out _))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"构造 MCP Named Pipe 安全描述符失败（SDDL={sddl}）。");
        }

        try
        {
            var sa = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                lpSecurityDescriptor = sdPtr,
                bInheritHandle = false
            };

            uint openMode = PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED;
            if (isFirstInstance)
            {
                openMode |= FILE_FLAG_FIRST_PIPE_INSTANCE;
            }

            uint pipeMode = PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS;
            uint instances = maxInstances <= 0 ? PIPE_UNLIMITED_INSTANCES : (uint)Math.Clamp(maxInstances, 1, 254);

            SafePipeHandle handle = CreateNamedPipeW(
                @"\\.\pipe\" + pipeName,
                openMode,
                pipeMode,
                instances,
                (uint)bufferSize,
                (uint)bufferSize,
                0,
                ref sa);

            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(err, $"创建受限 MCP Named Pipe 失败（Pipe={pipeName}, Error={err}）。");
            }

            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
        finally
        {
            if (sdPtr != IntPtr.Zero)
            {
                LocalFree(sdPtr);
            }
        }
    }

    /// <summary>
    /// 纵深防御：连接建立后在服务端核验对端客户端令牌 User SID 与当前登录用户完全一致。
    /// </summary>
    public static bool VerifyConnectedClientSid(NamedPipeServerStream serverStream, string expectedUserSid, out string? actualSid)
    {
        string? capturedSid = null;
        try
        {
            serverStream.RunAsClient(() =>
            {
                using WindowsIdentity clientId = WindowsIdentity.GetCurrent();
                capturedSid = clientId.User?.Value;
            });
        }
        catch
        {
            actualSid = null;
            return false;
        }

        actualSid = capturedSid;
        return !string.IsNullOrWhiteSpace(capturedSid)
            && string.Equals(capturedSid, expectedUserSid, StringComparison.OrdinalIgnoreCase);
    }
}

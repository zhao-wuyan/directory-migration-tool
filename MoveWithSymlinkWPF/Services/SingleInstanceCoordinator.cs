using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using MigrationCore.Services;
using MoveWithSymlinkWPF.Views;

namespace MoveWithSymlinkWPF.Services;

/// <summary>
/// 纯内核命名 Mutex 单实例协调器（不扫描系统进程、零误判）：
/// 1. 同一 Windows 用户会话下所有新版主程序（完整版 / Lite / 调试版 / 改名 exe）共用 Local\ShiftSpace.App.SingleInstance.v1；
/// 2. 抢锁成功即直接启动并写入 active-instance.json（含 PID + StartTimeUtc 防 PID 复用）；
/// 3. 抢锁失败则读取活跃实例信息并弹窗询问是否关闭旧程序：保留则激活旧窗口并退出，关闭则先发送 WM_CLOSE 优雅退出，超时未退再二次确认强制结束；
/// 4. 若前一个实例异常崩溃，Windows 内核会自动触发 AbandonedMutexException，允许新实例直接接管而不卡死。
/// </summary>
public sealed class SingleInstanceCoordinator : IDisposable
{
    public const string DefaultMutexName = @"Local\ShiftSpace.App.SingleInstance.v1";

    private const int SwRestore = 9;
    private const uint WmClose = 0x0010;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _mutexName;
    private readonly string _metadataFilePath;
    private Mutex? _mutex;
    private bool _ownsMutex;
    private int _registeredPid;
    private bool _disposed;

    public sealed record RunningInstanceInfo(
        int Pid,
        string ProcessName,
        string VersionDisplay,
        string? ExecutablePath,
        nint MainWindowHandle);

    internal sealed class ActiveInstanceRecord
    {
        public int Pid { get; set; }
        public DateTimeOffset StartTimeUtc { get; set; }
        public string Version { get; set; } = string.Empty;
        public string Edition { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
    }

    public SingleInstanceCoordinator(string? mutexName = null, string? metadataFilePath = null)
    {
        _mutexName = string.IsNullOrWhiteSpace(mutexName) ? DefaultMutexName : mutexName;
        _metadataFilePath = string.IsNullOrWhiteSpace(metadataFilePath)
            ? GetDefaultMetadataFilePath()
            : metadataFilePath;
    }

    public static string GetDefaultMetadataFilePath()
    {
        return Path.Combine(
            AppStateDirectoryService.GetProductionStateRoot(),
            "State",
            "active-instance.json");
    }

    /// <summary>
    /// 尝试以单实例模式完成启动准入；若已有同代实例持有命名互斥锁，则弹窗由用户决定是否关闭旧程序。
    /// </summary>
    public bool AcquireOrPromptCloseExisting(string currentVersionText, string currentEditionDisplay)
    {
        if (TryAcquireMutexImmediate())
        {
            WriteActiveInstanceRecord(currentVersionText, currentEditionDisplay);
            return true;
        }

        RunningInstanceInfo? existing = TryResolveRecordedActiveInstance();
        string prompt = existing is not null
            ? $"检测到已有「清移空间助手」正在运行：\n{FormatInstanceBullet(existing)}\n\n当前准备启动：{currentVersionText}（{currentEditionDisplay}）\n\n是否关闭旧程序并启动当前版本？（将先请求旧程序正常退出，避免中断正在进行的迁移或清理任务。）"
            : $"检测到另一个「清移空间助手」实例正在运行或启动中。\n\n当前准备启动：{currentVersionText}（{currentEditionDisplay}）\n\n是否等待/关闭旧程序并启动当前版本？";

        MessageResult choice = MessageWindow.Show(
            prompt,
            title: "程序已在运行",
            type: MessageType.Question,
            buttons: MessageButtons.YesNo,
            defaultResult: MessageResult.No,
            yesText: "关闭旧程序并启动",
            noText: "保留旧程序");

        if (choice != MessageResult.Yes)
        {
            if (existing is not null)
            {
                TryActivateExistingWindow(existing);
            }

            return false;
        }

        if (existing is null)
        {
            // 若旧实例仍在极早期启动尚未写出 active-instance.json，短暂重试读取与抢锁
            if (TryAcquireMutexWithWait(TimeSpan.FromSeconds(2)))
            {
                WriteActiveInstanceRecord(currentVersionText, currentEditionDisplay);
                return true;
            }

            existing = TryResolveRecordedActiveInstance();
            if (existing is null)
            {
                MessageWindow.Show(
                    "未能定位旧程序进程信息，请手动关闭已运行的「清移空间助手」窗口后再试。",
                    title: "启动已取消",
                    type: MessageType.Warning,
                    buttons: MessageButtons.OK);
                return false;
            }
        }

        // 1. 先发送优雅关闭请求（WM_CLOSE），让旧程序走 MainWindow.Closing 安全退出/取消流程
        RequestGracefulClose(existing);
        bool acquired = WaitForExitAndMutex(existing.Pid, TimeSpan.FromSeconds(5));

        // 2. 若旧程序 5 秒内未退出（可能正在执行迁移/清理或有未关闭的弹窗），二次确认是否强制结束
        if (!acquired && IsProcessAlive(existing.Pid))
        {
            TryActivateExistingWindow(existing);

            MessageResult forceChoice = MessageWindow.Show(
                "旧程序在 5 秒内未能自动关闭，可能正有迁移、还原或垃圾清理任务执行中，或存在未关闭的确认弹窗。\n\n强制结束可能导致未完成操作中断，是否仍要强制结束旧程序并启动当前版本？",
                title: "旧程序未能自动关闭",
                type: MessageType.Warning,
                buttons: MessageButtons.YesNo,
                defaultResult: MessageResult.No,
                yesText: "强制结束旧程序",
                noText: "取消启动");

            if (forceChoice != MessageResult.Yes)
            {
                return false;
            }

            string? killError = ForceKillProcess(existing.Pid);
            acquired = WaitForExitAndMutex(existing.Pid, TimeSpan.FromSeconds(3));

            if (!acquired && IsProcessAlive(existing.Pid))
            {
                string reason = string.IsNullOrWhiteSpace(killError) ? string.Empty : $"\n\n系统返回：{killError}";
                MessageWindow.Show(
                    $"无法结束旧进程（可能旧进程以管理员权限运行，而当前启动实例权限不足）：\n{FormatInstanceBullet(existing)}{reason}\n\n请在任务管理器中结束该进程，或以管理员身份启动后再试。",
                    title: "无法关闭旧程序",
                    type: MessageType.Error,
                    buttons: MessageButtons.OK);
                return false;
            }
        }

        if (!_ownsMutex && !TryAcquireMutexWithWait(TimeSpan.FromSeconds(2)))
        {
            MessageWindow.Show(
                "未能接管单实例锁，旧程序可能仍在退出清理中，请稍候片刻后重试。",
                title: "启动已取消",
                type: MessageType.Warning,
                buttons: MessageButtons.OK);
            return false;
        }

        WriteActiveInstanceRecord(currentVersionText, currentEditionDisplay);
        return true;
    }

    internal bool TryAcquireMutexImmediate()
    {
        if (_ownsMutex)
        {
            return true;
        }

        _mutex ??= new Mutex(initiallyOwned: false, name: _mutexName);
        try
        {
            _ownsMutex = _mutex.WaitOne(0, exitContext: false);
            return _ownsMutex;
        }
        catch (AbandonedMutexException)
        {
            // 前一个实例异常崩溃未正常释放 Mutex，当前进程合法接管
            _ownsMutex = true;
            return true;
        }
    }

    internal bool TryAcquireMutexWithWait(TimeSpan timeout)
    {
        if (_ownsMutex)
        {
            return true;
        }

        _mutex ??= new Mutex(initiallyOwned: false, name: _mutexName);
        try
        {
            _ownsMutex = _mutex.WaitOne(timeout, exitContext: false);
            return _ownsMutex;
        }
        catch (AbandonedMutexException)
        {
            _ownsMutex = true;
            return true;
        }
    }

    internal RunningInstanceInfo? TryResolveRecordedActiveInstance()
    {
        ActiveInstanceRecord? record = TryReadActiveInstanceRecord();
        if (record is null || record.Pid <= 0 || record.Pid == Environment.ProcessId)
        {
            return null;
        }

        try
        {
            using Process proc = Process.GetProcessById(record.Pid);
            if (proc.HasExited)
            {
                return null;
            }

            // 校验启动时间防止操作系统复用同一 PID
            try
            {
                DateTimeOffset actualStartUtc = proc.StartTime.ToUniversalTime();
                if (Math.Abs((actualStartUtc - record.StartTimeUtc).TotalSeconds) > 5)
                {
                    return null;
                }
            }
            catch
            {
                // 权限不足无法读取 StartTime 时，至少保留记录中的版本与进程名
            }

            string versionDisplay = !string.IsNullOrWhiteSpace(record.Version)
                ? (string.IsNullOrWhiteSpace(record.Edition) ? record.Version : $"{record.Version}（{record.Edition}）")
                : "运行中实例";

            return new RunningInstanceInfo(
                record.Pid,
                proc.ProcessName,
                versionDisplay,
                string.IsNullOrWhiteSpace(record.ExecutablePath) ? null : record.ExecutablePath,
                SafeGetMainWindowHandle(proc));
        }
        catch
        {
            return null;
        }
    }

    private static void RequestGracefulClose(RunningInstanceInfo info)
    {
        try
        {
            using Process proc = Process.GetProcessById(info.Pid);
            if (proc.HasExited)
            {
                return;
            }

            nint hwnd = SafeGetMainWindowHandle(proc);
            if (hwnd == nint.Zero)
            {
                hwnd = info.MainWindowHandle;
            }

            bool sent = false;
            try
            {
                sent = proc.CloseMainWindow();
            }
            catch
            {
            }

            if (!sent && hwnd != nint.Zero)
            {
                PostMessage(hwnd, WmClose, nint.Zero, nint.Zero);
            }
        }
        catch
        {
        }
    }

    private bool WaitForExitAndMutex(int pid, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (TryAcquireMutexImmediate())
            {
                return true;
            }

            if (!IsProcessAlive(pid) && TryAcquireMutexWithWait(TimeSpan.FromMilliseconds(200)))
            {
                return true;
            }

            Thread.Sleep(100);
        }

        return TryAcquireMutexImmediate();
    }

    private static string? ForceKillProcess(int pid)
    {
        try
        {
            using Process proc = Process.GetProcessById(pid);
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: false);
            }

            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static void TryActivateExistingWindow(RunningInstanceInfo info)
    {
        try
        {
            nint hwnd = info.MainWindowHandle;
            if (hwnd == nint.Zero)
            {
                using Process proc = Process.GetProcessById(info.Pid);
                hwnd = SafeGetMainWindowHandle(proc);
            }

            if (hwnd != nint.Zero)
            {
                if (IsIconic(hwnd))
                {
                    ShowWindow(hwnd, SwRestore);
                }

                SetForegroundWindow(hwnd);
            }
        }
        catch
        {
        }
    }

    internal void WriteActiveInstanceRecord(string versionText, string editionDisplay)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_metadataFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            DateTimeOffset startTimeUtc;
            using (Process self = Process.GetCurrentProcess())
            {
                startTimeUtc = self.StartTime.ToUniversalTime();
            }

            _registeredPid = Environment.ProcessId;
            var record = new ActiveInstanceRecord
            {
                Pid = _registeredPid,
                StartTimeUtc = startTimeUtc,
                Version = versionText,
                Edition = editionDisplay,
                ExecutablePath = Environment.ProcessPath ?? string.Empty
            };

            string tempPath = $"{_metadataFilePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(record, JsonOptions));
            File.Move(tempPath, _metadataFilePath, overwrite: true);
        }
        catch
        {
            // 元数据写入失败不影响单实例锁本身生效
        }
    }

    internal ActiveInstanceRecord? TryReadActiveInstanceRecord()
    {
        try
        {
            if (!File.Exists(_metadataFilePath))
            {
                return null;
            }

            string json = File.ReadAllText(_metadataFilePath);
            return JsonSerializer.Deserialize<ActiveInstanceRecord>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private void TryClearOwnActiveInstanceRecord()
    {
        if (_registeredPid <= 0)
        {
            return;
        }

        try
        {
            ActiveInstanceRecord? current = TryReadActiveInstanceRecord();
            if (current is not null && current.Pid == _registeredPid && File.Exists(_metadataFilePath))
            {
                File.Delete(_metadataFilePath);
            }
        }
        catch
        {
        }
    }

    private void ReleaseMutexIfOwned()
    {
        if (_ownsMutex && _mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
            }
            finally
            {
                _ownsMutex = false;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        TryClearOwnActiveInstanceRecord();
        ReleaseMutexIfOwned();
        _mutex?.Dispose();
        _mutex = null;
    }

    private static string FormatInstanceBullet(RunningInstanceInfo info)
    {
        string exeLabel = !string.IsNullOrWhiteSpace(info.ExecutablePath)
            ? Path.GetFileName(info.ExecutablePath)
            : (!string.IsNullOrWhiteSpace(info.ProcessName) ? $"{info.ProcessName}.exe" : string.Empty);
        string filePart = !string.IsNullOrWhiteSpace(exeLabel) ? $" · {exeLabel}" : string.Empty;
        return $"• {info.VersionDisplay}（PID {info.Pid}{filePart}）";
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using Process proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static nint SafeGetMainWindowHandle(Process proc)
    {
        try
        {
            return proc.MainWindowHandle;
        }
        catch
        {
            return nint.Zero;
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);
}

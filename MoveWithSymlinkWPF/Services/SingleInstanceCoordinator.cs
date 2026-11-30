using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using MigrationCore.Services;
using MoveWithSymlinkWPF.Views;

namespace MoveWithSymlinkWPF.Services;

/// <summary>
/// 纯内核命名 Mutex 单实例协调器（不扫描系统进程、零误判）：
/// 1. 同一 Windows 会话下所有新版主程序（完整版 / Lite / 调试版 / 改名 exe）共用 Local\ShiftSpace.App.SingleInstance.v1；
/// 2. 元数据与互斥锁同为会话级：active-instance.s&lt;会话 ID&gt;.json 只描述本会话实例，不同会话各持一把锁、各写自己的记录，互不覆盖、互不误判；
/// 3. 抢锁成功即直接启动并写入记录（PID + StartTimeUtc + SessionId，用于识别 PID 复用）；
/// 4. 抢锁失败则读取活跃实例信息并弹窗询问是否关闭旧程序：保留则激活旧窗口并退出，关闭则先发送 WM_CLOSE 优雅退出，超时未退再二次确认强制结束；
/// 5. 发送 WM_CLOSE / 结束进程前一律用「PID + 启动时间」重新校验身份，PID 已被复用或启动时间不可读时拒绝操作（fail closed），绝不误关误杀其他程序；
/// 6. 若前一个实例异常崩溃，Windows 内核会自动触发 AbandonedMutexException，允许新实例直接接管而不卡死。
/// </summary>
public sealed class SingleInstanceCoordinator : IDisposable
{
    public const string DefaultMutexName = @"Local\ShiftSpace.App.SingleInstance.v1";

    private const int SwRestore = 9;
    private const uint WmClose = 0x0010;
    private const string MetadataFileNamePrefix = "active-instance";

    // OpenProcess 对不存在的 PID 返回 ERROR_INVALID_PARAMETER；其余失败（如拒绝访问）视为身份不可验证
    private const int ErrorInvalidParameter = 87;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ProcessTerminate = 0x0001;
    private const uint Synchronize = 0x00100000;
    private const uint WaitObject0 = 0x00000000;
    private const uint ProcessIdentityAccess = ProcessQueryLimitedInformation | Synchronize;
    private const uint ProcessActionAccess = ProcessIdentityAccess | ProcessTerminate;

    /// <summary>
    /// 发送 WM_CLOSE 后等待旧实例退出的时长。旧实例关闭前最多会等待正在执行的任务停止 20 秒
    /// （MainWindow.BusyOperationStopTimeout），这里留出余量，确保合法的优雅关闭不会在中途被强制结束提示打断。
    /// </summary>
    private static readonly TimeSpan GracefulCloseWait = TimeSpan.FromSeconds(25);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly int CurrentSessionId = ResolveCurrentSessionId();

    private readonly string _mutexName;
    private readonly string _metadataFilePath;
    private Mutex? _mutex;
    private bool _ownsMutex;
    private int _registeredPid;
    private bool _disposed;

    /// <summary>
    /// 已解析出的活跃实例。VerifiedStartTimeUtc 为重新校验身份用的 UTC 进程创建时间；
    /// 为 null 表示身份不可验证（权限不足或记录缺少创建时间），此时禁止对其执行关闭/结束操作。
    /// </summary>
    public sealed record RunningInstanceInfo(
        int Pid,
        string ProcessName,
        string VersionDisplay,
        string? ExecutablePath,
        DateTimeOffset? VerifiedStartTimeUtc)
    {
        public bool IsIdentityVerified => VerifiedStartTimeUtc is not null;
    }

    internal sealed class ActiveInstanceRecord
    {
        public int Pid { get; set; }
        public DateTimeOffset StartTimeUtc { get; set; }
        public int SessionId { get; set; }
        public string Version { get; set; } = string.Empty;
        public string Edition { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
    }

    /// <summary>进程身份校验结果（PID + 启动时间）。</summary>
    internal enum ProcessIdentityState
    {
        /// <summary>进程已退出或 PID 不存在。</summary>
        NotRunning,

        /// <summary>PID 与创建时间均与记录一致，且进程属于当前 Windows 会话。</summary>
        Verified,

        /// <summary>PID 相同但启动时间不一致，说明 PID 已被系统复用。</summary>
        Mismatch,

        /// <summary>无法读取启动时间（权限不足或记录缺少启动时间），无法证明身份。</summary>
        Unverifiable
    }

    /// <summary>对旧实例执行关闭/结束动作的结果。</summary>
    internal enum ProcessActionOutcome
    {
        /// <summary>已成功发送 WM_CLOSE 或已结束进程。</summary>
        Completed,

        /// <summary>进程已退出，无需操作。</summary>
        AlreadyExited,

        /// <summary>PID 已被复用，拒绝操作。</summary>
        IdentityMismatch,

        /// <summary>身份不可验证，拒绝操作（fail closed）。</summary>
        IdentityUnverifiable,

        /// <summary>系统调用失败，错误信息由 error 返回。</summary>
        Failed
    }

    public SingleInstanceCoordinator(string? mutexName = null, string? metadataFilePath = null)
    {
        _mutexName = string.IsNullOrWhiteSpace(mutexName) ? DefaultMutexName : mutexName;
        _metadataFilePath = string.IsNullOrWhiteSpace(metadataFilePath)
            ? GetDefaultMetadataFilePath()
            : metadataFilePath;
    }

    /// <summary>
    /// 会话级元数据文件路径：Local 互斥锁只在当前 Windows 会话内生效，
    /// 因此活跃实例记录也按会话隔离，避免同一用户的其他会话（例如 RDP 与控制台同时登录）互相覆盖或误判。
    /// </summary>
    public static string GetDefaultMetadataFilePath()
    {
        // 启动流程已先调用 AppStateDirectoryService.EnsureProductionInitialized()，
        // 这里只做只读路径解析（allowMigration: false），避免构造协调器本身触发目录迁移。
        return Path.Combine(
            AppStateDirectoryService.GetProductionStateRoot(allowMigration: false),
            "State",
            $"{MetadataFileNamePrefix}.s{CurrentSessionId}.json");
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
            // 若旧实例仍在极早期启动尚未写出 active-instance 记录，短暂重试读取与抢锁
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

        // 1. 先发送优雅关闭请求（WM_CLOSE），让旧程序走 MainWindow.Closing 安全退出/取消流程；
        //    发送前用 PID + UTC 创建时间在固定句柄上重新校验身份，PID 已被复用或身份不可读时拒绝发送。
        ProcessActionOutcome closeOutcome = RequestGracefulClose(existing, out _);
        if (closeOutcome is ProcessActionOutcome.IdentityMismatch or ProcessActionOutcome.IdentityUnverifiable)
        {
            return HandleUnverifiableExistingInstance(existing, currentVersionText, currentEditionDisplay);
        }

        bool acquired = WaitForExitAndMutex(existing.Pid, GracefulCloseWait);

        // 2. 若旧程序未能退出（可能正在执行迁移/清理或有未关闭的弹窗），二次确认是否强制结束
        if (!acquired)
        {
            ProcessIdentityState identity = ProbeProcessIdentity(existing);
            if (identity is ProcessIdentityState.Mismatch or ProcessIdentityState.Unverifiable)
            {
                // 等待期间旧进程已退出且 PID 被复用，或身份已不可读：绝不对当前 PID 执行强制结束
                return HandleUnverifiableExistingInstance(existing, currentVersionText, currentEditionDisplay);
            }

            if (identity == ProcessIdentityState.Verified)
            {
                TryActivateExistingWindow(existing);

                MessageResult forceChoice = MessageWindow.Show(
                    $"旧程序在 {GracefulCloseWait.TotalSeconds:0} 秒内未能自动关闭，可能正有迁移、还原或垃圾清理任务执行中，或存在未关闭的确认弹窗。\n\n强制结束可能导致未完成操作中断，是否仍要强制结束旧程序并启动当前版本？",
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

                ProcessActionOutcome killOutcome = ForceKillProcess(existing, out string? killError);
                if (killOutcome is ProcessActionOutcome.IdentityMismatch or ProcessActionOutcome.IdentityUnverifiable)
                {
                    return HandleUnverifiableExistingInstance(existing, currentVersionText, currentEditionDisplay);
                }

                acquired = WaitForExitAndMutex(existing.Pid, TimeSpan.FromSeconds(3));

                if (!acquired)
                {
                    ProcessIdentityState afterKill = ProbeProcessIdentity(existing);
                    if (afterKill is ProcessIdentityState.Mismatch or ProcessIdentityState.Unverifiable)
                    {
                        return HandleUnverifiableExistingInstance(existing, currentVersionText, currentEditionDisplay);
                    }

                    if (afterKill == ProcessIdentityState.Verified)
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

    /// <summary>
    /// 身份不可验证时的统一收口（fail closed）：不发送 WM_CLOSE、不结束进程，
    /// 仅在旧实例确实已退出时直接接管单实例锁，否则提示用户手动处理。
    /// </summary>
    private bool HandleUnverifiableExistingInstance(
        RunningInstanceInfo existing,
        string currentVersionText,
        string currentEditionDisplay)
    {
        if (TryAcquireMutexWithWait(TimeSpan.FromSeconds(2)))
        {
            WriteActiveInstanceRecord(currentVersionText, currentEditionDisplay);
            return true;
        }

        MessageWindow.Show(
            $"检测到的旧程序进程身份无法验证（PID {existing.Pid} 可能已被系统复用、不属于当前 Windows 会话，或权限不足无法读取其创建时间）。\n\n为避免误关其他程序，已取消自动关闭。请在任务管理器中确认并手动结束「清移空间助手」后重试。",
            title: "无法验证旧程序身份",
            type: MessageType.Warning,
            buttons: MessageButtons.OK);
        return false;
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

        // 校验启动时间防止操作系统复用同一 PID；读不到创建时间时保留条目用于提示，
        // 但 VerifiedStartTimeUtc 为 null，后续关闭/结束操作会因身份不可验证而被拒绝（fail closed）。
        DateTimeOffset? verifiedStartUtc = null;
        if (record.StartTimeUtc != default)
        {
            ProcessIdentityState state = TryOpenPinnedProcess(
                record.Pid, record.StartTimeUtc, ProcessIdentityAccess, out PinnedProcess? pinned);
            try
            {
                if (state is ProcessIdentityState.NotRunning or ProcessIdentityState.Mismatch)
                {
                    return null;
                }

                if (state == ProcessIdentityState.Verified)
                {
                    verifiedStartUtc = pinned!.CreationTimeUtc;
                }
                else if (!IsProcessPresentInCurrentSession(record.Pid))
                {
                    // 权限不足无法读取创建时间：只有确认进程确实存在且属于当前会话时才保留提示
                    return null;
                }
            }
            finally
            {
                pinned?.Dispose();
            }
        }
        else if (!IsProcessPresentInCurrentSession(record.Pid))
        {
            // 记录缺少启动时间：仍要求进程存在且属于当前会话，身份保持不可验证
            return null;
        }

        string processName;
        try
        {
            using Process proc = Process.GetProcessById(record.Pid);
            processName = proc.ProcessName;
        }
        catch
        {
            return null;
        }

        string versionDisplay = !string.IsNullOrWhiteSpace(record.Version)
            ? (string.IsNullOrWhiteSpace(record.Edition) ? record.Version : $"{record.Version}（{record.Edition}）")
            : "运行中实例";

        return new RunningInstanceInfo(
            record.Pid,
            processName,
            versionDisplay,
            string.IsNullOrWhiteSpace(record.ExecutablePath) ? null : record.ExecutablePath,
            verifiedStartUtc);
    }

    /// <summary>
    /// 打开旧实例进程并校验身份：PID、精确到 Tick 的 UTC 进程创建时间与当前 Windows 会话必须全部一致。
    /// 校验与后续动作共用同一个内核句柄（PinnedProcess），即使校验后 PID 被系统复用也不会误操作其他进程。
    /// </summary>
    private static ProcessIdentityState TryOpenPinnedProcess(
        int pid,
        DateTimeOffset expectedStartTimeUtc,
        uint desiredAccess,
        out PinnedProcess? pinned)
    {
        pinned = null;
        SafeProcessHandle? handle = null;
        try
        {
            nint rawHandle = OpenProcess(desiredAccess, inheritHandle: false, pid);
            if (rawHandle == nint.Zero)
            {
                int win32Error = Marshal.GetLastWin32Error();
                return win32Error == ErrorInvalidParameter
                    ? ProcessIdentityState.NotRunning
                    : ProcessIdentityState.Unverifiable;
            }

            handle = new SafeProcessHandle(rawHandle, ownsHandle: true);
            ProcessIdentityState state = VerifyHandleIdentity(
                handle, pid, expectedStartTimeUtc, out int actualPid, out DateTimeOffset creationTimeUtc);
            if (state != ProcessIdentityState.Verified)
            {
                return state;
            }

            pinned = new PinnedProcess(handle, actualPid, creationTimeUtc);
            handle = null;
            return ProcessIdentityState.Verified;
        }
        catch
        {
            return ProcessIdentityState.Unverifiable;
        }
        finally
        {
            handle?.Dispose();
        }
    }

    /// <summary>
    /// 在已打开的进程句柄上校验身份：创建时间必须与持久化记录完全一致（不设容差），
    /// 进程必须仍存活，且（重新）属于当前 Windows 会话。所有检查都在同一个句柄上完成。
    /// </summary>
    private static ProcessIdentityState VerifyHandleIdentity(
        SafeProcessHandle handle,
        int expectedPid,
        DateTimeOffset expectedStartTimeUtc,
        out int actualPid,
        out DateTimeOffset creationTimeUtc)
    {
        actualPid = 0;
        creationTimeUtc = default;
        try
        {
            if (!GetProcessTimes(handle, out long creationFileTime, out _, out _, out _))
            {
                return ProcessIdentityState.Unverifiable;
            }

            creationTimeUtc = new DateTimeOffset(DateTime.FromFileTimeUtc(creationFileTime));
            if (creationTimeUtc != expectedStartTimeUtc)
            {
                // PID 相同但创建时间不同：该 PID 已被系统复用
                return ProcessIdentityState.Mismatch;
            }

            if (WaitForSingleObject(handle, 0) == WaitObject0)
            {
                return ProcessIdentityState.NotRunning;
            }

            uint pidFromHandle = GetProcessId(handle);
            if (pidFromHandle == 0 || pidFromHandle != (uint)expectedPid)
            {
                return ProcessIdentityState.Mismatch;
            }

            actualPid = checked((int)pidFromHandle);

            if (CurrentSessionId >= 0)
            {
                if (!ProcessIdToSessionId(pidFromHandle, out uint sessionId))
                {
                    return ProcessIdentityState.Unverifiable;
                }

                if (sessionId != (uint)CurrentSessionId)
                {
                    return ProcessIdentityState.Mismatch;
                }
            }

            return ProcessIdentityState.Verified;
        }
        catch
        {
            return ProcessIdentityState.Unverifiable;
        }
    }

    private static ProcessIdentityState VerifyPinnedIdentity(PinnedProcess pinned, DateTimeOffset expectedStartTimeUtc)
    {
        return VerifyHandleIdentity(pinned.Handle, pinned.Pid, expectedStartTimeUtc, out _, out _);
    }

    private static ProcessIdentityState ProbeProcessIdentity(RunningInstanceInfo info)
    {
        if (info.VerifiedStartTimeUtc is not { } expectedStartTimeUtc)
        {
            return ProcessIdentityState.Unverifiable;
        }

        ProcessIdentityState state = TryOpenPinnedProcess(
            info.Pid, expectedStartTimeUtc, ProcessIdentityAccess, out PinnedProcess? pinned);
        pinned?.Dispose();
        return state;
    }

    private static ProcessActionOutcome MapIdentityFailure(ProcessIdentityState state)
    {
        return state switch
        {
            ProcessIdentityState.NotRunning => ProcessActionOutcome.AlreadyExited,
            ProcessIdentityState.Mismatch => ProcessActionOutcome.IdentityMismatch,
            _ => ProcessActionOutcome.IdentityUnverifiable
        };
    }

    /// <summary>已校验身份并固定住的内核进程句柄；后续动作只作用于该句柄指向的进程。</summary>
    private sealed class PinnedProcess : IDisposable
    {
        public PinnedProcess(SafeProcessHandle handle, int pid, DateTimeOffset creationTimeUtc)
        {
            Handle = handle;
            Pid = pid;
            CreationTimeUtc = creationTimeUtc;
        }

        public SafeProcessHandle Handle { get; }

        public int Pid { get; }

        public DateTimeOffset CreationTimeUtc { get; }

        public void Dispose() => Handle.Dispose();
    }

    /// <summary>
    /// 向旧实例发送 WM_CLOSE。发送前在已校验并固定的进程句柄上再次确认创建时间与当前会话，
    /// 身份不一致或不可验证时不做任何操作。
    /// </summary>
    internal static ProcessActionOutcome RequestGracefulClose(RunningInstanceInfo info, out string? error)
    {
        error = null;
        if (info.VerifiedStartTimeUtc is not { } expectedStartTimeUtc)
        {
            return ProcessActionOutcome.IdentityUnverifiable;
        }

        ProcessIdentityState identity = TryOpenPinnedProcess(
            info.Pid, expectedStartTimeUtc, ProcessActionAccess, out PinnedProcess? pinned);
        if (pinned is null)
        {
            return MapIdentityFailure(identity);
        }

        try
        {
            nint hwnd = TryGetMainWindowHandle(pinned.Pid);
            if (hwnd == nint.Zero)
            {
                ProcessIdentityState aliveState = VerifyPinnedIdentity(pinned, expectedStartTimeUtc);
                if (aliveState == ProcessIdentityState.NotRunning)
                {
                    return ProcessActionOutcome.AlreadyExited;
                }

                error = "未找到旧程序主窗口";
                return ProcessActionOutcome.Failed;
            }

            // 发送前再次校验固定句柄：防止查找窗口期间旧进程退出、PID 被复用后误发给其他程序
            ProcessIdentityState recheck = VerifyPinnedIdentity(pinned, expectedStartTimeUtc);
            if (recheck != ProcessIdentityState.Verified)
            {
                return MapIdentityFailure(recheck);
            }

            if (!PostMessage(hwnd, WmClose, nint.Zero, nint.Zero))
            {
                int win32Error = Marshal.GetLastWin32Error();
                if (VerifyPinnedIdentity(pinned, expectedStartTimeUtc) == ProcessIdentityState.NotRunning)
                {
                    return ProcessActionOutcome.AlreadyExited;
                }

                error = $"PostMessage(WM_CLOSE) 失败，Win32 错误码 {win32Error}";
                return ProcessActionOutcome.Failed;
            }

            return ProcessActionOutcome.Completed;
        }
        finally
        {
            pinned.Dispose();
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

    /// <summary>
    /// 结束旧实例。执行前在已校验并固定的进程句柄上再次确认创建时间与当前会话，
    /// Kill 直接作用于该句柄，因此即使此刻 PID 已被系统复用也不会误杀其他进程。
    /// </summary>
    internal static ProcessActionOutcome ForceKillProcess(RunningInstanceInfo info, out string? error)
    {
        error = null;
        if (info.VerifiedStartTimeUtc is not { } expectedStartTimeUtc)
        {
            return ProcessActionOutcome.IdentityUnverifiable;
        }

        ProcessIdentityState identity = TryOpenPinnedProcess(
            info.Pid, expectedStartTimeUtc, ProcessActionAccess, out PinnedProcess? pinned);
        if (pinned is null)
        {
            return MapIdentityFailure(identity);
        }

        try
        {
            ProcessIdentityState recheck = VerifyPinnedIdentity(pinned, expectedStartTimeUtc);
            if (recheck != ProcessIdentityState.Verified)
            {
                return MapIdentityFailure(recheck);
            }

            if (!TerminateProcess(pinned.Handle, 1))
            {
                error = $"TerminateProcess 失败，Win32 错误码 {Marshal.GetLastWin32Error()}";
                return ProcessActionOutcome.Failed;
            }

            return ProcessActionOutcome.Completed;
        }
        finally
        {
            pinned.Dispose();
        }
    }

    private static void TryActivateExistingWindow(RunningInstanceInfo info)
    {
        if (info.VerifiedStartTimeUtc is not { } expectedStartTimeUtc)
        {
            return;
        }

        ProcessIdentityState identity = TryOpenPinnedProcess(
            info.Pid, expectedStartTimeUtc, ProcessIdentityAccess, out PinnedProcess? pinned);
        if (pinned is null || identity != ProcessIdentityState.Verified)
        {
            pinned?.Dispose();
            return;
        }

        try
        {
            nint hwnd = TryGetMainWindowHandle(pinned.Pid);
            if (hwnd == nint.Zero)
            {
                return;
            }

            // 置前前再次确认句柄仍指向同一进程
            if (VerifyPinnedIdentity(pinned, expectedStartTimeUtc) != ProcessIdentityState.Verified)
            {
                return;
            }

            if (IsIconic(hwnd))
            {
                ShowWindow(hwnd, SwRestore);
            }

            SetForegroundWindow(hwnd);
        }
        catch
        {
        }
        finally
        {
            pinned.Dispose();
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
            if (!TryGetProcessCreationTimeUtc(Environment.ProcessId, out startTimeUtc))
            {
                using Process self = Process.GetCurrentProcess();
                startTimeUtc = self.StartTime.ToUniversalTime();
            }

            _registeredPid = Environment.ProcessId;
            var record = new ActiveInstanceRecord
            {
                Pid = _registeredPid,
                StartTimeUtc = startTimeUtc,
                SessionId = CurrentSessionId,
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
            ActiveInstanceRecord? record = JsonSerializer.Deserialize<ActiveInstanceRecord>(json, JsonOptions);
            if (record is null)
            {
                return null;
            }

            // 只采信本会话写出的记录：防止记录被复制或残留后误判其他会话的实例
            if (CurrentSessionId >= 0 && record.SessionId != CurrentSessionId)
            {
                return null;
            }

            return record;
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
        string identityPart = info.IsIdentityVerified ? string.Empty : " · 身份未验证";
        return $"• {info.VersionDisplay}（PID {info.Pid}{filePart}{identityPart}）";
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

    private static bool IsProcessPresentInCurrentSession(int pid)
    {
        if (CurrentSessionId < 0)
        {
            // 无法确定当前会话时退回文件级隔离，避免误拒绝
            return true;
        }

        try
        {
            using Process proc = Process.GetProcessById(pid);
            return !proc.HasExited && proc.SessionId == CurrentSessionId;
        }
        catch
        {
            return false;
        }
    }

    private static int ResolveCurrentSessionId()
    {
        try
        {
            using Process self = Process.GetCurrentProcess();
            return self.SessionId;
        }
        catch
        {
            return -1;
        }
    }

    private static nint TryGetMainWindowHandle(int pid)
    {
        try
        {
            using Process proc = Process.GetProcessById(pid);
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

    /// <summary>
    /// 读取进程创建时间（UTC，精确到 Tick）。写入与校验都走同一来源，
    /// 避免 DateTime 经本地时区往返（夏令时回拨时段存在歧义）造成误判。
    /// </summary>
    internal static bool TryGetProcessCreationTimeUtc(int pid, out DateTimeOffset creationTimeUtc)
    {
        creationTimeUtc = default;
        SafeProcessHandle? handle = null;
        try
        {
            nint rawHandle = OpenProcess(ProcessIdentityAccess, inheritHandle: false, pid);
            if (rawHandle == nint.Zero)
            {
                return false;
            }

            handle = new SafeProcessHandle(rawHandle, ownsHandle: true);
            if (!GetProcessTimes(handle, out long creationFileTime, out _, out _, out _))
            {
                return false;
            }

            creationTimeUtc = new DateTimeOffset(DateTime.FromFileTimeUtc(creationFileTime));
            return creationTimeUtc != default;
        }
        catch
        {
            return false;
        }
        finally
        {
            handle?.Dispose();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(
        SafeProcessHandle processHandle,
        out long creationTime,
        out long exitTime,
        out long kernelTime,
        out long userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle processHandle, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetProcessId(SafeProcessHandle processHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);
}

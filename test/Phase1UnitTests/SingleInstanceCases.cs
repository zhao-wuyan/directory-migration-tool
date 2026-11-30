using System.Diagnostics;
using System.IO;
using System.Text.Json;
using MoveWithSymlinkWPF;
using MoveWithSymlinkWPF.Services;

internal static class SingleInstanceCases
{
    public static void Run(Action<string, Action> test)
    {
        test("MutexExclusivityAndMetadataLifecycle", () =>
        {
            string mutexName = $@"Local\ShiftSpace.SingleInstanceTest.{Guid.NewGuid():N}";
            string tempDir = Path.Combine(Path.GetTempPath(), $"shiftspace-si-test-{Guid.NewGuid():N}");
            string metaPath = Path.Combine(tempDir, "active-instance.json");
            Directory.CreateDirectory(tempDir);

            try
            {
                using var first = new SingleInstanceCoordinator(mutexName, metaPath);
                Require(first.TryAcquireMutexImmediate(), "首个实例应立即获得命名互斥锁");
                first.WriteActiveInstanceRecord("v2.0.2", "轻量版 (Lite)");

                SingleInstanceCoordinator.ActiveInstanceRecord? record = first.TryReadActiveInstanceRecord();
                Require(record is not null && record.Pid == Environment.ProcessId && record.Version == "v2.0.2",
                    "活跃实例元数据应正确落盘当前 PID 与版本");
                Require(record!.SessionId == GetCurrentSessionId(),
                    "活跃实例元数据应记录当前 Windows 会话 ID");
                Require(record.StartTimeUtc != default,
                    "活跃实例元数据必须记录启动时间，用于识别 PID 复用");

                // 在另一个线程模拟第二个进程尝试抢锁（同进程同线程 Mutex 可重入，必须跨线程验证互斥）
                bool secondAcquiredWhileHeld = true;
                var probeThread = new Thread(() =>
                {
                    using var second = new SingleInstanceCoordinator(mutexName, metaPath);
                    secondAcquiredWhileHeld = second.TryAcquireMutexImmediate();
                });
                probeThread.Start();
                probeThread.Join();
                Require(!secondAcquiredWhileHeld, "首个实例持有锁期间，其他线程/进程不得重复获得互斥锁");

                // 释放首个实例后，元数据自动清理且新实例可立即接管
                first.Dispose();
                Require(!File.Exists(metaPath), "释放单实例协调器后应自动清理自身的 active-instance.json");

                bool acquiredAfterRelease = false;
                var takeoverThread = new Thread(() =>
                {
                    using var third = new SingleInstanceCoordinator(mutexName, metaPath);
                    acquiredAfterRelease = third.TryAcquireMutexImmediate();
                });
                takeoverThread.Start();
                takeoverThread.Join();
                Require(acquiredAfterRelease, "首个实例退出释放锁后，新实例应立即接管互斥锁");
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

        test("StaleMetadataWithDeadOrReusedPidIsIgnored", () =>
        {
            string mutexName = $@"Local\ShiftSpace.SingleInstanceTest.{Guid.NewGuid():N}";
            string tempDir = Path.Combine(Path.GetTempPath(), $"shiftspace-si-stale-{Guid.NewGuid():N}");
            string metaPath = Path.Combine(tempDir, "active-instance.json");
            Directory.CreateDirectory(tempDir);

            try
            {
                // 模拟不存在的 PID 或过期启动时间
                File.WriteAllText(metaPath, JsonSerializer.Serialize(new
                {
                    Pid = 999999,
                    StartTimeUtc = DateTimeOffset.UtcNow.AddDays(-2),
                    SessionId = GetCurrentSessionId(),
                    Version = "v2.0.1",
                    Edition = "完整版",
                    ExecutablePath = @"C:\Demo\ShiftSpace-v2.0.1.exe"
                }));

                using var coordinator = new SingleInstanceCoordinator(mutexName, metaPath);
                Require(coordinator.TryResolveRecordedActiveInstance() is null,
                    "无效或已退出 PID 的残留元数据应被自动忽略");
                Require(coordinator.TryAcquireMutexImmediate(),
                    "无实际持锁实例时应直接放行启动，不受残留文件干扰");
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

        test("SessionScopedMetadataPathAndForeignSessionRejection", () =>
        {
            string sessionSuffix = $".s{GetCurrentSessionId()}.json";
            string defaultPath = SingleInstanceCoordinator.GetDefaultMetadataFilePath();
            Require(Path.GetFileName(defaultPath).EndsWith(sessionSuffix, StringComparison.Ordinal),
                "默认元数据文件必须按 Windows 会话隔离（active-instance.s<会话ID>.json）");
            Require(!string.Equals(Path.GetFileName(defaultPath), "active-instance.json", StringComparison.OrdinalIgnoreCase),
                "不得再使用跨会话共享的 active-instance.json");

            string mutexName = $@"Local\ShiftSpace.SingleInstanceTest.{Guid.NewGuid():N}";
            string tempDir = Path.Combine(Path.GetTempPath(), $"shiftspace-si-session-{Guid.NewGuid():N}");
            string metaPath = Path.Combine(tempDir, "active-instance.json");
            Directory.CreateDirectory(tempDir);

            try
            {
                using var coordinator = new SingleInstanceCoordinator(mutexName, metaPath);

                WriteRecord(metaPath, Environment.ProcessId, DateTimeOffset.UtcNow, GetCurrentSessionId() + 1);
                Require(coordinator.TryReadActiveInstanceRecord() is null,
                    "其他 Windows 会话写出的元数据不得被当前会话采信");

                WriteRecord(metaPath, Environment.ProcessId, DateTimeOffset.UtcNow, GetCurrentSessionId());
                Require(coordinator.TryReadActiveInstanceRecord() is not null,
                    "本会话写出的元数据应被正常采信");
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

        test("LiveInstanceResolvesWithVerifiedIdentityAndDetectsPidReuse", () =>
        {
            string mutexName = $@"Local\ShiftSpace.SingleInstanceTest.{Guid.NewGuid():N}";
            string tempDir = Path.Combine(Path.GetTempPath(), $"shiftspace-si-live-{Guid.NewGuid():N}");
            string metaPath = Path.Combine(tempDir, "active-instance.json");
            Directory.CreateDirectory(tempDir);
            Process? child = null;

            try
            {
                child = StartBlockingChild();
                Require(SingleInstanceCoordinator.TryGetProcessCreationTimeUtc(child.Id, out DateTimeOffset childStartUtc),
                    "应能读取测试子进程的创建时间");
                using var coordinator = new SingleInstanceCoordinator(mutexName, metaPath);

                // PID + 启动时间一致：识别为活跃实例且身份已验证
                WriteRecord(metaPath, child.Id, childStartUtc, GetCurrentSessionId());
                SingleInstanceCoordinator.RunningInstanceInfo? resolved = coordinator.TryResolveRecordedActiveInstance();
                Require(resolved is not null && resolved.Pid == child.Id,
                    "PID 与启动时间一致时应识别出活跃实例");
                Require(resolved!.IsIdentityVerified,
                    "启动时间一致时实例身份应标记为已验证");
                Require(resolved.VersionDisplay.Contains("v2.0.2"),
                    "活跃实例提示信息应包含记录中的版本号");

                // PID 相同但启动时间不一致：说明 PID 已被系统复用，必须忽略
                WriteRecord(metaPath, child.Id, childStartUtc.AddHours(1), GetCurrentSessionId());
                Require(coordinator.TryResolveRecordedActiveInstance() is null,
                    "启动时间不一致（PID 已被复用）时不得把新进程当作旧实例");

                // 旧实现的 5 秒容差会把 PID 复用误判为同一实例：相差 1 秒同样必须拒绝
                WriteRecord(metaPath, child.Id, childStartUtc.AddSeconds(1), GetCurrentSessionId());
                Require(coordinator.TryResolveRecordedActiveInstance() is null,
                    "创建时间即使只差 1 秒也必须判定为 PID 复用");

                // 记录缺少启动时间：保留提示但身份不可验证，后续关闭/结束必须 fail closed
                WriteRecord(metaPath, child.Id, startTimeUtc: null, GetCurrentSessionId());
                SingleInstanceCoordinator.RunningInstanceInfo? unverifiable = coordinator.TryResolveRecordedActiveInstance();
                Require(unverifiable is not null && !unverifiable.IsIdentityVerified,
                    "缺少启动时间的记录应标记为身份不可验证");
            }
            finally
            {
                KillQuietly(child);
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

        test("UnverifiableOrReusedIdentityBlocksCloseAndKill", () =>
        {
            Process? child = null;
            try
            {
                child = StartBlockingChild();
                Require(SingleInstanceCoordinator.TryGetProcessCreationTimeUtc(child.Id, out DateTimeOffset childStartUtc),
                    "应能读取测试子进程的创建时间");

                var reused = new SingleInstanceCoordinator.RunningInstanceInfo(
                    child.Id, child.ProcessName, "v2.0.2", null, childStartUtc.AddHours(1));
                Require(SingleInstanceCoordinator.RequestGracefulClose(reused, out _) == SingleInstanceCoordinator.ProcessActionOutcome.IdentityMismatch,
                    "PID 被复用时不得发送 WM_CLOSE");
                Require(SingleInstanceCoordinator.ForceKillProcess(reused, out _) == SingleInstanceCoordinator.ProcessActionOutcome.IdentityMismatch,
                    "PID 被复用时不得强制结束进程");
                Require(!child.HasExited,
                    "身份校验失败时不应影响当前占用该 PID 的进程");

                var nearReuse = new SingleInstanceCoordinator.RunningInstanceInfo(
                    child.Id, child.ProcessName, "v2.0.2", null, childStartUtc.AddSeconds(1));
                Require(SingleInstanceCoordinator.RequestGracefulClose(nearReuse, out _) == SingleInstanceCoordinator.ProcessActionOutcome.IdentityMismatch,
                    "创建时间相差 1 秒时不得发送 WM_CLOSE（不得沿用 5 秒容差）");
                Require(SingleInstanceCoordinator.ForceKillProcess(nearReuse, out _) == SingleInstanceCoordinator.ProcessActionOutcome.IdentityMismatch,
                    "创建时间相差 1 秒时不得强制结束进程（不得沿用 5 秒容差）");

                var unverifiable = new SingleInstanceCoordinator.RunningInstanceInfo(
                    child.Id, child.ProcessName, "v2.0.2", null, VerifiedStartTimeUtc: null);
                Require(SingleInstanceCoordinator.RequestGracefulClose(unverifiable, out _) == SingleInstanceCoordinator.ProcessActionOutcome.IdentityUnverifiable,
                    "身份不可验证时不得发送 WM_CLOSE（fail closed）");
                Require(SingleInstanceCoordinator.ForceKillProcess(unverifiable, out _) == SingleInstanceCoordinator.ProcessActionOutcome.IdentityUnverifiable,
                    "身份不可验证时不得强制结束进程（fail closed）");
                Require(!child.HasExited,
                    "身份不可验证时不应影响该 PID 对应的进程");
            }
            finally
            {
                KillQuietly(child);
            }
        });

        test("VerifiedIdentityForceKillSucceeds", () =>
        {
            Process? child = null;
            try
            {
                child = StartBlockingChild();
                Require(SingleInstanceCoordinator.TryGetProcessCreationTimeUtc(child.Id, out DateTimeOffset childStartUtc),
                    "应能读取测试子进程的创建时间");
                var verified = new SingleInstanceCoordinator.RunningInstanceInfo(
                    child.Id, child.ProcessName, "v2.0.2", null, childStartUtc);

                Require(SingleInstanceCoordinator.ForceKillProcess(verified, out string? error) == SingleInstanceCoordinator.ProcessActionOutcome.Completed,
                    $"身份验证通过后应能结束旧进程{(string.IsNullOrWhiteSpace(error) ? string.Empty : $"，错误：{error}")}");
                Require(child.WaitForExit(5000),
                    "强制结束后旧进程应在超时内退出");
            }
            finally
            {
                KillQuietly(child);
            }
        });

        test("BusyCloseWaitsForOperationsToStop", () =>
        {
            // 空闲：不触发取消，立即放行关闭
            int idleCancelCalls = 0;
            bool idleResult = MainWindow.CancelAndAwaitOperationsStopAsync(
                () => false,
                () => idleCancelCalls++,
                TimeSpan.FromMilliseconds(500)).GetAwaiter().GetResult();
            Require(idleResult && idleCancelCalls == 0,
                "空闲时不应触发取消，且应立即允许关闭");

            // 忙碌 → 取消后任务停止：应等待停止再放行关闭
            bool busy = true;
            int cancelCalls = 0;
            bool stoppedResult = MainWindow.CancelAndAwaitOperationsStopAsync(
                () => Volatile.Read(ref busy),
                () =>
                {
                    cancelCalls++;
                    Volatile.Write(ref busy, false);
                },
                TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            Require(stoppedResult && cancelCalls == 1,
                "取消任务并等待其停止后应继续关闭流程");

            // 取消失败但任务自行停止：不应抛出异常，仍应放行关闭
            int busyProbes = 0;
            bool selfStoppedResult = MainWindow.CancelAndAwaitOperationsStopAsync(
                () => Interlocked.Increment(ref busyProbes) == 1,
                () => throw new InvalidOperationException("模拟取消失败"),
                TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            Require(selfStoppedResult,
                "取消失败但任务已停止时仍应允许关闭");

            // 任务无法停止：超时后放弃关闭，而不是立即放行或无限挂起
            var neverStopwatch = Stopwatch.StartNew();
            bool neverStoppedResult = MainWindow.CancelAndAwaitOperationsStopAsync(
                () => true,
                () => { },
                TimeSpan.FromMilliseconds(250)).GetAwaiter().GetResult();
            neverStopwatch.Stop();
            Require(!neverStoppedResult,
                "任务超时未停止时应放弃本次关闭");
            Require(neverStopwatch.Elapsed >= TimeSpan.FromMilliseconds(200),
                "应实际等待任务停止，而不是立即放弃关闭");
        });
    }

    private static int GetCurrentSessionId() => Process.GetCurrentProcess().SessionId;

    /// <summary>
    /// 启动一个阻塞的测试子进程（cmd /c pause 在标准输入保持打开时会一直等待按键），
    /// 用作「另一个正在运行的实例」的稳定 PID。
    /// </summary>
    private static Process StartBlockingChild()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c pause",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        Process proc = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动单实例测试子进程");
        Thread.Sleep(300);
        if (proc.HasExited)
        {
            proc.Dispose();
            throw new InvalidOperationException("单实例测试子进程意外退出");
        }

        return proc;
    }

    private static void KillQuietly(Process? proc)
    {
        if (proc is null)
        {
            return;
        }

        try { if (!proc.HasExited) proc.Kill(); } catch { }
        try { proc.Dispose(); } catch { }
    }

    private static void WriteRecord(string metaPath, int pid, DateTimeOffset? startTimeUtc, int sessionId)
    {
        var payload = new Dictionary<string, object?>
        {
            ["Pid"] = pid,
            ["SessionId"] = sessionId,
            ["Version"] = "v2.0.2",
            ["Edition"] = "完整版",
            ["ExecutablePath"] = @"C:\Demo\ShiftSpace.exe"
        };

        if (startTimeUtc is { } startUtc)
        {
            payload["StartTimeUtc"] = startUtc;
        }

        File.WriteAllText(metaPath, JsonSerializer.Serialize(payload));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

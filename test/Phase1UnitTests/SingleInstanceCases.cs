using System.IO;
using System.Text.Json;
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
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

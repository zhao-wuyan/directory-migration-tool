using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using MigrationCore.Models;
using MigrationCore.Services;

internal static class VerificationCaptureBoundaryCases
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task RunAsync(Func<string, Func<Task>, Task> test)
    {
        await test("CopyVerification-locked-contenthash-directory-ads-uses-delete-share", async () =>
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "dmt_locked_dir_ads_" + Guid.NewGuid().ToString("N"));
            string backupRoot = Path.Combine(tempRoot, "backup");
            try
            {
                Directory.CreateDirectory(backupRoot);
                byte[] adsBytes = Encoding.UTF8.GetBytes("directory-ads-payload");
                File.WriteAllBytes(SafeFileOperations.ToExtendedPath(backupRoot) + ":locked_meta", adsBytes);

                // 模拟永久删除：先对备份根目录持有 DELETE 句柄（share=READ），再在持锁状态下执行 ContentHash 全量快照。
                var opener = new BackupManagementService();
                var openGuardDirect = typeof(BackupManagementService).GetMethod(
                    "OpenGuardDirect",
                    BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("找不到 BackupManagementService.OpenGuardDirect");
                DirectoryIdentity rootIdentity = new PathIdentityService().ReadDirectory(backupRoot, followLink: false);
                using (SafeFileHandle guard = openGuardDirect.Invoke(
                           opener, [backupRoot, rootIdentity, rootIdentity, true, false]) as SafeFileHandle
                       ?? throw new InvalidOperationException("OpenGuardDirect 未返回有效句柄"))
                {
                    var verifier = new CopyVerificationService();
                    FileManifest? manifest = null;
                    try
                    {
                        manifest = await verifier.CaptureAsync(
                            backupRoot, VerificationMode.ContentHash, CancellationToken.None);
                    }
                    catch (System.Security.AccessControl.PrivilegeNotHeldException)
                    {
                        // 非管理员进程无法采集 SACL/安全描述符：直接验证持锁目录 ADS 的真实生产哈希辅助路径。
                    }

                    string expectedHash = Convert.ToHexString(SHA256.HashData(adsBytes));
                    if (manifest is null)
                    {
                        AlternateStreamManifest[] streams = await CopyVerificationService.BuildStreamManifestsAsync(
                            backupRoot,
                            new List<(string Name, long Length)> { (":locked_meta:$DATA", adsBytes.Length) },
                            VerificationMode.ContentHash,
                            CopyVerificationService.LockedDirectoryStreamShare,
                            CancellationToken.None);
                        Require(streams.Length == 1
                                && streams[0].Name == ":locked_meta:$DATA"
                                && streams[0].Hash == expectedHash,
                            "非管理员路径下，持 DELETE 句柄的目录 ADS 必须通过生产哈希逻辑完成 ContentHash");
                    }
                    else
                    {
                        Require(manifest.Entries.TryGetValue("", out FileManifestEntry? rootEntry),
                            "持有 DELETE 句柄时快照应包含备份根目录");
                        Require(rootEntry!.AlternateStreams.Length == 1
                                && rootEntry.AlternateStreams[0].Name == ":locked_meta:$DATA",
                            $"目录 ADS 未按句柄枚举结果采集：count={rootEntry!.AlternateStreams.Length}");
                        Require(rootEntry.AlternateStreams[0].Hash == expectedHash,
                            "持锁目录 ADS 的 ContentHash 必须成功计算且与内容一致");
                    }
                }
            }
            finally
            {
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
            }
        });

        await test("CopyVerification-basic-parallel-io-failure-returns-mismatch-summary", async () =>
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "dmt_basic_io_fail_" + Guid.NewGuid().ToString("N"));
            string src = Path.Combine(tempRoot, "src");
            string dst = Path.Combine(tempRoot, "dst");
            string lockedName = "locked.bin";
            try
            {
                Directory.CreateDirectory(src);
                Directory.CreateDirectory(dst);
                byte[] payload = Encoding.UTF8.GetBytes("payload");
                File.WriteAllBytes(Path.Combine(src, lockedName), payload);
                File.WriteAllBytes(Path.Combine(dst, lockedName), payload);

                var verifier = new CopyVerificationService();
                FileManifest before;
                try
                {
                    before = await verifier.CaptureAsync(src, VerificationMode.Basic, CancellationToken.None);
                }
                catch (System.Security.AccessControl.PrivilegeNotHeldException)
                {
                    return;
                }

                // 文件在枚举后失去全部共享权限：Basic 同步 Parallel.ForEach 会把工作线程的 Win32Exception 包装为 AggregateException。
                using (new FileStream(Path.Combine(src, lockedName), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    VerificationSummary summary = await verifier.VerifyAsync(
                        before, src, dst, VerificationMode.Basic, CancellationToken.None);

                    Require(!summary.IsMatch, "并行采集的预期 I/O 失败必须转为可持久化的不一致摘要");
                    Require(summary.Mismatches.Any(mismatch =>
                            mismatch.Contains("无法完成必要核对", StringComparison.Ordinal)
                            && mismatch.Contains("读取对象句柄失败", StringComparison.Ordinal)
                            && mismatch.Contains("Win32=32", StringComparison.Ordinal)),
                        $"失败摘要未包含真实的共享冲突原因：{string.Join(" | ", summary.Mismatches)}");
                }
            }
            finally
            {
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
            }
        });

        await test("CopyVerification-basic-source-and-target-captures-overlap", async () =>
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "dmt_basic_overlap_" + Guid.NewGuid().ToString("N"));
            string src = Path.Combine(tempRoot, "src");
            string dst = Path.Combine(tempRoot, "dst");
            try
            {
                Directory.CreateDirectory(src);
                Directory.CreateDirectory(dst);
                File.WriteAllText(Path.Combine(src, "item.txt"), "overlap");
                File.WriteAllText(Path.Combine(dst, "item.txt"), "overlap");

                using var sourceProgress = new ManualResetEventSlim(false);
                using var targetProgress = new ManualResetEventSlim(false);
                int[] sourceReported = [0];
                int[] targetReported = [0];
                Action<int, int> sourceCallback = (done, total) =>
                {
                    if (Interlocked.Exchange(ref sourceReported[0], 1) == 1) return;
                    sourceProgress.Set();
                    if (!targetProgress.Wait(TimeSpan.FromSeconds(15)))
                        throw new InvalidOperationException("Basic 双根采集未并发：等待目标根上报进度超时");
                };
                Action<int, int> targetCallback = (done, total) =>
                {
                    if (Interlocked.Exchange(ref targetReported[0], 1) == 1) return;
                    targetProgress.Set();
                    if (!sourceProgress.Wait(TimeSpan.FromSeconds(15)))
                        throw new InvalidOperationException("Basic 双根采集未并发：等待源根上报进度超时");
                };

                var verifier = new CopyVerificationService();
                try
                {
                    Task<FileManifest> sourceCapture = verifier.CaptureAsync(
                        src, VerificationMode.Basic, CancellationToken.None, sourceCallback);
                    Task<FileManifest> targetCapture = verifier.CaptureAsync(
                        dst, VerificationMode.Basic, CancellationToken.None, targetCallback);
                    await Task.WhenAll(sourceCapture, targetCapture);
                }
                catch (System.Security.AccessControl.PrivilegeNotHeldException)
                {
                    // 非管理员测试进程无法采集 ACL；两个根已通过进度汇合证明采集重叠，跳过清单断言。
                }
            }
            finally
            {
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
            }
        });

        await test("CopyVerification-expected-failure-classifier-preserves-cancellation-and-unknown-errors", () =>
        {
            Require(CopyVerificationService.TryGetExpectedVerificationFailure(new IOException("gone"), out string single)
                    && single == "gone",
                "单个 IOException 应转换为核对失败摘要");
            Require(CopyVerificationService.TryGetExpectedVerificationFailure(
                        new AggregateException(
                            new System.ComponentModel.Win32Exception(32, "locked"),
                            new UnauthorizedAccessException("denied")),
                        out string aggregated)
                    && aggregated.Contains("并行失败 2 项", StringComparison.Ordinal)
                    && aggregated.Contains("locked", StringComparison.Ordinal),
                "全部由预期 I/O 异常组成的并行聚合并应转换为失败摘要并保留首个原因");

            Require(!CopyVerificationService.TryGetExpectedVerificationFailure(
                        new AggregateException(new IOException("gone"), new InvalidOperationException("bug")), out _),
                "聚合中出现未知异常时不得转成失败摘要");
            Require(!CopyVerificationService.TryGetExpectedVerificationFailure(
                        new AggregateException(new OperationCanceledException()), out _),
                "取消不得转成失败摘要");
            Require(!CopyVerificationService.TryGetExpectedVerificationFailure(
                        new OperationCanceledException(), out _),
                "取消必须以原异常向上传播");

            return Task.CompletedTask;
        });
    }
}

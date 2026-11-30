using System.IO;
using System.Runtime.InteropServices;
using MigrationCore.Models;
using MigrationCore.Services;
using MoveWithSymlinkWPF.ViewModels;

internal static class FailedCopyCleanupCases
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task RunAsync(Func<string, Func<Task>, Task> test)
    {
        await test("FailedCopyCleanup-refuses-unsafe-transaction-states", () => WithCase(async (store, record, root) =>
        {
            Require(MigrationTransactionStore.IsFailedCopyCleanupCandidate(record), "普通失败副本应提供清理入口");
            Require(MigrationTransactionStore.IsFailedCopyCleanupCandidate(record with { Stage = MigrationStage.Cancelled }), "已取消副本应可处理");
            foreach (var unsafeRecord in new[]
            {
                record with { Stage = MigrationStage.RecoveryRequired }, record with { Stage = MigrationStage.Copying },
                record with { BackupPath = record.SourcePath + ".bak" }, record with { TargetIdentity = record.SourceIdentity },
                record with { StagingIdentity = null }, record with { BackupDeletionInProgress = true },
                record with { LastFailedCopyCleanupResult = new BackupDeletionResult { Status = BackupDeletionStatus.Recycled } }
            })
                Require(!MigrationTransactionStore.IsFailedCopyCleanupCandidate(unsafeRecord), "未知、活动或已切换数据的任务不应授权清理");
            var failed = record with { VerificationSummary = new VerificationSummary { IsMatch = false, Mismatches = ["根目录 SACL 不一致"] } };
            var view = GlobalBackupViewModel.MapRecord(failed, [failed], false, Directory.Exists, _ => false);
            Require(view.CanCleanFailedCopy && !view.ShowVerifyActionButton && view.FailedCopyPath == record.StagingPath,
                "失败卡片应显示副本清理而非禁用备份验证");
            Require(view.VerificationModeLabel == "快速核对未通过" && view.HasVerificationDiagnostics,
                "失败核对不得显示通过，且应提供历史诊断入口");
            var cleaned = record with { LastFailedCopyCleanupResult = new BackupDeletionResult { Status = BackupDeletionStatus.Recycled } };
            var cleanedView = GlobalBackupViewModel.MapRecord(cleaned, [cleaned], false, Directory.Exists, _ => false);
            Require(!cleanedView.CanCleanFailedCopy && cleanedView.HasFailedCopyCleanupDetails && cleanedView.FailedCopyStatus.Contains("已移入回收站"),
                "清理状态与明细应独立于原备份状态");
            await Reject(() => store.RecycleFailedCopyAsync(record.TransactionId, record.Revision - 1), "记录已变化");
        }));

        await test("FailedCopyCleanup-refuses-replaced-staging-and-source", () => WithCase(async (store, record, root) =>
        {
            string original = record.StagingPath!;
            Directory.Move(original, original + "-held");
            Directory.CreateDirectory(original);
            await Reject(() => store.RecycleFailedCopyAsync(record.TransactionId, record.Revision), "路径身份不符");
            Directory.Delete(original);
            Directory.Move(original + "-held", original);
            Directory.Move(record.SourcePath, record.SourcePath + "-held");
            Directory.CreateDirectory(record.SourcePath);
            await Reject(() => store.RecycleFailedCopyAsync(record.TransactionId, record.Revision), "路径身份不符");
        }));

        await test("FailedCopyCleanup-refuses-generated-path-tampering-and-live-references", () => WithCase(async (store, record, root) =>
        {
            var changed = await store.SaveAsync(record with { StagingPath = record.StagingPath + "-wrong" }, record.Revision);
            await Reject(() => store.RecycleFailedCopyAsync(record.TransactionId, changed.Revision), "生成规则");
            record = await store.SaveAsync(changed with { StagingPath = record.StagingPath }, changed.Revision);
            var identity = new PathIdentityService();
            string secondTarget = Path.Combine(root, "second-target");
            var other = await store.CreateAsync(new MigrationTransactionRecord
            {
                SourcePath = record.StagingPath!, SourceIdentity = record.StagingIdentity,
                SourceParentIdentity = record.StagingParentIdentity,
                TargetPath = secondTarget, TargetParentIdentity = identity.ReadDirectory(root, false)
            });
            await Reject(() => store.RecycleFailedCopyAsync(record.TransactionId, record.Revision), "其他事务引用");
            await store.SaveAsync(other with { Stage = MigrationStage.Cancelled }, other.Revision);
            using var lease = OperationExecutionGate.Shared.TryAcquire("Test", "测试互斥")!;
            await Reject(() => store.RecycleFailedCopyAsync(record.TransactionId, record.Revision), "正在");
        }));

        await test("FailedCopyCleanup-recycles-only-owned-copy-and-persists-result", () => WithCase(async (store, record, root) =>
        {
            try { using var token = CopyVerificationService.CreateSecurityPrivilegeToken(); }
            catch (System.Security.AccessControl.PrivilegeNotHeldException)
            {
                Console.WriteLine("SKIP FailedCopyCleanup real recycle: SeSecurityPrivilege unavailable");
                return;
            }
            BackupDeletionResult result = await store.RecycleFailedCopyAsync(record.TransactionId, record.Revision);
            Require(result.Status == BackupDeletionStatus.Recycled, "测试副本回收失败：" + result.Error);
            var saved = (await store.LoadAsync(record.TransactionId))!;
            Require(saved.LastFailedCopyCleanupResult?.Status == BackupDeletionStatus.Recycled
                && saved.Revision == record.Revision + 2, "回收意图和结果必须持久化且推进 revision");
            Require(saved.BackupState == record.BackupState && saved.VerificationSummary == record.VerificationSummary,
                "副本清理不得改变原备份或核对状态");
        }));

        await test("FailedCopyCleanup-batch-shell-handoff-needs-final-recycle-evidence", () => Task.Run(() => OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "shell-handoff-" + Guid.NewGuid().ToString("N"));
            string moved = directory + "-recycled";
            Directory.CreateDirectory(directory);
            try
            {
                var sink = new RecycleBinHelper.BatchFileRecycleSink();
                IntPtr item = ShellItemPointer(directory);
                try
                {
                    Require(sink.PreDeleteItem(ShellRecycleInterop.RecycleIfPossible, item) == 0, "可回收项目应通过预检");
                    Require(sink.PostDeleteItem(ShellRecycleInterop.RecycleIfPossible, item,
                        ShellRecycleInterop.CopyEngineNotHandled, IntPtr.Zero) == 0, "非终止交接不得中止后续回调");
                    Require(!sink.IsConfirmed(directory) && sink.LastError is null && !sink.TryGetRejection(directory, out _),
                        "非终止交接不得计为已回收或记为失败");
                    Directory.Move(directory, moved); // 模拟 Shell 完成回收
                    Require(sink.PostDeleteItem(ShellRecycleInterop.RecycleIfPossible, item, 0, (IntPtr)1) == 0,
                        "最终回调应被接受");
                    Require(sink.IsConfirmed(directory), "只有最终回调的回收站项目证据才能确认成功");
                    Require(sink.PostDeleteItem(ShellRecycleInterop.RecycleIfPossible, item, unchecked((int)0x80270035), IntPtr.Zero)
                        == ShellRecycleInterop.Abort, "终止错误仍必须失败");
                }
                finally { Marshal.Release(item); }
                var terminal = new RecycleBinHelper.BatchFileRecycleSink();
                IntPtr terminalItem = ShellItemPointer(moved);
                try
                {
                    Require(terminal.PreDeleteItem(ShellRecycleInterop.RecycleIfPossible, terminalItem) == 0, "可回收项目应通过预检");
                    Require(terminal.PostDeleteItem(ShellRecycleInterop.RecycleIfPossible, terminalItem, 0, IntPtr.Zero)
                        == ShellRecycleInterop.Abort, "终止回调缺少回收站项目证据必须失败");
                    Require(terminal.TryGetRejection(moved, out string? reason) && reason!.Contains("无实际回收站项目证据"),
                        "终止缺证据应记录拒绝原因");
                }
                finally { Marshal.Release(terminalItem); }
            }
            finally
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
                if (Directory.Exists(moved)) Directory.Delete(moved, true);
            }
        })));

        await test("FailedCopyCleanup-directory-shell-handoff-needs-final-recycle-evidence", () => Task.Run(() => OnSta(() =>
        {
            string root = Path.Combine(Path.GetTempPath(), "shell-handoff-dir-" + Guid.NewGuid().ToString("N"));
            string moved = root + "-recycled";
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "copy.txt"), "copy");
            try
            {
                var identity = new PathIdentityService().ReadDirectory(root, false);
                var handoff = new RecycleBinHelper.RecycleProgressSink(root,
                    new FileManifest(root, identity, VerificationMode.Basic,
                        new Dictionary<string, FileManifestEntry>
                        {
                            [""] = new("", true, 0, Directory.GetLastWriteTimeUtc(root), FileAttributes.Directory, "", [], null, identity)
                        }));
                Require(handoff.PostDeleteItem(ShellRecycleInterop.RecycleIfPossible, IntPtr.Zero,
                    ShellRecycleInterop.CopyEngineNotHandled, IntPtr.Zero) == 0,
                    "非终止交接不应读取项目指针或中止后续回调");
                Require(handoff.PostDeleteItem(ShellRecycleInterop.RecycleIfPossible, IntPtr.Zero, 0, IntPtr.Zero)
                    == ShellRecycleInterop.Abort, "最终缺少回收凭证仍须拒绝");
                try { using var token = CopyVerificationService.CreateSecurityPrivilegeToken(); }
                catch (System.Security.AccessControl.PrivilegeNotHeldException)
                {
                    Console.WriteLine("SKIP directory final-recycle sequence: SeSecurityPrivilege unavailable; direct handoff and terminal rejection checked");
                    return;
                }
                FileManifest manifest = new CopyVerificationService()
                    .CaptureAsync(root, VerificationMode.Basic, CancellationToken.None).GetAwaiter().GetResult();
                var sink = new RecycleBinHelper.RecycleProgressSink(root, manifest);
                sink.ValidateInitial();
                IntPtr item = ShellItemPointer(root);
                try
                {
                    Require(sink.PreDeleteItem(ShellRecycleInterop.RecycleIfPossible, item) == 0, "目录预检应通过");
                    Require(sink.PostDeleteItem(ShellRecycleInterop.RecycleIfPossible, item,
                        ShellRecycleInterop.CopyEngineNotHandled, IntPtr.Zero) == 0, "非终止交接不得中止目录回收");
                    BackupDeletionResult pending = sink.CreateResult(Guid.NewGuid(), Guid.NewGuid());
                    Require(pending.Status != BackupDeletionStatus.Recycled
                        && pending.Items.All(entry => entry.Outcome == BackupItemOutcome.Retained),
                        "仅非终止交接不得产生回收成功");

                    var terminal = new RecycleBinHelper.RecycleProgressSink(root, manifest);
                    terminal.ValidateInitial();
                    Require(terminal.PreDeleteItem(ShellRecycleInterop.RecycleIfPossible, item) == 0, "目录预检应通过");
                    Require(terminal.PostDeleteItem(ShellRecycleInterop.RecycleIfPossible, item, 0, IntPtr.Zero)
                        == ShellRecycleInterop.Abort, "终止回调缺少回收站项目证据必须失败");
                    BackupDeletionResult rejected = terminal.CreateResult(Guid.NewGuid(), Guid.NewGuid());
                    Require(rejected.Status != BackupDeletionStatus.Recycled
                        && rejected.Error!.Contains("未提供实际回收证据"), "终止缺证据必须报告失败原因");

                    Directory.Move(root, moved); // 模拟 Shell 完成回收
                    Require(sink.PostDeleteItem(ShellRecycleInterop.RecycleIfPossible, item, 0, (IntPtr)1) == 0,
                        "最终回调应被接受");
                    BackupDeletionResult completed = sink.CreateResult(Guid.NewGuid(), Guid.NewGuid());
                    Require(completed.Status == BackupDeletionStatus.Recycled,
                        "最终回收站项目证据应确认成功：" + completed.Error);
                }
                finally { Marshal.Release(item); }
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
                if (Directory.Exists(moved)) Directory.Delete(moved, true);
            }
        })));
    }

    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            int hr = ShellRecycleInterop.CoInitializeEx(IntPtr.Zero, 2);
            bool initialized = hr >= 0;
            try { action(); }
            catch (Exception ex) { error = ex; }
            finally { if (initialized) ShellRecycleInterop.CoUninitialize(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException(error.Message, error);
    }

    private static IntPtr ShellItemPointer(string path)
    {
        Guid iid = typeof(ShellRecycleInterop.IShellItem).GUID;
        ShellRecycleInterop.Check(ShellRecycleInterop.SHCreateItemFromParsingName(path, IntPtr.Zero, in iid,
            out ShellRecycleInterop.IShellItem item));
        try { return Marshal.GetIUnknownForObject(item); }
        finally { Marshal.ReleaseComObject(item); }
    }

    private static async Task Reject(Func<Task<BackupDeletionResult>> action, string fragment)
    {
        try { await action(); }
        catch (IOException ex)
        {
            Require(ex.Message.Contains(fragment), $"拒绝原因应包含 {fragment}，实际：{ex.Message}");
            return;
        }
        throw new InvalidOperationException("不安全清理未被阻止");
    }

    private static async Task WithCase(Func<MigrationTransactionStore, MigrationTransactionRecord, string, Task> action)
    {
        string root = Path.Combine(Path.GetTempPath(), "failed-copy-cleanup-" + Guid.NewGuid().ToString("N"));
        try
        {
            string source = Path.Combine(root, "source");
            string parent = Path.Combine(root, "destination");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(parent);
            await File.WriteAllTextAsync(Path.Combine(source, "original.txt"), "original");
            var identity = new PathIdentityService();
            var store = new MigrationTransactionStore(Path.Combine(root, "transactions"));
            var record = await store.CreateAsync(new MigrationTransactionRecord
            {
                SourcePath = source, TargetPath = Path.Combine(parent, "target"),
                SourceIdentity = identity.ReadDirectory(source, false), SourceParentIdentity = identity.ReadDirectory(root, false),
                TargetParentIdentity = identity.ReadDirectory(parent, false)
            });
            string staging = Path.Combine(parent, ".target.copy_" + record.TransactionId.ToString("D"));
            Directory.CreateDirectory(staging);
            await File.WriteAllTextAsync(Path.Combine(staging, "copy.txt"), "partial");
            record = await store.SaveAsync(record with
            {
                Stage = MigrationStage.Failed, StagingPath = staging,
                StagingIdentity = identity.ReadDirectory(staging, false), StagingParentIdentity = identity.ReadDirectory(parent, false),
                LastError = "original verification failure"
            }, record.Revision);
            await action(store, record, root);
            var persisted = (await store.LoadAsync(record.TransactionId))!;
            if (persisted.LastFailedCopyCleanupResult?.Status == BackupDeletionStatus.Recycled)
                Require(!Directory.Exists(staging), "已回收副本原路径应消失");
            else
                Require(File.Exists(Path.Combine(staging, "copy.txt")), "被拒绝的清理不得删除副本");
            string original = Directory.Exists(source + "-held") ? source + "-held" : source;
            Require(await File.ReadAllTextAsync(Path.Combine(original, "original.txt")) == "original", "原目录内容必须保留");
            Require((await store.LoadAsync(record.TransactionId))!.LastError == "original verification failure", "不得覆盖原始核对失败日志");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}

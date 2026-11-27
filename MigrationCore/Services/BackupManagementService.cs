using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MigrationCore.Models;
using MigrationCore.Services.Scanning;

namespace MigrationCore.Services;

/// <summary>用户验证、冻结请求与两次确认都在后台核验；界面不能直接授予删除权限。</summary>
public sealed class BackupManagementService
{
    private readonly MigrationTransactionStore _store = new();
    private readonly PathIdentityService _identity = new();
    private readonly CopyVerificationService _verification = new();
    private sealed record Snapshot(FileManifest? Backup, FileManifest? Target, FileManifest? Source, DirectoryIdentity SourceIdentity);

    public static bool IsRestoreTargetBackup(MigrationTransactionRecord record) =>
        record.Mode == MigrationMode.Restore
        && record.BackupPath is not null
        && record.BackupPath == record.TargetPath + ".bak_" + record.TransactionId.ToString("D");

    /// <summary>
    /// 查找已替代当前迁移/修复记录的后续已完成还原事务（按源路径、目标路径与目标物理身份精确绑定）。
    /// </summary>
    public static MigrationTransactionRecord? FindSupersedingRestore(
        MigrationTransactionRecord record,
        IEnumerable<MigrationTransactionRecord> allRecords)
    {
        if (record.Mode == MigrationMode.Restore || record.TargetIdentity is null) return null;
        return allRecords
            .Where(other => other.TransactionId != record.TransactionId
                && other.Mode == MigrationMode.Restore
                && other.Stage == MigrationStage.AwaitingUserVerification
                && other.StagingIdentity is not null
                && other.TargetIdentity == record.TargetIdentity
                && other.SourcePath.Equals(record.SourcePath, StringComparison.OrdinalIgnoreCase)
                && other.TargetPath.Equals(record.TargetPath, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(other => other.UpdatedAtUtc)
            .FirstOrDefault();
    }

    public static bool IsEffectiveUserVerified(
        MigrationTransactionRecord record,
        MigrationTransactionRecord? supersedingRestore) =>
        record.UserVerifiedAtUtc is not null || supersedingRestore?.UserVerifiedAtUtc is not null;

    public static string ExpectedConfirmationName(MigrationTransactionRecord record) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(
            IsRestoreTargetBackup(record) ? record.TargetPath : record.SourcePath));

    public async Task<MigrationTransactionRecord> MarkUserVerifiedAsync(Guid transactionId, CancellationToken ct = default)
    {
        var record = await LoadAsync(transactionId, ct).ConfigureAwait(false);
        await SnapshotAsync(record, false, ct).ConfigureAwait(false);
        return await _store.SaveAsync(record with
        {
            UserVerifiedAtUtc = DateTimeOffset.UtcNow,
            BackupState = record.BackupPath is not null && record.BackupState is (BackupState.RetainedUnverified or BackupState.UserVerified or BackupState.DeleteRequested or BackupState.DeleteFailed)
                ? BackupState.UserVerified : record.BackupState,
            DeletionRequestHistory = ArchiveRequest(record), DeletionRequest = null
        }, record.Revision, ct).ConfigureAwait(false);
    }

    public Task<BackupDeletionRequest> CreateDeletionRequestAsync(Guid transactionId, BackupDeletionMode mode, CancellationToken ct = default) =>
        CreateDeletionRequestAsync(transactionId, mode, ct, allowResumePartial: false);

    public async Task<BackupDeletionRequest> CreateDeletionRequestAsync(
        Guid transactionId,
        BackupDeletionMode mode,
        CancellationToken ct,
        bool allowResumePartial)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        var record = await LoadAsync(transactionId, ct).ConfigureAwait(false);
        var allRecords = await _store.ReadAllAsync(ct).ConfigureAwait(false);
        MigrationTransactionRecord? supersedingRestore = FindSupersedingRestore(record, allRecords);
        if (!IsEffectiveUserVerified(record, supersedingRestore))
            throw new IOException("尚未确认用户验证，不能申请处理备份。");
        bool resumePartial = allowResumePartial && record.BackupState == BackupState.PartiallyDeleted;
        Snapshot snapshot = await SnapshotAsync(record, true, ct, allRecords, allowResumePartial: resumePartial).ConfigureAwait(false);
        var request = new BackupDeletionRequest
        {
            RequestId = Guid.NewGuid(), TransactionId = transactionId, TransactionRevision = checked(record.Revision + 1), Mode = mode,
            BackupIdentity = record.BackupIdentity, TargetIdentity = record.TargetIdentity, SourceIdentity = snapshot.SourceIdentity,
            ManifestDigest = CopyVerificationService.Fingerprint(snapshot.Backup!, true),
            TargetManifestDigest = snapshot.Target is null ? null : CopyVerificationService.Fingerprint(snapshot.Target, true),
            LiveSourceManifestDigest = snapshot.Source is null ? null : CopyVerificationService.Fingerprint(snapshot.Source, true)
        };
        await _store.SaveAsync(record with
        {
            UserVerifiedAtUtc = record.UserVerifiedAtUtc ?? supersedingRestore!.UserVerifiedAtUtc,
            DeletionRequestHistory = ArchiveRequest(record),
            DeletionRequest = request,
            // 部分删除续清理期间保持 PartiallyDeleted，绝不回写成完整备份态。
            BackupState = resumePartial ? BackupState.PartiallyDeleted : BackupState.DeleteRequested
        }, record.Revision, ct).ConfigureAwait(false);
        return request;
    }

    /// <summary>
    /// 用户主动取消尚未消费的备份删除确认窗时，恢复备份状态为可清理（避免卡片长期滞留「待确认处理」）。
    /// </summary>
    public async Task CancelDeletionRequestAsync(Guid requestId, CancellationToken ct = default)
    {
        var record = await FindRequestAsync(requestId, ct).ConfigureAwait(false);
        if (record.BackupDeletionInProgress || record.DeletionRequest is null || record.DeletionRequest.Consumed) return;
        BackupState restoredState = record.UserVerifiedAtUtc is not null ? BackupState.UserVerified : BackupState.RetainedUnverified;
        await _store.SaveAsync(record with
        {
            DeletionRequestHistory = ArchiveRequest(record),
            DeletionRequest = null,
            BackupState = record.BackupState == BackupState.DeleteRequested ? restoredState : record.BackupState
        }, record.Revision, ct).ConfigureAwait(false);
    }

    public async Task<BackupDeletionRequest> ConfirmDeletionAsync(Guid requestId, ConfirmationStep step,
        string? confirmationText, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(step)) throw new ArgumentOutOfRangeException(nameof(step));
        var record = await FindRequestAsync(requestId, ct).ConfigureAwait(false);
        var request = record.DeletionRequest!;
        await ValidateOrInvalidateAsync(record, ct).ConfigureAwait(false);
        if (step == ConfirmationStep.First)
        {
            if (request.FirstConfirmedAtUtc is not null || request.SecondConfirmedAtUtc is not null)
                throw new IOException("第一次确认已记录，不能用重复调用代替第二次确认。");
            request = request with { FirstConfirmedAtUtc = DateTimeOffset.UtcNow };
        }
        else
        {
            if (request.FirstConfirmedAtUtc is null || request.SecondConfirmedAtUtc is not null)
                throw new IOException("必须先完成独立的第一次确认，且第二次确认不能重复。");
            if (request.Mode == BackupDeletionMode.Permanent && confirmationText != ExpectedConfirmationName(record))
                throw new IOException("永久删除第二次确认必须准确输入原目录名称（不含备份随机后缀）。");
            request = request with { SecondConfirmedAtUtc = DateTimeOffset.UtcNow, SecondConfirmationText = confirmationText };
        }
        request = request with { TransactionRevision = checked(record.Revision + 1) };
        await _store.SaveAsync(record with { DeletionRequest = request }, record.Revision, ct).ConfigureAwait(false);
        return request;
    }

    public Task<BackupDeletionResult> DeleteAsync(Guid requestId, CancellationToken ct = default) =>
        Task.Run(() => DeleteCoreAsync(requestId, ct), CancellationToken.None);

    /// <summary>
    /// 单次确认窗直达执行入口：一次性完成身份与快照校验、原目录名校验（永久删除）、落盘消费授权并复用本次快照执行回收/删除，
    /// 保留完整防篡改安全契约的同时避免弹窗间连续重复全量扫描目录。
    /// </summary>
    public Task<BackupDeletionResult> ExecuteConfirmedDeletionAsync(
        Guid requestId,
        string? confirmationText,
        CancellationToken ct = default,
        Action<string>? progress = null) =>
        Task.Run(() => ExecuteConfirmedDeletionCoreAsync(requestId, confirmationText, ct, progress), CancellationToken.None);

    private async Task<BackupDeletionResult> ExecuteConfirmedDeletionCoreAsync(
        Guid requestId,
        string? confirmationText,
        CancellationToken ct,
        Action<string>? progress)
    {
        progress?.Invoke("正在核验冻结备份与目录身份…");
        var record = await FindRequestAsync(requestId, ct).ConfigureAwait(false);
        var request = record.DeletionRequest!;
        Snapshot snapshot = await ValidateOrInvalidateAsync(record, ct).ConfigureAwait(false);
        if (request.Mode == BackupDeletionMode.Permanent && confirmationText != ExpectedConfirmationName(record))
            throw new IOException("永久删除确认必须准确核对原目录名称（不含备份随机后缀）。");
        ct.ThrowIfCancellationRequested();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        request = request with
        {
            FirstConfirmedAtUtc = request.FirstConfirmedAtUtc ?? now,
            SecondConfirmedAtUtc = request.SecondConfirmedAtUtc ?? now,
            SecondConfirmationText = confirmationText
        };
        return await ExecuteDeletionWithSnapshotAsync(record, request, snapshot, ct, progress).ConfigureAwait(false);
    }

    private async Task<BackupDeletionResult> DeleteCoreAsync(Guid requestId, CancellationToken ct)
    {
        var record = await FindRequestAsync(requestId, ct).ConfigureAwait(false);
        var request = record.DeletionRequest!;
        if (request.FirstConfirmedAtUtc is null || request.SecondConfirmedAtUtc is null
            || (request.Mode == BackupDeletionMode.Permanent && request.SecondConfirmationText != ExpectedConfirmationName(record)))
            throw new IOException("缺少两次有效确认，不能处理备份。");
        Snapshot snapshot = await ValidateOrInvalidateAsync(record, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return await ExecuteDeletionWithSnapshotAsync(record, request, snapshot, ct, progress: null).ConfigureAwait(false);
    }

    private async Task<BackupDeletionResult> ExecuteDeletionWithSnapshotAsync(
        MigrationTransactionRecord record,
        BackupDeletionRequest request,
        Snapshot snapshot,
        CancellationToken ct,
        Action<string>? progress)
    {
        bool wasPartiallyDeleted = record.BackupState == BackupState.PartiallyDeleted;
        Guid requestId = request.RequestId;
        BackupDeletionResult[] history = record.LastDeletionResult is null ? record.DeletionResultHistory : [.. record.DeletionResultHistory, record.LastDeletionResult];
        request = request with { Consumed = true, ConsumedAtUtc = DateTimeOffset.UtcNow, TransactionRevision = checked(record.Revision + 1) };
        record = await _store.SaveAsync(record with
        {
            DeletionRequest = request, BackupDeletionInProgress = true, BackupState = BackupState.PartiallyDeleted,
            DeletionResultHistory = history,
            LastDeletionResult = new BackupDeletionResult
            {
                RequestId = requestId, TransactionId = record.TransactionId, Status = BackupDeletionStatus.Partial,
                Items = [new BackupDeletionItem(record.BackupPath!, BackupItemOutcome.Retained, "授权已消费，处理中；中断时不得视为完整备份。")]
            }
        }, record.Revision, ct).ConfigureAwait(false);
        var results = new List<BackupDeletionItem>(snapshot.Backup!.Entries.Count);
        var removed = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        var failedItems = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var directories = new Dictionary<string, SafeFileHandle>(StringComparer.OrdinalIgnoreCase);
        string? error = null;
        string? current = null;
        BackupDeletionStatus status = BackupDeletionStatus.Failed;
        try
        {
            ct.ThrowIfCancellationRequested();
            if (request.Mode == BackupDeletionMode.Recycle)
            {
                progress?.Invoke("正在移入系统回收站…");
                var recycled = RecycleBinHelper.MoveDirectoryToRecycleBin(requestId, record.TransactionId, record.BackupPath!, snapshot.Backup!);
                results.AddRange(recycled.Items); error = recycled.Error; status = recycled.Status;
            }
            else
            {
                DirectoryIdentity rootIdentity = snapshot.Backup.RootIdentity;
                string backupRoot = record.BackupPath!;
                // 先核验备份根完整祖先链并锁住全部已冻结普通目录（禁止改名/替换；未知新增内容会让非递归目录删除失败）。
                progress?.Invoke("正在锁定备份目录结构并复核完整性…");
                _identity.RequireSame(backupRoot, rootIdentity);
                foreach (var item in snapshot.Backup.Entries.Values.Where(e => e.IsDirectory).OrderBy(e => Depth(e.RelativePath)))
                {
                    ct.ThrowIfCancellationRequested();
                    current = FullPath(record, item.RelativePath);
                    directories.Add(item.RelativePath, OpenGuardDirect(current, item.Identity, rootIdentity, delete: false));
                }

                // 目录均已锁住后并行复核备份、目标/现网源目录摘要（跨卷只读采集，耗时减半）
                Task<FileManifest> lockedBackupTask = _verification.CaptureAsync(backupRoot, record.VerificationMode, ct);
                Task<FileManifest>? targetTask = request.TargetManifestDigest is not null
                    ? _verification.CaptureAsync(record.TargetPath, record.VerificationMode, ct)
                    : null;
                Task<FileManifest>? liveSourceTask = request.LiveSourceManifestDigest is not null
                    ? _verification.CaptureAsync(record.SourcePath, record.VerificationMode, ct)
                    : null;

                var verifyTasks = new List<Task>(3) { lockedBackupTask };
                if (targetTask is not null) verifyTasks.Add(targetTask);
                if (liveSourceTask is not null) verifyTasks.Add(liveSourceTask);
                await Task.WhenAll(verifyTasks).ConfigureAwait(false);

                RequireDigest(await lockedBackupTask.ConfigureAwait(false), request.ManifestDigest);
                if (targetTask is not null)
                    RequireDigest(await targetTask.ConfigureAwait(false), request.TargetManifestDigest);
                _identity.RequireSame(record.SourcePath, request.SourceIdentity);
                if (liveSourceTask is not null)
                    RequireDigest(await liveSourceTask.ConfigureAwait(false), request.LiveSourceManifestDigest);
                else _identity.RequireSame(record.SourcePath, record.TargetIdentity, true);

                var aclCache = new CopyVerificationService.DeletionAclCache();
                int totalItems = snapshot.Backup.Entries.Count;
                int deletedCount = 0;
                long lastProgressTicks = 0;

                void ReportDeleteProgress(int done)
                {
                    if (progress is null) return;
                    long nowTicks = Environment.TickCount64;
                    long prevTicks = Volatile.Read(ref lastProgressTicks);
                    if (done == totalItems || done % 64 == 0 || nowTicks - prevTicks >= 120)
                    {
                        Volatile.Write(ref lastProgressTicks, nowTicks);
                        int pct = totalItems > 0 ? Math.Min(100, (int)(done * 100L / totalItems)) : 100;
                        progress($"正在永久删除备份：{done:N0} / {totalItems:N0} 项（{pct}%）…");
                    }
                }

                int maxWorkers = SafeFileOperations.ResolveIoWorkerCount(
                    backupRoot,
                    snapshot.Backup.Entries.Count,
                    minBatchForParallel: 32,
                    maxNtfsSsdWorkers: 8,
                    maxOtherSsdWorkers: 6,
                    hddWorkers: 2);

                FileManifestEntry[] fileItems = snapshot.Backup.Entries.Values
                    .Where(e => !e.IsDirectory)
                    .OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                // 小目录保持确定性顺序，大目录（≥32 文件）按存储介质并发删除，兼顾吞吐与首错即时熔断
                if (fileItems.Length < 32 || maxWorkers <= 1)
                {
                    foreach (FileManifestEntry item in fileItems)
                    {
                        ct.ThrowIfCancellationRequested();
                        current = FullPath(record, item.RelativePath);
                        await DeleteEntryAsync(current, backupRoot, rootIdentity, item, record.VerificationMode, aclCache, ct).ConfigureAwait(false);
                        removed.TryAdd(item.RelativePath, 0);
                        results.Add(new BackupDeletionItem(current, BackupItemOutcome.Deleted));
                        ReportDeleteProgress(Interlocked.Increment(ref deletedCount));
                    }
                }
                else
                {
                    var deletedPaths = new ConcurrentBag<string>();
                    using var failCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    Exception? firstError = null;
                    string? firstErrorPath = null;

                    try
                    {
                        await Parallel.ForEachAsync(
                            fileItems,
                            new ParallelOptions { MaxDegreeOfParallelism = maxWorkers, CancellationToken = failCts.Token },
                            async (item, token) =>
                            {
                                string path = FullPath(record, item.RelativePath);
                                try
                                {
                                    await DeleteEntryAsync(path, backupRoot, rootIdentity, item, record.VerificationMode, aclCache, token).ConfigureAwait(false);
                                    removed.TryAdd(item.RelativePath, 0);
                                    deletedPaths.Add(path);
                                    ReportDeleteProgress(Interlocked.Increment(ref deletedCount));
                                }
                                catch (OperationCanceledException) when (!ct.IsCancellationRequested && Volatile.Read(ref firstError) is not null)
                                {
                                    // 已被兄弟任务首个错误触发熔断，不记作额外失败项
                                }
                                catch (Exception ex)
                                {
                                    failedItems.TryAdd(item.RelativePath, ex.Message);
                                    if (Interlocked.CompareExchange(ref firstError, ex, null) is null)
                                    {
                                        Volatile.Write(ref firstErrorPath, path);
                                        try { failCts.Cancel(); } catch { }
                                    }
                                }
                            }).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested && firstError is not null)
                    {
                        // 由首个文件删除错误主动取消剩余批次
                    }

                    foreach (string p in deletedPaths)
                        results.Add(new BackupDeletionItem(p, BackupItemOutcome.Deleted));

                    if (firstError is not null)
                    {
                        current = firstErrorPath;
                        throw firstError;
                    }
                }

                // 自底向上按深度逐层删除空目录；同层兄弟目录互不包含，大层自动并发删除
                var dirGroups = snapshot.Backup.Entries.Values
                    .Where(e => e.IsDirectory)
                    .GroupBy(e => Depth(e.RelativePath))
                    .OrderByDescending(g => g.Key);

                foreach (var group in dirGroups)
                {
                    FileManifestEntry[] levelDirs = group.OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray();
                    if (levelDirs.Length < 16 || maxWorkers <= 1)
                    {
                        foreach (FileManifestEntry item in levelDirs)
                        {
                            ct.ThrowIfCancellationRequested();
                            current = FullPath(record, item.RelativePath);
                            directories.Remove(item.RelativePath, out SafeFileHandle? guard);
                            guard?.Dispose();
                            await DeleteEntryAsync(current, backupRoot, rootIdentity, item, record.VerificationMode, aclCache, ct).ConfigureAwait(false);
                            removed.TryAdd(item.RelativePath, 0);
                            results.Add(new BackupDeletionItem(current, BackupItemOutcome.Deleted));
                            ReportDeleteProgress(Interlocked.Increment(ref deletedCount));
                        }
                    }
                    else
                    {
                        foreach (FileManifestEntry item in levelDirs)
                        {
                            directories.Remove(item.RelativePath, out SafeFileHandle? guard);
                            guard?.Dispose();
                        }

                        var deletedDirs = new ConcurrentBag<string>();
                        using var failCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        Exception? firstError = null;
                        string? firstErrorPath = null;

                        try
                        {
                            await Parallel.ForEachAsync(
                                levelDirs,
                                new ParallelOptions { MaxDegreeOfParallelism = maxWorkers, CancellationToken = failCts.Token },
                                async (item, token) =>
                                {
                                    string path = FullPath(record, item.RelativePath);
                                    try
                                    {
                                        await DeleteEntryAsync(path, backupRoot, rootIdentity, item, record.VerificationMode, aclCache, token).ConfigureAwait(false);
                                        removed.TryAdd(item.RelativePath, 0);
                                        deletedDirs.Add(path);
                                        ReportDeleteProgress(Interlocked.Increment(ref deletedCount));
                                    }
                                    catch (OperationCanceledException) when (!ct.IsCancellationRequested && Volatile.Read(ref firstError) is not null)
                                    {
                                    }
                                    catch (Exception ex)
                                    {
                                        failedItems.TryAdd(item.RelativePath, ex.Message);
                                        if (Interlocked.CompareExchange(ref firstError, ex, null) is null)
                                        {
                                            Volatile.Write(ref firstErrorPath, path);
                                            try { failCts.Cancel(); } catch { }
                                        }
                                    }
                                }).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested && firstError is not null)
                        {
                        }

                        foreach (string p in deletedDirs)
                            results.Add(new BackupDeletionItem(p, BackupItemOutcome.Deleted));

                        if (firstError is not null)
                        {
                            current = firstErrorPath;
                            throw firstError;
                        }
                    }
                }
                status = BackupDeletionStatus.Deleted;
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            if (failedItems.IsEmpty)
            {
                if (current is not null) results.Add(new BackupDeletionItem(current, BackupItemOutcome.Failed, ex.Message));
            }
            else
            {
                foreach (var pair in failedItems)
                    results.Add(new BackupDeletionItem(FullPath(record, pair.Key), BackupItemOutcome.Failed, pair.Value));
            }
            status = BackupDeletionStatus.Partial;
            if (removed.IsEmpty)
            {
                try
                {
                    var remaining = await _verification.CaptureAsync(record.BackupPath!, record.VerificationMode, CancellationToken.None).ConfigureAwait(false);
                    if (CopyVerificationService.Fingerprint(remaining, true) == request.ManifestDigest) status = BackupDeletionStatus.Failed;
                }
                catch (Exception inspectionError) { error += $"；无法确认副本完整性：{inspectionError.Message}"; }
            }
            foreach (var item in snapshot.Backup!.Entries)
            {
                string path = FullPath(record, item.Key);
                if (!removed.ContainsKey(item.Key) && !failedItems.ContainsKey(item.Key) && path != current)
                    results.Add(new BackupDeletionItem(path, BackupItemOutcome.Retained, "已停止，不重试剩余对象。"));
            }
        }
        finally
        {
            foreach (var handle in directories.Values) handle.Dispose();
        }
        progress?.Invoke("正在保存处理结果…");
        var result = new BackupDeletionResult
        {
            RequestId = requestId, TransactionId = record.TransactionId, Status = status,
            Items = results.ToArray(), Error = error, CompletedAtUtc = DateTimeOffset.UtcNow
        };
        BackupState state = status switch
        {
            BackupDeletionStatus.Deleted => BackupState.Deleted,
            BackupDeletionStatus.Recycled => BackupState.Recycled,
            BackupDeletionStatus.Partial => BackupState.PartiallyDeleted,
            _ => wasPartiallyDeleted ? BackupState.PartiallyDeleted : BackupState.DeleteFailed
        };
        try
        {
            await _store.SaveAsync(record with
            {
                BackupDeletionInProgress = false, BackupState = state, LastDeletionResult = result, LastError = error
            }, record.Revision, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception writeError)
        {
            result = result with { Status = BackupDeletionStatus.Partial, Error = $"{error}；结果未能持久化：{writeError.Message}；授权已消费，按处理中/不完整处理，禁止重试。" };
        }
        return result;
    }

    private async Task DeleteEntryAsync(
        string path,
        string root,
        DirectoryIdentity rootIdentity,
        FileManifestEntry expected,
        VerificationMode mode,
        CopyVerificationService.DeletionAclCache aclCache,
        CancellationToken ct)
    {
        bool isReadOnly = (expected.Attributes & FileAttributes.ReadOnly) != 0;
        using (SafeFileHandle handle = OpenGuardDirect(path, expected.Identity, rootIdentity, delete: true, writeAttributes: isReadOnly))
        {
            FileManifestEntry actual = await _verification.CaptureDeletionEntryFromHandleAsync(
                handle, path, root, rootIdentity, mode, aclCache, ct).ConfigureAwait(false);
            if (!CopyVerificationService.SameEntry(expected, actual, identity: true, writeTime: !expected.IsDirectory))
                throw new IOException($"对象元数据或内容已变化，停止删除：{path}");
            ct.ThrowIfCancellationRequested();
            MarkHandleForDeletion(handle, path, actual.Attributes);
        }
        if (_identity.ReadDirectIfExists(path) is not null) throw new IOException($"删除尚未完成，停止后续操作：{path}");
    }

    internal static void MarkHandleForDeletion(SafeFileHandle handle, string path, FileAttributes currentAttributes)
    {
        bool isReadOnly = (currentAttributes & FileAttributes.ReadOnly) != 0;
        if (isReadOnly)
        {
            // 优先使用 Win10+ NTFS 原生 FileDispositionInfoEx 忽略只读属性（如 .git/objects 只读包文件），
            // 失败时在同一已核对句柄上清除 ReadOnly 属性后回退 FileDispositionInfo，全程保持防篡改句柄锁。
            var dispositionEx = new DispositionEx { Flags = FileDispositionDelete | FileDispositionIgnoreReadOnlyAttribute };
            if (SetFileInformationByHandle(handle, FileDispositionInfoExClass, ref dispositionEx, (uint)Marshal.SizeOf<DispositionEx>()))
                return;

            uint clearedAttributes = (uint)(currentAttributes & ~FileAttributes.ReadOnly);
            if (clearedAttributes == 0) clearedAttributes = FileAttributeNormal;
            var basicInfo = new FileBasicInfo { FileAttributes = clearedAttributes };
            SetFileInformationByHandle(handle, FileBasicInfoClass, ref basicInfo, (uint)Marshal.SizeOf<FileBasicInfo>());
        }

        var disposition = new Disposition { Delete = true };
        if (!SetFileInformationByHandle(handle, FileDispositionInfoClass, ref disposition, (uint)Marshal.SizeOf<Disposition>()))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"不能按已核对句柄删除：{path}");
    }

    private SafeFileHandle OpenGuardDirect(
        string path,
        DirectoryIdentity expected,
        DirectoryIdentity rootIdentity,
        bool delete,
        bool writeAttributes = false)
    {
        MigrationRuntime.AssertDataPath(path);
        uint access = 0x80U | (delete ? 0x10000U : 0U) | (writeAttributes ? 0x100U : 0U);
        SafeFileHandle handle = CreateFileW(@"\\?\" + path, access, 1,
            IntPtr.Zero, 3, 0x02200000U, IntPtr.Zero);
        if (handle.IsInvalid && writeAttributes && Marshal.GetLastWin32Error() == 5)
        {
            handle.Dispose();
            handle = CreateFileW(@"\\?\" + path, 0x80U | (delete ? 0x10000U : 0U), 1,
                IntPtr.Zero, 3, 0x02200000U, IntPtr.Zero);
        }
        if (handle.IsInvalid)
        {
            int code = Marshal.GetLastWin32Error(); handle.Dispose();
            throw new Win32Exception(code, $"不能锁定已登记对象：{path}");
        }
        try
        {
            var (actual, _, _, _, _) = _identity.ReadMetadataFromHandle(
                handle, path, rootIdentity.VolumeGuid, rootIdentity.VolumeSerial, followLink: false);
            if (actual != expected)
                throw new IOException($"路径身份不符：{path}");
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private SafeFileHandle OpenGuard(string path, DirectoryIdentity expected, bool delete, bool writeAttributes = false)
    {
        MigrationRuntime.AssertDataPath(path);
        uint access = 0x80U | (delete ? 0x10000U : 0U) | (writeAttributes ? 0x100U : 0U);
        SafeFileHandle handle = CreateFileW(@"\\?\" + path, access, 1,
            IntPtr.Zero, 3, 0x02200000U, IntPtr.Zero);
        if (handle.IsInvalid && writeAttributes && Marshal.GetLastWin32Error() == 5)
        {
            handle.Dispose();
            handle = CreateFileW(@"\\?\" + path, 0x80U | (delete ? 0x10000U : 0U), 1,
                IntPtr.Zero, 3, 0x02200000U, IntPtr.Zero);
        }
        if (handle.IsInvalid)
        {
            int code = Marshal.GetLastWin32Error(); handle.Dispose();
            throw new Win32Exception(code, $"不能锁定已登记对象：{path}");
        }
        try { _identity.RequireSame(path, expected); return handle; }
        catch { handle.Dispose(); throw; }
    }

    private async Task<Snapshot> ValidateOrInvalidateAsync(MigrationTransactionRecord record, CancellationToken ct)
    {
        var request = record.DeletionRequest ?? throw new IOException("删除请求缺失。");
        bool resumePartial = record.BackupState == BackupState.PartiallyDeleted;
        try
        {
            if (request.Consumed || request.TransactionId != record.TransactionId || request.TransactionRevision != record.Revision
                || record.UserVerifiedAtUtc is null || !Enum.IsDefined(request.Mode))
                throw new IOException("删除请求已消费、状态已变化或尚未用户验证。");
            Snapshot snapshot = await SnapshotAsync(record, true, ct, allowResumePartial: resumePartial).ConfigureAwait(false);
            if (request.BackupIdentity != record.BackupIdentity || request.TargetIdentity != record.TargetIdentity
                || request.SourceIdentity != snapshot.SourceIdentity)
                throw new IOException("请求冻结的实体身份已经变化。");
            RequireDigest(snapshot.Backup!, request.ManifestDigest);
            if (snapshot.Target is not null) RequireDigest(snapshot.Target, request.TargetManifestDigest);
            else if (request.TargetManifestDigest is not null) throw new IOException("目标实体状态已经变化。");
            if (snapshot.Source is not null) RequireDigest(snapshot.Source, request.LiveSourceManifestDigest);
            else if (request.LiveSourceManifestDigest is not null) throw new IOException("源实体类型已经变化。");
            return snapshot;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !request.Consumed)
        {
            var current = await LoadAsync(record.TransactionId, CancellationToken.None).ConfigureAwait(false);
            if (current.DeletionRequest?.RequestId == request.RequestId && !current.BackupDeletionInProgress)
                await _store.SaveAsync(current with
                {
                    DeletionRequest = current.DeletionRequest with { Consumed = true, ConsumedAtUtc = DateTimeOffset.UtcNow },
                    UserVerifiedAtUtc = current.BackupState == BackupState.PartiallyDeleted ? current.UserVerifiedAtUtc : null,
                    BackupState = current.BackupState == BackupState.PartiallyDeleted ? BackupState.PartiallyDeleted : BackupState.DeleteFailed,
                    LastError = $"删除请求已失效：{ex.Message}"
                }, current.Revision, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<Snapshot> SnapshotAsync(
        MigrationTransactionRecord record,
        bool deletion,
        CancellationToken ct,
        MigrationTransactionRecord[]? preloadedRecords = null,
        bool allowResumePartial = false)
    {
        if (record.Stage != MigrationStage.AwaitingUserVerification || record.BackupDeletionInProgress || record.VerificationSummary?.IsMatch != true)
            throw new IOException("事务未技术完成或仍在处理中，不能授权备份操作。");
        MigrationTransactionRecord[] allRecords = preloadedRecords ?? await _store.ReadAllAsync(ct).ConfigureAwait(false);
        MigrationTransactionRecord? supersedingRestore = FindSupersedingRestore(record, allRecords);
        bool supersededByRestore = supersedingRestore is not null;
        bool restoreTargetBackup = IsRestoreTargetBackup(record);

        MigrationRuntime.AssertDataPath(record.SourcePath, allowLink: record.Mode != MigrationMode.Restore && !supersededByRestore);
        MigrationRuntime.AssertDataPath(record.TargetPath);
        _identity.RequireSame(Path.GetDirectoryName(record.SourcePath)!, record.SourceParentIdentity);
        _identity.RequireSame(Path.GetDirectoryName(record.TargetPath)!, record.TargetParentIdentity);
        Task<FileManifest>? targetTask = null;
        if (!restoreTargetBackup && !supersededByRestore)
        {
            _identity.RequireSame(record.TargetPath, record.TargetIdentity);
            targetTask = _verification.CaptureAsync(record.TargetPath, record.VerificationMode, ct);
        }
        Task<FileManifest>? sourceTask = null;
        DirectoryIdentity live;
        if (record.Mode == MigrationMode.Restore)
        {
            _identity.RequireSame(record.SourcePath, record.StagingIdentity);
            live = record.StagingIdentity!;
            sourceTask = _verification.CaptureAsync(record.SourcePath, record.VerificationMode, ct);
        }
        else if (supersededByRestore)
        {
            // 该历史迁移已被后续已完成还原事务替代：原路径现为还原后的实体目录，校验还原实目录与旧源盘备份身份即可。
            _identity.RequireSame(record.SourcePath, supersedingRestore!.StagingIdentity);
            live = supersedingRestore.StagingIdentity!;
            sourceTask = _verification.CaptureAsync(record.SourcePath, record.VerificationMode, ct);
        }
        else
        {
            _identity.RequireSame(record.SourcePath, record.LinkIdentity);
            _identity.RequireSame(record.SourcePath, record.TargetIdentity, true);
            live = record.LinkIdentity!;
        }
        Task<FileManifest>? backupTask = null;
        if (record.BackupPath is not null && record.BackupState is not (BackupState.Deleted or BackupState.Recycled))
        {
            MigrationRuntime.AssertDataPath(record.BackupPath);
            _identity.RequireSame(record.BackupPath, record.BackupIdentity);
            backupTask = _verification.CaptureAsync(record.BackupPath, record.VerificationMode, ct);
        }

        // target / source / backup 彼此独立且只读（通常位于不同卷），并行采集可将每次双确认弹窗前等待时间减半
        var captureTasks = new List<Task>(3);
        if (targetTask is not null) captureTasks.Add(targetTask);
        if (sourceTask is not null) captureTasks.Add(sourceTask);
        if (backupTask is not null) captureTasks.Add(backupTask);
        if (captureTasks.Count > 0)
        {
            await Task.WhenAll(captureTasks).ConfigureAwait(false);
        }
        FileManifest? target = targetTask is null ? null : await targetTask.ConfigureAwait(false);
        FileManifest? source = sourceTask is null ? null : await sourceTask.ConfigureAwait(false);
        FileManifest? backup = backupTask is null ? null : await backupTask.ConfigureAwait(false);
        if (deletion)
        {
            bool resumingPartial = allowResumePartial && record.BackupState == BackupState.PartiallyDeleted;
            if (record.BackupPath is null || backup is null || record.BackupIdentity is null
                || record.BackupState is BackupState.Missing or BackupState.IdentityChanged
                || (!resumingPartial && record.BackupState == BackupState.PartiallyDeleted))
                throw new IOException("没有可授权处理的完整原始备份。");
            string expectedBackupPath = (record.Mode == MigrationMode.Restore ? record.TargetPath : record.SourcePath)
                + ".bak_" + record.TransactionId.ToString("D");
            if (record.BackupPath != expectedBackupPath)
                throw new IOException("备份位置与本事务意图不符，不能按目录名认领。");
            if (resumingPartial)
            {
                RequireRemainingSubsetOfPartialHistory(record, backup);
            }
            else
            {
                RequireDigest(backup, record.BackupManifestDigest);
            }
            foreach (var other in allRecords)
                if (MigrationTransactionStore.ReferencesBackup(record, other, _identity))
                    throw new IOException($"备份仍被其他事务使用：{MigrationTransactionStore.FormatConflictTarget(other)}");
        }
        return new Snapshot(backup, target, source, live);
    }

    internal static void RequireRemainingSubsetOfPartialHistory(MigrationTransactionRecord record, FileManifest remainingBackup)
    {
        BackupDeletionResult? last = record.LastDeletionResult;
        if (last is null || last.Items.Length == 0)
            throw new IOException("缺少部分删除的逐项记录，无法核验剩余备份范围。");

        string normalizedRoot = PathIdentityService.Normalize(record.BackupPath!);
        // 兼容执行中途异常中断、仅落盘根占位记录的极端场景（根身份已由 BackupIdentity 核验且无重解析点）。
        if (last.Items.Length == 1
            && last.Items[0].Outcome == BackupItemOutcome.Retained
            && PathIdentityService.Normalize(last.Items[0].Path).Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            return;

        var allowedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { normalizedRoot };
        foreach (BackupDeletionItem item in last.Items)
        {
            if (item.Outcome is BackupItemOutcome.Failed or BackupItemOutcome.Retained or BackupItemOutcome.Unsupported)
                allowedPaths.Add(PathIdentityService.Normalize(item.Path));
        }

        foreach (string relative in remainingBackup.Entries.Keys)
        {
            string full = PathIdentityService.Normalize(FullPath(record, relative));
            if (!allowedPaths.Contains(full))
                throw new IOException($"部分删除备份中发现未登记的新增对象，已拒绝继续删除：{full}");
        }
    }

    private async Task<MigrationTransactionRecord> FindRequestAsync(Guid requestId, CancellationToken ct)
    {
        if (requestId == Guid.Empty) throw new ArgumentException("请求 ID 不能为空。", nameof(requestId));
        return (await _store.ReadAllAsync(ct).ConfigureAwait(false)).SingleOrDefault(r => r.DeletionRequest?.RequestId == requestId)
            ?? throw new IOException("删除请求不存在或已被新请求取代。");
    }

    private async Task<MigrationTransactionRecord> LoadAsync(Guid id, CancellationToken ct) =>
        await _store.LoadAsync(id, ct).ConfigureAwait(false) ?? throw new IOException("事务记录缺失，不能认领备份。");

    private static BackupDeletionRequest[] ArchiveRequest(MigrationTransactionRecord record) => record.DeletionRequest is null
        ? record.DeletionRequestHistory : [.. record.DeletionRequestHistory, record.DeletionRequest];

    private static void RequireDigest(FileManifest manifest, string? digest)
    {
        if (digest is null || CopyVerificationService.Fingerprint(manifest, true) != digest)
            throw new IOException("集合与持久化基线或冻结请求不同；未授予删除权限。");
    }

    private static int Depth(string relative) => relative.Length == 0 ? -1 : relative.Count(c => c == '\\');
    private static string FullPath(MigrationTransactionRecord record, string relative) => relative.Length == 0
        ? record.BackupPath! : Path.Combine(record.BackupPath!, relative);

    private const int FileBasicInfoClass = 0;
    private const int FileDispositionInfoClass = 4;
    private const int FileDispositionInfoExClass = 21;
    private const uint FileDispositionDelete = 0x00000001U;
    private const uint FileDispositionIgnoreReadOnlyAttribute = 0x00000010U;
    private const uint FileAttributeNormal = 0x00000080U;

    [StructLayout(LayoutKind.Sequential)]
    private struct Disposition { [MarshalAs(UnmanagedType.U1)] public bool Delete; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DispositionEx { public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasicInfo
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref Disposition information, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref DispositionEx information, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref FileBasicInfo information, uint size);
}

using System.Buffers;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using MigrationCore.Models;
using MigrationCore.Services.Scanning;

namespace MigrationCore.Services;

/// <summary>用户验证、冻结请求与两次确认都在后台核验；界面不能直接授予删除权限。</summary>
public sealed class BackupManagementService
{
    internal const int MaxPersistedDeletionItems = 2000;
    internal const string FoldedRetainedMarker = "[已折叠剩余清单]";
    internal const string FoldedRemainingDigestTag = "[剩余范围摘要:v1:";
    private const int MaxPersistedHistoryEntries = 16;
    private const int MaxPersistedHistoryItems = 64;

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

    /// <summary>
    /// 查找已替代当前还原记录的后续已完成迁移事务（按源路径与还原实目录物理身份精确绑定）。
    /// 避免再次迁移后再去清理旧还原备份刷新旧还原记录的 UpdatedAtUtc 时，反向覆盖新迁移状态。
    /// </summary>
    public static MigrationTransactionRecord? FindSupersedingMigration(
        MigrationTransactionRecord record,
        IEnumerable<MigrationTransactionRecord> allRecords)
    {
        if (record.Mode != MigrationMode.Restore || record.StagingIdentity is null) return null;
        return allRecords
            .Where(other => other.TransactionId != record.TransactionId
                && other.Mode == MigrationMode.Migrate
                && other.Stage == MigrationStage.AwaitingUserVerification
                && other.SourceIdentity == record.StagingIdentity
                && other.SourcePath.Equals(record.SourcePath, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(other => other.UpdatedAtUtc)
            .ThenByDescending(other => other.Revision)
            .FirstOrDefault();
    }

    /// <summary>
    /// 判断指定事务是否已被后续物理身份链上的反向已完成事务替代。
    /// </summary>
    public static bool IsSupersededByLaterLifecycle(
        MigrationTransactionRecord record,
        IReadOnlyCollection<MigrationTransactionRecord> allRecords) =>
        record.Mode == MigrationMode.Restore
            ? FindSupersedingMigration(record, allRecords) is not null
            : FindSupersedingRestore(record, allRecords) is not null;

    /// <summary>
    /// 从同一源路径的历史事务中选出最新有效记录，优先排除已被后续反向事务替代的旧记录。
    /// </summary>
    public static MigrationTransactionRecord? SelectLatestEffectiveForSource(
        IEnumerable<MigrationTransactionRecord> allRecords,
        string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return null;
        var list = allRecords as IReadOnlyCollection<MigrationTransactionRecord> ?? allRecords.ToArray();
        var matched = list
            .Where(r => r.SourcePath.Equals(sourcePath, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matched.Length == 0 ? null : SelectLatestEffectiveRecord(matched, list);
    }

    /// <summary>
    /// 从已按源路径分组的事务集合中选出最新有效记录，避免事后清理旧备份刷新 UpdatedAtUtc 顶替新状态。
    /// </summary>
    public static MigrationTransactionRecord SelectLatestEffectiveRecord(
        IEnumerable<MigrationTransactionRecord> groupRecords,
        IReadOnlyCollection<MigrationTransactionRecord> allRecords)
    {
        var group = groupRecords as IReadOnlyList<MigrationTransactionRecord> ?? groupRecords.ToArray();
        var effective = group
            .Where(r => !IsSupersededByLaterLifecycle(r, allRecords))
            .ToArray();
        var pool = effective.Length > 0 ? effective : group;
        return pool
            .OrderByDescending(r => r.UpdatedAtUtc)
            .ThenByDescending(r => r.Revision)
            .First();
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
        progress?.Invoke("正在锁定备份目录并核验冻结快照…");
        var record = await FindRequestAsync(requestId, ct).ConfigureAwait(false);
        var request = record.DeletionRequest!;
        if (request.Mode == BackupDeletionMode.Permanent && confirmationText != ExpectedConfirmationName(record))
        {
            await ValidateOrInvalidateAsync(record, ct).ConfigureAwait(false);
            throw new IOException("永久删除确认必须准确核对原目录名称（不含备份随机后缀）。");
        }
        var (snapshot, lockedDirectories) = await ValidateAndLockIfPermanentAsync(record, ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            request = request with
            {
                FirstConfirmedAtUtc = request.FirstConfirmedAtUtc ?? now,
                SecondConfirmedAtUtc = request.SecondConfirmedAtUtc ?? now,
                SecondConfirmationText = confirmationText
            };
            return await ExecuteDeletionWithSnapshotAsync(record, request, snapshot, lockedDirectories, ct, progress).ConfigureAwait(false);
        }
        catch
        {
            DisposeHandles(lockedDirectories);
            throw;
        }
    }

    private async Task<BackupDeletionResult> DeleteCoreAsync(Guid requestId, CancellationToken ct)
    {
        var record = await FindRequestAsync(requestId, ct).ConfigureAwait(false);
        var request = record.DeletionRequest!;
        if (request.FirstConfirmedAtUtc is null || request.SecondConfirmedAtUtc is null
            || (request.Mode == BackupDeletionMode.Permanent && request.SecondConfirmationText != ExpectedConfirmationName(record)))
            throw new IOException("缺少两次有效确认，不能处理备份。");
        var (snapshot, lockedDirectories) = await ValidateAndLockIfPermanentAsync(record, ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            return await ExecuteDeletionWithSnapshotAsync(record, request, snapshot, lockedDirectories, ct, progress: null).ConfigureAwait(false);
        }
        catch
        {
            DisposeHandles(lockedDirectories);
            throw;
        }
    }

    private async Task<BackupDeletionResult> ExecuteDeletionWithSnapshotAsync(
        MigrationTransactionRecord record,
        BackupDeletionRequest request,
        Snapshot snapshot,
        Dictionary<string, SafeFileHandle>? preLockedDirectories,
        CancellationToken ct,
        Action<string>? progress)
    {
        bool wasPartiallyDeleted = record.BackupState == BackupState.PartiallyDeleted;
        Guid requestId = request.RequestId;
        BackupDeletionResult[] rawHistory = record.LastDeletionResult is null
            ? record.DeletionResultHistory
            : [.. record.DeletionResultHistory, record.LastDeletionResult];
        BackupDeletionResult[] compactedHistory = CompactHistoryForPersistence(rawHistory, record.BackupPath!);
        request = request with { Consumed = true, ConsumedAtUtc = DateTimeOffset.UtcNow, TransactionRevision = checked(record.Revision + 1) };
        record = await _store.SaveAsync(record with
        {
            DeletionRequest = request, BackupDeletionInProgress = true, BackupState = BackupState.PartiallyDeleted,
            DeletionResultHistory = compactedHistory,
            LastDeletionResult = new BackupDeletionResult
            {
                RequestId = requestId, TransactionId = record.TransactionId, Status = BackupDeletionStatus.Partial,
                Items = [new BackupDeletionItem(record.BackupPath!, BackupItemOutcome.Retained, "授权已消费，处理中；中断时不得视为完整备份。")]
            }
        }, record.Revision, ct).ConfigureAwait(false);
        var results = new List<BackupDeletionItem>(snapshot.Backup!.Entries.Count);
        var removed = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        var failedItems = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var directories = preLockedDirectories ?? new Dictionary<string, SafeFileHandle>(StringComparer.OrdinalIgnoreCase);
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
                results.AddRange(recycled.Items);
                error = recycled.Error;
                status = recycled.Status;
            }
            else
            {
                // 删除前逐项 ACL/ADS 复核需要 READ_CONTROL + ACCESS_SYSTEM_SECURITY，一次性启用 SeSecurityPrivilege 后并发复用。
                using SafeAccessTokenHandle securityToken = CopyVerificationService.CreateSecurityPrivilegeToken();
                var ctx = new PermanentDeletionContext(
                    record, snapshot.Backup, directories, preLockedDirectories is not null, securityToken,
                    results, removed, failedItems, progress, ct);
                try
                {
                    await ExecutePermanentDeletionTreeAsync(ctx).ConfigureAwait(false);
                    status = BackupDeletionStatus.Deleted;
                }
                catch
                {
                    current = ctx.CurrentPath;
                    throw;
                }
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
            DisposeHandles(directories);
        }
        progress?.Invoke("正在保存处理结果…");
        var rawResult = new BackupDeletionResult
        {
            RequestId = requestId, TransactionId = record.TransactionId, Status = status,
            Items = results.ToArray(), Error = error, CompletedAtUtc = DateTimeOffset.UtcNow
        };
        BackupDeletionResult persistedResult = CompactResultForPersistence(rawResult, record.BackupPath!);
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
                BackupDeletionInProgress = false, BackupState = state, LastDeletionResult = persistedResult, LastError = error
            }, record.Revision, CancellationToken.None).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // 极端超长路径导致默认上限仍超过 4 MB 快照阈值时，自动降级为极简根摘要重试落盘，杜绝 BackupDeletionInProgress 永久卡死
            try
            {
                BackupDeletionResult ultraCompact = CompactResultForPersistence(rawResult, record.BackupPath!, maxPersistedItems: 16);
                await _store.SaveAsync(record with
                {
                    BackupDeletionInProgress = false,
                    BackupState = state,
                    DeletionResultHistory = CompactHistoryForPersistence(record.DeletionResultHistory, record.BackupPath!),
                    LastDeletionResult = ultraCompact,
                    LastError = error
                }, record.Revision, CancellationToken.None).ConfigureAwait(false);
                persistedResult = ultraCompact;
            }
            catch (Exception writeError)
            {
                persistedResult = persistedResult with { Status = BackupDeletionStatus.Partial, Error = $"{error}；结果未能持久化：{writeError.Message}；授权已消费，按处理中/不完整处理，禁止重试。" };
            }
        }
        catch (Exception writeError)
        {
            persistedResult = persistedResult with { Status = BackupDeletionStatus.Partial, Error = $"{error}；结果未能持久化：{writeError.Message}；授权已消费，按处理中/不完整处理，禁止重试。" };
        }

        // 还原备份彻底清理并落盘后，自动裁剪目标盘上由工具镜像生成的多层空父目录（保守保留统一迁移根目录与非空祖先）。
        if (state is BackupState.Deleted or BackupState.Recycled
            && persistedResult.Status is BackupDeletionStatus.Deleted or BackupDeletionStatus.Recycled
            && IsRestoreTargetBackup(record))
        {
            await PruneEmptyRestoreAncestorsBestEffortAsync(record).ConfigureAwait(false);
        }

        return persistedResult;
    }

    /// <summary>
    /// 明确还原备份清理后允许向上裁剪空父目录的绝对停手根目录（该目录本身永不删除）：
    /// 1. 路径包含工具标准盘符镜像段（如 C_Drive）：
    ///    - 若形式为 ...\MigratedData\{appId}\C_Drive\...，停在 MigratedData（允许清掉已空的 C_Drive 与 appId）；
    ///    - 否则停在 {X}_Drive 的直接父目录（如 D:\MigratedData 或自定义根目录 E:\MyArchive，保留该根目录本身）；
    /// 2. 不含盘符镜像段但位于 MigratedData 根目录之下：停在 MigratedData；
    /// 3. 其他用户自定义目录结构：返回 null（保守不删除用户自建父目录）。
    /// </summary>
    public static string? ResolveRestoreEmptyPruneStopRoot(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return null;

        string normalized;
        try { normalized = PathIdentityService.Normalize(targetPath); }
        catch { return null; }

        string? root = Path.GetPathRoot(normalized);
        if (string.IsNullOrWhiteSpace(root)) return null;

        string relative = normalized.Length > root.Length
            ? normalized[root.Length..].Trim('\\')
            : string.Empty;
        if (string.IsNullOrEmpty(relative)) return null;

        string[] segments = relative.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        int driveTagIndex = FindLastDriveMirrorSegmentIndex(segments);
        if (driveTagIndex >= 0)
        {
            if (driveTagIndex == 0)
            {
                return PathIdentityService.Normalize(root);
            }

            // 识别 ...\MigratedData\{appId}\C_Drive\... 模式，停在 MigratedData 以顺带清理空的 appId 层
            int stopSegmentCount = driveTagIndex >= 2
                && segments[driveTagIndex - 2].Equals("MigratedData", StringComparison.OrdinalIgnoreCase)
                ? driveTagIndex - 1
                : driveTagIndex;
            return CombineRootSegments(root, segments, stopSegmentCount);
        }

        for (int i = segments.Length - 2; i >= 0; i--)
        {
            if (segments[i].Equals("MigratedData", StringComparison.OrdinalIgnoreCase))
            {
                return CombineRootSegments(root, segments, i + 1);
            }
        }

        return null;
    }

    internal static IReadOnlyList<string> PruneEmptyRestoreAncestors(
        MigrationTransactionRecord record,
        IReadOnlyCollection<MigrationTransactionRecord> allRecords,
        Safety.SafetyPolicyEnvironment? safetyEnvironment = null)
    {
        if (!IsRestoreTargetBackup(record) || string.IsNullOrWhiteSpace(record.BackupPath))
        {
            return [];
        }

        string? stopRoot = ResolveRestoreEmptyPruneStopRoot(record.TargetPath);
        string? startDir = Path.GetDirectoryName(record.BackupPath);
        if (string.IsNullOrWhiteSpace(stopRoot) || string.IsNullOrWhiteSpace(startDir))
        {
            return [];
        }

        string[] protectedPaths = CollectActiveOrLiveTransactionPaths(record.TransactionId, allRecords);
        return SafeFileOperations.PruneEmptyManagedAncestorDirectories(
            startDir,
            stopRoot,
            candidate => IsAncestorOfAnyPath(candidate, protectedPaths),
            safetyEnvironment);
    }

    private async Task PruneEmptyRestoreAncestorsBestEffortAsync(MigrationTransactionRecord record)
    {
        try
        {
            IReadOnlyList<MigrationTransactionRecord> allRecords = await _store.ReadAllAsync(CancellationToken.None).ConfigureAwait(false);
            PruneEmptyRestoreAncestors(record, allRecords);
        }
        catch
        {
            // 尽力而为收尾，绝不影响已完成的备份删除主流程
        }
    }

    private static int FindLastDriveMirrorSegmentIndex(string[] segments)
    {
        // 只匹配作为父级中间目录的盘符镜像段（如 C_Drive），不把最后一级被迁移目标目录名误判为镜像段
        for (int i = segments.Length - 2; i >= 0; i--)
        {
            string seg = segments[i];
            if (seg.Length == 7
                && char.IsAsciiLetter(seg[0])
                && seg.AsSpan(1).Equals("_Drive", StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    private static string CombineRootSegments(string root, string[] segments, int count)
    {
        string path = root;
        for (int i = 0; i < count; i++)
        {
            path = Path.Combine(path, segments[i]);
        }
        return PathIdentityService.Normalize(path);
    }

    private static string[] CollectActiveOrLiveTransactionPaths(
        Guid completedTransactionId,
        IReadOnlyCollection<MigrationTransactionRecord> allRecords)
    {
        var paths = new List<string>();
        foreach (MigrationTransactionRecord other in allRecords)
        {
            if (other.TransactionId == completedTransactionId) continue;

            if (other.IsActive || other.BackupDeletionInProgress)
            {
                AddNormalizedIfPresent(paths, other.SourcePath);
                AddNormalizedIfPresent(paths, other.TargetPath);
                AddNormalizedIfPresent(paths, other.BackupPath);
                AddNormalizedIfPresent(paths, other.StagingPath);
                AddNormalizedIfPresent(paths, other.ProbePath);
                continue;
            }

            if (other.BackupPath is not null
                && other.BackupState is not (BackupState.Deleted or BackupState.Recycled))
            {
                AddNormalizedIfPresent(paths, other.BackupPath);
            }

            if (other.Stage == MigrationStage.AwaitingUserVerification
                && other.Mode != MigrationMode.Restore
                && !IsSupersededByLaterLifecycle(other, allRecords))
            {
                AddNormalizedIfPresent(paths, other.TargetPath);
            }
        }
        return paths.ToArray();
    }

    private static void AddNormalizedIfPresent(List<string> list, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { list.Add(PathIdentityService.Normalize(path)); }
        catch { }
    }

    private static bool IsAncestorOfAnyPath(string directoryPath, string[] protectedPaths)
    {
        string trimmedDir = directoryPath.TrimEnd('\\');
        string prefix = trimmedDir + "\\";
        foreach (string p in protectedPaths)
        {
            string trimmed = p.TrimEnd('\\');
            if (trimmed.Equals(trimmedDir, StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    internal static BackupDeletionResult CompactResultForPersistence(
        BackupDeletionResult result,
        string backupRoot,
        int maxPersistedItems = MaxPersistedDeletionItems)
    {
        if (result.Items.Length <= maxPersistedItems) return result;

        if (result.Status is BackupDeletionStatus.Deleted or BackupDeletionStatus.Recycled)
        {
            BackupItemOutcome outcome = result.Status == BackupDeletionStatus.Deleted
                ? BackupItemOutcome.Deleted
                : BackupItemOutcome.Recycled;
            string action = result.Status == BackupDeletionStatus.Deleted ? "永久删除" : "移入回收站";
            return result with
            {
                Items =
                [
                    new BackupDeletionItem(
                        backupRoot,
                        outcome,
                        $"已完成全部 {result.Items.Length:N0} 项{action}（为满足事务快照 4 MB 容量上限已自动折叠逐项清单）。")
                ]
            };
        }

        int succeededCount = 0;
        int failedCount = 0;
        int retainedCount = 0;
        var nonSucceeded = new List<BackupDeletionItem>(Math.Min(result.Items.Length, maxPersistedItems + 1));
        var remainingPaths = new List<string>(Math.Min(result.Items.Length, 64 * 1024));
        var failedOnly = new List<BackupDeletionItem>(Math.Min(512, maxPersistedItems));
        int maxFailedKeep = Math.Min(512, Math.Max(1, maxPersistedItems - 1));

        foreach (BackupDeletionItem item in result.Items)
        {
            if (item.Outcome is BackupItemOutcome.Deleted or BackupItemOutcome.Recycled)
            {
                succeededCount++;
                continue;
            }

            remainingPaths.Add(item.Path);

            if (item.Outcome is BackupItemOutcome.Failed or BackupItemOutcome.Unsupported)
            {
                failedCount++;
                if (failedOnly.Count < maxFailedKeep) failedOnly.Add(item);
            }
            else
            {
                retainedCount++;
            }

            if (nonSucceeded.Count <= maxPersistedItems)
            {
                nonSucceeded.Add(item);
            }
        }

        if (nonSucceeded.Count <= maxPersistedItems)
        {
            return result with { Items = nonSucceeded.ToArray() };
        }

        string remainingDigest = ComputeRemainingPathSetDigest(backupRoot, remainingPaths);
        failedOnly.Add(new BackupDeletionItem(
            backupRoot,
            BackupItemOutcome.Retained,
            $"{FoldedRetainedMarker}其余 {retainedCount:N0} 项已保留（已处理 {succeededCount:N0} 项，失败 {failedCount:N0} 项；因超出事务快照容量上限已折叠逐项清单）。{FoldedRemainingDigestTag}{remainingDigest}]"));
        return result with { Items = failedOnly.ToArray() };
    }

    /// <summary>
    /// 折叠清单只保留根摘要时，用完整剩余相对路径集合的 SHA-256 摘要锁定授权范围；
    /// 续清理必须与当前剩余备份逐路径完全一致，折叠记录不得据此扩展任何允许路径。
    /// </summary>
    internal static string ComputeRemainingPathSetDigest(string backupRoot, IEnumerable<string> fullPaths)
    {
        string normalizedRoot = PathIdentityService.Normalize(backupRoot);
        // 根目录始终属于剩余范围（其条目相对路径为空），两侧摘要都固定包含它，避免折叠记录与快照口径漂移。
        var relatives = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { string.Empty };
        foreach (string fullPath in fullPaths)
        {
            string normalized = PathIdentityService.Normalize(fullPath);
            relatives.Add(normalized.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : Path.GetRelativePath(normalizedRoot, normalized));
        }
        string[] ordered = relatives.ToArray();
        Array.Sort(ordered, StringComparer.OrdinalIgnoreCase);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string relative in ordered)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(relative));
            hash.AppendData([0]);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static BackupDeletionResult[] CompactHistoryForPersistence(BackupDeletionResult[] history, string backupRoot)
    {
        if (history.Length == 0) return history;
        int start = Math.Max(0, history.Length - MaxPersistedHistoryEntries);
        var compacted = new BackupDeletionResult[history.Length - start];
        for (int i = start; i < history.Length; i++)
        {
            compacted[i - start] = CompactResultForPersistence(history[i], backupRoot, MaxPersistedHistoryItems);
        }
        return compacted;
    }

    private sealed class PermanentDeletionContext(
        MigrationTransactionRecord record,
        FileManifest backupManifest,
        Dictionary<string, SafeFileHandle> directories,
        bool hasPreLockedDirectories,
        SafeAccessTokenHandle securityToken,
        List<BackupDeletionItem> results,
        ConcurrentDictionary<string, byte> removed,
        ConcurrentDictionary<string, string> failedItems,
        Action<string>? progress,
        CancellationToken ct)
    {
        public MigrationTransactionRecord Record { get; } = record;
        public FileManifest BackupManifest { get; } = backupManifest;
        public DirectoryIdentity RootIdentity { get; } = backupManifest.RootIdentity;
        public string BackupRoot { get; } = record.BackupPath!;
        public Dictionary<string, SafeFileHandle> Directories { get; } = directories;
        public bool HasPreLockedDirectories { get; } = hasPreLockedDirectories;
        public SafeAccessTokenHandle SecurityToken { get; } = securityToken;
        public CopyVerificationService.DeletionAclCache AclCache { get; } = new();
        public List<BackupDeletionItem> Results { get; } = results;
        public ConcurrentDictionary<string, byte> Removed { get; } = removed;
        public ConcurrentDictionary<string, string> FailedItems { get; } = failedItems;
        public Action<string>? Progress { get; } = progress;
        public CancellationToken Ct { get; } = ct;
        public int TotalItems { get; } = backupManifest.Entries.Count;
        public string? CurrentPath;
        private int _deletedCount;
        private long _lastProgressTicks;

        public void ReportItemDeleted()
        {
            int done = Interlocked.Increment(ref _deletedCount);
            if (Progress is null) return;
            long nowTicks = Environment.TickCount64;
            long prevTicks = Volatile.Read(ref _lastProgressTicks);
            if (done != TotalItems && done % 64 != 0 && nowTicks - prevTicks < 120) return;

            Volatile.Write(ref _lastProgressTicks, nowTicks);
            int pct = TotalItems > 0 ? Math.Min(100, (int)(done * 100L / TotalItems)) : 100;
            Progress($"正在永久删除备份：{done:N0} / {TotalItems:N0} 项（{pct}%）…");
        }
    }

    private async Task ExecutePermanentDeletionTreeAsync(PermanentDeletionContext ctx)
    {
        EnsureAllDirectoriesLocked(ctx);

        int maxWorkers = SafeFileOperations.ResolveIoWorkerCount(
            ctx.BackupRoot, ctx.TotalItems, minBatchForParallel: 32,
            maxNtfsSsdWorkers: Math.Clamp(Environment.ProcessorCount, 4, 12),
            maxOtherSsdWorkers: 6, hddWorkers: 2);

        await DeleteBackupFilesAsync(ctx, maxWorkers).ConfigureAwait(false);
        await DeleteBackupDirectoriesBottomUpAsync(ctx, maxWorkers).ConfigureAwait(false);
    }

    private void EnsureAllDirectoriesLocked(PermanentDeletionContext ctx)
    {
        if (!ctx.HasPreLockedDirectories)
        {
            ctx.Progress?.Invoke("正在锁定备份目录结构并复核完整性…");
            _identity.RequireSame(ctx.BackupRoot, ctx.RootIdentity);
        }

        var dirs = ctx.BackupManifest.Entries.Values
            .Where(e => e.IsDirectory)
            .OrderBy(e => Depth(e.RelativePath));

        foreach (FileManifestEntry item in dirs)
        {
            if (ctx.Directories.ContainsKey(item.RelativePath)) continue;
            ctx.Ct.ThrowIfCancellationRequested();
            string path = FullPath(ctx.Record, item.RelativePath);
            ctx.CurrentPath = path;
            bool isReadOnly = (item.Attributes & FileAttributes.ReadOnly) != 0;
            ctx.Directories.Add(item.RelativePath, OpenGuardDirect(path, item.Identity, ctx.RootIdentity, delete: true, writeAttributes: isReadOnly));
        }
    }

    private async Task DeleteBackupFilesAsync(PermanentDeletionContext ctx, int maxWorkers)
    {
        FileManifestEntry[] fileItems = ctx.BackupManifest.Entries.Values
            .Where(e => !e.IsDirectory)
            .OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (fileItems.Length < 32 || maxWorkers <= 1)
        {
            await DeleteFilesSequentialAsync(ctx, fileItems).ConfigureAwait(false);
            return;
        }

        await RunParallelDeleteBatchAsync(ctx, fileItems, maxWorkers, item => item.RelativePath,
            (item, token) => DeleteEntryAsync(FullPath(ctx.Record, item.RelativePath), ctx.BackupRoot, ctx.RootIdentity, item,
                ctx.Record.VerificationMode, ctx.AclCache, ctx.SecurityToken, token))
            .ConfigureAwait(false);
    }

    private async Task DeleteFilesSequentialAsync(PermanentDeletionContext ctx, FileManifestEntry[] fileItems)
    {
        foreach (FileManifestEntry item in fileItems)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            string path = FullPath(ctx.Record, item.RelativePath);
            ctx.CurrentPath = path;
            await DeleteEntryAsync(path, ctx.BackupRoot, ctx.RootIdentity, item, ctx.Record.VerificationMode,
                ctx.AclCache, ctx.SecurityToken, ctx.Ct).ConfigureAwait(false);

            ctx.Removed.TryAdd(item.RelativePath, 0);
            ctx.Results.Add(new BackupDeletionItem(path, BackupItemOutcome.Deleted));
            ctx.ReportItemDeleted();
        }
    }

    private async Task DeleteBackupDirectoriesBottomUpAsync(PermanentDeletionContext ctx, int maxWorkers)
    {
        var dirGroups = ctx.BackupManifest.Entries.Values
            .Where(e => e.IsDirectory)
            .GroupBy(e => Depth(e.RelativePath))
            .OrderByDescending(g => g.Key);

        foreach (var group in dirGroups)
        {
            FileManifestEntry[] levelDirs = group.OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray();
            if (levelDirs.Length < 16 || maxWorkers <= 1)
            {
                await DeleteDirectoryLevelSequentialAsync(ctx, levelDirs).ConfigureAwait(false);
                continue;
            }

            await DeleteDirectoryLevelParallelAsync(ctx, levelDirs, maxWorkers).ConfigureAwait(false);
        }
    }

    private async Task DeleteDirectoryLevelSequentialAsync(PermanentDeletionContext ctx, FileManifestEntry[] levelDirs)
    {
        foreach (FileManifestEntry item in levelDirs)
        {
            ctx.Ct.ThrowIfCancellationRequested();
            string path = FullPath(ctx.Record, item.RelativePath);
            ctx.CurrentPath = path;
            ctx.Directories.Remove(item.RelativePath, out SafeFileHandle? guard);
            await DeleteSingleDirectoryEntryAsync(ctx, item, path, guard).ConfigureAwait(false);

            ctx.Removed.TryAdd(item.RelativePath, 0);
            ctx.Results.Add(new BackupDeletionItem(path, BackupItemOutcome.Deleted));
            ctx.ReportItemDeleted();
        }
    }

    private async Task DeleteSingleDirectoryEntryAsync(
        PermanentDeletionContext ctx,
        FileManifestEntry item,
        string path,
        SafeFileHandle? guard)
    {
        bool isRoot = item.RelativePath.Length == 0;
        await DeleteEntryAsync(path, ctx.BackupRoot, ctx.RootIdentity, item, ctx.Record.VerificationMode,
            ctx.AclCache, ctx.SecurityToken, ctx.Ct, guard, isRoot).ConfigureAwait(false);
    }

    private async Task DeleteDirectoryLevelParallelAsync(PermanentDeletionContext ctx, FileManifestEntry[] levelDirs, int maxWorkers)
    {
        var pairs = new (FileManifestEntry Entry, SafeFileHandle? Guard)[levelDirs.Length];
        for (int i = 0; i < levelDirs.Length; i++)
        {
            ctx.Directories.Remove(levelDirs[i].RelativePath, out SafeFileHandle? guard);
            pairs[i] = (levelDirs[i], guard);
        }

        try
        {
            await RunParallelDeleteBatchAsync(ctx, pairs, maxWorkers, pair => pair.Entry.RelativePath,
                (pair, _) => DeleteSingleDirectoryEntryAsync(
                    ctx, pair.Entry, FullPath(ctx.Record, pair.Entry.RelativePath), pair.Guard)).ConfigureAwait(false);
        }
        finally
        {
            // 若中途熔断取消，确保未消费的目录锁句柄被彻底释放
            for (int i = 0; i < pairs.Length; i++)
                pairs[i].Guard?.Dispose();
        }
    }

    private static async Task RunParallelDeleteBatchAsync<T>(
        PermanentDeletionContext ctx,
        T[] items,
        int maxWorkers,
        Func<T, string> getRelativePath,
        Func<T, CancellationToken, Task> deleteItemAsync)
    {
        var deletedPaths = new ConcurrentBag<string>();
        using var failCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.Ct);
        Exception? firstError = null;
        string? firstErrorPath = null;
        var options = new ParallelOptions { MaxDegreeOfParallelism = maxWorkers, CancellationToken = failCts.Token };

        try
        {
            await Parallel.ForEachAsync(items, options, async (item, token) =>
            {
                string rel = getRelativePath(item);
                string path = FullPath(ctx.Record, rel);
                try
                {
                    await deleteItemAsync(item, token).ConfigureAwait(false);
                    ctx.Removed.TryAdd(rel, 0);
                    deletedPaths.Add(path);
                    ctx.ReportItemDeleted();
                }
                catch (OperationCanceledException) when (!ctx.Ct.IsCancellationRequested && Volatile.Read(ref firstError) is not null)
                {
                }
                catch (Exception ex)
                {
                    RecordParallelFailure(ctx, rel, path, ex, ref firstError, ref firstErrorPath, failCts);
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ctx.Ct.IsCancellationRequested && firstError is not null)
        {
        }

        FlushParallelBatchResults(ctx, deletedPaths, firstError, firstErrorPath);
    }

    private static void RecordParallelFailure(
        PermanentDeletionContext ctx,
        string relativePath,
        string fullPath,
        Exception ex,
        ref Exception? firstError,
        ref string? firstErrorPath,
        CancellationTokenSource failCts)
    {
        ctx.FailedItems.TryAdd(relativePath, ex.Message);
        if (Interlocked.CompareExchange(ref firstError, ex, null) is not null) return;
        Volatile.Write(ref firstErrorPath, fullPath);
        try { failCts.Cancel(); } catch { }
    }

    private static void FlushParallelBatchResults(
        PermanentDeletionContext ctx,
        ConcurrentBag<string> deletedPaths,
        Exception? firstError,
        string? firstErrorPath)
    {
        foreach (string p in deletedPaths)
            ctx.Results.Add(new BackupDeletionItem(p, BackupItemOutcome.Deleted));

        if (firstError is null) return;
        ctx.CurrentPath = firstErrorPath;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstError).Throw();
    }

    private static void DisposeHandles(Dictionary<string, SafeFileHandle>? handles)
    {
        if (handles is null) return;
        foreach (var handle in handles.Values) handle.Dispose();
        handles.Clear();
    }

    private async Task DeleteEntryAsync(
        string path,
        string root,
        DirectoryIdentity rootIdentity,
        FileManifestEntry expected,
        VerificationMode mode,
        CopyVerificationService.DeletionAclCache aclCache,
        SafeAccessTokenHandle securityToken,
        CancellationToken ct,
        SafeFileHandle? lockedGuard = null,
        bool isRoot = false)
    {
        bool isReadOnly = (expected.Attributes & FileAttributes.ReadOnly) != 0;
        bool usedPosix;
        SafeFileHandle handle = lockedGuard ?? OpenGuardDirect(path, expected.Identity, rootIdentity, delete: true, writeAttributes: isReadOnly);
        try
        {
            // 校验句柄永远独立于待删句柄，并显式申请 READ_CONTROL|ACCESS_SYSTEM_SECURITY：
            // 目录守卫的 share=READ 不会阻塞它，也不会用“已置待删”的同一句柄自证 ACL/ADS 未被替换。
            FileManifestEntry actual = await WindowsIdentity.RunImpersonatedAsync(securityToken, async () =>
            {
                using SafeFileHandle validation = OpenValidationHandle(path);
                return await _verification.CaptureDeletionEntryFromHandleAsync(
                    validation, path, root, rootIdentity, mode, aclCache, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            if (!CopyVerificationService.SameEntry(expected, actual, identity: true, writeTime: !expected.IsDirectory))
                throw new IOException($"对象元数据、ACL/ADS 或内容已变化，停止删除：{path}");
            ct.ThrowIfCancellationRequested();
            MarkHandleForDeletionCore(handle, path, actual.Attributes, out usedPosix);
        }
        finally
        {
            handle.Dispose();
        }
        if ((isRoot || !usedPosix) && _identity.ReadDirectIfExists(path) is not null)
            throw new IOException($"删除尚未完成，停止后续操作：{path}");
    }

    private static SafeFileHandle OpenValidationHandle(string path)
    {
        MigrationRuntime.AssertDataPath(path);
        SafeFileHandle handle = CreateFileW(@"\\?\" + path,
            0x80U | 0x20000U | 0x1000000U, // FILE_READ_ATTRIBUTES | READ_CONTROL | ACCESS_SYSTEM_SECURITY
            7, IntPtr.Zero, 3, 0x02200000U, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int code = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (code == 1314) throw new PrivilegeNotHeldException("SeSecurityPrivilege");
            if (code == 5) throw new UnauthorizedAccessException($"无法打开删除前核验句柄：{path}");
            throw new Win32Exception(code, $"不能打开删除前核验句柄：{path}");
        }
        return handle;
    }

    private static SafeFileHandle OpenDeleteHandleRaw(string path, bool writeAttributes)
    {
        uint access = 0x80U | 0x10000U | (writeAttributes ? 0x100U : 0U);
        SafeFileHandle handle = CreateFileW(@"\\?\" + path, access, 1,
            IntPtr.Zero, 3, 0x02200000U, IntPtr.Zero);
        if (handle.IsInvalid && writeAttributes && Marshal.GetLastWin32Error() == 5)
        {
            handle.Dispose();
            handle = CreateFileW(@"\\?\" + path, 0x80U | 0x10000U, 1,
                IntPtr.Zero, 3, 0x02200000U, IntPtr.Zero);
        }
        if (handle.IsInvalid)
        {
            int code = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(code, $"不能锁定已登记对象：{path}");
        }
        return handle;
    }

    internal static void MarkHandleForDeletion(SafeFileHandle handle, string path, FileAttributes currentAttributes) =>
        MarkHandleForDeletionCore(handle, path, currentAttributes, out _);

    internal static void MarkHandleForDeletionCore(
        SafeFileHandle handle,
        string path,
        FileAttributes currentAttributes,
        out bool usedPosixSemantics)
    {
        // 优先使用 Win10 1903+ NTFS 原生 FileDispositionInfoEx + POSIX_SEMANTICS + IGNORE_READONLY_ATTRIBUTE：
        // 句柄一关闭即从父目录命名空间原子移除，既直接兼容只读文件又避免被杀毒/索引器短暂占用拖成非空僵尸目录。
        var posixEx = new DispositionEx { Flags = FileDispositionDelete | FileDispositionPosixSemantics | FileDispositionIgnoreReadOnlyAttribute };
        if (SetFileInformationByHandle(handle, FileDispositionInfoExClass, ref posixEx, (uint)Marshal.SizeOf<DispositionEx>()))
        {
            usedPosixSemantics = true;
            return;
        }

        usedPosixSemantics = false;
        bool isReadOnly = (currentAttributes & FileAttributes.ReadOnly) != 0;
        if (isReadOnly)
        {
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

    private async Task<(Snapshot Snapshot, Dictionary<string, SafeFileHandle>? LockedDirectories)> ValidateAndLockIfPermanentAsync(
        MigrationTransactionRecord record,
        CancellationToken ct)
    {
        var request = record.DeletionRequest ?? throw new IOException("删除请求缺失。");
        bool resumePartial = record.BackupState == BackupState.PartiallyDeleted;
        Dictionary<string, SafeFileHandle>? lockedDirectories = null;
        try
        {
            if (request.Consumed || request.TransactionId != record.TransactionId || request.TransactionRevision != record.Revision
                || record.UserVerifiedAtUtc is null || !Enum.IsDefined(request.Mode))
                throw new IOException("删除请求已消费、状态已变化或尚未用户验证。");

            if (request.Mode == BackupDeletionMode.Permanent)
            {
                if (record.BackupPath is null || record.BackupIdentity is null)
                    throw new IOException("没有可授权处理的完整原始备份。");
                MigrationRuntime.AssertDataPath(record.BackupPath);
                _identity.RequireSame(record.BackupPath, record.BackupIdentity);
                // 先锁定全部备份目录（含根目录）防改名/替换，再在持锁状态下执行唯一一次全量快照核验，彻底省去确认后重复扫盘。
                lockedDirectories = LockBackupDirectoryTree(record.BackupPath, record.BackupIdentity, ct);
            }

            Snapshot snapshot = await SnapshotAsync(record, true, ct, allowResumePartial: resumePartial).ConfigureAwait(false);
            if (request.BackupIdentity != record.BackupIdentity || request.TargetIdentity != record.TargetIdentity
                || request.SourceIdentity != snapshot.SourceIdentity)
                throw new IOException("请求冻结的实体身份已经变化。");
            RequireDigest(snapshot.Backup!, request.ManifestDigest);
            if (snapshot.Target is not null) RequireDigest(snapshot.Target, request.TargetManifestDigest);
            else if (request.TargetManifestDigest is not null) throw new IOException("目标实体状态已经变化。");
            if (snapshot.Source is not null) RequireDigest(snapshot.Source, request.LiveSourceManifestDigest);
            else if (request.LiveSourceManifestDigest is not null) throw new IOException("源实体类型已经变化。");
            return (snapshot, lockedDirectories);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !request.Consumed)
        {
            DisposeHandles(lockedDirectories);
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
        catch
        {
            DisposeHandles(lockedDirectories);
            throw;
        }
    }

    private sealed class LockDirectoryTreeState(
        string backupRoot,
        DirectoryIdentity rootIdentity,
        ConcurrentDictionary<string, SafeFileHandle> locked,
        CancellationToken ct) : IDisposable
    {
        public DirectoryIdentity RootIdentity { get; } = rootIdentity;
        public ConcurrentDictionary<string, SafeFileHandle> Locked { get; } = locked;
        public ConcurrentQueue<(string FullPath, string RelativePath)> Queue { get; } = new([(backupRoot, "")]);
        public SemaphoreSlim WorkAvailable { get; } = new(1, int.MaxValue);
        public CancellationTokenSource DoneCts { get; } = CancellationTokenSource.CreateLinkedTokenSource(ct);
        public int PendingDirs = 1;
        public Exception? FirstError;

        public void Fail(Exception ex)
        {
            if (Interlocked.CompareExchange(ref FirstError, ex, null) is null)
            {
                try { DoneCts.Cancel(); } catch { }
            }
        }

        public void Dispose()
        {
            WorkAvailable.Dispose();
            DoneCts.Dispose();
        }
    }

    private Dictionary<string, SafeFileHandle> LockBackupDirectoryTree(
        string backupRoot,
        DirectoryIdentity rootIdentity,
        CancellationToken ct)
    {
        var locked = new ConcurrentDictionary<string, SafeFileHandle>(StringComparer.OrdinalIgnoreCase);
        try
        {
            ct.ThrowIfCancellationRequested();
            locked[""] = OpenVerifiedRootLockHandle(backupRoot, rootIdentity);

            int maxWorkers = SafeFileOperations.ResolveIoWorkerCount(
                backupRoot, itemCount: 64, minBatchForParallel: 1,
                maxNtfsSsdWorkers: 8, maxOtherSsdWorkers: 4, hddWorkers: 1);

            using var state = new LockDirectoryTreeState(backupRoot, rootIdentity, locked, ct);
            if (maxWorkers <= 1)
                RunLockDirectorySerial(state, ct);
            else
                RunLockDirectoryParallel(state, maxWorkers, ct);

            return new Dictionary<string, SafeFileHandle>(locked, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            foreach (var h in locked.Values) h.Dispose();
            throw;
        }
    }

    private SafeFileHandle OpenVerifiedRootLockHandle(string backupRoot, DirectoryIdentity rootIdentity)
    {
        SafeFileHandle rootHandle = OpenDeleteHandleRaw(backupRoot, writeAttributes: true);
        try
        {
            var (actualRootId, _, _, _, _) = _identity.ReadMetadataFromHandle(
                rootHandle, backupRoot, rootIdentity.VolumeGuid, rootIdentity.VolumeSerial, followLink: false);
            if (actualRootId != rootIdentity || actualRootId.IsReparsePoint || !actualRootId.IsDirectory)
                throw new IOException($"备份根目录身份不符：{backupRoot}");
            return rootHandle;
        }
        catch
        {
            rootHandle.Dispose();
            throw;
        }
    }

    private void RunLockDirectorySerial(LockDirectoryTreeState state, CancellationToken ct)
    {
        byte[] enumBuf = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var batchBuf = new List<ParsedDirEntrySlice>(256);
        try
        {
            while (state.Queue.TryDequeue(out var current))
            {
                ct.ThrowIfCancellationRequested();
                EnumerateAndLockChildDirectories(state, current.FullPath, current.RelativePath, ref enumBuf, batchBuf);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(enumBuf);
        }
    }

    private void RunLockDirectoryParallel(LockDirectoryTreeState state, int maxWorkers, CancellationToken ct)
    {
        var workers = new Task[maxWorkers];
        for (int w = 0; w < maxWorkers; w++)
            workers[w] = Task.Run(() => RunLockDirectoryWorker(state), CancellationToken.None);

        Task.WaitAll(workers);
        if (state.FirstError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(state.FirstError).Throw();
        ct.ThrowIfCancellationRequested();
    }

    private void RunLockDirectoryWorker(LockDirectoryTreeState state)
    {
        byte[] enumBuf = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var batchBuf = new List<ParsedDirEntrySlice>(256);
        try
        {
            while (TryDequeueLockDir(state, out var current))
            {
                try
                {
                    EnumerateAndLockChildDirectories(state, current.FullPath, current.RelativePath, ref enumBuf, batchBuf);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    state.Fail(ex);
                    break;
                }
                finally
                {
                    if (Interlocked.Decrement(ref state.PendingDirs) == 0)
                    {
                        try { state.DoneCts.Cancel(); } catch { }
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(enumBuf);
        }
    }

    private static bool TryDequeueLockDir(LockDirectoryTreeState state, out (string FullPath, string RelativePath) item)
    {
        item = default;
        if (state.DoneCts.IsCancellationRequested) return false;
        try { state.WorkAvailable.Wait(state.DoneCts.Token); }
        catch (OperationCanceledException) { return false; }
        return state.Queue.TryDequeue(out item);
    }

    private void EnumerateAndLockChildDirectories(
        LockDirectoryTreeState state,
        string dirPath,
        string dirRel,
        ref byte[] enumBuf,
        List<ParsedDirEntrySlice> batchBuf)
    {
        var childDirs = new List<(string FullPath, string RelativePath, bool IsReadOnly, ulong FileId)>(16);
        string? reparseError = null;
        DirectoryEnumStatus enumStatus = Win32DirectoryEnumerator.EnumerateDirectoryChunked(
            dirPath,
            isRootDirectory: dirRel.Length == 0,
            ref enumBuf,
            batchBuf,
            (buf, batch) => CollectChildDirectoriesForLock(dirPath, dirRel, buf, batch, childDirs, ref reparseError),
            state.DoneCts.Token);

        if (reparseError is not null) throw new IOException(reparseError);
        if (enumStatus == DirectoryEnumStatus.Cancelled) return;
        if (enumStatus != DirectoryEnumStatus.Ok)
            throw new IOException($"无法锁定并枚举备份目录（{enumStatus}）：{dirPath}");

        for (int i = 0; i < childDirs.Count; i++)
        {
            state.DoneCts.Token.ThrowIfCancellationRequested();
            LockSingleChildDirectory(state, childDirs[i]);
        }
    }

    private static void CollectChildDirectoriesForLock(
        string dirPath,
        string dirRel,
        byte[] buf,
        List<ParsedDirEntrySlice> batch,
        List<(string FullPath, string RelativePath, bool IsReadOnly, ulong FileId)> childDirs,
        ref string? reparseError)
    {
        for (int i = 0; i < batch.Count; i++)
        {
            ParsedDirEntrySlice slice = batch[i];
            if (slice.IsReparsePoint)
            {
                string name = Encoding.Unicode.GetString(buf, slice.NameOffset, slice.NameByteLength);
                reparseError ??= $"存在无法安全保存或核对的重解析点：{Path.Combine(dirPath, name)}";
                return;
            }
            if (!slice.IsDirectory) continue;

            string dirName = Encoding.Unicode.GetString(buf, slice.NameOffset, slice.NameByteLength);
            string childFull = Path.Combine(dirPath, dirName);
            string childRel = dirRel.Length == 0 ? dirName : dirRel + "\\" + dirName;
            bool isRo = ((FileAttributes)slice.RawAttributes & FileAttributes.ReadOnly) != 0;
            childDirs.Add((childFull, childRel, isRo, slice.FileId));
        }
    }

    private void LockSingleChildDirectory(
        LockDirectoryTreeState state,
        (string FullPath, string RelativePath, bool IsReadOnly, ulong FileId) child)
    {
        SafeFileHandle handle = OpenDeleteHandleRaw(child.FullPath, writeAttributes: child.IsReadOnly);
        try
        {
            var (actualId, _, _, _, _) = _identity.ReadMetadataFromHandle(
                handle, child.FullPath, state.RootIdentity.VolumeGuid, state.RootIdentity.VolumeSerial, followLink: false);
            if (actualId.IsReparsePoint || !actualId.IsDirectory || (child.FileId != 0 && actualId.FileId != child.FileId))
                throw new IOException($"备份子目录身份异常或已变化：{child.FullPath}");
            if (!state.Locked.TryAdd(child.RelativePath, handle))
                throw new IOException($"备份目录存在重复相对路径：{child.RelativePath}");
        }
        catch
        {
            handle.Dispose();
            throw;
        }

        state.Queue.Enqueue((child.FullPath, child.RelativePath));
        Interlocked.Increment(ref state.PendingDirs);
        state.WorkAvailable.Release();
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
        // 已被还原替代的旧迁移不再使用原目标目录树；还原任务自身仍需保护目标侧备份的父目录身份。
        if (!supersededByRestore)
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
        // 新版折叠清单携带完整剩余相对路径集合摘要：续清理必须与当前剩余备份逐路径一致，绝不放宽为根目录白名单。
        string? foldedDigest = null;
        foreach (BackupDeletionItem item in last.Items)
        {
            if (item.Outcome != BackupItemOutcome.Retained
                || item.Error is null
                || !item.Error.StartsWith(FoldedRetainedMarker, StringComparison.Ordinal)
                || !PathIdentityService.Normalize(item.Path).Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                continue;
            foldedDigest = ParseFoldedRemainingDigest(item.Error);
            break;
        }

        if (foldedDigest is not null)
        {
            string actualDigest = ComputeRemainingPathSetDigest(
                record.BackupPath!,
                remainingBackup.Entries.Keys.Select(relative => FullPath(record, relative)));
            if (!string.Equals(foldedDigest, actualDigest, StringComparison.OrdinalIgnoreCase))
                throw new IOException("折叠清单的剩余范围摘要与当前备份不一致，已拒绝继续删除。");
            return;
        }

        // 执行中途崩溃只会留下单条根占位记录；只有当前备份与冻结请求的完整基线完全一致（一项未删）才允许续清理。
        if (last.Items.Length == 1
            && last.Items[0].Outcome == BackupItemOutcome.Retained
            && PathIdentityService.Normalize(last.Items[0].Path).Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            string? frozenDigest = record.DeletionRequest?.ManifestDigest;
            if (string.IsNullOrEmpty(frozenDigest))
                throw new IOException("中断占位记录缺少冻结的完整备份基线，已拒绝继续删除。");
            RequireDigest(remainingBackup, frozenDigest);
            return;
        }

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

    private static string ParseFoldedRemainingDigest(string error)
    {
        int tag = error.IndexOf(FoldedRemainingDigestTag, StringComparison.Ordinal);
        if (tag < 0)
            throw new IOException("部分删除记录为旧版折叠清单，缺少可核验的剩余范围摘要，已拒绝继续删除。");
        int start = tag + FoldedRemainingDigestTag.Length;
        int end = error.IndexOf(']', start);
        if (end != start + 64)
            throw new IOException("部分删除折叠清单的剩余范围摘要格式无效，已拒绝继续删除。");
        for (int i = start; i < end; i++)
        {
            char c = error[i];
            if (!char.IsAsciiHexDigit(c))
                throw new IOException("部分删除折叠清单的剩余范围摘要格式无效，已拒绝继续删除。");
        }
        return error.Substring(start, 64);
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
    private const uint FileDispositionPosixSemantics = 0x00000002U;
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

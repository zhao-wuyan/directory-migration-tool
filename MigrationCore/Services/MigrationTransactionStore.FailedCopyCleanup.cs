using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MigrationCore.Models;

namespace MigrationCore.Services;

public sealed partial class MigrationTransactionStore
{
    public static bool IsFailedCopyCleanupCandidate(MigrationTransactionRecord record) =>
        record.Stage is MigrationStage.Failed or MigrationStage.Cancelled
        && record.Mode is MigrationMode.Migrate or MigrationMode.Restore
        && !record.BackupDeletionInProgress
        && record.StagingPath is not null && record.StagingIdentity is { IsDirectory: true, IsReparsePoint: false }
        && record.StagingParentIdentity is not null
        && record.BackupPath is null && record.BackupIdentity is null
        && (record.Mode == MigrationMode.Restore || (record.TargetIdentity is null && record.LinkIdentity is null))
        && record.LastFailedCopyCleanupResult?.Status is not (BackupDeletionStatus.Deleted or BackupDeletionStatus.Recycled);

    public async Task<BackupDeletionResult> DeleteFailedCopyPermanentlyAsync(Guid transactionId, long expectedRevision,
        CancellationToken ct = default)
    {
        using var lease = await OperationExecutionGate.Shared.AcquireOrThrowAsync(
            "FailedCopyCleanup", "清理失败副本", ct: ct).ConfigureAwait(false);
        using FileStream guard = await LockAsync(ct).ConfigureAwait(false);
        MigrationTransactionRecord record = await ReadUnlocked(transactionId, ct).ConfigureAwait(false)
            ?? throw new IOException("失败任务记录不存在。");
        if (record.Revision != expectedRevision) throw new IOException("任务记录已变化，请刷新后重新确认清理路径。");
        if (!IsFailedCopyCleanupCandidate(record)) throw new IOException("此任务不符合失败副本清理条件。");
        string staging = RequireFailedCopyPath(record);
        string source = record.Mode == MigrationMode.Restore ? record.TargetPath : record.SourcePath;
        DirectoryIdentity sourceIdentity = (record.Mode == MigrationMode.Restore ? record.TargetIdentity : record.SourceIdentity)
            ?? throw new IOException("原数据目录身份缺失，禁止清理副本。");
        using SafeFileHandle sourceGuard = HoldCleanupPath(source, sourceIdentity);
        using SafeFileHandle parentGuard = HoldCleanupPath(Path.GetDirectoryName(staging)!, record.StagingParentIdentity!);
        using SafeFileHandle? linkGuard = record.Mode == MigrationMode.Restore
            ? HoldCleanupPath(record.SourcePath, record.LinkIdentity ?? throw new IOException("还原源链接身份缺失。")) : null;
        ValidateFailedCopyLocation(record, staging);
        foreach (MigrationTransactionRecord other in await ReadAllUnlocked(ct).ConfigureAwait(false))
            RequireFailedCopyUnreferenced(record, other, staging);
        ValidateFailedCopyLocation(record, staging);
        ct.ThrowIfCancellationRequested();
        var intent = new BackupDeletionResult
        {
            RequestId = Guid.NewGuid(), TransactionId = transactionId, Status = BackupDeletionStatus.Failed,
            Error = "失败副本永久删除已开始，结果尚未确认；若程序中断，请保留现场并刷新核对。"
        };
        record = record with
        {
            LastFailedCopyCleanupResult = intent,
            Revision = checked(record.Revision + 1), UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await WriteSnapshot(record, true, ct).ConfigureAwait(false);
        BackupDeletionResult result = DeleteFailedCopyTree(intent.RequestId, transactionId, staging, record.StagingIdentity!, ct);
        await WriteSnapshot(record with
        {
            LastFailedCopyCleanupResult = result,
            Revision = checked(record.Revision + 1), UpdatedAtUtc = DateTimeOffset.UtcNow
        }, true, CancellationToken.None).ConfigureAwait(false);
        return result;
    }

    private BackupDeletionResult DeleteFailedCopyTree(Guid requestId, Guid transactionId, string staging,
        DirectoryIdentity expectedRootIdentity, CancellationToken ct)
    {
        var state = new FailedCopyDeleteState();
        DirectoryIdentity? liveRoot = _identity.ReadDirectIfExists(staging);
        if (liveRoot is null || liveRoot != expectedRootIdentity || liveRoot.IsReparsePoint)
        {
            const string mismatch = "失败副本身份不符或已变为重解析点，停止删除。";
            state.RecordFailure(staging, mismatch);
            return BuildFailedCopyDeletionResult(requestId, transactionId, staging, state);
        }

        int maxWorkers = SafeFileOperations.ResolveIoWorkerCount(
            staging, itemCount: 64, minBatchForParallel: 32,
            maxNtfsSsdWorkers: Math.Clamp(Environment.ProcessorCount, 4, 8),
            maxOtherSsdWorkers: 4, hddWorkers: 1);

        string extRoot = SafeFileOperations.ToExtendedPath(staging);
        FileAttributes rootAttrs = File.GetAttributes(extRoot);
        if ((rootAttrs & FileAttributes.ReparsePoint) != 0)
        {
            const string reparseError = "安全拦截：失败副本根目录为重解析点，拒绝删除。";
            state.AbortForSecurity(staging, reparseError);
            return BuildFailedCopyDeletionResult(requestId, transactionId, staging, state);
        }

        DeleteFailedCopyDirectory(extRoot, rootAttrs, state, maxWorkers, ct);
        return BuildFailedCopyDeletionResult(requestId, transactionId, staging, state);
    }

    private static bool DeleteFailedCopyDirectory(string extDirPath, FileAttributes dirAttrs,
        FailedCopyDeleteState state, int maxWorkers, CancellationToken ct)
    {
        if (state.SecurityAborted) return false;
        ct.ThrowIfCancellationRequested();

        if (!TryEnumerateDirectoryEntries(extDirPath, state, out var files, out var subDirs))
        {
            state.RecordRetained(SafeFileOperations.StripExtendedPrefix(extDirPath));
            return false;
        }

        bool allDeleted = DeleteFilesBatch(files, maxWorkers, state, ct);
        foreach (var subDir in subDirs)
        {
            if (state.SecurityAborted)
            {
                allDeleted = false;
                state.RecordRetained(SafeFileOperations.StripExtendedPrefix(subDir.ExtPath));
                continue;
            }
            if (!DeleteFailedCopyDirectory(subDir.ExtPath, subDir.Attrs, state, maxWorkers, ct))
                allDeleted = false;
        }

        string displayPath = SafeFileOperations.StripExtendedPrefix(extDirPath);
        if (!allDeleted || state.SecurityAborted)
        {
            state.RecordRetained(displayPath);
            return false;
        }

        return TryDeleteEmptyDirectory(extDirPath, dirAttrs, displayPath, state);
    }

    private static bool TryEnumerateDirectoryEntries(string extDirPath, FailedCopyDeleteState state,
        out List<(string ExtPath, FileAttributes Attrs)> files,
        out List<(string ExtPath, FileAttributes Attrs)> subDirs)
    {
        files = [];
        subDirs = [];
        try
        {
            var enumerable = new FileSystemEnumerable<(string ExtPath, FileAttributes Attrs)>(
                extDirPath,
                static (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.Attributes),
                new EnumerationOptions
                {
                    AttributesToSkip = FileAttributes.None,
                    IgnoreInaccessible = false,
                    RecurseSubdirectories = false,
                    ReturnSpecialDirectories = false
                });
            foreach (var item in enumerable)
            {
                if ((item.Attrs & FileAttributes.ReparsePoint) != 0)
                {
                    string display = SafeFileOperations.StripExtendedPrefix(item.ExtPath);
                    state.AbortForSecurity(display, $"安全拦截：失败副本内意外出现重解析点，拒绝递归删除：{display}");
                    return false;
                }
                if ((item.Attrs & FileAttributes.Directory) != 0) subDirs.Add(item);
                else files.Add(item);
            }
            return true;
        }
        catch (Exception ex)
        {
            state.RecordFailure(SafeFileOperations.StripExtendedPrefix(extDirPath), ex.Message);
            return false;
        }
    }

    private static bool DeleteFilesBatch(List<(string ExtPath, FileAttributes Attrs)> files,
        int maxWorkers, FailedCopyDeleteState state, CancellationToken ct)
    {
        if (files.Count == 0) return true;
        if (files.Count < 32 || maxWorkers <= 1)
        {
            bool allDeleted = true;
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                if (!TryDeleteFile(file.ExtPath, state)) allDeleted = false;
            }
            return allDeleted;
        }

        int failed = 0;
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = maxWorkers, CancellationToken = ct }, file =>
        {
            if (!TryDeleteFile(file.ExtPath, state)) Interlocked.Exchange(ref failed, 1);
        });
        return failed == 0;
    }

    private static bool TryDeleteFile(string extPath, FailedCopyDeleteState state)
    {
        string display = SafeFileOperations.StripExtendedPrefix(extPath);
        try
        {
            SafeFileOperations.DeleteSingleFileHandlingReadOnly(extPath);
            state.RecordDeleted(display);
            return true;
        }
        catch (Exception ex)
        {
            state.RecordFailure(display, ex.Message);
            return false;
        }
    }

    private static bool TryDeleteEmptyDirectory(string extDirPath, FileAttributes dirAttrs, string displayPath,
        FailedCopyDeleteState state)
    {
        try
        {
            if ((dirAttrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(extDirPath, dirAttrs & ~FileAttributes.ReadOnly);
            Directory.Delete(extDirPath, recursive: false);
            state.RecordDeleted(displayPath);
            return true;
        }
        catch (Exception ex)
        {
            state.RecordFailure(displayPath, ex.Message);
            return false;
        }
    }

    private BackupDeletionResult BuildFailedCopyDeletionResult(Guid requestId, Guid transactionId, string staging,
        FailedCopyDeleteState state)
    {
        bool rootGone = _identity.ReadDirectIfExists(staging) is null;
        bool cleanSuccess = rootGone && !state.SecurityAborted && state.FailedCount == 0;
        BackupDeletionStatus status = cleanSuccess
            ? BackupDeletionStatus.Deleted
            : (state.DeletedCount > 0 || rootGone ? BackupDeletionStatus.Partial : BackupDeletionStatus.Failed);
        string? error = cleanSuccess
            ? null
            : state.FirstError ?? (rootGone ? "失败副本清理存在异常项，请查看明细。" : "失败副本未能完全删除，请查看明细。");

        return new BackupDeletionResult
        {
            RequestId = requestId,
            TransactionId = transactionId,
            Status = status,
            Error = error,
            Items = state.BuildPersistedItems(),
            CompletedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private sealed class FailedCopyDeleteState
    {
        private const int MaxDeletedSamples = 256;
        private readonly ConcurrentQueue<BackupDeletionItem> _failed = new();
        private readonly ConcurrentQueue<BackupDeletionItem> _retained = new();
        private readonly ConcurrentQueue<BackupDeletionItem> _deletedSamples = new();
        private int _deletedCount;
        private int _failedCount;
        private int _sampleCount;
        private int _securityAborted;
        private string? _firstError;

        public int DeletedCount => Volatile.Read(ref _deletedCount);
        public int FailedCount => Volatile.Read(ref _failedCount);
        public bool SecurityAborted => Volatile.Read(ref _securityAborted) != 0;
        public string? FirstError => Volatile.Read(ref _firstError);

        public void RecordDeleted(string path)
        {
            Interlocked.Increment(ref _deletedCount);
            if (Interlocked.Increment(ref _sampleCount) <= MaxDeletedSamples)
                _deletedSamples.Enqueue(new BackupDeletionItem(path, BackupItemOutcome.Deleted));
        }

        public void RecordFailure(string path, string reason)
        {
            Interlocked.Increment(ref _failedCount);
            Interlocked.CompareExchange(ref _firstError, reason, null);
            _failed.Enqueue(new BackupDeletionItem(path, BackupItemOutcome.Failed, reason));
        }

        public void RecordRetained(string path) =>
            _retained.Enqueue(new BackupDeletionItem(path, BackupItemOutcome.Retained));

        public void AbortForSecurity(string path, string reason)
        {
            Interlocked.Exchange(ref _securityAborted, 1);
            RecordFailure(path, reason);
        }

        public BackupDeletionItem[] BuildPersistedItems()
        {
            int cap = BackupManagementService.MaxPersistedDeletionItems;
            var items = new List<BackupDeletionItem>(Math.Min(cap, _failed.Count + _retained.Count + _deletedSamples.Count + 1));
            foreach (var item in _failed)
            {
                if (items.Count >= cap) break;
                items.Add(item);
            }
            foreach (var item in _retained)
            {
                if (items.Count >= cap) break;
                items.Add(item);
            }
            foreach (var item in _deletedSamples)
            {
                if (items.Count >= cap) break;
                items.Add(item);
            }
            int omittedDeleted = DeletedCount - items.Count(i => i.Outcome == BackupItemOutcome.Deleted);
            if (omittedDeleted > 0)
                items.Add(new BackupDeletionItem($"[已省略其余 {omittedDeleted} 个已永久删除条目]", BackupItemOutcome.Deleted));
            return [.. items];
        }
    }

    private static string RequireFailedCopyPath(MigrationTransactionRecord record)
    {
        string final = record.Mode == MigrationMode.Restore ? record.SourcePath : record.TargetPath;
        string staging = PathIdentityService.Normalize(record.StagingPath!);
        string expected = Path.Combine(Path.GetDirectoryName(final)!, "." + Path.GetFileName(final)
            + (record.Mode == MigrationMode.Restore ? ".restore_" : ".copy_") + record.TransactionId.ToString("D"));
        if (!staging.Equals(expected, StringComparison.OrdinalIgnoreCase)
            || PathIdentityService.IsWithin(record.SourcePath, staging) || PathIdentityService.IsWithin(staging, record.SourcePath)
            || PathIdentityService.IsWithin(record.TargetPath, staging) || PathIdentityService.IsWithin(staging, record.TargetPath))
            throw new IOException("失败副本路径不符合本任务生成规则，禁止清理。");
        MigrationRuntime.AssertDataPath(staging);
        return staging;
    }

    private void ValidateFailedCopyLocation(MigrationTransactionRecord record, string staging)
    {
        _identity.RequireSame(staging, record.StagingIdentity);
        _identity.RequireSame(Path.GetDirectoryName(staging)!, record.StagingParentIdentity);
        if (record.SourceParentIdentity is not null)
            _identity.RequireSame(Path.GetDirectoryName(record.SourcePath)!, record.SourceParentIdentity);
        _identity.RequireSame(Path.GetDirectoryName(record.TargetPath)!, record.TargetParentIdentity);
        if (record.Mode == MigrationMode.Restore)
        {
            _identity.RequireSame(record.SourcePath, record.LinkIdentity);
            _identity.RequireSame(record.SourcePath, record.TargetIdentity, true);
        }
        if (record.ProbePath is not null) _identity.RequireMissing(record.ProbePath);
        string backupBase = record.Mode == MigrationMode.Restore ? record.TargetPath : record.SourcePath;
        _identity.RequireMissing(backupBase + ".bak_" + record.TransactionId.ToString("D"));
    }

    private void RequireFailedCopyUnreferenced(MigrationTransactionRecord owner, MigrationTransactionRecord other, string staging)
    {
        if (owner.TransactionId == other.TransactionId) return;
        var candidate = owner with { BackupPath = staging, BackupIdentity = owner.StagingIdentity };
        bool otherStagingExists = other.StagingPath is not null && _identity.ReadIfExists(other.StagingPath) is not null;
        bool stagingOverlap = otherStagingExists && (PathIdentityService.IsWithin(staging, other.StagingPath!)
            || PathIdentityService.IsWithin(other.StagingPath!, staging) || other.StagingIdentity == owner.StagingIdentity);
        bool ownsLiveData = HasLiveDataWithin(other.SourcePath, staging) || HasLiveDataWithin(other.TargetPath, staging);
        if (ownsLiveData || stagingOverlap || ReferencesBackup(candidate, other, _identity))
            throw new IOException($"失败副本仍被其他事务引用：{FormatConflictTarget(other)}");
    }

    private bool HasLiveDataWithin(string path, string staging) =>
        PathIdentityService.IsWithin(path, staging) && _identity.ReadIfExists(path) is not null;

    private SafeFileHandle HoldCleanupPath(string path, DirectoryIdentity expected)
    {
        MigrationRuntime.AssertDataPath(path, allowLink: expected.IsReparsePoint);
        _identity.RequireSame(path, expected);
        SafeFileHandle handle = CreateCleanupGuard(SafeFileOperations.ToExtendedPath(path), 0, 3, IntPtr.Zero, 3,
            0x02000000 | 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, $"无法锁定原目录或复制父目录：{path}");
        }
        try
        {
            if (_identity.ReadMetadataFromHandle(handle, path, expected.VolumeGuid, expected.VolumeSerial).Identity != expected)
                throw new IOException($"锁定路径身份已变化：{path}");
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateCleanupGuard(string path, uint access, uint share,
        IntPtr security, uint creation, uint flags, IntPtr template);
}

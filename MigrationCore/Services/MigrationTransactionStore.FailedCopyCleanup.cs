using System.ComponentModel;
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
        && record.LastFailedCopyCleanupResult?.Status != BackupDeletionStatus.Recycled;

    public async Task<BackupDeletionResult> RecycleFailedCopyAsync(Guid transactionId, long expectedRevision,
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
        var verification = new CopyVerificationService();
        FileManifest manifest = await verification.CaptureAsync(staging, VerificationMode.ContentHash, ct).ConfigureAwait(false);
        if (manifest.RootIdentity != record.StagingIdentity) throw new IOException("失败副本已被替换，禁止清理。");
        ValidateFailedCopyLocation(record, staging);
        ct.ThrowIfCancellationRequested();
        var intent = new BackupDeletionResult
        {
            RequestId = Guid.NewGuid(), TransactionId = transactionId, Status = BackupDeletionStatus.Failed,
            Error = "失败副本回收已开始，结果尚未确认；若程序中断，请保留现场并刷新核对。"
        };
        record = record with
        {
            LastFailedCopyCleanupResult = intent,
            Revision = checked(record.Revision + 1), UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await WriteSnapshot(record, true, ct).ConfigureAwait(false);
        BackupDeletionResult result = RecycleBinHelper.MoveDirectoryToRecycleBin(intent.RequestId, transactionId, staging, manifest);
        await WriteSnapshot(record with
        {
            LastFailedCopyCleanupResult = result,
            Revision = checked(record.Revision + 1), UpdatedAtUtc = DateTimeOffset.UtcNow
        }, true, CancellationToken.None).ConfigureAwait(false);
        return result;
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

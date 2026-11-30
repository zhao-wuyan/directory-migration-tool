using System.Diagnostics;
using MigrationCore.Models.Cleanup;
using MigrationCore.Models.Scanning;

namespace MigrationCore.Services.Cleanup;

internal static class PackageCacheProtection
{
    public static CleanupRuleScanResult Split(
        CleanupRuleScanResult result,
        CancellationToken ct,
        IProgress<string>? progress = null)
    {
        if (!PackageCacheProtectionMap.AppliesTo(result.Rule.RuleId)) return result;

        long startTs = Stopwatch.GetTimestamp();

        var normal = new List<CleanupDirectoryExpectation>();
        var protectedGroups = new List<CleanupDirectoryExpectation>();
        var normalPreview = new List<CleanupPreviewItem>();
        var protectedPreview = new List<CleanupPreviewItem>();
        long normalBytes = 0;
        int normalCount = 0;
        foreach (CleanupDirectoryExpectation directory in result.VerificationExpectations)
        {
            ct.ThrowIfCancellationRequested();
            PackageCacheProtectionMap map = PackageCacheProtectionMap.Build(result.Rule.RuleId, directory.RootDirectoryPath, ct, progress);
            var available = new List<CleanupFileExpectation>();
            var protectedFiles = new List<CleanupFileExpectation>();
            foreach (CleanupFileExpectation file in directory.ExpectedFiles)
            {
                ct.ThrowIfCancellationRequested();
                string? reason = map.GetProtectionReason(file.FullPath);
                if (reason is null)
                {
                    available.Add(file);
                    normalBytes += file.ExpectedLogicalBytes;
                    normalCount++;
                    AddPreview(normalPreview, file, null);
                    continue;
                }
                protectedFiles.Add(file);
                AddPreview(protectedPreview, file, reason);
            }
            if (available.Count > 0) normal.Add(directory with { ExpectedFiles = available.ToArray() });
            if (protectedFiles.Count > 0) protectedGroups.Add(directory with { ExpectedFiles = protectedFiles.ToArray() });
        }

        int protectedCount = protectedGroups.Sum(e => e.ExpectedFiles.Count);
        string note = result.HasBlockingProcesses
            ? result.StatusNote
            : $"可清理 {normalCount:N0} 个文件；默认保护 {protectedCount:N0} 个私有、本地安装或来源不明文件。";
        return result with
        {
            VerificationExpectations = normal.ToArray(),
            PreviewItems = normalPreview.OrderByDescending(p => p.SizeBytes).ToArray(),
            TotalBytes = normalBytes,
            MatchedCount = normalCount,
            IsAvailable = normalCount > 0 || protectedCount > 0,
            StatusNote = note,
            ProtectedPackageExpectations = protectedGroups.ToArray(),
            ProtectedPackagePreviewItems = protectedPreview.OrderByDescending(p => p.SizeBytes).ToArray(),
            PackageProtectionElapsedMs = (long)Stopwatch.GetElapsedTime(startTs).TotalMilliseconds
        };
    }

    private static void AddPreview(List<CleanupPreviewItem> preview, CleanupFileExpectation file, string? reason)
    {
        if (preview.Count >= CleanupService.MaxPreviewItemsPerRule)
        {
            int smallest = 0;
            for (int i = 1; i < preview.Count; i++)
            {
                if (preview[i].SizeBytes < preview[smallest].SizeBytes) smallest = i;
            }
            if (file.ExpectedLogicalBytes <= preview[smallest].SizeBytes) return;
            preview.RemoveAt(smallest);
        }
        preview.Add(new CleanupPreviewItem(
            file.FullPath, Path.GetFileName(file.FullPath), file.FullPath,
            file.ExpectedLogicalBytes, file.ExpectedLastWriteUtcTicks, file.ExpectedFileId,
            false, reason is null ? "文件" : "默认保护", reason));
    }
}

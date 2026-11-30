namespace MigrationCore.Models.Update;

/// <summary>
/// 当前应用程序分发形态（用于在检测更新时严格按「轻量版更新轻量版、完整版更新完整版」匹配安装包）。
/// </summary>
public enum AppDistributionEdition
{
    /// <summary>
    /// 自包含完整版（内置 .NET 运行时，对应 ShiftSpace-vX.Y.Z.exe）。
    /// </summary>
    SelfContained = 0,

    /// <summary>
    /// 框架依赖轻量版（依赖本机 .NET Desktop Runtime，对应 ShiftSpace-vX.Y.Z-lite.exe）。
    /// </summary>
    Lite = 1
}

/// <summary>
/// 更新信息拉取来源。
/// </summary>
public enum UpdateSourceKind
{
    GitHub = 0,
    AtomGit = 1
}

/// <summary>
/// 更新检测结果状态。
/// </summary>
public enum UpdateCheckStatus
{
    UpToDate = 0,
    UpdateAvailable = 1,
    Failed = 2
}

/// <summary>
/// 单个 Release 附件信息。
/// </summary>
public sealed record ReleaseAssetInfo(
    string Name,
    string DownloadUrl,
    long? SizeBytes,
    string? Sha256,
    AppDistributionEdition Edition);

/// <summary>
/// 远端最新正式版 Release 信息。
/// </summary>
public sealed record ReleaseUpdateInfo(
    string TagName,
    string VersionText,
    Version NormalizedVersion,
    string Title,
    string ReleaseNotes,
    string ReleasePageUrl,
    DateTimeOffset? PublishedAt,
    UpdateSourceKind Source,
    IReadOnlyList<ReleaseAssetInfo> Assets,
    ReleaseAssetInfo? MatchedAsset,
    bool IsRedirectFallback = false)
{
    public string SourceDisplayName => Source switch
    {
        UpdateSourceKind.GitHub => "GitHub Release",
        UpdateSourceKind.AtomGit => "AtomGit 镜像",
        _ => Source.ToString()
    };
}

/// <summary>
/// 单次更新检测结果。
/// </summary>
public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string CurrentVersion,
    AppDistributionEdition CurrentEdition,
    ReleaseUpdateInfo? LatestRelease,
    bool FromCache,
    DateTimeOffset CheckedAtUtc,
    string? DiagnosticMessage = null)
{
    public bool HasUpdate => Status == UpdateCheckStatus.UpdateAvailable && LatestRelease is not null;
}

/// <summary>
/// 安装包下载实时进度。
/// </summary>
public sealed record UpdateDownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    double BytesPerSecond,
    double? Percent,
    string StageText);

/// <summary>
/// 安装包下载与校验结果。
/// </summary>
public sealed record UpdateDownloadResult(
    bool Succeeded,
    string? SavedFilePath,
    bool? Sha256Verified,
    string? ActualSha256,
    string? ExpectedSha256,
    string? ErrorMessage = null);

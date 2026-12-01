using MigrationCore.Models.Scanning;

namespace MigrationCore.Models.Cleanup;

/// <summary>
/// 项目编译产物与依赖扫描偏好配置（持久化至应用状态目录 build-artifact-settings.json）。
/// </summary>
public sealed record BuildArtifactScanSettings
{
    public const int DefaultActiveProjectProtectionDays = 7;

    /// <summary>用户手动添加的自定义代码根目录（扫描时递归检索项目锚点文件）。</summary>
    public string[] CustomWorkspaceRoots { get; init; } = [];

    /// <summary>用户显式排除的代码目录或项目目录（永不扫描其编译产物）。</summary>
    public string[] ExcludedWorkspaceRoots { get; init; } = [];

    /// <summary>活跃项目保护天数：近 N 天内有修改的项目默认跳过（0 表示不按时间跳过）。</summary>
    public int ActiveProjectProtectionDays { get; init; } = DefaultActiveProjectProtectionDays;

    /// <summary>是否启用基于项目锚点文件的智能发现（常见代码目录 + 固定盘顶层浅探测 + 优先复用 MFT 快照；默认关闭以保持首扫极速）。</summary>
    public bool EnableSmartDiscovery { get; init; } = false;

    /// <summary>
    /// 智能发现是否覆盖非 NTFS 固定盘（如 ReFS / Dev Drive / exFAT）。
    /// 非 NTFS 卷无法使用 NTFS MFT 秒级索引，需目录遍历，默认关闭以保证常规扫描速度；
    /// 关闭时仍会扫描用户在 <see cref="CustomWorkspaceRoots"/> 中手动指定的目录。
    /// </summary>
    public bool EnableNonNtfsSmartDiscovery { get; init; } = false;

    public static BuildArtifactScanSettings CreateDefault() => new();
}

/// <summary>
/// 扫描并冻结的单个项目编译产物目录候选（如 D:\code\my-app\node_modules 或 D:\work\demo\target）。
/// 执行清理前将再次核验目录身份、同级项目锚点文件与永久排除区，做到“宁漏勿错、整目录毫秒级隔离可恢复”。
/// </summary>
public sealed record BuildArtifactDirectoryTarget(
    string RuleId,
    string ArtifactPath,
    string ProjectRootPath,
    string ProjectName,
    string ArtifactFolderName,
    string MatchedAnchor,
    long SizeBytes,
    int FileCount,
    long ProjectLastWriteUtcTicks,
    int InactiveDays,
    bool IsActiveProtected,
    string? ActiveProtectionReason,
    DirectoryIdentity? ExpectedIdentity,
    bool MayContainInternalReparsePoints = false)
{
    /// <summary>展示名称（如 my-app\node_modules）。</summary>
    public string DisplayLabel => string.IsNullOrWhiteSpace(ProjectName)
        ? ArtifactFolderName
        : $"{ProjectName}\\{ArtifactFolderName}";
}

/// <summary>
/// 单条编译产物规则的锚点校验规范（定义某种语言/生态如何精准定位产物目录）。
/// </summary>
public sealed record BuildArtifactMatcherSpec(
    string RuleId,
    string EcosystemLabel,
    string[] ArtifactDirectoryNames,
    string[] ArtifactDirectoryWildcards,
    string[] ArtifactNestedRelativePaths,
    string[] RequiredSiblingAnchors,
    string[]? SecondaryRequiredSiblingAnchors = null,
    string[]? RequiredInnerFiles = null,
    bool RequireSiblingAnchorDirectories = false,
    bool MayContainInternalReparsePoints = false);

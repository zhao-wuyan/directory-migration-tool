using System.Collections.Frozen;
using System.IO.Enumeration;
using MigrationCore.Models.Cleanup;
using MigrationCore.Services.Safety;

namespace MigrationCore.Services.Cleanup;

/// <summary>
/// 多语言项目编译产物与依赖的声明式锚点规则库与智能发现词表。
/// 核心安全原则：任何产物目录都必须通过“同级项目标记文件（锚点）”+ 可选目录内锚点双重校验，严禁仅凭目录名盲扫。
/// </summary>
public static class BuildArtifactCatalog
{
    public const string RuleIdPrefix = "dev-artifact-";

    public const string RuleJavaMaven = "dev-artifact-java-maven";
    public const string RuleJavaGradle = "dev-artifact-java-gradle";
    public const string RuleNodeModules = "dev-artifact-node-modules";
    public const string RuleFrontendBuild = "dev-artifact-frontend-build";
    public const string RuleRustTarget = "dev-artifact-rust-target";
    public const string RuleDotNetBinObj = "dev-artifact-dotnet-bin-obj";
    public const string RulePythonCache = "dev-artifact-python-cache";
    public const string RulePythonVenv = "dev-artifact-python-venv";
    public const string RuleCppCMake = "dev-artifact-cpp-cmake";
    public const string RuleFlutterDart = "dev-artifact-flutter-dart";
    public const string RulePhpVendor = "dev-artifact-php-vendor";
    public const string RuleGameEngine = "dev-artifact-game-engine";
    public const string RuleOtherLanguages = "dev-artifact-other-langs";

    /// <summary>
    /// 检测本机非 NTFS 固定磁盘列表（例如 ["E: (ReFS)"]），用于设置弹窗与扫描状态提示。
    /// </summary>
    public static string[] DetectLocalNonNtfsFixedDrives()
    {
        try
        {
            var result = new List<string>();
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                string format = string.IsNullOrWhiteSpace(drive.DriveFormat) ? "未知" : drive.DriveFormat.Trim();
                if (format.Equals("NTFS", StringComparison.OrdinalIgnoreCase)) continue;
                string label = drive.Name.TrimEnd('\\');
                result.Add($"{label} ({format})");
            }
            return result.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch
        {
            return [];
        }
    }

    public static bool IsBuildArtifactRuleId(string? ruleId) =>
        !string.IsNullOrWhiteSpace(ruleId)
        && ruleId.StartsWith(RuleIdPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 全部内置语言/生态的编译产物锚点规范（同级锚点校验 + 目录内二次锚点）。
    /// </summary>
    public static IReadOnlyList<BuildArtifactMatcherSpec> AllMatchers { get; } =
    [
        new BuildArtifactMatcherSpec(
            RuleId: RuleJavaMaven,
            EcosystemLabel: "Java (Maven)",
            ArtifactDirectoryNames: ["target"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["pom.xml"]),

        new BuildArtifactMatcherSpec(
            RuleId: RuleJavaGradle,
            EcosystemLabel: "Java / Android (Gradle)",
            ArtifactDirectoryNames: ["build", ".gradle"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts"]),

        new BuildArtifactMatcherSpec(
            RuleId: RuleNodeModules,
            EcosystemLabel: "Node.js 依赖",
            ArtifactDirectoryNames: ["node_modules"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["package.json"],
            MayContainInternalReparsePoints: true),

        new BuildArtifactMatcherSpec(
            RuleId: RuleFrontendBuild,
            EcosystemLabel: "前端框架构建",
            ArtifactDirectoryNames: [".next", ".nuxt", ".svelte-kit", ".vite", ".turbo", ".parcel-cache", "dist"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [@".angular\cache"],
            RequiredSiblingAnchors: ["package.json"]),

        new BuildArtifactMatcherSpec(
            RuleId: RuleRustTarget,
            EcosystemLabel: "Rust (Cargo)",
            ArtifactDirectoryNames: ["target"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["Cargo.toml"]),

        new BuildArtifactMatcherSpec(
            RuleId: RuleDotNetBinObj,
            EcosystemLabel: ".NET / C#",
            ArtifactDirectoryNames: ["bin", "obj"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["*.csproj", "*.fsproj", "*.vbproj"]),

        new BuildArtifactMatcherSpec(
            RuleId: RulePythonCache,
            EcosystemLabel: "Python 缓存",
            ArtifactDirectoryNames: ["__pycache__", ".pytest_cache", ".mypy_cache", ".ruff_cache", ".tox", ".nox"],
            ArtifactDirectoryWildcards: ["*.egg-info"],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["pyproject.toml", "setup.py", "requirements.txt", "Pipfile", "*.py"]),

        new BuildArtifactMatcherSpec(
            RuleId: RulePythonVenv,
            EcosystemLabel: "Python 虚拟环境",
            ArtifactDirectoryNames: [".venv", "venv"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["pyproject.toml", "setup.py", "requirements.txt", "Pipfile"],
            RequiredInnerFiles: ["pyvenv.cfg"],
            MayContainInternalReparsePoints: true),

        new BuildArtifactMatcherSpec(
            RuleId: RuleCppCMake,
            EcosystemLabel: "C / C++ (CMake)",
            ArtifactDirectoryNames: ["build"],
            ArtifactDirectoryWildcards: ["cmake-build-*"],
            ArtifactNestedRelativePaths: [@"out\build"],
            RequiredSiblingAnchors: ["CMakeLists.txt"],
            RequiredInnerFiles: ["CMakeCache.txt"]),

        new BuildArtifactMatcherSpec(
            RuleId: RuleFlutterDart,
            EcosystemLabel: "Flutter / Dart",
            ArtifactDirectoryNames: ["build", ".dart_tool"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["pubspec.yaml"]),

        new BuildArtifactMatcherSpec(
            RuleId: RulePhpVendor,
            EcosystemLabel: "PHP (Composer)",
            ArtifactDirectoryNames: ["vendor"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["composer.json"],
            SecondaryRequiredSiblingAnchors: ["composer.lock"]),

        // Unity 工程产物（必须同时存在 Assets 与 ProjectSettings 目录）
        new BuildArtifactMatcherSpec(
            RuleId: RuleGameEngine,
            EcosystemLabel: "Unity 工程缓存",
            ArtifactDirectoryNames: ["Library", "Temp", "Obj"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["Assets"],
            SecondaryRequiredSiblingAnchors: ["ProjectSettings"],
            RequireSiblingAnchorDirectories: true),

        // Unreal Engine 工程产物（同级必须存在 *.uproject）
        new BuildArtifactMatcherSpec(
            RuleId: RuleGameEngine,
            EcosystemLabel: "Unreal 工程缓存",
            ArtifactDirectoryNames: ["Intermediate", "DerivedDataCache"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["*.uproject"]),

        // Zig
        new BuildArtifactMatcherSpec(
            RuleId: RuleOtherLanguages,
            EcosystemLabel: "Zig 构建产物",
            ArtifactDirectoryNames: ["zig-cache", ".zig-cache", "zig-out"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["build.zig"]),

        // Elixir
        new BuildArtifactMatcherSpec(
            RuleId: RuleOtherLanguages,
            EcosystemLabel: "Elixir 构建产物",
            ArtifactDirectoryNames: ["_build"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["mix.exs"]),

        // Scala / SBT
        new BuildArtifactMatcherSpec(
            RuleId: RuleOtherLanguages,
            EcosystemLabel: "Scala (SBT)",
            ArtifactDirectoryNames: ["target", ".bloop"],
            ArtifactDirectoryWildcards: [],
            ArtifactNestedRelativePaths: [],
            RequiredSiblingAnchors: ["build.sbt"])
    ];

    public static FrozenDictionary<string, BuildArtifactMatcherSpec[]> MatchersByRuleId { get; } =
        AllMatchers
            .GroupBy(m => m.RuleId, StringComparer.OrdinalIgnoreCase)
            .ToFrozenDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 用于智能探测工作区/项目根的精确标记文件名或目录名（含 .git 与各语言主流工程配置文件）。
    /// </summary>
    public static FrozenSet<string> ExactProjectMarkerNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        "pom.xml",
        "build.gradle",
        "build.gradle.kts",
        "settings.gradle",
        "settings.gradle.kts",
        "package.json",
        "Cargo.toml",
        "pyproject.toml",
        "setup.py",
        "requirements.txt",
        "Pipfile",
        "CMakeLists.txt",
        "pubspec.yaml",
        "composer.json",
        "build.zig",
        "mix.exs",
        "build.sbt",
        "ProjectSettings",
        "Directory.Build.props"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 用于智能探测的通配项目标记扩展名（.csproj / .fsproj / .vbproj / .sln / .uproject）。
    /// </summary>
    public static string[] WildcardProjectMarkerPatterns { get; } =
    [
        "*.csproj",
        "*.fsproj",
        "*.vbproj",
        "*.sln",
        "*.uproject"
    ];

    /// <summary>
    /// 常见开发者工作区目录名（位于各固定磁盘顶层或用户目录下时优先深入发现）。
    /// </summary>
    public static FrozenSet<string> KnownWorkspaceFolderNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "code",
        "codes",
        "dev",
        "develop",
        "development",
        "work",
        "workspace",
        "workspaces",
        "project",
        "projects",
        "repo",
        "repos",
        "repository",
        "repositories",
        "src",
        "source",
        "git",
        "github",
        "gitlab",
        "gitee",
        "orca",
        "ideaprojects",
        "webstormprojects",
        "pycharmprojects",
        "golandprojects",
        "riderprojects",
        "clionprojects",
        "androidstudioprojects",
        "java",
        "frontend",
        "backend",
        "rust",
        "dotnet",
        "python",
        "flutter",
        "unity",
        "unreal"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 用户目录下常见的默认 IDE / 工具代码子路径（自动存在性探测）。
    /// </summary>
    public static string[] CommonUserProfileRelativeRoots { get; } =
    [
        @"source\repos",
        "Projects",
        "IdeaProjects",
        "WebstormProjects",
        "PycharmProjects",
        "GolandProjects",
        "RiderProjects",
        "ClionProjects",
        "AndroidStudioProjects",
        "workspace",
        "workspaces",
        "code",
        "dev",
        "work",
        "git",
        "repos",
        "orca",
        @"Documents\GitHub",
        @"Documents\Visual Studio 2022\Projects",
        @"Documents\Visual Studio 2026\Projects",
        @"Documents\Unreal Projects"
    ];

    /// <summary>
    /// 磁盘顶层与遍历过程中绝对禁止进入的系统/应用/隔离目录名（防止误扫程序安装目录与系统区）。
    /// </summary>
    public static FrozenSet<string> ForbiddenTraversalRootNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Windows",
        "Program Files",
        "Program Files (x86)",
        "ProgramData",
        "AppData",
        "$Recycle.Bin",
        "$WinREAgent",
        "System Volume Information",
        "PerfLogs",
        "Recovery",
        "MSOCache",
        "OneDriveTemp",
        "Windows.old",
        "Config.Msi",
        "Drivers",
        "Intel",
        "AMD",
        "NVIDIA",
        "SteamLibrary",
        "XboxGames",
        "WpSystem",
        "WindowsApps",
        QuarantineStore.QuarantineFolderName
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 遍历项目树时遇到即剪枝跳过的非源码内部目录（避免进入版本库与依赖深渊重复计数）。
    /// </summary>
    public static FrozenSet<string> PrunedInternalDirectoryNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".hg",
        ".svn",
        ".vs",
        ".idea",
        "node_modules",
        ".pnpm-store",
        ".yarn",
        "__pycache__",
        ".venv",
        "venv",
        ".tox",
        ".nox",
        ".dart_tool",
        ".next",
        ".nuxt",
        ".svelte-kit",
        ".turbo",
        ".parcel-cache",
        ".gradle",
        "DerivedDataCache",
        "Intermediate",
        "zig-cache",
        ".zig-cache",
        "zig-out",
        "_build",
        ".bloop",
        QuarantineStore.QuarantineFolderName
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 常见包管理器缓存、全局依赖安装目录与语言运行时/SDK 安装目录名（严禁被编译产物扫描器当作源码项目遍历）。
    /// 例如 D:\Java_Programs\nodejs\node_cache 内含 Bun/npm 解包后的 package.json + dist，若误清 dist 会破坏缓存完整性。
    /// </summary>
    public static FrozenSet<string> PrunedRuntimeAndPackageStoreNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "node_cache",
        "node_global",
        "npm-cache",
        "npm_cache",
        "_cacache",
        "_npx",
        "pnpm-store",
        ".pnpm-store",
        "pnpm",
        "yarn-cache",
        "bun-cache",
        ".bun",
        ".npm",
        ".m2",
        ".cargo",
        ".rustup",
        ".nuget",
        ".conda",
        ".pip",
        ".uv",
        "site-packages",
        "dist-packages",
        "miniconda3",
        "anaconda3",
        "nvm",
        "fnm",
        "volta",
        "scoop",
        "chocolatey",
        "vcpkg",
        "nodejs",
        "jdk",
        "jre",
        "android-sdk",
        "flutter_sdk",
        "msys64",
        "mingw64",
        "cygwin64"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 若目录内直接包含这些运行时/工具链可执行文件，说明是语言运行时或 SDK 安装目录，绝非用户源码项目。
    /// </summary>
    public static FrozenSet<string> RuntimeExecutableMarkerFileNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "node.exe",
        "npm.cmd",
        "bun.exe",
        "python.exe",
        "conda.exe",
        "rustup.exe",
        "cargo.exe",
        "dotnet.exe",
        "javac.exe",
        "go.exe",
        "php.exe"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 已安装桌面软件 / Electron / Chromium / IDE 的典型发行版指纹文件。
    /// 一旦目录内直接包含这些文件，说明它是已安装的软件本体目录（例如 D:\Java_Programs\Trae CN、VS Code、Apifox、JetBrains IDE），
    /// 其内部的 node_modules / resources\app 属于软件运行依赖，严禁当作用户项目编译产物扫描或清理。
    /// </summary>
    public static FrozenSet<string> InstalledAppMarkerFileNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "icudtl.dat",
        "v8_context_snapshot.bin",
        "snapshot_blob.bin",
        "chrome_100_percent.pak",
        "chrome_200_percent.pak",
        "resources.pak",
        "ffmpeg.dll",
        "libEGL.dll",
        "libGLESv2.dll",
        "vk_swiftshader.dll",
        "LICENSES.chromium.html",
        "electron.exe",
        "product-info.json",
        ".eclipseproduct",
        "Qt5Core.dll",
        "Qt6Core.dll",
        "UnityPlayer.dll",
        "unins000.exe",
        "unins001.exe",
        "uninst.exe",
        "uninstall.exe"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] AncestorInstalledAppFastCheckFiles =
    [
        "icudtl.dat",
        "ffmpeg.dll",
        "chrome_100_percent.pak",
        "resources.pak",
        "product-info.json",
        "unins000.exe",
        "uninstall.exe",
        "node.exe",
        "python.exe"
    ];

    /// <summary>
    /// 判断单个文件名是否属于语言运行时或已安装桌面软件指纹文件。
    /// </summary>
    public static bool IsRuntimeOrInstalledAppMarkerFile(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        if (RuntimeExecutableMarkerFileNames.Contains(fileName)) return true;
        if (InstalledAppMarkerFileNames.Contains(fileName)) return true;
        if (fileName.StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase)
            && fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    /// <summary>
    /// 根据目录内的直接文件列表判断其是否为语言运行时或已安装桌面软件根目录。
    /// </summary>
    public static bool LooksLikeInstalledApplicationOrRuntimeDirectory(
        IEnumerable<string> directFileNames,
        bool hasProjectAnchor)
    {
        int exeCount = 0;
        int dllCount = 0;
        foreach (string name in directFileNames)
        {
            if (IsRuntimeOrInstalledAppMarkerFile(name)) return true;
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exeCount++;
            else if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) dllCount++;
        }

        // 无任何源码项目锚点，且直接包含 .exe 与 >=3 个 .dll，判定为已安装软件二进制目录
        return !hasProjectAnchor && exeCount >= 1 && dllCount >= 3;
    }

    /// <summary>
    /// 判断完整路径是否命中 Electron / 打包桌面应用的内部资源路径段（如 \resources\app、\app.asar.unpacked）。
    /// </summary>
    public static bool HasInstalledAppBundleSegment(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        string[] segments = fullPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 1; i < segments.Length; i++)
        {
            string seg = segments[i];
            if (seg.EndsWith(".asar.unpacked", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (i + 1 < segments.Length
                && seg.Equals("resources", StringComparison.OrdinalIgnoreCase)
                && (segments[i + 1].Equals("app", StringComparison.OrdinalIgnoreCase)
                    || segments[i + 1].EndsWith(".asar.unpacked", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 向上检查有限层祖先目录是否包含已安装软件/运行时指纹文件（防止用户自定义扫描目录或 MFT 绕过顶层剪枝）。
    /// </summary>
    public static bool IsInsideInstalledApplicationTree(string? dirPath, int maxLevelsUp = 4)
    {
        if (string.IsNullOrWhiteSpace(dirPath)) return false;
        string? current = dirPath.TrimEnd('\\');
        for (int level = 0; level <= maxLevelsUp && !string.IsNullOrWhiteSpace(current) && current.Length > 3; level++)
        {
            string ext = SafeFileOperations.ToExtendedPath(current);
            foreach (string marker in AncestorInstalledAppFastCheckFiles)
            {
                if (File.Exists(Path.Combine(ext, marker)))
                {
                    return true;
                }
            }

            current = Path.GetDirectoryName(current);
        }
        return false;
    }

    /// <summary>
    /// 判断单个目录名是否属于包管理器缓存、解包仓库（如 Bun 的 pkg@1.0.0@@@1）或语言运行时目录。
    /// </summary>
    public static bool IsPackageStoreOrRuntimeDirectoryName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (PrunedRuntimeAndPackageStoreNames.Contains(name)) return true;
        if (name.Contains("@@@", StringComparison.Ordinal) || name.Contains("@@", StringComparison.Ordinal)) return true;
        if (name.EndsWith(".dist-info", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// 判断完整路径是否位于任意包管理器缓存/运行时特征目录段之下。
    /// </summary>
    public static bool HasPackageStoreOrRuntimeSegment(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        string[] segments = fullPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 1; i < segments.Length; i++)
        {
            if (IsPackageStoreOrRuntimeDirectoryName(segments[i]))
            {
                return true;
            }
        }
        return false;
    }

    public static bool IsProjectMarkerEntryName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (ExactProjectMarkerNames.Contains(name)) return true;

        foreach (string pattern in WildcardProjectMarkerPatterns)
        {
            if (FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsUnderForbiddenSystemOrAppData(string normalizedPath, SafetyPolicyEnvironment env)
    {
        return MatchesAnyRoot(normalizedPath, env.WindowsDirectories)
            || MatchesAnyRoot(normalizedPath, env.ProgramFilesDirectories)
            || MatchesAnyRoot(normalizedPath, env.ProgramDataDirectories)
            || MatchesAnyRoot(normalizedPath, env.AppDataRoots)
            || MatchesAnyRoot(normalizedPath, env.ToolAndStateDirectories);
    }

    private static bool MatchesAnyRoot(string normalizedPath, string[] roots)
    {
        foreach (string root in roots)
        {
            if (!string.IsNullOrWhiteSpace(root) && PathIdentityService.IsWithin(normalizedPath, root))
            {
                return true;
            }
        }
        return false;
    }

    public static bool MatchesAnchorPattern(string entryName, string anchorPattern)
    {
        if (anchorPattern.Contains('*') || anchorPattern.Contains('?'))
        {
            return FileSystemName.MatchesSimpleExpression(anchorPattern, entryName, ignoreCase: true);
        }

        return entryName.Equals(anchorPattern, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 执行前实时校验某个产物目录的同级项目锚点（及必需的目录内锚点）是否仍然完好。
    /// </summary>
    public static bool VerifyLiveAnchorsExist(BuildArtifactDirectoryTarget target)
    {
        if (!MatchersByRuleId.TryGetValue(target.RuleId, out BuildArtifactMatcherSpec[]? specs))
        {
            return false;
        }

        string projectDirExt = SafeFileOperations.ToExtendedPath(target.ProjectRootPath);
        string artifactDirExt = SafeFileOperations.ToExtendedPath(target.ArtifactPath);
        if (!Directory.Exists(projectDirExt) || !Directory.Exists(artifactDirExt))
        {
            return false;
        }

        // 额外护栏：绝不允许命中包缓存/全局依赖/运行时目录，也绝不允许产物目录内部直接包含 .git 版本库
        if (HasPackageStoreOrRuntimeSegment(target.ArtifactPath)
            || Directory.Exists(Path.Combine(artifactDirExt, ".git")))
        {
            return false;
        }

        string[] siblingFiles;
        string[] siblingDirs;
        try
        {
            siblingFiles = Directory.GetFiles(projectDirExt).Select(Path.GetFileName).Where(n => n is not null).Cast<string>().ToArray();
            siblingDirs = Directory.GetDirectories(projectDirExt).Select(Path.GetFileName).Where(n => n is not null).Cast<string>().ToArray();
        }
        catch
        {
            return false;
        }

        foreach (BuildArtifactMatcherSpec spec in specs)
        {
            if (!MatchesSpecArtifactName(spec, target.ProjectRootPath, target.ArtifactPath))
            {
                continue;
            }

            bool primaryOk = HasMatchingSibling(spec.RequiredSiblingAnchors, spec.RequireSiblingAnchorDirectories ? siblingDirs : siblingFiles);
            if (!primaryOk) continue;

            if (spec.SecondaryRequiredSiblingAnchors is { Length: > 0 })
            {
                bool secondaryOk = HasMatchingSibling(spec.SecondaryRequiredSiblingAnchors, spec.RequireSiblingAnchorDirectories ? siblingDirs : siblingFiles);
                if (!secondaryOk) continue;
            }

            if (spec.RequiredInnerFiles is { Length: > 0 }
                && !HasRequiredInnerFile(spec, target.ArtifactFolderName, artifactDirExt))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private static bool MatchesSpecArtifactName(BuildArtifactMatcherSpec spec, string projectRoot, string artifactPath)
    {
        string folderName = Path.GetFileName(artifactPath);
        if (spec.ArtifactDirectoryNames.Contains(folderName, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string wc in spec.ArtifactDirectoryWildcards)
        {
            if (FileSystemName.MatchesSimpleExpression(wc, folderName, ignoreCase: true))
            {
                return true;
            }
        }

        foreach (string rel in spec.ArtifactNestedRelativePaths)
        {
            string expected = PathIdentityService.Normalize(Path.Combine(projectRoot, rel));
            if (expected.Equals(PathIdentityService.Normalize(artifactPath), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasMatchingSibling(string[] anchors, string[] entries)
    {
        foreach (string anchor in anchors)
        {
            foreach (string entry in entries)
            {
                if (MatchesAnchorPattern(entry, anchor))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasRequiredInnerFile(BuildArtifactMatcherSpec spec, string artifactFolderName, string artifactDirExt)
    {
        // 对于 CMake 的 cmake-build-* 目录，允许直接命中，不必强制有 CMakeCache.txt；普通 build 目录必须含 CMakeCache.txt
        if (spec.RuleId.Equals(RuleCppCMake, StringComparison.OrdinalIgnoreCase)
            && artifactFolderName.StartsWith("cmake-build-", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string required in spec.RequiredInnerFiles!)
        {
            if (File.Exists(Path.Combine(artifactDirExt, required)))
            {
                return true;
            }
        }

        return false;
    }
}

using System.IO;
using System.Text.Json;
using MigrationCore.Models.Cleanup;

namespace MigrationCore.Services.Cleanup;

/// <summary>
/// 项目编译产物扫描偏好（自定义代码目录、排除目录、活跃项目保护天数与智能发现开关）的原子持久化存储。
/// </summary>
public sealed class BuildArtifactSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string SettingsFilePath { get; }

    public BuildArtifactSettingsStore(string? settingsFilePath = null)
    {
        SettingsFilePath = string.IsNullOrWhiteSpace(settingsFilePath)
            ? GetDefaultSettingsFilePath()
            : settingsFilePath;
    }

    public static string GetDefaultSettingsFilePath()
    {
        string baseDir = MigrationRuntime.IsTestLab
            ? (Path.GetDirectoryName(MigrationRuntime.TransactionDirectory) ?? MigrationRuntime.TransactionDirectory)
            : AppStateDirectoryService.GetProductionStateRoot();
        return Path.Combine(baseDir, "build-artifact-settings.json");
    }

    public BuildArtifactScanSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
            {
                return BuildArtifactScanSettings.CreateDefault();
            }

            string json = File.ReadAllText(SettingsFilePath);
            BuildArtifactScanSettings? loaded = JsonSerializer.Deserialize<BuildArtifactScanSettings>(json, JsonOptions);
            return Normalize(loaded ?? BuildArtifactScanSettings.CreateDefault());
        }
        catch
        {
            return BuildArtifactScanSettings.CreateDefault();
        }
    }

    public BuildArtifactScanSettings Save(BuildArtifactScanSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        BuildArtifactScanSettings normalized = Normalize(settings);

        string? dir = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = SettingsFilePath + ".tmp";
        string json = JsonSerializer.Serialize(normalized, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, SettingsFilePath, overwrite: true);
        return normalized;
    }

    public static BuildArtifactScanSettings Normalize(BuildArtifactScanSettings settings)
    {
        int clampedDays = Math.Clamp(settings.ActiveProjectProtectionDays, 0, 365);
        return new BuildArtifactScanSettings
        {
            CustomWorkspaceRoots = NormalizePathList(settings.CustomWorkspaceRoots),
            ExcludedWorkspaceRoots = NormalizePathList(settings.ExcludedWorkspaceRoots),
            ActiveProjectProtectionDays = clampedDays,
            EnableSmartDiscovery = settings.EnableSmartDiscovery,
            EnableNonNtfsSmartDiscovery = settings.EnableNonNtfsSmartDiscovery
        };
    }

    private static string[] NormalizePathList(string[]? rawPaths)
    {
        if (rawPaths is null || rawPaths.Length == 0)
        {
            return [];
        }

        var result = new List<string>(rawPaths.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string trimmed = raw.Trim();
            try
            {
                string normalized = PathIdentityService.Normalize(trimmed);
                if (seen.Add(normalized))
                {
                    result.Add(normalized);
                }
            }
            catch
            {
                // 忽略非法路径字符串
            }
        }

        return result.ToArray();
    }
}

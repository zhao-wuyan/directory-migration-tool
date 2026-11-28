using System.IO;
using System.Text.Json;
using MigrationCore.Models.Mcp;

namespace MigrationCore.Services.Mcp;

/// <summary>
/// 本地 MCP 开关与权限偏好持久化存储。
/// </summary>
public sealed class McpSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string SettingsFilePath { get; }

    public McpSettingsStore(string? settingsFilePath = null)
    {
        SettingsFilePath = string.IsNullOrWhiteSpace(settingsFilePath)
            ? GetDefaultSettingsFilePath()
            : settingsFilePath;
    }

    public static string GetDefaultSettingsFilePath()
    {
        string baseDir = MigrationRuntime.IsTestLab
            ? (Path.GetDirectoryName(MigrationRuntime.TransactionDirectory) ?? MigrationRuntime.TransactionDirectory)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MoveWithSymlinkWPF");
        return Path.Combine(baseDir, "mcp-settings.json");
    }

    public McpSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
            {
                return new McpSettings();
            }

            string json = File.ReadAllText(SettingsFilePath);
            return JsonSerializer.Deserialize<McpSettings>(json, JsonOptions) ?? new McpSettings();
        }
        catch
        {
            return new McpSettings();
        }
    }

    public McpSettings Save(McpSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string? dir = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = SettingsFilePath + ".tmp";
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, SettingsFilePath, overwrite: true);
        return settings;
    }
}

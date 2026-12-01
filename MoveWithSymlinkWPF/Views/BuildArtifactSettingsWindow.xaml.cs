using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MigrationCore.Models.Cleanup;
using MigrationCore.Services;
using MigrationCore.Services.Cleanup;
using MigrationCore.Services.Safety;
using MoveWithSymlinkWPF.Helpers;

namespace MoveWithSymlinkWPF.Views;

/// <summary>
/// 项目编译产物与依赖扫描偏好弹窗（自定义代码根目录、排除目录、智能发现与活跃项目保护天数）。
/// </summary>
public partial class BuildArtifactSettingsWindow : Window
{
    private readonly ObservableCollection<string> _customRoots = [];
    private readonly ObservableCollection<string> _excludedRoots = [];

    public BuildArtifactScanSettings? ResultSettings { get; private set; }

    public BuildArtifactSettingsWindow(BuildArtifactScanSettings currentSettings, bool hasExistingSnapshot)
    {
        InitializeComponent();

        BuildArtifactScanSettings normalized = BuildArtifactSettingsStore.Normalize(currentSettings);
        SmartDiscoveryCheckBox.IsChecked = normalized.EnableSmartDiscovery;

        foreach (string p in normalized.CustomWorkspaceRoots) _customRoots.Add(p);
        foreach (string p in normalized.ExcludedWorkspaceRoots) _excludedRoots.Add(p);

        CustomRootsListBox.ItemsSource = _customRoots;
        ExcludedRootsListBox.ItemsSource = _excludedRoots;

        SelectActiveDaysItem(normalized.ActiveProjectProtectionDays);
        if (hasExistingSnapshot)
        {
            SaveButton.Content = "保存并刷新编译产物";
            FooterHintText.Text = "保存后仅局部刷新编译产物分类（秒级完成，不重扫其他规则）。";
        }
    }

    private void SelectActiveDaysItem(int days)
    {
        foreach (object item in ActiveDaysComboBox.Items)
        {
            if (item is ComboBoxItem cbi && int.TryParse(cbi.Tag?.ToString(), out int tagDays) && tagDays == days)
            {
                ActiveDaysComboBox.SelectedItem = cbi;
                return;
            }
        }

        ActiveDaysComboBox.SelectedIndex = 0;
    }

    private int GetSelectedActiveDays()
    {
        if (ActiveDaysComboBox.SelectedItem is ComboBoxItem cbi && int.TryParse(cbi.Tag?.ToString(), out int days))
        {
            return days;
        }
        return BuildArtifactScanSettings.DefaultActiveProjectProtectionDays;
    }

    private void AddCustomRootButton_OnClick(object sender, RoutedEventArgs e)
    {
        string? picked = PickFolder("选择自定义代码根目录");
        if (picked is null) return;

        SafetyPolicyEnvironment env = SafetyPolicyEnvironment.CreateDefault();
        if (BuildArtifactCatalog.IsUnderForbiddenSystemOrAppData(picked, env))
        {
            CustomMessageBox.ShowWarning(
                "安全保护：不支持将系统目录、Program Files、ProgramData 或 AppData 添加为代码扫描目录。",
                "目录受保护");
            return;
        }

        if (!_customRoots.Any(r => r.Equals(picked, StringComparison.OrdinalIgnoreCase)))
        {
            _customRoots.Add(picked);
        }
    }

    private void RemoveCustomRootButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (CustomRootsListBox.SelectedItem is string selected)
        {
            _customRoots.Remove(selected);
        }
    }

    private void AddExcludedRootButton_OnClick(object sender, RoutedEventArgs e)
    {
        string? picked = PickFolder("选择要排除扫描的代码/项目目录");
        if (picked is null) return;

        if (!_excludedRoots.Any(r => r.Equals(picked, StringComparison.OrdinalIgnoreCase)))
        {
            _excludedRoots.Add(picked);
        }
    }

    private void RemoveExcludedRootButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (ExcludedRootsListBox.SelectedItem is string selected)
        {
            _excludedRoots.Remove(selected);
        }
    }

    private static string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return null;
        }

        try
        {
            string norm = PathIdentityService.Normalize(dialog.FolderName);
            return Directory.Exists(norm) ? norm : null;
        }
        catch
        {
            return null;
        }
    }

    private void SaveButton_OnClick(object sender, RoutedEventArgs e)
    {
        ResultSettings = BuildArtifactSettingsStore.Normalize(new BuildArtifactScanSettings
        {
            EnableSmartDiscovery = SmartDiscoveryCheckBox.IsChecked == true,
            ActiveProjectProtectionDays = GetSelectedActiveDays(),
            CustomWorkspaceRoots = _customRoots.ToArray(),
            ExcludedWorkspaceRoots = _excludedRoots.ToArray()
        });

        DialogResult = true;
        Close();
    }

    private void CancelButton_OnClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}

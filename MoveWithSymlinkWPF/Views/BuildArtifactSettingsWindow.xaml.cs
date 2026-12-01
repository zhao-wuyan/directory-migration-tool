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
/// 项目编译产物与依赖扫描偏好弹窗（自定义代码根目录、排除目录、智能发现、非 NTFS 卷开关与活跃项目保护天数）。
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
        NonNtfsSmartDiscoveryCheckBox.IsChecked = normalized.EnableNonNtfsSmartDiscovery;
        UpdateNonNtfsCheckBoxState();
        PopulateNonNtfsDriveHint();

        foreach (string p in normalized.CustomWorkspaceRoots) _customRoots.Add(p);
        foreach (string p in normalized.ExcludedWorkspaceRoots) _excludedRoots.Add(p);

        CustomRootsItemsControl.ItemsSource = _customRoots;
        ExcludedRootsItemsControl.ItemsSource = _excludedRoots;
        _customRoots.CollectionChanged += (_, _) => UpdateEmptyStates();
        _excludedRoots.CollectionChanged += (_, _) => UpdateEmptyStates();
        UpdateEmptyStates();

        SelectActiveDaysRadio(normalized.ActiveProjectProtectionDays);
        if (hasExistingSnapshot)
        {
            SaveButton.Content = "保存并刷新编译产物";
            FooterHintText.Text = "保存后仅局部刷新编译产物分类，不重扫其他规则。";
        }
    }

    private void UpdateEmptyStates()
    {
        CustomRootsEmptyText.Visibility = _customRoots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ExcludedRootsEmptyText.Visibility = _excludedRoots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectActiveDaysRadio(int days)
    {
        RadioButton target = days switch
        {
            0 => ActiveDays0Radio,
            14 => ActiveDays14Radio,
            30 => ActiveDays30Radio,
            _ => ActiveDays7Radio
        };
        target.IsChecked = true;
    }

    private int GetSelectedActiveDays()
    {
        if (ActiveDays0Radio.IsChecked == true) return 0;
        if (ActiveDays14Radio.IsChecked == true) return 14;
        if (ActiveDays30Radio.IsChecked == true) return 30;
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

    private void RemoveCustomRootItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string path)
        {
            _customRoots.Remove(path);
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

    private void RemoveExcludedRootItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string path)
        {
            _excludedRoots.Remove(path);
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

    private void SmartDiscoveryCheckBox_OnChanged(object sender, RoutedEventArgs e) =>
        UpdateNonNtfsCheckBoxState();

    private void UpdateNonNtfsCheckBoxState()
    {
        if (NonNtfsSmartDiscoveryCheckBox is null || SmartDiscoveryCheckBox is null) return;
        NonNtfsSmartDiscoveryCheckBox.IsEnabled = SmartDiscoveryCheckBox.IsChecked == true;
    }

    private void PopulateNonNtfsDriveHint()
    {
        string[] nonNtfsDrives = BuildArtifactCatalog.DetectLocalNonNtfsFixedDrives();
        NonNtfsDriveHintText.Text = nonNtfsDrives.Length > 0
            ? $"当前检测到非 NTFS 固定卷：{string.Join("、", nonNtfsDrives)}。默认关闭以避免整盘遍历拖慢扫描；关闭时仍会扫描下方手动添加的自定义代码目录。"
            : "本机当前未检测到非 NTFS 固定卷。默认关闭以保持扫描流畅；关闭时仍会扫描下方手动添加的自定义代码目录。";
    }

    private void SaveButton_OnClick(object sender, RoutedEventArgs e)
    {
        ResultSettings = BuildArtifactSettingsStore.Normalize(new BuildArtifactScanSettings
        {
            EnableSmartDiscovery = SmartDiscoveryCheckBox.IsChecked == true,
            EnableNonNtfsSmartDiscovery = NonNtfsSmartDiscoveryCheckBox.IsChecked == true,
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

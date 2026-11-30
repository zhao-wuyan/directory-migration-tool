using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MigrationCore.Models;
using MigrationCore.Models.Cleanup;
using MigrationCore.Models.Scanning;
using MigrationCore.Services.Safety;
using MigrationCore.Services.Cleanup;
using MoveWithSymlinkWPF.Helpers;
using MoveWithSymlinkWPF.ViewModels;
using MoveWithSymlinkWPF.Views;

/// <summary>
/// 默认保护依赖缓存的 WPF 交互用例：仅使用合成扫描结果，不读取/修改用户真实包缓存。
/// 覆盖默认关闭、临时包含后的体积/盘符/分组汇总、详情切换与重扫复位、确认框同卷隔离锁定，
/// 并渲染实际 WPF 视觉树截图供人工核验。
/// </summary>
internal static class PackageCacheProtectionUiCases
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task RunAsync(Func<string, Func<Task>, Task> test)
    {
        await test("PackageCacheProtectionUi-default-off-toggle-totals-reset-and-rendered-screenshot", () =>
        {
            Exception? staError = null;
            var sta = new Thread(() =>
            {
                try
                {
                    EnsureApplicationResources();

                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    CleanupRuleDefinition npmRule = BuiltInCleanupRules.FindById("dev-npm-cache")!;
                    CleanupRuleDefinition tempRule = BuiltInCleanupRules.FindById("sys-temp-24h")!;
                    const long protectedBytes = 3L * 1024 * 1024 + 512 * 1024;
                    const string publicPath = @"C:\SyntheticPublic\temp\public-temp.tmp";
                    const string firstProtectedPath = @"D:\SyntheticProtected\npm-cache\_cacache\content-v2\sha512\aa";
                    const string secondProtectedPath = @"D:\SyntheticProtected\npm-cache\_cacache\content-v2\sha512\bb";
                    string protectedRoot = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(firstProtectedPath))!)!;

                    var protectedExpectation = new CleanupDirectoryExpectation(
                        protectedRoot,
                        ExpectedRootIdentity: null,
                        now,
                        [
                            new CleanupFileExpectation(firstProtectedPath, 0, 2L * 1024 * 1024, now.UtcTicks),
                            new CleanupFileExpectation(secondProtectedPath, 0, 1024L * 1024 + 512 * 1024, now.UtcTicks)
                        ]);

                    var protectedOnly = new CleanupRuleScanResult(
                        npmRule, [], [], 0, 0, 0, 0, [], true, "仅含默认保护项", now)
                    {
                        ProtectedPackageExpectations = [protectedExpectation],
                        ProtectedPackagePreviewItems =
                        [
                            new CleanupPreviewItem("p1", "aa", firstProtectedPath, 2L * 1024 * 1024, now.UtcTicks, 0, false, "默认保护", "企业源私有包，无法确认可重新下载"),
                            new CleanupPreviewItem("p2", "bb", secondProtectedPath, 1024L * 1024 + 512 * 1024, now.UtcTicks, 0, false, "默认保护", "来源不明，可能影响离线构建")
                        ]
                    };

                    var publicTemp = new CleanupRuleScanResult(
                        tempRule,
                        [new CleanupPreviewItem("public-1", "public-temp.tmp", publicPath, 2L * 1024 * 1024, now.UtcTicks, 0, false, "临时文件", null)],
                        [], 2L * 1024 * 1024, 3, 0, 0, [], true, "公开临时文件可清理", now);
                    var snapshot = new CleanupScanSnapshot(
                        Guid.NewGuid(), now, MigrationSafetyPolicy.CurrentPolicyVersion, BuiltInCleanupRules.CurrentRuleVersion,
                        [protectedOnly, publicTemp], 2L * 1024 * 1024, 2L * 1024 * 1024, 0, 0);

                    var page = new CleanupPage();
                    CleanupViewModel vm = page.ViewModel;
                    vm.ApplyScanSnapshot(snapshot);

                    CleanupRuleItemViewModel item = vm.AllRuleItems.Single(i => i.RuleId == npmRule.RuleId);
                    CleanupRuleItemViewModel other = vm.AllRuleItems.Single(i => i.RuleId == tempRule.RuleId);
                    vm.SelectRuleCommand.Execute(item);

                    // 1. 默认关闭：保护项可见但绝不进入勾选/总计，也不自动勾选。
                    Require(!item.IsProtectedPackagesIncluded && !vm.SelectedRuleIncludesProtectedPackages,
                        "Protected package opt-in must default OFF");
                    Require(item.HasProtectedPackages && item.ProtectedPackageCount == 2 && item.ProtectedPackageBytes == protectedBytes,
                        "Protected count/bytes must remain available for the detail panel");
                    Require(item.TotalBytes == 0 && item.EffectiveScanResult.ProtectedPackageBytes == protectedBytes
                        && item.EffectiveScanResult.TotalBytes == 0,
                        "Base/effective total must exclude protected bytes until explicit opt-in");
                    Require(!item.CanCheck && !item.IsChecked && vm.CheckedRuleCount == 0 && !vm.CanExecuteSelected,
                        "Protected-only rule must not become selectable or auto-checked by default");
                    Require(vm.CanToggleProtectedPackages && vm.ProtectedPackageToggleText.Contains("包含默认保护项"),
                        "Protection control must stay available even when there are no public candidates");
                    var protectionSwitch = (CheckBox)page.FindName("ProtectedPackagesSwitch");
                    Require(protectionSwitch.IsChecked == false && protectionSwitch.IsEnabled,
                        "The visible protection switch must start OFF and stay operable");
                    string offShot = Capture(page, "switch-off", 1440, 900);
                    Console.WriteLine($"[PackageCacheProtectionUiCases] switch-off screenshot: {offShot}");

                    // 2. 临时包含：有效结果、谨慎档、同卷隔离与明细原因同步，但不自动勾选。
                    typeof(System.Windows.Controls.Primitives.ToggleButton)
                        .GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(protectionSwitch, null);
                    Require(protectionSwitch.IsChecked == true,
                        "The visible protection switch must follow the included state after activation");
                    Require(item.IsProtectedPackagesIncluded && item.EffectiveScanResult.IncludesProtectedPackages,
                        "Toggling ON must use the effective scan result");
                    Require(item.Tier == CleanupRecommendationTier.Caution && item.Rule.ForceSameVolumeQuarantineOnly
                        && item.Rule.CautionReason is { RequiresPhraseConfirmation: true },
                        "Effective rule must become Caution and force same-volume quarantine");
                    Require(vm.SelectedRuleIsCaution && vm.SelectedRuleIncludesProtectedPackages
                        && vm.SelectedRuleProtectionStatusText.Contains("本次包含默认保护项"),
                        "Right detail must reflect effective caution and explicitly included protection");
                    Require(item.TotalBytes == protectedBytes && item.HasAnyDetailItems
                        && item.PreviewRows.Count == 2 && item.PreviewRows.All(r => r.IsProtected && !string.IsNullOrWhiteSpace(r.ProtectionNote)),
                        "Including protection must merge protected bytes and reasoned detail rows");
                    Require(!item.IsChecked && vm.CheckedRuleCount == 0,
                        "Toggling protection must never auto-select the rule");
                    Require(item.AffectedDrives.Contains("D:", StringComparer.OrdinalIgnoreCase)
                        && item.GetBytesForDrive("D:") == protectedBytes,
                        "Effective protected drive and bytes must flow into drive summaries");
                    Require(vm.DriveFilterChips.Any(c => string.Equals(c.DriveLabel, "D:", StringComparison.OrdinalIgnoreCase))
                        && vm.HasMultipleDrivesInResults,
                        "Protected-only drive must appear in the multi-drive filter after opt-in");

                    // 3. 勾选后的底部/分组总计使用有效结果。
                    item.IsChecked = true;
                    Require(item.IsChecked && vm.CheckedRuleCount == 1 && vm.CheckedTotalBytes == protectedBytes,
                        "Checked footer totals must include explicitly opted-in protected bytes");
                    CleanupRuleGroupViewModel? group = vm.VisibleEntries.OfType<CleanupRuleGroupViewModel>()
                        .FirstOrDefault(g => g.Items.Contains(item));
                    Require(group is not null && group.TotalBytes == protectedBytes && group.CheckedCount == 1,
                        "Visible group summary must refresh with effective protected bytes");
                    Require(group!.TierBadgeText == "谨慎清理",
                        "A group containing opted-in protected packages must display the caution badge");

                    CleanupConfirmationPlan coercedPlan = ConfirmationPolicy.EvaluateCleanupConfirm(
                        [item], CleanupFileAction.DirectPermanentDelete);
                    Require(coercedPlan.HasCautionItems && !coercedPlan.HasDirectDeleteTargets
                        && coercedPlan.Tier == ConfirmationTier.StandardHold,
                        "ConfirmationPolicy must coerce direct delete to same-volume caution flow");

                    string pageShot = Capture(page, "page", 1440, 900);

                    // 4. 确认框展示明确包含的保护体积，并永久锁定同卷隔离单选。
                    var confirm = new CleanupConfirmWindow([item]);
                    Require(confirm.IsQuarantineOnlyEnforced && confirm.HasIncludedProtectedPackages
                        && confirm.IncludedProtectedPackageCount == 2 && confirm.IncludedProtectedPackageBytes == protectedBytes,
                        "Confirm window must expose the exact included protected count/bytes");
                    Require(confirm.SelectedFileAction == CleanupFileAction.QuarantineSameVolume,
                        "Included protected packages must force QuarantineSameVolume");

                    TextBlock protectedText = (TextBlock)confirm.FindName("ProtectedIncludeText");
                    Require(protectedText.Text.Contains("本次包含默认保护项")
                        && protectedText.Text.Contains("仅允许同卷隔离"),
                        "Confirm window must explicitly display protected inclusion and quarantine-only copy");
                    Require(((RadioButton)confirm.FindName("QuarantineRadio")).IsChecked == true,
                        "Quarantine radio must be permanently selected");
                    Require(!((RadioButton)confirm.FindName("RecycleBinRadio")).IsEnabled
                        && !((RadioButton)confirm.FindName("DirectDeleteRadio")).IsEnabled,
                        "Recycle-bin and direct-delete radios must be unavailable for protected inclusion");

                    string confirmShot = Capture((FrameworkElement)confirm.Content, "confirm", 760, 680);
                    Console.WriteLine($"[PackageCacheProtectionUiCases] screenshots: page={pageShot}; confirm={confirmShot}");

                    // 5. 切换当前详情即复位旧项；关闭后基础结果无可勾选项时同步取消勾选。
                    vm.SelectRuleCommand.Execute(other);
                    Require(!item.IsProtectedPackagesIncluded && !item.EffectiveScanResult.IncludesProtectedPackages,
                        "Switching detail must reset the previous item's temporary opt-in");
                    Require(!item.IsChecked && vm.CheckedRuleCount == 0 && vm.CheckedTotalBytes == 0,
                        "Turning protection off with no public candidates must uncheck the rule and clear totals");

                    // 6. 新扫描快照应用时必须整体复位，不继承任何临时授权或持久化状态。
                    item.SetProtectedPackagesIncluded(true);
                    Require(item.IsProtectedPackagesIncluded, "Precondition: temporary opt-in set before rescan");
                    vm.ApplyScanSnapshot(snapshot);
                    CleanupRuleItemViewModel rescanned = vm.AllRuleItems.Single(i => i.RuleId == npmRule.RuleId);
                    Require(!rescanned.IsProtectedPackagesIncluded && !rescanned.EffectiveScanResult.IncludesProtectedPackages,
                        "Applying a new scan snapshot must reset every temporary protected opt-in");
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();

            if (staError is not null)
            {
                throw new InvalidOperationException($"Protected package WPF UI test failed: {staError}", staError);
            }

            return Task.CompletedTask;
        });
    }

    private static void EnsureApplicationResources()
    {
        if (Application.Current is not null) return;

        var app = new MoveWithSymlinkWPF.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
    }

    private static string Capture(FrameworkElement element, string label, int width, int height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        string path = Path.Combine(Path.GetTempPath(), $"MoveFolder_PkgProtection_{label}_{Guid.NewGuid():N}.png");
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }
}

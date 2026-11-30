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
/// 覆盖默认关闭、同次扫描内多规则并行暂存与开关双向同步、体积/盘符/分组汇总、确认框同卷隔离锁定、
/// 手动关闭单规则与重扫/离页整体复位，并渲染实际 WPF 视觉树截图供人工核验。
/// </summary>
internal static class PackageCacheProtectionUiCases
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void ClickSwitch(CheckBox toggle)
    {
        typeof(System.Windows.Controls.Primitives.ToggleButton)
            .GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(toggle, null);
    }

    public static async Task RunAsync(Func<string, Func<Task>, Task> test)
    {
        await test("PackageCacheProtectionUi-default-off-multi-rule-staging-totals-reset-and-rendered-screenshot", () =>
        {
            Exception? staError = null;
            var sta = new Thread(() =>
            {
                try
                {
                    EnsureApplicationResources();

                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    CleanupRuleDefinition npmRule = BuiltInCleanupRules.FindById("dev-npm-cache")!;
                    CleanupRuleDefinition mavenRule = BuiltInCleanupRules.FindById("dev-maven-cache")!;
                    CleanupRuleDefinition tempRule = BuiltInCleanupRules.FindById("sys-temp-24h")!;
                    const long npmProtectedBytes = 3L * 1024 * 1024 + 512 * 1024;
                    const long mavenProtectedBytes = 4L * 1024 * 1024;
                    const string publicPath = @"C:\SyntheticPublic\temp\public-temp.tmp";
                    const string firstProtectedPath = @"D:\SyntheticProtected\npm-cache\_cacache\content-v2\sha512\aa";
                    const string secondProtectedPath = @"D:\SyntheticProtected\npm-cache\_cacache\content-v2\sha512\bb";
                    const string mavenProtectedPath = @"D:\SyntheticProtected\m2\repository\com\corp\demo\1.0\demo-1.0.jar";
                    string npmProtectedRoot = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(firstProtectedPath))!)!;
                    string mavenProtectedRoot = Path.GetDirectoryName(mavenProtectedPath)!;

                    var npmProtectedExpectation = new CleanupDirectoryExpectation(
                        npmProtectedRoot,
                        ExpectedRootIdentity: null,
                        now,
                        [
                            new CleanupFileExpectation(firstProtectedPath, 0, 2L * 1024 * 1024, now.UtcTicks),
                            new CleanupFileExpectation(secondProtectedPath, 0, 1024L * 1024 + 512 * 1024, now.UtcTicks)
                        ]);
                    var mavenProtectedExpectation = new CleanupDirectoryExpectation(
                        mavenProtectedRoot,
                        ExpectedRootIdentity: null,
                        now,
                        [
                            new CleanupFileExpectation(mavenProtectedPath, 0, mavenProtectedBytes, now.UtcTicks)
                        ]);

                    var npmProtectedOnly = new CleanupRuleScanResult(
                        npmRule, [], [], 0, 0, 0, 0, [], true, "仅含默认保护项", now)
                    {
                        ProtectedPackageExpectations = [npmProtectedExpectation],
                        ProtectedPackagePreviewItems =
                        [
                            new CleanupPreviewItem("p1", "aa", firstProtectedPath, 2L * 1024 * 1024, now.UtcTicks, 0, false, "默认保护", "企业源私有包，无法确认可重新下载"),
                            new CleanupPreviewItem("p2", "bb", secondProtectedPath, 1024L * 1024 + 512 * 1024, now.UtcTicks, 0, false, "默认保护", "来源不明，可能影响离线构建")
                        ]
                    };

                    var mavenProtectedOnly = new CleanupRuleScanResult(
                        mavenRule, [], [], 0, 0, 0, 0, [], true, "仅含默认保护项", now)
                    {
                        ProtectedPackageExpectations = [mavenProtectedExpectation],
                        ProtectedPackagePreviewItems =
                        [
                            new CleanupPreviewItem("m1", "demo-1.0.jar", mavenProtectedPath, mavenProtectedBytes, now.UtcTicks, 0, false, "默认保护", "本地安装构件，默认保护")
                        ]
                    };

                    var publicTemp = new CleanupRuleScanResult(
                        tempRule,
                        [new CleanupPreviewItem("public-1", "public-temp.tmp", publicPath, 2L * 1024 * 1024, now.UtcTicks, 0, false, "临时文件", null)],
                        [], 2L * 1024 * 1024, 3, 0, 0, [], true, "公开临时文件可清理", now);
                    var snapshot = new CleanupScanSnapshot(
                        Guid.NewGuid(), now, MigrationSafetyPolicy.CurrentPolicyVersion, BuiltInCleanupRules.CurrentRuleVersion,
                        [npmProtectedOnly, mavenProtectedOnly, publicTemp], 2L * 1024 * 1024, 2L * 1024 * 1024, 0, 0);

                    var page = new CleanupPage();
                    CleanupViewModel vm = page.ViewModel;
                    vm.ApplyScanSnapshot(snapshot);

                    CleanupRuleItemViewModel item = vm.AllRuleItems.Single(i => i.RuleId == npmRule.RuleId);
                    CleanupRuleItemViewModel maven = vm.AllRuleItems.Single(i => i.RuleId == mavenRule.RuleId);
                    CleanupRuleItemViewModel other = vm.AllRuleItems.Single(i => i.RuleId == tempRule.RuleId);
                    vm.SelectRuleCommand.Execute(item);

                    // 1. 默认关闭：保护项可见但绝不进入勾选/总计，也不自动勾选。
                    Require(!item.IsProtectedPackagesIncluded && !vm.SelectedRuleIncludesProtectedPackages,
                        "Protected package opt-in must default OFF");
                    Require(!maven.IsProtectedPackagesIncluded,
                        "Second rule protected package opt-in must also default OFF");
                    Require(item.HasProtectedPackages && item.ProtectedPackageCount == 2 && item.ProtectedPackageBytes == npmProtectedBytes,
                        "Protected count/bytes must remain available for the detail panel");
                    Require(item.TotalBytes == 0 && item.EffectiveScanResult.ProtectedPackageBytes == npmProtectedBytes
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

                    // 2. 临时包含 npm：有效结果、谨慎档、同卷隔离与明细原因同步，但不自动勾选。
                    ClickSwitch(protectionSwitch);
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
                    Require(item.TotalBytes == npmProtectedBytes && item.HasAnyDetailItems
                        && item.PreviewRows.Count == 2 && item.PreviewRows.All(r => r.IsProtected && !string.IsNullOrWhiteSpace(r.ProtectionNote)),
                        "Including protection must merge protected bytes and reasoned detail rows");
                    Require(!item.IsChecked && vm.CheckedRuleCount == 0,
                        "Toggling protection must never auto-select the rule");
                    Require(item.AffectedDrives.Contains("D:", StringComparer.OrdinalIgnoreCase)
                        && item.GetBytesForDrive("D:") == npmProtectedBytes,
                        "Effective protected drive and bytes must flow into drive summaries");
                    Require(vm.DriveFilterChips.Any(c => string.Equals(c.DriveLabel, "D:", StringComparison.OrdinalIgnoreCase))
                        && vm.HasMultipleDrivesInResults,
                        "Protected-only drive must appear in the multi-drive filter after opt-in");

                    // 3. 勾选 npm 后切换至 Maven：npm 的保护暂存与勾选必须保留，且开关正确同步为 Maven 的未开启状态。
                    item.IsChecked = true;
                    Require(item.IsChecked && vm.CheckedRuleCount == 1 && vm.CheckedTotalBytes == npmProtectedBytes,
                        "Checked footer totals must include explicitly opted-in protected bytes");
                    CleanupRuleGroupViewModel? group = vm.VisibleEntries.OfType<CleanupRuleGroupViewModel>()
                        .FirstOrDefault(g => g.Items.Contains(item));
                    Require(group is not null && group.TotalBytes == npmProtectedBytes && group.CheckedCount == 1,
                        "Visible group summary must refresh with effective protected bytes");
                    Require(group!.TierBadgeText == "谨慎清理",
                        "A group containing opted-in protected packages must display the caution badge");

                    vm.SelectRuleCommand.Execute(maven);
                    Require(item.IsProtectedPackagesIncluded && item.IsChecked,
                        "Switching to another rule must preserve the previous rule's temporary opt-in and check state");
                    Require(!maven.IsProtectedPackagesIncluded && !vm.SelectedRuleIncludesProtectedPackages,
                        "Newly selected rule must remain OFF until toggled");
                    Require(protectionSwitch.IsChecked == false,
                        "TwoWay switch binding must stay intact and reflect OFF when switching to an opted-out rule");

                    // 4. 在同一次扫描内同时为 Maven 开启保护并勾选：两项并行生效，且切回 npm 时开关显示 ON。
                    ClickSwitch(protectionSwitch);
                    Require(maven.IsProtectedPackagesIncluded && protectionSwitch.IsChecked == true,
                        "Enabling protection on a second rule must succeed while first rule stays enabled");
                    Require(item.IsProtectedPackagesIncluded && item.IsChecked,
                        "First rule must stay opted-in when second rule is also opted-in");
                    maven.IsChecked = true;
                    long combinedProtectedBytes = npmProtectedBytes + mavenProtectedBytes;
                    Require(vm.CheckedRuleCount == 2 && vm.CheckedTotalBytes == combinedProtectedBytes,
                        "Checked footer totals must aggregate protected bytes from all opted-in checked rules");

                    vm.SelectRuleCommand.Execute(item);
                    Require(protectionSwitch.IsChecked == true && vm.SelectedRuleIncludesProtectedPackages,
                        "Switching back to an opted-in rule must restore the switch UI to ON");

                    // 4.5 未展开「显示谨慎项」时触发筛选重建，已开启保护的规则仍保持可见。
                    Require(!vm.ShowCautionItems, "Precondition: ShowCautionItems defaults OFF");
                    CleanupDriveFilterChip? driveD = vm.DriveFilterChips
                        .FirstOrDefault(c => string.Equals(c.DriveLabel, "D:", StringComparison.OrdinalIgnoreCase));
                    Require(driveD is not null, "Drive D chip must exist");
                    vm.SelectDriveFilterCommand.Execute(driveD);
                    Require(vm.VisibleRuleItems.Contains(item) && vm.VisibleRuleItems.Contains(maven),
                        "Rules with opted-in protected packages must remain visible after filtering even when ShowCautionItems is OFF");
                    vm.SelectDriveFilterCommand.Execute(driveD); // 清除盘符筛选

                    CleanupConfirmationPlan coercedPlan = ConfirmationPolicy.EvaluateCleanupConfirm(
                        [item, maven], CleanupFileAction.DirectPermanentDelete);
                    Require(coercedPlan.HasCautionItems && !coercedPlan.HasDirectDeleteTargets
                        && coercedPlan.Tier == ConfirmationTier.StandardHold,
                        "ConfirmationPolicy must coerce direct delete to same-volume caution flow");

                    string pageShot = Capture(page, "page", 1440, 900);

                    // 5. 确认框汇总展示多条规则显式包含的保护体积，并永久锁定同卷隔离单选。
                    var confirm = new CleanupConfirmWindow([item, maven]);
                    Require(confirm.IsQuarantineOnlyEnforced && confirm.HasIncludedProtectedPackages
                        && confirm.IncludedProtectedPackageCount == 3 && confirm.IncludedProtectedPackageBytes == combinedProtectedBytes,
                        "Confirm window must aggregate included protected count/bytes across all selected rules");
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

                    // 5.5 完整明细弹窗渲染回归：验证 VirtualizingStackPanel 实例化 DataTemplate 时 BoolToVisibilityConverter 可解析。
                    var detailWin = new CleanupDetailListWindow(item.EffectiveScanResult);
                    var detailList = (ListView)detailWin.FindName("DetailListView");
                    CleanupDetailListRow[] detailRows = CleanupDetailListWindow.BuildAllDetailRows(item.EffectiveScanResult, "#B45309");
                    Require(detailRows.Length == 2 && detailRows.All(r => r.IsProtected && !string.IsNullOrWhiteSpace(r.ProtectionNote)),
                        "Detail list rows must carry protected flag and reason");
                    detailList.ItemsSource = detailRows;
                    string detailShot = Capture((FrameworkElement)detailWin.Content, "detail", 860, 600);
                    Console.WriteLine($"[PackageCacheProtectionUiCases] screenshots: page={pageShot}; confirm={confirmShot}; detail={detailShot}");

                    // 6. 单独关闭 npm 的保护开关：仅复位 npm（无可勾选项时同步取消勾选），Maven 不受影响。
                    vm.SelectRuleCommand.Execute(item);
                    ClickSwitch(protectionSwitch);
                    Require(protectionSwitch.IsChecked == false && !item.IsProtectedPackagesIncluded && !item.IsChecked,
                        "Toggling OFF npm must reset npm and uncheck it when no public candidates remain");
                    Require(maven.IsProtectedPackagesIncluded && maven.IsChecked
                        && vm.CheckedRuleCount == 1 && vm.CheckedTotalBytes == mavenProtectedBytes,
                        "Toggling OFF one rule must keep other opted-in rules intact");

                    // 7. 切到无保护项规则再切回 Maven，及页面离开整体复位。
                    vm.SelectRuleCommand.Execute(other);
                    Require(maven.IsProtectedPackagesIncluded && maven.IsChecked,
                        "Inspecting an unrelated rule must preserve staged protected opt-ins");
                    vm.SelectRuleCommand.Execute(maven);
                    Require(protectionSwitch.IsChecked == true, "Returning to Maven must still show switch ON");

                    vm.ResetProtectedPackageSelections();
                    Require(!maven.IsProtectedPackagesIncluded && !maven.IsChecked
                        && protectionSwitch.IsChecked == false && vm.CheckedRuleCount == 0 && vm.CheckedTotalBytes == 0,
                        "ResetProtectedPackageSelections (page leave / execution end) must reset all rules and switch UI");

                    // 8. 新扫描快照应用时必须整体复位，不继承任何临时授权或持久化状态。
                    item.SetProtectedPackagesIncluded(true);
                    maven.SetProtectedPackagesIncluded(true);
                    Require(item.IsProtectedPackagesIncluded && maven.IsProtectedPackagesIncluded,
                        "Precondition: temporary opt-ins set before rescan");
                    vm.ApplyScanSnapshot(snapshot);
                    CleanupRuleItemViewModel rescannedNpm = vm.AllRuleItems.Single(i => i.RuleId == npmRule.RuleId);
                    CleanupRuleItemViewModel rescannedMaven = vm.AllRuleItems.Single(i => i.RuleId == mavenRule.RuleId);
                    Require(!rescannedNpm.IsProtectedPackagesIncluded && !rescannedNpm.EffectiveScanResult.IncludesProtectedPackages
                        && !rescannedMaven.IsProtectedPackagesIncluded && !rescannedMaven.EffectiveScanResult.IncludesProtectedPackages,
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

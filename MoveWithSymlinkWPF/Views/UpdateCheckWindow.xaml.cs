using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using MigrationCore.Models.Update;
using MigrationCore.Services.Update;
using MoveWithSymlinkWPF.Services;

namespace MoveWithSymlinkWPF.Views;

public partial class UpdateCheckWindow : Window
{
    private static readonly SolidColorBrush PrimarySoftBrush = FreezeBrush("#EBF5FF");
    private static readonly SolidColorBrush PrimaryBorderBrush = FreezeBrush("#BFDBFE");
    private static readonly SolidColorBrush PrimaryAccentBrush = FreezeBrush("#0078D4");

    private static readonly SolidColorBrush GreenSoftBrush = FreezeBrush("#ECFDF5");
    private static readonly SolidColorBrush GreenBorderBrush = FreezeBrush("#A7F3D0");
    private static readonly SolidColorBrush GreenAccentBrush = FreezeBrush("#0F7B4B");
    private static readonly SolidColorBrush GreenBarBrush = FreezeBrush("#10B981");

    private static readonly SolidColorBrush AmberSoftBrush = FreezeBrush("#FFFBEB");
    private static readonly SolidColorBrush AmberBorderBrush = FreezeBrush("#FDE68A");
    private static readonly SolidColorBrush AmberAccentBrush = FreezeBrush("#B45309");

    private static readonly SolidColorBrush RedAccentBrush = FreezeBrush("#C42B1C");
    private static readonly SolidColorBrush InkTextBrush = FreezeBrush("#0F172A");

    private readonly AppUpdateService _updateService;
    private readonly string _currentVersion;
    private readonly AppDistributionEdition _currentEdition;
    private readonly Action<UpdateCheckResult>? _onResultUpdated;

    private UpdateCheckResult? _currentResult;
    private CancellationTokenSource? _checkCts;
    private CancellationTokenSource? _downloadCts;
    private string? _lastSavedFilePath;
    private string _matchedDownloadUrl = string.Empty;
    private bool _isChecking;
    private bool _isDownloading;

    public UpdateCheckWindow(
        AppUpdateService updateService,
        string currentVersion,
        AppDistributionEdition currentEdition,
        UpdateCheckResult? initialResult,
        bool autoRefreshOnOpen,
        Action<UpdateCheckResult>? onResultUpdated = null)
    {
        InitializeComponent();

        _updateService = updateService;
        _currentVersion = currentVersion;
        _currentEdition = currentEdition;
        _onResultUpdated = onResultUpdated;
        _currentResult = initialResult;

        Loaded += (_, _) =>
        {
            if (autoRefreshOnOpen || _currentResult is null)
            {
                _ = RunCheckAsync(forceRefresh: true);
            }
            else
            {
                RenderCheckResult(_currentResult);
            }
        };

        Closing += (_, _) =>
        {
            CancelOngoingCheck();
            CancelOngoingDownload();
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_isDownloading)
            {
                Close();
            }
        };
    }

    private async Task RunCheckAsync(bool forceRefresh)
    {
        if (_isDownloading)
        {
            return;
        }

        CancelOngoingCheck();
        _checkCts = new CancellationTokenSource();
        CancellationToken ct = _checkCts.Token;

        _isChecking = true;
        RenderCheckingState();

        try
        {
            UpdateCheckResult result = await Task
                .Run(() => _updateService.CheckForUpdatesAsync(_currentVersion, _currentEdition, forceRefresh, ct), ct)
                .ConfigureAwait(true);

            if (ct.IsCancellationRequested)
            {
                return;
            }

            _currentResult = result;
            _onResultUpdated?.Invoke(result);
            RenderCheckResult(result);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            var failed = new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                _currentVersion,
                _currentEdition,
                null,
                FromCache: false,
                DateTimeOffset.UtcNow,
                ex.Message);
            _currentResult = failed;
            RenderCheckResult(failed);
        }
        finally
        {
            _isChecking = false;
            UpdateActionButtonsState();
        }
    }

    private void RenderCheckingState()
    {
        string editionName = AppUpdateService.GetEditionDisplayName(_currentEdition);
        SetHeaderVisual("#EBF5FF", "#BFDBFE", "#0078D4", "IconArrowUpCircle");
        HeaderTitleText.Text = "正在检查更新…";
        HeaderSubtitleText.Text = $"当前版本 {_currentVersion}（{editionName}）";
        SourceBadge.Visibility = Visibility.Collapsed;

        CheckingPanel.Visibility = Visibility.Visible;
        UpToDatePanel.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Collapsed;
        UpdateAvailablePanel.Visibility = Visibility.Collapsed;

        OpenReleasePageButton.Visibility = Visibility.Collapsed;
        DownloadButton.Visibility = Visibility.Collapsed;
        CancelDownloadButton.Visibility = Visibility.Collapsed;
        UpdateActionButtonsState();
    }

    private void RenderCheckResult(UpdateCheckResult result)
    {
        string editionName = AppUpdateService.GetEditionDisplayName(result.CurrentEdition);
        CheckingPanel.Visibility = Visibility.Collapsed;

        if (result.Status == UpdateCheckStatus.UpdateAvailable && result.LatestRelease is { } release)
        {
            SetHeaderVisual("#EBF5FF", "#BFDBFE", "#0078D4", "IconArrowUpCircle");
            HeaderTitleText.Text = $"发现新版本 {release.VersionText}";

            string publishedText = release.PublishedAt.HasValue
                ? $" · 发布于 {release.PublishedAt.Value.ToLocalTime():yyyy-MM-dd HH:mm}"
                : string.Empty;
            HeaderSubtitleText.Text = $"当前版本 {result.CurrentVersion}（{editionName}）{publishedText}";

            SourceBadgeText.Text = release.SourceDisplayName;
            SourceBadge.Visibility = Visibility.Visible;

            UpToDatePanel.Visibility = Visibility.Collapsed;
            ErrorPanel.Visibility = Visibility.Collapsed;
            UpdateAvailablePanel.Visibility = Visibility.Visible;

            EditionBadgeText.Text = editionName;

            if (release.MatchedAsset is { } asset)
            {
                _matchedDownloadUrl = asset.DownloadUrl;
                MatchedAssetTitleText.Text = asset.Name;
                string sizeText = asset.SizeBytes.HasValue ? FormatBytes(asset.SizeBytes.Value) : "大小待获取";
                string digestText = !string.IsNullOrEmpty(asset.Sha256) ? " · 支持 SHA-256 校验" : string.Empty;
                string metaLine = $"已匹配当前{editionName} · {sizeText}{digestText}";
                MatchedAssetMetaText.Text = metaLine;
                MatchedAssetMetaText.ToolTip = metaLine;

                DirectUrlTextBox.Text = asset.DownloadUrl;
                DirectLinkFallbackPanel.Visibility = Visibility.Collapsed;
                CopyUrlButton.Visibility = Visibility.Visible;
                CopyUrlButton.ToolTip = $"复制直链：{asset.DownloadUrl}";
                CopyUrlButtonText.Text = "复制直链";
                MissingAssetWarningText.Visibility = Visibility.Collapsed;
                CopyFeedbackText.Visibility = Visibility.Collapsed;

                DownloadButton.Content = result.CurrentEdition == AppDistributionEdition.Lite
                    ? "下载 Lite 轻量版"
                    : "下载完整版";
                DownloadButton.Visibility = Visibility.Visible;
            }
            else
            {
                _matchedDownloadUrl = string.Empty;
                MatchedAssetTitleText.Text = $"暂未检测到 {release.VersionText} 的{editionName}安装包";
                MatchedAssetMetaText.Text = $"当前运行形态为{editionName}，不会跨形态匹配其他版本安装包。";
                MatchedAssetMetaText.ToolTip = MatchedAssetMetaText.Text;
                DirectLinkFallbackPanel.Visibility = Visibility.Collapsed;
                CopyUrlButton.Visibility = Visibility.Collapsed;
                MissingAssetWarningText.Text = "如果该版本刚刚发布，CI 可能仍在构建上传安装包；请稍后点击「重新检查」，或前往 Release 页面查看。";
                MissingAssetWarningText.Visibility = Visibility.Visible;
                DownloadButton.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrWhiteSpace(release.ReleaseNotes))
            {
                ReleaseNotesViewer.MarkdownText = release.ReleaseNotes.Trim();
            }
            else if (release.IsRedirectFallback)
            {
                ReleaseNotesViewer.MarkdownText = "GitHub API 当前触发了匿名限流，已通过跳转方式获取到最新版本号。\n\n可点击下方 **「打开 GitHub Release」** 查看完整更新日志。";
            }
            else
            {
                ReleaseNotesViewer.MarkdownText = "该版本暂未填写更新说明，可点击 **「打开 Release 页」** 查看详情。";
            }

            ReleaseNotesScrollViewer.ScrollToHome();

            OpenReleasePageButton.Visibility = Visibility.Visible;
            OpenReleasePageButton.Content = release.Source == UpdateSourceKind.AtomGit
                ? "打开 AtomGit Release"
                : "打开 GitHub Release";
        }
        else if (result.Status == UpdateCheckStatus.UpToDate && result.LatestRelease is { } latest)
        {
            SetHeaderVisual("#ECFDF5", "#A7F3D0", "#0F7B4B", "IconCheckCircle");
            HeaderTitleText.Text = "当前已是最新版本";
            HeaderSubtitleText.Text = $"当前版本 {result.CurrentVersion}（{editionName}）";

            SourceBadgeText.Text = latest.SourceDisplayName;
            SourceBadge.Visibility = Visibility.Visible;

            UpToDateSummaryText.Text = $"你正在使用最新正式版 {result.CurrentVersion}（远端最新：{latest.VersionText}）。";
            string cacheHint = result.FromCache
                ? $"上次核对：{result.CheckedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}（命中本地 6 小时缓存，点击左下角「重新检查」可立即联网核对）。"
                : $"已于 {result.CheckedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} 完成联网核对。";
            UpToDateDetailText.Text = $"当前运行形态：{editionName} · {cacheHint}";

            UpToDatePanel.Visibility = Visibility.Visible;
            ErrorPanel.Visibility = Visibility.Collapsed;
            UpdateAvailablePanel.Visibility = Visibility.Collapsed;

            OpenReleasePageButton.Visibility = Visibility.Visible;
            OpenReleasePageButton.Content = latest.Source == UpdateSourceKind.AtomGit
                ? "打开 AtomGit Release"
                : "打开 GitHub Release";
            DownloadButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            SetHeaderVisual("#FFFBEB", "#FDE68A", "#B45309", "IconTriangleAlert");
            HeaderTitleText.Text = "检查更新失败";
            HeaderSubtitleText.Text = $"当前版本 {result.CurrentVersion}（{editionName}）";
            SourceBadge.Visibility = Visibility.Collapsed;

            ErrorDetailText.Text = string.IsNullOrWhiteSpace(result.DiagnosticMessage)
                ? "网络请求失败，请检查网络连接后重试，或点击下方按钮在浏览器中手动查看发布页。"
                : result.DiagnosticMessage;

            UpToDatePanel.Visibility = Visibility.Collapsed;
            ErrorPanel.Visibility = Visibility.Visible;
            UpdateAvailablePanel.Visibility = Visibility.Collapsed;

            OpenReleasePageButton.Visibility = Visibility.Collapsed;
            DownloadButton.Visibility = Visibility.Collapsed;
        }

        UpdateActionButtonsState();
    }

    private void SetHeaderVisual(string bgHex, string borderHex, string strokeHex, string iconKey)
    {
        (SolidColorBrush bg, SolidColorBrush border, SolidColorBrush stroke) = bgHex switch
        {
            "#ECFDF5" => (GreenSoftBrush, GreenBorderBrush, GreenAccentBrush),
            "#FFFBEB" => (AmberSoftBrush, AmberBorderBrush, AmberAccentBrush),
            _ => (PrimarySoftBrush, PrimaryBorderBrush, PrimaryAccentBrush)
        };
        IconBadgeBorder.Background = bg;
        IconBadgeBorder.BorderBrush = border;
        IconPath.Stroke = stroke;
        if (TryFindResource(iconKey) is Geometry geometry)
        {
            IconPath.Data = geometry;
        }
    }

    private static SolidColorBrush FreezeBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private void UpdateActionButtonsState()
    {
        RecheckButton.IsEnabled = !_isChecking && !_isDownloading;
        OpenReleasePageButton.IsEnabled = !_isChecking;
        CopyUrlButton.IsEnabled = !_isChecking;

        if (_isDownloading)
        {
            DownloadButton.Visibility = Visibility.Collapsed;
            CancelDownloadButton.Visibility = Visibility.Visible;
        }
        else
        {
            CancelDownloadButton.Visibility = Visibility.Collapsed;
            bool canDownload = _currentResult?.HasUpdate == true
                && _currentResult.LatestRelease?.MatchedAsset is not null;
            DownloadButton.Visibility = canDownload ? Visibility.Visible : Visibility.Collapsed;
            DownloadButton.IsEnabled = canDownload && !_isChecking;
        }
    }

    private async void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        ReleaseAssetInfo? asset = _currentResult?.LatestRelease?.MatchedAsset;
        if (asset is null || _isDownloading)
        {
            return;
        }

        string initialDir = GetDefaultDownloadsDirectory();
        var saveDialog = new SaveFileDialog
        {
            Title = "选择新版本安装包保存位置",
            FileName = asset.Name,
            DefaultExt = ".exe",
            Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*",
            InitialDirectory = initialDir,
            OverwritePrompt = true
        };

        if (saveDialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(saveDialog.FileName))
        {
            return;
        }

        string destinationPath = saveDialog.FileName;
        CancelOngoingDownload();
        _downloadCts = new CancellationTokenSource();
        CancellationToken ct = _downloadCts.Token;

        _isDownloading = true;
        _lastSavedFilePath = null;
        DownloadProgressPanel.Visibility = Visibility.Visible;
        DownloadCompletedActions.Visibility = Visibility.Collapsed;
        DownloadErrorText.Visibility = Visibility.Collapsed;
        DownloadStageText.Text = "正在连接下载服务器…";
        DownloadStageText.Foreground = InkTextBrush;
        DownloadMetricText.Text = string.Empty;
        DownloadProgressBar.Foreground = PrimaryAccentBrush;
        DownloadProgressBar.IsIndeterminate = !asset.SizeBytes.HasValue;
        DownloadProgressBar.Value = 0;
        UpdateActionButtonsState();

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            DownloadStageText.Text = p.StageText;
            if (p.Percent.HasValue)
            {
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = p.Percent.Value;
            }
            else
            {
                DownloadProgressBar.IsIndeterminate = true;
            }

            string receivedStr = FormatBytes(p.BytesReceived);
            string totalStr = p.TotalBytes.HasValue ? $" / {FormatBytes(p.TotalBytes.Value)}" : string.Empty;
            string speedStr = p.BytesPerSecond > 0 ? $" · {FormatBytes((long)p.BytesPerSecond)}/s" : string.Empty;
            string percentStr = p.Percent.HasValue ? $"{p.Percent.Value:F0}% · " : string.Empty;
            DownloadMetricText.Text = $"{percentStr}{receivedStr}{totalStr}{speedStr}";
        });

        try
        {
            UpdateDownloadResult downloadResult = await Task
                .Run(() => _updateService.DownloadAssetAsync(asset, destinationPath, progress, ct), ct)
                .ConfigureAwait(true);

            if (downloadResult.Succeeded && !string.IsNullOrWhiteSpace(downloadResult.SavedFilePath))
            {
                _lastSavedFilePath = downloadResult.SavedFilePath;
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Foreground = GreenBarBrush;
                DownloadProgressBar.Value = 100;
                DownloadStageText.Foreground = GreenAccentBrush;
                DownloadStageText.Text = downloadResult.Sha256Verified == true
                    ? "下载完成（SHA-256 校验通过）"
                    : "下载完成";
                SavedFilePathText.Text = $"已保存到：{downloadResult.SavedFilePath}";
                DownloadCompletedActions.Visibility = Visibility.Visible;
            }
            else
            {
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Foreground = RedAccentBrush;
                DownloadStageText.Foreground = RedAccentBrush;
                DownloadStageText.Text = "下载未完成";
                string errorText = downloadResult.ErrorMessage ?? "下载失败，请重试或复制直链到浏览器下载。";
                if (downloadResult.Sha256Verified == false && _currentResult?.FromCache == true)
                {
                    errorText += "（当前版本信息来自本地缓存，如远端刚重新发布，请先点击左下角「重新检查」刷新摘要后再试。）";
                }

                DownloadErrorText.Text = errorText;
                DownloadErrorText.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException)
        {
            DownloadProgressBar.IsIndeterminate = false;
            DownloadStageText.Text = "已取消下载";
            DownloadMetricText.Text = string.Empty;
        }
        catch (Exception ex)
        {
            DownloadProgressBar.IsIndeterminate = false;
            DownloadStageText.Text = "下载异常";
            DownloadErrorText.Text = ex.Message;
            DownloadErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            _isDownloading = false;
            UpdateActionButtonsState();
        }
    }

    private void CancelDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        CancelOngoingDownload();
    }

    private async void CopyUrlButton_Click(object sender, RoutedEventArgs e)
    {
        string url = !string.IsNullOrWhiteSpace(_matchedDownloadUrl)
            ? _matchedDownloadUrl
            : DirectUrlTextBox.Text;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        SafeClipboardHelper.ClipboardWriteResult copyResult = await SafeClipboardHelper
            .TrySetTextAsync(url)
            .ConfigureAwait(true);

        if (copyResult.Succeeded)
        {
            DirectLinkFallbackPanel.Visibility = Visibility.Collapsed;
            CopyUrlButtonText.Text = "已复制";
            CopyFeedbackText.Visibility = Visibility.Visible;
            CopyFeedbackText.Foreground = GreenAccentBrush;
            CopyFeedbackText.Text = "已复制直链到剪贴板，可粘贴到浏览器或下载器加速下载。";
        }
        else
        {
            DirectUrlTextBox.Text = url;
            DirectLinkFallbackPanel.Visibility = Visibility.Visible;
            CopyUrlButtonText.Text = "复制直链";
            CopyFeedbackText.Visibility = Visibility.Visible;
            CopyFeedbackText.Foreground = RedAccentBrush;
            CopyFeedbackText.Text = copyResult.ErrorMessage ?? "复制失败，请手动选中下方直链按 Ctrl+C 复制。";
        }
    }

    private void RecheckButton_Click(object sender, RoutedEventArgs e)
    {
        _ = RunCheckAsync(forceRefresh: true);
    }

    private void OpenReleasePageButton_Click(object sender, RoutedEventArgs e)
    {
        string? url = _currentResult?.LatestRelease?.ReleasePageUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            url = AppUpdateService.GitHubLatestWebUrl;
        }

        OpenUrlInBrowser(url);
    }

    private void OpenGitHubReleases_Click(object sender, RoutedEventArgs e)
    {
        OpenUrlInBrowser(AppUpdateService.GitHubLatestWebUrl);
    }

    private void OpenAtomGitReleases_Click(object sender, RoutedEventArgs e)
    {
        OpenUrlInBrowser($"https://atomgit.com/{AppUpdateService.AtomGitOwner}/{AppUpdateService.AtomGitRepo}/releases");
    }

    private void OpenSavedFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastSavedFilePath) || !File.Exists(_lastSavedFilePath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastSavedFilePath}\"")
            {
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void CancelOngoingCheck()
    {
        try
        {
            _checkCts?.Cancel();
            _checkCts?.Dispose();
        }
        catch
        {
        }
        finally
        {
            _checkCts = null;
        }
    }

    private void CancelOngoingDownload()
    {
        try
        {
            _downloadCts?.Cancel();
            _downloadCts?.Dispose();
        }
        catch
        {
        }
        finally
        {
            _downloadCts = null;
        }
    }

    private static string GetDefaultDownloadsDirectory()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string downloads = Path.Combine(userProfile, "Downloads");
        if (Directory.Exists(downloads))
        {
            return downloads;
        }

        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        return Directory.Exists(desktop) ? desktop : AppContext.BaseDirectory;
    }

    private static void OpenUrlInBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageWindow.Show($"无法打开浏览器：{ex.Message}", "打开链接失败", MessageType.Error);
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 0)
        {
            return "0 B";
        }

        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        int idx = 0;
        while (value >= 1024 && idx < units.Length - 1)
        {
            value /= 1024;
            idx++;
        }

        return idx == 0 ? $"{value:F0} {units[idx]}" : $"{value:F2} {units[idx]}";
    }
}

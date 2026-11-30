using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MigrationCore.Models.Update;

namespace MigrationCore.Services.Update;

/// <summary>
/// 应用版本检测与安装包下载服务：
/// 1. 默认优先查询 GitHub Release（/releases/latest），API 遭遇限流时退回 GitHub 302 跳转解析最新 Tag；
/// 2. 当 GitHub 无法联通（超时/断连/DNS/TLS/5xx 等）时自动切换至 AtomGit 公开 Release API；
/// 3. 严格按当前运行形态匹配安装包：Lite 版仅匹配 -lite.exe，自包含完整版仅匹配非 -lite.exe；
/// 4. 内置短时本地缓存（默认 6 小时），手动检查可强制刷新绕过缓存；
/// 5. 支持将匹配安装包流式下载到用户指定路径并校验 SHA-256。
/// </summary>
public sealed partial class AppUpdateService
{
    public const string GitHubOwner = "zhao-wuyan";
    public const string GitHubRepo = "ShiftSpaceTool";
    public const string AtomGitOwner = "zhao-wuyan";
    public const string AtomGitRepo = "ShiftSpaceTool";

    public const string GitHubLatestApiUrl =
        $"https://api.github.com/repos/{GitHubOwner}/{GitHubRepo}/releases/latest";

    public const string GitHubLatestWebUrl =
        $"https://github.com/{GitHubOwner}/{GitHubRepo}/releases/latest";

    public const string AtomGitLatestApiUrl =
        $"https://api.atomgit.com/api/v5/repos/{AtomGitOwner}/{AtomGitRepo}/releases/latest";

    public static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromHours(6);
    public static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly Func<HttpMessageHandler> _apiHandlerFactory;
    private readonly Func<HttpMessageHandler> _noRedirectHandlerFactory;
    private readonly Func<HttpMessageHandler> _downloadHandlerFactory;
    private readonly string _cacheFilePath;
    private readonly TimeSpan _cacheTtl;
    private readonly TimeSpan _probeTimeout;
    private readonly Func<DateTimeOffset> _utcNow;

    public AppUpdateService(
        string? cacheFilePath = null,
        TimeSpan? cacheTtl = null,
        TimeSpan? probeTimeout = null,
        Func<HttpMessageHandler>? apiHandlerFactory = null,
        Func<HttpMessageHandler>? noRedirectHandlerFactory = null,
        Func<HttpMessageHandler>? downloadHandlerFactory = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _cacheFilePath = string.IsNullOrWhiteSpace(cacheFilePath)
            ? GetDefaultCacheFilePath()
            : cacheFilePath;
        _cacheTtl = cacheTtl ?? DefaultCacheTtl;
        _probeTimeout = probeTimeout ?? DefaultProbeTimeout;
        _apiHandlerFactory = apiHandlerFactory ?? CreateDefaultApiHandler;
        _noRedirectHandlerFactory = noRedirectHandlerFactory ?? CreateDefaultNoRedirectHandler;
        _downloadHandlerFactory = downloadHandlerFactory ?? CreateDefaultDownloadHandler;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public static string GetDefaultCacheFilePath()
    {
        string stateRoot = MigrationRuntime.IsTestLab
            ? Path.GetDirectoryName(MigrationRuntime.TransactionDirectory) ?? MigrationRuntime.TransactionDirectory
            : AppStateDirectoryService.GetProductionStateRoot();
        return Path.Combine(stateRoot, "State", "update-check-cache.json");
    }

    public static string GetEditionDisplayName(AppDistributionEdition edition) => edition switch
    {
        AppDistributionEdition.Lite => "轻量版 (Lite)",
        AppDistributionEdition.SelfContained => "完整版",
        _ => "完整版"
    };

    /// <summary>
    /// 检测远端是否有更新版本。
    /// </summary>
    public async Task<UpdateCheckResult> CheckForUpdatesAsync(
        string currentVersionText,
        AppDistributionEdition currentEdition,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = _utcNow();
        string normalizedCurrentText = NormalizeVersionLabel(currentVersionText);
        if (!TryParseReleaseVersion(normalizedCurrentText, out Version? currentVersion, out _))
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                normalizedCurrentText,
                currentEdition,
                null,
                FromCache: false,
                now,
                $"无法解析本地版本号：{currentVersionText}");
        }

        if (!forceRefresh && TryReadValidCache(normalizedCurrentText, currentEdition, now, out UpdateCheckResult? cached))
        {
            return cached!;
        }

        var diagnostics = new List<string>();
        ReleaseUpdateInfo? latestRelease = null;

        // 1. 优先尝试 GitHub Release API
        (ReleaseUpdateInfo? ghRelease, bool ghRateLimited, string? ghError) =
            await TryFetchGitHubReleaseApiAsync(currentEdition, cancellationToken).ConfigureAwait(false);
        if (ghRelease is not null)
        {
            latestRelease = ghRelease;
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(ghError))
            {
                diagnostics.Add($"GitHub API: {ghError}");
            }

            // 1b. 若 GitHub API 仅因限流失败（403/429），尝试不占配额的 GitHub Web 302 跳转解析最新 Tag
            if (ghRateLimited)
            {
                (ReleaseUpdateInfo? redirectRelease, string? redirectError) =
                    await TryFetchGitHubRedirectFallbackAsync(currentEdition, cancellationToken).ConfigureAwait(false);
                if (redirectRelease is not null)
                {
                    latestRelease = redirectRelease;
                }
                else if (!string.IsNullOrWhiteSpace(redirectError))
                {
                    diagnostics.Add($"GitHub Redirect: {redirectError}");
                }
            }
        }

        // 2. GitHub 无法联通或未取得有效结果时，自动回退至 AtomGit 公开 Release API
        if (latestRelease is null)
        {
            (ReleaseUpdateInfo? atomRelease, string? atomError) =
                await TryFetchAtomGitReleaseApiAsync(currentEdition, cancellationToken).ConfigureAwait(false);
            if (atomRelease is not null)
            {
                latestRelease = atomRelease;
            }
            else if (!string.IsNullOrWhiteSpace(atomError))
            {
                diagnostics.Add($"AtomGit API: {atomError}");
            }
        }

        if (latestRelease is null)
        {
            string message = diagnostics.Count > 0
                ? $"无法连接 GitHub 与 AtomGit 获取版本信息（{string.Join("；", diagnostics)}）"
                : "无法获取远端版本信息，请检查网络连接。";
            return new UpdateCheckResult(
                UpdateCheckStatus.Failed,
                normalizedCurrentText,
                currentEdition,
                null,
                FromCache: false,
                now,
                message);
        }

        bool hasUpdate = latestRelease.NormalizedVersion > currentVersion!;
        var result = new UpdateCheckResult(
            hasUpdate ? UpdateCheckStatus.UpdateAvailable : UpdateCheckStatus.UpToDate,
            normalizedCurrentText,
            currentEdition,
            latestRelease,
            FromCache: false,
            now,
            diagnostics.Count > 0 ? string.Join("；", diagnostics) : null);

        TryWriteCache(result);
        return result;
    }

    /// <summary>
    /// 流式下载匹配安装包到指定文件，并在远端提供 SHA-256 摘要时强制校验完整性。
    /// </summary>
    public async Task<UpdateDownloadResult> DownloadAssetAsync(
        ReleaseAssetInfo asset,
        string destinationFilePath,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (string.IsNullOrWhiteSpace(asset.DownloadUrl))
        {
            return new UpdateDownloadResult(false, null, null, null, asset.Sha256, "安装包下载地址为空。");
        }

        if (string.IsNullOrWhiteSpace(destinationFilePath))
        {
            return new UpdateDownloadResult(false, null, null, null, asset.Sha256, "保存路径不能为空。");
        }

        string fullDestPath = Path.GetFullPath(destinationFilePath);
        string? destDir = Path.GetDirectoryName(fullDestPath);
        if (!string.IsNullOrWhiteSpace(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        string tempFilePath = $"{fullDestPath}.{Guid.NewGuid():N}.downloading";

        try
        {
            using HttpClient client = CreateClient(_downloadHandlerFactory(), Timeout.InfiniteTimeSpan);
            using HttpRequestMessage request = new(HttpMethod.Get, asset.DownloadUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));

            progress?.Report(new UpdateDownloadProgress(0, asset.SizeBytes, 0, 0, "正在连接下载服务器…"));

            using HttpResponseMessage response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateDownloadResult(
                    false,
                    null,
                    null,
                    null,
                    asset.Sha256,
                    $"下载请求失败（HTTP {(int)response.StatusCode} {response.ReasonPhrase}）。");
            }

            long? totalBytes = response.Content.Headers.ContentLength ?? asset.SizeBytes;
            if (totalBytes is <= 0)
            {
                totalBytes = null;
            }

            await using Stream networkStream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);

            using IncrementalHash sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[81920];
            long received = 0;
            double emaBytesPerSecond = 0;
            var totalWatch = Stopwatch.StartNew();
            var sampleWatch = Stopwatch.StartNew();
            long lastSampleBytes = 0;

            await using (var fileStream = new FileStream(
                tempFilePath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true))
            {
                while (true)
                {
                    int read = await networkStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    sha256.AppendData(buffer, 0, read);
                    received += read;

                    if (sampleWatch.ElapsedMilliseconds >= 120)
                    {
                        double elapsedSec = sampleWatch.Elapsed.TotalSeconds;
                        double instantSpeed = elapsedSec > 0 ? (received - lastSampleBytes) / elapsedSec : 0;
                        emaBytesPerSecond = emaBytesPerSecond <= 0
                            ? instantSpeed
                            : (emaBytesPerSecond * 0.65) + (instantSpeed * 0.35);
                        lastSampleBytes = received;
                        sampleWatch.Restart();

                        double? percent = totalBytes is > 0
                            ? Math.Clamp((double)received * 100.0 / totalBytes.Value, 0, 100)
                            : null;
                        progress?.Report(new UpdateDownloadProgress(
                            received,
                            totalBytes,
                            emaBytesPerSecond,
                            percent,
                            "正在下载安装包…"));
                    }
                }

                await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            if (received <= 0)
            {
                TryDeleteQuietly(tempFilePath);
                return new UpdateDownloadResult(false, null, null, null, asset.Sha256, "下载内容为空，请重试或改用浏览器下载。");
            }

            double finalSpeed = totalWatch.Elapsed.TotalSeconds > 0
                ? received / totalWatch.Elapsed.TotalSeconds
                : emaBytesPerSecond;
            progress?.Report(new UpdateDownloadProgress(received, totalBytes ?? received, finalSpeed, 100, "正在校验文件完整性…"));

            string actualSha256 = Convert.ToHexString(sha256.GetHashAndReset()).ToLowerInvariant();
            string? expectedSha256 = NormalizeSha256(asset.Sha256);
            bool? verified = null;

            if (!string.IsNullOrEmpty(expectedSha256))
            {
                verified = string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase);
                if (verified == false)
                {
                    TryDeleteQuietly(tempFilePath);
                    return new UpdateDownloadResult(
                        false,
                        null,
                        false,
                        actualSha256,
                        expectedSha256,
                        "下载文件 SHA-256 校验未通过，已自动删除损坏文件，请重新下载或前往 Release 页面获取。");
                }
            }

            File.Move(tempFilePath, fullDestPath, overwrite: true);
            progress?.Report(new UpdateDownloadProgress(
                received,
                totalBytes ?? received,
                finalSpeed,
                100,
                verified == true ? "下载完成且 SHA-256 校验通过" : "下载完成"));

            return new UpdateDownloadResult(
                true,
                fullDestPath,
                verified,
                actualSha256,
                expectedSha256);
        }
        catch (OperationCanceledException)
        {
            TryDeleteQuietly(tempFilePath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteQuietly(tempFilePath);
            return new UpdateDownloadResult(
                false,
                null,
                null,
                null,
                asset.Sha256,
                $"下载失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 解析版本号字符串（支持 v2.0.1 / V2.0.1 / 2.0.1 / v2.0.1-beta.1）。
    /// </summary>
    public static bool TryParseReleaseVersion(string? raw, out Version? version, out bool isPrereleaseSuffix)
    {
        version = null;
        isPrereleaseSuffix = false;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        Match match = VersionRegex().Match(raw.Trim());
        if (!match.Success)
        {
            return false;
        }

        if (!int.TryParse(match.Groups["major"].Value, out int major)
            || !int.TryParse(match.Groups["minor"].Value, out int minor)
            || !int.TryParse(match.Groups["patch"].Value, out int patch))
        {
            return false;
        }

        version = new Version(major, minor, patch);
        isPrereleaseSuffix = !string.IsNullOrEmpty(match.Groups["prerelease"].Value);
        return true;
    }

    /// <summary>
    /// 严格按运行形态匹配对应 Release 安装包：
    /// - Lite 仅匹配包含 -lite 的 .exe；
    /// - SelfContained 仅匹配不含 -lite / -debug / McpBridge 的 .exe；
    /// 严禁跨形态混用。
    /// </summary>
    public static ReleaseAssetInfo? MatchAssetForEdition(
        IEnumerable<ReleaseAssetInfo> assets,
        AppDistributionEdition edition)
    {
        return assets.FirstOrDefault(asset =>
            asset.Edition == edition
            && !string.IsNullOrWhiteSpace(asset.DownloadUrl)
            && asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 判断某个 Release 附件文件名所属的分发形态；非主程序 .exe 返回 null。
    /// </summary>
    public static AppDistributionEdition? ClassifyExeAssetEdition(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        string name = fileName.Trim();
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // 排除辅助桥接进程与调试包，避免误匹配为主程序更新包
        if (name.Contains("McpBridge", StringComparison.OrdinalIgnoreCase)
            || name.Contains("-debug", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (name.Contains("-lite", StringComparison.OrdinalIgnoreCase))
        {
            return AppDistributionEdition.Lite;
        }

        return AppDistributionEdition.SelfContained;
    }

    public static string BuildExpectedAssetFileName(string tagName, AppDistributionEdition edition)
    {
        string versionPart = tagName.Trim().TrimStart('v', 'V');
        return edition == AppDistributionEdition.Lite
            ? $"ShiftSpace-v{versionPart}-lite.exe"
            : $"ShiftSpace-v{versionPart}.exe";
    }

    public static string? NormalizeSha256(string? rawDigest)
    {
        if (string.IsNullOrWhiteSpace(rawDigest))
        {
            return null;
        }

        string cleaned = rawDigest.Trim();
        if (cleaned.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned["sha256:".Length..].Trim();
        }

        return cleaned.Length == 64 && cleaned.All(Uri.IsHexDigit)
            ? cleaned.ToLowerInvariant()
            : null;
    }

    private async Task<(ReleaseUpdateInfo? Release, bool RateLimited, string? Error)> TryFetchGitHubReleaseApiAsync(
        AppDistributionEdition currentEdition,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_probeTimeout);

            using HttpClient client = CreateClient(_apiHandlerFactory(), _probeTimeout);
            using HttpRequestMessage request = new(HttpMethod.Get, GitHubLatestApiUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");

            using HttpResponseMessage response = await client.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return (null, true, $"HTTP {(int)response.StatusCode} 触发限流");
            }

            if (!response.IsSuccessStatusCode)
            {
                return (null, false, $"HTTP {(int)response.StatusCode}");
            }

            string json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            ReleaseUpdateInfo? parsed = ParseReleaseJson(json, UpdateSourceKind.GitHub, currentEdition);
            return parsed is not null
                ? (parsed, false, null)
                : (null, false, "响应未包含有效的正式版本信息");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, false, "请求超时");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, false, ex.Message);
        }
    }

    private async Task<(ReleaseUpdateInfo? Release, string? Error)> TryFetchGitHubRedirectFallbackAsync(
        AppDistributionEdition currentEdition,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_probeTimeout);

            using HttpClient client = CreateClient(_noRedirectHandlerFactory(), _probeTimeout);
            using HttpRequestMessage request = new(HttpMethod.Get, GitHubLatestWebUrl);
            using HttpResponseMessage response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            Uri? location = response.Headers.Location;
            if ((int)response.StatusCode is < 300 or >= 400 || location is null)
            {
                return (null, $"HTTP {(int)response.StatusCode} 未返回跳转地址");
            }

            string locationText = location.IsAbsoluteUri
                ? location.AbsoluteUri
                : new Uri(new Uri("https://github.com"), location).AbsoluteUri;
            const string marker = "/releases/tag/";
            int idx = locationText.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return (null, "无法从跳转地址解析发布标签");
            }

            string tagName = Uri.UnescapeDataString(locationText[(idx + marker.Length)..].Split('?', '#')[0].Trim('/'));
            if (!TryParseReleaseVersion(tagName, out Version? version, out bool isPrerelease) || isPrerelease)
            {
                return (null, $"跳过无效或预发布标签：{tagName}");
            }

            string normalizedLabel = $"v{version!.Major}.{version.Minor}.{version.Build}";
            string fullName = BuildExpectedAssetFileName(tagName, AppDistributionEdition.SelfContained);
            string liteName = BuildExpectedAssetFileName(tagName, AppDistributionEdition.Lite);
            string downloadBase = $"https://github.com/{GitHubOwner}/{GitHubRepo}/releases/download/{Uri.EscapeDataString(tagName)}";

            var assets = new List<ReleaseAssetInfo>
            {
                new(fullName, $"{downloadBase}/{Uri.EscapeDataString(fullName)}", null, null, AppDistributionEdition.SelfContained),
                new(liteName, $"{downloadBase}/{Uri.EscapeDataString(liteName)}", null, null, AppDistributionEdition.Lite)
            };

            return (new ReleaseUpdateInfo(
                tagName,
                normalizedLabel,
                version,
                tagName,
                string.Empty,
                locationText,
                null,
                UpdateSourceKind.GitHub,
                assets,
                MatchAssetForEdition(assets, currentEdition),
                IsRedirectFallback: true), null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, "请求超时");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, ex.Message);
        }
    }

    private async Task<(ReleaseUpdateInfo? Release, string? Error)> TryFetchAtomGitReleaseApiAsync(
        AppDistributionEdition currentEdition,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_probeTimeout);

            using HttpClient client = CreateClient(_apiHandlerFactory(), _probeTimeout);
            using HttpRequestMessage request = new(HttpMethod.Get, AtomGitLatestApiUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using HttpResponseMessage response = await client.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (null, $"HTTP {(int)response.StatusCode}");
            }

            string json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            ReleaseUpdateInfo? parsed = ParseReleaseJson(json, UpdateSourceKind.AtomGit, currentEdition);
            return parsed is not null
                ? (parsed, null)
                : (null, "响应未包含有效的正式版本信息");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, "请求超时");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, ex.Message);
        }
    }

    internal static ReleaseUpdateInfo? ParseReleaseJson(
        string json,
        UpdateSourceKind source,
        AppDistributionEdition currentEdition)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (GetOptionalBool(root, "draft") || GetOptionalBool(root, "prerelease"))
        {
            return null;
        }

        string tagName = GetOptionalString(root, "tag_name");
        if (!TryParseReleaseVersion(tagName, out Version? version, out bool isPrereleaseSuffix) || isPrereleaseSuffix)
        {
            return null;
        }

        string title = GetOptionalString(root, "name");
        if (string.IsNullOrWhiteSpace(title))
        {
            title = tagName;
        }

        string body = GetOptionalString(root, "body");
        string htmlUrl = GetOptionalString(root, "html_url");
        if (string.IsNullOrWhiteSpace(htmlUrl))
        {
            htmlUrl = source == UpdateSourceKind.AtomGit
                ? $"https://atomgit.com/{AtomGitOwner}/{AtomGitRepo}/releases/tag/{Uri.EscapeDataString(tagName)}"
                : $"https://github.com/{GitHubOwner}/{GitHubRepo}/releases/tag/{Uri.EscapeDataString(tagName)}";
        }

        DateTimeOffset? publishedAt = ParseOptionalDate(root, "published_at") ?? ParseOptionalDate(root, "created_at");

        var assets = new List<ReleaseAssetInfo>();
        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement assetEl in assetsEl.EnumerateArray())
            {
                if (assetEl.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                // AtomGit 同时返回 type="source" 源码归档与 type="attach" 发布附件，仅采集可执行附件
                string assetType = GetOptionalString(assetEl, "type");
                if (!string.IsNullOrEmpty(assetType)
                    && string.Equals(assetType, "source", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string name = GetOptionalString(assetEl, "name");
                AppDistributionEdition? edition = ClassifyExeAssetEdition(name);
                if (edition is null)
                {
                    continue;
                }

                string downloadUrl = GetOptionalString(assetEl, "browser_download_url");
                if (string.IsNullOrWhiteSpace(downloadUrl))
                {
                    continue;
                }

                long? sizeBytes = assetEl.TryGetProperty("size", out JsonElement sizeEl)
                    && sizeEl.ValueKind == JsonValueKind.Number
                    && sizeEl.TryGetInt64(out long parsedSize)
                    && parsedSize > 0
                    ? parsedSize
                    : null;

                string? sha256 = NormalizeSha256(GetOptionalString(assetEl, "digest"));
                assets.Add(new ReleaseAssetInfo(name, downloadUrl, sizeBytes, sha256, edition.Value));
            }
        }

        string versionText = $"v{version!.Major}.{version.Minor}.{version.Build}";
        ReleaseAssetInfo? matchedAsset = MatchAssetForEdition(assets, currentEdition);

        return new ReleaseUpdateInfo(
            tagName,
            versionText,
            version,
            title,
            body,
            htmlUrl,
            publishedAt,
            source,
            assets,
            matchedAsset);
    }

    private bool TryReadValidCache(
        string currentVersionText,
        AppDistributionEdition currentEdition,
        DateTimeOffset nowUtc,
        out UpdateCheckResult? result)
    {
        result = null;
        try
        {
            if (_cacheTtl <= TimeSpan.Zero || !File.Exists(_cacheFilePath))
            {
                return false;
            }

            string json = File.ReadAllText(_cacheFilePath);
            CachedUpdateCheckDocument? doc = JsonSerializer.Deserialize<CachedUpdateCheckDocument>(json, CacheJsonOptions);
            if (doc is null || doc.Release is null)
            {
                return false;
            }

            if (nowUtc - doc.CheckedAtUtc > _cacheTtl || doc.CheckedAtUtc > nowUtc.AddMinutes(5))
            {
                return false;
            }

            if (!string.Equals(doc.CurrentVersion, currentVersionText, StringComparison.OrdinalIgnoreCase)
                || doc.CurrentEdition != currentEdition)
            {
                return false;
            }

            if (!TryParseReleaseVersion(doc.Release.TagName, out Version? remoteVersion, out bool isPrerelease)
                || isPrerelease
                || !TryParseReleaseVersion(currentVersionText, out Version? localVersion, out _))
            {
                return false;
            }

            List<ReleaseAssetInfo> assets = (doc.Release.Assets ?? [])
                .Select(a => new ReleaseAssetInfo(a.Name, a.DownloadUrl, a.SizeBytes, a.Sha256, a.Edition))
                .ToList();

            var releaseInfo = new ReleaseUpdateInfo(
                doc.Release.TagName,
                $"v{remoteVersion!.Major}.{remoteVersion.Minor}.{remoteVersion.Build}",
                remoteVersion,
                doc.Release.Title,
                doc.Release.ReleaseNotes,
                doc.Release.ReleasePageUrl,
                doc.Release.PublishedAt,
                doc.Release.Source,
                assets,
                MatchAssetForEdition(assets, currentEdition),
                doc.Release.IsRedirectFallback);

            bool hasUpdate = remoteVersion > localVersion!;
            result = new UpdateCheckResult(
                hasUpdate ? UpdateCheckStatus.UpdateAvailable : UpdateCheckStatus.UpToDate,
                currentVersionText,
                currentEdition,
                releaseInfo,
                FromCache: true,
                doc.CheckedAtUtc);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void TryWriteCache(UpdateCheckResult result)
    {
        if (result.Status == UpdateCheckStatus.Failed || result.LatestRelease is null)
        {
            return;
        }

        try
        {
            string? dir = Path.GetDirectoryName(_cacheFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            ReleaseUpdateInfo r = result.LatestRelease;
            var doc = new CachedUpdateCheckDocument
            {
                CheckedAtUtc = result.CheckedAtUtc,
                CurrentVersion = result.CurrentVersion,
                CurrentEdition = result.CurrentEdition,
                Release = new CachedReleaseDocument
                {
                    TagName = r.TagName,
                    Title = r.Title,
                    ReleaseNotes = r.ReleaseNotes,
                    ReleasePageUrl = r.ReleasePageUrl,
                    PublishedAt = r.PublishedAt,
                    Source = r.Source,
                    IsRedirectFallback = r.IsRedirectFallback,
                    Assets = r.Assets.Select(a => new CachedAssetDocument
                    {
                        Name = a.Name,
                        DownloadUrl = a.DownloadUrl,
                        SizeBytes = a.SizeBytes,
                        Sha256 = a.Sha256,
                        Edition = a.Edition
                    }).ToList()
                }
            };

            string tempPath = $"{_cacheFilePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(doc, CacheJsonOptions));
            File.Move(tempPath, _cacheFilePath, overwrite: true);
        }
        catch
        {
            // 缓存写入失败不阻断更新提示主链路
        }
    }

    private static HttpClient CreateClient(HttpMessageHandler handler, TimeSpan timeout)
    {
        var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = timeout
        };
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ShiftSpace", "2.0"));
        return client;
    }

    private static HttpMessageHandler CreateDefaultApiHandler() => new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(4),
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    };

    private static HttpMessageHandler CreateDefaultNoRedirectHandler() => new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(4),
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    };

    private static HttpMessageHandler CreateDefaultDownloadHandler() => new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(10),
        AllowAutoRedirect = true,
        AutomaticDecompression = DecompressionMethods.None
    };

    private static string NormalizeVersionLabel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "v0.0.0";
        }

        string trimmed = raw.Trim();
        return trimmed.StartsWith('v') || trimmed.StartsWith('V')
            ? $"v{trimmed[1..]}"
            : $"v{trimmed}";
    }

    private static string GetOptionalString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? string.Empty
            : string.Empty;
    }

    private static bool GetOptionalBool(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out JsonElement prop) && prop.ValueKind == JsonValueKind.True;
    }

    private static DateTimeOffset? ParseOptionalDate(JsonElement element, string propertyName)
    {
        string text = GetOptionalString(element, propertyName);
        return DateTimeOffset.TryParse(text, out DateTimeOffset parsed) ? parsed : null;
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    [GeneratedRegex(@"^[vV]?(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)(?:-(?<prerelease>[0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    private sealed class CachedUpdateCheckDocument
    {
        public DateTimeOffset CheckedAtUtc { get; set; }
        public string CurrentVersion { get; set; } = string.Empty;
        public AppDistributionEdition CurrentEdition { get; set; }
        public CachedReleaseDocument? Release { get; set; }
    }

    private sealed class CachedReleaseDocument
    {
        public string TagName { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string ReleaseNotes { get; set; } = string.Empty;
        public string ReleasePageUrl { get; set; } = string.Empty;
        public DateTimeOffset? PublishedAt { get; set; }
        public UpdateSourceKind Source { get; set; }
        public bool IsRedirectFallback { get; set; }
        public List<CachedAssetDocument>? Assets { get; set; }
    }

    private sealed class CachedAssetDocument
    {
        public string Name { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        public long? SizeBytes { get; set; }
        public string? Sha256 { get; set; }
        public AppDistributionEdition Edition { get; set; }
    }
}

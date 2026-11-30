using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MigrationCore.Models.Update;
using MigrationCore.Services.Update;
using MoveWithSymlinkWPF;
using MoveWithSymlinkWPF.Services;
using MoveWithSymlinkWPF.ViewModels;
using MoveWithSymlinkWPF.Views;

internal static class AppUpdateCases
{
    public static async Task RunAsync(Func<string, Func<Task>, Task> test)
    {
        await test("SemVerParsingAndComparison", async () =>
        {
            Require(AppUpdateService.TryParseReleaseVersion("v2.0.1", out Version? v1, out bool pre1) && !pre1 && v1 == new Version(2, 0, 1),
                "应正确解析 v2.0.1");
            Require(AppUpdateService.TryParseReleaseVersion("V2.1.0", out Version? v2, out bool pre2) && !pre2 && v2 > v1,
                "应正确解析并比较 V2.1.0 > v2.0.1");
            Require(AppUpdateService.TryParseReleaseVersion("2.0.2-beta.1", out Version? v3, out bool pre3) && pre3 && v3 == new Version(2, 0, 2),
                "应识别预发布后缀 -beta.1");
            Require(!AppUpdateService.TryParseReleaseVersion("latest", out _, out _),
                "非数字标签 latest 不应解析为有效版本号");
            await Task.CompletedTask;
        });

        await test("EditionResolutionPriority", async () =>
        {
            // 打包元数据优先于文件名与运行时路径（即使用户改名 exe 仍准确）
            Require(VersionService.ResolveDistributionEdition("true", @"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.0\", @"C:\Tools\ShiftSpace-v2.0.1-lite.exe")
                == AppDistributionEdition.SelfContained,
                "SelfContained=true 元数据应优先判定为完整版");
            Require(VersionService.ResolveDistributionEdition("false", @"C:\App\", @"C:\Tools\清移空间助手.exe")
                == AppDistributionEdition.Lite,
                "SelfContained=false 元数据应优先判定为 Lite 轻量版");
            // 无元数据时按文件名与共享运行时特征判定
            Require(VersionService.ResolveDistributionEdition(null, @"C:\App\", @"C:\Tools\ShiftSpace-v2.0.1-lite.exe")
                == AppDistributionEdition.Lite,
                "无元数据时 -lite 文件名应判定为 Lite 轻量版");
            Require(VersionService.ResolveDistributionEdition("", @"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.5\", @"C:\App\清移空间助手.exe")
                == AppDistributionEdition.Lite,
                "共享 dotnet 运行时目录应判定为 Lite 轻量版");
            Require(VersionService.ResolveDistributionEdition("", @"C:\Users\Test\AppData\Local\Temp\.net\ShiftSpace\abc\", @"C:\App\ShiftSpace-v2.0.1.exe")
                == AppDistributionEdition.SelfContained,
                "自解压运行时目录应判定为完整版");
            await Task.CompletedTask;
        });

        await test("GitHubPrimaryMatchesExactEditionLiteAndFull", async () =>
        {
            string ghJson = BuildGitHubReleaseJson("v2.0.2",
                fullSha: new string('a', 64),
                liteSha: new string('b', 64));

            string cacheDir = CreateTempDir();
            try
            {
                int atomGitCalls = 0;
                var service = new AppUpdateService(
                    cacheFilePath: Path.Combine(cacheDir, "cache-full.json"),
                    apiHandlerFactory: () => new StubHttpMessageHandler(req =>
                    {
                        if (req.RequestUri!.Host.Contains("github.com", StringComparison.OrdinalIgnoreCase))
                        {
                            return JsonResponse(HttpStatusCode.OK, ghJson);
                        }
                        atomGitCalls++;
                        return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                    }));

                UpdateCheckResult fullResult = await service.CheckForUpdatesAsync("v2.0.1", AppDistributionEdition.SelfContained, forceRefresh: true);
                Require(fullResult.HasUpdate, "完整版应检测到 v2.0.2 更新");
                Require(fullResult.LatestRelease!.Source == UpdateSourceKind.GitHub, "默认应优先走 GitHub Release");
                Require(atomGitCalls == 0, "GitHub 成功时不应请求 AtomGit");
                Require(fullResult.LatestRelease.MatchedAsset is not null
                    && fullResult.LatestRelease.MatchedAsset.Name == "ShiftSpace-v2.0.2.exe"
                    && fullResult.LatestRelease.MatchedAsset.Edition == AppDistributionEdition.SelfContained
                    && fullResult.LatestRelease.MatchedAsset.Sha256 == new string('a', 64),
                    "完整版必须严格匹配非 lite 安装包与 SHA-256");

                UpdateCheckResult liteResult = await service.CheckForUpdatesAsync("v2.0.1", AppDistributionEdition.Lite, forceRefresh: true);
                Require(liteResult.HasUpdate, "Lite 版应检测到 v2.0.2 更新");
                Require(liteResult.LatestRelease!.MatchedAsset is not null
                    && liteResult.LatestRelease.MatchedAsset.Name == "ShiftSpace-v2.0.2-lite.exe"
                    && liteResult.LatestRelease.MatchedAsset.Edition == AppDistributionEdition.Lite
                    && liteResult.LatestRelease.MatchedAsset.Sha256 == new string('b', 64),
                    "Lite 版必须严格匹配 -lite.exe 安装包与 SHA-256");
            }
            finally
            {
                CleanupTempDir(cacheDir);
            }
        });

        await test("FallbackToAtomGitWhenGitHubUnreachable", async () =>
        {
            string atomJson = BuildAtomGitReleaseJson("v2.0.3",
                fullSha: new string('c', 64),
                liteSha: new string('d', 64));

            string cacheDir = CreateTempDir();
            try
            {
                int ghCalls = 0;
                int atomCalls = 0;
                var service = new AppUpdateService(
                    cacheFilePath: Path.Combine(cacheDir, "cache-atom.json"),
                    apiHandlerFactory: () => new StubHttpMessageHandler(req =>
                    {
                        if (req.RequestUri!.Host.Contains("github.com", StringComparison.OrdinalIgnoreCase))
                        {
                            ghCalls++;
                            throw new HttpRequestException("Simulated GitHub unreachable");
                        }

                        if (req.RequestUri.Host.Contains("atomgit.com", StringComparison.OrdinalIgnoreCase))
                        {
                            atomCalls++;
                            return JsonResponse(HttpStatusCode.OK, atomJson);
                        }

                        return new HttpResponseMessage(HttpStatusCode.NotFound);
                    }));

                UpdateCheckResult result = await service.CheckForUpdatesAsync("v2.0.1", AppDistributionEdition.Lite, forceRefresh: true);
                Require(ghCalls == 1 && atomCalls == 1, $"应先请求 GitHub 再回退 AtomGit（gh={ghCalls}, atom={atomCalls}）");
                Require(result.HasUpdate, "AtomGit 应成功检测到 v2.0.3 更新");
                Require(result.LatestRelease!.Source == UpdateSourceKind.AtomGit, "来源应标记为 AtomGit");
                Require(result.LatestRelease.ReleasePageUrl == "https://atomgit.com/zhao-wuyan/ShiftSpaceTool/releases/tag/v2.0.3",
                    "AtomGit 缺少 html_url 时应自动拼接 tag 发布页地址");
                Require(result.LatestRelease.MatchedAsset is not null
                    && result.LatestRelease.MatchedAsset.Name == "ShiftSpace-v2.0.3-lite.exe"
                    && result.LatestRelease.MatchedAsset.DownloadUrl.StartsWith("https://atomgit.com/", StringComparison.OrdinalIgnoreCase),
                    "AtomGit 回退时 Lite 版应仅匹配 type=attach 的 -lite.exe，忽略 source 归档");
            }
            finally
            {
                CleanupTempDir(cacheDir);
            }
        });

        await test("GitHubRateLimitFallsBackTo302Redirect", async () =>
        {
            string cacheDir = CreateTempDir();
            try
            {
                var service = new AppUpdateService(
                    cacheFilePath: Path.Combine(cacheDir, "cache-redirect.json"),
                    apiHandlerFactory: () => new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)),
                    noRedirectHandlerFactory: () => new StubHttpMessageHandler(_ =>
                    {
                        var resp = new HttpResponseMessage(HttpStatusCode.Found);
                        resp.Headers.Location = new Uri("https://github.com/zhao-wuyan/ShiftSpaceTool/releases/tag/v2.0.4");
                        return resp;
                    }));

                UpdateCheckResult result = await service.CheckForUpdatesAsync("v2.0.1", AppDistributionEdition.Lite, forceRefresh: true);
                Require(result.HasUpdate, "GitHub 403 限流时应通过 302 跳转检测到 v2.0.4");
                Require(result.LatestRelease!.Source == UpdateSourceKind.GitHub && result.LatestRelease.IsRedirectFallback,
                    "应标记为 GitHub 302 兜底");
                Require(result.LatestRelease.MatchedAsset is not null
                    && result.LatestRelease.MatchedAsset.Name == "ShiftSpace-v2.0.4-lite.exe",
                    "302 兜底时 Lite 版也应生成对应的 -lite.exe 直链");
            }
            finally
            {
                CleanupTempDir(cacheDir);
            }
        });

        await test("NeverCrossMatchEditionWhenTargetAssetMissing", async () =>
        {
            // 仅包含完整版 exe 的 Release，Lite 客户端绝不能跨形态匹配完整版
            string onlyFullJson = """
            {
              "tag_name": "v2.0.5",
              "name": "v2.0.5",
              "draft": false,
              "prerelease": false,
              "html_url": "https://github.com/zhao-wuyan/ShiftSpaceTool/releases/tag/v2.0.5",
              "body": "notes",
              "assets": [
                {
                  "name": "ShiftSpace-v2.0.5.exe",
                  "size": 65000000,
                  "browser_download_url": "https://github.com/zhao-wuyan/ShiftSpaceTool/releases/download/v2.0.5/ShiftSpace-v2.0.5.exe"
                }
              ]
            }
            """;

            string cacheDir = CreateTempDir();
            try
            {
                var service = new AppUpdateService(
                    cacheFilePath: Path.Combine(cacheDir, "cache-missing.json"),
                    apiHandlerFactory: () => new StubHttpMessageHandler(_ => JsonResponse(HttpStatusCode.OK, onlyFullJson)));

                UpdateCheckResult liteResult = await service.CheckForUpdatesAsync("v2.0.1", AppDistributionEdition.Lite, forceRefresh: true);
                Require(liteResult.HasUpdate, "应提示发现新版本");
                Require(liteResult.LatestRelease!.MatchedAsset is null, "缺少 -lite.exe 时 Lite 客户端严禁回退匹配完整版 exe");
            }
            finally
            {
                CleanupTempDir(cacheDir);
            }
        });

        await test("CacheHitForceRefreshAndVersionInvalidation", async () =>
        {
            string ghJson = BuildGitHubReleaseJson("v2.0.2", new string('1', 64), new string('2', 64));
            string cacheDir = CreateTempDir();
            try
            {
                int networkCalls = 0;
                DateTimeOffset fakeNow = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
                var service = new AppUpdateService(
                    cacheFilePath: Path.Combine(cacheDir, "cache.json"),
                    cacheTtl: TimeSpan.FromHours(6),
                    apiHandlerFactory: () => new StubHttpMessageHandler(_ =>
                    {
                        networkCalls++;
                        return JsonResponse(HttpStatusCode.OK, ghJson);
                    }),
                    utcNow: () => fakeNow);

                UpdateCheckResult first = await service.CheckForUpdatesAsync("v2.0.1", AppDistributionEdition.SelfContained);
                Require(!first.FromCache && networkCalls == 1, "首次检测应走网络");

                // 2 小时后仍在 TTL 内 -> 命中缓存
                fakeNow = fakeNow.AddHours(2);
                UpdateCheckResult second = await service.CheckForUpdatesAsync("v2.0.1", AppDistributionEdition.SelfContained);
                Require(second.FromCache && networkCalls == 1, "TTL 内重复检测应命中本地缓存");

                // 手动强制刷新 -> 绕过缓存
                UpdateCheckResult forced = await service.CheckForUpdatesAsync("v2.0.1", AppDistributionEdition.SelfContained, forceRefresh: true);
                Require(!forced.FromCache && networkCalls == 2, "forceRefresh=true 应绕过缓存联网核对");

                // 用户已升级到 v2.0.2 -> 缓存因本地版本号变化立即失效
                UpdateCheckResult upgraded = await service.CheckForUpdatesAsync("v2.0.2", AppDistributionEdition.SelfContained);
                Require(!upgraded.FromCache && networkCalls == 3 && upgraded.Status == UpdateCheckStatus.UpToDate,
                    "本地版本升级后旧缓存应自动失效并判定为 UpToDate");
            }
            finally
            {
                CleanupTempDir(cacheDir);
            }
        });

        await test("DownloadAssetVerifiesSha256AndCleansUpOnMismatch", async () =>
        {
            byte[] payload = Encoding.UTF8.GetBytes("ShiftSpace mock installer payload v2.0.2");
            string validSha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            string wrongSha = new string('f', 64);

            string tempDir = CreateTempDir();
            try
            {
                var service = new AppUpdateService(
                    cacheFilePath: Path.Combine(tempDir, "cache-dl.json"),
                    downloadHandlerFactory: () => new StubHttpMessageHandler(_ =>
                    {
                        var resp = new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new ByteArrayContent(payload)
                        };
                        resp.Content.Headers.ContentLength = payload.Length;
                        return resp;
                    }));

                string goodDest = Path.Combine(tempDir, "ShiftSpace-v2.0.2-lite.exe");
                var goodAsset = new ReleaseAssetInfo("ShiftSpace-v2.0.2-lite.exe", "https://example.invalid/lite.exe", payload.Length, validSha, AppDistributionEdition.Lite);
                UpdateDownloadResult goodResult = await service.DownloadAssetAsync(goodAsset, goodDest);
                Require(goodResult.Succeeded && goodResult.Sha256Verified == true && File.Exists(goodDest),
                    "SHA-256 匹配时应成功落盘并通过校验");
                Require(Directory.GetFiles(tempDir, "*.downloading").Length == 0, "成功后不应遗留 .downloading 临时文件");

                string badDest = Path.Combine(tempDir, "ShiftSpace-v2.0.2-bad.exe");
                var badAsset = new ReleaseAssetInfo("ShiftSpace-v2.0.2-lite.exe", "https://example.invalid/lite.exe", payload.Length, wrongSha, AppDistributionEdition.Lite);
                UpdateDownloadResult badResult = await service.DownloadAssetAsync(badAsset, badDest);
                Require(!badResult.Succeeded && badResult.Sha256Verified == false && !File.Exists(badDest),
                    "SHA-256 不匹配时必须拒绝落盘");
                Require(Directory.GetFiles(tempDir, "*.downloading").Length == 0, "校验失败后必须自动删除 .downloading 临时文件");
            }
            finally
            {
                CleanupTempDir(tempDir);
            }
        });

        await test("WpfHeaderUpdateStateAndWindowSmoke", async () =>
        {
            Exception? staError = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var vm = new MainViewModel();
                    Require(!vm.HasAppUpdate, "初始状态不应显示有更新");

                    var asset = new ReleaseAssetInfo(
                        "ShiftSpace-v2.9.9-lite.exe",
                        "https://github.com/zhao-wuyan/ShiftSpaceTool/releases/download/v2.9.9/ShiftSpace-v2.9.9-lite.exe",
                        7500000,
                        new string('a', 64),
                        AppDistributionEdition.Lite);
                    var release = new ReleaseUpdateInfo(
                        "v2.9.9",
                        "v2.9.9",
                        new Version(2, 9, 9),
                        "v2.9.9",
                        "## v2.9.9 更新说明\n\n### 新特性\n- **支持 Markdown 渲染** 与 `SHA-256` 校验",
                        "https://github.com/zhao-wuyan/ShiftSpaceTool/releases/tag/v2.9.9",
                        DateTimeOffset.UtcNow,
                        UpdateSourceKind.GitHub,
                        [asset],
                        asset);
                    var updateResult = new UpdateCheckResult(
                        UpdateCheckStatus.UpdateAvailable,
                        "v2.0.1",
                        AppDistributionEdition.Lite,
                        release,
                        FromCache: false,
                        DateTimeOffset.UtcNow);

                    vm.ApplyUpdateCheckResult(updateResult);
                    Require(vm.HasAppUpdate && vm.AvailableUpdateVersionText == "v2.9.9",
                        "ApplyUpdateCheckResult 应点亮顶栏更新提示状态");

                    var win = new UpdateCheckWindow(
                        new AppUpdateService(),
                        "v2.0.1",
                        AppDistributionEdition.Lite,
                        updateResult,
                        autoRefreshOnOpen: false);
                    try
                    {
                        var availablePanel = win.FindName("UpdateAvailablePanel") as Grid;
                        var scroll = win.FindName("ReleaseNotesScrollViewer") as ScrollViewer;
                        var mdViewer = win.FindName("ReleaseNotesViewer") as MoveWithSymlinkWPF.Controls.SafeMarkdownViewer;
                        var urlBox = win.FindName("DirectUrlTextBox") as TextBox;
                        Require(availablePanel is not null && availablePanel.RowDefinitions.Count == 3,
                            "UpdateAvailablePanel 必须为 3 行 Grid（Auto / * / Auto），避免下载完成区被底部裁剪");
                        Require(scroll is not null && scroll.MinHeight >= 120 && scroll.MaxHeight >= 220,
                            "更新说明滚动区必须具备合理展开高度，避免被折叠为单行");
                        Require(mdViewer is not null, "更新说明必须使用 SafeMarkdownViewer 渲染 Markdown");
                        Require(urlBox is not null && urlBox.Style is not null, "直链兜底框必须使用显式样式脱离全局 TextBox Height=40 约束");
                    }
                    finally
                    {
                        win.Close();
                    }

                    // 回归检查：主窗口顶栏版本号与更新徽章按钮必须显式声明 Style，严禁回退到 App.xaml 隐式缩放动画样式
                    var mainWindow = new MainWindow();
                    try
                    {
                        Button? versionBtn = FindButtonByAutomationId(mainWindow, "HeaderVersionButton");
                        Button? updateBadge = FindButtonByAutomationId(mainWindow, "HeaderUpdateBadge");
                        Require(versionBtn is not null && versionBtn.Style is not null && versionBtn.Style.Triggers.Count == 0,
                            "HeaderVersionButton 必须使用显式无缩放动画 Style，避免悬停触发 RenderTransform 异常");
                        Require(updateBadge is not null && updateBadge.Style is not null && updateBadge.Style.Triggers.Count == 0,
                            "HeaderUpdateBadge 必须使用显式无缩放动画 Style，避免悬停触发 RenderTransform 异常");
                    }
                    finally
                    {
                        mainWindow.Close();
                    }
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (staError is not null)
            {
                throw new InvalidOperationException($"WPF STA 冒烟失败：{staError.Message}", staError);
            }

            await Task.CompletedTask;
        });
    }

    private static string BuildGitHubReleaseJson(string tag, string fullSha, string liteSha)
    {
        return $$"""
        {
          "tag_name": "{{tag}}",
          "name": "{{tag}}",
          "draft": false,
          "prerelease": false,
          "html_url": "https://github.com/zhao-wuyan/ShiftSpaceTool/releases/tag/{{tag}}",
          "published_at": "2026-11-30T04:00:00Z",
          "body": "## {{tag}} 更新说明\n- 新增功能",
          "assets": [
            {
              "name": "ShiftSpace-{{tag}}-lite.exe",
              "size": 7518356,
              "digest": "sha256:{{liteSha}}",
              "browser_download_url": "https://github.com/zhao-wuyan/ShiftSpaceTool/releases/download/{{tag}}/ShiftSpace-{{tag}}-lite.exe"
            },
            {
              "name": "ShiftSpace-{{tag}}.exe",
              "size": 65342725,
              "digest": "sha256:{{fullSha}}",
              "browser_download_url": "https://github.com/zhao-wuyan/ShiftSpaceTool/releases/download/{{tag}}/ShiftSpace-{{tag}}.exe"
            }
          ]
        }
        """;
    }

    private static string BuildAtomGitReleaseJson(string tag, string fullSha, string liteSha)
    {
        return $$"""
        {
          "tag_name": "{{tag}}",
          "name": "{{tag}}",
          "prerelease": false,
          "created_at": "2026-11-30T12:00:00+08:00",
          "body": "## {{tag}} AtomGit 同步说明",
          "assets": [
            {
              "name": "{{tag}}.zip",
              "type": "source",
              "browser_download_url": "https://raw.atomgit.com/zhao-wuyan/ShiftSpaceTool/archive/refs/heads/{{tag}}.zip"
            },
            {
              "name": "ShiftSpace-{{tag}}.exe",
              "type": "attach",
              "size": 65342725,
              "digest": "sha256:{{fullSha}}",
              "browser_download_url": "https://atomgit.com/zhao-wuyan/ShiftSpaceTool/releases/download/{{tag}}/ShiftSpace-{{tag}}.exe"
            },
            {
              "name": "ShiftSpace-{{tag}}-lite.exe",
              "type": "attach",
              "size": 7518356,
              "digest": "sha256:{{liteSha}}",
              "browser_download_url": "https://atomgit.com/zhao-wuyan/ShiftSpaceTool/releases/download/{{tag}}/ShiftSpace-{{tag}}-lite.exe"
            }
          ]
        }
        """;
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode statusCode, string json) =>
        new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"shiftspace-update-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupTempDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static Button? FindButtonByAutomationId(DependencyObject root, string automationId)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dep)
            {
                continue;
            }

            if (dep is Button btn && string.Equals(AutomationProperties.GetAutomationId(btn), automationId, StringComparison.Ordinal))
            {
                return btn;
            }

            Button? nested = FindButtonByAutomationId(dep, automationId);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responder(request));
        }
    }
}

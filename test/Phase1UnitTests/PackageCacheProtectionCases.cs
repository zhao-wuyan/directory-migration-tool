using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MigrationCore.Models.Cleanup;
using MigrationCore.Models.Scanning;
using MigrationCore.Services.Cleanup;
using MigrationCore.Services.Scanning;

/// <summary>
/// 依赖包缓存来源保护（Maven _remote.repositories / npm _cacache index-v5）端到端回归。
/// 全部使用 %TEMP% 下的隔离目录与自定义测试根，不读取或修改真实用户缓存。
/// </summary>
internal static class PackageCacheProtectionCases
{
    private const string MavenRuleId = "dev-maven-cache";
    private const string NpmRuleId = "dev-npm-cache";
    private const string CautionPhrase = "确认清理";

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task RunAsync(Func<string, Func<Task>, Task> test)
    {
        await test("PackageCacheProtection-maven-public-local-missing-unknown-classification", async () =>
        {
            string tempRoot = NewTempRoot("MavenClassify");
            string repo = Path.Combine(tempRoot, "repository");
            Directory.CreateDirectory(repo);
            CleanupService service = CreateService(tempRoot, out VolumeSnapshotCache cache);
            try
            {
                // 1.0.0 公开下载：jar/pom 均由 central 追踪，校验和与 _remote.repositories 属同版本，全部可清理。
                string publicDir = CreateMavenVersionDir(repo, "public-lib", "1.0.0");
                var publicPayload = WriteMavenPayload(publicDir, "public-lib", "1.0.0");
                WriteMavenTracking(publicDir, ["public-lib-1.0.0.jar", "public-lib-1.0.0.pom"], "central");
                string publicTracking = Path.Combine(publicDir, "_remote.repositories");
                string[] publicFiles =
                [
                    publicPayload.Jar, publicPayload.Pom, publicPayload.JarSha1, publicPayload.PomSha1, publicTracking
                ];

                // 2.0.0 本地安装（空 repoId）：整版本保护。
                string localDir = CreateMavenVersionDir(repo, "local-lib", "2.0.0");
                var localPayload = WriteMavenPayload(localDir, "local-lib", "2.0.0");
                WriteMavenTracking(localDir, ["local-lib-2.0.0.jar", "local-lib-2.0.0.pom"], repoId: null);
                string[] localFiles =
                [
                    localPayload.Jar, localPayload.Pom, localPayload.JarSha1, localPayload.PomSha1,
                    Path.Combine(localDir, "_remote.repositories")
                ];

                // 3.0.0 无追踪元数据：保守整版本保护。
                string missingDir = CreateMavenVersionDir(repo, "missing-lib", "3.0.0");
                var missingPayload = WriteMavenPayload(missingDir, "missing-lib", "3.0.0");
                string[] missingFiles =
                [
                    missingPayload.Jar, missingPayload.Pom, missingPayload.JarSha1, missingPayload.PomSha1
                ];

                // 4.0.0 企业内部源：无法证明公开可重下，整版本保护。
                string privateDir = CreateMavenVersionDir(repo, "private-lib", "4.0.0");
                var privatePayload = WriteMavenPayload(privateDir, "private-lib", "4.0.0");
                WriteMavenTracking(privateDir, ["private-lib-4.0.0.jar", "private-lib-4.0.0.pom"], "private-test-repo-7f3a9c1e");
                string[] privateFiles =
                [
                    privatePayload.Jar, privatePayload.Pom, privatePayload.JarSha1, privatePayload.PomSha1,
                    Path.Combine(privateDir, "_remote.repositories")
                ];

                CleanupRuleDefinition rule = CreateRule(MavenRuleId, repo);
                CleanupRuleScanResult result = await ScanSingleRuleAsync(service, rule);

                Require(result.MatchedCount == 5,
                    $"Only the central-tracked version should be clean, got MatchedCount={result.MatchedCount}");
                Require(result.ProtectedPackageCount == 14,
                    $"Local/missing/unknown versions must all be protected, got ProtectedPackageCount={result.ProtectedPackageCount}");
                Require(result.HasProtectedPackages && !result.IncludesProtectedPackages,
                    "Scan result must expose protected packages without silently including them");

                foreach (string file in publicFiles)
                {
                    Require(ContainsPreviewPath(result.PreviewItems, file), $"Public tracked file should be clean: {file}");
                    Require(!ContainsPreviewPath(result.ProtectedPackagePreviewItems, file), $"Public tracked file must not be protected: {file}");
                }

                foreach (string file in localFiles.Concat(missingFiles).Concat(privateFiles))
                {
                    Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, file), $"Protected file missing from protected preview: {file}");
                    Require(!ContainsPreviewPath(result.PreviewItems, file), $"Protected file must not enter clean preview: {file}");
                }

                Require(ExpectsProtected(result, localPayload.Jar), "Local-install version must be protected by expectation snapshot");
                Require(!ExpectsClean(result, localPayload.Jar), "Local-install version must not be in the clean expectation snapshot");

                long publicBytes = publicFiles.Sum(p => new FileInfo(p).Length);
                long protectedBytes = localFiles.Concat(missingFiles).Concat(privateFiles).Sum(p => new FileInfo(p).Length);
                Require(result.TotalBytes == publicBytes,
                    $"Clean TotalBytes mismatch: expected {publicBytes}, got {result.TotalBytes}");
                Require(result.ProtectedPackageBytes == protectedBytes,
                    $"ProtectedPackageBytes mismatch: expected {protectedBytes}, got {result.ProtectedPackageBytes}");
            }
            finally
            {
                cache.Dispose();
                TryDelete(tempRoot);
            }
        });

        await test("PackageCacheProtection-maven-settings-mapping-overrides-public-id-heuristic", async () =>
        {
            string tempRoot = NewTempRoot("MavenSettings");
            string repo = Path.Combine(tempRoot, "repository");
            Directory.CreateDirectory(repo);
            try
            {
                // central 在 _remote.repositories 中是已知公开源，但显式 settings.xml 将其映射到企业地址时必须改为保护。
                string redirectedDir = CreateMavenVersionDir(repo, "enterprise-redirect-lib", "1.0.0");
                var redirected = WriteMavenPayload(redirectedDir, "enterprise-redirect-lib", "1.0.0");
                WriteMavenTracking(redirectedDir, ["enterprise-redirect-lib-1.0.0.jar", "enterprise-redirect-lib-1.0.0.pom"], "central");
                string redirectedTracking = Path.Combine(redirectedDir, "_remote.repositories");

                // 同一仓库中未被 settings 改写的已知公开源保持可清理，证明映射按 id 生效而非整仓失效。
                string aliyunDir = CreateMavenVersionDir(repo, "aliyun-sibling-lib", "1.0.0");
                var aliyun = WriteMavenPayload(aliyunDir, "aliyun-sibling-lib", "1.0.0");
                WriteMavenTracking(aliyunDir, ["aliyun-sibling-lib-1.0.0.jar", "aliyun-sibling-lib-1.0.0.pom"], "aliyun");

                string settingsDir = Path.Combine(tempRoot, "settings");
                Directory.CreateDirectory(settingsDir);
                string enterpriseSettings = Path.Combine(settingsDir, "enterprise-settings.xml");
                File.WriteAllText(enterpriseSettings, """
                    <settings>
                      <mirrors>
                        <mirror>
                          <id>central</id>
                          <url>https://nexus.enterprise.example/repository/maven-releases</url>
                          <mirrorOf>*</mirrorOf>
                        </mirror>
                      </mirrors>
                    </settings>
                    """);

                PackageCacheProtectionMap enterpriseMap = PackageCacheProtectionMap.Build(
                    MavenRuleId, repo, enterpriseSettings, CancellationToken.None);
                foreach (string file in new[] { redirected.Jar, redirected.Pom, redirected.JarSha1, redirected.PomSha1, redirectedTracking })
                {
                    Require(enterpriseMap.GetProtectionReason(file) is not null,
                        $"settings.xml central -> enterprise URL must override the known-public heuristic: {file}");
                }
                Require(enterpriseMap.GetProtectionReason(aliyun.Jar) is null,
                    "A known-public repo id not remapped by settings.xml should stay clean");
                Require(enterpriseMap.GetProtectionReason(aliyun.Pom) is null,
                    "A known-public repo id not remapped by settings.xml should stay clean");

                // 反向控制：同一 central 在 settings.xml 中映射到已批准的公开 URL 时，仍应可清理。
                // 同时验证未知 id 经 settings.xml 映射到公开 URL 后可被信任。
                string companyDir = CreateMavenVersionDir(repo, "company-mirror-lib", "1.0.0");
                var company = WriteMavenPayload(companyDir, "company-mirror-lib", "1.0.0");
                WriteMavenTracking(companyDir, ["company-mirror-lib-1.0.0.jar", "company-mirror-lib-1.0.0.pom"], "company-nexus");

                string approvedSettings = Path.Combine(settingsDir, "approved-settings.xml");
                File.WriteAllText(approvedSettings, """
                    <settings>
                      <mirrors>
                        <mirror>
                          <id>central</id>
                          <url>https://repo.maven.apache.org/maven2</url>
                          <mirrorOf>*</mirrorOf>
                        </mirror>
                        <mirror>
                          <id>company-nexus</id>
                          <url>https://repo1.maven.org/maven2</url>
                          <mirrorOf>company-*</mirrorOf>
                        </mirror>
                      </mirrors>
                    </settings>
                    """);

                PackageCacheProtectionMap approvedMap = PackageCacheProtectionMap.Build(
                    MavenRuleId, repo, approvedSettings, CancellationToken.None);
                Require(approvedMap.GetProtectionReason(redirected.Jar) is null,
                    "central mapped to an approved public URL must remain clean");
                Require(approvedMap.GetProtectionReason(redirected.Pom) is null,
                    "central mapped to an approved public URL must remain clean");
                Require(approvedMap.GetProtectionReason(company.Jar) is null,
                    "An unknown repo id explicitly mapped to an approved public URL must be trusted");
                Require(approvedMap.GetProtectionReason(company.Pom) is null,
                    "An unknown repo id explicitly mapped to an approved public URL must be trusted");
            }
            finally
            {
                TryDelete(tempRoot);
            }
        });

        await test("PackageCacheProtection-maven-whole-version-checksums-and-mixed-tracking", async () =>
        {
            string tempRoot = NewTempRoot("MavenMixed");
            string repo = Path.Combine(tempRoot, "repository");
            Directory.CreateDirectory(repo);
            CleanupService service = CreateService(tempRoot, out VolumeSnapshotCache cache);
            try
            {
                string versionDir = CreateMavenVersionDir(repo, "mixed-lib", "2.0.0");
                var payload = WriteMavenPayload(versionDir, "mixed-lib", "2.0.0");
                WriteMavenTracking(versionDir, ["mixed-lib-2.0.0.jar"], "central");
                File.AppendAllText(Path.Combine(versionDir, "_remote.repositories"), "mixed-lib-2.0.0.pom>=" + Environment.NewLine);

                // 同版本混合公开/本地追踪：本地安装构件使整版本（含校验和）受保护。
                string[] mixedFiles =
                [
                    payload.Jar, payload.Pom, payload.JarSha1, payload.PomSha1,
                    Path.Combine(versionDir, "_remote.repositories")
                ];

                // 另一版本：孤立校验和（缺少对应基础文件）同样使整版本受保护。
                string orphanDir = CreateMavenVersionDir(repo, "orphan-lib", "1.0.0");
                var orphanPayload = WriteMavenPayload(orphanDir, "orphan-lib", "1.0.0");
                WriteMavenTracking(orphanDir, ["orphan-lib-1.0.0.jar", "orphan-lib-1.0.0.pom"], "central");
                string orphanChecksum = Path.Combine(orphanDir, "orphan-lib-1.0.0-javadoc.jar.sha1");
                File.WriteAllText(orphanChecksum, new string('c', 40));
                string[] orphanFiles =
                [
                    orphanPayload.Jar, orphanPayload.Pom, orphanPayload.JarSha1, orphanPayload.PomSha1,
                    orphanChecksum, Path.Combine(orphanDir, "_remote.repositories")
                ];

                CleanupRuleScanResult result = await ScanSingleRuleAsync(service, CreateRule(MavenRuleId, repo));

                Require(result.MatchedCount == 0,
                    $"Mixed public/local and orphan-checksum versions must not expose clean files, got {result.MatchedCount}");
                Require(result.ProtectedPackageCount == mixedFiles.Length + orphanFiles.Length,
                    $"Whole versions must be protected, got {result.ProtectedPackageCount}");
                Require(result.IsAvailable, "A rule with only protected packages should still report availability for manual opt-in");

                foreach (string file in mixedFiles.Concat(orphanFiles))
                {
                    Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, file), $"Expected protected: {file}");
                }
            }
            finally
            {
                cache.Dispose();
                TryDelete(tempRoot);
            }
        });

        await test("PackageCacheProtection-maven-recent-untracked-artifact-protects-old-siblings", async () =>
        {
            string tempRoot = NewTempRoot("MavenUntracked");
            string repo = Path.Combine(tempRoot, "repository");
            Directory.CreateDirectory(repo);
            CleanupService service = CreateService(tempRoot, out VolumeSnapshotCache cache);
            try
            {
                string versionDir = CreateMavenVersionDir(repo, "sibling-lib", "1.0.0");
                var payload = WriteMavenPayload(versionDir, "sibling-lib", "1.0.0");
                WriteMavenTracking(versionDir, ["sibling-lib-1.0.0.jar", "sibling-lib-1.0.0.pom"], "central");

                DateTime oldUtc = DateTime.UtcNow.AddDays(-7);
                foreach (string file in Directory.GetFiles(versionDir)) File.SetLastWriteTimeUtc(file, oldUtc);

                // 新近加入一个未被 _remote.repositories 追踪的构件：旧兄弟文件也不得被单独清理。
                string recentExtra = Path.Combine(versionDir, "sibling-lib-1.0.0-debug.jar");
                File.WriteAllBytes(recentExtra, new byte[1777]);

                string[] files =
                [
                    payload.Jar, payload.Pom, payload.JarSha1, payload.PomSha1,
                    Path.Combine(versionDir, "_remote.repositories"), recentExtra
                ];

                CleanupRuleScanResult result = await ScanSingleRuleAsync(service, CreateRule(MavenRuleId, repo));

                Require(result.MatchedCount == 0,
                    $"A recently added untracked artifact must protect old siblings, got MatchedCount={result.MatchedCount}");
                Require(result.ProtectedPackageCount == files.Length,
                    $"Whole version including old siblings must be protected, got {result.ProtectedPackageCount}");
                Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, payload.Jar),
                    "Old tracked jar must be protected because a new untracked sibling exists");
                Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, recentExtra),
                    "New untracked artifact itself must be protected");
            }
            finally
            {
                cache.Dispose();
                TryDelete(tempRoot);
            }
        });

        await test("PackageCacheProtection-caution-contract-and-default-cleanup-keeps-protected", async () =>
        {
            string tempRoot = NewTempRoot("MavenDefault");
            string repo = Path.Combine(tempRoot, "repository");
            Directory.CreateDirectory(repo);
            CleanupService service = CreateService(tempRoot, out VolumeSnapshotCache cache);
            try
            {
                string cleanDir = CreateMavenVersionDir(repo, "clean-lib", "1.0.0");
                var cleanPayload = WriteMavenPayload(cleanDir, "clean-lib", "1.0.0");
                WriteMavenTracking(cleanDir, ["clean-lib-1.0.0.jar", "clean-lib-1.0.0.pom"], "central");

                string localDir = CreateMavenVersionDir(repo, "kept-lib", "2.0.0");
                var localPayload = WriteMavenPayload(localDir, "kept-lib", "2.0.0");
                WriteMavenTracking(localDir, ["kept-lib-2.0.0.jar", "kept-lib-2.0.0.pom"], repoId: null);

                CleanupRuleDefinition rule = CreateRule(MavenRuleId, repo);
                CleanupScanSnapshot snapshot = await service.ScanAsync([rule]);
                CleanupRuleScanResult result = snapshot.Rules[0];

                Require(result.MatchedCount == 5, $"Expected 5 clean files, got {result.MatchedCount}");
                Require(result.ProtectedPackageCount == 5, $"Expected 5 protected files, got {result.ProtectedPackageCount}");

                CleanupRuleScanResult merged = result.WithProtectedPackages();
                Require(merged.IncludesProtectedPackages, "WithProtectedPackages must mark the result as including protected packages");
                Require(merged.Rule.Tier == CleanupRecommendationTier.Caution,
                    $"Opt-in result must be downgraded to Caution, got {merged.Rule.Tier}");
                Require(merged.Rule.ForceSameVolumeQuarantineOnly,
                    "Opt-in result must force same-volume quarantine only");
                Require(merged.Rule.CautionReason is { RequiresPhraseConfirmation: true } reason
                    && reason.ConfirmationPhrase == CautionPhrase,
                    "Opt-in result must require the default confirmation phrase");
                Require(merged.MatchedCount == 10, $"Merged count should include both sets, got {merged.MatchedCount}");
                Require(ExpectsClean(merged, localPayload.Jar), "Merged expectations must include the protected jar for explicit cleanup");

                // 原扫描结果保持不可变：默认执行不得因存在保护项而升级或改变档位。
                Require(!result.IncludesProtectedPackages && result.Rule.Tier == CleanupRecommendationTier.OnDemand,
                    "Scan result must remain unchanged after building the opt-in result");

                CleanupExecutionResult exec = await service.ExecuteRuleCleanupAsync(snapshot, [rule.RuleId]);
                Require(exec.Items.Length == 1 && exec.Items[0].Status == CleanupItemExecutionStatus.Quarantined,
                    $"Expected a quarantined execution, got {exec.Items.FirstOrDefault()?.Status}: {exec.SummaryMessage}");
                Require(!File.Exists(cleanPayload.Jar), "Clean public jar should be quarantined by default cleanup");
                Require(File.Exists(localPayload.Jar), "Protected local jar must remain after default cleanup");
                Require(File.Exists(localPayload.Pom), "Protected local pom must remain after default cleanup");
                Require(service.QuarantineStore.ListAllInspections().Count >= 1, "Default cleanup should create a quarantine batch");
                Require(!result.IncludesProtectedPackages && result.Rule.Tier == CleanupRecommendationTier.OnDemand,
                    "Executing a default snapshot must not mutate its frozen scan result");
            }
            finally
            {
                cache.Dispose();
                TryDelete(tempRoot);
            }
        });

        await test("PackageCacheProtection-optin-phrase-volume-guards-and-quarantine", async () =>
        {
            string tempRoot = NewTempRoot("MavenOptIn");
            string repo = Path.Combine(tempRoot, "repository");
            Directory.CreateDirectory(repo);
            CleanupService service = CreateService(tempRoot, out VolumeSnapshotCache cache);
            try
            {
                string localDir = CreateMavenVersionDir(repo, "optin-lib", "1.0.0");
                var payload = WriteMavenPayload(localDir, "optin-lib", "1.0.0");
                WriteMavenTracking(localDir, ["optin-lib-1.0.0.jar", "optin-lib-1.0.0.pom"], repoId: null);

                CleanupRuleDefinition rule = CreateRule(MavenRuleId, repo);
                CleanupScanSnapshot snapshot = await service.ScanAsync([rule]);
                CleanupRuleScanResult result = snapshot.Rules[0];
                Require(result.ProtectedPackageCount == 5, $"Expected 5 protected files, got {result.ProtectedPackageCount}");

                InvalidOperationException? noPhrase = await CaptureInvalidOperationAsync(() =>
                    service.ExecuteRuleCleanupAsync(snapshot, [rule.RuleId], includeProtectedPackageRuleIds: [rule.RuleId]));
                Require(noPhrase is not null, "Opt-in without a confirmation phrase must be rejected");

                InvalidOperationException? wrongPhrase = await CaptureInvalidOperationAsync(() =>
                    service.ExecuteRuleCleanupAsync(snapshot, [rule.RuleId], cautionConfirmationPhrase: "确认",
                        includeProtectedPackageRuleIds: [rule.RuleId]));
                Require(wrongPhrase is not null, "Opt-in with a wrong confirmation phrase must be rejected");

                InvalidOperationException? recycle = await CaptureInvalidOperationAsync(() =>
                    service.ExecuteRuleCleanupAsync(snapshot, [rule.RuleId], CleanupFileAction.RecycleBin, CautionPhrase,
                        includeProtectedPackageRuleIds: [rule.RuleId]));
                Require(recycle is not null, "Opt-in protected packages must reject RecycleBin");

                InvalidOperationException? directDelete = await CaptureInvalidOperationAsync(() =>
                    service.ExecuteRuleCleanupAsync(snapshot, [rule.RuleId], CleanupFileAction.DirectPermanentDelete, CautionPhrase,
                        includeProtectedPackageRuleIds: [rule.RuleId]));
                Require(directDelete is not null, "Opt-in protected packages must reject DirectPermanentDelete");

                InvalidOperationException? foreignRule = await CaptureInvalidOperationAsync(() =>
                    service.ExecuteRuleCleanupAsync(snapshot, [rule.RuleId], includeProtectedPackageRuleIds: [NpmRuleId]));
                Require(foreignRule is not null, "Opt-in ids must belong to the selected scan rules");

                CleanupScanSnapshot preIncluded = snapshot with { Rules = [result.WithProtectedPackages()] };
                InvalidOperationException? missingConsent = await CaptureInvalidOperationAsync(() =>
                    service.ExecuteRuleCleanupAsync(preIncluded, [rule.RuleId], cautionConfirmationPhrase: CautionPhrase));
                Require(missingConsent is not null, "A scan result carrying included packages must require explicit service consent");

                CleanupExecutionResult exec = await service.ExecuteRuleCleanupAsync(
                    snapshot, [rule.RuleId], CleanupFileAction.QuarantineSameVolume, CautionPhrase,
                    includeProtectedPackageRuleIds: [rule.RuleId]);
                Require(exec.Items.Length == 1 && exec.Items[0].Status == CleanupItemExecutionStatus.Quarantined,
                    $"Expected explicit opt-in quarantine, got {exec.Items.FirstOrDefault()?.Status}: {exec.SummaryMessage}");
                Require(!File.Exists(payload.Jar) && !File.Exists(payload.Pom),
                    "Explicit opt-in same-volume quarantine should move protected files");
                Require(service.QuarantineStore.ListAllInspections().Count >= 1,
                    "Explicit opt-in should create a quarantine batch");
            }
            finally
            {
                cache.Dispose();
                TryDelete(tempRoot);
            }
        });

        await test("PackageCacheProtection-cookies-stay-hard-excluded-even-optin", async () =>
        {
            string tempRoot = NewTempRoot("Cookies");
            string repo = Path.Combine(tempRoot, "repository");
            Directory.CreateDirectory(repo);
            CleanupService service = CreateService(tempRoot, out VolumeSnapshotCache cache);
            try
            {
                string localDir = CreateMavenVersionDir(repo, "cookie-lib", "1.0.0");
                var payload = WriteMavenPayload(localDir, "cookie-lib", "1.0.0");
                WriteMavenTracking(localDir, ["cookie-lib-1.0.0.jar", "cookie-lib-1.0.0.pom"], repoId: null);

                string cookies = Path.Combine(repo, "Cookies");
                File.WriteAllText(cookies, "session-token-must-never-be-quarantined");

                CleanupRuleDefinition rule = CreateRule(MavenRuleId, repo);
                CleanupScanSnapshot snapshot = await service.ScanAsync([rule]);
                CleanupRuleScanResult result = snapshot.Rules[0];

                Require(result.ExcludedProtectedCount >= 1, "Cookies file must be permanently excluded by the scanner");
                Require(!ContainsPreviewPath(result.PreviewItems, cookies),
                    "Cookies must never enter the clean preview");
                Require(!ContainsPreviewPath(result.ProtectedPackagePreviewItems, cookies),
                    "Cookies must never enter the opt-in protected preview either");

                CleanupExecutionResult exec = await service.ExecuteRuleCleanupAsync(
                    snapshot, [rule.RuleId], CleanupFileAction.QuarantineSameVolume, CautionPhrase,
                    includeProtectedPackageRuleIds: [rule.RuleId]);

                Require(exec.Items[0].Status == CleanupItemExecutionStatus.Quarantined,
                    $"Protected package opt-in should still be quarantined, got {exec.Items[0].Status}");
                Require(File.Exists(cookies), "Cookies file must remain even when protected packages are explicitly included");
                Require(!File.Exists(payload.Jar), "Protected package files should still be quarantined when opted in");
            }
            finally
            {
                cache.Dispose();
                TryDelete(tempRoot);
            }
        });

        await test("PackageCacheProtection-scan-public-then-metadata-mutation-retains-even-optin", async () =>
        {
            string tempRoot = NewTempRoot("MavenMutate");
            string repo = Path.Combine(tempRoot, "repository");
            Directory.CreateDirectory(repo);
            CleanupService service = CreateService(tempRoot, out VolumeSnapshotCache cache);
            try
            {
                string becomesPrivateDir = CreateMavenVersionDir(repo, "becomes-private", "1.0.0");
                var becomesPrivate = WriteMavenPayload(becomesPrivateDir, "becomes-private", "1.0.0");
                WriteMavenTracking(becomesPrivateDir, ["becomes-private-1.0.0.jar", "becomes-private-1.0.0.pom"], "central");

                string localDir = CreateMavenVersionDir(repo, "frozen-local", "1.0.0");
                var localPayload = WriteMavenPayload(localDir, "frozen-local", "1.0.0");
                WriteMavenTracking(localDir, ["frozen-local-1.0.0.jar", "frozen-local-1.0.0.pom"], repoId: null);

                CleanupRuleDefinition rule = CreateRule(MavenRuleId, repo);
                CleanupScanSnapshot snapshot = await service.ScanAsync([rule]);
                CleanupRuleScanResult result = snapshot.Rules[0];
                Require(ContainsPreviewPath(result.PreviewItems, becomesPrivate.Jar),
                    "Version must be clean at scan time to exercise the post-scan mutation case");
                Require(result.ProtectedPackageCount == 5, "The local version must provide a frozen protected opt-in target");

                // 扫描后来源改为未知企业源：即使本次显式包含保护项，也只能清理扫描时冻结的保护清单。
                WriteMavenTracking(becomesPrivateDir, ["becomes-private-1.0.0.jar", "becomes-private-1.0.0.pom"], "private-test-repo-7f3a9c1e");

                CleanupExecutionResult exec = await service.ExecuteRuleCleanupAsync(
                    snapshot, [rule.RuleId], CleanupFileAction.QuarantineSameVolume, CautionPhrase,
                    includeProtectedPackageRuleIds: [rule.RuleId]);

                Require(exec.Items.Length == 1 && exec.Items[0].Status == CleanupItemExecutionStatus.Quarantined,
                    $"Expected the frozen protected version to be quarantined, got {exec.Items.FirstOrDefault()?.Status}");
                Require(File.Exists(becomesPrivate.Jar) && File.Exists(becomesPrivate.Pom),
                    "Files that became private after the scan must be retained even when the rule is opted in");
                Require(!File.Exists(localPayload.Jar) && !File.Exists(localPayload.Pom),
                    "Only the frozen protected expectations may be quarantined by opt-in");
            }
            finally
            {
                cache.Dispose();
                TryDelete(tempRoot);
            }
        });

        await test("PackageCacheProtection-npm-public-index-integrity-and-content-path", async () =>
        {
            string tempRoot = NewTempRoot("NpmPublic");
            string cacheRoot = Path.Combine(tempRoot, "npm-cache", "_cacache");
            Directory.CreateDirectory(cacheRoot);
            CleanupService service = CreateService(tempRoot, out VolumeSnapshotCache cache);
            try
            {
                byte[] tarball = Encoding.UTF8.GetBytes("npm-public-demo-tarball-payload");
                var content = WriteNpmContent(cacheRoot, tarball);
                string key = "make-fetch-happen:request-cache:https://registry.npmjs.org/demo/-/demo-1.0.0.tgz";
                string bucketPath = WriteNpmIndexEntry(cacheRoot, key, content.Integrity, time: 1000, size: tarball.Length);

                CleanupRuleScanResult result = await ScanSingleRuleAsync(service, CreateRule(NpmRuleId, cacheRoot));
                Require(result.MatchedCount == 2,
                    $"Public index bucket and content must be clean, got MatchedCount={result.MatchedCount}");
                Require(result.ProtectedPackageCount == 0,
                    $"Public npm content must not be protected, got {result.ProtectedPackageCount}");
                Require(ContainsPreviewPath(result.PreviewItems, content.Path), "Public content file should be clean");
                Require(ContainsPreviewPath(result.PreviewItems, bucketPath), "Public index bucket should be clean");
                Require(result.TotalBytes == tarball.Length + new FileInfo(bucketPath).Length,
                    "Clean bytes must cover the content file and its index bucket");
            }
            finally
            {
                cache.Dispose();
                TryDelete(tempRoot);
            }
        });

        await test("PackageCacheProtection-npm-private-shared-and-same-name-different-identity", async () =>
        {
            string tempRoot = NewTempRoot("NpmIdentity");
            string cacheRoot = Path.Combine(tempRoot, "npm-cache", "_cacache");
            Directory.CreateDirectory(cacheRoot);
            CleanupService service = CreateService(tempRoot, out VolumeSnapshotCache cache);
            try
            {
                byte[] publicBytes = Encoding.UTF8.GetBytes("public-demo-1.0.0-tarball");
                byte[] privateBytes = Encoding.UTF8.GetBytes("private-demo-1.0.0-tarball-different");
                byte[] sharedBytes = Encoding.UTF8.GetBytes("shared-tarball-used-by-public-and-private");

                var publicContent = WriteNpmContent(cacheRoot, publicBytes);
                var privateContent = WriteNpmContent(cacheRoot, privateBytes);
                var sharedContent = WriteNpmContent(cacheRoot, sharedBytes);

                string publicKey = "make-fetch-happen:request-cache:https://registry.npmjs.org/demo/-/demo-1.0.0.tgz";
                string privateKey = "make-fetch-happen:request-cache:https://nexus.company.local/repository/npm-private/demo/-/demo-1.0.0.tgz";
                string sharedPublicKey = "make-fetch-happen:request-cache:https://registry.npmjs.org/shared/-/shared-1.0.0.tgz";
                string sharedPrivateKey = "make-fetch-happen:request-cache:https://nexus.company.local/repository/npm-private/shared/-/shared-1.0.0.tgz";

                string publicBucket = WriteNpmIndexEntry(cacheRoot, publicKey, publicContent.Integrity, 1000, publicBytes.Length);
                string privateBucket = WriteNpmIndexEntry(cacheRoot, privateKey, privateContent.Integrity, 1000, privateBytes.Length);
                string sharedPublicBucket = WriteNpmIndexEntry(cacheRoot, sharedPublicKey, sharedContent.Integrity, 1000, sharedBytes.Length);
                string sharedPrivateBucket = WriteNpmIndexEntry(cacheRoot, sharedPrivateKey, sharedContent.Integrity, 1000, sharedBytes.Length);

                CleanupRuleScanResult result = await ScanSingleRuleAsync(service, CreateRule(NpmRuleId, cacheRoot));

                // 同包名同版本、不同摘要：公开副本可清理，私服副本受保护。
                Require(ContainsPreviewPath(result.PreviewItems, publicContent.Path), "Public same-name content must be clean");
                Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, privateContent.Path),
                    "Private same-name-same-version content must be protected");
                Require(!ContainsPreviewPath(result.PreviewItems, privateContent.Path),
                    "Private content must not leak into the clean preview");

                // 同一内容摘要被公开与私服记录共享：公开记录已证明该摘要可下载，内容可清理；私服索引元数据仍保护。
                Require(ContainsPreviewPath(result.PreviewItems, sharedContent.Path),
                    "Content digest proven public by an approved record must be clean despite a private reference");
                Require(!ContainsPreviewPath(result.ProtectedPackagePreviewItems, sharedContent.Path),
                    "Public-equivalent content must not be protected only because a private record shares the digest");
                Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, privateBucket), "Private index bucket must be protected");
                Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, sharedPrivateBucket), "Shared private index bucket must be protected");
                Require(ContainsPreviewPath(result.PreviewItems, publicBucket), "Public index bucket must remain clean");
                Require(ContainsPreviewPath(result.PreviewItems, sharedPublicBucket), "Shared public index bucket must remain clean");

                Require(result.MatchedCount == 4,
                    $"Expected both public buckets and both public-equivalent contents clean, got {result.MatchedCount}");
                Require(result.ProtectedPackageCount == 3,
                    $"Expected private buckets plus private-only content protected, got {result.ProtectedPackageCount}");
            }
            finally
            {
                cache.Dispose();
                TryDelete(tempRoot);
            }
        });

        await test("PackageCacheProtection-npm-tombstone-and-latest-live-record", async () =>
        {
            string tempRoot = NewTempRoot("NpmTombstone");
            string cacheRoot = Path.Combine(tempRoot, "npm-cache", "_cacache");
            Directory.CreateDirectory(cacheRoot);
            CleanupService service = CreateService(tempRoot, out VolumeSnapshotCache cache);
            try
            {
                byte[] tombstonedBytes = Encoding.UTF8.GetBytes("tombstoned-content");
                byte[] staleBytes = Encoding.UTF8.GetBytes("stale-live-content");
                byte[] latestBytes = Encoding.UTF8.GetBytes("latest-live-content");
                var tombstoned = WriteNpmContent(cacheRoot, tombstonedBytes);
                var stale = WriteNpmContent(cacheRoot, staleBytes);
                var latest = WriteNpmContent(cacheRoot, latestBytes);

                string tombstoneKey = "make-fetch-happen:request-cache:https://registry.npmjs.org/tomb/-/tomb-1.0.0.tgz";
                string tombstoneBucket = WriteNpmIndexEntry(cacheRoot, tombstoneKey, tombstoned.Integrity, 1000, tombstonedBytes.Length);
                WriteNpmIndexEntry(cacheRoot, tombstoneKey, integrity: null, time: 2000, size: 0);

                string latestKey = "make-fetch-happen:request-cache:https://registry.npmjs.org/latest/-/latest-1.0.0.tgz";
                string latestBucket = WriteNpmIndexEntry(cacheRoot, latestKey, stale.Integrity, 1000, staleBytes.Length);
                WriteNpmIndexEntry(cacheRoot, latestKey, latest.Integrity, 2000, latestBytes.Length);

                CleanupRuleScanResult result = await ScanSingleRuleAsync(service, CreateRule(NpmRuleId, cacheRoot));

                // 桶内仅有墓碑时为干净桶文件；墓碑前的内容不再有公开证明，必须保护。
                Require(ContainsPreviewPath(result.PreviewItems, tombstoneBucket),
                    "A bucket whose latest record is a tombstone should itself be clean");
                Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, tombstoned.Path),
                    "Content superseded by a tombstone must be treated as unproven and protected");

                // 同 key 后写入的 live 记录获胜：最新摘要可清理，旧摘要失去公开证明而受保护。
                Require(ContainsPreviewPath(result.PreviewItems, latestBucket), "Bucket with public live records should be clean");
                Require(ContainsPreviewPath(result.PreviewItems, latest.Path), "Latest live public content should be clean");
                Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, stale.Path),
                    "Older superseded live content should be protected");

                Require(result.MatchedCount == 3,
                    $"Expected two clean buckets + latest content, got {result.MatchedCount}");
                Require(result.ProtectedPackageCount == 2,
                    $"Expected tombstoned and stale contents protected, got {result.ProtectedPackageCount}");
            }
            finally
            {
                cache.Dispose();
                TryDelete(tempRoot);
            }
        });

        await test("PackageCacheProtection-npm-corrupt-and-missing-integrity-fail-closed", async () =>
        {
            string tempRoot = NewTempRoot("NpmCorrupt");
            string cacheRoot = Path.Combine(tempRoot, "npm-cache", "_cacache");
            Directory.CreateDirectory(cacheRoot);
            CleanupService service = CreateService(tempRoot, out VolumeSnapshotCache cache);
            try
            {
                byte[] validBytes = Encoding.UTF8.GetBytes("valid-public-content");
                byte[] unresolvedBytes = Encoding.UTF8.GetBytes("content-with-missing-integrity");
                var validContent = WriteNpmContent(cacheRoot, validBytes);
                var unresolvedContent = WriteNpmContent(cacheRoot, unresolvedBytes);

                string validKey = "make-fetch-happen:request-cache:https://registry.npmjs.org/valid/-/valid-1.0.0.tgz";
                string validBucket = WriteNpmIndexEntry(cacheRoot, validKey, validContent.Integrity, 1000, validBytes.Length);

                string corruptKey = "make-fetch-happen:request-cache:https://registry.npmjs.org/corrupt/-/corrupt-1.0.0.tgz";
                string corruptBucket = AppendNpmIndexRawLine(cacheRoot, corruptKey, "{this-is-not-json");

                string missingKey = "make-fetch-happen:request-cache:https://registry.npmjs.org/missing/-/missing-1.0.0.tgz";
                string missingBucket = AppendNpmIndexRawLine(cacheRoot, missingKey,
                    $"{{\"key\":{JsonSerializer.Serialize(missingKey)},\"time\":1000,\"size\":{unresolvedBytes.Length}}}");

                CleanupRuleScanResult result = await ScanSingleRuleAsync(service, CreateRule(NpmRuleId, cacheRoot));

                Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, corruptBucket),
                    "A corrupt index bucket must be protected");
                Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, missingBucket),
                    "An index record missing the integrity property must be protected");
                Require(ContainsPreviewPath(result.PreviewItems, validBucket),
                    "A valid bucket must stay clean even when a sibling bucket is corrupt");
                Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, validContent.Path),
                    "Any corrupt index record must fail closed for content-v2 payloads");
                Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, unresolvedContent.Path),
                    "Unresolvable content must be protected");

                Require(result.MatchedCount == 1, $"Only the valid bucket should be clean, got {result.MatchedCount}");
                Require(result.ProtectedPackageCount == 4,
                    $"Expected two protected buckets and two protected contents, got {result.ProtectedPackageCount}");
            }
            finally
            {
                cache.Dispose();
                TryDelete(tempRoot);
            }
        });

        await test("PackageCacheProtection-npm-recent-private-same-coordinate-different-digest", async () =>
        {
            string tempRoot = NewTempRoot("NpmRecentPrivate");
            string cacheRoot = Path.Combine(tempRoot, "npm-cache", "_cacache");
            Directory.CreateDirectory(cacheRoot);
            CleanupService service = CreateService(tempRoot, out VolumeSnapshotCache cache);
            try
            {
                byte[] publicBytes = Encoding.UTF8.GetBytes("recent-demo-public-tarball");
                byte[] privateBytes = Encoding.UTF8.GetBytes("recent-demo-private-tarball-different-digest");
                var publicContent = WriteNpmContent(cacheRoot, publicBytes);
                var privateContent = WriteNpmContent(cacheRoot, privateBytes);
                Require(!string.Equals(publicContent.Path, privateContent.Path, StringComparison.OrdinalIgnoreCase),
                    "Fixture must use different content digests for the public and private records");

                // 同包名同版本：公开记录较旧，私服记录较新且摘要不同；必须读取最新私服记录并保护其独立内容。
                string publicKey = "make-fetch-happen:request-cache:https://registry.npmjs.org/recent-demo/-/recent-demo-1.0.0.tgz";
                string privateKey = "make-fetch-happen:request-cache:https://nexus.company.local/repository/npm-private/recent-demo/-/recent-demo-1.0.0.tgz";
                string publicBucket = WriteNpmIndexEntry(cacheRoot, publicKey, publicContent.Integrity, 1000, publicBytes.Length);
                string privateBucket = WriteNpmIndexEntry(cacheRoot, privateKey, privateContent.Integrity, 2_000_000_000_000, privateBytes.Length);

                CleanupRuleScanResult result = await ScanSingleRuleAsync(service, CreateRule(NpmRuleId, cacheRoot));

                Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, privateBucket),
                    "A recent private index record must protect its bucket");
                Require(ContainsPreviewPath(result.ProtectedPackagePreviewItems, privateContent.Path),
                    "The digest referenced only by the recent private record must be protected");
                Require(ContainsPreviewPath(result.PreviewItems, publicBucket),
                    "The public index bucket with the same package coordinate may remain clean");
                Require(ContainsPreviewPath(result.PreviewItems, publicContent.Path),
                    "The distinct public digest must remain clean despite the private same-name record");
                Require(result.MatchedCount == 2, $"Expected public bucket + public content clean, got {result.MatchedCount}");
                Require(result.ProtectedPackageCount == 2,
                    $"Expected private bucket + private-only content protected, got {result.ProtectedPackageCount}");
            }
            finally
            {
                cache.Dispose();
                TryDelete(tempRoot);
            }
        });

        // UI 层只读展示用例由独立文件维护，统一挂在本组末尾执行。
        await PackageCacheProtectionUiCases.RunAsync(test);
    }

    private static CleanupRuleDefinition CreateRule(string ruleId, string root) => new(
        RuleId: ruleId,
        Version: BuiltInCleanupRules.CurrentRuleVersion,
        DisplayName: ruleId == MavenRuleId ? "Maven 缓存测试" : "npm 缓存测试",
        ShortDescription: "隔离测试规则",
        Category: CleanupCategory.SoftwareAndDeveloperCache,
        Tier: CleanupRecommendationTier.OnDemand,
        Channel: CleanupExecutionChannel.FileQuarantine,
        OfficialApiKind: CleanupOfficialApiKind.None,
        TargetSpecs:
        [
            new CleanupPathRuleSpec(
                CleanupKnownRootKind.CustomTestRoot,
                string.Empty,
                ["*"],
                Recursive: true,
                CustomRootOverride: root)
        ],
        RequiredStoppedProcesses: [],
        MinAgeHours: 0,
        CostAndReclaimNote: "公开来源可重新下载",
        ChannelBadgeText: "同卷隔离可恢复",
        IsRebuildable: true);

    private static CleanupService CreateService(string tempRoot, out VolumeSnapshotCache cache)
    {
        Directory.CreateDirectory(tempRoot);
        cache = new VolumeSnapshotCache(new VolumeSnapshotCacheOptions { EvictionSweepInterval = TimeSpan.Zero });
        var store = new QuarantineStore(customQuarantineRootOverride: Path.Combine(tempRoot, ".MoveFolderQuarantine"));
        return new CleanupService(quarantineStore: store, snapshotCache: cache);
    }

    private static async Task<CleanupRuleScanResult> ScanSingleRuleAsync(CleanupService service, CleanupRuleDefinition rule)
    {
        CleanupScanSnapshot snapshot = await service.ScanAsync([rule]);
        Require(snapshot.Rules.Length == 1, $"Expected exactly one scanned rule, got {snapshot.Rules.Length}");
        return snapshot.Rules[0];
    }

    private static async Task<InvalidOperationException?> CaptureInvalidOperationAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (InvalidOperationException ex)
        {
            return ex;
        }
    }

    private static string NewTempRoot(string label) =>
        Path.Combine(Path.GetTempPath(), $"MoveFolder_PkgProt_{label}_{Guid.NewGuid():N}");

    private static void TryDelete(string root)
    {
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
        catch
        {
        }
    }

    private static string Normalize(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);

    private static bool ContainsPreviewPath(IEnumerable<CleanupPreviewItem> items, string fullPath)
    {
        string expected = Normalize(fullPath);
        return items.Any(i => string.Equals(Normalize(i.FullPath), expected, StringComparison.OrdinalIgnoreCase));
    }

    private static bool ExpectsClean(CleanupRuleScanResult result, string fullPath) =>
        result.VerificationExpectations.SelectMany(e => e.ExpectedFiles)
            .Any(f => string.Equals(Normalize(f.FullPath), Normalize(fullPath), StringComparison.OrdinalIgnoreCase));

    private static bool ExpectsProtected(CleanupRuleScanResult result, string fullPath) =>
        result.ProtectedPackageExpectations.SelectMany(e => e.ExpectedFiles)
            .Any(f => string.Equals(Normalize(f.FullPath), Normalize(fullPath), StringComparison.OrdinalIgnoreCase));

    private static string CreateMavenVersionDir(string repoRoot, string artifact, string version)
    {
        string dir = Path.Combine(repoRoot, "com", "example", artifact, version);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static (string Jar, string Pom, string JarSha1, string PomSha1) WriteMavenPayload(
        string versionDir, string artifact, string version)
    {
        string jar = Path.Combine(versionDir, $"{artifact}-{version}.jar");
        string pom = Path.Combine(versionDir, $"{artifact}-{version}.pom");
        string jarSha1 = jar + ".sha1";
        string pomSha1 = pom + ".sha1";

        File.WriteAllBytes(jar, new byte[4096]);
        File.WriteAllBytes(pom, new byte[2048]);
        File.WriteAllText(jarSha1, new string('a', 40));
        File.WriteAllText(pomSha1, new string('b', 40));
        return (jar, pom, jarSha1, pomSha1);
    }

    private static void WriteMavenTracking(string versionDir, string[] trackedFileNames, string? repoId)
    {
        string[] lines = trackedFileNames
            .Select(name => repoId is null ? $"{name}>=" : $"{name}>{repoId}=")
            .ToArray();
        File.WriteAllLines(Path.Combine(versionDir, "_remote.repositories"), lines);
    }

    private static string NpmBucketPath(string cacheRoot, string key)
    {
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(cacheRoot, "index-v5", hash[..2], hash[2..4], hash[4..]);
    }

    private static string WriteNpmIndexEntry(string cacheRoot, string key, string? integrity, long time, int size)
    {
        string json = integrity is null
            ? $"{{\"key\":{JsonSerializer.Serialize(key)},\"integrity\":null,\"time\":{time},\"size\":{size}}}"
            : $"{{\"key\":{JsonSerializer.Serialize(key)},\"integrity\":{JsonSerializer.Serialize(integrity)},\"time\":{time},\"size\":{size}}}";
        return AppendNpmIndexRawLine(cacheRoot, key, json);
    }

    private static string AppendNpmIndexRawLine(string cacheRoot, string key, string json)
    {
        string sha1 = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(json)));
        string bucketPath = NpmBucketPath(cacheRoot, key);
        Directory.CreateDirectory(Path.GetDirectoryName(bucketPath)!);
        File.AppendAllText(bucketPath, $"{sha1}\t{json}\n");
        return bucketPath;
    }

    private static (string Path, string Integrity) WriteNpmContent(string cacheRoot, byte[] bytes)
    {
        byte[] digest = SHA512.HashData(bytes);
        string hex = Convert.ToHexStringLower(digest);
        string contentPath = Path.Combine(cacheRoot, "content-v2", "sha512", hex[..2], hex[2..4], hex[4..]);
        Directory.CreateDirectory(Path.GetDirectoryName(contentPath)!);
        File.WriteAllBytes(contentPath, bytes);
        return (contentPath, $"sha512-{Convert.ToBase64String(digest)}");
    }
}

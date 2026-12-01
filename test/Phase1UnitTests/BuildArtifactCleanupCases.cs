using System.IO;
using MigrationCore.Models.Cleanup;
using MigrationCore.Services;
using MigrationCore.Services.Cleanup;
using MigrationCore.Services.Safety;
using MoveWithSymlinkWPF.ViewModels;

internal static class BuildArtifactCleanupCases
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task RunAsync(Func<string, Func<Task>, Task> test)
    {
        await test("BuildArtifact-rules-registered-with-safety-invariants", () =>
        {
            CleanupRuleDefinition[] artifactRules = BuiltInCleanupRules.All
                .Where(r => r.IsBuildArtifactRule)
                .ToArray();

            Require(artifactRules.Length == 13, $"Expected 13 build artifact rules, got {artifactRules.Length}");

            foreach (CleanupRuleDefinition rule in artifactRules)
            {
                Require(rule.Category == CleanupCategory.SoftwareAndDeveloperCache,
                    $"Rule {rule.RuleId} must be in SoftwareAndDeveloperCache");
                Require(rule.GroupId == BuiltInCleanupRules.GroupDevBuildArtifactsId,
                    $"Rule {rule.RuleId} must be in group {BuiltInCleanupRules.GroupDevBuildArtifactsId}");
                Require(rule.Tier == CleanupRecommendationTier.OnDemand,
                    $"Rule {rule.RuleId} must be OnDemand");
                Require(rule.Channel == CleanupExecutionChannel.FileQuarantine,
                    $"Rule {rule.RuleId} must use FileQuarantine");
                Require(!rule.SupportsDirectPermanentDelete,
                    $"Rule {rule.RuleId} must NOT allow DirectPermanentDelete");
                Require(BuildArtifactCatalog.MatchersByRuleId.ContainsKey(rule.RuleId),
                    $"Rule {rule.RuleId} must exist in BuildArtifactCatalog");
            }

            return Task.CompletedTask;
        });

        await test("BuildArtifact-multi-language-anchor-discovery-and-false-positive-rejection", async () =>
        {
            string tempRoot = CreateTempTestDir("ba-disc");
            try
            {
                string ws = Path.Combine(tempRoot, "workspace");
                string excludedWs = Path.Combine(ws, "ignored-project");
                DateTime oldUtc = DateTime.UtcNow.AddDays(-45);

                // 1. Java Maven
                CreateProjectWithArtifact(Path.Combine(ws, "java-maven-app"), "pom.xml", "target", oldUtc);
                // 2. Java Gradle
                CreateProjectWithArtifact(Path.Combine(ws, "java-gradle-app"), "build.gradle.kts", "build", oldUtc);
                CreateArtifactFile(Path.Combine(ws, "java-gradle-app", ".gradle"), "cache.bin", 1024, oldUtc);
                // 3. Node + Frontend (with nested node_modules that must NOT be double counted)
                string nodeProj = Path.Combine(ws, "web-app");
                CreateProjectWithArtifact(nodeProj, "package.json", "node_modules", oldUtc);
                CreateArtifactFile(Path.Combine(nodeProj, "node_modules", "nested-pkg"), "package.json", 64, oldUtc);
                CreateArtifactFile(Path.Combine(nodeProj, "node_modules", "nested-pkg", "node_modules"), "inner.js", 512, oldUtc);
                CreateArtifactFile(Path.Combine(nodeProj, ".next"), "chunk.js", 2048, oldUtc);
                CreateArtifactFile(Path.Combine(nodeProj, "dist"), "bundle.js", 2048, oldUtc);
                // 4. Rust
                CreateProjectWithArtifact(Path.Combine(ws, "rust-cli"), "Cargo.toml", "target", oldUtc);
                // 5. .NET
                string dotnetProj = Path.Combine(ws, "dotnet-lib");
                CreateProjectWithArtifact(dotnetProj, "Demo.csproj", "bin", oldUtc);
                CreateArtifactFile(Path.Combine(dotnetProj, "obj"), "demo.cache", 1024, oldUtc);
                // 6. Python cache + valid .venv + invalid venv (no pyvenv.cfg)
                string pyProj = Path.Combine(ws, "py-service");
                CreateProjectWithArtifact(pyProj, "pyproject.toml", "__pycache__", oldUtc);
                CreateArtifactFile(Path.Combine(pyProj, ".venv"), "pyvenv.cfg", 128, oldUtc);
                CreateArtifactFile(Path.Combine(pyProj, "venv"), "not-a-venv.txt", 128, oldUtc);
                // 7. CMake valid (build with CMakeCache.txt + cmake-build-debug) + invalid (build without CMakeCache.txt)
                string cmakeValid = Path.Combine(ws, "cpp-valid");
                CreateProjectWithArtifact(cmakeValid, "CMakeLists.txt", "cmake-build-debug", oldUtc);
                CreateArtifactFile(Path.Combine(cmakeValid, "build"), "CMakeCache.txt", 256, oldUtc);
                string cmakeInvalid = Path.Combine(ws, "cpp-source-build-dir");
                CreateProjectWithArtifact(cmakeInvalid, "CMakeLists.txt", "build", oldUtc);
                // 8. Flutter / Dart
                CreateProjectWithArtifact(Path.Combine(ws, "flutter-app"), "pubspec.yaml", ".dart_tool", oldUtc);
                // 9. PHP valid (with composer.lock) + invalid (no composer.lock)
                string phpValid = Path.Combine(ws, "php-valid");
                CreateProjectWithArtifact(phpValid, "composer.json", "vendor", oldUtc);
                WriteFileWithTimestamp(Path.Combine(phpValid, "composer.lock"), "{}", oldUtc);
                CreateProjectWithArtifact(Path.Combine(ws, "php-nolock"), "composer.json", "vendor", oldUtc);
                // 10. Unity & Unreal
                string unityProj = Path.Combine(ws, "unity-game");
                Directory.CreateDirectory(Path.Combine(unityProj, "Assets"));
                Directory.CreateDirectory(Path.Combine(unityProj, "ProjectSettings"));
                CreateArtifactFile(Path.Combine(unityProj, "Library"), "asset.cache", 4096, oldUtc);
                SetDirTimes(unityProj, oldUtc);
                CreateProjectWithArtifact(Path.Combine(ws, "unreal-game"), "MyGame.uproject", "Intermediate", oldUtc);
                // 11. Other languages: Zig / Elixir / Scala
                CreateProjectWithArtifact(Path.Combine(ws, "zig-tool"), "build.zig", "zig-out", oldUtc);
                CreateProjectWithArtifact(Path.Combine(ws, "elixir-app"), "mix.exs", "_build", oldUtc);
                CreateProjectWithArtifact(Path.Combine(ws, "scala-app"), "build.sbt", "target", oldUtc);

                // 12. False positives: no anchor files -> MUST ALL BE REJECTED
                string fakeDir = Path.Combine(ws, "not-a-project");
                CreateArtifactFile(Path.Combine(fakeDir, "target"), "a.bin", 1024, oldUtc);
                CreateArtifactFile(Path.Combine(fakeDir, "build"), "b.bin", 1024, oldUtc);
                CreateArtifactFile(Path.Combine(fakeDir, "bin"), "c.bin", 1024, oldUtc);
                CreateArtifactFile(Path.Combine(fakeDir, "node_modules"), "d.bin", 1024, oldUtc);

                // 13. Artifact directory containing .git -> MUST BE REJECTED
                string gitInsideArtifact = Path.Combine(ws, "weird-maven");
                CreateProjectWithArtifact(gitInsideArtifact, "pom.xml", "target", oldUtc);
                Directory.CreateDirectory(Path.Combine(gitInsideArtifact, "target", ".git"));

                // 14. Excluded workspace -> MUST BE REJECTED
                CreateProjectWithArtifact(excludedWs, "pom.xml", "target", oldUtc);

                // 15. Package caches / global stores / runtime installs -> MUST ALL BE REJECTED
                string bunCacheEntry = Path.Combine(ws, "node_cache", "@protobufjs", "aspromise@1.1.2@@192.168.3.204@@@1");
                CreateProjectWithArtifact(bunCacheEntry, "package.json", "dist", oldUtc);
                CreateProjectWithArtifact(Path.Combine(ws, "node_global", "some-cli"), "package.json", "node_modules", oldUtc);
                string fakeNodeRuntime = Path.Combine(ws, "custom-node-rt");
                CreateProjectWithArtifact(fakeNodeRuntime, "package.json", "dist", oldUtc);
                WriteFileWithTimestamp(Path.Combine(fakeNodeRuntime, "node.exe"), "MZ", oldUtc);

                CleanupService svc = CreateHermeticCleanupService(
                    tempRoot,
                    new BuildArtifactScanSettings
                    {
                        CustomWorkspaceRoots = [ws],
                        ExcludedWorkspaceRoots = [excludedWs],
                        ActiveProjectProtectionDays = 7,
                        EnableSmartDiscovery = false
                    });

                CleanupRuleDefinition[] artifactRules = BuiltInCleanupRules.All.Where(r => r.IsBuildArtifactRule).ToArray();
                CleanupScanSnapshot snapshot = await svc.ScanAsync(artifactRules);

                CleanupRuleScanResult GetRule(string id) => snapshot.Rules.Single(r => r.Rule.RuleId == id);

                Require(GetRule(BuildArtifactCatalog.RuleJavaMaven).BuildArtifactTargets.Length == 1,
                    $"Maven should match exactly 1 target (excluding .git-inside & excluded root), got {GetRule(BuildArtifactCatalog.RuleJavaMaven).BuildArtifactTargets.Length}");
                Require(GetRule(BuildArtifactCatalog.RuleJavaGradle).BuildArtifactTargets.Length == 2,
                    $"Gradle should match build + .gradle, got {GetRule(BuildArtifactCatalog.RuleJavaGradle).BuildArtifactTargets.Length}");
                Require(GetRule(BuildArtifactCatalog.RuleNodeModules).BuildArtifactTargets.Length == 1,
                    $"Node modules should match exactly 1 top-level node_modules, got {GetRule(BuildArtifactCatalog.RuleNodeModules).BuildArtifactTargets.Length}");
                Require(GetRule(BuildArtifactCatalog.RuleFrontendBuild).BuildArtifactTargets.Length == 2,
                    $"Frontend should match .next + dist, got {GetRule(BuildArtifactCatalog.RuleFrontendBuild).BuildArtifactTargets.Length}");
                Require(GetRule(BuildArtifactCatalog.RuleRustTarget).BuildArtifactTargets.Length == 1,
                    "Rust target must match");
                Require(GetRule(BuildArtifactCatalog.RuleDotNetBinObj).BuildArtifactTargets.Length == 2,
                    ".NET bin + obj must match");
                Require(GetRule(BuildArtifactCatalog.RulePythonCache).BuildArtifactTargets.Length == 1,
                    "Python __pycache__ must match");
                Require(GetRule(BuildArtifactCatalog.RulePythonVenv).BuildArtifactTargets.Length == 1
                    && GetRule(BuildArtifactCatalog.RulePythonVenv).BuildArtifactTargets[0].ArtifactFolderName == ".venv",
                    "Only .venv with pyvenv.cfg should match");
                Require(GetRule(BuildArtifactCatalog.RuleCppCMake).BuildArtifactTargets.Length == 2,
                    $"CMake should match cmake-build-debug and build-with-CMakeCache only, got {GetRule(BuildArtifactCatalog.RuleCppCMake).BuildArtifactTargets.Length}");
                Require(GetRule(BuildArtifactCatalog.RuleFlutterDart).BuildArtifactTargets.Length == 1,
                    "Flutter .dart_tool must match");
                Require(GetRule(BuildArtifactCatalog.RulePhpVendor).BuildArtifactTargets.Length == 1,
                    "Only PHP project with composer.lock should match");
                Require(GetRule(BuildArtifactCatalog.RuleGameEngine).BuildArtifactTargets.Length == 2,
                    "Unity Library + Unreal Intermediate must match");
                Require(GetRule(BuildArtifactCatalog.RuleOtherLanguages).BuildArtifactTargets.Length == 3,
                    "Zig + Elixir + Scala must match");

                bool anyFalsePositive = snapshot.Rules
                    .SelectMany(r => r.BuildArtifactTargets)
                    .Any(t => t.ProjectRootPath.Contains("not-a-project", StringComparison.OrdinalIgnoreCase)
                           || t.ProjectRootPath.Contains("weird-maven", StringComparison.OrdinalIgnoreCase)
                           || t.ProjectRootPath.Contains("ignored-project", StringComparison.OrdinalIgnoreCase)
                           || t.ProjectRootPath.Contains("node_cache", StringComparison.OrdinalIgnoreCase)
                           || t.ProjectRootPath.Contains("node_global", StringComparison.OrdinalIgnoreCase)
                           || t.ProjectRootPath.Contains("custom-node-rt", StringComparison.OrdinalIgnoreCase));
                Require(!anyFalsePositive, "False positives, package caches, runtime installs, or excluded roots must never appear in discovered targets");
            }
            finally
            {
                TryDeleteTempDir(tempRoot);
            }
        });

        await test("BuildArtifact-active-protection-per-project-selection-quarantine-restore-and-junction-delete", async () =>
        {
            string tempRoot = CreateTempTestDir("ba-exec");
            try
            {
                string ws = Path.Combine(tempRoot, "code");
                DateTime oldUtc = DateTime.UtcNow.AddDays(-30);
                DateTime recentUtc = DateTime.UtcNow.AddHours(-2);

                string oldMaven = Path.Combine(ws, "old-java");
                string activeMaven = Path.Combine(ws, "active-java");
                string oldNode = Path.Combine(ws, "old-node");
                string junctionExternalTarget = Path.Combine(tempRoot, "external-keep-dir");
                Directory.CreateDirectory(junctionExternalTarget);
                string externalKeepFile = Path.Combine(junctionExternalTarget, "must-survive.txt");
                File.WriteAllText(externalKeepFile, "do-not-delete");

                CreateProjectWithArtifact(oldMaven, "pom.xml", "target", oldUtc);
                CreateProjectWithArtifact(activeMaven, "pom.xml", "target", recentUtc);
                CreateProjectWithArtifact(oldNode, "package.json", "node_modules", oldUtc);

                // 在 node_modules 内部建一个指向外部目录的 Junction（模拟 pnpm 内部链接），验证永久删除只解链绝不删外部目标
                string internalJunction = Path.Combine(oldNode, "node_modules", "linked-pkg");
                bool createdJunction = TryCreateDirectoryJunction(internalJunction, junctionExternalTarget);

                CleanupService svc = CreateHermeticCleanupService(
                    tempRoot,
                    new BuildArtifactScanSettings
                    {
                        CustomWorkspaceRoots = [ws],
                        ActiveProjectProtectionDays = 7,
                        EnableSmartDiscovery = false
                    });

                CleanupRuleDefinition[] targetRules = BuiltInCleanupRules.All
                    .Where(r => r.RuleId is BuildArtifactCatalog.RuleJavaMaven or BuildArtifactCatalog.RuleNodeModules)
                    .ToArray();

                CleanupScanSnapshot snapshot = await svc.ScanAsync(targetRules);
                CleanupRuleScanResult mavenRes = snapshot.Rules.Single(r => r.Rule.RuleId == BuildArtifactCatalog.RuleJavaMaven);
                CleanupRuleScanResult nodeRes = snapshot.Rules.Single(r => r.Rule.RuleId == BuildArtifactCatalog.RuleNodeModules);

                Require(mavenRes.BuildArtifactTargets.Length == 2, "Should discover both old and active Maven projects");
                Require(mavenRes.ActiveProtectedProjectCount == 1, "Active Maven project must be flagged as protected");
                Require(mavenRes.MatchedCount == 1, "Default eligible count must only count inactive Maven project");

                // 验证 ViewModel 单项目勾选联动
                int callbackCount = 0;
                var ruleVm = new CleanupRuleItemViewModel(mavenRes, () => callbackCount++);
                Require(ruleVm.BuildArtifactProjectRows.Count == 2, "VM must expose 2 project rows");
                Require(ruleVm.SelectedBuildArtifactProjectCount == 1, "Only inactive project should be selected by default");
                Require(ruleVm.CanCheck, "Rule should be checkable when >=1 project selected");

                long bytesBefore = ruleVm.TotalBytes;
                BuildArtifactProjectRowViewModel activeRow = ruleVm.BuildArtifactProjectRows.Single(r => r.IsActiveProtected);
                Require(!activeRow.IsSelected, "Active project row must start unselected");
                activeRow.IsSelected = true;
                Require(ruleVm.SelectedBuildArtifactProjectCount == 2 && ruleVm.TotalBytes > bytesBefore && callbackCount > 0,
                    "Selecting active row must increase TotalBytes and trigger summary callback");

                ruleVm.ClearBuildArtifactSelections();
                Require(ruleVm.SelectedBuildArtifactProjectCount == 0 && !ruleVm.CanCheck,
                    "Clearing all project rows must disable rule CanCheck");

                ruleVm.SelectInactiveBuildArtifactsOnly();
                string[] selectedMavenPaths = ruleVm.GetSelectedBuildArtifactPaths();
                Require(selectedMavenPaths.Length == 1 && selectedMavenPaths[0].Equals(Path.Combine(oldMaven, "target"), StringComparison.OrdinalIgnoreCase),
                    "SelectInactiveBuildArtifactsOnly must select only old-java\\target");

                // 验证「查看全部明细」弹窗的复选框与主界面 ViewModel 实时双向同步
                var rowLookup = ruleVm.BuildArtifactProjectRows.ToDictionary(r => r.ArtifactPath, StringComparer.OrdinalIgnoreCase);
                int detailToggleEvents = 0;
                MoveWithSymlinkWPF.Views.CleanupDetailListRow[] detailRows = MoveWithSymlinkWPF.Views.CleanupDetailListWindow.BuildAllDetailRows(
                    mavenRes,
                    "#0F7B4B",
                    rowLookup,
                    () => detailToggleEvents++);
                Require(detailRows.Length == 2 && detailRows.All(r => r.SupportsSelection),
                    "Build artifact detail rows must support linked checkbox selection");
                MoveWithSymlinkWPF.Views.CleanupDetailListRow activeDetailRow = detailRows.Single(r => r.IsProtected);
                Require(!activeDetailRow.IsSelected, "Active detail row must mirror unselected state");
                activeDetailRow.IsSelected = true;
                Require(ruleVm.SelectedBuildArtifactProjectCount == 2 && detailToggleEvents == 1,
                    "Checking detail row must sync immediately back to CleanupRuleItemViewModel");
                activeDetailRow.IsSelected = false;
                Require(ruleVm.SelectedBuildArtifactProjectCount == 1 && detailToggleEvents == 2,
                    "Unchecking detail row must sync immediately back to CleanupRuleItemViewModel");

                // 执行同卷隔离：仅隔离 old-java\target 与 old-node\node_modules，active-java\target 保持不动
                var selectedMap = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    [BuildArtifactCatalog.RuleJavaMaven] = selectedMavenPaths,
                    [BuildArtifactCatalog.RuleNodeModules] = [Path.Combine(oldNode, "node_modules")]
                };

                CleanupExecutionResult exec = await svc.ExecuteRuleCleanupAsync(
                    snapshot,
                    [BuildArtifactCatalog.RuleJavaMaven, BuildArtifactCatalog.RuleNodeModules],
                    CleanupFileAction.QuarantineSameVolume,
                    selectedBuildArtifactPathsByRuleId: selectedMap);

                Require(!Directory.Exists(Path.Combine(oldMaven, "target")), "Selected old Maven target must be quarantined");
                Require(Directory.Exists(Path.Combine(activeMaven, "target")), "Unselected active Maven target must remain untouched");
                Require(!Directory.Exists(Path.Combine(oldNode, "node_modules")), "Selected old node_modules must be quarantined");
                Require(exec.QuarantinedBytes > 0, "QuarantinedBytes must be positive");

                // 测试隔离区一键恢复 Maven target
                IReadOnlyList<QuarantineBatchInspection> batches = svc.QuarantineStore.ListAllInspections();
                QuarantineBatchInspection mavenBatch = batches.Single(b => b.Batch.RuleId == BuildArtifactCatalog.RuleJavaMaven);
                QuarantineRestoreResult restoreRes = await svc.QuarantineStore.RestoreBatchAsync(mavenBatch.Batch);
                Require(restoreRes.Succeeded && Directory.Exists(Path.Combine(oldMaven, "target")),
                    "Restoring quarantined build artifact must restore directory to original path");

                // 测试隔离区永久删除 node_modules（含内部 Junction 时只解链，绝不删除外部目录文件！）
                QuarantineBatchInspection nodeBatch = batches.Single(b => b.Batch.RuleId == BuildArtifactCatalog.RuleNodeModules);
                QuarantineDeleteResult delRes = await svc.QuarantineStore.PermanentlyDeleteBatchAsync(
                    nodeBatch.Batch,
                    QuarantineStore.DeleteConfirmationPhrase);
                Require(delRes.FullyDeleted, $"Quarantined node_modules must delete cleanly even with internal junction: {delRes.Message}");
                Require(File.Exists(externalKeepFile),
                    $"External junction target file MUST survive permanent deletion (junctionCreated={createdJunction})");
            }
            finally
            {
                TryDeleteTempDir(tempRoot);
            }
        });

        await test("BuildArtifact-anchor-drift-reverification-and-settings-store-roundtrip", async () =>
        {
            string tempRoot = CreateTempTestDir("ba-drift");
            try
            {
                string settingsPath = Path.Combine(tempRoot, "settings", "build-artifact-settings.json");
                var store = new BuildArtifactSettingsStore(settingsPath);
                string ws = Path.Combine(tempRoot, "ws");
                DateTime oldUtc = DateTime.UtcNow.AddDays(-20);
                string proj = Path.Combine(ws, "maven-drift");
                CreateProjectWithArtifact(proj, "pom.xml", "target", oldUtc);

                Require(!BuildArtifactScanSettings.CreateDefault().EnableSmartDiscovery,
                    "EnableSmartDiscovery must default to false");
                Require(!BuildArtifactScanSettings.CreateDefault().EnableNonNtfsSmartDiscovery,
                    "EnableNonNtfsSmartDiscovery must default to false");

                BuildArtifactScanSettings saved = store.Save(new BuildArtifactScanSettings
                {
                    CustomWorkspaceRoots = [ws, ws + "\\"],
                    ExcludedWorkspaceRoots = [Path.Combine(ws, "skip")],
                    ActiveProjectProtectionDays = 14,
                    EnableSmartDiscovery = true,
                    EnableNonNtfsSmartDiscovery = true
                });
                BuildArtifactScanSettings reloaded = store.Load();
                Require(reloaded.CustomWorkspaceRoots.Length == 1
                        && reloaded.ActiveProjectProtectionDays == 14
                        && reloaded.EnableSmartDiscovery
                        && reloaded.EnableNonNtfsSmartDiscovery,
                    $"Settings store roundtrip failed: roots={reloaded.CustomWorkspaceRoots.Length}, days={reloaded.ActiveProjectProtectionDays}");

                CleanupService svc = CreateHermeticCleanupService(tempRoot, reloaded with { EnableSmartDiscovery = false });
                CleanupRuleDefinition mavenRule = BuiltInCleanupRules.FindById(BuildArtifactCatalog.RuleJavaMaven)!;
                CleanupScanSnapshot snapshot = await svc.ScanAsync([mavenRule]);
                Require(snapshot.Rules[0].BuildArtifactTargets.Length == 1, "Initial scan should detect maven-drift\\target");

                // 扫描后、执行前删除锚点 pom.xml：执行前实时复核必须安全跳过，原 target 目录不得被移除！
                File.Delete(Path.Combine(proj, "pom.xml"));
                CleanupExecutionResult exec = await svc.ExecuteRuleCleanupAsync(snapshot, [BuildArtifactCatalog.RuleJavaMaven]);
                Require(exec.Items.Length == 1 && exec.Items[0].Status == CleanupItemExecutionStatus.Skipped,
                    $"Expected Skipped when sibling anchor disappears before execution, got {exec.Items[0].Status}");
                Require(Directory.Exists(Path.Combine(proj, "target")),
                    "Artifact directory must remain intact when anchor verification fails");
            }
            finally
            {
                TryDeleteTempDir(tempRoot);
            }
        });

        await test("BuildArtifact-smart-discovery-deep-nested-workspace-and-multimodule-maven", async () =>
        {
            string tempRoot = CreateTempTestDir("ba-smart");
            try
            {
                string fakeDrive = Path.Combine(tempRoot, "fake-drive");
                DateTime oldUtc = DateTime.UtcNow.AddDays(-25);

                // 模拟真实磁盘层级：E:\zwy_qm\project\zjjg-zbgs\bootstrap\target（多模块 Maven）
                string mavenParent = Path.Combine(fakeDrive, "zwy_qm", "project", "zjjg-zbgs");
                string mavenSubModule = Path.Combine(mavenParent, "bootstrap");
                Directory.CreateDirectory(Path.Combine(mavenParent, ".git"));
                WriteFileWithTimestamp(Path.Combine(mavenParent, "pom.xml"), "<project/>", oldUtc);
                CreateProjectWithArtifact(mavenSubModule, "pom.xml", "target", oldUtc);
                // 同目录下存在非代码文档目录与隐藏点目录（不应干扰智能发现）
                CreateArtifactFile(Path.Combine(fakeDrive, "zwy_qm", "项目资料"), "doc.txt", 256, oldUtc);
                CreateArtifactFile(Path.Combine(mavenParent, ".claude", "target"), "ignored.bin", 256, oldUtc);

                // 模拟非标准子工作区名：E:\zwy_qm\project-web\portal-ui\dist
                string webApp = Path.Combine(fakeDrive, "zwy_qm", "project-web", "portal-ui");
                CreateProjectWithArtifact(webApp, "package.json", "dist", oldUtc);

                // 模拟 3 层嵌套自定义目录：E:\company\dept\team\deep-rust\target
                string deepRust = Path.Combine(fakeDrive, "company", "dept", "team", "deep-rust");
                CreateProjectWithArtifact(deepRust, "Cargo.toml", "target", oldUtc);

                // 模拟同盘运行时与缓存目录：D:\Java_Programs\nodejs\node_cache\pkg@1.0@@host@@@1\dist -> 必须拒绝
                string fakeNodeDir = Path.Combine(fakeDrive, "Java_Programs", "nodejs");
                Directory.CreateDirectory(fakeNodeDir);
                WriteFileWithTimestamp(Path.Combine(fakeNodeDir, "node.exe"), "MZ", oldUtc);
                CreateProjectWithArtifact(
                    Path.Combine(fakeNodeDir, "node_cache", "@scope", "pkg@1.0.0@@127.0.0.1@@@1"),
                    "package.json",
                    "dist",
                    oldUtc);

                // 模拟已安装 Electron / IDE 软件目录：D:\Java_Programs\Trae CN\resources\app\node_modules -> 必须拒绝
                string fakeTraeDir = Path.Combine(fakeDrive, "Java_Programs", "Trae CN");
                Directory.CreateDirectory(fakeTraeDir);
                WriteFileWithTimestamp(Path.Combine(fakeTraeDir, "icudtl.dat"), "icu", oldUtc);
                WriteFileWithTimestamp(Path.Combine(fakeTraeDir, "ffmpeg.dll"), "MZ", oldUtc);
                WriteFileWithTimestamp(Path.Combine(fakeTraeDir, "chrome_100_percent.pak"), "pak", oldUtc);
                CreateProjectWithArtifact(Path.Combine(fakeTraeDir, "resources", "app"), "package.json", "node_modules", oldUtc);
                CreateArtifactFile(Path.Combine(fakeTraeDir, "node_modules"), "dep.js", 512, oldUtc);

                // 模拟 JetBrains IDE 与通用桌面软件安装目录 -> 必须拒绝
                string fakeIdeaDir = Path.Combine(fakeDrive, "Java_Programs", "OpenIDEA");
                Directory.CreateDirectory(fakeIdeaDir);
                WriteFileWithTimestamp(Path.Combine(fakeIdeaDir, "product-info.json"), "{}", oldUtc);
                CreateProjectWithArtifact(Path.Combine(fakeIdeaDir, "plugins", "js-plugin"), "package.json", "node_modules", oldUtc);

                string fakeDesktopApp = Path.Combine(fakeDrive, "Java_Programs", "SomeDesktopApp");
                Directory.CreateDirectory(fakeDesktopApp);
                WriteFileWithTimestamp(Path.Combine(fakeDesktopApp, "app.exe"), "MZ", oldUtc);
                WriteFileWithTimestamp(Path.Combine(fakeDesktopApp, "a.dll"), "MZ", oldUtc);
                WriteFileWithTimestamp(Path.Combine(fakeDesktopApp, "b.dll"), "MZ", oldUtc);
                WriteFileWithTimestamp(Path.Combine(fakeDesktopApp, "c.dll"), "MZ", oldUtc);
                CreateProjectWithArtifact(Path.Combine(fakeDesktopApp, "embedded"), "package.json", "node_modules", oldUtc);

                CleanupService svc = CreateHermeticCleanupService(
                    tempRoot,
                    new BuildArtifactScanSettings
                    {
                        CustomWorkspaceRoots = [],
                        ActiveProjectProtectionDays = 7,
                        EnableSmartDiscovery = true
                    },
                    fixedDriveRoots: [fakeDrive]);

                CleanupRuleDefinition[] rules = BuiltInCleanupRules.All
                    .Where(r => r.RuleId is BuildArtifactCatalog.RuleJavaMaven
                             or BuildArtifactCatalog.RuleNodeModules
                             or BuildArtifactCatalog.RuleFrontendBuild
                             or BuildArtifactCatalog.RuleRustTarget)
                    .ToArray();

                CleanupScanSnapshot snapshot = await svc.ScanAsync(rules);

                CleanupRuleScanResult mavenRes = snapshot.Rules.Single(r => r.Rule.RuleId == BuildArtifactCatalog.RuleJavaMaven);
                CleanupRuleScanResult nodeRes = snapshot.Rules.Single(r => r.Rule.RuleId == BuildArtifactCatalog.RuleNodeModules);
                CleanupRuleScanResult webRes = snapshot.Rules.Single(r => r.Rule.RuleId == BuildArtifactCatalog.RuleFrontendBuild);
                CleanupRuleScanResult rustRes = snapshot.Rules.Single(r => r.Rule.RuleId == BuildArtifactCatalog.RuleRustTarget);

                Require(nodeRes.BuildArtifactTargets.Length == 0,
                    $"Installed apps (Trae CN / OpenIDEA / SomeDesktopApp) node_modules must NEVER be matched, got {nodeRes.BuildArtifactTargets.Length}");

                Require(mavenRes.BuildArtifactTargets.Length == 1,
                    $"Expected 1 multi-module Maven target under zvy_qm\\project\\zjjg-zbgs\\bootstrap, got {mavenRes.BuildArtifactTargets.Length}");
                Require(mavenRes.BuildArtifactTargets[0].DisplayLabel.Equals(@"zjjg-zbgs\bootstrap\target", StringComparison.OrdinalIgnoreCase),
                    $"Expected multi-module display label zjjg-zbgs\\bootstrap\\target, got {mavenRes.BuildArtifactTargets[0].DisplayLabel}");

                Require(webRes.BuildArtifactTargets.Length == 1
                    && webRes.BuildArtifactTargets[0].ArtifactPath.Equals(Path.Combine(webApp, "dist"), StringComparison.OrdinalIgnoreCase),
                    $"Expected 1 frontend dist under project-web\\portal-ui (and zero under node_cache), got {webRes.BuildArtifactTargets.Length}");

                Require(rustRes.BuildArtifactTargets.Length == 1
                    && rustRes.BuildArtifactTargets[0].ArtifactPath.Equals(Path.Combine(deepRust, "target"), StringComparison.OrdinalIgnoreCase),
                    $"Expected 1 deep nested Rust target, got {rustRes.BuildArtifactTargets.Length}");
            }
            finally
            {
                TryDeleteTempDir(tempRoot);
            }
        });

        await test("BuildArtifact-non-ntfs-refs-smart-discovery-toggle-and-custom-root-override", async () =>
        {
            string tempRoot = CreateTempTestDir("ba-refs");
            try
            {
                string fakeRefsDrive = Path.Combine(tempRoot, "fake-refs-drive");
                DateTime oldUtc = DateTime.UtcNow.AddDays(-20);

                string customWs = Path.Combine(fakeRefsDrive, "zwy_qm", "project");
                string appA = Path.Combine(customWs, "app-a");
                string otherRepo = Path.Combine(fakeRefsDrive, "other-repo");
                CreateProjectWithArtifact(appA, "pom.xml", "target", oldUtc);
                CreateProjectWithArtifact(otherRepo, "pom.xml", "target", oldUtc);

                CleanupRuleDefinition mavenRule = BuiltInCleanupRules.FindById(BuildArtifactCatalog.RuleJavaMaven)!;

                // 1. 默认关闭非 NTFS 卷智能发现：整块 ReFS 盘自动跳过并上报 SkippedNonNtfsDrives
                CleanupService svcDefault = CreateHermeticCleanupService(
                    tempRoot,
                    new BuildArtifactScanSettings
                    {
                        EnableSmartDiscovery = true,
                        EnableNonNtfsSmartDiscovery = false,
                        CustomWorkspaceRoots = []
                    },
                    fixedDriveRoots: [fakeRefsDrive],
                    isFixedNtfsVolume: false);

                CleanupScanSnapshot snapDefault = await svcDefault.ScanAsync([mavenRule]);
                Require(snapDefault.Rules[0].BuildArtifactTargets.Length == 0,
                    $"Non-NTFS drive should be skipped by default, got {snapDefault.Rules[0].BuildArtifactTargets.Length}");
                Require(snapDefault.Rules[0].SkippedNonNtfsDrives.Length == 1
                    && snapDefault.Rules[0].SkippedNonNtfsDrives[0].Contains("ReFS", StringComparison.OrdinalIgnoreCase),
                    $"Expected SkippedNonNtfsDrives to report ReFS, got [{string.Join(", ", snapDefault.Rules[0].SkippedNonNtfsDrives)}]");

                // 2. 关闭非 NTFS 智能发现，但手动指定自定义目录：仅精准扫描自定义目录（app-a），不扫同盘其他目录（other-repo）
                CleanupService svcCustomOnRefs = CreateHermeticCleanupService(
                    tempRoot,
                    new BuildArtifactScanSettings
                    {
                        EnableSmartDiscovery = true,
                        EnableNonNtfsSmartDiscovery = false,
                        CustomWorkspaceRoots = [customWs]
                    },
                    fixedDriveRoots: [fakeRefsDrive],
                    isFixedNtfsVolume: false);

                CleanupScanSnapshot snapCustom = await svcCustomOnRefs.ScanAsync([mavenRule]);
                Require(snapCustom.Rules[0].BuildArtifactTargets.Length == 1
                    && snapCustom.Rules[0].BuildArtifactTargets[0].ArtifactPath.Equals(Path.Combine(appA, "target"), StringComparison.OrdinalIgnoreCase),
                    $"Explicit custom root on ReFS must still be scanned even when EnableNonNtfsSmartDiscovery=false, got {snapCustom.Rules[0].BuildArtifactTargets.Length}");

                // 3. 开启非 NTFS 卷智能发现：自动发现整块 ReFS 盘上的两个项目，SkippedNonNtfsDrives 为空
                CleanupService svcEnabled = CreateHermeticCleanupService(
                    tempRoot,
                    new BuildArtifactScanSettings
                    {
                        EnableSmartDiscovery = true,
                        EnableNonNtfsSmartDiscovery = true,
                        CustomWorkspaceRoots = []
                    },
                    fixedDriveRoots: [fakeRefsDrive],
                    isFixedNtfsVolume: false);

                CleanupScanSnapshot snapEnabled = await svcEnabled.ScanAsync([mavenRule]);
                Require(snapEnabled.Rules[0].BuildArtifactTargets.Length == 2,
                    $"Expected both ReFS projects when EnableNonNtfsSmartDiscovery=true, got {snapEnabled.Rules[0].BuildArtifactTargets.Length}");
                Require(snapEnabled.Rules[0].SkippedNonNtfsDrives.Length == 0,
                    "SkippedNonNtfsDrives must be empty when EnableNonNtfsSmartDiscovery=true");
            }
            finally
            {
                TryDeleteTempDir(tempRoot);
            }
        });
    }

    private static CleanupService CreateHermeticCleanupService(
        string tempRoot,
        BuildArtifactScanSettings settings,
        string[]? fixedDriveRoots = null,
        bool isFixedNtfsVolume = true)
    {
        var identity = new PathIdentityService();
        string qRoot = Path.Combine(tempRoot, ".quarantine");
        string txDir = Path.Combine(tempRoot, ".tx");
        Directory.CreateDirectory(qRoot);
        Directory.CreateDirectory(txDir);

        var env = new SafetyPolicyEnvironment(
            WindowsDirectories: [@"Z:\FakeWindows"],
            ProgramFilesDirectories: [@"Z:\FakeProgramFiles"],
            ProgramDataDirectories: [@"Z:\FakeProgramData"],
            UsersRoots: [@"Z:\FakeUsers"],
            UserProfileRoots: [@"Z:\FakeUsers\Test"],
            AppDataRoots: [@"Z:\FakeUsers\Test\AppData"],
            ToolAndStateDirectories: [txDir],
            IsFixedNtfsVolume: _ => isFixedNtfsVolume);

        return new CleanupService(
            quarantineStore: new QuarantineStore(identity, qRoot),
            identity: identity,
            verifier: null,
            policyEnvironment: env,
            transactionStateDirectory: txDir,
            processRunningOverride: _ => false,
            officialApiExecutorOverride: null,
            snapshotCache: new MigrationCore.Services.Scanning.VolumeSnapshotCache(),
            dockerHandlers: null,
            scanConcurrencyOptions: null,
            buildArtifactSettingsStore: new BuildArtifactSettingsStore(Path.Combine(tempRoot, "ba-settings.json")),
            buildArtifactSettingsOverride: () => settings,
            buildArtifactFixedDrivesOverride: () => fixedDriveRoots ?? []);
    }

    private static void CreateProjectWithArtifact(string projectDir, string anchorFileName, string artifactDirName, DateTime utcTime)
    {
        Directory.CreateDirectory(projectDir);
        WriteFileWithTimestamp(Path.Combine(projectDir, anchorFileName), "anchor-content", utcTime);
        CreateArtifactFile(Path.Combine(projectDir, artifactDirName), "artifact.bin", 2048, utcTime);
        SetDirTimes(projectDir, utcTime);
    }

    private static void CreateArtifactFile(string dir, string fileName, int byteSize, DateTime utcTime)
    {
        Directory.CreateDirectory(dir);
        string filePath = Path.Combine(dir, fileName);
        File.WriteAllBytes(filePath, new byte[byteSize]);
        File.SetLastWriteTimeUtc(filePath, utcTime);
        Directory.SetLastWriteTimeUtc(dir, utcTime);
    }

    private static void WriteFileWithTimestamp(string path, string content, DateTime utcTime)
    {
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, utcTime);
    }

    private static void SetDirTimes(string dir, DateTime utcTime)
    {
        try { Directory.SetLastWriteTimeUtc(dir, utcTime); } catch { }
    }

    private static bool TryCreateDirectoryJunction(string linkPath, string targetPath)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = System.Diagnostics.Process.Start(psi);
            proc?.WaitForExit(3000);
            return proc?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string CreateTempTestDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"shiftspace-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteTempDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                SafeFileOperations.DeleteTreeNoReparseFollow(dir, maxWorkers: 2, unlinkInternalReparsePoints: true);
            }
        }
        catch
        {
        }
    }
}

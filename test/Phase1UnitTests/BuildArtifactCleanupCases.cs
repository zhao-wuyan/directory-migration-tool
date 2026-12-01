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

                BuildArtifactScanSettings saved = store.Save(new BuildArtifactScanSettings
                {
                    CustomWorkspaceRoots = [ws, ws + "\\"],
                    ExcludedWorkspaceRoots = [Path.Combine(ws, "skip")],
                    ActiveProjectProtectionDays = 14,
                    EnableSmartDiscovery = false
                });
                BuildArtifactScanSettings reloaded = store.Load();
                Require(reloaded.CustomWorkspaceRoots.Length == 1 && reloaded.ActiveProjectProtectionDays == 14 && !reloaded.EnableSmartDiscovery,
                    $"Settings store roundtrip failed: roots={reloaded.CustomWorkspaceRoots.Length}, days={reloaded.ActiveProjectProtectionDays}");

                CleanupService svc = CreateHermeticCleanupService(tempRoot, reloaded);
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
    }

    private static CleanupService CreateHermeticCleanupService(string tempRoot, BuildArtifactScanSettings settings)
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
            IsFixedNtfsVolume: _ => true);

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
            buildArtifactFixedDrivesOverride: () => []);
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

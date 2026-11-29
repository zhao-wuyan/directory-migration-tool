using System.IO;
using MigrationCore.Models.Ai;
using MigrationCore.Models.Safety;
using MigrationCore.Services;
using MigrationCore.Services.Ai;
using MigrationCore.Services.Cleanup;
using MigrationCore.Services.Safety;

internal static class AppStateDirectoryCases
{
    public static void Run(Action<string, Action> test)
    {
        test("state-dir-new-user-uses-shiftspace-directly", () =>
        {
            string tempRoot = CreateTempBase();
            try
            {
                AppStateDirectoryResolution res = AppStateDirectoryService.ResolveOrMigrate(tempRoot, allowMigration: true);
                Require(res.Outcome == AppStateMigrationOutcome.NewDirectoryClean,
                    $"Expected NewDirectoryClean, got {res.Outcome}");
                Require(string.Equals(res.ActiveRoot, Path.Combine(tempRoot, AppStateDirectoryService.NewFolderName), StringComparison.OrdinalIgnoreCase),
                    $"Expected ShiftSpace root, got {res.ActiveRoot}");
                Require(!Directory.Exists(res.LegacyRoot), "New user must not create legacy directory");
            }
            finally
            {
                TryDeleteDir(tempRoot);
            }
        });

        test("state-dir-legacy-user-atomic-migration-and-dpapi-roundtrip", () =>
        {
            string tempRoot = CreateTempBase();
            try
            {
                string legacyRoot = Path.Combine(tempRoot, AppStateDirectoryService.LegacyFolderName);
                string legacyTxDir = Path.Combine(legacyRoot, "State", "Transactions");
                string legacyAiDir = Path.Combine(legacyRoot, "State", "Ai");
                Directory.CreateDirectory(legacyTxDir);
                File.WriteAllText(Path.Combine(legacyTxDir, "tx-001.json"), """{"id":"tx-001"}""");
                File.WriteAllText(Path.Combine(legacyRoot, "mcp-settings.json"), """{"enabled":true}""");

                // 模拟老用户在旧目录写入 DPAPI 加密 API Key
                var legacyAiStore = new AiProviderConfigStore(legacyAiDir);
                legacyAiStore.Save(new AiProviderSettings { ModelName = "deepseek-chat" }, "sk-legacy-secret-123456");

                AppStateDirectoryResolution first = AppStateDirectoryService.ResolveOrMigrate(tempRoot, allowMigration: true);
                Require(first.Outcome == AppStateMigrationOutcome.MigratedByAtomicMove,
                    $"Expected MigratedByAtomicMove, got {first.Outcome} ({first.Diagnostic})");
                Require(!Directory.Exists(legacyRoot), "Legacy directory should be atomically renamed away");
                Require(Directory.Exists(first.ActiveRoot), "New ShiftSpace directory should exist");
                Require(File.ReadAllText(Path.Combine(first.ActiveRoot, "State", "Transactions", "tx-001.json")).Contains("tx-001"),
                    "Transaction file must be preserved after migration");
                Require(File.ReadAllText(Path.Combine(first.ActiveRoot, "mcp-settings.json")).Contains("true"),
                    "MCP settings must be preserved after migration");

                // 验证新目录下读取旧 DPAPI 密文可无损解密
                var newAiStore = new AiProviderConfigStore(Path.Combine(first.ActiveRoot, "State", "Ai"));
                AiProviderSettings loaded = newAiStore.Load();
                Require(loaded.ModelName == "deepseek-chat", $"ModelName mismatch: {loaded.ModelName}");
                Require(newAiStore.TryUnprotectApiKey(loaded) == "sk-legacy-secret-123456",
                    "DPAPI API Key must remain decryptable after state directory migration");

                // 幂等验证：再次调用直接命中新目录
                AppStateDirectoryResolution second = AppStateDirectoryService.ResolveOrMigrate(tempRoot, allowMigration: true);
                Require(second.Outcome == AppStateMigrationOutcome.AlreadyUsingNewDirectory,
                    $"Expected AlreadyUsingNewDirectory on second run, got {second.Outcome}");
            }
            finally
            {
                TryDeleteDir(tempRoot);
            }
        });

        test("state-dir-both-exist-merges-without-overwriting-or-deleting-legacy", () =>
        {
            string tempRoot = CreateTempBase();
            try
            {
                string legacyRoot = Path.Combine(tempRoot, AppStateDirectoryService.LegacyFolderName);
                string newRoot = Path.Combine(tempRoot, AppStateDirectoryService.NewFolderName);
                Directory.CreateDirectory(Path.Combine(legacyRoot, "State", "Transactions"));
                Directory.CreateDirectory(newRoot);

                File.WriteAllText(Path.Combine(legacyRoot, "State", "Transactions", "legacy-tx.json"), "legacy-tx");
                File.WriteAllText(Path.Combine(legacyRoot, "mcp-settings.json"), """{"enabled":false}""");
                File.WriteAllText(Path.Combine(legacyRoot, "mcp-session.dat"), "stale-session");
                File.WriteAllText(Path.Combine(newRoot, "mcp-settings.json"), """{"enabled":true}""");

                AppStateDirectoryResolution res = AppStateDirectoryService.ResolveOrMigrate(tempRoot, allowMigration: true);
                Require(res.Outcome == AppStateMigrationOutcome.MergedPreservingLegacy,
                    $"Expected MergedPreservingLegacy, got {res.Outcome} ({res.Diagnostic})");
                Require(string.Equals(res.ActiveRoot, newRoot, StringComparison.OrdinalIgnoreCase),
                    "ActiveRoot must be new ShiftSpace directory");
                Require(File.Exists(Path.Combine(newRoot, "State", "Transactions", "legacy-tx.json")),
                    "Missing legacy files must be merged into new directory");
                Require(File.ReadAllText(Path.Combine(newRoot, "mcp-settings.json")).Contains("true"),
                    "Existing files in new directory must NEVER be overwritten by legacy files");
                Require(!File.Exists(Path.Combine(newRoot, "mcp-session.dat")),
                    "Volatile mcp-session.dat must not be copied from legacy directory");
                Require(Directory.Exists(legacyRoot),
                    "Legacy directory must be preserved when conflict files were skipped");
            }
            finally
            {
                TryDeleteDir(tempRoot);
            }
        });

        test("state-dir-readonly-mode-never-mutates-legacy-and-switches-when-new-appears", () =>
        {
            string tempRoot = CreateTempBase();
            try
            {
                string legacyRoot = Path.Combine(tempRoot, AppStateDirectoryService.LegacyFolderName);
                string newRoot = Path.Combine(tempRoot, AppStateDirectoryService.NewFolderName);
                Directory.CreateDirectory(legacyRoot);
                File.WriteAllText(Path.Combine(legacyRoot, "mcp-session.dat"), "old-host-session");

                AppStateDirectoryResolution readOnlyRes = AppStateDirectoryService.ResolveOrMigrate(tempRoot, allowMigration: false);
                Require(readOnlyRes.Outcome == AppStateMigrationOutcome.ReadOnlyFallbackToLegacy,
                    $"Expected ReadOnlyFallbackToLegacy, got {readOnlyRes.Outcome}");
                Require(string.Equals(readOnlyRes.ActiveRoot, legacyRoot, StringComparison.OrdinalIgnoreCase),
                    "Read-only bridge must read legacy directory while only legacy exists");
                Require(!Directory.Exists(newRoot), "Read-only mode must never create or move directories");

                // 模拟主程序随后升级启动完成迁移
                AppStateDirectoryResolution migrated = AppStateDirectoryService.ResolveOrMigrate(tempRoot, allowMigration: true);
                Require(migrated.Outcome == AppStateMigrationOutcome.MigratedByAtomicMove,
                    $"Expected MigratedByAtomicMove, got {migrated.Outcome}");

                AppStateDirectoryResolution afterUpgrade = AppStateDirectoryService.ResolveOrMigrate(tempRoot, allowMigration: false);
                Require(afterUpgrade.Outcome == AppStateMigrationOutcome.AlreadyUsingNewDirectory,
                    $"Expected AlreadyUsingNewDirectory after host migration, got {afterUpgrade.Outcome}");
                Require(string.Equals(afterUpgrade.ActiveRoot, newRoot, StringComparison.OrdinalIgnoreCase),
                    "Read-only bridge must seamlessly follow new directory once migrated");
            }
            finally
            {
                TryDeleteDir(tempRoot);
            }
        });

        test("state-dir-default-safety-policy-protects-both-new-and-legacy-roots", () =>
        {
            SafetyPolicyEnvironment defaultEnv = SafetyPolicyEnvironment.CreateDefault();
            string newRoot = AppStateDirectoryService.NewStateRoot;
            string legacyRoot = AppStateDirectoryService.LegacyStateRoot;

            var newDecision = MigrationSafetyPolicy.EvaluateL0HardDeny(newRoot, checkFilesystem: false, environment: defaultEnv);
            Require(newDecision.IsHardDenied
                && newDecision.ReasonCodes.Contains(SafetyReasonCodes.L0SelfOrActiveTransaction, StringComparer.OrdinalIgnoreCase),
                "New ShiftSpace state root must be L0 hard-denied by default safety policy");

            var legacyDecision = MigrationSafetyPolicy.EvaluateL0HardDeny(legacyRoot, checkFilesystem: false, environment: defaultEnv);
            Require(legacyDecision.IsHardDenied
                && legacyDecision.ReasonCodes.Contains(SafetyReasonCodes.L0SelfOrActiveTransaction, StringComparer.OrdinalIgnoreCase),
                "Legacy MoveWithSymlinkWPF state root must remain L0 hard-denied by default safety policy");

            var cleanupNew = CleanupExclusionPolicy.EvaluateFileForRuleCleanup(
                Path.Combine(newRoot, "State", "Ai", "provider-config.json"),
                registeredTransactionPaths: null,
                environment: defaultEnv);
            Require(cleanupNew.IsExcluded, "New ShiftSpace state root must be permanently excluded from cleanup");

            var cleanupLegacy = CleanupExclusionPolicy.EvaluateFileForRuleCleanup(
                Path.Combine(legacyRoot, "State", "Transactions", "tx.json"),
                registeredTransactionPaths: null,
                environment: defaultEnv);
            Require(cleanupLegacy.IsExcluded, "Legacy MoveWithSymlinkWPF state root must remain permanently excluded from cleanup");
        });
    }

    private static string CreateTempBase()
    {
        string path = Path.Combine(Path.GetTempPath(), "ShiftSpaceStateDirTests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDir(string path)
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
        if (!condition) throw new InvalidOperationException(message);
    }
}

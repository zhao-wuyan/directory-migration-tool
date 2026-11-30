using System.IO;
using System.Security.AccessControl;
using MigrationCore.Models;
using MigrationCore.Services;

internal static class VerificationDiagnosticsCases
{
    private const string Scope = "目标核对失败";
    private const string RootSddl = "O:BAG:BAD:(A;OICI;FA;;;BA)S:(AU;SAFA;FA;;;BA)";
    private const string ActualSddl = "O:SYG:SYD:(A;OICI;FA;;;SY)S:(AU;SAFA;FA;;;SY)";
    private static readonly DateTime BaseTimeUtc = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    private static readonly DirectoryIdentity DefaultIdentity =
        new("{11111111-1111-1111-1111-111111111111}", 100, 42, false);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static FileManifestEntry BaseEntry(string relativePath, bool directory = false) =>
        new(relativePath, directory, directory ? 0 : 4, BaseTimeUtc,
            directory ? FileAttributes.Directory : FileAttributes.Archive, RootSddl, [],
            directory ? null : "HASH-A", DefaultIdentity);

    private static FileManifest Manifest(params FileManifestEntry[] entries)
    {
        var map = new Dictionary<string, FileManifestEntry>(entries.Length, StringComparer.OrdinalIgnoreCase);
        foreach (FileManifestEntry entry in entries) map[entry.RelativePath] = entry;
        return new FileManifest(@"C:\synthetic-root", DefaultIdentity, VerificationMode.ContentHash, map);
    }

    private static List<string> RunCompare(FileManifest expected, FileManifest actual, bool compareIdentity = false)
    {
        var mismatches = new List<string>();
        CopyVerificationService.Compare(expected, actual, compareIdentity, Scope, mismatches);
        return mismatches;
    }

    private static string FindLine(List<string> mismatches, string token, string context)
    {
        string[] hits = mismatches.Where(line => line.Contains(token, StringComparison.Ordinal)).ToArray();
        Require(hits.Length == 1,
            $"{context}：预期恰有一行包含「{token}」，实际 {hits.Length} 行；全部：{string.Join(" | ", mismatches)}");
        return hits[0];
    }

    public static async Task RunAsync(Func<string, Func<Task>, Task> test)
    {
        Task RunTest(string name, Action body) => test(name, () =>
        {
            body();
            return Task.CompletedTask;
        });
        await RunTest("Compare-identical-manifest-has-no-diagnostics", () =>
        {
            FileManifestEntry entry = BaseEntry("same.bin") with
            {
                AlternateStreams = [new AlternateStreamManifest(":meta:$DATA", 3, "H1")]
            };
            List<string> mismatches = RunCompare(Manifest(entry), Manifest(entry));
            Require(mismatches.Count == 0, $"完全一致时不得生成任何细节：{string.Join(" | ", mismatches)}");
        });

        await RunTest("Compare-root-fields-use-explicit-label-and-tick-precision", () =>
        {
            FileManifestEntry expectedRoot = BaseEntry("", directory: true) with
            {
                Attributes = FileAttributes.Directory | FileAttributes.Hidden
            };
            FileManifestEntry actualRoot = expectedRoot with
            {
                IsDirectory = false,
                Length = 5,
                LastWriteTimeUtc = BaseTimeUtc.AddTicks(7),
                Attributes = FileAttributes.Directory | FileAttributes.System,
                Hash = "HASH-B"
            };
            List<string> mismatches = RunCompare(Manifest(expectedRoot), Manifest(actualRoot));
            Require(mismatches.Count == 5, $"根目录应有类型/长度/时间/属性/哈希 5 行，实际 {mismatches.Count}：{string.Join(" | ", mismatches)}");
            Require(mismatches.All(line => line.StartsWith($"{Scope}：根目录：", StringComparison.Ordinal)),
                $"根目录必须明确显示为「根目录」：{string.Join(" | ", mismatches)}");
            Require(FindLine(mismatches, "类型 预期 目录；实际 文件", "根目录类型").Length > 0, "类型细节缺失");
            Require(FindLine(mismatches, "长度 预期 0；实际 5", "根目录长度").Length > 0, "长度细节缺失");
            FindLine(mismatches, $"最后写入时间(UTC ticks) 预期 {BaseTimeUtc.Ticks}；实际 {BaseTimeUtc.AddTicks(7).Ticks}",
                "时间必须保留 ticks 精度");
            string attributes = FindLine(mismatches, "属性 预期", "属性细节");
            Require(attributes.Contains("(18)", StringComparison.Ordinal) && attributes.Contains("(20)", StringComparison.Ordinal),
                $"属性必须带精确标志值：{attributes}");
            FindLine(mismatches, "内容 SHA-256 预期 未采集；实际 HASH-B", "未采集哈希必须显式标记");
        });

        await RunTest("Compare-root-allowed-acl-transform-is-not-a-mismatch", () =>
        {
            string canonical = RootSecuritySnapshot.Create(RootSddl).GetSddlForm(AccessControlSections.All);
            Require(canonical != RootSddl, "测试前提：根目录继承边界冻结后 SDDL 必须变化");
            FileManifest expected = Manifest(BaseEntry("", directory: true) with { AclSddl = RootSddl });
            FileManifest actual = Manifest(BaseEntry("", directory: true) with { AclSddl = canonical });

            Require(RunCompare(expected, actual).Count == 0,
                "目标核对必须继续接受根目录继承边界冻结这一允许变换，且不得输出 ACL 差异");

            List<string> sourceChanged = RunCompare(expected, actual, compareIdentity: true);
            FindLine(sourceChanged, "ACL 预期 ", "复制期间根 ACL 变化必须按原始预期报告");
            FindLine(sourceChanged, "ACL 实际 ", "复制期间根 ACL 变化必须按实际报告");
            string flags = FindLine(sourceChanged, "ACL 控制标志", "根 ACL 保护标志变化");
            Require(flags.Contains("Protected", StringComparison.Ordinal), $"控制标志必须包含 Protected：{flags}");
            Require(sourceChanged.All(line => !line.Contains("规范后", StringComparison.Ordinal)),
                "compareIdentity=true 时不得套用根目录允许变换");
        });

        await RunTest("Compare-root-without-sacl-matches-ntfs-protected-null-sacl-and-rejects-tamper", () =>
        {
            const string noSaclSource =
                "O:S-1-5-21-869121229-367322460-180620049-1001"
                + "G:S-1-5-21-869121229-367322460-180620049-513"
                + "D:AI(A;OICIID;FA;;;SY)(A;OICIID;FA;;;BA)(A;OICIID;FA;;;S-1-5-21-869121229-367322460-180620049-1001)";
            const string ntfsActual =
                "O:S-1-5-21-869121229-367322460-180620049-1001"
                + "G:S-1-5-21-869121229-367322460-180620049-513"
                + "D:PAI(A;OICIID;FA;;;SY)(A;OICIID;FA;;;BA)(A;OICIID;FA;;;S-1-5-21-869121229-367322460-180620049-1001)"
                + "S:PAINO_ACCESS_CONTROL";

            RawSecurityDescriptor snapshot = RootSecuritySnapshot.Create(noSaclSource);
            Require(snapshot.SystemAcl is null, "无 SACL 源根目录冻结后 SystemAcl 仍应保持 null");
            Require((snapshot.ControlFlags & (ControlFlags.DiscretionaryAclProtected
                    | ControlFlags.SystemAclProtected | ControlFlags.SystemAclPresent | ControlFlags.SystemAclAutoInherited))
                == (ControlFlags.DiscretionaryAclProtected
                    | ControlFlags.SystemAclProtected | ControlFlags.SystemAclPresent | ControlFlags.SystemAclAutoInherited),
                $"控制标志必须包含 DACL/SACL 保护与规范标志：{snapshot.ControlFlags}");

            string canonical = snapshot.GetSddlForm(AccessControlSections.All);
            Require(canonical == ntfsActual, $"无 SACL 根目录规范化结果必须与 NTFS 回读一致：实际 {canonical}");

            var binary = new byte[snapshot.BinaryLength];
            snapshot.GetBinaryForm(binary, 0);
            var roundTripped = new RawSecurityDescriptor(binary, 0);
            Require(roundTripped.GetSddlForm(AccessControlSections.All) == ntfsActual,
                $"二进制往返后 SDDL 必须保持一致：{roundTripped.GetSddlForm(AccessControlSections.All)}");

            FileManifest expected = Manifest(BaseEntry("", directory: true) with { AclSddl = noSaclSource });
            FileManifest actual = Manifest(BaseEntry("", directory: true) with { AclSddl = ntfsActual });

            Require(RunCompare(expected, actual).Count == 0,
                "目标核对必须接受无 SACL 根目录冻结后 NTFS 返回的 S:PAINO_ACCESS_CONTROL");
            Require(CopyVerificationService.Fingerprint(expected, includeIdentity: false, copiedRoot: true)
                == CopyVerificationService.Fingerprint(actual, includeIdentity: false, copiedRoot: false),
                "copiedRoot 持久化摘要必须与 NTFS 实际核对摘要一致");
            Require(RunCompare(expected, actual, compareIdentity: true).Count > 0,
                "compareIdentity=true（源目录自身核对）不得套用根目录允许变换");

            // 已带 S:NO_ACCESS_CONTROL 的源目录同样应规范到 S:PAINO_ACCESS_CONTROL
            FileManifest nullSaclSource = Manifest(BaseEntry("", directory: true) with { AclSddl = noSaclSource + "S:NO_ACCESS_CONTROL" });
            Require(RunCompare(nullSaclSource, actual).Count == 0,
                "已带 S:NO_ACCESS_CONTROL 的源根目录冻结后应与 S:PAINO_ACCESS_CONTROL 匹配");

            // 目标根被篡改（追加审计规则或丢失 SACL 保护）仍必须被拒绝
            FileManifest tamperedAudit = Manifest(BaseEntry("", directory: true) with
            {
                AclSddl = ntfsActual.Replace("S:PAINO_ACCESS_CONTROL", "S:PAI(AU;SAFA;FA;;;WD)", StringComparison.Ordinal)
            });
            List<string> auditDiff = RunCompare(expected, tamperedAudit);
            FindLine(auditDiff, "ACL SACL", "目标根被追加审计规则时必须报出 SACL 差异");

            FileManifest lostSaclProtection = Manifest(BaseEntry("", directory: true) with
            {
                AclSddl = ntfsActual.Replace("S:PAINO_ACCESS_CONTROL", "", StringComparison.Ordinal)
            });
            List<string> flagDiff = RunCompare(expected, lostSaclProtection);
            FindLine(flagDiff, "ACL 控制标志", "目标根丢失 SACL 保护标志时必须报出控制标志差异");
        });

        await RunTest("Compare-root-acl-records-effective-raw-and-real-dacl-sacl-differences", () =>
        {
            string allowed = RootSecuritySnapshot.Create(RootSddl).GetSddlForm(AccessControlSections.All);
            int saclIndex = allowed.IndexOf("S:", StringComparison.Ordinal);
            Require(saclIndex > 0, $"测试前提：规范 SDDL 必须包含 SACL：{allowed}");
            string actualAcl = allowed[..saclIndex]
                + "(D;OICI;0x10000000;;;BG)"
                + allowed[saclIndex..].Replace(";BA)", ";BG)", StringComparison.Ordinal);
            Require(actualAcl != allowed, "测试前提：实际 ACL 必须引入真实 DACL/SACL 差异");

            List<string> mismatches = RunCompare(
                Manifest(BaseEntry("", directory: true) with { AclSddl = RootSddl }),
                Manifest(BaseEntry("", directory: true) with { AclSddl = actualAcl }));

            string effective = FindLine(mismatches, "ACL 预期（根目录继承边界规范后）", "必须同时记录规范后的预期");
            Require(effective.Contains(allowed, StringComparison.Ordinal), $"规范后预期未保留完整 SDDL：{effective}");
            string raw = FindLine(mismatches, "ACL 原始预期", "必须同时记录原始预期");
            Require(raw.Contains(RootSddl, StringComparison.Ordinal), $"原始预期未保留完整 SDDL：{raw}");
            string actualLine = FindLine(mismatches, "ACL 实际 ", "必须记录实际 SDDL");
            Require(actualLine.Contains(actualAcl, StringComparison.Ordinal), $"实际 SDDL 不完整：{actualLine}");

            string dacl = FindLine(mismatches, "ACL DACL", "真实 DACL 差异不得被允许变换吞掉");
            Require(dacl.Contains("(D;", StringComparison.Ordinal) && dacl.Contains(";BG)", StringComparison.Ordinal),
                $"DACL 必须逐 ACE 显示新增拒绝项：{dacl}");
            string sacl = FindLine(mismatches, "ACL SACL", "真实 SACL 差异不得被允许变换吞掉");
            Require(sacl.Contains(";BG)", StringComparison.Ordinal), $"SACL 必须逐 ACE 显示审计差异：{sacl}");
        });

        await RunTest("Compare-acl-breaks-out-owner-group-flags-dacl-sacl", () =>
        {
            List<string> mismatches = RunCompare(
                Manifest(BaseEntry("", directory: true) with { AclSddl = RootSddl }),
                Manifest(BaseEntry("", directory: true) with { AclSddl = ActualSddl }));

            string owner = FindLine(mismatches, "ACL Owner", "Owner 差异必须单列");
            Require(owner.Contains("S-1-5-32-544", StringComparison.Ordinal)
                && owner.Contains("S-1-5-18", StringComparison.Ordinal), $"Owner 预期/实际缺失：{owner}");
            string group = FindLine(mismatches, "ACL Group", "Group 差异必须单列");
            Require(group.Contains("S-1-5-32-544", StringComparison.Ordinal)
                && group.Contains("S-1-5-18", StringComparison.Ordinal), $"Group 预期/实际缺失：{group}");
            string flags = FindLine(mismatches, "ACL 控制标志", "控制标志差异必须单列");
            Require(flags.Contains("Protected", StringComparison.Ordinal), $"控制标志必须显示保护位：{flags}");
            FindLine(mismatches, "ACL DACL 预期", "DACL 必须显示 ACE 文本");
            FindLine(mismatches, "ACL SACL 预期", "SACL 必须显示 ACE 文本");
        });

        await RunTest("Compare-hash-and-ads-report-names-lengths-and-hashes", () =>
        {
            FileManifestEntry expected = BaseEntry("数据.bin") with
            {
                AlternateStreams = [new AlternateStreamManifest(":meta:$DATA", 3, "H1")]
            };
            FileManifestEntry actual = expected with
            {
                Hash = "HASH-B",
                AlternateStreams =
                [
                    new AlternateStreamManifest(":meta:$DATA", 4, "H2"),
                    new AlternateStreamManifest(":other:$DATA", 5, "H3")
                ]
            };

            List<string> mismatches = RunCompare(Manifest(expected), Manifest(actual));
            Require(mismatches.Count == 2, $"应只有哈希与 ADS 两行，实际 {mismatches.Count}：{string.Join(" | ", mismatches)}");
            FindLine(mismatches, "内容 SHA-256 预期 HASH-A；实际 HASH-B", "内容哈希差异");
            string ads = FindLine(mismatches, "备用数据流 预期 :meta:$DATA(长度=3,SHA-256=H1)", "ADS 必须含名称/长度/哈希");
            Require(ads.Contains(":other:$DATA(长度=5,SHA-256=H3)", StringComparison.Ordinal),
                $"实际 ADS 必须包含新增流：{ads}");
        });

        await RunTest("Compare-identity-is-reported-only-when-requested", () =>
        {
            var sourceIdentity = new DirectoryIdentity("{22222222-2222-2222-2222-222222222222}", 1, 10, false, false);
            var targetIdentity = new DirectoryIdentity("{33333333-3333-3333-3333-333333333333}", 2, 20, false, false);
            FileManifestEntry expected = BaseEntry("item.bin") with { Identity = sourceIdentity };
            FileManifestEntry actual = expected with { Identity = targetIdentity };

            Require(RunCompare(Manifest(expected), Manifest(actual)).Count == 0,
                "目标核对默认不比较身份，跨卷目标不得因身份不同而失败");
            List<string> mismatches = RunCompare(Manifest(expected), Manifest(actual), compareIdentity: true);
            Require(mismatches.Count == 1, $"只在 compareIdentity=true 时输出身份一行，实际 {mismatches.Count}：{string.Join(" | ", mismatches)}");
            string identity = FindLine(mismatches, "身份 预期 卷={22222222-2222-2222-2222-222222222222},序列=1,FileId=10", "身份差异");
            Require(identity.Contains("卷={33333333-3333-3333-3333-333333333333},序列=2,FileId=20", StringComparison.Ordinal),
                $"身份实际值缺失：{identity}");
        });

        await RunTest("Compare-missing-and-extra-root-use-explicit-label", () =>
        {
            FileManifest rootManifest = Manifest(BaseEntry("", directory: true));
            List<string> missing = RunCompare(rootManifest, Manifest());
            Require(missing.Count == 1 && missing[0] == $"{Scope}：缺少 根目录",
                $"缺少根目录必须明确显示「根目录」：{string.Join(" | ", missing)}");
            List<string> extra = RunCompare(Manifest(), rootManifest);
            Require(extra.Count == 1 && extra[0] == $"{Scope}：出现未知额外项 根目录",
                $"额外根目录必须明确显示「根目录」：{string.Join(" | ", extra)}");
        });

        await RunTest("Compare-diagnostic-values-are-truncated-with-marker", () =>
        {
            FileManifestEntry expected = BaseEntry("truncate.bin") with { Hash = new string('A', 2000) };
            FileManifestEntry actual = expected with { Hash = new string('B', 2000) };
            List<string> mismatches = RunCompare(Manifest(expected), Manifest(actual));
            Require(mismatches.Count == 1, $"截断场景应只有一行哈希差异，实际 {mismatches.Count}");
            string line = FindLine(mismatches, "内容 SHA-256", "哈希差异");
            Require(line.Contains("；实际 BBBB", StringComparison.Ordinal), "截断后必须保留实际值前缀");
            Require(line.Contains("截断，原长 2000 字符", StringComparison.Ordinal), $"必须带显式截断标记：{line}");
            Require(line.Length < 1500, $"单条诊断必须有界，实际长度 {line.Length}");
        });

        await RunTest("Compare-total-diagnostic-text-is-bounded", () =>
        {
            var expectedEntries = new List<FileManifestEntry>(300);
            var actualEntries = new List<FileManifestEntry>(300);
            for (int i = 0; i < 300; i++)
            {
                var identity = new DirectoryIdentity(DefaultIdentity.VolumeGuid, DefaultIdentity.VolumeSerial,
                    (ulong)(i + 1), false, false);
                FileManifestEntry entry = BaseEntry($"file{i:D3}.bin") with
                {
                    Hash = new string('A', 1000),
                    Identity = identity
                };
                expectedEntries.Add(entry);
                actualEntries.Add(entry with { Hash = new string('B', 1000) });
            }

            List<string> mismatches = RunCompare(Manifest(expectedEntries.ToArray()), Manifest(actualEntries.ToArray()));
            Require(mismatches.Count > 0 && mismatches.Count < 150,
                $"总文本必须有界，实际 {mismatches.Count} 行");
            Require(mismatches[0].Contains("file000.bin", StringComparison.Ordinal), "必须优先保留首批不一致");
            Require(mismatches.Any(line => line.Contains(
                    $"诊断文本超过 {CopyVerificationService.DiagnosticTextCharLimit / 1024} KiB 上限",
                    StringComparison.Ordinal)),
                "超过总上限时必须写入显式截断标记");
        });
    }
}

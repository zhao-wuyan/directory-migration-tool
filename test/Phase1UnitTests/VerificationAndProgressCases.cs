using System.IO;
using System.Text;
using MigrationCore.Models;
using MigrationCore.Services;
using MoveWithSymlinkWPF.ViewModels;
using MoveWithSymlinkWPF.Views.DiskScan;

internal static class VerificationAndProgressCases
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task RunAsync(Func<string, Func<Task>, Task> test)
    {
        await test("CaptureAndVerify-batched-parallel-correctness-and-progress", async () =>
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "dmt_verify_test_" + Guid.NewGuid().ToString("N"));
            string src = Path.Combine(tempRoot, "源目录_测试");
            string dst = Path.Combine(tempRoot, "目标目录_测试");
            try
            {
                Directory.CreateDirectory(Path.Combine(src, "子目录A", "深层目录"));
                Directory.CreateDirectory(Path.Combine(src, "空目录"));
                string zhFile = Path.Combine(src, "中文文件.txt");
                string zeroFile = Path.Combine(src, "零字节.bin");
                string deepFile = Path.Combine(src, "子目录A", "深层目录", "data.log");
                File.WriteAllText(zhFile, "hello 世界", Encoding.UTF8);
                File.WriteAllBytes(zeroFile, []);
                File.WriteAllText(deepFile, new string('X', 2048), Encoding.ASCII);

                // 1. 验证 ReadDirectMetadataWithLinkCount 与完整 ReadEntryWithLinkCount 返回 100% 一致的身份与元数据（免管理员权限即可执行）
                var idSvc = new PathIdentityService();
                DirectoryIdentity rootId = idSvc.ReadDirectory(src, false);
                foreach (string f in new[] { zhFile, zeroFile, deepFile })
                {
                    var (expectedId, expectedLinks) = idSvc.ReadEntryWithLinkCount(f, followLink: false);
                    var (directId, directLinks, directAttrs, directLen, directWriteUtc) = idSvc.ReadDirectMetadataWithLinkCount(
                        f, rootId.VolumeGuid, rootId.VolumeSerial, followLink: false);
                    var fi = new FileInfo(f);
                    Require(directId == expectedId, $"Direct 身份与完整身份不符：{f}");
                    Require(directLinks == expectedLinks, $"Direct LinkCount 不符：{f}");
                    Require(directLen == fi.Length, $"Direct 长度不符：{f}");
                    Require(directWriteUtc == fi.LastWriteTimeUtc, $"Direct 写入时间不符：{f}");
                    Require(directAttrs == fi.Attributes, $"Direct 属性不符：{f}");
                }

                // 2. 若当前进程具备 SeSecurityPrivilege（管理员态），执行完整 ACL + 并发核对 + 篡改检测闭环
                Directory.CreateDirectory(Path.Combine(dst, "子目录A", "深层目录"));
                Directory.CreateDirectory(Path.Combine(dst, "空目录"));
                foreach (string rel in new[] { "中文文件.txt", "零字节.bin", Path.Combine("子目录A", "深层目录", "data.log") })
                {
                    string s = Path.Combine(src, rel);
                    string d = Path.Combine(dst, rel);
                    File.Copy(s, d, overwrite: true);
                    File.SetLastWriteTimeUtc(d, File.GetLastWriteTimeUtc(s));
                    File.SetAttributes(d, File.GetAttributes(s));
                }

                var verifier = new CopyVerificationService();
                var captureProgress = new List<(int Done, int Total)>();
                try
                {
                    FileManifest manifestBefore = await verifier.CaptureAsync(
                        src,
                        VerificationMode.Basic,
                        CancellationToken.None,
                        (done, total) => captureProgress.Add((done, total)));

                    Require(manifestBefore.Entries.Count == 7, $"预期 7 个条目（4目录+3文件），实际 {manifestBefore.Entries.Count}");
                    Require(captureProgress.Count >= 2, "CaptureAsync 应上报实时进度回调");
                    Require(captureProgress[^1].Done == manifestBefore.Entries.Count && captureProgress[^1].Total == manifestBefore.Entries.Count,
                        "CaptureAsync 末次进度应等于总条目数");

                    FileManifest manifestAgain = await verifier.CaptureAsync(src, VerificationMode.Basic, CancellationToken.None);
                    Require(CopyVerificationService.Fingerprint(manifestBefore, includeIdentity: true)
                        == CopyVerificationService.Fingerprint(manifestAgain, includeIdentity: true),
                        "批处理并发 CaptureAsync 两次采集指纹不一致");

                    FileManifest hashManifest = await verifier.CaptureAsync(src, VerificationMode.ContentHash, CancellationToken.None);
                    Require(!string.IsNullOrEmpty(hashManifest.Entries["中文文件.txt"].Hash), "ContentHash 模式应填充文件 SHA-256");

                    File.WriteAllText(Path.Combine(dst, "extra.txt"), "unexpected");
                    var verifyProgress = new List<(int Done, int Total)>();
                    VerificationSummary mismatch = await verifier.VerifyAsync(
                        manifestBefore, src, dst, VerificationMode.Basic, CancellationToken.None,
                        (done, total) => verifyProgress.Add((done, total)));
                    Require(!mismatch.IsMatch && mismatch.Mismatches.Any(m => m.Contains("extra.txt")),
                        "VerifyAsync 应检出目标目录中的未知额外文件");
                    Require(verifyProgress.Count >= 1, "VerifyAsync 应上报实时进度");
                }
                catch (System.Security.AccessControl.PrivilegeNotHeldException)
                {
                    // 非管理员测试进程无 SeSecurityPrivilege（SACL 权限），至少验证阶段 1 批量枚举与进度起始上报已正常触发
                    Require(captureProgress.Count >= 1 && captureProgress[0].Total == 7,
                        $"非管理员态阶段 1 批量枚举应先统计出 7 个条目，实际 count={captureProgress.Count}");
                }
            }
            finally
            {
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
            }
        });

        await test("OwnedProcessJob-oem-decode-no-robocopy-mojibake", async () =>
        {
            // 模拟带假 FF FE BOM 的 OEM 字节流（此前 robocopy /UNICODE 重定向 bug）
            byte[] fakeBomPlusAscii = [0xFF, 0xFE, (byte)'R', (byte)'O', (byte)'B', (byte)'O', (byte)'C', (byte)'O', (byte)'P', (byte)'Y'];
            string decoded = OwnedProcessJob.DecodeOemLine(fakeBomPlusAscii, fakeBomPlusAscii.Length);
            Require(decoded == "ROBOCOPY", $"期望剥离假 BOM 后正确解码为 ROBOCOPY，实际为：{decoded}");

            // 验证中文 GBK/CP936 字节在中文 OEM 环境下解码无乱码（若当前系统 OEM 为 936）
            byte[] gbkTest = [0xB2, 0xE2, 0xCA, 0xD4, 0xD6, 0xD0, 0xCE, 0xC4]; // "测试中文" in GBK
            string decodedZh = OwnedProcessJob.DecodeOemLine(gbkTest, gbkTest.Length);
            Require(!decodedZh.Contains('\0') && decodedZh.Length > 0, $"OEM 解码不应包含 NUL 字符：{decodedZh}");

            // 真实调用 robocopy.exe /? 验证无 /UNICODE 时可读出干净标题且无乱码
            using var job = new OwnedProcessJob();
            job.Start(Path.Combine(Environment.SystemDirectory, "robocopy.exe"), ["/?"], Path.GetTempPath(), encoding: null);
            var lines = new List<string>();
            Task drain = Task.Run(async () =>
            {
                await foreach (string line in OwnedProcessJob.ReadOemLinesAsync(job.OutputStream, CancellationToken.None))
                {
                    lines.Add(line);
                }
            });
            job.Resume();
            await Task.WhenAll(drain, job.WaitForExitAsync(CancellationToken.None));
            Require(lines.Any(l => l.Contains("ROBOCOPY", StringComparison.OrdinalIgnoreCase)),
                "真实 robocopy stdout 未正确解码出 ROBOCOPY 标题行");
            Require(!lines.Any(l => l.Contains("侠征佃奐") || l.Contains('\0')),
                "robocopy stdout 仍然出现 UTF-16LE 错位乱码或 NUL");
        });

        await test("FileStatsService-batched-scan-and-inspect-summary", async () =>
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "dmt_stats_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(tempRoot, "a", "b"));
                File.WriteAllBytes(Path.Combine(tempRoot, "f1.bin"), new byte[1234]);
                File.WriteAllBytes(Path.Combine(tempRoot, "a", "b", "f2.bin"), new byte[5678]);

                FileStats stats = await FileStatsService.ScanDirectoryAsync(tempRoot, largeFileThresholdBytes: 4096);
                Require(stats.TotalFiles == 2 && stats.TotalBytes == 1234 + 5678 && stats.LargeFiles == 1,
                    $"ScanDirectoryAsync 统计错误：{stats.TotalFiles}/{stats.TotalBytes}/{stats.LargeFiles}");

                long size = FileStatsService.GetDirectorySize(tempRoot);
                Require(size == 1234 + 5678, $"GetDirectorySize 错误：{size}");

                FileStatsService.DirectoryInspectionSummary summary = FileStatsService.InspectDirectorySummary(tempRoot);
                Require(summary.Files == 2 && summary.Directories == 2 && summary.LogicalBytes == 1234 + 5678 && summary.Errors.Length == 0,
                    $"InspectDirectorySummary 错误：{summary}");
            }
            finally
            {
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
            }
        });

        await test("DiskScanBatchExecutionView-four-step-progress-bars-mapping", () =>
        {
            Exception? staError = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var vm = new DiskScanViewModel();
                    var view = new DiskScanBatchExecutionView { DataContext = vm };
                    Require(view is not null, "DiskScanBatchExecutionView 应成功创建");

                    var method = typeof(DiskScanViewModel).GetMethod(
                        "UpdateExecutionMetricsAndSteps",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        ?? throw new InvalidOperationException("找不到 UpdateExecutionMetricsAndSteps");

                    // 1. 进入复制采样（50%）应高亮第 2 步而非第 3 步
                    var copyProgress = new BatchItemProgress(0, 1, Guid.NewGuid(), @"C:\TestSrc", @"D:\TestDst",
                        new MigrationProgress
                        {
                            Stage = MigrationStage.Copying,
                            CopyPhase = CopyPhase.Sampling,
                            CurrentPhase = 2,
                            PercentComplete = 47.5,
                            StagePercent = 54.0,
                            CopiedBytes = 50_000_000,
                            TotalBytes = 100_000_000,
                            SpeedBytesPerSecond = 25_000_000
                        },
                        BatchPlanItemStatus.Running,
                        "复制文件");
                    method.Invoke(vm, [copyProgress]);
                    Require(vm.ExecStep1State == 2 && vm.ExecStep1Percent == 100, "复制阶段第 1 步应已完成(100%)");
                    Require(vm.ExecStep2State == 1 && vm.ExecStep2Percent == 54.0, $"复制阶段第 2 步应为进行中 54%，实际 state={vm.ExecStep2State}, pct={vm.ExecStep2Percent}");
                    Require(vm.ExecStep2StateTag == "1", "第 2 步 StateTag 应为 \"1\"");
                    Require(vm.ExecStep3State == 0 && vm.ExecStep3Percent == 0, "复制阶段第 3 步不应提前显示核对中");

                    // 2. 进入完整性核对（60%）应把第 2 步置 100%，第 3 步显示 60% 和实时计数
                    var verifyProgress = new BatchItemProgress(0, 1, Guid.NewGuid(), @"C:\TestSrc", @"D:\TestDst",
                        new MigrationProgress
                        {
                            Stage = MigrationStage.Copying,
                            CopyPhase = CopyPhase.Verifying,
                            CurrentPhase = 3,
                            PercentComplete = 87.8,
                            StagePercent = 60.0,
                            ProcessedItems = 600,
                            TotalItems = 1000,
                            CopiedBytes = 100_000_000,
                            TotalBytes = 100_000_000
                        },
                        BatchPlanItemStatus.Running,
                        "完整性核对");
                    method.Invoke(vm, [verifyProgress]);
                    Require(vm.ExecStep2State == 2 && vm.ExecStep2Percent == 100, "核对阶段第 2 步应 100% 完成");
                    Require(vm.ExecStep3State == 1 && vm.ExecStep3Percent == 60.0 && vm.ExecStep3Note.Contains("600/1,000"),
                        $"核对阶段第 3 步应显示进度与计数，实际 state={vm.ExecStep3State}, pct={vm.ExecStep3Percent}, note={vm.ExecStep3Note}");

                    // 3. 改名建链阶段（TotalBytes=0）不应把已复制数据清零
                    string copiedBeforeSwitch = vm.ActiveCopiedText;
                    var switchProgress = new BatchItemProgress(0, 1, Guid.NewGuid(), @"C:\TestSrc", @"D:\TestDst",
                        new MigrationProgress
                        {
                            Stage = MigrationStage.SourceRenamed,
                            CopyPhase = null,
                            CurrentPhase = 4,
                            PercentComplete = 96.0,
                            StagePercent = 55.0
                        },
                        BatchPlanItemStatus.Running,
                        "改名保留");
                    method.Invoke(vm, [switchProgress]);
                    Require(vm.ActiveCopiedText == copiedBeforeSwitch, $"切换阶段不应清空已复制数据（原={copiedBeforeSwitch}，现={vm.ActiveCopiedText}）");
                    Require(vm.ExecStep3State == 2 && vm.ExecStep3Percent == 100, "切换阶段第 3 步应 100% 完成");
                    Require(vm.ExecStep4State == 1 && vm.ExecStep4Percent == 55.0, "切换阶段第 4 步应为进行中 55%");
                }
                catch (Exception ex) { staError = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (staError is not null) throw new InvalidOperationException("STA UI 验证失败", staError);
            return Task.CompletedTask;
        });

        await test("UiLogBatcher-caps-high-throughput-robocopy-logs", () =>
        {
            var logs = new System.Collections.ObjectModel.ObservableCollection<string>();
            var batcher = new MoveWithSymlinkWPF.Helpers.UiLogBatcher(logs, maxLines: 500, flushIntervalMs: 20, useUiDispatcher: false);
            for (int i = 0; i < 6000; i++)
            {
                batcher.Enqueue($"[{i:D5}] [Robocopy-还原] 新文件 data_{i}.ts");
            }
            batcher.FlushNow();
            Require(logs.Count == 500, $"批处理缓冲器应将 6000 条高频日志限制为最近 500 条，实际 {logs.Count}");
            Require(logs[0].StartsWith("[05500]") && logs[^1].StartsWith("[05999]"),
                $"批处理缓冲器应保留最新尾部日志，实际首={logs[0]}，尾={logs[^1]}");
            return Task.CompletedTask;
        });

        await test("HoldConfirmButton-direct-click-invokes-command", () =>
        {
            Exception? staError = null;
            var thread = new Thread(() =>
            {
                try
                {
                    bool invoked = false;
                    var btn = new MoveWithSymlinkWPF.Controls.HoldConfirmButton
                    {
                        IsHoldRequired = false,
                        Label = "确认并进入第二次确认（尚不删除）",
                        Width = 220,
                        Height = 34
                    };
                    btn.Measure(new System.Windows.Size(220, 34));
                    btn.Arrange(new System.Windows.Rect(0, 0, 220, 34));
                    btn.Confirmed += (_, _) => invoked = true;

                    // 模拟鼠标按下后，即使 ReleaseMouseCapture 同步触发 OnLostMouseCapture，单击仍应成功触发确认
                    var downField = typeof(MoveWithSymlinkWPF.Controls.HoldConfirmButton)
                        .GetField("_isDirectPressActive", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    downField.SetValue(btn, true);

                    var upMethod = typeof(MoveWithSymlinkWPF.Controls.HoldConfirmButton)
                        .GetMethod("OnMouseLeftButtonUp", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    var mouseArgs = new System.Windows.Input.MouseButtonEventArgs(
                        System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                    {
                        RoutedEvent = System.Windows.UIElement.MouseLeftButtonUpEvent
                    };
                    upMethod.Invoke(btn, [mouseArgs]);

                    Require(invoked, "IsHoldRequired=false 时单击松手必须触发 Confirmed/Command");
                }
                catch (Exception ex) { staError = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (staError is not null) throw new InvalidOperationException("HoldConfirmButton 单击测试失败", staError);
            return Task.CompletedTask;
        });

        await test("BackupConfirmation-single-step-plan-and-nonblocking-exit", () =>
        {
            var record = new MigrationTransactionRecord
            {
                Mode = MigrationMode.Migrate,
                SourcePath = @"C:\DemoSrc",
                TargetPath = @"D:\DemoDst",
                BackupPath = @"C:\DemoSrc.bak_00000000-0000-0000-0000-000000000001",
                Stage = MigrationStage.AwaitingUserVerification,
                VerificationSummary = new VerificationSummary { Mode = VerificationMode.Basic, IsMatch = true }
            };
            var permReq = new BackupDeletionRequest { RequestId = Guid.NewGuid(), TransactionId = record.TransactionId, Mode = BackupDeletionMode.Permanent };
            var recycleReq = new BackupDeletionRequest { RequestId = Guid.NewGuid(), TransactionId = record.TransactionId, Mode = BackupDeletionMode.Recycle };

            var permVm = new BackupConfirmationViewModel(record, permReq, ConfirmationStep.Second);
            Require(permVm.Title == "确认永久删除原始备份", $"永久删除单步弹窗标题不符：{permVm.Title}");
            Require(permVm.NeedsName && permVm.ConfirmRequiresHold && !permVm.CanTriggerConfirm,
                "永久删除单步弹窗必须要求勾选核对并长按 1.5s");
            permVm.IsAcknowledged = true;
            Require(permVm.CanTriggerConfirm, "勾选后应允许长按确认");

            var recycleVm = new BackupConfirmationViewModel(record, recycleReq, ConfirmationStep.Second);
            Require(recycleVm.Title == "确认移入回收站", $"移入回收站单步弹窗标题不符：{recycleVm.Title}");
            Require(!recycleVm.NeedsName && !recycleVm.ConfirmRequiresHold && recycleVm.CanTriggerConfirm,
                "移入回收站单步弹窗应允许直接单击确认");

            return Task.CompletedTask;
        });

        await test("SupersededMigrationBackup-inherits-restore-verification-and-unblocks-cleanup", () =>
        {
            var targetId = new DirectoryIdentity(@"\\?\Volume{11111111-1111-1111-1111-111111111111}\", 123, 999, false, true);
            var restoredStagingId = new DirectoryIdentity(@"\\?\Volume{22222222-2222-2222-2222-222222222222}\", 456, 888, false, true);
            var backupId = new DirectoryIdentity(@"\\?\Volume{22222222-2222-2222-2222-222222222222}\", 456, 777, false, true);

            var oldMigrate = new MigrationTransactionRecord
            {
                TransactionId = Guid.NewGuid(),
                Mode = MigrationMode.Migrate,
                Stage = MigrationStage.AwaitingUserVerification,
                SourcePath = @"C:\.github-kb",
                TargetPath = @"D:\MigratedData\C_Drive\.github-kb",
                BackupPath = @"C:\.github-kb.bak_old",
                TargetIdentity = targetId,
                BackupIdentity = backupId,
                BackupState = BackupState.RetainedUnverified,
                UserVerifiedAtUtc = null,
                VerificationSummary = new VerificationSummary { Mode = VerificationMode.Basic, IsMatch = true }
            };

            var restoreUnverified = new MigrationTransactionRecord
            {
                TransactionId = Guid.NewGuid(),
                Mode = MigrationMode.Restore,
                Stage = MigrationStage.AwaitingUserVerification,
                SourcePath = @"C:\.github-kb",
                TargetPath = @"D:\MigratedData\C_Drive\.github-kb",
                BackupPath = @"D:\MigratedData\C_Drive\.github-kb.bak_restore",
                TargetIdentity = targetId,
                StagingIdentity = restoredStagingId,
                BackupIdentity = targetId,
                BackupState = BackupState.RetainedUnverified,
                UserVerifiedAtUtc = null,
                VerificationSummary = new VerificationSummary { Mode = VerificationMode.Basic, IsMatch = true }
            };

            // 1. 能按物理 TargetIdentity 精准识别替代还原事务
            var found = BackupManagementService.FindSupersedingRestore(oldMigrate, [oldMigrate, restoreUnverified]);
            Require(found?.TransactionId == restoreUnverified.TransactionId, "应识别到对应的已完成还原事务");
            Require(!BackupManagementService.IsEffectiveUserVerified(oldMigrate, found), "还原未验证前旧迁移不应视作已验证");

            var pendingBefore = MoveWithSymlinkWPF.Helpers.UnverifiedExitConfirmation.SelectPendingUnverified(
                [oldMigrate, restoreUnverified], directoryExists: _ => true);
            Require(pendingBefore.Length == 2, $"还原未验证时应有 2 条待验证，实际 {pendingBefore.Length}");

            // 2. 还原确认已验证后，旧迁移记录自动继承已验证态并从「待验证」移出，直接可清理旧备份
            var restoreVerified = restoreUnverified with { UserVerifiedAtUtc = DateTimeOffset.UtcNow, BackupState = BackupState.UserVerified };
            var foundVerified = BackupManagementService.FindSupersedingRestore(oldMigrate, [oldMigrate, restoreVerified]);
            Require(BackupManagementService.IsEffectiveUserVerified(oldMigrate, foundVerified), "还原已验证后旧迁移应直接允许清理备份");

            var pendingAfter = MoveWithSymlinkWPF.Helpers.UnverifiedExitConfirmation.SelectPendingUnverified(
                [oldMigrate, restoreVerified], directoryExists: _ => true);
            Require(pendingAfter.Length == 0, $"还原已验证后不应再挂起旧迁移为待验证，实际 {pendingAfter.Length}");

            return Task.CompletedTask;
        });

        await test("GlobalBackupItemView-processed-and-partial-states-disable-verify-dialog-and-show-stamp", () =>
        {
            var targetId = new DirectoryIdentity(@"\\?\Volume{11111111-1111-1111-1111-111111111111}\", 123, 999, false, true);
            var restoredStagingId = new DirectoryIdentity(@"\\?\Volume{22222222-2222-2222-2222-222222222222}\", 456, 888, false, true);
            var backupId = new DirectoryIdentity(@"\\?\Volume{22222222-2222-2222-2222-222222222222}\", 456, 777, false, true);

            var restoreVerified = new MigrationTransactionRecord
            {
                TransactionId = Guid.NewGuid(),
                Mode = MigrationMode.Restore,
                Stage = MigrationStage.AwaitingUserVerification,
                SourcePath = @"C:\.github-kb",
                TargetPath = @"D:\MigratedData\C_Drive\.github-kb",
                BackupPath = @"D:\MigratedData\C_Drive\.github-kb.bak_restore",
                TargetIdentity = targetId,
                StagingIdentity = restoredStagingId,
                BackupIdentity = targetId,
                BackupManifestDigest = "digest-restore",
                BackupState = BackupState.UserVerified,
                UserVerifiedAtUtc = DateTimeOffset.UtcNow,
                VerificationSummary = new VerificationSummary { Mode = VerificationMode.Basic, IsMatch = true }
            };

            var baseSupersededMigrate = new MigrationTransactionRecord
            {
                TransactionId = Guid.NewGuid(),
                Mode = MigrationMode.Migrate,
                Stage = MigrationStage.AwaitingUserVerification,
                SourcePath = @"C:\.github-kb",
                TargetPath = @"D:\MigratedData\C_Drive\.github-kb",
                BackupPath = @"C:\.github-kb.bak_old",
                TargetIdentity = targetId,
                BackupIdentity = backupId,
                BackupManifestDigest = "digest-old",
                UserVerifiedAtUtc = DateTimeOffset.UtcNow,
                VerificationSummary = new VerificationSummary { Mode = VerificationMode.Basic, IsMatch = true }
            };

            // 1. 已永久删除（含已被还原替代的历史记录）：不能再打开验证与处理弹框、隐藏按钮、展示绿色「已处理」印章
            var deletedRecord = baseSupersededMigrate with { BackupState = BackupState.Deleted };
            var deletedVm = GlobalBackupViewModel.MapRecord(deletedRecord, [deletedRecord, restoreVerified], false, _ => false, _ => false);
            Require(deletedVm.IsProcessed, "Deleted 应标记为 IsProcessed");
            Require(!deletedVm.CanOpenVerifyDialog && !deletedVm.ShowVerifyActionButton && !deletedVm.CanCleanBackup,
                "已删除备份不应允许再次打开验证与处理备份弹框或计入可清理");
            Require(deletedVm.ShowStatusStamp && deletedVm.StatusStampTitle == "已 处 理" && deletedVm.StatusStampSubText == "已永久删除",
                $"已删除印章文案不符：{deletedVm.StatusStampTitle} / {deletedVm.StatusStampSubText}");
            Require(deletedVm.StageLabel == "已处理", $"已删除阶段徽章应为「已处理」，实际为：{deletedVm.StageLabel}");

            // 2. 已移入回收站：同样禁用弹框并显示「已移入回收站」印章
            var recycledRecord = restoreVerified with { BackupState = BackupState.Recycled };
            var recycledVm = GlobalBackupViewModel.MapRecord(recycledRecord, [recycledRecord], false, _ => false, _ => false);
            Require(recycledVm.IsProcessed && !recycledVm.CanOpenVerifyDialog && !recycledVm.ShowVerifyActionButton,
                "已回收备份不应允许再次打开验证与处理备份弹框");
            Require(recycledVm.ShowStatusStamp && recycledVm.StatusStampSubText == "已移入回收站",
                $"已回收印章副文案不符：{recycledVm.StatusStampSubText}");

            // 3. 部分删除（磁盘仍有残留目录且已验证）：不再误标「已还原 · 可清理」、不计入可清理，但展示「部分处理」印章并提供「继续处理」按钮
            var partialRecord = baseSupersededMigrate with { BackupState = BackupState.PartiallyDeleted };
            var partialVm = GlobalBackupViewModel.MapRecord(partialRecord, [partialRecord, restoreVerified], false, _ => true, _ => false);
            Require(!partialVm.IsProcessed && partialVm.IsPartiallyDeleted, "PartiallyDeleted 应准确区分状态");
            Require(partialVm.CanContinuePartialCleanup && partialVm.CanOpenVerifyDialog && partialVm.ShowVerifyActionButton && !partialVm.CanCleanBackup,
                "仍有残留备份的部分删除记录应允许点击「继续处理」但不应计入常规可清理");
            Require(partialVm.VerifyActionButtonText == "继续处理", $"部分删除按钮文案应为「继续处理」，实际为：{partialVm.VerifyActionButtonText}");
            Require(partialVm.StageLabel == "部分删除 · 待核对", $"部分删除阶段徽章不应误标为可清理，实际为：{partialVm.StageLabel}");
            Require(partialVm.ShowStatusStamp && partialVm.StatusStampTitle == "部分处理",
                $"部分删除印章文案不符：{partialVm.StatusStampTitle}");

            // 3b. 部分删除且磁盘已无残留备份目录：不再展示「继续处理」按钮
            var partialGoneVm = GlobalBackupViewModel.MapRecord(partialRecord, [partialRecord, restoreVerified], false, _ => false, _ => false);
            Require(!partialGoneVm.CanContinuePartialCleanup && !partialGoneVm.CanOpenVerifyDialog && !partialGoneVm.ShowVerifyActionButton,
                "磁盘已无残留目录的部分删除记录不应继续开放处理按钮");

            // 3c. 部分删除续清理确认窗文案与范围子集核验（拒绝未知新增文件）
            var partialPermReq = new BackupDeletionRequest { RequestId = Guid.NewGuid(), TransactionId = partialRecord.TransactionId, Mode = BackupDeletionMode.Permanent };
            var partialConfirmVm = new BackupConfirmationViewModel(partialRecord, partialPermReq, ConfirmationStep.Second);
            Require(partialConfirmVm.Title == "继续永久删除剩余备份", $"部分删除续清理弹窗标题不符：{partialConfirmVm.Title}");

            var dummyIdentity = new DirectoryIdentity(@"\\?\Volume{22222222-2222-2222-2222-222222222222}\", 456, 777, false, true);
            var dummyFileId = new DirectoryIdentity(@"\\?\Volume{22222222-2222-2222-2222-222222222222}\", 456, 778, false, false);
            var partialWithHistory = partialRecord with
            {
                LastDeletionResult = new BackupDeletionResult
                {
                    RequestId = Guid.NewGuid(),
                    TransactionId = partialRecord.TransactionId,
                    Status = BackupDeletionStatus.Partial,
                    Items =
                    [
                        new BackupDeletionItem(@"C:\.github-kb.bak_old", BackupItemOutcome.Retained),
                        new BackupDeletionItem(@"C:\.github-kb.bak_old\.git\objects\pack\a.idx", BackupItemOutcome.Failed, "ReadOnly")
                    ]
                }
            };
            var validSubsetManifest = new FileManifest(
                @"C:\.github-kb.bak_old",
                dummyIdentity,
                VerificationMode.Basic,
                new Dictionary<string, FileManifestEntry>(StringComparer.OrdinalIgnoreCase)
                {
                    [""] = new FileManifestEntry("", true, 0, DateTime.UnixEpoch, FileAttributes.Directory, "", [], null, dummyIdentity, 1),
                    [@".git\objects\pack\a.idx"] = new FileManifestEntry(@".git\objects\pack\a.idx", false, 16, DateTime.UnixEpoch, FileAttributes.ReadOnly, "", [], null, dummyFileId, 1)
                });
            BackupManagementService.RequireRemainingSubsetOfPartialHistory(partialWithHistory, validSubsetManifest);

            var foreignFileManifest = new FileManifest(
                @"C:\.github-kb.bak_old",
                dummyIdentity,
                VerificationMode.Basic,
                new Dictionary<string, FileManifestEntry>(StringComparer.OrdinalIgnoreCase)
                {
                    [""] = new FileManifestEntry("", true, 0, DateTime.UnixEpoch, FileAttributes.Directory, "", [], null, dummyIdentity, 1),
                    ["unexpected_new.txt"] = new FileManifestEntry("unexpected_new.txt", false, 16, DateTime.UnixEpoch, FileAttributes.Normal, "", [], null, dummyFileId, 1)
                });
            bool rejectedForeign = false;
            try { BackupManagementService.RequireRemainingSubsetOfPartialHistory(partialWithHistory, foreignFileManifest); }
            catch (IOException) { rejectedForeign = true; }
            Require(rejectedForeign, "部分删除续清理必须拒绝备份目录中未登记的新增文件");

            // 4. 活跃可清理备份（被还原替代且原备份完整保留）：仍允许打开验证与处理备份弹框并计入可清理
            var cleanableRecord = baseSupersededMigrate with { BackupState = BackupState.RetainedUnverified, UserVerifiedAtUtc = null };
            var cleanableVm = GlobalBackupViewModel.MapRecord(cleanableRecord, [cleanableRecord, restoreVerified], false, _ => true, _ => false);
            Require(cleanableVm.CanOpenVerifyDialog && cleanableVm.ShowVerifyActionButton && cleanableVm.CanCleanBackup && !cleanableVm.ShowStatusStamp,
                "有效待清理备份应继续允许打开验证与处理备份弹框");
            Require(cleanableVm.StageLabel == "已还原 · 可清理", $"待清理阶段徽章不符：{cleanableVm.StageLabel}");

            return Task.CompletedTask;
        });

        await test("BackupManagementService-readonly-file-and-dir-delete-succeeds", () =>
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "dmt_ro_delete_" + Guid.NewGuid().ToString("N"));
            string gitDir = Path.Combine(tempRoot, ".git", "objects", "pack");
            string roFile = Path.Combine(gitDir, "pack-demo.idx");
            try
            {
                Directory.CreateDirectory(gitDir);
                File.WriteAllText(roFile, "readonly git pack index");
                File.SetAttributes(roFile, FileAttributes.ReadOnly);
                File.SetAttributes(gitDir, File.GetAttributes(gitDir) | FileAttributes.ReadOnly);

                // 直接验证句柄级只读删除逻辑（模拟 DeleteEntryAsync 对 .git 只读对象的删除）
                var openMethod = typeof(BackupManagementService).GetMethod(
                    "OpenGuard",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("找不到 BackupManagementService.OpenGuard");

                var service = new BackupManagementService();
                var idSvc = new PathIdentityService();

                var fileId = idSvc.ReadEntry(roFile, followLink: false);
                using (var fileHandle = (Microsoft.Win32.SafeHandles.SafeFileHandle)openMethod.Invoke(service, [roFile, fileId, true, true])!)
                {
                    BackupManagementService.MarkHandleForDeletion(fileHandle, roFile, File.GetAttributes(roFile));
                }
                Require(!File.Exists(roFile), "只读文件应可通过已核对句柄成功删除");

                var dirId = idSvc.ReadEntry(gitDir, followLink: false);
                using (var dirHandle = (Microsoft.Win32.SafeHandles.SafeFileHandle)openMethod.Invoke(service, [gitDir, dirId, true, true])!)
                {
                    BackupManagementService.MarkHandleForDeletion(dirHandle, gitDir, File.GetAttributes(gitDir));
                }
                Require(!Directory.Exists(gitDir), "只读空目录应可通过已核对句柄成功删除");

                // 批量并发验证 OpenGuardDirect + ReadMetadataFromHandle + MarkHandleForDeletion（含只读文件）
                string batchDir = Path.Combine(tempRoot, "batch_ro");
                Directory.CreateDirectory(batchDir);
                var batchRootId = idSvc.ReadDirectory(batchDir, false);
                var openDirectMethod = typeof(BackupManagementService).GetMethod(
                    "OpenGuardDirect",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("找不到 BackupManagementService.OpenGuardDirect");

                var batchFiles = new List<(string Path, DirectoryIdentity Id, bool ReadOnly)>(48);
                for (int i = 0; i < 48; i++)
                {
                    string f = Path.Combine(batchDir, $"item_{i:D3}.idx");
                    File.WriteAllText(f, $"payload-{i}");
                    bool ro = i % 2 == 0;
                    if (ro) File.SetAttributes(f, FileAttributes.ReadOnly);
                    var (id, _, _, _, _) = idSvc.ReadDirectMetadataWithLinkCount(f, batchRootId.VolumeGuid, batchRootId.VolumeSerial, false);
                    batchFiles.Add((f, id, ro));
                }

                Parallel.ForEach(batchFiles, new ParallelOptions { MaxDegreeOfParallelism = 4 }, item =>
                {
                    using var h = (Microsoft.Win32.SafeHandles.SafeFileHandle)openDirectMethod.Invoke(
                        service, [item.Path, item.Id, batchRootId, true, item.ReadOnly])!;
                    var (handleId, _, attrs, len, _) = idSvc.ReadMetadataFromHandle(
                        h, item.Path, batchRootId.VolumeGuid, batchRootId.VolumeSerial, false);
                    Require(handleId == item.Id && len > 0, $"句柄元数据校验不一致：{item.Path}");
                    BackupManagementService.MarkHandleForDeletion(h, item.Path, attrs);
                });
                Require(Directory.GetFiles(batchDir).Length == 0, "并发句柄级删除应清空全部 48 个普通与只读文件");
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    foreach (string f in Directory.EnumerateFiles(tempRoot, "*", SearchOption.AllDirectories))
                    {
                        try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                    }
                    try { Directory.Delete(tempRoot, recursive: true); } catch { }
                }
            }

            return Task.CompletedTask;
        });

        await test("SafeFileOperations-shared-primitives-readonly-parallel-delete-and-ancestor-cache", async () =>
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "dmt_safe_ops_" + Guid.NewGuid().ToString("N"));
            string treeRoot = Path.Combine(tempRoot, "nested_tree");
            string subDir = Path.Combine(treeRoot, "a", "b");
            string qRoot = Path.Combine(tempRoot, "quarantine_root");
            string restoreSrc = Path.Combine(tempRoot, "restore_src");
            try
            {
                Directory.CreateDirectory(subDir);
                for (int i = 0; i < 64; i++)
                {
                    string f = Path.Combine(subDir, $"f_{i:D3}.dat");
                    File.WriteAllText(f, $"content-{i}");
                    if (i % 2 == 0) File.SetAttributes(f, FileAttributes.ReadOnly);
                }
                File.SetAttributes(subDir, File.GetAttributes(subDir) | FileAttributes.ReadOnly);

                // 1. DeleteTreeNoReparseFollow 并发清理 64 个混合普通/只读文件与只读目录
                SafeFileOperations.DeleteTreeNoReparseFollow(treeRoot, maxWorkers: 4);
                Require(!Directory.Exists(treeRoot), "DeleteTreeNoReparseFollow 应完整删除含只读文件与只读目录的子树");

                // 2. HasReparsePointInExistingAncestorsCached 命中缓存且正确识别普通路径
                var idSvc = new PathIdentityService();
                var cache = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                Directory.CreateDirectory(restoreSrc);
                Require(!SafeFileOperations.HasReparsePointInExistingAncestorsCached(idSvc, restoreSrc, cache),
                    "普通目录不应误判为重解析点祖先");
                Require(cache.ContainsKey(PathIdentityService.Normalize(restoreSrc)),
                    "祖先链核验后应缓存规范路径结果");

                // 3. QuarantineStore 并发恢复 + 并发永久删除（40 个混合只读/普通文件）
                var items = new List<(string FullPath, long SizeBytes, bool IsDirectory, ulong FileId)>(40);
                for (int i = 0; i < 40; i++)
                {
                    string f = Path.Combine(restoreSrc, $"q_{i:D2}.tmp");
                    File.WriteAllText(f, $"qdata-{i}");
                    if (i % 3 == 0) File.SetAttributes(f, FileAttributes.ReadOnly);
                    items.Add((f, 8, false, 0));
                }

                var store = new MigrationCore.Services.Cleanup.QuarantineStore(idSvc, qRoot);
                var (batch, moved, moveFailed, _, _) = await store.QuarantineItemsSameVolumeAsync(
                    "批量测试", restoreSrc, "test-rule", false, items);
                Require(batch is not null && moved == 40 && moveFailed == 0,
                    $"隔离入库应全部成功，实际 moved={moved}, failed={moveFailed}");

                var restoreRes = await store.RestoreBatchAsync(batch!, allowConflictSuffix: false);
                Require(restoreRes.Succeeded && restoreRes.RestoredCount == 40 && restoreRes.SkippedOrFailedCount == 0,
                    $"并发隔离恢复应全部成功：{restoreRes.Message}");

                // 再次隔离后测试并发永久删除（含只读文件）
                var (batch2, moved2, _, _, _) = await store.QuarantineItemsSameVolumeAsync(
                    "批量删除测试", restoreSrc, "test-rule", false, items);
                Require(batch2 is not null && moved2 == 40, "二次隔离入库失败");

                var delRes = await store.PermanentlyDeleteBatchAsync(batch2!, MigrationCore.Services.Cleanup.QuarantineStore.DeleteConfirmationPhrase);
                Require(delRes.FullyDeleted && delRes.DeletedEntryCount == 40 && delRes.FailedEntryCount == 0,
                    $"并发隔离永久删除应全部成功：{delRes.Message}");
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    try { SafeFileOperations.DeleteTreeNoReparseFollow(tempRoot, maxWorkers: 2); } catch { }
                }
            }
        });

        await test("DirectoryMoveHelper-retries-transient-access-denied-and-diagnoses-persistent-lock", async () =>
        {
            // 1. 瞬时 UnauthorizedAccessException 应在重试后成功，且每次重试前调用 beforeAttempt
            int attempts = 0;
            int beforeChecks = 0;
            var retryLogs = new List<string>();
            await DirectoryMoveHelper.MoveWithRetryAsync(
                @"D:\Fake\..staging.copy_1",
                @"D:\Fake\.staging",
                beforeAttempt: () => beforeChecks++,
                onRetryLog: msg => retryLogs.Add(msg),
                cancellationToken: CancellationToken.None,
                maxAttempts: 5,
                backoffDelaysMs: [10, 10, 10, 10],
                moveAction: (_, _) =>
                {
                    attempts++;
                    if (attempts < 3) throw new UnauthorizedAccessException("Access to the path is denied.");
                });
            Require(attempts == 3 && beforeChecks == 3 && retryLogs.Count == 2,
                $"瞬时拒绝应重试至第 3 次成功，实际 attempts={attempts}, checks={beforeChecks}, logs={retryLogs.Count}");

            // 2. 持续占用重试耗尽后，应保留 UnauthorizedAccessException 类型并附加占用进程诊断信息
            int failAttempts = 0;
            UnauthorizedAccessException? caught = null;
            try
            {
                await DirectoryMoveHelper.MoveWithRetryAsync(
                    @"D:\Fake\..staging.copy_2",
                    @"D:\Fake\.staging2",
                    maxAttempts: 3,
                    backoffDelaysMs: [10, 10],
                    moveAction: (_, _) =>
                    {
                        failAttempts++;
                        throw new UnauthorizedAccessException("Access to the path 'D:\\Fake\\..staging.copy_2' is denied.");
                    },
                    diagnoseLockAsync: (_, _) => Task.FromResult(new HandleDiagnosticResult(
                        HandleDiagnosticStatus.Found,
                        [new HandleHelper.HandleInfo { ProcessName = "MsMpEng.exe", ProcessId = 6516 }])));
            }
            catch (UnauthorizedAccessException ex)
            {
                caught = ex;
            }
            Require(failAttempts == 3 && caught is not null, "持续占用应重试满 3 次并抛出 UnauthorizedAccessException");
            Require(caught!.Message.Contains("MsMpEng.exe (PID: 6516)", StringComparison.Ordinal),
                $"异常消息应包含诊断出的占用进程，实际：{caught.Message}");

            // 3. 非瞬时错误（如 DirectoryNotFoundException）不应白等重试
            int notFoundAttempts = 0;
            bool threwNotFound = false;
            try
            {
                await DirectoryMoveHelper.MoveWithRetryAsync(
                    @"D:\Fake\Missing",
                    @"D:\Fake\Target",
                    maxAttempts: 5,
                    backoffDelaysMs: [10],
                    moveAction: (_, _) =>
                    {
                        notFoundAttempts++;
                        throw new DirectoryNotFoundException("missing");
                    });
            }
            catch (DirectoryNotFoundException)
            {
                threwNotFound = true;
            }
            Require(threwNotFound && notFoundAttempts == 1,
                $"DirectoryNotFoundException 不应重试，实际 attempts={notFoundAttempts}");
        });

        await test("DiskScanBatchExecutionView-promoting-failure-resume-ui-and-deferred-log-scroll", () =>
        {
            Exception? staError = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var vm = new DiskScanViewModel();
                    var view = new DiskScanBatchExecutionView { DataContext = vm };

                    // 1. 验证 Promoting 阶段失败时标红第 3 步而非倒退误标第 1 步
                    var method = typeof(DiskScanViewModel).GetMethod(
                        "UpdateExecutionMetricsAndSteps",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        ?? throw new InvalidOperationException("找不到 UpdateExecutionMetricsAndSteps");

                    var promotingProgress = new BatchItemProgress(0, 2, Guid.NewGuid(), @"C:\.github-kb", @"D:\MigratedData\.github-kb",
                        new MigrationProgress
                        {
                            Stage = MigrationStage.CopyVerified,
                            CopyPhase = CopyPhase.Promoting,
                            CurrentPhase = 3,
                            PercentComplete = 93.0,
                            StagePercent = 100.0,
                            CopiedBytes = 144_953_742,
                            TotalBytes = 144_953_742
                        },
                        BatchPlanItemStatus.Running,
                        "目标目录就位");
                    method.Invoke(vm, [promotingProgress]);
                    Require(vm.ExecStep1State == 2 && vm.ExecStep2State == 2 && vm.ExecStep3State == 1,
                        $"Promoting 阶段应保持 1/2 完成、3 进行中，实际 {vm.ExecStep1State}/{vm.ExecStep2State}/{vm.ExecStep3State}");

                    var failedProgress = new BatchItemProgress(0, 2, Guid.NewGuid(), @"C:\.github-kb", @"D:\MigratedData\.github-kb",
                        null, BatchPlanItemStatus.Failed, "Access denied");
                    method.Invoke(vm, [failedProgress]);
                    Require(vm.ExecStep1State == 2 && vm.ExecStep2State == 2 && vm.ExecStep3State == 3 && vm.ExecStep4State == 0,
                        $"Promoting 失败后应标红第 3 步且保留 1/2 绿灯，实际 {vm.ExecStep1State}/{vm.ExecStep2State}/{vm.ExecStep3State}/{vm.ExecStep4State}");

                    // 2. 验证继续剩余队列按钮状态与文案绑定
                    vm.RemainingBatchCount = 2;
                    vm.CanResumeRemainingBatch = true;
                    Require(vm.ResumeRemainingBatchButtonText == "继续剩余队列（2）",
                        $"继续按钮文案不符：{vm.ResumeRemainingBatchButtonText}");

                    // 3. 验证高频同步 Add 到 BatchLogs 不会在 CollectionChanged 中触发 ItemContainerGenerator.Verify() 崩溃
                    vm.ShowDetailedLogs = true;
                    view.Measure(new System.Windows.Size(900, 600));
                    view.Arrange(new System.Windows.Rect(0, 0, 900, 600));
                    for (int i = 0; i < 50; i++)
                    {
                        vm.BatchLogs.Add($"[01:16:52] [Robocopy-复制] line {i}");
                    }
                    Require(vm.BatchLogs.Count == 50, "批量写入日志后集合应完整包含 50 行");
                }
                catch (Exception ex) { staError = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (staError is not null) throw new InvalidOperationException("STA 批量执行与日志滚动回归验证失败", staError);
            return Task.CompletedTask;
        });

        await test("MigrationTransactionStore-close-stale-prepared-safe-guard", async () =>
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "dmt_stale_tx_" + Guid.NewGuid().ToString("N"));
            string txDir = Path.Combine(tempRoot, "Transactions");
            string srcDir = Path.Combine(tempRoot, "SrcFolder");
            string dstParent = Path.Combine(tempRoot, "DstParent");
            string dstDir = Path.Combine(dstParent, "SrcFolder");
            try
            {
                Directory.CreateDirectory(txDir);
                Directory.CreateDirectory(srcDir);
                Directory.CreateDirectory(dstParent);

                var idSvc = new PathIdentityService();
                var store = new MigrationTransactionStore(txDir);

                var staleRecord = await store.CreateAsync(new MigrationTransactionRecord
                {
                    TransactionId = Guid.NewGuid(),
                    Mode = MigrationMode.Migrate,
                    Stage = MigrationStage.Prepared,
                    SourcePath = srcDir,
                    TargetPath = dstDir,
                    SourceParentIdentity = idSvc.ReadDirectory(tempRoot, false),
                    TargetParentIdentity = idSvc.ReadDirectory(dstParent, false),
                    SourceIdentity = idSvc.ReadDirectory(srcDir, false),
                    ProbePath = srcDir + "_lock_test_probe"
                });

                Require(MigrationTransactionStore.IsStalePreparedCandidate(staleRecord),
                    "空 Prepared 事务应被识别为可安全关闭候选");

                // 1. 若 probe 路径在磁盘上仍存在，必须拒绝关闭
                Directory.CreateDirectory(staleRecord.ProbePath!);
                var refusedProbe = await store.CloseStalePreparedAsync(staleRecord.TransactionId);
                Require(!refusedProbe.Closed, "probe 路径仍存在时必须拒绝关闭残留事务");
                Directory.Delete(staleRecord.ProbePath!);

                // 2. 若已进入 Copying 阶段（非空 Prepared），IsStalePreparedCandidate 必须为 false 且拒绝关闭
                var copyingRecord = await store.CreateAsync(new MigrationTransactionRecord
                {
                    TransactionId = Guid.NewGuid(),
                    Mode = MigrationMode.Migrate,
                    Stage = MigrationStage.Copying,
                    SourcePath = Path.Combine(tempRoot, "SrcFolder"),
                    TargetPath = Path.Combine(dstParent, "OtherTarget"),
                    SourceParentIdentity = idSvc.ReadDirectory(tempRoot, false),
                    TargetParentIdentity = idSvc.ReadDirectory(dstParent, false),
                    SourceIdentity = idSvc.ReadDirectory(srcDir, false),
                    StagingPath = Path.Combine(dstParent, ".OtherTarget.copy_1")
                });
                // 注意：上面因为与 staleRecord 路径重叠会抛 IOException，改用独立目录验证 Copying 阶段拒绝
                Require(false, "不应到达此处");
            }
            catch (IOException)
            {
                // 预期重叠拦截；下面使用独立源目录测试 Copying 拒绝与空 Prepared 成功关闭
            }
            finally
            {
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
            }

            // 独立干净场景：验证空 Prepared 成功关闭 + 非 Prepared 拒绝关闭 + MigrationPlanService 标注 BlockingStalePreparedTransactionId
            string root2 = Path.Combine(Path.GetTempPath(), "dmt_stale_tx2_" + Guid.NewGuid().ToString("N"));
            string txDir2 = Path.Combine(root2, "Transactions");
            string srcA = Path.Combine(root2, "SrcA");
            string srcB = Path.Combine(root2, "SrcB");
            string dstParent2 = Path.Combine(root2, "Dst");
            string dstA = Path.Combine(dstParent2, "SrcA");
            string dstB = Path.Combine(dstParent2, "SrcB");
            try
            {
                Directory.CreateDirectory(txDir2);
                Directory.CreateDirectory(srcA);
                Directory.CreateDirectory(srcB);
                Directory.CreateDirectory(dstParent2);

                var idSvc = new PathIdentityService();
                var store = new MigrationTransactionStore(txDir2);

                var staleA = await store.CreateAsync(new MigrationTransactionRecord
                {
                    TransactionId = Guid.NewGuid(),
                    Mode = MigrationMode.Migrate,
                    Stage = MigrationStage.Prepared,
                    SourcePath = srcA,
                    TargetPath = dstA,
                    SourceParentIdentity = idSvc.ReadDirectory(root2, false),
                    TargetParentIdentity = idSvc.ReadDirectory(dstParent2, false),
                    SourceIdentity = idSvc.ReadDirectory(srcA, false),
                    ProbePath = srcA + "_lock_test_probe"
                });

                var copyingB = await store.CreateAsync(new MigrationTransactionRecord
                {
                    TransactionId = Guid.NewGuid(),
                    Mode = MigrationMode.Migrate,
                    Stage = MigrationStage.Copying,
                    SourcePath = srcB,
                    TargetPath = dstB,
                    SourceParentIdentity = idSvc.ReadDirectory(root2, false),
                    TargetParentIdentity = idSvc.ReadDirectory(dstParent2, false),
                    SourceIdentity = idSvc.ReadDirectory(srcB, false),
                    StagingPath = Path.Combine(dstParent2, ".SrcB.copy_test")
                });

                Require(!MigrationTransactionStore.IsStalePreparedCandidate(copyingB), "Copying 事务绝不能识别为空准备候选");
                var refuseCopying = await store.CloseStalePreparedAsync(copyingB.TransactionId);
                Require(!refuseCopying.Closed, "Copying 阶段事务必须拒绝自动关闭");

                // 核对 MigrationPlanService 对 staleA 标注 BlockingStalePreparedTransactionId，而对 copyingB 不标注
                var mockEnv = new MigrationCore.Services.Safety.SafetyPolicyEnvironment(
                    WindowsDirectories: [@"C:\Windows"],
                    ProgramFilesDirectories: [@"C:\Program Files", @"C:\Program Files (x86)"],
                    ProgramDataDirectories: [@"C:\ProgramData"],
                    UsersRoots: [@"C:\Users"],
                    UserProfileRoots: [@"C:\Users\Alice"],
                    AppDataRoots: [@"C:\Users\Alice\AppData", @"C:\Users\Alice\AppData\Local", @"C:\Users\Alice\AppData\Roaming", @"C:\Users\Alice\AppData\LocalLow"],
                    ToolAndStateDirectories: [@"D:\Tools\MoveFolder"],
                    IsFixedNtfsVolume: _ => true);
                var crossStale = staleA with { SourcePath = @"C:\UserData\SrcA", TargetPath = @"D:\MigratedData\SrcA" };
                var crossCopying = copyingB with { SourcePath = @"C:\UserData\SrcB", TargetPath = @"D:\MigratedData\SrcB" };
                var planSvc = new MigrationPlanService(environment: mockEnv);
                var frozen = planSvc.FreezeAndValidatePlan(
                    [
                        new MigrationPlanDraftItem(@"C:\UserData\SrcA", @"D:\MigratedData\SrcA", 1024, 4096, L3RiskAcknowledged: true),
                        new MigrationPlanDraftItem(@"C:\UserData\SrcB", @"D:\MigratedData\SrcB", 1024, 4096, L3RiskAcknowledged: true)
                    ],
                    VerificationMode.Basic,
                    checkFilesystem: false,
                    existingTransactions: [crossStale, crossCopying]);
                Require(frozen.Items[0].BlockingStalePreparedTransactionId == staleA.TransactionId,
                    $"空 Prepared 阻断项应携带可关闭事务 ID，实际：{frozen.Items[0].BlockingStalePreparedTransactionId}（reason={frozen.Items[0].BlockingReason}）");
                Require(frozen.Items[1].BlockingStalePreparedTransactionId is null,
                    "Copying 阻断项绝不能提供一键关闭残留事务入口");

                // probe 存在时拒绝，删除 probe 后成功关闭
                Directory.CreateDirectory(staleA.ProbePath!);
                Require(!(await store.CloseStalePreparedAsync(staleA.TransactionId)).Closed, "probe 存在时必须拒绝关闭");
                Directory.Delete(staleA.ProbePath!);

                var closedRes = await store.CloseStalePreparedAsync(staleA.TransactionId);
                Require(closedRes.Closed, $"空 Prepared 事务应成功关闭：{closedRes.Message}");

                var reloaded = await store.LoadAsync(staleA.TransactionId);
                Require(reloaded is not null && reloaded.Stage == MigrationStage.Failed && !reloaded.IsActive,
                    $"关闭后事务应变为 Failed 非活动状态，实际 stage={reloaded?.Stage}, active={reloaded?.IsActive}");
            }
            finally
            {
                if (Directory.Exists(root2)) Directory.Delete(root2, recursive: true);
            }
        });

        await test("DiskScanViewModel-prunes-completed-items-and-marks-tree-migrated-on-return", () =>
        {
            Exception? staError = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var vm = new DiskScanViewModel();
                    var rowDone = new ScanTreeRowItem
                    {
                        NodeId = 1,
                        IsDirectory = true,
                        Name = ".github-kb",
                        DisplayName = ".github-kb",
                        FullPath = @"C:\.github-kb",
                        AdmissionLevel = MigrationCore.Models.Safety.MigrationAdmissionLevel.ManualRiskConfirm,
                        IsInPlan = true
                    };
                    var rowFailed = new ScanTreeRowItem
                    {
                        NodeId = 2,
                        IsDirectory = true,
                        Name = "KuGou",
                        DisplayName = "KuGou",
                        FullPath = @"C:\KuGou",
                        AdmissionLevel = MigrationCore.Models.Safety.MigrationAdmissionLevel.ManualRiskConfirm,
                        IsInPlan = true
                    };
                    vm.VisibleTreeRows.Add(rowDone);
                    vm.VisibleTreeRows.Add(rowFailed);

                    vm.PlanItems.Add(new BatchPlanRowItem
                    {
                        SourcePath = @"C:\.github-kb",
                        TargetPath = @"D:\MigratedData\C_Drive\.github-kb",
                        ExecutionStatus = BatchPlanItemStatus.CompletedAwaitingVerification
                    });
                    vm.PlanItems.Add(new BatchPlanRowItem
                    {
                        SourcePath = @"C:\KuGou",
                        TargetPath = @"D:\MigratedData\C_Drive\KuGou",
                        ExecutionStatus = BatchPlanItemStatus.Failed
                    });

                    vm.PruneCompletedPlanItemsAndSyncTree();

                    Require(vm.PlanItems.Count == 1 && vm.PlanItems[0].SourcePath == @"C:\KuGou",
                        $"返回目录树后应自动移除已完成项、保留未完成项，实际 count={vm.PlanItems.Count}");
                    Require(!rowDone.IsInPlan && rowDone.IsMigratedInSession && !rowDone.CanToggleInPlan
                        && rowDone.LevelBadgeText == "已迁移·待验证",
                        $"已完成迁移目录行应取消勾选并标为已迁移·待验证，实际 inPlan={rowDone.IsInPlan}, migrated={rowDone.IsMigratedInSession}, badge={rowDone.LevelBadgeText}");
                    Require(rowFailed.IsInPlan && !rowFailed.IsMigratedInSession && rowFailed.CanToggleInPlan,
                        "失败未迁移目录行应保持勾选状态且允许重新勾选/重试");
                    Require(vm.GoToQueueButtonText == "前往迁移清单（1）",
                        $"底栏清单按钮计数应同步联动更新为 1，实际：{vm.GoToQueueButtonText}");

                    // 2. 模拟在「备份管理」完成全部 4 种生命周期流转并同步回目录树：
                    // (a) 迁移未验证 -> 已迁移·待验证（不可勾选）
                    var t0 = DateTimeOffset.UtcNow;
                    var migratedUnverified = new MigrationTransactionRecord
                    {
                        TransactionId = Guid.NewGuid(),
                        Mode = MigrationMode.Migrate,
                        Stage = MigrationStage.AwaitingUserVerification,
                        SourcePath = @"C:\.github-kb",
                        TargetPath = @"D:\MigratedData\C_Drive\.github-kb",
                        BackupPath = @"C:\.github-kb.bak_1",
                        BackupState = BackupState.RetainedUnverified,
                        UpdatedAtUtc = t0
                    };
                    vm.SyncMigratedPathStatesFromTransactions([migratedUnverified]);
                    Require(rowDone.MigratedState == TreeRowMigratedState.AwaitingVerification
                        && rowDone.LevelBadgeText == "已迁移·待验证" && !rowDone.CanToggleInPlan,
                        $"迁移未验证态异常：state={rowDone.MigratedState}, badge={rowDone.LevelBadgeText}");

                    // (b) 迁移已验证并删除备份 -> 已迁移（仍不可重复勾选）
                    var migratedCleaned = migratedUnverified with
                    {
                        UserVerifiedAtUtc = t0.AddMinutes(1),
                        BackupState = BackupState.Deleted,
                        UpdatedAtUtc = t0.AddMinutes(1)
                    };
                    vm.SyncMigratedPathStatesFromTransactions([migratedCleaned]);
                    Require(rowDone.MigratedState == TreeRowMigratedState.VerifiedOrCleaned
                        && rowDone.LevelBadgeText == "已迁移" && !rowDone.CanToggleInPlan,
                        $"迁移已清理备份态异常：state={rowDone.MigratedState}, badge={rowDone.LevelBadgeText}");

                    // (c) 已还原但目标盘还原备份未处理 -> 已还原·待验证（恢复可勾选再次迁移）
                    var restoredUnverified = new MigrationTransactionRecord
                    {
                        TransactionId = Guid.NewGuid(),
                        Mode = MigrationMode.Restore,
                        Stage = MigrationStage.AwaitingUserVerification,
                        SourcePath = @"C:\.github-kb",
                        TargetPath = @"D:\MigratedData\C_Drive\.github-kb",
                        BackupPath = @"D:\MigratedData\C_Drive\.github-kb.bak_2",
                        BackupState = BackupState.RetainedUnverified,
                        UpdatedAtUtc = t0.AddMinutes(2)
                    };
                    vm.SyncMigratedPathStatesFromTransactions([migratedCleaned, restoredUnverified]);
                    Require(rowDone.MigratedState == TreeRowMigratedState.RestoredAwaitingVerification
                        && rowDone.LevelBadgeText == "已还原·待验证" && rowDone.CanToggleInPlan,
                        $"还原未验证态异常：state={rowDone.MigratedState}, badge={rowDone.LevelBadgeText}, canToggle={rowDone.CanToggleInPlan}");

                    // (d) 已还原且还原备份已验证删除 -> 彻底恢复原 L3 正常可勾选状态
                    var restoredCleaned = restoredUnverified with
                    {
                        UserVerifiedAtUtc = t0.AddMinutes(3),
                        BackupState = BackupState.Recycled,
                        UpdatedAtUtc = t0.AddMinutes(3)
                    };
                    vm.SyncMigratedPathStatesFromTransactions([migratedCleaned, restoredCleaned]);
                    Require(rowDone.MigratedState == TreeRowMigratedState.None
                        && rowDone.LevelBadgeText == "L3 人工确认" && rowDone.CanToggleInPlan,
                        $"还原且清理备份后应恢复原准入等级：state={rowDone.MigratedState}, badge={rowDone.LevelBadgeText}");
                }
                catch (Exception ex) { staError = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (staError is not null) throw new InvalidOperationException("STA 迁移后返回目录树联动验证失败", staError);
            return Task.CompletedTask;
        });
    }
}

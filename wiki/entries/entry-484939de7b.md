---
title: 安全文件删除、恢复与 Shell 回收站共享原语及 NTFS 性能约束
mode: constraint
status: active
scope:
  - project
  - path:MigrationCore/Services/**
sources:
  - MigrationCore/Services/BackupManagementService.cs
  - MigrationCore/Services/Cleanup/CleanupChannelAExecutor.cs
  - MigrationCore/Services/Cleanup/CleanupOfficialApiHandlers.cs
  - MigrationCore/Services/Cleanup/QuarantineStore.cs
  - MigrationCore/Services/CopyVerificationService.cs
  - MigrationCore/Services/RecycleBinHelper.cs
  - MigrationCore/Services/SafeFileOperations.cs
  - MigrationCore/Services/CopyOperationExecutor.cs
  - MigrationCore/Services/DirectoryMoveHelper.cs
  - MigrationCore/Services/MigrationTransactionStore.cs
  - MigrationCore/Services/MigrationWorkflowHelper.cs
type: other
---

[2026-11-28 | directory-migration-tool 工作区治理沉淀] 全项目所有文件删除、隔离恢复、回收站、目录原子改名与句柄级核验路径必须遵守共享底层原语与 NTFS 高吞吐安全约束，禁止各服务各自复制粘贴底层文件操作：(1) 底层共享原语统一收口至 MigrationCore.Services.SafeFileOperations——存储介质与文件系统并发度策略统一调用 ResolveIoWorkerCount（NTFS SSD 2~6/8 线程、ReFS 温和并发、HDD 低并发）；单文件只读兼容删除统一调用 DeleteSingleFileHandlingReadOnly；防穿链递归删树统一调用 DeleteTreeNoReparseFollow（使用 FileSystemEnumerable 直接从 WIN32_FIND_DATA 读取属性、遇重解析点立即熔断、大目录叶文件并发删除并自动清理 ReadOnly）；批量恢复与清理的祖先链重解析点核验必须调用 HasReparsePointInExistingAncestorsCached（自顶向下 ReadDirectIfExists + 逐级前缀缓存，杜绝 O(depth^2) CreateFileW 退化）；(2) Shell 回收站 COM（IFileOperation）唯一收口至 MigrationCore.Services.RecycleBinHelper——严禁在其他服务重复实现 CoInitializeEx / IFileOperationProgressSink；垃圾清理走分批提交入口 RecycleFilesBatchedNoPermanentFallback（每批 64 项一次 PerformOperations + PreDeleteItem 严禁降级永久删除 + 中止时自动对该批剩余未确认项逐项隔离回退）；备份目录回收避免 ValidateInitial 与首个 PreDeleteItem(Root) 重复全树扫描，且根已核实回收消失时直接落账不再逐项重走祖先链；(3) 高完整性冻结备份永久删除（BackupManagementService）在保留持锁句柄与清单核验边界的同时，必须遵守：句柄级删除优先调用 Win10+ NTFS FileDispositionInfoEx（FILE_DISPOSITION_DELETE | FILE_DISPOSITION_IGNORE_READONLY_ATTRIBUTE），不支持时在同一已核对句柄上通过 FileBasicInfo 清除 ReadOnly 后回退 FileDispositionInfo，彻底兼容 Git（.git/objects/pack/*.idx/.pack）等只读对象；已锁目录树内通过 ReadMetadataFromHandle 直读已打开句柄元数据并复用线程安全 DeletionAclCache（目录规范安全描述符 + 同父目录 SDDL 缓存），锁后跨卷复核与大目录叶文件/同层空目录按存储介质并发执行并上报节流实时进度；PartiallyDeleted 仅允许经显式 allowResumePartial: true 通道在核验现网数据身份、备份根身份与「剩余对象严格为上次 LastDeletionResult 中 Failed/Retained 子集」后安全续清理，默认 CreateDeletionRequestAsync 仍硬性拒绝；(4) NTFS 关键目录原子改名与空准备残留事务护栏——批量写入后的 Directory.Move（staging 转正、源目录备份改名、还原转正、回滚改名）易因 Windows Defender/SearchIndexer/资源管理器瞬时打开子文件句柄而报 UnauthorizedAccessException（ERROR_ACCESS_DENIED），统一收口至 MigrationCore.Services.DirectoryMoveHelper.MoveWithRetryAsync（短退避重试 + 每次重试前 beforeAttempt 复核目录身份防 TOCTOU + 耗尽重试后调用 HandleHelper 附加占用进程诊断）；仅在无并发操作且事务严格处于 Prepared 阶段、无任何 staging/backup/link 实体、原目录身份完好且无 probe 残留时，才允许经 MigrationTransactionStore.CloseStalePreparedAsync 安全关闭崩溃残留活动事务，非 Prepared 阶段一律硬性拒绝。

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
  - MigrationCore/Services/FileStatsService.cs
  - MigrationCore/Services/RootSecuritySnapshot.cs
  - MigrationCore/Services/SymbolicLinkHelper.cs
  - a1c67cbb-4488-4a69-8e13-cfd2ee206673
  - MigrationCore/Services/Cleanup/CleanupExclusionPolicy.cs:259-515
  - MigrationCore/Services/Cleanup/CleanupScanScheduler.cs
  - MigrationCore/Services/Cleanup/PackageCacheProtectionMap.cs
  - MigrationCore/Services/PathIdentityService.cs:11-97
  - MigrationCore/Services/Scanning/DirectoryWalkScanner.cs:839-905
  - test/Phase1UnitTests/Phase3CleanupCases.cs:3029-3299
type: other
---

[2026-11-28 | directory-migration-tool 工作区治理沉淀；2026-11-30 补充 4 MB 事务快照折叠、单句柄/POSIX 删除热路径、>260 字符长路径约束，以及扫描物理盘分桶并发与热路径零隐式环境构造约束] 全项目所有文件删除、隔离恢复、回收站、目录原子改名、句柄级核验与大规模扫描路径必须遵守共享底层原语与 NTFS 高吞吐安全约束，禁止各服务各自复制粘贴底层文件操作：
(1) 底层共享原语统一收口至 MigrationCore.Services.SafeFileOperations——存储介质与文件系统并发度策略统一调用 ResolveIoWorkerCount（NTFS SSD 2~6/12 线程、ReFS 温和并发、HDD 低并发）；单文件只读兼容删除统一调用 DeleteSingleFileHandlingReadOnly；防穿链递归删树统一调用 DeleteTreeNoReparseFollow（使用 FileSystemEnumerable 直接从 WIN32_FIND_DATA 读取属性、遇重解析点立即熔断、大目录叶文件并发删除并自动清理 ReadOnly）；批量恢复与清理的祖先链重解析点核验必须调用 HasReparsePointInExistingAncestorsCached（自顶向下 ReadDirectIfExists + 逐级前缀缓存，杜绝 O(depth^2) CreateFileW 退化）；
(2) Shell 回收站 COM（IFileOperation）唯一收口至 MigrationCore.Services.RecycleBinHelper——严禁在其他服务重复实现 CoInitializeEx / IFileOperationProgressSink；垃圾清理走分批提交入口 RecycleFilesBatchedNoPermanentFallback（每批 64 项一次 PerformOperations + PreDeleteItem 严禁降级永久删除 + 中止时自动对该批剩余未确认项逐项隔离回退）；备份目录回收避免 ValidateInitial 与首个 PreDeleteItem(Root) 重复全树扫描，且根已核实回收消失时直接落账不再逐项重走祖先链；
(3) 高完整性冻结备份核验与永久删除（CopyVerificationService / BackupManagementService）在保留持锁句柄与清单核验边界的同时，必须遵守：
  - CopyVerificationService.CaptureAsync 阶段 1 并发枚举、阶段 2 按目录深度逐层并发、阶段 3 并发采集；单个对象通过独立模拟令牌启用 SeSecurityPrivilege 后，在 1 次 CreateFileW（FILE_READ_ATTRIBUTES | READ_CONTROL | ACCESS_SYSTEM_SECURITY + OPEN_REPARSE_POINT）句柄上同步完成 GetFileInformationByHandle + GetSecurityInfo(handle) + GetFileInformationByHandleEx(FileStreamInfo)，杜绝每文件按路径重复调用 GetAccessControl 与 FindFirstStreamW；FileStatsService.InspectDirectorySummary 须使用介质感知并发工作队列（含“根窄下宽”目录树自动升级并发）；
  - 永久删除确认后先并发锁定全部备份目录（含 DELETE | FILE_READ_ATTRIBUTES），再在持锁状态下执行唯一一次全量 SnapshotAsync 核验，消除确认后重复全量扫盘；
  - 句柄级删除（MarkHandleForDeletionCore）优先调用 Win10 1903+ NTFS 原生 FileDispositionInfoEx（FILE_DISPOSITION_DELETE | FILE_DISPOSITION_POSIX_SEMANTICS | FILE_DISPOSITION_IGNORE_READONLY_ATTRIBUTE），句柄关闭即原子移除目录项并原生兼容 Git（.git/objects/pack/*.idx/.pack）只读对象，不支持时回退 IGNORE_READONLY / FileBasicInfo 清只读 + FileDispositionInfo；Basic 模式下锁后逐文件删除走纯同步单句柄轻量复核（核对 FileId/卷/属性/大小/修改时间），自底向上删空目录直接复用已持锁的目录 DELETE 句柄，无需先关再重开；
  - PartiallyDeleted 仅允许经显式 allowResumePartial: true 通道在核验现网数据身份、备份根身份与「剩余对象严格为上次 LastDeletionResult 中 Failed/Retained 子集（或带 FoldedRetainedMarker 的折叠根标记）」后安全续清理，默认 CreateDeletionRequestAsync 仍硬性拒绝；
(4) NTFS 关键目录原子改名与空准备残留事务护栏——批量写入后的 Directory.Move（staging 转正、源目录备份改名、还原转正、回滚改名）易因 Windows Defender/SearchIndexer/资源管理器瞬时打开子文件句柄而报 UnauthorizedAccessException（ERROR_ACCESS_DENIED），统一收口至 MigrationCore.Services.DirectoryMoveHelper.MoveWithRetryAsync（短退避重试 + 每次重试前 beforeAttempt 复核目录身份防 TOCTOU + 耗尽重试后调用 HandleHelper 附加占用进程诊断）；仅在无并发操作且事务严格处于 Prepared 阶段、无任何 staging/backup/link 实体、原目录身份完好且无 probe 残留时，才允许经 MigrationTransactionStore.CloseStalePreparedAsync 安全关闭崩溃残留活动事务，非 Prepared 阶段一律硬性拒绝；
(5) 事务快照 4 MB 容量上限保护（BackupManagementService / MigrationTransactionStore）——MigrationTransactionStore.WriteSnapshot 与 ReadUnlocked 强制执行 4 MB 事务 JSON 上限；持久化大目录（>2000 项）删除结果前必须通过 CompactResultForPersistence 与 CompactHistoryForPersistence 折叠 LastDeletionResult.Items（成功态折叠为 1 条带总数的根汇总项；部分/失败态优先去重已删项、超限时保留失败项并写带 FoldedRetainedMarker 的根保留标记），并在极端超长路径触发写盘 IOException 时自动降级极简摘要重试落盘，杜绝 BackupDeletionInProgress=true / PartiallyDeleted 永久卡死并阻塞后续迁移；
(6) 超长路径（>260 字符）全链路扩展前缀规范——应用清单启用 <longPathAware>true</longPathAware>，所有涉及深层目录的底层 API（ADS 枚举/流读写、ACL 读取/SetFileSecurityW、文件哈希、CreateDirectoryW、超长路径 SymbolicLinkHelper 链接文件名）必须统一通过 SafeFileOperations.ToExtendedPath 附加 \\?\ 前缀，且流路径必须先对主路径加前缀再拼接 :stream 后缀（符号链接 targetPath 保持原样不污染重解析目标）；
(7) 垃圾清理物理盘分桶并发与离线包缓存核验性能约束——CleanupScanScheduler 经 StorageMediaDetector.GetPhysicalDiskNumber（IOCTL_STORAGE_GET_DEVICE_NUMBER，免管理员权限）按物理盘号分桶（获取失败回退盘符），同物理盘多分区（如单盘 C:/D: 或同盘 D:/E:）共享同一桶并默认严守 1 路并发以杜绝小文件随机读与 Windows Defender 抢占，仅在跨物理盘及通道 B 外部探测（external:docker 单飞预热、external:sysapi）间保持并行；PackageCacheProtectionMap 保持 100% 纯本地离线失败封闭校验（XmlResolver=null + DtdProcessing.Prohibit，严禁联网），采用零分配 FileSystemEnumerable + 4KB 缓冲并复用 SafeFileOperations.ResolveIoWorkerCount 对 SSD 上的 npm 索引桶 / Maven 版本目录做有界并行读取（HDD 保持 1 路）；调度器在锁内串行化进度上报保证完成步数单调递增，并在仍有慢规则活跃时展示“仍在扫描”规则名；
(8) 文件/目录过滤热路径零隐式环境构造与零分配路径规范化约束——所有高频文件/目录循环（CleanupRuleScanner、CleanupChannelAExecutor、CleanupOfficialApiHandlers、ScanHotspotAnalyzer、DiskScanViewModel、ReadOnlyAiAnalysisToolset、CleanupRootPathResolver、AiPathSanitizer 等）必须外提或缓存 SafetyPolicyEnvironment.CreateDefault() 与 Environment.GetFolderPath，严禁在逐项循环中传入 environment: null 导致每文件重复触发 7 次 Windows Shell COM 已知目录查询；PathIdentityService.Normalize 使用缓存 SIMD SearchValues<char> 与 ReadOnlySpan<char> 零分配校验，已规范化路径前缀判断统一调用 IsWithinNormalized，CleanupExclusionPolicy.EvaluateFileForRuleCleanup 单文件仅切分一次路径段。

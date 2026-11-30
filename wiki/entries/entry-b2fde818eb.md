---
title: 超大类模块拆分边界、共享热点分析与 WPF 资源 URI 约定
mode: reference
status: active
scope:
  - project
sources:
  - MigrationCore/Services/Cleanup/CleanupService.cs
  - MigrationCore/Services/Scanning/ScanHotspotAnalyzer.cs
  - MoveWithSymlinkWPF/Views/QuickMigratePage.xaml
  - MigrationCore/Services/RecycleBinHelper.cs
  - MigrationCore/Services/SafeFileOperations.cs
  - MoveWithSymlinkWPF/Views/MigrationVerificationWindow.xaml:6
  - test/Phase1UnitTests/Program.cs:1243-1275
  - MoveWithSymlinkWPF/MoveWithSymlinkWPF.csproj
  - MigrationCore/Services/BackupManagementService.cs
  - MigrationCore/Services/CopyVerificationService.cs
  - MigrationCore/Services/FileStatsService.cs
  - a1c67cbb-4488-4a69-8e13-cfd2ee206673
  - MigrationCore/Services/Cleanup/CleanupRootPathResolver.cs
  - MigrationCore/Services/Cleanup/CleanupScanScheduler.cs
type: other
---

1）清理服务边界：CleanupService 保持薄门面，内部职责拆分为 CleanupRootPathResolver（策略表 + 单次扫描定位缓存 + 纯内存主盘符推断）、CleanupScanScheduler（物理盘号分桶并发调度、单调进度上报与分项耗时诊断）、CleanupRuleScanner（FileSystemName 零分配匹配 + 单次进程快照 + MFT 缓存复用）、CleanupChannelAExecutor、CleanupOfficialApiHandlers、CleanupDockerHandlers 与 SystemToolRunner；
2）底层安全文件操作与回收站单一事实源：跨模块共享并发度策略、只读兼容删文件、防穿链删树与缓存化祖先重解析点核验统一收敛到 MigrationCore.Services.SafeFileOperations；全项目 Shell 回收站 COM（IFileOperation）唯一收口到 MigrationCore.Services.RecycleBinHelper，各上层清理/隔离/备份服务各自保留业务安全边界与确认策略，不重复造底层 I/O 轮子；
3）共享热点分析：磁盘扫描 UI（DiskScanViewModel）与只读 AI 工具（ReadOnlyAiAnalysisToolset）的不重叠大目录热点采集统一委托 MigrationCore.Services.Scanning.ScanHotspotAnalyzer 单一事实源，禁止各自维护副本；
4）超大 ViewModel 与 XAML 拆分：采用「独立子模型文件 + 主 ViewModel 按子视图/功能域 partial 拆分」保持 XAML 绑定路径零变更，超大 XAML 按子视图拆为独立 UserControl 或合并样式字典；
5）WPF 测试宿主资源 URI 与单 STA 约定：[2026-11-29 | ShiftSpaceTool@a366e27 更名后更新，原程序集名「目录迁移工具」已由「清移空间助手」取代] 被拆出的独立 ResourceDictionary（如 Resources/QuickMigrateStyles.xaml）以及窗口 Icon（如 MigrationVerificationWindow.xaml）必须使用 pack://application:,,,/清移空间助手;component/Resources/... 绝对 pack URI，避免在 Phase1UnitTests（入口程序集非主应用）下相对路径解析失败；同时凡需实例化 WPF Window 的冒烟断言必须复用 WpfUiSmokeCases 中持有 Application.Current 的同一 STA 线程，避免另起线程触发跨线程拥有者异常；
6）扁平方法拆分与嵌套深度红线：[2026-11-30 纠偏沉淀] 编写复杂并发队列、Win32 P/Invoke 句柄操作或多阶段工作流时，必须拆分为单一职责的扁平小方法并复用公共并行执行辅助器，善用卫语句（early return / continue）压平分支，单块代码缩进嵌套控制在 ≤3 层以内，严禁写出「for -> if -> Parallel -> try -> lambda -> for」式的深层嵌套“箭头代码”。

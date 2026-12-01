# AGENTS.md

This file provides guidance to agents when working with code in this repository.

## 项目概述

这是一个用于Windows系统的目录迁移工具，使用符号链接技术实现目录迁移。项目采用.NET 10.0 + WPF技术栈，支持手动迁移和一键迁移两种模式。

## 构建和运行命令

### 运行应用
- `.\run.ps1` - 智能选择最佳可用版本运行（推荐）
- `cd MoveWithSymlinkWPF && dotnet run -c Release` - 直接运行项目

### 构建和发布
- `.\publish.ps1` - 发布自包含版本（默认，70-100MB）
- `.\publish.ps1 -Mode lite` - 发布框架依赖版本（需.NET 10.0运行时）
- `.\publish.ps1 -Mode both` - 同时发布两个版本
- `.\publish.ps1 -Mode debug -s` - 发布带控制台调试版本（不增加版本号）
- `.\publish.ps1 -s` - 发布但不增加版本号

### 清理和测试
- `.\clean-build.ps1` - 清理所有构建文件
- `.\clean-build.ps1 -KeepPublish` - 保留发布文件
- `.\test\test-publish.ps1` - 对比两种发布模式

## 项目架构和关键组件

### 核心项目结构
- `MigrationCore/` - 核心业务逻辑库
  - `Models/` - 数据模型（MigrationConfig、MigrationProgress等）
  - `Services/` - 核心服务（MigrationService、SymbolicLinkHelper等）
- `MoveWithSymlinkWPF/` - WPF用户界面
  - `ViewModels/` - MVVM视图模型
  - `Views/` - 用户界面
  - `Services/` - UI相关服务

### 关键服务类
- `MigrationService` - 手动迁移模式（6阶段流程）
- `ReversibleMigrationService` - 一键迁移模式
- `CopyOperationExecutor` - 文件复制操作执行器（使用Robocopy）
- `SymbolicLinkHelper` - 符号链接创建和检测
- `MigrationWorkflowHelper` - 通用工作流程辅助方法

## 重要项目特定约定

### 版本管理
- 版本号存储在 `version.json` 中，发布时自动递增patch版本
- `MoveWithSymlinkWPF.csproj` 中的版本号会与 `version.json` 同步

### 文件复制策略
- 使用Robocopy进行文件复制，支持多线程和进度监控
- 复制进度映射到总进度的10%-90%范围
- 使用指数移动平均算法平滑显示复制速度

### 符号链接处理
- 优先使用P/Invoke创建符号链接，失败时回退到cmd mklink命令
- 符号链接创建前会备份原目录（时间戳命名）
- 使用ReparsePoint属性检测符号链接

### 调试约定
- Debug模式下使用控制台输出详细信息
- 生产发布版本禁用调试符号以减少体积
- 可发布带控制台的调试版本进行问题排查

## 关键配置文件

- `version.json` - 版本号管理
- `quick-migrate.json` - 一键迁移配置（作为嵌入资源）
- `MoveWithSymlinkWPF/Properties/PublishProfiles/` - 发布配置文件

## 发布配置

- 自包含版本：包含完整.NET 10.0运行时，单文件发布
- 框架依赖版本：需要系统安装.NET 10.0 Desktop Runtime
- 发布输出目录：`MoveWithSymlinkWPF/bin/publish/`

## 代码风格注意点

- 启用Nullable引用类型和ImplicitUsings
- 使用CommunityToolkit.Mvvm实现MVVM模式
- 中文注释和UI文本为主
- 使用条件编译指令 `#if DEBUG` 包围调试代码
- **扁平方法拆分与嵌套深度约束**：复杂并发队列、Win32 P/Invoke 句柄操作或多阶段工作流必须拆分为单一职责的小方法，善用卫语句（early return / continue）并复用公共并行执行辅助器，单块代码缩进嵌套控制在 ≤3 层以内，禁止深层嵌套“箭头代码”

## WPF UI 开发规范（详细约束见 Wiki `entries/entry-bdc39487e9`）

- **统一设计语言与可控组件源**：所有颜色令牌、按钮/开关/卡片/滚动条样式统一收口于 `MoveWithSymlinkWPF/Resources/FluentTheme.xaml`（对齐 `docs/untitled.pen`）；MVVM 统一使用 `CommunityToolkit.Mvvm`，行为统一使用 `Microsoft.Xaml.Behaviors.Wpf`，**严禁引入第二套第三方 UI 框架或启用 WinForms**。
- **严禁裸用原生 Win32 灰白控件**：
  - 布尔设置项必须用 `FluentSettingToggleSwitchStyle`（设置行）或 `FluentToggleSwitchStyle`（紧凑开关），禁止在设置页/弹窗裸放原生方框 `CheckBox`。
  - 按钮按语义显式指定 `FluentPrimary/SoftPrimary/Secondary/Danger/AmberPrimary/Icon/Link/NavPill/BareButtonStyle`，严禁卡片或图标按钮裸继承 `App.xaml` 隐式 `Button`（带缩放/阴影），严禁 `<Button>` 内嵌套 `<Button>`。
  - 2~4 项固定阈值/模式优先用圆角分段胶囊单选组，避免裸放原生灰白 `ComboBox`；滚动区统一用 `FluentScrollViewerStyle`，目录/配置列表用圆角容器 + 空状态 + 行内移除按钮替代原生 `ListBox`。
  - 消息框统一用 `CustomMessageBox`（禁用 `MessageBox.Show`），选目录用 `Microsoft.Win32.OpenFolderDialog`。
- **统一图标体系（24×24 Lucide）**：所有图标统一定义并复用 `FluentTheme.xaml` 中的 `<Geometry x:Key="Icon...">`（高 DPI 锐利，禁用 Emoji/位图替代），新增前必须核验图形语义与命名一致。
- **布局与性能纪律**：标题+右侧按钮行统一用 `<Grid>`（`*` + `Auto` 并预留间距）防文本截断；大数据量动态列表必须启用 UI 虚拟化（`VirtualizingStackPanel` + `Recycling`），切页遵循 UI 线程零阻塞与分层异步加载。

## 重要测试注意事项

- 应用需要管理员权限才能创建符号链接
- 测试符号链接功能时注意检查开发者模式设置
- 复制大文件时注意Robocopy线程数配置（默认8线程）

<!-- gitnexus:start -->
## GitNexus — Code Intelligence

This project is indexed by GitNexus as **ShiftSpaceTool** (9890 symbols, 30440 relationships, 870 execution flows).

> Index stale? Run `node .gitnexus/run.cjs analyze --index-only`. No `.gitnexus/run.cjs`? Bootstrap with `npx`, `bunx`, or `pnpm dlx`; e.g. `bunx gitnexus@latest analyze` (#1939).
> On query/context/impact/cypher object results, read staleness.status and branch/lastCommit. Re-analyze only for behind or diverged — current is clone HEAD, not main.

### Always Do

- **MUST run impact before editing.** Use `impact({target: "symbolName", direction: "upstream"})` or `node .gitnexus/run.cjs impact "symbolName" --direction upstream --repo .`; report callers/processes/risk. Never substitute grep for graph analysis.
- **MUST analyze changes before commit.** Run `detect_changes({scope: "all"})` or `node .gitnexus/run.cjs detect-changes --scope all --repo .`. `partial: true` or `truncated: true` is not a clean check — a zero means unseen, not unaffected; re-run it. For regression review, fetch target branch "master" from its remote; compute its merge base with the reviewed HEAD and pass that SHA to `detect_changes({scope: "compare", base_ref: "<merge-base SHA>"})` or `node .gitnexus/run.cjs detect-changes --scope compare --base-ref "<merge-base SHA>" --repo .`.
- MUST warn on HIGH/CRITICAL `risk` pre-edit; never use `riskSharedAxes` to waive a HIGH/CRITICAL `risk` warning. Compare File/symbol: MCP File omits axes; Graph-RAG expands File.
- **MUST treat `risk: UNKNOWN` as unresolved, not as low.** An empty caller set is not evidence the symbol is unused — it can also mean the callers are not resolvable by the index (plain-object property access, dynamic dispatch, cross-language calls). `impact` pairs `UNKNOWN` with a `riskNote` saying so. Confirm with a text search before treating the symbol as safe to change or delete; do not proceed on the strength of a zero.
- **MUST use `query({search_query: "concept"})` for concepts/flows, `context({name: "symbolName"})` for a named symbol, or `impact` for blast radius, on read-only callers, dependencies, imports, or execution flow.** Graph first; text search only for empty/`UNKNOWN`/literals.
- For security review, `explain({target: "fileOrSymbol"})` lists taint findings (source→sink flows; needs `analyze --pdg`).

### Never Do

- NEVER edit a function, class, or method before MCP/CLI impact analysis.
- NEVER ignore HIGH or CRITICAL risk warnings from impact analysis, and never read `UNKNOWN` as an all-clear — it means the walk could not answer, which is the one verdict that requires confirming by other means.
- NEVER rename symbols with find-and-replace — use `rename` with `dry_run: true`, review semantic spans and coverage, then apply with `dry_run: false` and its `plan_token`.
- NEVER commit before MCP/CLI graph change analysis.

### Resources

| Resource | Use for |
| --- | --- |
| `gitnexus://repo/ShiftSpaceTool/context` | Codebase overview, check index freshness |
| `gitnexus://repo/ShiftSpaceTool/clusters` | All functional areas |
| `gitnexus://repo/ShiftSpaceTool/processes` | All execution flows |
| `gitnexus://repo/ShiftSpaceTool/process/{name}` | Step-by-step execution trace |

<!-- gitnexus:end -->


<!-- evolve:instructions:start -->
# Self-Evolving Workflow

**Activation guard**: This section applies only when the `evolve` CLI (`evolve --version`) or host-bundled Evolve plugin tools (such as `evolve_workflow`) are available in the current environment. If neither is available, skip this entire section silently without reporting an error or asking the user to install it.

Use the relevant package in `.agents/skills/` or `.evolve/skills/` for project orchestration; commit project-scoped Skill packages so Runs can bind a Git revision. Use `evolve skill workflows show session-run` for Run control and `evolve skill workflows show agent-usage` for delegation.

## Knowledge Gate

- Before project exploration (including `git`, file reads, release, or maintenance actions) and whenever the task scope changes mid-conversation, run `evolve search "<1–3 task keywords>" --mode context` and open governing or truncated hits with `evolve kb get <id|q-N:idx>... --resolved`. Reuse valid bound priors when available; use one Run receipt (`--reads "<run-dir>/knowledge-reads.json"`) and `--session <session-id>` for CLI lookups. Refine irrelevant queries and re-query after repeated failed fixes. Follow project scope; read local + global, write project by default.

## Memory Recording

- Record the first confirmed correction, durable decisions, informative failures and non-obvious verified methods immediately. Search for existing records; use `evolve kb add "<lesson>" --kind episodic --type <type> --scene <step> --session <session-id> --evidence <source-ref>` or update the existing record. Bind real evidence and distinguish verified facts from hypotheses; omit routine requests/progress. Before handoff or compaction confirm important records by `kb get`. See `evolve skill workflows show ew-knowledge` for provenance and standalone tasks.

## Closeout & Self-Evolution

- Before `run complete`, record material knowledge adoption or measured outcomes on the existing Run receipt with `evolve kb feedback` (see session-run). If no knowledge was used, do not fabricate feedback.
- `evolve session complete` freezes evidence and queues candidate extraction; inspect `evolve kb closeouts <session-id>`. Do not repeat harvest while running or between Run steps. Standalone tasks harvest only at explicit or confirmed final wrap-up. See `evolve skill workflows show ew-knowledge` for state-specific recovery.
- New or changed Wiki content and Skill modifications require explicit approval of the target and action. Use governed `kb propose` / `kb apply`, never write `wiki/entries/` or legacy `.workflow/specs/` / `.workflow/knowhow/` directly. Keep candidates pending if approval is absent. `workflow-evolve` is explicit `/workflow-evolve` only, for confirmed Skill/process defects, not ordinary code/test failures.
- For missing memories, CLI/Hook failures, or maintenance, use `evolve kb doctor` and the `ew-knowledge` maintenance route. Do not migrate, bulk-retry, install Hooks or change user-wide settings without authorization.
<!-- evolve:instructions:end -->

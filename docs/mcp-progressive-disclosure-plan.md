# ShiftSpace MCP 渐进式披露与规则治理改造方案（方案 B）

> 本文档供项目开发者参考，记录「清移空间助手（ShiftSpace）」外部本地 MCP 从 24 工具全量暴露升级为「超薄握手 + 3 工具路由代理 + 按需规则下发 + MCP Prompts / Resources」渐进式披露架构的设计决策与实现契约。

## 1. 目标与核心原则

在不要求用户安装外部 Skill、也不在 UI 新增“复制全局规则”的前提下，将存储分析最佳实践（决策清单心智、神秘目录侦探、五段式报告流、估算与文案纪律）与本项目内置 AI 沉淀的 Windows 领域规则（L0~L3 准入、迁移粒度、硬链接区分、Docker/WSL2 红线、单盘前提、历史备份/隔离区回收）深度融合到 `ShiftSpace` 外部 MCP 协议层：

1. **极致渐进式披露（3 工具路由代理）**：
   - 常驻 `initialize.instructions` 压为超薄路由与红线壳（~280~350 字，~160~240 tokens）；
   - 常驻 `tools/list` 默认仅暴露 **3 个轻量路由工具**（`shiftspace_init` / `shiftspace_query` / `shiftspace_propose`，~380~520 tokens），**整套 MCP 常驻总开销从 ~5,430~7,340 tokens 直降至 ~550~760 tokens（降幅 ~88%）**；
   - 保留启动参数 `--tools=full`（可选兼容模式，暴露原有 24 个强 Schema 独立工具）。
2. **全客户端兼容（工具优先 + 报错自愈）**：
   - 不依赖客户端支持 `resources/read`：首次调用 `shiftspace_init` 一步返回 **权限能力 + 本机磁盘态势 + 核心分析准则 + 可用 `action` 清单与参数说明**（零额外轮次）；
   - `shiftspace_query` / `shiftspace_propose` 遇到未知 `action`、分桶错位或参数错误时，Bridge 在错误响应里**自动附上该 `action` 的精确参数模板与示例**，实现 1 轮自愈；
   - 同步完整实现 MCP `Prompts`（4 个 `shiftspace_*` 斜杠命令）与 `Resources`（3 份 `shiftspace://guides/*` 手册）。
3. **单一真相源（Single Source of Truth）**：内置 AI 助手、WPF 引导词与外部 MCP 共用 `MigrationCore/Services/Ai/AiAnalysisGuidanceCatalog.cs`。
4. **守住安全与 NativeAOT 红线**：
   - 维持 MCP **物理零执行权**（宿主 `MigrationCore/Services/Mcp/McpControlPlaneDispatcher.cs` 的 24 个 Named Pipe 白名单方法不变，L0 禁区与永久排除区继续由强类型 C# 硬拦截）；
   - `MoveFolder.McpBridge` 保持 **NativeAOT 零反射、零新增 NuGet 依赖**；
   - 统一启用 CJK 免转义 `JsonWriterOptions`，修复先前 `ShiftSpace.McpBridge` 返回中文被转义为 `\uXXXX` 导致调用期 Token 膨胀 ~3 倍的问题。
5. **面向未来只读 HTML 报告预留口径**：在报告模板与结构口径中对齐五段式数据分节，后续主程序扩展纯只读静态 HTML 报告导出可直接复用。

---

## 2. 渐进式披露整体架构

```mermaid
flowchart TD
    subgraph Resident["常驻上下文层 (平时写代码每轮总计仅 ~550~760 tokens)"]
        Init["initialize.instructions\n超薄壳 ~280~350字 (~160~240 tokens)\n触发词与边界 + 零执行红线 + 引导先调 shiftspace_init"]
        Tools["tools/list 默认 3 工具 (~380~520 tokens)\n1. shiftspace_init (只读: 能力+环境+规则+action清单)\n2. shiftspace_query (只读: 代理18个只读/扫描/查询action)\n3. shiftspace_propose (非破坏: 代理6个建议/暂存/弹窗action)"]
    end

    subgraph OnDemand["按需加载层 (平时写代码 0 Token，命中任务后按需进入)"]
        InitOut["shiftspace_init 响应 (全客户端 100% 生效)\n能力开关 + 磁盘与备份前提 + 核心分析准则 + 详细 action 参数表"]
        JIT["shiftspace_query / shiftspace_propose\n场景微护栏 (JIT Hints) + 传参错误自附精确 Schema 模板"]
        Prompts["MCP Prompts (4 个 shiftspace_* 斜杠命令)\nshiftspace_holistic_plan / shiftspace_migration_plan\nshiftspace_cleanup_diagnosis / shiftspace_storage_report"]
        Resources["MCP Resources (3 份完整 Markdown 手册)\nshiftspace://guides/analysis-playbook\nshiftspace://guides/windows-storage-map\nshiftspace://guides/report-template"]
    end

    subgraph Host["宿主侧 (Named Pipe + 强类型 C# 硬防线，物理零执行权)"]
        Dispatcher["McpControlPlaneDispatcher\n原有 24 个受控白名单方法完全保留"]
    end

    subgraph SSOT["单一真相源 (MigrationCore)"]
        Catalog["AiAnalysisGuidanceCatalog.cs\n同时编译进 MigrationCore 与 McpBridge"]
    end

    SSOT --> Init
    SSOT --> InitOut
    SSOT --> Prompts
    SSOT --> Resources
    SSOT --> BuiltIn["BuiltInAiAgentService\n(内置 AI 系统提示词)"]
    Tools --> Host
    Init -. "命中磁盘/清理/迁移" .-> InitOut
```

### 常驻与调用期 Token 对比

| 指标 | 改造前（实测） | 改造后（方案 B 默认） |
|---|---|---|
| `initialize.instructions` 常驻 | 870 字（~400~560 tokens） | **~280~350 字（~160~240 tokens）** |
| `tools/list` 常驻 | 24 工具 / 14,399 字（~5,030~6,780 tokens） | **3 工具 / ~1,100~1,400 字（~380~520 tokens）** |
| **常驻总开销（全量加载客户端）** | **~5,430 ~ 7,340 tokens** | **~550 ~ 760 tokens（直降 ~88%）** |
| 平时开发对话详细规则税 | 0（但外部 MCP 缺 80% 规则） | **0（全部按需加载）** |
| 工具调用返回中文的 Token 消耗 | `\uXXXX` 膨胀 **~3 倍** | **原样 UTF-8 中文，立省 ~65% 中文响应 Token** |

---

## 3. 核心契约设计

### 3.1 默认暴露的 3 个 MCP 工具

| 工具名 | Annotations | 参数 | 路由范围与职责 |
|---|---|---|---|
| `shiftspace_init` | `readOnlyHint: true`, `destructiveHint: false`, `idempotentHint: true` | `section?: "all" \| "scan" \| "cleanup" \| "migration" \| "report"`（默认 `"all"`） | 一次汇总 `get_capabilities` + `get_system_environment`，同时下发核心分析准则、`EnvironmentHints` 与对应 `section` 的可用 `action` 清单及参数简表；`section="report"` 时一并附带五段式报告模板。 |
| `shiftspace_query` | `readOnlyHint: true`, `destructiveHint: false`, `idempotentHint: false` | `action: string`, `params?: object` | 白名单路由到宿主 **18 个只读与受控扫描控制 IPC 方法**：`get_capabilities`、`get_system_environment`、`get_migration_policy`、`start_disk_scan`、`start_cleanup_scan`、`get_scan_job_status`、`cancel_scan_job`、`list_scans`、`get_scan_summary`、`list_directory_children`、`list_migration_candidates`、`get_candidate_details`、`inspect_unknown_directory_metadata`、`get_cleanup_scan_summary`、`list_cleanup_items`、`get_cleanup_item_details`、`get_proposal_status`、`get_staged_migration_queue`。 |
| `shiftspace_propose` | `readOnlyHint: false`, `destructiveHint: false`, `idempotentHint: false` | `action: string`, `params?: object` | 白名单路由到宿主 **6 个非破坏性 L3 建议/暂存/导流 IPC 方法**：`submit_migration_proposal`、`submit_cleanup_proposal`、`stage_migration_items`、`remove_staged_migration_items`、`open_proposal_review`、`navigate_to_confirmation`（复用现有参数规范化逻辑）。 |

- **防错自愈机制**：若 `shiftspace_query` / `shiftspace_propose` 收到未注册的 `action`、放错桶的 `action` 或宿主返回 `InvalidArgument`，Bridge 在错误 JSON 中自动附带 `hint`、该 `action` 的精确 `expectedSchema` 与 `validActions` 列表，确保模型 1 轮自愈。
- **兼容模式 `--tools=full`**：启动 `ShiftSpace.McpBridge.exe --tools=full` 时，`tools/list` 仍可暴露 24 个独立工具（与既有宿主 24 方法名完全一致）。

### 3.2 4 个 `shiftspace_*` MCP Prompts

| Prompt 名称 | 可选参数 | 用途与闭环 |
|---|---|---|
| `shiftspace_holistic_plan` | `drive?: string`（默认 `C:\`） | 综合腾空间：先 `shiftspace_init` 摸底磁盘与历史备份/隔离区 → 只读扫描目标盘与全盘垃圾清理 → 区分清理/迁移/原生引导 → 提交建议并调 `open_proposal_review` 弹出统一审阅窗。 |
| `shiftspace_migration_plan` | `drive?: string`（默认 `C:\`） | 大目录无感迁移：先 `shiftspace_init` 选定可用 NTFS 目标盘 → 扫盘并按粒度准则钻取 L1/L2/L3 → `stage_migration_items` 暂存并自动预检 → `navigate_to_confirmation(target='migration_queue')`。 |
| `shiftspace_cleanup_diagnosis` | 无 | 全盘垃圾清理诊断：先 `shiftspace_init` → 触发清理扫描并按 1/2/3 档 + 疑似残留分析 → `submit_cleanup_proposal` → `open_proposal_review`。 |
| `shiftspace_storage_report` | `drive?: string`（默认 `C:\`） | 纯只读空间盘点报告：只看不改（不暂存清单、不弹窗、不切页），按“现状 → 诊断 → 处方 → 操作 → 预防”五段式输出结构化报告与一句话结论摘要。 |

### 3.3 3 份 MCP Resources（`mimeType: "text/markdown"`）

- `shiftspace://guides/analysis-playbook`：完整分析与分级决策手册（四维决策清单、L0~L3 + 清理 1/2/3 档、游戏/AI/混装目录迁移粒度准则、神秘目录元数据侦探法、`latestFileLastWriteUtc` 活跃度口径、NTFS 硬链接 `InternalOnly` vs `ExternalLinked`、估算与备份保留文案铁律）。
- `shiftspace://guides/windows-storage-map`：Windows 常见大目录速查、多盘策略、系统占用不进建议卡清单（WinSxS/SoftwareDistribution/hiberfil/pagefile）及官方原生瘦身命令库（`pnpm store prune`、`go clean -modcache`、`docker system prune`、`wsl --list -v`、`DISM`、`cleanmgr`）。
- `shiftspace://guides/report-template`：五段式只读报告模板与对话摘要规范，同时约定 6 块标准化数据分节语义（`drives`、`reclaimSummary`、`topHotspots`、`decisionTiers`、`incompleteOrDeniedNotes`、`longTermAdvice`），为未来主程序导出纯只读静态 HTML 报告预留对齐口径。

---

## 4. 涉及改动文件清单

| 模块 | 文件路径 | 改动摘要 |
|---|---|---|
| 单一真相源（新增） | `MigrationCore/Services/Ai/AiAnalysisGuidanceCatalog.cs` | 集中定义超薄 `McpUltraThinInstructions`、核心分析准则、Windows 目录速查、五段式报告模板、4 套 `shiftspace_*` Prompt 模板、环境前提提示构建器与精炼 Action 速查表（零反射）。 |
| Bridge 项目文件 | `MoveFolder.McpBridge/MoveFolder.McpBridge.csproj` | `<Compile Include>` 链接 `AiAnalysisGuidanceCatalog.cs`。 |
| Bridge 协议入口 | `MoveFolder.McpBridge/Program.cs` | 解析可选 `--tools=full`；`initialize` 宣告 `tools`/`prompts`/`resources`；实现 `prompts/list`、`prompts/get`、`resources/list`、`resources/read`；所有 `Utf8JsonWriter` 启用 CJK 免转义编码修复 `\uXXXX` 膨胀。 |
| Bridge 工具与路由 | `MoveFolder.McpBridge/DirectoryMigrationMcpTools.cs` | 默认输出 3 路由工具（`shiftspace_init` / `shiftspace_query` / `shiftspace_propose`），支持 `--tools=full` 兼容 24 工具；实现 `shiftspace_init` 聚合响应、白名单分发与参数错误自动附带 Schema 自愈；实现 Prompts/Resources 输出；统一 CJK 免转义序列化。 |
| 内置 AI 同源复用 | `MigrationCore/Services/Ai/BuiltInAiAgentService.cs` | `BuildSystemPrompt` 与 `BuildEnvironmentPremiseHint` 复用 `AiAnalysisGuidanceCatalog`，保持现有内置 AI 行为与测试完全兼容。 |
| WPF 引导词同步 | `MoveWithSymlinkWPF/ViewModels/AiAssistantViewModel.Mcp.cs` | `McpStarterPrompts` 改为消费 `AiAnalysisGuidanceCatalog` 的 4 套 `shiftspace_*` 模板。 |
| 模型与 JIT 护栏 | `MigrationCore/Models/Mcp/McpContracts.cs`, `MigrationCore/Models/Ai/AiAnalysisModels.cs`, `MigrationCore/Models/Ai/AiCleanupAnalysisModels.cs` | 所有响应 record 尾部追加可选 `= null` 引导字段（`AnalysisPlaybook` / `AvailableGuideResources` / `EnvironmentHints` / `GradingAndGranularityRules` / `OfficialNativeCommands` / `ReportStructureGuide` / `AnalysisHint` / `NextStepHint`），100% 向后兼容。 |
| 宿主工具与分发器 | `MigrationCore/Services/Mcp/McpControlPlaneDispatcher.cs`, `MigrationCore/Services/Ai/ReadOnlyAiAnalysisToolset.cs`, `MigrationCore/Services/Ai/ReadOnlyAiAnalysisToolset.Environment.cs`, `MigrationCore/Services/Ai/ReadOnlyAiAnalysisToolset.Cleanup.cs` | 填充上述按需引导与微护栏字段，既有 24 个白名单方法与硬拦截逻辑完全不变。 |
| 单元测试 | `test/Phase1UnitTests/Phase4McpCases.cs` | 新增覆盖 3 工具默认模式、`--tools=full` 兼容模式、报错自愈 Schema、4 个 `shiftspace_*` Prompts、3 个 Resources、CJK 免转义断言、JIT 规则下发与单一真相源一致性的端到端单测。 |

---

## 5. 验证计划

1. **图分析守卫**：编辑前对关键符号执行 GitNexus `impact`，完工后执行 `detect_changes`。
2. **全量单测回归**：运行 `test/Phase1UnitTests`（Phase1~Phase4 全部既有用例 + 新增用例全绿）。
3. **NativeAOT 实测与 Token 复核**：构建 `MoveFolder.McpBridge`（含 NativeAOT 发布检查零警告），实测 `ShiftSpace.McpBridge.exe` 的 JSON-RPC 交互与常驻/响应 Token 字节数对比。

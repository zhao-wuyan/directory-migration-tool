# 清移空间助手 (ShiftSpace)

[![GitHub release](https://img.shields.io/github/v/release/zhao-wuyan/ShiftSpaceTool)](https://github.com/zhao-wuyan/ShiftSpaceTool/releases/latest)
[![LINUX DO](https://img.shields.io/badge/LINUX_DO-Community-blue?style=flat&labelColor=1c1c1e&logo=data%3Aimage%2Fsvg%2Bxml%3Bbase64%2CPHN2ZyB3aWR0aD0iMTIwIiBoZWlnaHQ9IjEyMCIgdmlld0JveD0iMCAwIDEyMCAxMjAiIHhtbG5zPSJodHRwOi8vd3d3LnczLm9yZy8yMDAwL3N2ZyI%2BPGNsaXBQYXRoIGlkPSJhIj48Y2lyY2xlIGN4PSI2MCIgY3k9IjYwIiByPSI0NyIvPjwvY2xpcFBhdGg%2BPGNpcmNsZSBmaWxsPSIjZjBmMGYwIiBjeD0iNjAiIGN5PSI2MCIgcj0iNTAiLz48cmVjdCBmaWxsPSIjMWMxYzFlIiBjbGlwLXBhdGg9InVybCgjYSkiIHg9IjEwIiB5PSIxMCIgd2lkdGg9IjEwMCIgaGVpZ2h0PSIzMCIvPjxyZWN0IGZpbGw9IiNmMGYwZjAiIGNsaXAtcGF0aD0idXJsKCNhKSIgeD0iMTAiIHk9IjQwIiB3aWR0aD0iMTAwIiBoZWlnaHQ9IjQwIi8%2BPHJlY3QgZmlsbD0iI2ZmYjAwMyIgY2xpcC1wYXRoPSJ1cmwoI2EpIiB4PSIxMCIgeT0iODAiIHdpZHRoPSIxMDAiIGhlaWdodD0iMzAiLz48L3N2Zz4%3D)](https://linux.do/)
[![zread](https://img.shields.io/badge/Ask_Zread-_.svg?style=flat&color=00b0aa&labelColor=000000&logo=data%3Aimage%2Fsvg%2Bxml%3Bbase64%2CPHN2ZyB3aWR0aD0iMTYiIGhlaWdodD0iMTYiIHZpZXdCb3g9IjAgMCAxNiAxNiIgZmlsbD0ibm9uZSIgeG1sbnM9Imh0dHA6Ly93d3cudzMub3JnLzIwMDAvc3ZnIj4KPHBhdGggZD0iTTQuOTYxNTYgMS42MDAxSDIuMjQxNTZDMS44ODgxIDEuNjAwMSAxLjYwMTU2IDEuODg2NjQgMS42MDE1NiAyLjI0MDFWNC45NjAxQzEuNjAxNTYgNS4zMTM1NiAxLjg4ODEgNS42MDAxIDIuMjQxNTYgNS42MDAxSDQuOTYxNTZDNS4zMTUwMiA1LjYwMDEgNS42MDE1NiA1LjMxMzU2IDUuNjAxNTYgNC45NjAxVjIuMjQwMUM1LjYwMTU2IDEuODg2NjQgNS4zMTUwMiAxLjYwMDEgNC45NjE1NiAxLjYwMDFaIiBmaWxsPSIjZmZmIi8%2BCjxwYXRoIGQ9Ik00Ljk2MTU2IDEwLjM5OTlIMi4yNDE1NkMxLjg4ODEgMTAuMzk5OSAxLjYwMTU2IDEwLjY4NjQgMS42MDE1NiAxMS4wMzk5VjEzLjc1OTlDMS42MDE1NiAxNC4xMTM0IDEuODg4MSAxNC4zOTk5IDIuMjQxNTYgMTQuMzk5OUg0Ljk2MTU2QzUuMzE1MDIgMTQuMzk5OSA1LjYwMTU2IDE0LjExMzQgNS42MDE1NiAxMy43NTk5VjExLjAzOTlDNS42MDE1NiAxMC42ODY0IDUuMzE1MDIgMTAuMzk5OSA0Ljk2MTU2IDEwLjM5OTlaIiBmaWxsPSIjZmZmIi8%2BCjxwYXRoIGQ9Ik0xMy43NTg0IDEuNjAwMUgxMS4wMzg0QzEwLjY4NSAxLjYwMDEgMTAuMzk4NCAxLjg4NjY0IDEwLjM5ODQgMi4yNDAxVjQuOTYwMUMxMC4zOTg0IDUuMzEzNTYgMTAuNjg1IDUuNjAwMSAxMS4wMzg0IDUuNjAwMUgxMy43NTg0QzE0LjExMTkgNS42MDAxIDE0LjM5ODQgNS4zMTM1NiAxNC4zOTg0IDQuOTYwMVYyLjI0MDFDMTQuMzk4NCAxLjg4NjY0IDE0LjExMTkgMS42MDAxIDEzLjc1ODQgMS42MDAxWiIgZmlsbD0iI2ZmZiIvPgo8cGF0aCBkPSJNNCAxMkwxMiA0TDQgMTJaIiBmaWxsPSIjZmZmIi8%2BCjxwYXRoIGQ9Ik00IDEyTDEyIDQiIHN0cm9rZT0iI2ZmZiIgc3Ryb2tlLXdpZHRoPSIxLjUiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIvPgo8L3N2Zz4K&logoColor=ffffff)](https://zread.ai/zhao-wuyan/ShiftSpaceTool)

> **智清移 · 知轻易** —— 看清空间占用，安全清理与无感搬家，全程备份可还原。  
> 当前版本：`v2.0.0` ｜ [更新日志 (CHANGELOG.md)](CHANGELOG.md) ｜ 国内加速：[AtomGit 镜像](https://atomgit.com/zhao-wuyan/ShiftSpaceTool)（代码与 Release 加速访问）
> 
> **安全提示**：尽管工具具备事务身份绑定、权限保留、隔离区与自动回滚等多重保护，涉及大量文件迁移与清理前仍建议对不可再生的重要个人数据做好异地备份。

面向 Windows 10/11 的一体化磁盘空间治理工具：集 **NTFS 极速扫盘**、**三档安全垃圾清理**、**符号链接无感迁移**、**内置 AI 诊断与外部 MCP 接入** 以及 **事务级全局备份核验** 于一体，全流程备份兜底、绝不静默删文件。

## 界面预览

![空间概览首页](docs/v2/images/01-overview.png)

| NTFS MFT 极速磁盘扫描与 L0–L3 安全准入 | 三档分级安全垃圾清理与同卷隔离区 |
| :---: | :---: |
| ![NTFS 磁盘扫描](docs/v2/images/02-disk-scan.png) | ![三档安全垃圾清理](docs/v2/images/03-cleanup.png) |

| AI 空间诊断中心（双快照脱敏上下文 + 内置对话） | 外部 Agent 本地 MCP 接入（stdio Bridge · 零执行权） |
| :---: | :---: |
| ![AI 空间诊断中心](docs/v2/images/04-ai-assistant.png) | ![外部 MCP 接入](docs/v2/images/05-mcp-integration.png) |

| AI / MCP 清理建议统一审阅（默认全不勾选） | 全局备份管理与安全核验中心 |
| :---: | :---: |
| ![MCP 清理建议统一审阅](docs/v2/images/mcp建议.png) | ![全局备份管理中心](docs/v2/images/06-backup-center.png) |

## v2.0 核心特性

- **空间概览首页**：启动一屏掌握各盘容量余量、管理员权限与可用 NTFS 目标盘状态，集中呈现待核验迁移备份、隔离区暂存与最近迁移记录。
- **NTFS MFT 极速磁盘扫描**：只读解析原始 MFT 秒级生成紧凑快照（失败自动降级低占用并发遍历，支持 ReFS 只读浏览）；提供「目录树」与「大软件目录」双视角及常见软件/开发目录中文用途说明。
- **硬链接感知与批量无感迁移**：目录内部闭环硬链接在目标盘无损重建（零空间膨胀），指向外部的硬链接自动拦截；支持计划冻结、进程占用预检、串行迁移，也保留手动迁移、可逆还原与断链修复。
- **三档分级安全垃圾清理**：内置声明式规则库覆盖系统临时/着色器、Windows 组件、浏览器及主流开发/办公软件缓存（支持跨盘探测）。1 档建议 / 2 档按需 / 3 档谨慎分层展示，文件缓存默认移入同卷受保护**隔离区**随时可撤回，系统组件走 DISM 等官方接口。
- **内置 AI 空间诊断（BYOK / 本地模型）**：支持 DeepSeek、通义千问、OpenAI、Ollama、LM Studio 及任意 OpenAI 兼容端点（API Key 经 Windows DPAPI 加密保存）；综合诊断 / 磁盘扫描 / 垃圾清理三会话隔离，附像素点阵思考等级滑块与上下文/速度遥测。
- **外部 Agent 本地 MCP 接入**：内置零反射 NativeAOT 独立桥接 `ShiftSpace.McpBridge.exe`（stdio + 受限本机 Named Pipe + DPAPI 令牌，不开放网络端口），一键生成配置接入 Claude Desktop / Cursor / Codex / Antigravity，提供场景提示词与实时审计日志。
- **全局备份管理与事务安全底座**：全模式统一按 `VolumeGuid + FileId` 绑定身份并完整保留目录 ACL；迁移与还原均保留原始备份，验证软件正常后再经双确认移入回收站或释放。

## 安全机制

### 统一四级安全准入（L0–L3）

磁盘扫描、手动模式与一键迁移共用同一套策略，**L0 优先于任何允许**：

| 等级 | 目录类型 | 处理方式 |
| --- | --- | --- |
| **L0 硬拒绝** | 系统核心目录（`Windows`、`Program Files`、`Users` / `AppData` 容器根等）、启动/恢复分区、安全软件/驱动/凭据目录、工具自身及非本地固定 NTFS 卷 | 绝对拦截，无法绕过 |
| **L1 推荐迁移** | 命中内置已验证规则的常见软件数据与缓存目录 | 直接放行 |
| **L2 原生引导** | 有官方迁移方式或直接建链存在风险的软件（如 Docker/WSL2、OneDrive 等云盘同步目录） | 磁盘扫描中禁止勾选并给出官方迁移步骤 |
| **L3 人工确认** | 不属于 L0 的普通个人数据目录与未收录软件目录 | 需人工勾选风险确认后放行 |

### 核心安全红线

- **AI 与外部 MCP 物理零执行权**：仅可通过只读工具读取脱敏后的目录元数据（用户名自动替换为 `<USER>`），绝不读取文件内容，绝不能执行清理、删除或迁移。所有建议统一汇总至审阅弹窗（默认全不勾选），经安全策略复核后由你逐项确认。
- **备份绝不自动删除**：迁移与还原完成后原始数据均以备份形式保留；用户实际启动软件验证正常后，再经独立双确认处理。移入回收站由 Windows Shell 执行，容量超限或禁用回收站时中止操作，绝不自动降级永久删除。
- **权限保留与安全回滚**：完整冻结并还原根目录 Owner / ACL / Audit 规则；未切换原路径前失败零侵入，已切换阶段异常按事务日志安全回滚或保全现场等待核验。

## 快速开始

### 系统要求

- **操作系统**：Windows 10 / 11 (x64)
- **权限**：管理员权限（启动时自动通过 UAC 申请，或启用 Windows 开发者模式）
- **文件系统**：迁移的源盘与目标盘均须为本地固定 NTFS 卷（ReFS 卷仅支持只读扫描浏览）
- **运行时环境**：
  - **完整版（自包含）**：开箱即用，无需预装 .NET
  - **轻量版（框架依赖）**：需安装 [.NET 10.0 Desktop Runtime (x64)](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)（`winget install Microsoft.DotNet.DesktopRuntime.10`）

### 下载与使用

1. 前往 [GitHub Releases](https://github.com/zhao-wuyan/ShiftSpaceTool/releases/latest) 或 [AtomGit Releases（国内加速）](https://atomgit.com/zhao-wuyan/ShiftSpaceTool/releases) 下载最新版本（推荐完整版 `ShiftSpace-v2.0.0.exe`）。
2. 直接双击运行（无需安装），应用内右上角 **[📖 使用说明]** 内置完整图文指引与常见问题解答。
3. 典型使用流程：
   - **看空间**：在「概览」确认紧张磁盘与可用 NTFS 目标盘；
   - **清缓存**：进入「垃圾清理」扫描并按 1/2/3 档清理可重建缓存（默认先入同卷隔离区可撤回）；
   - **搬大目录**：进入「磁盘扫描」秒级定位大目录，勾选加入待迁移清单，设置统一目标盘后串行迁移；
   - **AI / MCP 辅助（可选）**：在「AI 助手」页配置自有模型，或切换至「外部 MCP」开启本机受限服务，复制配置 JSON 接入 Claude / Cursor / Codex / Antigravity 后一键使用场景提示词生成审阅方案；
   - **核验释放**：启动已迁移软件确认正常后，到「备份管理」验证并双确认释放源盘备份空间。

Maven/npm 缓存扫描会默认保留本地安装、企业源和来源不明的依赖。右侧详情可查看保护体积，并手动开启「本次包含默认保护项」；开启后需谨慎确认，且只能移入同卷隔离区。开关不保存，切换详情、离开页面、重新扫描或执行结束后会关闭。公开来源仅按本地记录识别，离线构建仍需保留所需缓存。

## 从源码构建

前置要求：[.NET 10.0 SDK (x64)](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)（`winget install Microsoft.DotNet.SDK.10`）。

### 使用 mise（推荐）

安装 [mise](https://mise.jdx.dev/) 后在仓库根目录运行（首次执行先运行 `mise trust mise.toml`）：

| 命令 | 用途 |
| --- | --- |
| `mise run dev` | 从当前源码启动 WPF Debug 开发环境（含调试控制台） |
| `mise run package` | 打包自包含 Release 版本（自动内嵌 NativeAOT `ShiftSpace.McpBridge.exe`） |
| `mise run package:lite` | 打包轻量 Release 版本（框架依赖） |
| `mise run package:both` | 同时打包自包含与轻量 Release 版本 |
| `mise run package:debug` | 打包带控制台的 Debug 排查版本（不递增版本号） |

### 直接使用 .NET CLI

```powershell
dotnet restore
dotnet build -c Release
dotnet run --project MoveWithSymlinkWPF -c Release
```

发布产物位于 `MoveWithSymlinkWPF/bin/publish/`（`win-x64/` 为自包含版，`win-x64-framework-dependent/` 为轻量版）。更多构建与规划文档见：[发布版本说明](docs/v0/发布版本说明.md)、[v2 设计方案](docs/v2/扫描模式与安全迁移及垃圾清理设计方案.md)、[ReFS 迁移规划](docs/v2/ReFS符号链接迁移支持规划.md)。

## 常见问题

- **为什么磁盘扫描里部分目录无法勾选？** L0 系统/高危目录禁止迁移；L2 目录（如 Docker、云盘同步目录）建议改用软件自带迁移入口；含指向外部的硬链接或扫描不完整的目录也会被自动拦截。
- **移入隔离区或回收站后为什么 C 盘空间还没立刻变大？** 同卷隔离区与回收站均属于可逆暂存机制，用于防误删兜底；确认软件运行正常后，在「隔离区」永久删除或清空系统回收站即可立即释放空间。
- **AI 助手或外部 MCP 会偷偷删文件吗？** 不会。两者均在架构层锁死为物理零执行权，只能读取脱敏元数据并提交建议，任何实际清理或迁移都必须由你在界面中勾选并二次确认。
- **还原模式与修复模式有什么区别？** 还原模式将数据从目标盘复制回原路径并移除符号链接（同时保留还原备份）；修复模式不复制数据，仅基于现有目标目录重建丢失或损坏的符号链接。

## 开源致谢与社区

- 感谢 [LINUX DO](https://linux.do/) 社区（新的理想型社区）的交流、分享与支持，欢迎前往社区讨论与反馈使用体验。
- 内置 AI 助手抽屉中的**思考等级（`reasoning_effort`）像素点阵能量滑块**，其交互体验与三阶段像素火焰动效灵感参考自开源项目 [dsh-effort-slider](https://github.com/2768651338/dsh-effort-slider)（BSD-3-Clause）及其上游 [dsh-ui-web](https://github.com/CAPTAIN1275/dsh-ui-web) `aurora` 皮肤（BSD-3-Clause），在此谨表感谢！本项目采用纯 C# .NET 10 原生 WPF（`WriteableBitmap` + `CompositionTarget.Rendering`）独立重写，与上述项目无隶属关系。

## 许可证

[MIT License](LICENSE)

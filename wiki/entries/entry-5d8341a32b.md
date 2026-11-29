---
title: 项目品牌更名规范与历史兼容性红线（清移空间助手 / ShiftSpace）
mode: constraint
status: active
scope:
  - project
sources:
  - MigrationCore/Services/Ai/AiProviderConfigStore.cs
  - MigrationCore/Services/MigrationRuntime.cs
  - MoveFolder.McpBridge/MoveFolder.McpBridge.csproj
  - MoveFolder.McpBridge/Program.cs
  - MoveWithSymlinkWPF/MainWindow.xaml
  - MoveWithSymlinkWPF/MoveWithSymlinkWPF.csproj
  - README.md
  - publish.ps1
---

[2026-11-29 | ShiftSpaceTool@a366e27 品牌更名沉淀] 项目已由「目录迁移工具 (Directory Migration Tool)」正式更名为「清移空间助手 (ShiftSpace)」，全仓库与跨终端开发必须遵守以下品牌与兼容性约束：(1) 品牌分层规范：中文 6 字全称「清移空间助手」（主程序 AssemblyName/EXE、Product/Title、窗口标题、使用说明、README、内置 AI 与 MCP 提示文案）；中文 4 字简称「清移空间」（仅用于主窗口顶栏左上角品牌位 MoveWithSymlinkWPF/MainWindow.xaml）；英文简称「ShiftSpace」（窗口标题「清移空间助手 - ShiftSpace」、MCP Bridge 产物 ShiftSpace.McpBridge.exe、MCP ServerInfo.Name 与客户端 JSON key「shiftspace」）；GitHub 仓库名「ShiftSpaceTool」；品牌 Slogan「智清移 · 知轻易」（用于 README、主窗口底部状态栏右侧、使用说明与 AI 空间诊断页副标题，不放进 EXE 文件名或顶栏）；(2) 资源与产物联动：所有 WPF 绝对 pack URI 统一使用 pack://application:,,,/清移空间助手;component/Resources/...，发布与启动脚本（publish.ps1、publish-framework-dependent.ps1、run.ps1、test/test-publish.ps1）统一输出与检索 清移空间助手-v{ver}[-lite|-debug].exe 及 ShiftSpace.McpBridge.exe；(3) 历史兼容性红线（严禁随意改动）：%LocalAppData%\MoveWithSymlinkWPF\ 状态目录（MigrationRuntime、AiProviderConfigStore、McpSettingsStore、McpSessionTokenStore、CleanupExclusionPolicy 自保护规则）、DPAPI 加密盐值 MoveWithSymlinkWPF::Phase2::AiProviderKey::v1 以及 C# 命名空间/工程目录（MoveWithSymlinkWPF、MigrationCore、MoveFolder.McpBridge）必须保持不变，避免老用户升级后丢失迁移事务、备份记录或导致已保存 API Key 解密失败。

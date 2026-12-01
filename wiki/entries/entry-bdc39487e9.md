---
title: WPF Fluent UI 组件复用、设计语言与图标使用规范
mode: constraint
status: active
scope:
  - project
  - path:MoveWithSymlinkWPF/**
categories:
  - ui
sources:
  - directory-migration-tool@4a81696:MoveWithSymlinkWPF/Resources/FluentTheme.xaml
  - feat/build-clean:MoveWithSymlinkWPF/Views/BuildArtifactSettingsWindow.xaml
---

[2026-12-01 | directory-migration-tool@4a81696 | feat/build-clean UI 治理沉淀] 全项目 WPF 界面开发（MoveWithSymlinkWPF/**）必须遵守「优先复用既有可控组件、统一 Fluent 设计语言、严禁重复依赖、禁止裸用原生 Win32 控件」规范：

1. **统一设计语言与令牌（单一事实源：`MoveWithSymlinkWPF/Resources/FluentTheme.xaml`，对齐 `docs/untitled.pen`）**：
   - 字体与渲染：`Microsoft YaHei UI, Segoe UI, Microsoft YaHei`，窗口与页面统一启用 `TextOptions.TextFormattingMode=Display`、`TextOptions.TextRenderingMode=ClearType`、`UseLayoutRounding=True`。
   - 色彩令牌统一取自 `FluentTheme.xaml` 预定义画刷（`FluentCanvasBrush #F4F6F9`、`FluentSurfaceBrush #FFFFFF`、`FluentSubtleBrush #F8FAFC`、`FluentBorderBrush #E2E8F0`、`FluentBorderStrongBrush #CBD5E1`、`FluentInkBrush #0F172A`、`FluentBodyBrush #334155`、`FluentMutedBrush #64748B`、`FluentPrimaryBrush #0078D4` 以及 `FluentGreen*` / `FluentAmber*` / `FluentRed*` 语义色），禁止随意发明杂色破坏整体一致性。

2. **严格限制重复依赖与可控源码**：
   - 状态管理与 MVVM 统一使用 `CommunityToolkit.Mvvm`（`ObservableObject`、`[ObservableProperty]`、`[RelayCommand]`）；XAML 行为统一使用 `Microsoft.Xaml.Behaviors.Wpf`。
   - 严禁引入第二套重型第三方 WPF UI 框架（如 MaterialDesign/HandyControl/MahApps/WPF-UI）或重新启用 `WinForms`，以防样式冲突与单文件体积膨胀；一切可复用样式均以源码可控方式统一沉淀到 `FluentTheme.xaml`。

3. **已有内置样式与组件强制复用（严禁在已有样式可表达时自行拼装或裸用原生灰白控件）**：
   - **开关（布尔配置项）**：设置行必须使用 `FluentSettingToggleSwitchStyle`（左标题+说明、右胶囊开关、整行可点击）；工具栏或行内紧凑开关必须使用 `FluentToggleSwitchStyle`。严禁在配置弹窗/设置页裸放原生方框 `CheckBox`（仅多选列表勾选行保留多选语义）。
   - **按钮**：按语义明确选用 `FluentPrimaryButtonStyle`、`FluentSoftPrimaryButtonStyle`、`FluentSecondaryButtonStyle`、`FluentDangerButtonStyle`、`FluentAmberPrimaryButtonStyle`、`FluentIconButtonStyle`、`FluentLinkButtonStyle`、`FluentNavPillButtonStyle`、`FluentBareButtonStyle`。严禁卡片/工具栏/图标按钮裸继承 `App.xaml` 隐式 `Button`（含 `ScaleTransform` 缩放与 `DropShadowEffect` 阴影）；严禁 `<Button>` 内嵌套 `<Button>`，须用 `<Grid>` 同级并列。
   - **少量固定选项（2~4 项阈值/模式）**：优先使用圆角分段胶囊单选组（参考 `BuildArtifactSettingsWindow.xaml` 的 `FluentSegmentPillRadioStyle`），禁止直接裸放未定制模板的原生 Win32 灰白 `ComboBox`。
   - **输入、进度、分隔与滚动条**：统一复用 `FluentCompactTextBoxStyle`、`FluentProgressBarStyle`、`FluentVerticalGridSplitterStyle`、`FluentScrollViewerStyle`，严禁页面或弹窗出现默认粗灰原生 `ScrollBar`。
   - **卡片、列表与弹窗**：卡片统一使用 `FluentCardBorderStyle`；设置目录列表禁用原生无圆角 `ListBox`，应采用圆角容器 + 空状态提示 + 行内移除操作；大数据量动态列表必须配合 UI 虚拟化（`VirtualizingStackPanel` + `Recycling`，参见 `entries/entry-81d3a87604`）。消息提示统一用 `MoveWithSymlinkWPF.Helpers.CustomMessageBox`（禁用 `MessageBox.Show`）；选目录统一用 `Microsoft.Win32.OpenFolderDialog`。

4. **统一图标体系（24×24 Lucide 线性矢量路径）**：
   - 图标统一收口在 `FluentTheme.xaml` 的 `<Geometry x:Key=Icon...>` 中（24×24 Lucide 规范，`StrokeThickness=1.7~1.9`、圆头圆角端点、`Stretch=Uniform`），无外置图标字体依赖，禁止用 Emoji 或位图充当常规操作图标。
   - 开发前先检索 `FluentTheme.xaml` 复用已有 `Icon*`；新增图标必须取标准 Lucide 24×24 路径并核验图形与命名语义一致（历史上曾发生 `IconSettings` 误配太阳射线路径，已于 2026-12-01 修正为标准齿轮路径）。

5. **布局防裁剪与轻克制动效**：
   - 标题 + 右侧操作按钮行统一用 `<Grid>`（`*` + `Auto`，左侧留 `Margin=0,0,12,0`），说明文本必须设置 `TextWrapping=Wrap` 或 `TextTrimming=CharacterEllipsis` + `ToolTip`，杜绝文字被右侧按钮遮挡截断。
   - 保持轻量克制的交互反馈，禁止在列表项、常规卡片或高频刷新区域叠加高开销 `DropShadowEffect` 与缩放动画。

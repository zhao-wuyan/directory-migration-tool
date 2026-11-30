---
name: 清移空间助手 (ShiftSpace)
description: Native Windows Fluent Light visual system for non-destructive disk governance across WPF desktop and static web surfaces.
colors:
  brand-primary: "#0078D4"
  brand-ink: "#005A9E"
  brand-hover: "#005A9E"
  brand-press: "#004578"
  brand-soft: "#EBF5FF"
  brand-border: "#BFDBFE"
  brand-cyan: "#0EA5E9"
  sem-green: "#0F7B4B"
  sem-green-bright: "#10B981"
  sem-green-soft: "#ECFDF5"
  sem-green-border: "#A7F3D0"
  sem-amber: "#B45309"
  sem-amber-bright: "#F59E0B"
  sem-amber-soft: "#FFFBEB"
  sem-amber-border: "#FDE68A"
  sem-red: "#C42B1C"
  sem-red-soft: "#FEF2F2"
  sem-red-border: "#FECACA"
  bg-canvas: "#F4F6F9"
  bg-surface: "#FFFFFF"
  bg-subtle: "#F8FAFC"
  bg-track: "#EEF2F6"
  border-subtle: "#E2E8F0"
  border-strong: "#CBD5E1"
  ink-primary: "#0F172A"
  ink-body: "#334155"
  ink-muted: "#475569"
  ink-inverse: "#FFFFFF"
typography:
  display:
    fontFamily: "\"Segoe UI Variable Display\", \"Segoe UI Variable\", \"HarmonyOS Sans SC\", \"PingFang SC\", \"Microsoft YaHei UI\", \"Noto Sans SC\", system-ui, -apple-system, sans-serif"
    fontSize: "clamp(1.75rem, 3.05vw, 2.78rem)"
    fontWeight: 700
    lineHeight: 1.2
    letterSpacing: "-0.012em"
  headline:
    fontFamily: "\"Segoe UI Variable Display\", \"Segoe UI Variable\", \"HarmonyOS Sans SC\", \"PingFang SC\", \"Microsoft YaHei UI\", \"Noto Sans SC\", system-ui, -apple-system, sans-serif"
    fontSize: "clamp(1.65rem, 2.6vw, 2.25rem)"
    fontWeight: 700
    lineHeight: 1.24
    letterSpacing: "-0.012em"
  title:
    fontFamily: "\"Segoe UI Variable Display\", \"Segoe UI Variable\", \"HarmonyOS Sans SC\", \"PingFang SC\", \"Microsoft YaHei UI\", \"Noto Sans SC\", system-ui, -apple-system, sans-serif"
    fontSize: "1.375rem"
    fontWeight: 700
    lineHeight: 1.3
    letterSpacing: "-0.01em"
  body:
    fontFamily: "\"Segoe UI Variable Display\", \"Segoe UI Variable\", \"HarmonyOS Sans SC\", \"PingFang SC\", \"Microsoft YaHei UI\", \"Noto Sans SC\", system-ui, -apple-system, sans-serif"
    fontSize: "1rem"
    fontWeight: 400
    lineHeight: 1.6
    letterSpacing: "0em"
  label:
    fontFamily: "\"Segoe UI Variable Display\", \"Segoe UI Variable\", \"HarmonyOS Sans SC\", \"PingFang SC\", \"Microsoft YaHei UI\", \"Noto Sans SC\", system-ui, -apple-system, sans-serif"
    fontSize: "0.8125rem"
    fontWeight: 600
    lineHeight: 1.2
    letterSpacing: "0.01em"
  mono:
    fontFamily: "\"Cascadia Code\", \"JetBrains Mono\", \"Consolas\", ui-monospace, SFMono-Regular, monospace"
    fontSize: "0.78125rem"
    fontWeight: 400
    lineHeight: 1.65
    letterSpacing: "0em"
    fontFeature: "\"tnum\" 1"
rounded:
  xs: "6px"
  sm: "8px"
  md: "12px"
  lg: "16px"
  xl: "20px"
  pill: "9999px"
spacing:
  xs: "8px"
  sm: "12px"
  md: "16px"
  lg: "24px"
  xl: "32px"
  2xl: "44px"
  section: "88px"
components:
  button-primary:
    backgroundColor: "{colors.brand-primary}"
    textColor: "{colors.ink-inverse}"
    typography: "{typography.label}"
    rounded: "{rounded.pill}"
    padding: "0 24px"
    height: "46px"
  button-primary-hover:
    backgroundColor: "{colors.brand-hover}"
    textColor: "{colors.ink-inverse}"
  button-primary-sm:
    backgroundColor: "{colors.brand-primary}"
    textColor: "{colors.ink-inverse}"
    typography: "{typography.label}"
    rounded: "{rounded.pill}"
    padding: "0 16px"
    height: "36px"
  button-secondary:
    backgroundColor: "{colors.bg-surface}"
    textColor: "{colors.ink-primary}"
    typography: "{typography.label}"
    rounded: "{rounded.pill}"
    padding: "0 24px"
    height: "46px"
  button-secondary-hover:
    backgroundColor: "{colors.bg-subtle}"
    textColor: "{colors.ink-primary}"
  nav-pill:
    backgroundColor: "{colors.bg-surface}"
    textColor: "{colors.ink-body}"
    rounded: "{rounded.pill}"
    padding: "5px"
  nav-pill-active:
    backgroundColor: "{colors.brand-soft}"
    textColor: "{colors.brand-ink}"
    typography: "{typography.label}"
    rounded: "{rounded.pill}"
    padding: "6px 14px"
  card-surface:
    backgroundColor: "{colors.bg-surface}"
    textColor: "{colors.ink-body}"
    rounded: "{rounded.lg}"
    padding: "24px"
  card-panel:
    backgroundColor: "{colors.bg-surface}"
    textColor: "{colors.ink-body}"
    rounded: "{rounded.xl}"
    padding: "30px"
  badge-l0:
    backgroundColor: "{colors.sem-red-soft}"
    textColor: "{colors.sem-red}"
    typography: "{typography.label}"
    rounded: "{rounded.pill}"
    padding: "5px 11px"
  badge-l1:
    backgroundColor: "{colors.sem-green-soft}"
    textColor: "{colors.sem-green}"
    typography: "{typography.label}"
    rounded: "{rounded.pill}"
    padding: "5px 11px"
  badge-l2:
    backgroundColor: "{colors.brand-soft}"
    textColor: "{colors.brand-ink}"
    typography: "{typography.label}"
    rounded: "{rounded.pill}"
    padding: "5px 11px"
  badge-l3:
    backgroundColor: "{colors.sem-amber-soft}"
    textColor: "{colors.sem-amber}"
    typography: "{typography.label}"
    rounded: "{rounded.pill}"
    padding: "5px 11px"
  playback-capsule:
    backgroundColor: "{colors.bg-surface}"
    textColor: "{colors.ink-body}"
    rounded: "{rounded.pill}"
    padding: "8px 12px"
  code-shell:
    backgroundColor: "{colors.ink-primary}"
    textColor: "{colors.border-subtle}"
    typography: "{typography.mono}"
    rounded: "{rounded.md}"
    padding: "16px"
---

# Design System: 清移空间助手 (ShiftSpace)

## Overview

**Creative North Star: "The Luminous Fluent Workbench"**

ShiftSpace's visual system extends the native Windows 11 Fluent Light grammar established in `MoveWithSymlinkWPF/Resources/FluentTheme.xaml` directly onto the web (`website/css/tokens.css`, `styles.css`, `cinema.css`). Instead of dark-mode neon utilities or glossy optimizer hype, the interface behaves like a calm, high-legibility engineering workbench: cool alabaster canvas, crisp white working panels separated by 1px slate hairlines, a single disciplined cerulean accent, and color-coded L0–L3 admission badges that communicate filesystem risk at a glance.

Density is purposefully dual-register. Marketing and explanatory bands breathe generously around open asymmetric rows, while the embedded Product Cinema and desktop views tighten into compact tool chrome with tabular figures, live status pills, and unmistakable separation between read-only inspection and irreversible action.

**Key Characteristics:**
- Native Windows Fluent Light foundation (`#F4F6F9` canvas, `#FFFFFF` elevated surfaces, `#E2E8F0` hairlines) shared between desktop WPF and web.
- Single primary cerulean accent (`#0078D4`) paired with restrained `#0EA5E9` atmospheric luminance on the hero stage and active timeline rail.
- Strict four-level semantic admission vocabulary (L0 red, L1 emerald, L2 cerulean, L3 amber) with matching soft fills and tinted borders.
- Uniform 24×24 Lucide-style linear stroke SVG icons (`2px`–`2.2px` stroke) with zero icon fonts or emoji glyphs.
- Isolated dark slate (`#0F172A`) technical embeds solely for MCP JSON configs, pixel-matrix effort telemetry, narrator subtitle pills, and lightbox backdrops.

## Colors

A daylight-first neutral palette anchored by one Fluent Cerulean action voice and four strictly governed semantic safety tiers.

### Primary
- **Fluent Cerulean** (`#0078D4`): Primary CTA fills, active segmented tabs, selected checkboxes, focus outlines, timeline progress start, and the animated virtual cinema cursor.
- **Cerulean Ink / Hover** (`#005A9E`): Hover state for primary buttons and high-contrast foreground text on Soft Cerulean pills (`#EBF5FF`), active nav states, and L2 badges.
- **Cerulean Press** (`#004578`): Pressed state for desktop primary controls (`FluentPrimaryPressBrush`) and deep active feedback.
- **Soft Cerulean** (`#EBF5FF`): Active navigation pill fill, selected scan/review rows, highlighted safety matrix rows, and L2 badge backgrounds.
- **Cerulean Hairline** (`#BFDBFE`): 1px border framing Soft Cerulean pills, active MCP tabs, checked cleanup rows, and the recommended download card.
- **Atmospheric Cyan** (`#0EA5E9`): Subtle radial hero ambient glow (`16%` opacity) and the right-hand gradient endpoint of the cinema playback timeline fill.

### Secondary
- **L1 Safe Emerald** (`#0F7B4B`): Foreground text and icons for L1 Recommended Migration badges, Tier 1 safe cleanup pills, quarantine shields, and verified release stamps.
- **Healthy Emerald** (`#10B981`): Progress meter fills indicating reclaimed/healthy disk space and completed cleanup/migration transfer bars.
- **Emerald Mist & Border** (`#ECFDF5` / `#A7F3D0`): Soft fill and 1px border for L1 badges, quarantined cleanup rows, completed migration stages, and quarantine protection shields.
- **L3 Caution Amber** (`#B45309`): Foreground text and badge fill for L3 Manual Confirmation states, Tier 3 cautious cleanup tags, and pending backup count pills.
- **Amber Signal** (`#F59E0B`): L3 directory occupancy bars and high-reasoning-effort pixel-matrix cells.
- **Amber Cream & Border** (`#FFFBEB` / `#FDE68A`): Soft fill and 1px border for L3 badges and AI review caution pills.
- **L0 Hard-Deny Crimson** (`#C42B1C`): Foreground text, lock icons, and critical C: drive pressure bars (`88%` used) signaling L0 system-core protection and zero-execution-authority invariants.
- **Crimson Blush & Border** (`#FEF2F2` / `#FECACA`): Soft fill and 1px border for L0 badges, locked scan checkboxes, hot drive cards, and zero-exec warning banners.

### Neutral
- **Alabaster Canvas** (`#F4F6F9`): Global page ground, cinema stage interior, and desktop window backdrop (`FluentCanvasBrush`).
- **Crisp Surface** (`#FFFFFF`): Elevated cards, cinema application window, sticky nav pill, playback capsule, alternating page bands, and secondary buttons (`FluentSurfaceBrush`).
- **Subtle Inset** (`#F8FAFC`): Secondary container wells inside white surfaces—table headers, drive topology nodes, simulator verdict box, path chips, and effort widget (`FluentSubtleBrush`).
- **Control Track** (`#EEF2F6`): Segmented control troughs, progress bar tracks, monospace path chips, and version pills (`FluentTrackBrush`).
- **Subtle Hairline** (`#E2E8F0`): Default 1px structural divider across cards, rows, tables, section bands, and the 4-column commitment strip (`FluentBorderBrush`).
- **Strong Border** (`#CBD5E1`): Interactive control outlines (secondary buttons, checkboxes, timeline rail, scrollbar thumb) (`FluentBorderStrongBrush`).
- **Deep Slate Ink** (`#0F172A`): Display headings, section titles, bold data readouts, and dark-surface shell backgrounds for MCP JSON snippets and the pixel-matrix telemetry grid (`FluentInkBrush`).
- **Slate Body** (`#334155`): Primary reading copy, navigation links, and table cell descriptions (`FluentBodyBrush`).
- **Muted Slate** (`#475569`): Captions, metadata lines, inactive chapter labels, and helper hints on web surfaces (darkened from desktop `FluentMutedBrush` `#64748B` to preserve WCAG AA contrast on `#F4F6F9`).
- **Inverse White** (`#FFFFFF`): Foreground text and icons on primary cerulean buttons, active cinema tabs, and dark narrator overlays.

### Named Rules
**The Cerulean Signal Rule.** Fluent Cerulean (`#0078D4`) marks primary action, active selection, and live progress—never full-bleed promotional banners or decorative fills.

**The L0–L3 Semantic Lock Rule.** Crimson (`#C42B1C`), Emerald (`#0F7B4B`), Cerulean (`#005A9E`), and Amber (`#B45309`) are permanently bound to L0 Hard-Deny, L1 Safe/Quarantined, L2 Native Guidance, and L3 Manual Caution; never reuse them for arbitrary visual variety.

## Typography

**Display Font:** Segoe UI Variable Display (with Segoe UI Variable, HarmonyOS Sans SC, PingFang SC, Microsoft YaHei UI, Noto Sans SC, system-ui fallback)
**Body Font:** Segoe UI Variable Display / Segoe UI Variable (same CJK-first sans stack)
**Label/Mono Font:** Cascadia Code (with JetBrains Mono, Consolas, ui-monospace fallback)

**Character:** Crisp Windows 11 native legibility tuned for Simplified Chinese technical prose paired with tight, tabular monospace paths and CLI/JSON literals.

### Hierarchy
- **Display** (`700`, `clamp(1.75rem, 3.05vw, 2.78rem)`, line-height `1.2`, letter-spacing `-0.012em`): Hero headline only; centered, `text-wrap: balance`, `font-synthesis-weight: none`.
- **Headline** (`700`, `clamp(1.65rem, 2.6vw, 2.25rem)`, line-height `1.24`, letter-spacing `-0.012em`): Major section headings (`##` equivalents across Features, Safety, AI/MCP, Gallery, Download, FAQ).
- **Title** (`700`, `1.25rem`–`1.375rem` / `20px`–`22px`, line-height `1.3`, letter-spacing `-0.01em`): Asymmetric feature row headings, AI/MCP panel titles, and release cards.
- **Body** (`400`, `0.90625rem`–`1rem` / `14.5px`–`16px`, line-height `1.6`–`1.72`): Explanatory copy, FAQ answers, and hero subtitle (`max-width: 66ch` on centered lead copy).
- **Label** (`600`, `0.6875rem`–`0.84375rem` / `11px`–`13.5px`, line-height `1.2`, letter-spacing `0.01em`): Nav pills, CTA buttons, L0–L3 badges, segmented tabs, and table headers.
- **Mono** (`400`, `0.6875rem`–`0.78125rem` / `11px`–`12.5px`, line-height `1.65`): Windows paths, `PlanDigest`, MCP JSON configs, `winget` commands, and cinema timecodes (`00:00 / 01:12`).

### Named Rules
**The Tabular Metric Rule.** Every byte size, disk percentage, file count, speed readout, version stamp, and timecode applies `font-variant-numeric: tabular-nums` so animated choreography never shifts layout horizontally.

**The Honest Weight Rule.** Set headlines at clean `700` with `font-synthesis-weight: none` and `text-wrap: balance`; prefer standard `400` / `500` / `600` / `700` steps rather than fractional weights so static CJK fallbacks render predictably.

## Layout

The web layout uses a single centered container (`max-width: 1180px`, `24px` inline padding on desktop, `16px` below `680px`) anchored by a sticky translucent header (`68px` height, `rgba(244, 246, 249, 0.82)` with `backdrop-filter: blur(14px)`). The hero centers its copy lockup (`max-width: 960px`) directly above a dominant floating Product Cinema stage (`max-width: 1060px`, `360px` desktop stage height, expanding to auto height below `960px`), followed by a `920px` floating playback capsule and a full-bleed 4-column safety commitment strip (`#FFFFFF` band) anchoring the fold.

Below the fold, sections alternate cleanly between the `#F4F6F9` alabaster canvas and `#FFFFFF` bordered bands with `88px` vertical padding (`56px` below `680px`) and `40px` below section headers. Feature deep-dives use open editorial asymmetric 2-column rows (`1fr` / `1.25fr`, `44px` gap, separated by horizontal `#E2E8F0` dividers rather than stacked card grids). Safety (`1.15fr` / `0.85fr`), AI/MCP (`1fr` / `1.05fr`), and Download (`1fr` / `1fr`) pair two structured columns with `24px`–`28px` gutters, collapsing to single-column stacks at `1024px`.

## Elevation & Depth

ShiftSpace uses a **hairline-first hybrid** depth model: surfaces establish hierarchy primarily through crisp tonal steps (`#F4F6F9` canvas → `#FFFFFF` surface → `#F8FAFC` inset well) and 1px `#E2E8F0` borders, reserving soft multi-layer slate shadows (`rgba(15, 23, 42, 0.04–0.14)`) for interactive prominence and the floating theater frame. Never use hard offset shadows or heavy dark drop shadows on light panels.

### Shadow Vocabulary
- **Subtle Resting** (`box-shadow: 0 1px 2px rgba(15, 23, 42, 0.05)`): Nav pill, secondary buttons, workflow diagrams, safety matrix, and FAQ accordion shell.
- **Card Elevation** (`box-shadow: 0 2px 8px rgba(15, 23, 42, 0.06), 0 1px 2px rgba(15, 23, 42, 0.04)`): Simulator box, AI/MCP panels, gallery stage, download cards, and secondary button hover.
- **Floating Overlay** (`box-shadow: 0 10px 28px rgba(15, 23, 42, 0.08), 0 2px 6px rgba(15, 23, 42, 0.04)`): Mobile navigation drawer and transient elevated containers.
- **Cinema Stage** (`box-shadow: 0 24px 64px -16px rgba(15, 23, 42, 0.14), 0 8px 20px -6px rgba(0, 120, 212, 0.08), 0 1px 3px rgba(15, 23, 42, 0.06)`): Exclusively for the hero Product Cinema window, pairing cool slate depth with a faint cerulean atmospheric bloom.
- **Playback Capsule** (`box-shadow: 0 12px 32px -8px rgba(15, 23, 42, 0.14), 0 2px 6px rgba(15, 23, 42, 0.05)`): Floating playback controller anchored beneath the cinema window.
- **Primary CTA Lift** (`box-shadow: 0 4px 12px rgba(0, 120, 212, 0.24), inset 0 1px 0 rgba(255, 255, 255, 0.18)`): Resting glow and top specular highlight on primary cerulean pill buttons (deepening to `0 6px 18px rgba(0, 120, 212, 0.30)` on hover).

### Named Rules
**The Hairline-First Elevation Rule.** Every light card and panel defines its boundary with a `1px solid #E2E8F0` hairline first; shadow depth scales strictly with visual prominence and peaks on the Product Cinema stage.

## Shapes

Geometry follows a clean, machined Windows 11 Fluent curve scale with zero sharp `0px` corners on containers and zero arbitrary organic blobs.
- **Micro chips & inline code** (`6px` radius): Path chips, copy buttons, MCP tool tags, and verification stamps.
- **Compact controls & inset nodes** (`8px` radius): Brand app icon, mobile menu button, drive topology nodes, cinema buttons, gallery thumbnails, and path selector rows (desktop WPF buttons use `7px`–`8px` corners and `10px` cards in `FluentTheme.xaml`).
- **Medium inset panels** (`12px` radius): Mode comparison table, simulator verdict well, effort slider box, MCP dark code shell, and gallery viewport frame.
- **Primary structural frames** (`16px` radius): Product Cinema window, workflow visual frames, safety matrix, simulator box, and release notes strip.
- **Feature shells** (`20px` radius): AI/MCP panels, screenshot gallery stage, download cards, and FAQ accordion container.
- **Interactive pills & tracks** (`9999px` radius): Website primary/secondary CTAs, top nav bar pill, playback capsule, segmented mode switches, L0–L3 badges, and progress bars.

### Named Rules
**The Two-Register Radius Rule.** Structural containers use stepped rounded rectangles (`8px`–`20px`) while interactive pills, status badges, and progress tracks resolve to full capsules (`9999px`), keeping controls visually unmistakable from surfaces.

## Components

Tactile yet restrained Windows Fluent controls with fast `150ms` `cubic-bezier(0.2, 0, 0, 1)` state transitions, `2px solid #0078D4` focus rings (`2px` offset), and full `prefers-reduced-motion` compliance.

### Buttons
- **Shape:** Full capsule on web (`9999px` radius); `8px` inside the simulated desktop cinema (`.sc-btn`) and `7px` in native WPF (`FluentPrimaryButtonStyle`).
- **Primary:** Fluent Cerulean (`#0078D4`) fill, white (`#FFFFFF`) semibold text, `46px` height with `0 24px` padding (`36px` / `0 16px` compact header variant), top `1px` specular inset highlight, and subtle cerulean shadow.
- **Hover / Focus / Active:** Darkens to `#005A9E` with elevated cerulean shadow on hover; presses down `1px` (`translateY(1px)`) on active; keyboard focus draws a crisp `2px solid #0078D4` outline.
- **Secondary:** White (`#FFFFFF`) fill, `#0F172A` text, `1px solid #CBD5E1` border (`--shadow-xs`); hovers to `#F8FAFC` fill with `#94A3B8` border and `--shadow-sm`.

### Chips & Semantic Badges
- **Style:** Full capsule (`9999px` radius), `1px` tinted semantic border, soft tinted fill, and high-contrast `600`/`700` foreground (`5px 11px` for L0–L3 badges, `2px 9px` inside dense cinema scenes).
- **State:** Strictly mapped to admission and safety semantics — L0 Crimson (`#FEF2F2` / `#C42B1C` / `#FECACA`), L1 Emerald (`#ECFDF5` / `#0F7B4B` / `#A7F3D0`), L2 Cerulean (`#EBF5FF` / `#005A9E` / `#BFDBFE`), L3 Amber (`#FFFBEB` / `#B45309` / `#FDE68A`). Interactive filter tabs (`.tier-tab`, `.mcp-tab`) fill solid `#0078D4` or `#EBF5FF` when selected.

### Cards & Containers
- **Corner Style:** `16px` for operational containers (workflow visuals, safety matrix, simulator) and `20px` for large feature shells (AI/MCP panels, download cards, gallery stage, FAQ wrapper).
- **Background:** Crisp white (`#FFFFFF`) resting on alabaster (`#F4F6F9`), with `#F8FAFC` used for nested sub-wells rather than card-inside-card shadows.
- **Shadow Strategy:** `--shadow-xs` or `--shadow-sm` at rest; recommended download card upgrades to a cerulean border (`#BFDBFE`) and soft cerulean ambient shadow.
- **Border:** `1px solid #E2E8F0` universal hairline.
- **Internal Padding:** `24px` on medium frames, `30px`–`32px` on major feature panels (`16px`–`20px` below `680px`).

### Inputs & Interactive Selectors
- **Style:** Interactive path chips (`.path-chip`) use `#F8FAFC` fill, `1px solid #E2E8F0`, `8px` radius, `10px 13px` padding, and monospace path text; native WPF inputs (`FluentCompactTextBoxStyle`) use `#FFFFFF` fill, `1px solid #CBD5E1`, `7px` radius, `30px` height.
- **Hover / Focus / Active:** Web chips shift to `#BFDBFE` border on hover and `#EBF5FF` fill with `#0078D4` border when active; desktop text boxes shift border to `#0078D4` on focus with a `#0078D4` caret.

### Navigation
- **Style:** Sticky `68px` frosted header (`rgba(244, 246, 249, 0.82)`, `14px` blur) organized in a 3-column grid (`1fr auto 1fr`) centering a white `9999px` pill tray (`5px` padding, `1px solid #E2E8F0`).
- **States:** Links (`13.5px`, `500`, `#334155`) hover to `#EEF2F6` track fill and activate to `#EBF5FF` fill with `#005A9E` semibold text via IntersectionObserver scroll-spy. Below `1024px`, the centered pill collapses into a `38px` square hamburger button toggling a full-width white drawer.

### Interactive Product Cinema & Playback Capsule
- **Cinema Window:** `1060px` max-width rounded desktop frame (`16px` radius, `--shadow-cinema`) combining simulated ShiftSpace top chrome (logo, `v2.1.0` pill, 6 segmented scene tabs, explicit `交互剧场 · 演示数据` label, pending backup badge) with a `360px` stage, live DOM-anchored virtual cursor with click ripple, bottom dark-slate narrator subtitle pill, and instant crossfade into verified real screenshots.
- **Playback Capsule:** `920px` floating white pill (`9999px` radius, `--shadow-capsule`) housing a `38px` circular cerulean play/pause button, scrubbable 6-node cerulean-to-cyan timeline rail (`role="slider"` with pointer & keyboard scrubbing), 6 chapter buttons, tabular timecode, and a segmented `动态演示 / 真实截图` mode switch.

## Do's and Don'ts

### Do:
- **Do** keep `#F4F6F9` alabaster as the primary canvas and `#FFFFFF` with `1px solid #E2E8F0` hairlines as working surfaces so web surfaces remain visually continuous with `FluentTheme.xaml`.
- **Do** lock L0–L3 semantic badges strictly to Crimson (`#C42B1C`), Emerald (`#0F7B4B`), Cerulean (`#005A9E`), and Amber (`#B45309`) with their paired soft fills and borders.
- **Do** label synthetic demonstration metrics explicitly (`演示数据`) and pair interactive simulations with real, unedited application screenshots.
- **Do** apply `tabular-nums` to all disk sizes, percentages, file counts, version numbers, and timecodes, and use inline 24×24 stroke SVGs (`stroke-width: 2–2.2`) for every icon.
- **Do** preserve `prefers-reduced-motion: reduce` support by pausing automated cinema playback and effort-matrix animation and collapsing CSS transition durations.

### Don't:
- **Don't** flip the page canvas or primary application surfaces into a dark-mode neon theme; restrict `#0F172A` dark slate strictly to isolated technical embeds (MCP JSON code shells, pixel-matrix telemetry, narrator overlays, and lightbox backdrops).
- **Don't** invent eyebrow/kicker labels above headlines, emoji/icon-font glyphs, or hard offset drop shadows.
- **Don't** nest shadowed cards inside shadowed cards; use `#F8FAFC` subtle inset wells or `1px solid #E2E8F0` horizontal dividers instead.
- **Don't** repurpose L0 Crimson or L1 Emerald as generic decorative accents unrelated to safety admission or verification status.
- **Don't** fabricate user counts, third-party logos, or unverified benchmark claims in UI copy or visual badges.

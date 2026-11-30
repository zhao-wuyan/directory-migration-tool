# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Stack

Plain static HTML/CSS/ES Modules in `website/` directory, deployed to GitHub Pages (`https://zhao-wuyan.github.io/ShiftSpaceTool/`) via GitHub Actions workflow on push to `master`. Zero build-step runtime dependency; leaves existing `docs/` design documentation untouched.

## Users

Windows 10/11 (x64) power users, developers, gamers, and everyday PC users facing a red/full C: drive (`空间紧张`) who are reluctant to trust opaque "one-click optimizer" cleaners that silently delete personal data or break installed apps.

## Product Purpose

**清移空间助手 (ShiftSpace)** is an all-in-one Windows disk space governance desktop tool (.NET 10 + WPF) that combines read-only NTFS MFT instant scanning, three-tier safe cache/Docker cleanup with same-volume quarantine, transparent NTFS symbolic-link migration with hardlink topology reconstruction, built-in BYOK/local AI diagnosis + zero-execution-authority external MCP bridge, and transaction-grade global backup verification.

The official website (`website/`) must make a first-time visitor immediately understand what ShiftSpace solves, trust its non-destructive safety architecture, experience how every core feature works through an interactive video-like product cinema paired with real app screenshots, and download the right build (GitHub Release or AtomGit China mirror).

## Positioning

Unlike conventional Windows cleaners that silently purge files or generic symlink utilities with no safety net, ShiftSpace enforces **architectural non-destructiveness end-to-end**:
- **Zero-execution-authority AI & MCP**: built-in AI and external MCP (`ShiftSpace.McpBridge.exe`, NativeAOT stdio + local Named Pipe, zero open network ports, 3-tool progressive routing) can only inspect `<USER>`-redacted metadata and submit unchecked proposals to a unified human review dialog.
- **L0–L3 unified admission policy**: L0 system/critical paths are hard-denied everywhere; L2 apps (Docker/WSL2, OneDrive) surface native migration guidance instead of risky symlinks.
- **Backup-first & reversible by default**: file cache cleanup moves to an ACL-protected same-volume quarantine first; migrations bind `VolumeGuid + FileId`, preserve directory Owner/ACL/Audit, reconstruct intra-directory hardlinks without space bloat, support >260-char extended paths, and never auto-delete source backups until verified by the user.

## Operating Context

- Desktop runtime: Windows 10/11 x64, Administrator (UAC) or Windows Developer Mode, local fixed NTFS volumes (ReFS read-only scan).
- Distribution channels: GitHub Releases (`https://github.com/zhao-wuyan/ShiftSpaceTool/releases/latest`) and AtomGit China mirror (`https://atomgit.com/zhao-wuyan/ShiftSpaceTool/releases`).
- Release artifacts: Self-contained full build (`清移空间助手-v{ver}.exe`, no .NET install required) and framework-dependent lite build (`清移空间助手-v{ver}-lite.exe`, requires .NET 10 Desktop Runtime), with built-in dual-source update detection (`v2.0.2+`).
- Typical 5-stage user workflow:
  1. Overview (`概览`): check drive pressure, admin status, available NTFS targets, pending backups & quarantine.
  2. Disk Scan (`磁盘扫描`): second-level read-only NTFS MFT scan, directory tree & large-app views, L0–L3 badges, Chinese folder explanations.
  3. Safe Cleanup (`垃圾清理`): 3-tier recommendations (1 档建议 / 2 档按需 / 3 档谨慎), Docker resource cleanup (`v2.1.0`), Maven/npm private dependency default protection (`v2.1.0`), same-volume quarantine & official DISM channel.
  4. Seamless Migration (`无感迁移`): batch queue from scan, one-click presets, or manual/restore/repair modes; hardlink-aware copy, ACL preservation, process lock pre-check, >260 char long paths.
  5. AI / MCP & Backup Verification (`AI 诊断 / 外部 MCP / 备份管理`): BYOK/Ollama diagnosis with pixel-matrix effort slider, one-click Claude/Cursor/Codex/Antigravity MCP JSON config, unified unchecked review modal, then post-use verification & double-confirmed Recycle Bin release.

## Capabilities and Constraints

- Current version in `version.json` & `CHANGELOG.md`: `v2.1.0` (MIT License, open source).
- Interactive demonstration requirement: provide a video-like interactive "Product Cinema" (`交互式产品剧场`) with timeline scrubbing, play/pause, auto-advancing chapters, animated cursor/clicks/progress/space-reclaim transitions, plus interactive manual exploration and a real-screenshot comparison toggle/viewer.
- Must not invent fake user counts, fake enterprise customer logos, fake star counts, or unverified benchmark numbers. Synthetic demo paths/sizes inside the interactive theater must be clearly styled/labeled as demonstration data (`演示数据` / `Demo`).
- Primary language: Simplified Chinese (`zh-CN`), matching the product UI and documentation.

## Brand Commitments

- Full Chinese name: `清移空间助手`
- Short Chinese name (UI header only): `清移空间`
- English short name: `ShiftSpace` (MCP server key: `shiftspace`, bridge binary: `ShiftSpace.McpBridge.exe`)
- Repository name: `ShiftSpaceTool`
- Slogan: `智清移 · 知轻易`
- Author & community acknowledgment: `诏无言` / LINUX DO community (`https://linux.do/`) / MIT License.
- Existing official app icon: `MoveWithSymlinkWPF/Resources/app-icon.svg` (royal blue rounded-square badge with folder-to-folder shift arrow and clean storage motif).

## Evidence on Hand

- Real application screenshots in `docs/v2/images/`:
  - `01-overview.png` (空间概览首页)
  - `02-disk-scan.png` (NTFS 磁盘扫描与 L0–L3 安全准入)
  - `03-cleanup.png` (三档分级安全垃圾清理与同卷隔离区)
  - `04-ai-assistant.png` (AI 空间诊断中心)
  - `05-mcp-integration.png` (外部 Agent 本地 MCP 接入)
  - `06-backup-center.png` (全局备份管理与安全核验中心)
  - `mcp建议.png` (AI / MCP 清理建议统一审阅弹窗)
- Official vector icon: `MoveWithSymlinkWPF/Resources/app-icon.svg`
- Version & release history: `version.json` (`2.1.0`), `CHANGELOG.md`, `README.md`
- Absences (do not fabricate): no third-party press quotes, no external user testimonials, no verified download counters, no real MP4 screen recordings.

## Product Principles

1. **Show the mechanism, not slogans**: let visitors see MFT scanning, L0–L3 gates, symlink redirection, quarantine, and unchecked AI review happening live.
2. **Safety is structural, never cosmetic**: communicate exact guarantees (VolumeGuid + FileId binding, ACL preservation, physical zero-execution-authority MCP, never auto-deleting backups) with precision.
3. **Interactive cinema over passive text**: every major feature should be watchable like a guided product film and inspectable at the visitor's own pace.
4. **Honest open-source provenance**: link directly to real GitHub Releases, AtomGit China mirror, source code, and CHANGELOG; never inflate metrics or fabricate social proof.

/* ==========================================================================
   ShiftSpace Interactive Product Cinema Engine (8-Act Real Workflow)
   Mirrors the authentic MainWindow.xaml navigation and real screen transitions:
   01 Overview -> 02 Disk Scan -> 03 Disk Scan Queue & Batch Migration ->
   04 3-Tier Safe Cleanup -> 05 Manual Restore & Repair ->
   06 Built-in AI Chat -> 07 External MCP & Unified Proposal Review ->
   08 Global Backup Verification & Space Reclaimed
   ========================================================================== */

const CHAPTER_DURATION = 10; // seconds per act (8 acts = 80s total)
const CHAPTERS = [
  {
    id: 0,
    label: '概览',
    code: '01 / 08',
    screenshot: 'assets/screenshots/01-overview.png',
    shotTitle: '空间概览首页 — 本机 NTFS 卷与待核验资产一览',
    beats: [
      { t: 0.0, text: '启动「概览」一屏看清各盘余量、管理员权限与可用 NTFS 目标盘', target: '#ovDriveC', click: false },
      { t: 3.4, text: '系统盘 C: 已用 88% 触发空间紧张预警，D:/E: 标记为推荐目标盘', target: '#ovCardClean', click: false },
      { t: 6.8, text: '点击「进入扫描」，秒级定位系统盘空间占用大户', target: '#ovScanBtn', click: true }
    ]
  },
  {
    id: 1,
    label: 'MFT扫盘',
    code: '02 / 08',
    screenshot: 'assets/screenshots/02-disk-scan.png',
    shotTitle: 'NTFS MFT 极速磁盘扫描与 L0–L3 安全准入',
    beats: [
      { t: 0.0, text: '只读解析原始 NTFS MFT，2.4 秒定位 612,480 个文件占用分布', target: '#scanRowWechat', click: false },
      { t: 2.5, text: '勾选 L1 推荐目录 WeChat Files（56.80 GB），零外部硬链接', target: '#scanRowWechat', click: true },
      { t: 5.2, text: 'Docker 识别为 L2 原生引导禁止直勾，Windows 由 L0 硬拒绝锁定', target: '#scanRowDocker', click: false },
      { t: 7.4, text: '再勾选 L3 Ollama 模型（31.60 GB）并点击「前往迁移清单 (2)」', target: '#scanQueueBtn', click: true }
    ]
  },
  {
    id: 2,
    label: '批量迁移',
    code: '03 / 08',
    screenshot: 'assets/screenshots/02-disk-scan.png',
    shotTitle: '磁盘扫描 › 待迁移清单与串行批量迁移',
    beats: [
      { t: 0.0, text: '承接刚勾选的 2 项待迁移清单（88.40 GB）：计划冻结、占用预检并启动镜像复制', target: '#migrateStages', click: false },
      { t: 3.4, text: '目标盘按 FileId 无损重建内部闭环硬链接，完整保留根目录 ACL 与 >260 超长路径', target: '#migratePipeFill', click: false },
      { t: 6.4, text: '原路径建立透明目录符号链接，源目录改名留存 .bak_ 备份（绝不自动删除）', target: '#migrateFinalBadge', click: false },
      { t: 8.2, text: '迁移完成待核验！点击顶栏「垃圾清理」，演示独立的系统与开发缓存清理流程', target: '#chromeTabCleanup', click: true }
    ]
  },
  {
    id: 3,
    label: '垃圾清理',
    code: '04 / 08',
    screenshot: 'assets/screenshots/03-cleanup.png',
    shotTitle: '三档分级安全垃圾清理与同卷隔离区',
    beats: [
      { t: 0.0, text: '独立「垃圾清理」页：按 1/2/3 档分层覆盖系统临时、Docker 冻结快照与开发包缓存', target: '#cleanRowWin', click: false },
      { t: 2.6, text: 'Maven / npm 自动默认保护本地与企业私有源，仅纳入公开可重建缓存', target: '#cleanRowNpm', click: true },
      { t: 5.4, text: '点击执行清理：缓存文件默认原子移入同卷受保护隔离区，随时可一键原位撤回', target: '#cleanupExecBtn', click: true },
      { t: 8.2, text: '15.80 GB 垃圾缓存已安全隔离；点击顶栏「手动模式」查看可逆还原与断链修复', target: '#chromeTabManual', click: true }
    ]
  },
  {
    id: 4,
    label: '手动模式',
    code: '05 / 08',
    screenshot: 'assets/screenshots/01-overview.png',
    shotTitle: '手动模式 — 自定义迁移、可逆还原与断链修复',
    beats: [
      { t: 0.0, text: '「手动模式」支持任意单个 NTFS 目录自定义迁移、调整线程数与 SHA-256 校验', target: '#mqPreset1', click: false },
      { t: 3.0, text: '选中已迁移符号链接时自动切入橙色「还原模式」，原盘反向还原并留存还原备份', target: '#mqModeBox', click: true },
      { t: 5.8, text: '若软链丢失但目标数据完好，自动出现绿色「修复链接」，不重复拷贝即可原地重建', target: '#mqPreset2', click: true },
      { t: 8.2, text: '不确定先清哪再迁哪？点击顶栏「AI 助手」体验内置 AI 空间诊断对话', target: '#chromeBtnAi', click: true }
    ]
  },
  {
    id: 5,
    label: 'AI对话',
    code: '06 / 08',
    screenshot: 'assets/screenshots/04-ai-assistant.png',
    shotTitle: '内置 AI 空间诊断中心 — 双快照脱敏上下文与只读对话',
    beats: [
      { t: 0.0, text: '内置 AI 支持 DeepSeek / 通义千问 / OpenAI 与本地 Ollama，共享 <USER> 脱敏双快照', target: '#aiUserBubble', click: false },
      { t: 2.8, text: 'AI 仅调用只读工具分析空间占用与清理规则（思考等级像素滑块可调，绝不读文件内容）', target: '#aiToolTrace', click: false },
      { t: 5.5, text: '生成分步「先隔离清理 → 再无感迁移」腾空间规划，并附带 L2 原生引导提醒', target: '#aiReplyCard', click: false },
      { t: 7.8, text: '点击「统一查看与添加 (4 项)」，进入统一审阅弹窗逐条人工核实', target: '#aiOpenReviewBtn', click: true }
    ]
  },
  {
    id: 6,
    label: 'MCP审阅',
    code: '07 / 08',
    screenshot: 'assets/screenshots/07-mcp-review.png',
    shotTitle: '外部 Agent 本地 MCP 接入与 AI 建议统一审阅弹窗',
    beats: [
      { t: 0.0, text: '外部 Claude / Cursor / Codex 通过 NativeAOT MCP 只读接入（不开放网络端口，省 85% Token）', target: '#mcpLog2', click: false },
      { t: 3.0, text: '内置 AI 与外部 MCP 的全部建议均汇总至统一审阅弹窗，默认全不勾选、物理零执行权', target: '#reviewItem1', click: true },
      { t: 5.8, text: '你逐条核实路径与风险后人工勾选加入待办清单（绝不自动触发删除或迁移）', target: '#reviewConfirmBtn', click: true },
      { t: 8.2, text: '最后点击顶栏「备份管理」，演示启动软件核验正常后如何双确认释放原盘空间', target: '#chromeBtnBackup', click: true }
    ]
  },
  {
    id: 7,
    label: '备份核验',
    code: '08 / 08',
    screenshot: 'assets/screenshots/06-backup-center.png',
    shotTitle: '全局备份管理中心与双确认回收释放',
    beats: [
      { t: 0.0, text: '「备份管理」按 VolumeGuid + FileId 绑定所有迁移与还原备份，绝不自动删除原盘数据', target: '#bakVerifyBtn', click: false },
      { t: 3.4, text: '实际启动微信确认正常后，点击「验证并释放」经独立双确认移入 Windows 回收站', target: '#bakVerifyBtn', click: true },
      { t: 6.6, text: '原盘备份移入回收站并清空后彻底释放物理空间，C 盘由 88% 降至 52%（+128.4 GB）', target: '#reclaimBigNum', click: false }
    ]
  }
];

const TOTAL_DURATION = CHAPTERS.length * CHAPTER_DURATION;

function formatTime(sec) {
  const s = Math.max(0, Math.min(TOTAL_DURATION, Math.floor(sec)));
  const mm = String(Math.floor(s / 60)).padStart(2, '0');
  const ss = String(s % 60).padStart(2, '0');
  return `${mm}:${ss}`;
}

export function initProductCinema() {
  const cinemaWindow = document.getElementById('cinemaWindow');
  const stage = document.getElementById('cinemaStage');
  const cursor = document.getElementById('cinemaCursor');
  const stepCodeEl = document.getElementById('cinemaStepCode');
  const subtitleEl = document.getElementById('cinemaSubtitleText');
  const playToggleBtn = document.getElementById('playToggleBtn');
  const iconPause = document.getElementById('iconPause');
  const iconPlay = document.getElementById('iconPlay');
  const timelineRail = document.getElementById('timelineRail');
  const timelineFill = document.getElementById('timelineFill');
  const timelineThumb = document.getElementById('timelineThumb');
  const timecodeEl = document.getElementById('timecodeDisplay');
  const modeAnimBtn = document.getElementById('modeAnimBtn');
  const modeShotBtn = document.getElementById('modeShotBtn');
  const shotImg = document.getElementById('cinemaScreenshotImg');
  const shotBadge = document.getElementById('cinemaScreenshotBadge');
  const chromeBackupBadge = document.getElementById('chromeBackupBadge');

  if (!cinemaWindow || !stage) return;

  const scenePanels = Array.from(document.querySelectorAll('[data-scene-panel]'));
  const appNavTabs = Array.from(document.querySelectorAll('.app-nav-tab, .app-ai-chip, .app-backup-chip'));
  const chapterBtns = Array.from(document.querySelectorAll('.chapter-btn'));
  const timelineNodes = Array.from(document.querySelectorAll('.timeline-node'));

  const prefersReduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  const state = {
    time: 0,
    playing: !prefersReduced,
    screenshotMode: false,
    activeChapter: -1,
    activeBeatKey: '',
    dragging: false,
    lastFrameTs: 0
  };

  function aimCursor(selector, doClick) {
    if (!cursor || state.screenshotMode) return;
    const target = selector ? cinemaWindow.querySelector(selector) : null;
    if (!target) return;
    const winRect = cinemaWindow.getBoundingClientRect();
    const targetRect = target.getBoundingClientRect();
    if (targetRect.width === 0 && targetRect.height === 0) return;

    const x = Math.max(16, Math.min(winRect.width - 28, targetRect.left - winRect.left + targetRect.width * 0.56));
    const y = Math.max(14, Math.min(winRect.height - 62, targetRect.top - winRect.top + targetRect.height * 0.54));
    cursor.style.transform = `translate3d(${x}px, ${y}px, 0)`;

    if (doClick) {
      cursor.classList.remove('is-clicking');
      void cursor.offsetWidth;
      cursor.classList.add('is-clicking');
    }
  }

  function applySceneChoreography(chapterIdx, localTime) {
    // Act 1: Overview
    if (chapterIdx === 0) {
      const cardScan = document.getElementById('ovCardScan');
      const cardClean = document.getElementById('ovCardClean');
      const scanBtn = document.getElementById('ovScanBtn');
      if (cardScan) cardScan.classList.toggle('is-focus', localTime >= 6.4);
      if (cardClean) cardClean.classList.toggle('is-focus', localTime >= 3.2 && localTime < 6.4);
      if (scanBtn) scanBtn.classList.toggle('is-pulse', localTime >= 6.8);
      if (chromeBackupBadge) chromeBackupBadge.textContent = '2';
    }

    // Act 2: NTFS MFT Scan
    if (chapterIdx === 1) {
      const counter = document.getElementById('scanCounterText');
      const rowWechat = document.getElementById('scanRowWechat');
      const checkWechat = document.getElementById('scanCheckWechat');
      const rowDocker = document.getElementById('scanRowDocker');
      const rowOllama = document.getElementById('scanRowOllama');
      const checkOllama = document.getElementById('scanCheckOllama');
      const queueBtn = document.getElementById('scanQueueBtn');
      const queueText = document.getElementById('scanQueueText');
      const detailBadge = document.getElementById('scanDetailBadge');
      const detailTitle = document.getElementById('scanDetailTitle');
      const detailPath = document.getElementById('scanDetailPath');
      const detailNote = document.getElementById('scanDetailNote');

      const scanProgress = Math.min(1, localTime / 2.0);
      const files = Math.round(612480 * scanProgress).toLocaleString('zh-CN');
      const gb = (448.6 * scanProgress).toFixed(1);
      const sec = (2.4 * scanProgress).toFixed(1);
      if (counter) counter.textContent = `已扫 ${gb} GB · ${files} 文件 · 耗时 ${sec} s`;

      const wechatChecked = localTime >= 2.5;
      const dockerFocused = localTime >= 5.2 && localTime < 7.4;
      const ollamaChecked = localTime >= 7.4;

      if (rowWechat) rowWechat.classList.toggle('is-selected', wechatChecked && !dockerFocused && !ollamaChecked);
      if (checkWechat) checkWechat.classList.toggle('is-checked', wechatChecked);
      if (rowDocker) rowDocker.classList.toggle('is-selected', dockerFocused);
      if (rowOllama) rowOllama.classList.toggle('is-selected', ollamaChecked);
      if (checkOllama) checkOllama.classList.toggle('is-checked', ollamaChecked);
      if (queueBtn) {
        const count = (wechatChecked ? 1 : 0) + (ollamaChecked ? 1 : 0);
        if (queueText) queueText.textContent = `前往迁移清单 (${count})`;
        queueBtn.classList.toggle('is-pulse', localTime >= 7.6);
      }

      if (detailBadge && detailTitle && detailPath && detailNote) {
        if (dockerFocused) {
          detailBadge.className = 'sc-pill blue';
          detailBadge.textContent = 'L2 原生引导';
          detailTitle.textContent = 'Docker Desktop / WSL2';
          detailPath.textContent = 'C:\\Users\\Demo\\AppData\\Local\\Docker';
          detailNote.textContent = '存在官方数据盘迁移入口，磁盘扫描默认禁止直接符号链接迁移，点击可查看原生迁移步骤。';
        } else if (ollamaChecked) {
          detailBadge.className = 'sc-pill amber';
          detailBadge.textContent = 'L3 人工确认';
          detailTitle.textContent = 'Ollama 本地模型权重';
          detailPath.textContent = 'C:\\Users\\Demo\\.ollama\\models';
          detailNote.textContent = '非系统核心目录，无外部硬链接；经用户显式确认后可安全加入批量无感迁移队列。';
        } else {
          detailBadge.className = 'sc-pill green';
          detailBadge.textContent = 'L1 推荐迁移';
          detailTitle.textContent = '微信 / WeChat Files';
          detailPath.textContent = 'C:\\Users\\Demo\\Documents\\WeChat Files';
          detailNote.textContent = '命中内置 L1 推荐规则；无外部硬链接、无重解析点嵌套，实占 56.80 GB（零空间膨胀）。';
        }
      }
    }

    // Act 3: Disk Scan Sub-view — Batch Symlink Migration
    if (chapterIdx === 2) {
      const stagesWrap = document.getElementById('migrateStages');
      const pipeFill = document.getElementById('migratePipeFill');
      const speedText = document.getElementById('migrateSpeedText');
      const sourceTag = document.getElementById('migrateSourceTag');
      const linkLabel = document.getElementById('migrateLinkLabel');
      const finalBadge = document.getElementById('migrateFinalBadge');

      const pct = Math.min(100, Math.round((localTime / 6.4) * 100));
      const stageIdx = localTime < 1.2 ? 1 : localTime < 4.2 ? 2 : localTime < 5.6 ? 3 : localTime < 6.8 ? 4 : 5;

      if (stagesWrap) {
        const items = stagesWrap.querySelectorAll('.m-stage');
        items.forEach((el, idx) => {
          el.classList.toggle('is-done', idx < stageIdx || (stageIdx === 5 && idx === 5));
          el.classList.toggle('is-active', idx === stageIdx && stageIdx < 5);
        });
      }
      if (pipeFill) pipeFill.style.width = `${pct}%`;
      if (speedText) speedText.textContent = pct >= 100 ? '56.80 GB · 100%' : `642 MB/s · ${pct}%`;
      if (sourceTag) {
        sourceTag.textContent = localTime >= 6.4 ? '符号链接已就绪' : '复制镜像中';
        sourceTag.className = localTime >= 6.4 ? 'sc-pill green' : 'sc-pill blue';
      }
      if (linkLabel) linkLabel.textContent = localTime >= 6.4 ? 'mklink /D 透明建链' : 'Robocopy 8 线程';
      if (finalBadge) finalBadge.textContent = localTime >= 7.0 ? '迁移完成 · 源备份已保全' : '事务身份绑定中';
    }

    // Act 4: 3-Tier Safe Cleanup & Same-Volume Quarantine
    if (chapterIdx === 3) {
      const cleanRowWin = document.getElementById('cleanRowWin');
      const cleanRowDocker = document.getElementById('cleanRowDocker');
      const cleanRowNpm = document.getElementById('cleanRowNpm');
      const cleanCheckNpm = document.getElementById('cleanCheckNpm');
      const execBtn = document.getElementById('cleanupExecBtn');
      const progFill = document.getElementById('cleanupProgFill');
      const statusLabel = document.getElementById('cleanupStatusLabel');
      const sizeTotal = document.getElementById('cleanupSizeTotal');
      const qCount = document.getElementById('cleanupQuarantineCount');

      const npmChecked = localTime >= 2.6;
      const executing = localTime >= 5.4;
      const finished = localTime >= 7.8;

      if (cleanCheckNpm) cleanCheckNpm.classList.toggle('is-checked', npmChecked);
      if (cleanRowNpm) {
        cleanRowNpm.classList.toggle('is-checked', npmChecked && !finished);
        cleanRowNpm.classList.toggle('is-quarantined', finished);
      }
      if (cleanRowWin) cleanRowWin.classList.toggle('is-quarantined', finished);
      if (cleanRowDocker) cleanRowDocker.classList.toggle('is-quarantined', finished);

      if (sizeTotal) sizeTotal.textContent = npmChecked ? '15.80 GB' : '13.60 GB';
      if (execBtn) {
        execBtn.classList.toggle('is-pulse', localTime >= 5.2 && localTime < 6.4);
        execBtn.textContent = finished
          ? '已安全移入同卷隔离区'
          : executing
            ? '正在隔离归档中…'
            : `执行所选清理 (${npmChecked ? '15.80' : '13.60'} GB)`;
      }
      if (progFill) {
        const pct = !executing ? 0 : finished ? 100 : Math.min(96, Math.round(((localTime - 5.4) / 2.3) * 100));
        progFill.style.width = `${pct}%`;
        progFill.classList.toggle('is-done', finished);
      }
      if (statusLabel) {
        statusLabel.textContent = finished
          ? '已移入隔离区 · 随时可原位恢复'
          : executing
            ? '原子移入同卷隔离区（不永久删）'
            : npmChecked
              ? '已勾选 3 项可安全清理'
              : '已勾选 2 项可安全清理';
      }
      if (qCount) qCount.textContent = finished ? '隔离区暂存 · 1 批 (15.80 GB)' : '隔离区暂存 · 0 批';
    }

    // Act 5: Manual Mode (Reversible Restore & Broken-Link Repair)
    if (chapterIdx === 4) {
      const preset1 = document.getElementById('mqPreset1');
      const preset2 = document.getElementById('mqPreset2');
      const modeBox = document.getElementById('mqModeBox');
      const modeBadge = document.getElementById('mqModeBadge');
      const modeTitle = document.getElementById('mqModeTitle');
      const modePill = document.getElementById('mqModePill');
      const modeDesc = document.getElementById('mqModeDesc');
      const actionBtn = document.getElementById('mqActionBtn');

      const isRepair = localTime >= 5.8;
      if (preset1) preset1.classList.toggle('is-active', !isRepair);
      if (preset2) preset2.classList.toggle('is-active', isRepair);
      if (modeBox) modeBox.classList.toggle('is-repair', isRepair);
      if (modeBadge) {
        modeBadge.className = isRepair ? 'sc-pill green' : 'sc-pill amber';
        modeBadge.textContent = isRepair ? '自动识别：绿色修复链接' : '自动识别：橙色还原模式';
      }
      if (modeTitle) modeTitle.textContent = isRepair ? '绿色修复模式（原地重建链接）' : '橙色还原模式（独立安全事务）';
      if (modePill) {
        modePill.className = isRepair ? 'sc-pill green' : 'sc-pill amber';
        modePill.textContent = isRepair ? '目标数据完好' : '检测到符号链接';
      }
      if (modeDesc) {
        modeDesc.textContent = isRepair
          ? '源路径符号链接丢失但目标盘数据完整：不重复复制数据，直接安全重建目录符号链接。'
          : '将数据镜像复制回原路径并移除软链，原目标改名保留为 .bak_ 还原备份，核验后再双确认处理。';
      }
      if (actionBtn) {
        actionBtn.textContent = isRepair ? '原地修复符号链接' : '开始安全还原';
        actionBtn.classList.toggle('is-pulse', localTime >= 3.2 && localTime < 5.2);
      }
    }

    // Act 6: Built-in AI Space Diagnosis Chat
    if (chapterIdx === 5) {
      const trace = document.getElementById('aiToolTrace');
      const reply = document.getElementById('aiReplyCard');
      const openBtn = document.getElementById('aiOpenReviewBtn');

      if (trace) trace.classList.toggle('is-live', localTime >= 2.2);
      if (reply) reply.classList.toggle('is-live', localTime >= 4.8);
      if (openBtn) openBtn.classList.toggle('is-pulse', localTime >= 7.6);
    }

    // Act 7: External MCP & Unified Proposal Review Modal
    if (chapterIdx === 6) {
      const log2 = document.getElementById('mcpLog2');
      const log3 = document.getElementById('mcpLog3');
      const item1 = document.getElementById('reviewItem1');
      const check1 = document.getElementById('reviewCheck1');
      const item2 = document.getElementById('reviewItem2');
      const check2 = document.getElementById('reviewCheck2');
      const confirmBtn = document.getElementById('reviewConfirmBtn');

      if (log2) log2.classList.toggle('is-live', localTime >= 1.0);
      if (log3) log3.classList.toggle('is-live', localTime >= 2.2);

      const picked1 = localTime >= 3.0;
      const picked2 = localTime >= 4.6;
      if (item1) item1.classList.toggle('is-picked', picked1);
      if (check1) check1.classList.toggle('is-checked', picked1);
      if (item2) item2.classList.toggle('is-picked', picked2);
      if (check2) check2.classList.toggle('is-checked', picked2);
      if (confirmBtn) {
        confirmBtn.classList.toggle('is-pulse', localTime >= 5.6 && localTime < 7.2);
        confirmBtn.textContent = localTime >= 6.4 ? '已人工加入待办清单' : '人工勾选加入待办清单';
      }
    }

    // Act 8: Global Backup Verification & Space Reclaimed
    if (chapterIdx === 7) {
      const verifyBtn = document.getElementById('bakVerifyBtn');
      const stamp = document.getElementById('bakStamp');
      const statusTag = document.getElementById('bakStatusTag');
      const barFill = document.getElementById('reclaimBarFill');
      const pctText = document.getElementById('reclaimPctText');
      const bigNum = document.getElementById('reclaimBigNum');

      const stamped = localTime >= 3.8;
      if (verifyBtn) {
        verifyBtn.classList.toggle('is-pulse', localTime >= 3.2 && localTime < 4.2);
        verifyBtn.textContent = stamped ? '已回收释放' : '验证并释放';
      }
      if (stamp) stamp.classList.toggle('is-stamped', stamped);
      if (statusTag) statusTag.textContent = stamped ? '备份已移入回收站' : '软件已启动核验';
      if (barFill) {
        barFill.style.width = stamped ? '52%' : '88%';
        barFill.className = stamped ? 'ov-meter-fill green' : 'ov-meter-fill red';
      }
      if (pctText) pctText.textContent = stamped ? '已用 88% → 52%' : '待释放原盘备份 · 已用 88%';
      if (bigNum) bigNum.textContent = stamped ? '+128.4 GB' : '待释放 128.4 GB';
      if (chromeBackupBadge) chromeBackupBadge.textContent = stamped ? '0' : '2';
    }
  }

  function renderAtTime(t, forceBeat = false) {
    const clamped = ((t % TOTAL_DURATION) + TOTAL_DURATION) % TOTAL_DURATION;
    state.time = clamped;

    const chapterIdx = Math.min(CHAPTERS.length - 1, Math.floor(clamped / CHAPTER_DURATION));
    const localTime = clamped - chapterIdx * CHAPTER_DURATION;
    const chapter = CHAPTERS[chapterIdx];

    if (chapterIdx !== state.activeChapter) {
      state.activeChapter = chapterIdx;
      scenePanels.forEach((p, idx) => p.classList.toggle('is-active', idx === chapterIdx));
      appNavTabs.forEach((tab) => {
        const scenesAttr = tab.dataset.scenes
          ? tab.dataset.scenes.split(',').map(Number)
          : [Number(tab.dataset.scene)];
        const active = scenesAttr.includes(chapterIdx);
        tab.classList.toggle('is-active', active);
        if (tab.getAttribute('role') === 'tab') {
          tab.setAttribute('aria-selected', String(active));
        }
      });
      chapterBtns.forEach((btn, idx) => btn.classList.toggle('is-active', idx === chapterIdx));
      if (stepCodeEl) stepCodeEl.textContent = chapter.code;
      if (shotImg) {
        shotImg.src = chapter.screenshot;
        shotImg.alt = chapter.shotTitle;
      }
      if (shotBadge) shotBadge.textContent = `${chapter.shotTitle} · 点击放大`;
    }

    let activeBeatIdx = 0;
    for (let i = 0; i < chapter.beats.length; i += 1) {
      if (localTime >= chapter.beats[i].t) activeBeatIdx = i;
    }
    const beat = chapter.beats[activeBeatIdx];
    const beatKey = `${chapterIdx}:${activeBeatIdx}`;
    if (beatKey !== state.activeBeatKey || forceBeat) {
      state.activeBeatKey = beatKey;
      if (subtitleEl) subtitleEl.textContent = beat.text;
      requestAnimationFrame(() => aimCursor(beat.target, beat.click));
    }

    applySceneChoreography(chapterIdx, localTime);

    const pct = (clamped / TOTAL_DURATION) * 100;
    if (timelineFill) timelineFill.style.width = `${pct}%`;
    if (timelineThumb) timelineThumb.style.left = `${pct}%`;
    timelineNodes.forEach((node, idx) => {
      node.classList.toggle('is-passed', idx <= chapterIdx);
    });
    if (timelineRail) timelineRail.setAttribute('aria-valuenow', String(Math.round(pct)));
    if (timecodeEl) timecodeEl.textContent = `${formatTime(clamped)} / ${formatTime(TOTAL_DURATION)}`;
  }

  function setPlaying(shouldPlay) {
    state.playing = shouldPlay;
    if (iconPause) iconPause.style.display = shouldPlay ? 'block' : 'none';
    if (iconPlay) iconPlay.style.display = shouldPlay ? 'none' : 'block';
    if (playToggleBtn) {
      playToggleBtn.setAttribute('aria-label', shouldPlay ? '暂停演示' : '播放演示');
    }
  }

  function setScreenshotMode(isShot) {
    state.screenshotMode = isShot;
    cinemaWindow.classList.toggle('is-screenshot-mode', isShot);
    if (modeAnimBtn) {
      modeAnimBtn.classList.toggle('is-active', !isShot);
      modeAnimBtn.setAttribute('aria-pressed', String(!isShot));
    }
    if (modeShotBtn) {
      modeShotBtn.classList.toggle('is-active', isShot);
      modeShotBtn.setAttribute('aria-pressed', String(isShot));
    }
    if (!isShot) {
      renderAtTime(state.time, true);
    }
  }

  function jumpToChapter(idx) {
    const targetTime = idx * CHAPTER_DURATION + 0.1;
    renderAtTime(targetTime, true);
  }

  if (playToggleBtn) {
    playToggleBtn.addEventListener('click', () => setPlaying(!state.playing));
  }

  appNavTabs.forEach((tab) => {
    tab.addEventListener('click', () => {
      const idx = Number(tab.dataset.scene || 0);
      jumpToChapter(idx);
    });
  });

  chapterBtns.forEach((btn) => {
    btn.addEventListener('click', () => {
      const idx = Number(btn.dataset.chapter || 0);
      jumpToChapter(idx);
    });
  });

  if (modeAnimBtn) modeAnimBtn.addEventListener('click', () => setScreenshotMode(false));
  if (modeShotBtn) modeShotBtn.addEventListener('click', () => setScreenshotMode(true));

  if (shotImg) {
    shotImg.addEventListener('click', () => {
      const chapter = CHAPTERS[Math.max(0, state.activeChapter)];
      window.dispatchEvent(new CustomEvent('shiftspace:open-lightbox', {
        detail: { src: chapter.screenshot, title: chapter.shotTitle }
      }));
    });
  }

  const cleanupExecBtn = document.getElementById('cleanupExecBtn');
  if (cleanupExecBtn) {
    cleanupExecBtn.addEventListener('click', () => {
      renderAtTime(3 * CHAPTER_DURATION + 5.5, true);
    });
  }

  function scrubFromClientX(clientX) {
    if (!timelineRail) return;
    const rect = timelineRail.getBoundingClientRect();
    const ratio = Math.max(0, Math.min(1, (clientX - rect.left) / rect.width));
    renderAtTime(ratio * TOTAL_DURATION, true);
  }

  if (timelineRail) {
    timelineRail.addEventListener('pointerdown', (e) => {
      state.dragging = true;
      timelineRail.setPointerCapture(e.pointerId);
      scrubFromClientX(e.clientX);
    });
    timelineRail.addEventListener('pointermove', (e) => {
      if (state.dragging) scrubFromClientX(e.clientX);
    });
    timelineRail.addEventListener('pointerup', (e) => {
      state.dragging = false;
      timelineRail.releasePointerCapture(e.pointerId);
    });
    timelineRail.addEventListener('keydown', (e) => {
      if (e.key === 'ArrowRight') {
        e.preventDefault();
        renderAtTime(state.time + 3, true);
      } else if (e.key === 'ArrowLeft') {
        e.preventDefault();
        renderAtTime(Math.max(0, state.time - 3), true);
      } else if (e.key === ' ') {
        e.preventDefault();
        setPlaying(!state.playing);
      }
    });
  }

  function tick(ts) {
    if (!state.lastFrameTs) state.lastFrameTs = ts;
    const dt = Math.min(0.1, (ts - state.lastFrameTs) / 1000);
    state.lastFrameTs = ts;

    if (state.playing && !state.dragging && !document.hidden) {
      renderAtTime(state.time + dt);
    }
    requestAnimationFrame(tick);
  }

  window.addEventListener('resize', () => renderAtTime(state.time, true));

  setPlaying(state.playing);
  renderAtTime(0, true);
  requestAnimationFrame(tick);
}

document.addEventListener('DOMContentLoaded', initProductCinema);

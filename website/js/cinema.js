/* ==========================================================================
   ShiftSpace Interactive Product Cinema Engine
   6-chapter automated playback with dynamic DOM-anchored cursor choreography,
   timeline scrubbing, manual interaction, and real screenshot crossfade.
   ========================================================================== */

const CHAPTER_DURATION = 12; // seconds per chapter
const CHAPTERS = [
  {
    id: 0,
    label: '概览',
    code: '01 / 06',
    screenshot: 'assets/screenshots/01-overview.png',
    shotTitle: '空间概览首页 — 本机 NTFS 卷与待核验资产一览',
    beats: [
      { t: 0.0, text: '启动一屏看清各盘余量、管理员权限与可用 NTFS 目标盘', target: '#ovDriveC', click: false },
      { t: 3.4, text: '系统盘 C: 已用 88% 触发空间紧张预警，D:/E: 标记为推荐目标盘', target: '#ovCardClean', click: false },
      { t: 7.2, text: '点击「进入扫描」，秒级定位系统盘空间占用大户', target: '#ovScanBtn', click: true }
    ]
  },
  {
    id: 1,
    label: 'MFT 扫盘',
    code: '02 / 06',
    screenshot: 'assets/screenshots/02-disk-scan.png',
    shotTitle: 'NTFS MFT 极速磁盘扫描与 L0–L3 安全准入',
    beats: [
      { t: 0.0, text: '只读解析原始 NTFS MFT，2.4 秒定位 612,480 个文件占用分布', target: '#scanRowWechat', click: false },
      { t: 3.0, text: '勾选 L1 推荐迁移目录 WeChat Files（56.80 GB），零外部硬链接', target: '#scanRowWechat', click: true },
      { t: 6.2, text: 'Docker 识别为 L2 原生引导，Windows 系统目录由 L0 硬拒绝锁定', target: '#scanRowDocker', click: false },
      { t: 8.8, text: '再勾选 L3 Ollama 本地模型（31.60 GB）并进入待迁移清单', target: '#scanQueueBtn', click: true }
    ]
  },
  {
    id: 2,
    label: '安全清理',
    code: '03 / 06',
    screenshot: 'assets/screenshots/03-cleanup.png',
    shotTitle: '三档分级安全垃圾清理与同卷隔离区',
    beats: [
      { t: 0.0, text: '按 1/2/3 档清晰分层：Windows 临时、Docker 构建缓存与开发者包缓存', target: '#cleanRowWin', click: false },
      { t: 3.2, text: 'Maven / npm 自动默认保护本地与企业私有源，仅纳入公开可重建缓存', target: '#cleanRowNpm', click: true },
      { t: 6.5, text: '点击执行清理：所有文件缓存默认移入同卷受保护隔离区，随时可撤回', target: '#cleanupExecBtn', click: true },
      { t: 9.6, text: '15.80 GB 已安全转入同卷隔离区，确认无误后再彻底释放', target: '#cleanupQuarantineCount', click: false }
    ]
  },
  {
    id: 3,
    label: '无感迁移',
    code: '04 / 06',
    screenshot: 'assets/screenshots/02-disk-scan.png',
    shotTitle: '硬链接感知批量无感迁移与 >260 超长路径支持',
    beats: [
      { t: 0.0, text: '冻结迁移计划并完成文件占用预检，启动 Robocopy 8 线程镜像复制', target: '#migrateStages', click: false },
      { t: 4.0, text: '目标盘按 FileId 无损重建内部闭环硬链接，完整保留 Owner / ACL 权限', target: '#migratePipeFill', click: false },
      { t: 8.2, text: '原路径建立透明目录符号链接，源目录改名保留 .bak 备份绝不自动删', target: '#migrateFinalBadge', click: false }
    ]
  },
  {
    id: 4,
    label: 'AI & MCP',
    code: '05 / 06',
    screenshot: 'assets/screenshots/07-mcp-review.png',
    shotTitle: '内置 AI 与外部 MCP 统一审阅弹窗（默认全不勾选）',
    beats: [
      { t: 0.0, text: '外部 Agent 通过本机受限 MCP 只读读取 <USER> 脱敏目录树（不开放端口）', target: '#mcpLog2', click: false },
      { t: 3.6, text: 'AI 与 MCP 物理零执行权：全部建议汇总至统一审阅弹窗且默认全不勾选', target: '#reviewItem1', click: true },
      { t: 7.4, text: '你逐条核实路径与风险后人工勾选，点击加入待办清单（绝不立即执行）', target: '#reviewConfirmBtn', click: true }
    ]
  },
  {
    id: 5,
    label: '备份核验',
    code: '06 / 06',
    screenshot: 'assets/screenshots/06-backup-center.png',
    shotTitle: '全局备份管理中心与双确认回收释放',
    beats: [
      { t: 0.0, text: '全局备份中心按 VolumeGuid + FileId 绑定身份，记录每一次迁移与还原', target: '#bakVerifyBtn', click: false },
      { t: 3.8, text: '实际启动微信确认正常后，点击「验证并释放」经独立双确认移入回收站', target: '#bakVerifyBtn', click: true },
      { t: 7.5, text: '原盘备份安全回收，C 盘使用率从 88% 降至 52%，累计腾出 128.4 GB！', target: '#reclaimBigNum', click: false }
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
  const appNavTabs = Array.from(document.querySelectorAll('.app-nav-tab'));
  const chapterBtns = Array.from(document.querySelectorAll('.chapter-btn'));
  const timelineNodes = Array.from(document.querySelectorAll('.timeline-node'));

  const prefersReduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  const state = {
    time: 24.5, // Start slightly into Scene 3? Wait: start at 00:00 so visitor sees full journey from C: 88% -> 52%
    playing: !prefersReduced,
    screenshotMode: false,
    activeChapter: -1,
    activeBeatKey: '',
    dragging: false,
    lastFrameTs: 0
  };
  state.time = 0;

  // Helpers to move virtual cursor onto a real DOM element inside the stage
  function aimCursor(selector, doClick) {
    if (!cursor || state.screenshotMode) return;
    const target = selector ? stage.querySelector(selector) : null;
    if (!target) return;
    const stageRect = stage.getBoundingClientRect();
    const targetRect = target.getBoundingClientRect();
    if (targetRect.width === 0 && targetRect.height === 0) return;

    const x = Math.max(16, Math.min(stageRect.width - 28, targetRect.left - stageRect.left + targetRect.width * 0.62));
    const y = Math.max(16, Math.min(stageRect.height - 62, targetRect.top - stageRect.top + targetRect.height * 0.56));
    cursor.style.transform = `translate3d(${x}px, ${y}px, 0)`;

    if (doClick) {
      cursor.classList.remove('is-clicking');
      void cursor.offsetWidth;
      cursor.classList.add('is-clicking');
    }
  }

  function applySceneChoreography(chapterIdx, localTime) {
    // Scene 0: Overview
    if (chapterIdx === 0) {
      const cardScan = document.getElementById('ovCardScan');
      const cardClean = document.getElementById('ovCardClean');
      const scanBtn = document.getElementById('ovScanBtn');
      if (cardScan) cardScan.classList.toggle('is-focus', localTime >= 6.8);
      if (cardClean) cardClean.classList.toggle('is-focus', localTime >= 3.2 && localTime < 6.8);
      if (scanBtn) scanBtn.classList.toggle('is-pulse', localTime >= 7.2);
      if (chromeBackupBadge) chromeBackupBadge.textContent = '2';
    }

    // Scene 1: MFT Scan
    if (chapterIdx === 1) {
      const counter = document.getElementById('scanCounterText');
      const rowWechat = document.getElementById('scanRowWechat');
      const checkWechat = document.getElementById('scanCheckWechat');
      const rowDocker = document.getElementById('scanRowDocker');
      const rowOllama = document.getElementById('scanRowOllama');
      const checkOllama = document.getElementById('scanCheckOllama');
      const queueBtn = document.getElementById('scanQueueBtn');
      const detailBadge = document.getElementById('scanDetailBadge');
      const detailTitle = document.getElementById('scanDetailTitle');
      const detailPath = document.getElementById('scanDetailPath');
      const detailNote = document.getElementById('scanDetailNote');

      const scanProgress = Math.min(1, localTime / 2.2);
      const files = Math.round(612480 * scanProgress).toLocaleString('zh-CN');
      const gb = (448.6 * scanProgress).toFixed(1);
      const sec = (2.4 * scanProgress).toFixed(1);
      if (counter) counter.textContent = `已扫 ${gb} GB · ${files} 文件 · 耗时 ${sec} s`;

      const wechatChecked = localTime >= 3.0;
      const dockerFocused = localTime >= 6.2 && localTime < 8.8;
      const ollamaChecked = localTime >= 8.8;

      if (rowWechat) rowWechat.classList.toggle('is-selected', wechatChecked && !dockerFocused && !ollamaChecked);
      if (checkWechat) checkWechat.classList.toggle('is-checked', wechatChecked);
      if (rowDocker) rowDocker.classList.toggle('is-selected', dockerFocused);
      if (rowOllama) rowOllama.classList.toggle('is-selected', ollamaChecked);
      if (checkOllama) checkOllama.classList.toggle('is-checked', ollamaChecked);
      if (queueBtn) {
        const count = (wechatChecked ? 1 : 0) + (ollamaChecked ? 1 : 0);
        const queueText = document.getElementById('scanQueueText');
        if (queueText) queueText.textContent = `前往迁移清单 (${count})`;
        queueBtn.classList.toggle('is-pulse', localTime >= 9.2);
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

    // Scene 2: 3-Tier Safe Cleanup
    if (chapterIdx === 2) {
      const cleanRowWin = document.getElementById('cleanRowWin');
      const cleanRowDocker = document.getElementById('cleanRowDocker');
      const cleanRowNpm = document.getElementById('cleanRowNpm');
      const cleanCheckNpm = document.getElementById('cleanCheckNpm');
      const execBtn = document.getElementById('cleanupExecBtn');
      const progFill = document.getElementById('cleanupProgFill');
      const statusLabel = document.getElementById('cleanupStatusLabel');
      const sizeTotal = document.getElementById('cleanupSizeTotal');
      const qCount = document.getElementById('cleanupQuarantineCount');

      const npmChecked = localTime >= 3.2;
      const executing = localTime >= 6.5;
      const finished = localTime >= 9.4;

      if (cleanCheckNpm) cleanCheckNpm.classList.toggle('is-checked', npmChecked);
      if (cleanRowNpm) {
        cleanRowNpm.classList.toggle('is-checked', npmChecked && !finished);
        cleanRowNpm.classList.toggle('is-quarantined', finished);
      }
      if (cleanRowWin) cleanRowWin.classList.toggle('is-quarantined', finished);
      if (cleanRowDocker) cleanRowDocker.classList.toggle('is-quarantined', finished);

      if (sizeTotal) sizeTotal.textContent = npmChecked ? '15.80 GB' : '13.60 GB';
      if (execBtn) {
        execBtn.classList.toggle('is-pulse', localTime >= 6.4 && localTime < 7.5);
        execBtn.textContent = finished
          ? '已安全移入同卷隔离区'
          : executing
            ? '正在隔离归档中…'
            : `执行所选清理 (${npmChecked ? '15.80' : '13.60'} GB)`;
      }
      if (progFill) {
        const pct = !executing ? 0 : finished ? 100 : Math.min(96, Math.round(((localTime - 6.5) / 2.8) * 100));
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

    // Scene 3: Symlink Migration
    if (chapterIdx === 3) {
      const stagesWrap = document.getElementById('migrateStages');
      const pipeFill = document.getElementById('migratePipeFill');
      const speedText = document.getElementById('migrateSpeedText');
      const sourceTag = document.getElementById('migrateSourceTag');
      const linkLabel = document.getElementById('migrateLinkLabel');
      const finalBadge = document.getElementById('migrateFinalBadge');

      const pct = Math.min(100, Math.round((localTime / 8.5) * 100));
      const stageIdx = localTime < 1.5 ? 1 : localTime < 5.5 ? 2 : localTime < 7.2 ? 3 : localTime < 9.0 ? 4 : 5;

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
        sourceTag.textContent = localTime >= 8.2 ? '符号链接已就绪' : '复制镜像中';
        sourceTag.className = localTime >= 8.2 ? 'sc-pill green' : 'sc-pill blue';
      }
      if (linkLabel) linkLabel.textContent = localTime >= 8.2 ? 'mklink /D 透明建链' : 'Robocopy 8 线程';
      if (finalBadge) finalBadge.textContent = localTime >= 9.0 ? '迁移完成 · 源备份已保全' : '事务身份绑定中';
    }

    // Scene 4: AI & MCP Zero-Exec Review
    if (chapterIdx === 4) {
      const log2 = document.getElementById('mcpLog2');
      const log3 = document.getElementById('mcpLog3');
      const item1 = document.getElementById('reviewItem1');
      const check1 = document.getElementById('reviewCheck1');
      const item2 = document.getElementById('reviewItem2');
      const check2 = document.getElementById('reviewCheck2');
      const confirmBtn = document.getElementById('reviewConfirmBtn');

      if (log2) log2.classList.toggle('is-live', localTime >= 1.2);
      if (log3) log3.classList.toggle('is-live', localTime >= 2.8);

      const picked1 = localTime >= 3.8;
      const picked2 = localTime >= 6.0;
      if (item1) item1.classList.toggle('is-picked', picked1);
      if (check1) check1.classList.toggle('is-checked', picked1);
      if (item2) item2.classList.toggle('is-picked', picked2);
      if (check2) check2.classList.toggle('is-checked', picked2);
      if (confirmBtn) {
        confirmBtn.classList.toggle('is-pulse', localTime >= 7.4);
        confirmBtn.textContent = localTime >= 8.6 ? '已人工加入待办清单' : '人工勾选加入待办清单';
      }
    }

    // Scene 5: Backup Verification & Space Reclaimed
    if (chapterIdx === 5) {
      const verifyBtn = document.getElementById('bakVerifyBtn');
      const stamp = document.getElementById('bakStamp');
      const statusTag = document.getElementById('bakStatusTag');
      const barFill = document.getElementById('reclaimBarFill');
      const pctText = document.getElementById('reclaimPctText');
      const bigNum = document.getElementById('reclaimBigNum');

      const stamped = localTime >= 4.2;
      if (verifyBtn) {
        verifyBtn.classList.toggle('is-pulse', localTime >= 3.6 && localTime < 4.5);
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

    // Switch active scene panel, top app tab, chapter dot, and synced real screenshot
    if (chapterIdx !== state.activeChapter) {
      state.activeChapter = chapterIdx;
      scenePanels.forEach((p, idx) => p.classList.toggle('is-active', idx === chapterIdx));
      appNavTabs.forEach((tab, idx) => {
        const active = idx === chapterIdx;
        tab.classList.toggle('is-active', active);
        tab.setAttribute('aria-selected', String(active));
      });
      chapterBtns.forEach((btn, idx) => btn.classList.toggle('is-active', idx === chapterIdx));
      if (stepCodeEl) stepCodeEl.textContent = chapter.code;
      if (shotImg) {
        shotImg.src = chapter.screenshot;
        shotImg.alt = chapter.shotTitle;
      }
      if (shotBadge) shotBadge.textContent = `${chapter.shotTitle} · 点击放大`;
    }

    // Update active beat & cursor position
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

    // Apply live state transitions for current scene
    applySceneChoreography(chapterIdx, localTime);

    // Update timeline rail, node markers & timecode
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

  // Event bindings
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

  // Click real screenshot inside cinema to open lightbox
  if (shotImg) {
    shotImg.addEventListener('click', () => {
      const chapter = CHAPTERS[Math.max(0, state.activeChapter)];
      window.dispatchEvent(new CustomEvent('shiftspace:open-lightbox', {
        detail: { src: chapter.screenshot, title: chapter.shotTitle }
      }));
    });
  }

  // Interactive clicking on the simulated cleanup button jumps right to its execution beat
  const cleanupExecBtn = document.getElementById('cleanupExecBtn');
  if (cleanupExecBtn) {
    cleanupExecBtn.addEventListener('click', () => {
      renderAtTime(2 * CHAPTER_DURATION + 6.6, true);
    });
  }

  // Timeline Scrubbing (Mouse + Touch + Keyboard)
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

  // Animation loop
  function tick(ts) {
    if (!state.lastFrameTs) state.lastFrameTs = ts;
    const dt = Math.min(0.1, (ts - state.lastFrameTs) / 1000);
    state.lastFrameTs = ts;

    if (state.playing && !state.dragging && !document.hidden) {
      renderAtTime(state.time + dt);
    }
    requestAnimationFrame(tick);
  }

  // Pause cursor drift on resize
  window.addEventListener('resize', () => renderAtTime(state.time, true));

  setPlaying(state.playing);
  renderAtTime(0, true);
  requestAnimationFrame(tick);
}

document.addEventListener('DOMContentLoaded', initProductCinema);

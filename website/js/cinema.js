/* ==========================================================================
   ShiftSpace Interactive Desktop Sandbox & Module-by-Module Cinema Engine
   - Faithful 1120x732 WPF Desktop UI on PC (zero build, pure ES modules)
   - Full fake-data interactivity across all pages, sub-views & modals
   - Module-by-module end-to-end auto-demo (6 Modules · 11 Acts)
   - Instant handoff to Free Interactive Mode on any user interaction
   ========================================================================== */

import { DemoStore } from './demo/store.js';
import { icon, escapeHtml } from './demo/icons.js';
import { renderOverviewView } from './demo/views/overview.js';
import { renderDiskScanView } from './demo/views/diskScan.js';
import { renderCleanupView } from './demo/views/cleanup.js';
import { renderManualView } from './demo/views/manual.js';
import { renderAiCenterView } from './demo/views/aiCenter.js';
import { renderBackupCenterView } from './demo/views/backupCenter.js';
import { renderAiReviewModal, renderBackupConfirmModal, renderBuildArtifactSettingsModal } from './demo/views/modals.js';
import { DEMO_MODULES, DEMO_ACTS, TOTAL_DURATION } from './demo/script.js';

const APP_BASE_WIDTH = 1120;
const APP_BASE_HEIGHT = 640;

const MOBILE_SLIDES = [
  { label: '空间概览', src: 'assets/screenshots/01-overview.png', caption: '一屏看清各盘余量、权限与待核验资产' },
  { label: 'MFT 扫盘', src: 'assets/screenshots/02-disk-scan.png', caption: '2.4 秒只读 MFT 目录树与 L0–L3 安全准入' },
  { label: '垃圾清理', src: 'assets/screenshots/03-cleanup.png', caption: '三档分级清理与同卷受保护隔离区' },
  { label: 'AI 诊断', src: 'assets/screenshots/04-ai-assistant.png', caption: '双快照脱敏上下文 + 三会话隔离对话' },
  { label: '外部 MCP', src: 'assets/screenshots/05-mcp-integration.png', caption: 'NativeAOT stdio 本地接入，物理零执行权' },
  { label: '统一审阅', src: 'assets/screenshots/07-mcp-review.png', caption: '所有 AI/MCP 建议默认全不勾选，逐条人工确认' },
  { label: '备份核验', src: 'assets/screenshots/06-backup-center.png', caption: 'VolumeGuid+FileId 绑定，双确认回收释放空间' }
];

function formatTime(sec) {
  const s = Math.max(0, Math.min(TOTAL_DURATION, Math.floor(sec)));
  const mm = String(Math.floor(s / 60)).padStart(2, '0');
  const ss = String(s % 60).padStart(2, '0');
  return `${mm}:${ss}`;
}

function getReleaseVersionText() {
  const el = document.querySelector('[data-release-version]');
  return (el && el.textContent.trim()) || 'v2.1.1';
}

export function initProductCinema() {
  const root = document.getElementById('cinemaRoot');
  if (!root) return;

  const store = new DemoStore();
  const prefersReduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  const player = {
    time: 0,
    playing: !prefersReduced,
    interactiveMode: prefersReduced,
    speed: 1,
    activeActIdx: -1,
    firedBeats: new Set(),
    pendingBeatTimers: [],
    focusSelector: null,
    dragging: false,
    expanded: false,
    lastFrameTs: 0,
    manualBatchTimer: null,
    mobileSlideIdx: 0
  };

  function clearPendingBeatTimers() {
    while (player.pendingBeatTimers.length) {
      clearTimeout(player.pendingBeatTimers.pop());
    }
  }

  function applyFocusHighlight() {
    ssWindowInner.querySelectorAll('.ss-demo-focus, .ss-demo-pressed').forEach((el) => {
      el.classList.remove('ss-demo-focus', 'ss-demo-pressed');
    });
    if (!player.playing || !player.focusSelector) return;
    const el = ssWindowInner.querySelector(player.focusSelector);
    if (el) el.classList.add('ss-demo-focus');
  }

  // Mount skeleton DOM once
  root.innerHTML = `
    <div class="cinema-desktop-shell" id="cinemaDesktopShell">
      <div class="ss-scale-stage" id="ssScaleStage">
        <div class="ss-window" id="ssWindow" role="region" aria-label="清移空间助手 1:1 交互式体验窗口">
          <div class="ss-window-inner" id="ssWindowInner"></div>
          <div class="cinema-cursor" id="cinemaCursor" aria-hidden="true">
            <div class="cursor-ripple"></div>
            <svg width="24" height="24" viewBox="0 0 24 24" fill="none">
              <path d="M5 3.5L19.5 11.2L12.6 13.1L9.8 19.8L5 3.5Z" fill="#0078D4" stroke="#FFFFFF" stroke-width="1.8" stroke-linejoin="round"/>
            </svg>
          </div>
        </div>
      </div>

      <!-- Integrated Narrator Bar + Module Playback Dock (Never covers the app UI) -->
      <div class="cinema-dock" id="cinemaDock" aria-label="演示与交互控制栏">
        <div class="cinema-narrator-bar">
          <div class="narrator-left">
            <span class="narrator-badge" id="narratorStepCode">01 / 11</span>
            <span class="narrator-text" id="narratorText">正在加载演示剧本...</span>
          </div>
          <div class="narrator-actions">
            <button type="button" class="dock-mini-btn" id="dockResetBtn" title="重置所有模拟数据">
              ${icon('rotateCcw')} <span>重置模拟数据</span>
            </button>
            <button type="button" class="dock-mini-btn" id="dockSpeedBtn" title="切换自动演示倍速">
              <span id="dockSpeedText">1.0×</span>
            </button>
            <button type="button" class="dock-mini-btn" id="dockExpandBtn" title="放大至全屏体验">
              ${icon('maximize')} <span id="dockExpandText">大屏体验</span>
            </button>
          </div>
        </div>

        <div class="cinema-controls-row">
          <button type="button" class="play-toggle-btn" id="playToggleBtn" aria-label="暂停或继续自动演示">
            <svg id="iconPause" width="16" height="16" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
              <rect x="6" y="4" width="4" height="16" rx="1"/><rect x="14" y="4" width="4" height="16" rx="1"/>
            </svg>
            <svg id="iconPlay" width="16" height="16" viewBox="0 0 24 24" fill="currentColor" style="display:none;" aria-hidden="true">
              <polygon points="6 4 20 12 6 20 6 4"/>
            </svg>
          </button>

          <div class="timeline-center">
            <div class="timeline-rail" id="timelineRail" role="slider" tabindex="0" aria-label="演示进度条" aria-valuemin="0" aria-valuemax="100" aria-valuenow="0">
              <div class="timeline-fill" id="timelineFill"></div>
              <div class="timeline-nodes" id="timelineNodes" aria-hidden="true">
                ${DEMO_MODULES.map((m) => {
                  const firstAct = DEMO_ACTS[m.acts[0]];
                  const startPct = firstAct ? (firstAct.start / TOTAL_DURATION) * 100 : 0;
                  return `<span class="timeline-node" data-mod-node="${m.id}" style="left: ${startPct}%;"></span>`;
                }).join('')}
              </div>
              <div class="timeline-thumb" id="timelineThumb"></div>
            </div>

            <div class="module-tabs-row" id="moduleTabsRow">
              ${DEMO_MODULES.map((m) => `
                <button type="button" class="module-pill-btn" data-module-jump="${m.id}">
                  <span class="mod-dot"></span>
                  <span>${m.label}</span>
                  <span class="mod-count">${m.acts.length > 1 ? `${m.acts.length}幕` : '1幕'}</span>
                </button>
              `).join('')}
            </div>
          </div>

          <div class="capsule-right">
            <span class="timecode tabular" id="timecodeDisplay">00:00 / ${formatTime(TOTAL_DURATION)}</span>
          </div>
        </div>
      </div>
    </div>

    <!-- Mobile (<768px) Clean Real-Screenshot Fallback -->
    <div class="cinema-mobile-fallback" id="cinemaMobileFallback">
      <div class="mob-shot-card">
        <div class="mob-shot-head">
          <span class="ss-pill blue">PC 端支持 1:1 交互沙盒</span>
          <span class="mob-shot-tip">点击截图可放大查看</span>
        </div>
        <div class="mob-shot-stage">
          <img id="mobShotImg" src="${MOBILE_SLIDES[0].src}" alt="${MOBILE_SLIDES[0].label}">
        </div>
        <div class="mob-shot-caption" id="mobShotCaption">${MOBILE_SLIDES[0].caption}</div>
        <div class="mob-shot-tabs" id="mobShotTabs">
          ${MOBILE_SLIDES.map((s, i) => `
            <button type="button" class="mob-tab-btn ${i === 0 ? 'is-active' : ''}" data-mob-idx="${i}">${s.label}</button>
          `).join('')}
        </div>
      </div>
    </div>
  `;

  const desktopShell = document.getElementById('cinemaDesktopShell');
  const scaleStage = document.getElementById('ssScaleStage');
  const ssWindow = document.getElementById('ssWindow');
  const ssWindowInner = document.getElementById('ssWindowInner');
  const cinemaDock = document.getElementById('cinemaDock');
  const cursorEl = document.getElementById('cinemaCursor');
  const narratorStepCode = document.getElementById('narratorStepCode');
  const narratorText = document.getElementById('narratorText');
  const playToggleBtn = document.getElementById('playToggleBtn');
  const iconPause = document.getElementById('iconPause');
  const iconPlay = document.getElementById('iconPlay');
  const timelineRail = document.getElementById('timelineRail');
  const timelineFill = document.getElementById('timelineFill');
  const timelineThumb = document.getElementById('timelineThumb');
  const timecodeDisplay = document.getElementById('timecodeDisplay');
  const dockResetBtn = document.getElementById('dockResetBtn');
  const dockSpeedBtn = document.getElementById('dockSpeedBtn');
  const dockSpeedText = document.getElementById('dockSpeedText');
  const dockExpandBtn = document.getElementById('dockExpandBtn');
  const dockExpandText = document.getElementById('dockExpandText');

  function renderActivePageHtml() {
    const page = store.getState().activePage;
    switch (page) {
      case 'scan': return renderDiskScanView(store);
      case 'cleanup': return renderCleanupView(store);
      case 'manual': return renderManualView(store);
      case 'ai': return renderAiCenterView(store);
      case 'backup': return renderBackupCenterView(store);
      default: return renderOverviewView(store);
    }
  }

  function renderAppShell() {
    const state = store.getState();
    const ver = getReleaseVersionText();
    const unverifiedCount = store.getUnverifiedBackupCount();

    // Preserve active text input focus & caret across store re-renders
    const activeEl = document.activeElement;
    const focusedAction = activeEl && ssWindowInner.contains(activeEl) ? activeEl.dataset?.inputAction : null;
    const selStart = focusedAction && typeof activeEl.selectionStart === 'number' ? activeEl.selectionStart : null;

    const modeStatusHtml = player.playing
      ? `<button type="button" class="ss-tb-mode is-auto" data-shell-action="enter-free">
           <span class="pulse-dot"></span> 自动演示中 · 点击任意处自由操作
         </button>`
      : `<div class="ss-tb-mode-group">
           <span class="ss-tb-mode is-free">自由体验中 · 假数据可任意点击</span>
           <button type="button" class="ss-tb-mini-btn" data-shell-action="resume-auto">${icon('play')} 继续演示</button>
         </div>`;

    const toastHtml = state.toast
      ? `<div class="ss-toast is-${state.toast.tone}" role="status">${icon('info')} <span>${escapeHtml(state.toast.text)}</span></div>`
      : '';

    ssWindowInner.innerHTML = `
      <!-- Authentic Windows 11 Title Bar -->
      <div class="ss-titlebar">
        <div class="ss-tb-left">
          <img src="assets/app-icon.svg" alt="" width="16" height="16">
          <span>清移空间助手 - ShiftSpace</span>
        </div>
        <div class="ss-tb-center">${modeStatusHtml}</div>
        <div class="ss-tb-controls">
          <button type="button" class="ss-win-btn" data-shell-action="minimize-hint" title="演示窗口不可最小化" aria-label="最小化">—</button>
          <button type="button" class="ss-win-btn" data-shell-action="toggle-expand" title="${player.expanded ? '退出大屏体验' : '放大至大屏体验'}" aria-label="放大窗口">□</button>
          <button type="button" class="ss-win-btn close" data-shell-action="reset-demo" title="重置模拟数据" aria-label="重置演示">×</button>
        </div>
      </div>

      <!-- Authentic MainWindow.xaml Top Navigation Bar (一键迁移 hidden as requested) -->
      <div class="ss-topbar">
        <div class="ss-brand-block" data-action="nav-page" data-page="overview">
          <img src="assets/app-icon.svg" alt="" width="30" height="30">
          <div class="ss-brand-texts">
            <strong>清移空间</strong>
            <span class="tabular" data-release-version>${escapeHtml(ver)}</span>
          </div>
        </div>

        <div class="ss-nav-track" role="tablist" aria-label="软件主导航">
          <button type="button" id="ssNavOverview" class="ss-nav-btn ${state.activePage === 'overview' ? 'is-active' : ''}" data-action="nav-page" data-page="overview" role="tab" aria-selected="${state.activePage === 'overview'}">
            ${icon('grid')}<span>概览</span>
          </button>
          <button type="button" id="ssNavScan" class="ss-nav-btn ${state.activePage === 'scan' ? 'is-active' : ''}" data-action="nav-page" data-page="scan" role="tab" aria-selected="${state.activePage === 'scan'}">
            ${icon('radar')}<span>磁盘扫描</span>
          </button>
          <button type="button" id="ssNavCleanup" class="ss-nav-btn ${state.activePage === 'cleanup' ? 'is-active' : ''}" data-action="nav-page" data-page="cleanup" role="tab" aria-selected="${state.activePage === 'cleanup'}">
            ${icon('sparklesClean')}<span>垃圾清理</span>
          </button>
          <button type="button" id="ssNavManual" class="ss-nav-btn ${state.activePage === 'manual' ? 'is-active' : ''}" data-action="nav-page" data-page="manual" role="tab" aria-selected="${state.activePage === 'manual'}">
            ${icon('folderMove')}<span>手动模式</span>
          </button>
        </div>

        <div class="ss-topbar-right">
          <button type="button" id="ssNavAi" class="ss-top-ai-btn ${state.activePage === 'ai' ? 'is-active' : ''}" data-action="nav-page" data-page="ai">
            ${icon('sparkles')}<span>AI 助手</span>
          </button>
          <button type="button" id="ssNavBackup" class="ss-top-bak-btn ${state.activePage === 'backup' ? 'is-active' : ''}" data-action="nav-page" data-page="backup">
            ${icon('archive')}<span>备份管理</span>
            ${unverifiedCount > 0 ? `<span class="ss-bak-badge tabular">${unverifiedCount}</span>` : ''}
          </button>
          <button type="button" class="ss-top-guide-btn" data-action="toast" data-msg="这是 1:1 交互式网页沙盒（假数据模拟），你可以任意点击切换页面、勾选清理、体验隔离区撤回与 AI 审阅弹窗！" title="使用说明" aria-label="使用说明">
            ${icon('bookOpen')}
          </button>
        </div>
      </div>

      <!-- Main Viewport -->
      <div class="ss-viewport">
        ${renderActivePageHtml()}
        ${renderAiReviewModal(store)}
        ${renderBackupConfirmModal(store)}
        ${renderBuildArtifactSettingsModal(store)}
        ${toastHtml}
      </div>

      <!-- Authentic Bottom Status Bar -->
      <div class="ss-statusbar">
        <span>© 2025–2026 诏无言 · 玲珑星核用户社区爱好者 | 清移空间助手 <span data-release-version>${escapeHtml(ver)}</span></span>
        <span>智清移 · 知轻易 | Windows 空间清理与无感迁移</span>
      </div>
    `;

    if (focusedAction) {
      const nextInput = ssWindowInner.querySelector(`[data-input-action="${focusedAction}"]`);
      if (nextInput) {
        nextInput.focus();
        if (selStart !== null && nextInput.setSelectionRange) {
          nextInput.setSelectionRange(selStart, selStart);
        }
      }
    }
    applyFocusHighlight();
  }

  store.subscribe(renderAppShell);

  function updateScale() {
    if (!scaleStage || !ssWindow) return;
    if (window.innerWidth < 768) return;

    const dockH = cinemaDock ? cinemaDock.offsetHeight : 82;

    if (player.expanded) {
      // True spacious desktop dimensions in expanded theatre mode (crisp native layout, up to 1400x820)
      const expDockH = Math.max(88, cinemaDock ? cinemaDock.offsetHeight : 88);
      const availW = Math.max(760, window.innerWidth - 56);
      const availH = Math.max(460, window.innerHeight - expDockH - 52);
      const targetW = Math.max(APP_BASE_WIDTH, Math.min(1400, availW));
      const targetH = Math.max(APP_BASE_HEIGHT, Math.min(820, availH));

      const scaleByW = Math.min(1, availW / targetW);
      const scaleByH = Math.min(1, availH / targetH);
      const scale = Math.max(0.64, Math.min(scaleByW, scaleByH));

      ssWindow.style.width = `${Math.round(targetW)}px`;
      ssWindow.style.height = `${Math.round(targetH)}px`;
      ssWindow.style.transform = scale < 0.999 ? `scale(${scale})` : 'none';
      scaleStage.style.height = `${Math.round(targetH * scale)}px`;

      if (cinemaDock) {
        cinemaDock.style.maxWidth = `${Math.round(targetW * scale)}px`;
      }
      return;
    }

    const availWidth = scaleStage.clientWidth;
    // Fit Hero + authentic desktop window + compact playback dock cleanly inside one PC screen
    const stageTopDoc = scaleStage.getBoundingClientRect().top + window.scrollY;
    const topBudget = Math.max(180, Math.min(stageTopDoc, 275));
    const availHeight = Math.max(450, Math.min(APP_BASE_HEIGHT, window.innerHeight - topBudget - dockH - 22));

    const scaleByW = Math.min(1, availWidth / APP_BASE_WIDTH);
    const scaleByH = Math.min(1, availHeight / APP_BASE_HEIGHT);
    const scale = Math.max(0.64, Math.min(scaleByW, scaleByH));

    ssWindow.style.width = `${APP_BASE_WIDTH}px`;
    ssWindow.style.height = `${APP_BASE_HEIGHT}px`;
    ssWindow.style.transform = scale < 0.999 ? `scale(${scale})` : 'none';
    scaleStage.style.height = `${Math.round(APP_BASE_HEIGHT * scale)}px`;

    if (cinemaDock) {
      const targetDockW = Math.max(760, Math.min(availWidth, Math.round(APP_BASE_WIDTH * scale)));
      cinemaDock.style.maxWidth = `${targetDockW}px`;
    }
  }

  function aimCursor(selector, doClick = false) {
    if (!cursorEl || !player.playing) return;
    const target = selector ? ssWindowInner.querySelector(selector) : null;
    if (!target) return;
    const winRect = ssWindow.getBoundingClientRect();
    const targetRect = target.getBoundingClientRect();
    if (targetRect.width === 0 || targetRect.height === 0 || winRect.width === 0) return;

    // Convert viewport coordinates back into unscaled internal window coordinates
    const baseW = ssWindow.offsetWidth || APP_BASE_WIDTH;
    const baseH = ssWindow.offsetHeight || APP_BASE_HEIGHT;
    const scale = winRect.width / baseW;
    const x = Math.max(20, Math.min(baseW - 24, (targetRect.left - winRect.left) / scale + (targetRect.width / scale) * 0.52));
    const y = Math.max(20, Math.min(baseH - 24, (targetRect.top - winRect.top) / scale + (targetRect.height / scale) * 0.52));

    cursorEl.style.transform = `translate3d(${x}px, ${y}px, 0)`;
    if (doClick) {
      cursorEl.classList.remove('is-clicking');
      void cursorEl.offsetWidth;
      cursorEl.classList.add('is-clicking');
    }
  }

  function syncPlayerChrome() {
    if (iconPause) iconPause.style.display = player.playing ? 'block' : 'none';
    if (iconPlay) iconPlay.style.display = player.playing ? 'none' : 'block';
    if (cursorEl) cursorEl.classList.toggle('is-hidden', !player.playing);
    if (playToggleBtn) {
      playToggleBtn.setAttribute('aria-label', player.playing ? '暂停自动演示' : '继续自动演示');
    }
    if (dockSpeedText) dockSpeedText.textContent = `${player.speed.toFixed(1)}×`;
    if (dockExpandText) dockExpandText.textContent = player.expanded ? '退出大屏' : '大屏体验';
    desktopShell.classList.toggle('is-expanded', player.expanded);
    document.body.classList.toggle('cinema-fullscreen-lock', player.expanded);
    updateScale();
  }

  function pauseForUserInteraction(hintText) {
    if (player.playing) {
      clearPendingBeatTimers();
      player.focusSelector = null;
      player.playing = false;
      player.interactiveMode = true;
      if (narratorStepCode) narratorStepCode.textContent = '自由体验';
      if (narratorText) {
        narratorText.textContent = hintText || '已暂停自动演示进入「自由体验模式」—— 你可以任意点击导航、勾选目录、体验隔离区恢复或点播放键恢复自动演示';
      }
      syncPlayerChrome();
      renderAppShell();
    }
  }

  function startInteractiveBatchAnimation() {
    if (player.manualBatchTimer) clearInterval(player.manualBatchTimer);
    let pct = 14;
    player.manualBatchTimer = setInterval(() => {
      const { scan } = store.getState();
      if (scan.subView !== 'exec') {
        clearInterval(player.manualBatchTimer);
        player.manualBatchTimer = null;
        return;
      }
      pct = Math.min(100, pct + 14);
      const itemCount = Math.max(1, scan.checkedIds.length);
      const activeIdx = pct >= 55 && itemCount > 1 ? 1 : 0;
      const done = pct >= 100;
      store.setBatchProgress(pct, activeIdx, done);
      if (done) {
        clearInterval(player.manualBatchTimer);
        player.manualBatchTimer = null;
        store.showToast('模拟批量迁移完成！原盘 .bak_ 备份已登记到「备份管理」', 'success');
      }
    }, 520);
  }

  function findActIndexAtTime(t) {
    for (let i = 0; i < DEMO_ACTS.length; i += 1) {
      if (t < DEMO_ACTS[i].end) return i;
    }
    return DEMO_ACTS.length - 1;
  }

  function triggerBeat(beat, immediate = false) {
    if (narratorText) narratorText.textContent = beat.text;
    player.focusSelector = beat.target || null;
    applyFocusHighlight();

    // Instant replay when user scrubs timeline manually
    if (immediate) {
      if (beat.action) beat.action(store);
      requestAnimationFrame(() => aimCursor(beat.target, false));
      return;
    }

    // Authentic human timing: glide cursor onto target -> click ripple + press -> trigger state change
    requestAnimationFrame(() => aimCursor(beat.target, false));

    if (beat.click) {
      const tClick = setTimeout(() => {
        if (!player.playing) return;
        const el = beat.target ? ssWindowInner.querySelector(beat.target) : null;
        if (el) {
          el.classList.add('ss-demo-pressed');
          aimCursor(beat.target, true);
        }
        if (beat.action) {
          const tAct = setTimeout(() => {
            if (!player.playing) return;
            beat.action(store);
            // Keep spotlight synced after re-render
            requestAnimationFrame(() => {
              applyFocusHighlight();
              aimCursor(beat.target, false);
            });
          }, 150);
          player.pendingBeatTimers.push(tAct);
        }
      }, 420);
      player.pendingBeatTimers.push(tClick);
    } else if (beat.action) {
      const tAct = setTimeout(() => {
        if (!player.playing) return;
        beat.action(store);
        requestAnimationFrame(() => applyFocusHighlight());
      }, 280);
      player.pendingBeatTimers.push(tAct);
    }
  }

  function renderAtTime(t, forceSetup = false) {
    const clamped = ((t % TOTAL_DURATION) + TOTAL_DURATION) % TOTAL_DURATION;
    player.time = clamped;

    const actIdx = findActIndexAtTime(clamped);
    const act = DEMO_ACTS[actIdx];
    const localTime = clamped - act.start;

    if (actIdx !== player.activeActIdx || forceSetup) {
      clearPendingBeatTimers();
      player.activeActIdx = actIdx;
      player.firedBeats.clear();
      player.focusSelector = null;
      act.setup(store);
      if (narratorStepCode) narratorStepCode.textContent = act.code;
    }

    // Fire any beat whose timestamp has been reached
    let latestBeat = act.beats[0];
    let latestIdx = 0;
    for (let i = 0; i < act.beats.length; i += 1) {
      if (localTime >= act.beats[i].t) {
        latestBeat = act.beats[i];
        latestIdx = i;
      }
    }

    for (let i = 0; i <= latestIdx; i += 1) {
      const beat = act.beats[i];
      const bKey = `${actIdx}:${i}`;
      if (!player.firedBeats.has(bKey)) {
        player.firedBeats.add(bKey);
        const isCatchUp = forceSetup || i < latestIdx;
        triggerBeat(beat, isCatchUp);
      }
    }

    if (forceSetup && latestBeat) {
      if (narratorText) narratorText.textContent = latestBeat.text;
      player.focusSelector = latestBeat.target || null;
      applyFocusHighlight();
      requestAnimationFrame(() => aimCursor(latestBeat.target, false));
    }

    // Update timeline & module pills
    const pct = (clamped / TOTAL_DURATION) * 100;
    if (timelineFill) timelineFill.style.width = `${pct}%`;
    if (timelineThumb) timelineThumb.style.left = `${pct}%`;
    if (timelineRail) timelineRail.setAttribute('aria-valuenow', String(Math.round(pct)));
    if (timecodeDisplay) timecodeDisplay.textContent = `${formatTime(clamped)} / ${formatTime(TOTAL_DURATION)}`;

    const modButtons = root.querySelectorAll('[data-module-jump]');
    modButtons.forEach((btn) => {
      btn.classList.toggle('is-active', btn.dataset.moduleJump === act.moduleId);
    });
    const modNodes = root.querySelectorAll('[data-mod-node]');
    const currentModIndex = DEMO_MODULES.findIndex((m) => m.id === act.moduleId);
    modNodes.forEach((node, idx) => {
      node.classList.toggle('is-passed', idx <= currentModIndex);
    });
  }

  function setPlaying(shouldPlay) {
    clearPendingBeatTimers();
    player.playing = shouldPlay;
    player.interactiveMode = !shouldPlay;
    if (!shouldPlay) player.focusSelector = null;
    if (shouldPlay && player.manualBatchTimer) {
      clearInterval(player.manualBatchTimer);
      player.manualBatchTimer = null;
    }
    syncPlayerChrome();
    renderAppShell();
    if (shouldPlay) {
      renderAtTime(player.time, true);
    }
  }

  function jumpToModule(moduleId) {
    const mod = DEMO_MODULES.find((m) => m.id === moduleId);
    if (!mod) return;
    const firstAct = DEMO_ACTS[mod.acts[0]];
    const targetTime = (firstAct ? firstAct.start : 0) + 0.05;
    clearPendingBeatTimers();
    player.playing = true;
    player.interactiveMode = false;
    syncPlayerChrome();
    renderAtTime(targetTime, true);
  }

  // Delegated click handler inside the simulated WPF desktop window
  ssWindowInner.addEventListener('click', (e) => {
    const shellBtn = e.target.closest('[data-shell-action]');
    if (shellBtn) {
      const sa = shellBtn.dataset.shellAction;
      if (sa === 'enter-free') {
        pauseForUserInteraction();
      } else if (sa === 'resume-auto') {
        setPlaying(true);
      } else if (sa === 'toggle-expand') {
        player.expanded = !player.expanded;
        syncPlayerChrome();
        renderAppShell();
      } else if (sa === 'reset-demo') {
        store.reset();
        store.showToast('已重置全部模拟数据至初始状态', 'info');
      } else if (sa === 'minimize-hint') {
        store.showToast('当前为官网内嵌交互沙盒，可点击右侧方框按钮放大体验', 'info');
      }
      return;
    }

    const actionEl = e.target.closest('[data-action]');
    if (!actionEl) return;

    // Close modal only if clicking directly on the dark backdrop
    if (actionEl.dataset.action === 'close-modal-backdrop' && e.target !== actionEl) {
      return;
    }

    e.stopPropagation();
    pauseForUserInteraction();

    const act = actionEl.dataset.action;
    switch (act) {
      case 'nav-page':
        store.setPage(actionEl.dataset.page);
        break;
      case 'open-scan-drive':
        store.state.scan.drive = actionEl.dataset.drive || 'C:';
        store.state.scan.subView = 'tree';
        store.setPage('scan');
        break;
      case 'open-quarantine':
        store.state.cleanup.subView = 'quarantine';
        store.setPage('cleanup');
        break;
      case 'close-quarantine':
        store.setCleanupSubView('rules');
        break;
      case 'toast':
        store.showToast(actionEl.dataset.msg || '操作已执行（演示数据）', 'info');
        break;

      // Disk Scan
      case 'scan-toggle-expand':
        store.toggleScanExpand(actionEl.dataset.id);
        break;
      case 'scan-select-node':
        store.selectScanNode(actionEl.dataset.id);
        break;
      case 'scan-toggle-check':
        store.toggleScanCheck(actionEl.dataset.id);
        break;
      case 'scan-view-mode':
        store.setScanViewMode(actionEl.dataset.mode);
        break;
      case 'scan-go-queue':
        if (store.getState().scan.checkedIds.length === 0) {
          store.showToast('请先勾选至少 1 个 L1/L3 目录加入待迁移清单', 'amber');
        } else {
          store.setScanSubView('queue');
        }
        break;
      case 'scan-go-tree':
        store.setScanSubView('tree');
        break;
      case 'scan-verify-level':
        store.setScanVerifyLevel(actionEl.dataset.level);
        break;
      case 'scan-remove-queue':
        store.removeScanQueueItem(actionEl.dataset.id);
        break;
      case 'scan-start-batch':
        store.startBatchExecution();
        startInteractiveBatchAnimation();
        break;
      case 'scan-toggle-logs':
        store.toggleBatchDetailedLogs();
        break;

      // Cleanup & Quarantine
      case 'clean-set-cat':
        store.setCleanupCategory(actionEl.dataset.cat);
        break;
      case 'clean-disk-filter':
        store.setCleanupDiskFilter(actionEl.dataset.disk);
        break;
      case 'clean-toggle-caution':
        store.toggleShowCaution();
        break;
      case 'clean-toggle-group':
        store.toggleDevGroupExpand();
        break;
      case 'clean-select-item':
        store.selectCleanupItem(actionEl.dataset.id);
        break;
      case 'clean-toggle-check':
        store.toggleCleanupCheck(actionEl.dataset.id);
        break;
      case 'clean-select-rec':
        store.selectRecommendedCleanupOnly();
        break;
      case 'clean-execute':
        store.executeCleanupNow();
        break;
      case 'clean-open-build-settings':
        store.openBuildSettingsModal(true);
        break;
      case 'clean-close-build-settings':
        store.openBuildSettingsModal(false);
        break;
      case 'clean-toggle-build-setting':
        store.toggleBuildSetting(actionEl.dataset.key);
        break;
      case 'clean-set-build-days':
        store.setBuildActiveDays(actionEl.dataset.days);
        break;
      case 'clean-save-build-settings':
        store.saveBuildSettings();
        break;
      case 'quar-toggle-check':
        store.toggleQuarantineCheck(actionEl.dataset.id);
        break;
      case 'quar-restore':
        store.restoreQuarantineBatch(actionEl.dataset.id);
        break;
      case 'quar-delete':
        store.deleteQuarantineBatch(actionEl.dataset.id);
        break;
      case 'quar-delete-checked': {
        const ids = store.getState().cleanup.quarantine.filter((q) => q.checked).map((q) => q.id);
        ids.forEach((id) => store.deleteQuarantineBatch(id));
        break;
      }

      // Manual Mode
      case 'manual-preset':
        store.setManualPreset(actionEl.dataset.preset);
        break;
      case 'manual-set-step':
        store.setManualStep(Number(actionEl.dataset.step));
        break;
      case 'manual-toggle-hash':
        store.toggleManualHash();
        break;
      case 'manual-repair':
        store.triggerManualRepair();
        break;

      // AI & MCP
      case 'ai-left-tab':
        store.setAiLeftTab(actionEl.dataset.tab);
        break;
      case 'ai-session':
        store.setAiSession(actionEl.dataset.session);
        break;
      case 'ai-quick':
        store.sendAiQuickPrompt(actionEl.dataset.prompt);
        break;
      case 'ai-cycle-effort':
        store.cycleAiEffort();
        break;
      case 'ai-copy-mcp':
        store.state.ai.mcpCopied = true;
        store.showToast('已复制 ShiftSpace.McpBridge.exe stdio 配置（可直接粘贴至 Claude / Cursor / Codex）', 'success');
        break;
      case 'open-ai-review':
        store.openAiReviewModal(true);
        break;
      case 'close-ai-review':
        store.openAiReviewModal(false);
        break;
      case 'rev-filter':
        store.setReviewFilter(actionEl.dataset.filter);
        break;
      case 'rev-only-addable':
        store.toggleReviewOnlyAddable();
        break;
      case 'rev-select-all':
        store.selectAllAddableProposals();
        break;
      case 'rev-toggle-item':
        store.toggleReviewProposal(actionEl.dataset.id);
        break;
      case 'rev-confirm':
        store.confirmAiProposals();
        break;

      // Backup Management
      case 'bak-filter':
        store.setBackupFilter(actionEl.dataset.filter);
        break;
      case 'bak-to-restore':
        store.setManualPreset('restore');
        store.setPage('manual');
        store.showToast('已载入已迁移符号链接路径，自动切入「橙色还原模式」', 'info');
        break;
      case 'bak-open-confirm':
        store.openBackupConfirmModal(actionEl.dataset.id);
        break;
      case 'bak-close-confirm':
        store.closeBackupConfirmModal();
        break;
      case 'bak-confirm-mode':
        store.setBackupConfirmMode(actionEl.dataset.mode);
        break;
      case 'bak-toggle-perm-ack':
        store.toggleBackupPermanentAck();
        break;
      case 'bak-confirm-exec':
        store.confirmBackupRelease();
        break;
      case 'close-modal-backdrop':
        store.openAiReviewModal(false);
        store.closeBackupConfirmModal();
        store.openBuildSettingsModal(false);
        break;
      default:
        break;
    }
  });

  ssWindowInner.addEventListener('input', (e) => {
    const act = e.target?.dataset?.inputAction;
    if (!act) return;
    pauseForUserInteraction();
    if (act === 'scan-search') store.setScanSearch(e.target.value);
    else if (act === 'rev-search') store.setReviewSearch(e.target.value);
    else if (act === 'ai-input') store.state.ai.inputText = e.target.value;
  });

  ssWindowInner.addEventListener('submit', (e) => {
    const formAct = e.target?.dataset?.formAction;
    if (formAct === 'ai-send') {
      e.preventDefault();
      pauseForUserInteraction();
      store.sendAiQuickPrompt();
    }
  });

  // Playback Dock Controls
  if (playToggleBtn) {
    playToggleBtn.addEventListener('click', () => setPlaying(!player.playing));
  }

  root.querySelectorAll('[data-module-jump]').forEach((btn) => {
    btn.addEventListener('click', () => jumpToModule(btn.dataset.moduleJump));
  });

  if (dockResetBtn) {
    dockResetBtn.addEventListener('click', () => {
      if (player.manualBatchTimer) {
        clearInterval(player.manualBatchTimer);
        player.manualBatchTimer = null;
      }
      store.reset();
      if (player.playing) {
        renderAtTime(0, true);
      } else {
        store.showToast('模拟数据已重置，可重新开始体验', 'info');
      }
    });
  }

  if (dockSpeedBtn) {
    dockSpeedBtn.addEventListener('click', () => {
      player.speed = player.speed === 1 ? 1.5 : player.speed === 1.5 ? 2 : 1;
      syncPlayerChrome();
    });
  }

  if (dockExpandBtn) {
    dockExpandBtn.addEventListener('click', () => {
      player.expanded = !player.expanded;
      syncPlayerChrome();
      renderAppShell();
    });
  }

  if (desktopShell) {
    desktopShell.addEventListener('click', (e) => {
      if (player.expanded && e.target === desktopShell) {
        player.expanded = false;
        syncPlayerChrome();
        renderAppShell();
      }
    });
  }

  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && player.expanded) {
      player.expanded = false;
      syncPlayerChrome();
      renderAppShell();
    }
  });

  // Timeline Scrubbing
  function scrubFromClientX(clientX) {
    if (!timelineRail) return;
    const rect = timelineRail.getBoundingClientRect();
    const ratio = Math.max(0, Math.min(1, (clientX - rect.left) / rect.width));
    renderAtTime(ratio * TOTAL_DURATION, true);
  }

  if (timelineRail) {
    timelineRail.addEventListener('pointerdown', (e) => {
      player.dragging = true;
      timelineRail.setPointerCapture(e.pointerId);
      scrubFromClientX(e.clientX);
    });
    timelineRail.addEventListener('pointermove', (e) => {
      if (player.dragging) scrubFromClientX(e.clientX);
    });
    timelineRail.addEventListener('pointerup', (e) => {
      player.dragging = false;
      timelineRail.releasePointerCapture(e.pointerId);
    });
    timelineRail.addEventListener('keydown', (e) => {
      if (e.key === 'ArrowRight') {
        e.preventDefault();
        renderAtTime(player.time + 3, true);
      } else if (e.key === 'ArrowLeft') {
        e.preventDefault();
        renderAtTime(Math.max(0, player.time - 3), true);
      } else if (e.key === ' ') {
        e.preventDefault();
        setPlaying(!player.playing);
      }
    });
  }

  // Mobile fallback interactions
  const mobImg = document.getElementById('mobShotImg');
  const mobCaption = document.getElementById('mobShotCaption');
  const mobTabs = root.querySelectorAll('[data-mob-idx]');
  mobTabs.forEach((btn) => {
    btn.addEventListener('click', () => {
      const idx = Number(btn.dataset.mobIdx || 0);
      const slide = MOBILE_SLIDES[idx] || MOBILE_SLIDES[0];
      player.mobileSlideIdx = idx;
      if (mobImg) {
        mobImg.src = slide.src;
        mobImg.alt = slide.label;
      }
      if (mobCaption) mobCaption.textContent = slide.caption;
      mobTabs.forEach((b, i) => b.classList.toggle('is-active', i === idx));
    });
  });
  if (mobImg) {
    mobImg.addEventListener('click', () => {
      const slide = MOBILE_SLIDES[player.mobileSlideIdx] || MOBILE_SLIDES[0];
      window.dispatchEvent(new CustomEvent('shiftspace:open-lightbox', {
        detail: { src: slide.src, title: `${slide.label} — ${slide.caption}` }
      }));
    });
  }

  // Responsive scaling observer
  if (window.ResizeObserver && scaleStage) {
    const ro = new ResizeObserver(() => updateScale());
    ro.observe(scaleStage);
  }
  window.addEventListener('resize', updateScale);

  // Main animation loop
  function tick(ts) {
    if (!player.lastFrameTs) player.lastFrameTs = ts;
    const dt = Math.min(0.1, (ts - player.lastFrameTs) / 1000);
    player.lastFrameTs = ts;

    if (player.playing && !player.dragging && !document.hidden && window.innerWidth >= 768) {
      renderAtTime(player.time + dt * player.speed);
    }
    requestAnimationFrame(tick);
  }

  renderAppShell();
  syncPlayerChrome();
  renderAtTime(0, true);
  requestAnimationFrame(tick);
}

document.addEventListener('DOMContentLoaded', initProductCinema);

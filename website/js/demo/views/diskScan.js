/* ==========================================================================
   View: 磁盘扫描 (3 Authentic Stages)
   Stage 1: NTFS MFT Directory Tree + Right Inspector + Bottom Summary (02-disk-scan.png)
   Stage 2: 待迁移清单与安全预检 (DiskScanMigrationQueueView.xaml)
   Stage 3: 批量执行实时进度 (DiskScanBatchExecutionView.xaml)
   ========================================================================== */

import { icon, escapeHtml } from '../icons.js';
import { INITIAL_SCAN_NODES } from '../store.js';

function getLevelPillClass(level) {
  if (level === 'L1' || level === 'MIGRATED') return 'green';
  if (level === 'L2') return 'blue';
  if (level === 'L3') return 'amber';
  return 'red';
}

function getRatioColor(level) {
  if (level === 'L1' || level === 'MIGRATED') return '#10B981';
  if (level === 'L2') return '#0078D4';
  if (level === 'L3') return '#F59E0B';
  return '#C42B1C';
}

function renderTreeStage(store) {
  const { scan } = store.getState();
  const expanded = new Set(scan.expandedIds);
  const checked = new Set(scan.checkedIds);
  const q = scan.search.trim().toLowerCase();

  let visibleNodes = INITIAL_SCAN_NODES.filter((n) => {
    if (scan.viewMode === 'apps') return Boolean(n.isAppDir);
    if (n.parentId && !expanded.has(n.parentId)) return false;
    return true;
  });

  if (q) {
    visibleNodes = INITIAL_SCAN_NODES.filter(
      (n) =>
        n.name.toLowerCase().includes(q) ||
        n.appTitle.toLowerCase().includes(q) ||
        n.tagHint.toLowerCase().includes(q)
    );
  }

  const selectedNode = INITIAL_SCAN_NODES.find((n) => n.id === scan.selectedId) || INITIAL_SCAN_NODES[1];
  const checkedNodes = INITIAL_SCAN_NODES.filter((n) => checked.has(n.id));
  const checkedSize = checkedNodes.reduce((s, n) => s + n.sizeGb, 0);

  const rowsHtml = visibleNodes.map((n) => {
    const isSelected = n.id === selectedNode.id;
    const isChecked = checked.has(n.id);
    const isChild = Boolean(n.parentId) && scan.viewMode === 'tree' && !q;
    const isExpanded = expanded.has(n.id);

    let leadControl = '';
    if (n.level === 'L0') {
      leadControl = `<span class="scan-status-ico red" title="L0 系统保护不可勾选">${icon('lock')}</span>`;
    } else if (n.level === 'L2') {
      leadControl = `<span class="scan-status-ico blue" title="L2 原生引导，禁止直勾">${icon('externalLink')}</span>`;
    } else if (n.level === 'MIGRATED') {
      leadControl = `<span class="scan-status-ico green" title="已通过符号链接迁移">${icon('checkCircle')}</span>`;
    } else {
      leadControl = `
        <button type="button" class="ss-checkbox ${isChecked ? 'is-checked' : ''}" id="demoScanCheck_${n.id}"
          data-action="scan-toggle-check" data-id="${n.id}" aria-label="勾选 ${escapeHtml(n.name)}">
          ${isChecked ? icon('check') : ''}
        </button>`;
    }

    const folderTone = n.level === 'L0' ? 'red' : n.level === 'L1' || n.level === 'MIGRATED' ? 'green' : n.level === 'L3' ? 'amber' : 'blue';
    const expander = n.isContainer && scan.viewMode === 'tree' && !q
      ? `<button type="button" class="scan-expander" data-action="scan-toggle-expand" data-id="${n.id}" aria-label="展开或折叠">${icon(isExpanded ? 'chevronDown' : 'chevronRight')}</button>`
      : `<span class="scan-expander-dot">▸</span>`;

    return `
      <div class="scan-row ${isSelected ? 'is-selected' : ''} ${isChild ? 'is-child' : ''}"
           id="demoScanRow_${n.id}" data-action="scan-select-node" data-id="${n.id}">
        <div class="scan-col-name">
          ${expander}
          ${leadControl}
          <span class="scan-folder-ico ${folderTone}">${icon('folder')}</span>
          <span class="scan-name-text">${escapeHtml(n.name)}</span>
          ${n.tagHint ? `<span class="scan-tag-hint">· ${escapeHtml(n.tagHint)}</span>` : ''}
        </div>
        <div class="scan-col-size tabular">${n.sizeGb.toFixed(2)} GB</div>
        <div class="scan-col-ratio tabular">
          <span>${n.ratioPct.toFixed(1)}%</span>
          <div class="scan-mini-bar"><span style="width:${Math.min(100, n.ratioPct * 2.1)}%; background:${getRatioColor(n.level)}"></span></div>
        </div>
        <div class="scan-col-level">
          <span class="ss-pill ${getLevelPillClass(n.level)}">${n.levelText}</span>
        </div>
      </div>
    `;
  }).join('');

  const isSelectedChecked = checked.has(selectedNode.id);
  let detailActionBtn = '';
  if (selectedNode.checkable) {
    detailActionBtn = `
      <button type="button" class="ss-btn ${isSelectedChecked ? 'primary' : 'secondary'} full"
        id="demoScanDetailToggleBtn" data-action="scan-toggle-check" data-id="${selectedNode.id}">
        ${isSelectedChecked ? `${icon('check')} 已勾选加入待迁移清单` : '勾选加入待迁移清单'}
      </button>`;
  } else if (selectedNode.level === 'L2') {
    detailActionBtn = `
      <button type="button" class="ss-btn soft-primary full" data-action="toast" data-msg="原生引导：Docker Desktop → Settings → Resources → Disk image location 修改数据盘">
        ${icon('externalLink')} 查看 Docker 原生迁移步骤
      </button>`;
  } else if (selectedNode.level === 'MIGRATED') {
    detailActionBtn = `
      <button type="button" class="ss-btn secondary full" data-action="nav-page" data-page="manual">
        ${icon('rotateCcw')} 前往手动模式可逆还原
      </button>`;
  } else {
    detailActionBtn = `
      <div class="scan-locked-banner">
        ${icon('lock')} L0 系统核心保护目录 · 禁止迁移
      </div>`;
  }

  return `
    <div class="ss-page ss-scan-page" id="viewDiskScanTree">
      <!-- Top Tool Bar -->
      <div class="ss-card scan-toolbar">
        <div class="scan-toolbar-left">
          <span class="ss-chip neutral bold">${icon('hardDrive')}系统盘 (${scan.drive})</span>
          <span class="ss-chip green">${icon('zap')}NTFS · MFT 高速只读</span>
          <span class="scan-stats-text tabular">已扫 448.6 GB · 612,480 文件 / 68,210 目录 · 耗时 2.4 s</span>
        </div>
        <div class="scan-toolbar-right">
          <button type="button" class="ss-btn soft-primary sm" data-action="nav-page" data-page="ai">${icon('sparkles')}AI 助手</button>
          <button type="button" class="ss-btn secondary sm" data-action="toast" data-msg="演示沙盒已预加载 C: 盘 NTFS MFT 完整快照">${icon('hardDrive')}切换磁盘</button>
          <button type="button" class="ss-btn secondary sm" data-action="toast" data-msg="NTFS MFT 只读重扫完成（耗时 2.3 s · 612,480 文件）">${icon('refresh')}重新扫描</button>
        </div>
      </div>

      <!-- Breadcrumb + View Controls -->
      <div class="scan-subbar">
        <div class="scan-crumb mono">
          ${icon('folder')}
          <span>${escapeHtml(selectedNode.fullPath)}</span>
        </div>
        <div class="scan-subbar-controls">
          <div class="ss-segmented" role="group" aria-label="视图切换">
            <button type="button" class="${scan.viewMode === 'tree' ? 'is-active' : ''}" data-action="scan-view-mode" data-mode="tree">目录树</button>
            <button type="button" class="${scan.viewMode === 'apps' ? 'is-active' : ''}" data-action="scan-view-mode" data-mode="apps">大软件目录</button>
          </div>
          <div class="ss-search-box">
            ${icon('search')}
            <input type="text" placeholder="搜索目录或软件名..." value="${escapeHtml(scan.search)}" data-input-action="scan-search" aria-label="搜索目录或软件名">
          </div>
        </div>
      </div>

      <!-- Main Split: Tree Table + Detail Inspector -->
      <div class="scan-split">
        <div class="ss-card scan-table-card">
          <div class="scan-thead">
            <span>目录名称（按占用降序）</span>
            <span class="align-right">实际占用</span>
            <span>父级占比</span>
            <span class="align-center">准入等级</span>
          </div>
          <div class="scan-tbody">
            ${rowsHtml || '<div class="ss-empty-hint">未找到匹配目录，请清空搜索关键词。</div>'}
          </div>
        </div>

        <div class="ss-card scan-inspector" id="demoScanInspector">
          <div class="scan-inspector-scroll">
            <div class="scan-ins-top">
              <span class="ss-pill ${getLevelPillClass(selectedNode.level)}">${selectedNode.levelText}</span>
              <button type="button" class="ss-icon-btn" data-action="toast" data-msg="桌面版将在此打开资源管理器定位：${escapeHtml(selectedNode.fullPath)}" title="在资源管理器中打开">${icon('folderOpen')}</button>
            </div>
            <h3 class="scan-ins-title">${escapeHtml(selectedNode.appTitle)}</h3>
            <div class="scan-ins-path mono">${escapeHtml(selectedNode.fullPath)}</div>

            <div class="scan-ins-metrics">
              <div class="scan-metric-box">
                <span>实际占用</span>
                <strong class="tabular">${selectedNode.sizeGb.toFixed(2)} GB</strong>
              </div>
              <div class="scan-metric-box">
                <span>文件数量</span>
                <strong class="tabular">${selectedNode.files.toLocaleString('zh-CN')} 文件</strong>
              </div>
            </div>

            <div class="scan-ins-info-card">
              <div class="scan-ins-info-head">${icon('info')} 目录用途与建议</div>
              <p>${escapeHtml(selectedNode.summary)}</p>
              <div class="scan-ins-advice">${escapeHtml(selectedNode.advice)}</div>
            </div>

            <div class="scan-ins-verify-card">
              <div class="scan-ins-verify-title">归属与安全核验</div>
              <ul>
                ${selectedNode.checks.map((c) => `<li>${escapeHtml(c)}</li>`).join('')}
              </ul>
            </div>
          </div>

          <div class="scan-inspector-foot">
            ${detailActionBtn}
          </div>
        </div>
      </div>

      <!-- Bottom Queue Summary Footer -->
      <div class="ss-card scan-bottom-bar">
        <div class="scan-bottom-left">
          <span class="ss-chip blue bold tabular">${icon('listChecks')}已勾选 ${checkedNodes.length} 个目录 · ${checkedSize.toFixed(2)} GB</span>
          <span class="scan-bottom-hint">仅勾选不会执行迁移；下一步设置目标盘与完整性核对级别。</span>
        </div>
        <button type="button" class="ss-btn primary" id="demoScanGoQueueBtn" data-action="scan-go-queue">
          前往迁移清单 (${checkedNodes.length}) ${icon('arrowRight')}
        </button>
      </div>
    </div>
  `;
}

function renderQueueStage(store) {
  const { scan } = store.getState();
  const checkedNodes = INITIAL_SCAN_NODES.filter((n) => scan.checkedIds.includes(n.id));
  const totalGb = checkedNodes.reduce((s, n) => s + n.sizeGb, 0);

  const cardsHtml = checkedNodes.map((n) => {
    const folderName = n.fullPath.split('\\').pop();
    const targetPath = `${scan.unifiedTargetRoot}\\${folderName}`;
    return `
      <div class="queue-item-card">
        <div class="queue-item-top">
          <div class="queue-item-title-group">
            <strong>${escapeHtml(n.appTitle)}</strong>
            <span class="ss-pill ${getLevelPillClass(n.level)}">${n.levelText}</span>
            <span class="ss-pill neutral">预检通过 · 零占用冲突</span>
          </div>
          <div class="queue-item-actions">
            <strong class="tabular">${n.sizeGb.toFixed(2)} GB</strong>
            <button type="button" class="ss-link-btn muted" data-action="scan-remove-queue" data-id="${n.id}">移除</button>
          </div>
        </div>
        <div class="queue-path-flow mono">
          <span class="queue-path-src">${escapeHtml(n.fullPath)}</span>
          <span class="queue-path-arrow">${icon('arrowRight')}</span>
          <span class="queue-path-dst">${escapeHtml(targetPath)}</span>
        </div>
        ${n.level === 'L3' ? `
          <div class="queue-l3-hint">
            ${icon('info')} 已确认普通个人数据风险；仍将执行完整核对、改名备份保留与双确认删除。
          </div>` : ''}
      </div>
    `;
  }).join('');

  return `
    <div class="ss-page ss-queue-page" id="viewDiskScanQueue">
      <div class="ss-subview-head">
        <div>
          <h2 class="ss-page-title">待迁移清单与安全预检</h2>
          <p class="ss-page-sub">队列将串行复用手动迁移底座执行；启动前对全部目录进行进程占用、硬链接拓扑与目标盘空间复核。</p>
        </div>
        <button type="button" class="ss-btn secondary sm" data-action="scan-go-tree">
          ${icon('arrowLeft')} 返回目录树
        </button>
      </div>

      <!-- Unified Target Root + Verify Level Segmented Control -->
      <div class="ss-card queue-config-bar">
        <div class="queue-cfg-left">
          <div class="queue-cfg-label-row">
            <span>统一目标根目录（按软件隔离，绝不覆盖现有目录）</span>
            <strong class="green-text">D: 剩余 653.4 GB · 空间充裕</strong>
          </div>
          <div class="queue-cfg-input-row">
            <input type="text" class="ss-input mono" value="${escapeHtml(scan.unifiedTargetRoot)}" readonly>
            <button type="button" class="ss-btn secondary sm" data-action="toast" data-msg="演示沙盒已选定推荐目标盘 D:\\ShiftSpaceMigrated">${icon('folderOpen')}浏览</button>
          </div>
        </div>

        <div class="queue-cfg-right">
          <div class="queue-cfg-label-row">
            <span>复制完整性核对级别</span>
          </div>
          <div class="ss-segmented wide">
            <button type="button" id="demoVerifyFastBtn" class="${scan.verifyLevel === 'fast' ? 'is-active' : ''}" data-action="scan-verify-level" data-level="fast">
              ${icon('zap')} 快速核对（默认）
            </button>
            <button type="button" id="demoVerifyHashBtn" class="${scan.verifyLevel === 'sha256' ? 'is-active' : ''}" data-action="scan-verify-level" data-level="sha256">
              ${icon('shieldCheck')} 完整 SHA-256
            </button>
          </div>
        </div>
      </div>

      ${scan.mcpStagedCount > 0 ? `
        <div class="queue-mcp-banner">
          ${icon('shieldCheck')} <span>包含来自 AI / MCP 统一审阅弹窗人工核实加入的暂存项（物理零执行权，由你亲自启动）。</span>
        </div>` : ''}

      <div class="queue-list-scroll">
        ${cardsHtml}
      </div>

      <div class="ss-card scan-bottom-bar">
        <div class="scan-bottom-left">
          <span class="ss-chip green bold tabular">${icon('shieldCheck')}全部 ${checkedNodes.length} 项预检就绪 · 共 ${totalGb.toFixed(2)} GB</span>
          <span class="scan-bottom-hint">计划冻结指纹 PlanDigest: 8f3a…c91e · 原目录自动改名留存 .bak_ 备份</span>
        </div>
        <button type="button" class="ss-btn primary" id="demoStartBatchBtn" data-action="scan-start-batch">
          ${icon('play')} 开始安全批量迁移
        </button>
      </div>
    </div>
  `;
}

function renderExecStage(store) {
  const { scan } = store.getState();
  const items = INITIAL_SCAN_NODES.filter((n) => scan.checkedIds.includes(n.id));
  const activeIdx = Math.min(items.length - 1, Math.max(0, scan.execActiveIndex));
  const activeItem = items[activeIdx] || INITIAL_SCAN_NODES[1];
  const pct = scan.execFinished ? 100 : scan.execProgress;
  const verifyText = scan.verifyLevel === 'sha256' ? '完整 SHA-256 逐字节核对' : '快速元数据与大小核对';

  const stages = [
    { idx: 1, title: '1. 计划冻结与事务注册', threshold: 10, note: 'PlanDigest 冻结 + VolumeGuid/FileId 绑定' },
    { idx: 2, title: '2. 进程占用与硬链接闭环预检', threshold: 25, note: '零外部硬链接 · 进程无独占锁' },
    { idx: 3, title: '3. Robocopy 8 线程镜像复制', threshold: 62, note: pct >= 62 ? '镜像复制 100% · 642 MB/s' : `642 MB/s · 保留 >260 超长路径` },
    { idx: 4, title: '4. 目标完整性与根目录 ACL 核对', threshold: 78, note: verifyText },
    { idx: 5, title: '5. 源目录改名备份 & 原路径透明建链', threshold: 92, note: 'mklink /D + 留存 .bak_ 原盘备份' },
    { idx: 6, title: '6. 事务落盘并登记全局备份中心', threshold: 100, note: '待启动软件验证后再双确认释放' }
  ];

  const queueCards = items.map((it, idx) => {
    const isDone = scan.execFinished || idx < activeIdx;
    const isRunning = !scan.execFinished && idx === activeIdx;
    const stText = isDone ? '已完成 · 原备份已保全' : isRunning ? `执行中 · ${pct}%` : '排队等待串行执行';
    const cls = isDone ? 'is-done' : isRunning ? 'is-running' : '';
    return `
      <div class="exec-q-card ${cls}">
        <div class="exec-q-top">
          <strong>${escapeHtml(it.appTitle)}</strong>
          <span class="tabular">${it.sizeGb.toFixed(1)} GB</span>
        </div>
        <div class="exec-q-status">${stText}</div>
      </div>
    `;
  }).join('');

  const stageRows = stages.map((st, idx) => {
    const prevTh = idx === 0 ? 0 : stages[idx - 1].threshold;
    let stateCls = 'pending';
    let fillPct = 0;
    if (pct >= st.threshold) {
      stateCls = 'done';
      fillPct = 100;
    } else if (pct > prevTh) {
      stateCls = 'active';
      fillPct = Math.round(((pct - prevTh) / (st.threshold - prevTh)) * 100);
    }
    return `
      <div class="exec-step-row is-${stateCls}">
        <div class="exec-step-fill" style="width:${fillPct}%"></div>
        <div class="exec-step-content">
          <span class="exec-step-title">${st.title}</span>
          <span class="exec-step-note">${stateCls === 'done' ? '✓ 已完成' : st.note}</span>
        </div>
      </div>
    `;
  }).join('');

  const folderName = activeItem.fullPath.split('\\').pop();

  return `
    <div class="ss-page ss-exec-page" id="viewDiskScanExec">
      <div class="ss-subview-head">
        <div>
          <h2 class="ss-page-title">${scan.execFinished ? '批量迁移已完成 · 原盘备份已安全保全' : '正在串行执行安全迁移'}</h2>
          <p class="ss-page-sub">每项均执行独立安全事务；异常自动回滚，绝不自动删除原盘数据。</p>
        </div>
        <button type="button" class="ss-btn secondary sm" data-action="toast" data-msg="Robocopy /MIR /COPY:DATSO /MT:8 /R:2 — 实时日志流零错误">
          ${icon('terminal')} 查看详细日志
        </button>
      </div>

      <div class="exec-split">
        <!-- Left 270px Execution Queue -->
        <div class="ss-card exec-left-col">
          <div class="exec-col-head">
            <strong>执行队列</strong>
            <span class="ss-pill blue tabular">${scan.execFinished ? `${items.length} / ${items.length} 完成` : `第 ${activeIdx + 1} / ${items.length} 项`}</span>
          </div>
          <div class="exec-q-list">${queueCards}</div>
          <div class="exec-left-foot">
            ${scan.execFinished ? `
              <button type="button" class="ss-btn primary full" data-action="nav-page" data-page="backup">前往备份管理核验</button>
              <button type="button" class="ss-btn secondary full" data-action="scan-go-tree">返回目录树</button>
            ` : `
              <p class="exec-stop-note">取消将安全终止 Robocopy 子进程并暂停后续队列，不会删除源目录或已完成备份。</p>
              <button type="button" class="ss-btn danger full" data-action="scan-go-queue">${icon('square')} 安全停止迁移</button>
            `}
          </div>
        </div>

        <!-- Right Active Item 6-Step Progress -->
        <div class="ss-card exec-right-col">
          <div class="exec-right-top">
            <div class="exec-right-title">
              <span class="ss-pill ${scan.execFinished ? 'green' : 'blue'}">${scan.execFinished ? '已建链待核验' : '镜像执行中'}</span>
              <strong>${escapeHtml(activeItem.appTitle)}</strong>
            </div>
            <span class="exec-big-pct tabular">${pct}%</span>
          </div>

          <div class="queue-path-flow mono">
            <span class="queue-path-src">${escapeHtml(activeItem.fullPath)}</span>
            <span class="queue-path-arrow">${icon('arrowRight')}</span>
            <span class="queue-path-dst">${escapeHtml(scan.unifiedTargetRoot)}\\${escapeHtml(folderName)}</span>
          </div>

          <div class="exec-steps-list" id="demoExecSteps">
            ${stageRows}
          </div>

          <div class="exec-safety-note">
            ${icon('shieldCheck')}
            <span>源目录已改名留存为 <strong class="mono">${escapeHtml(folderName)}.bak_20261201</strong>（绝不自动删）；启动软件确认数据正常后再去「备份管理」双确认释放。</span>
          </div>
        </div>
      </div>
    </div>
  `;
}

export function renderDiskScanView(store) {
  const { scan } = store.getState();
  if (scan.subView === 'queue') return renderQueueStage(store);
  if (scan.subView === 'exec') return renderExecStage(store);
  return renderTreeStage(store);
}

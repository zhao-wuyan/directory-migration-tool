/* ==========================================================================
   View: 垃圾清理 + 清理隔离区管理
   Sub-view 1: Authentic 3-Column Cleanup Layout (03-cleanup.png)
   Sub-view 2: 同卷隔离区管理 (CleanupQuarantineView.xaml)
   ========================================================================== */

import { icon, escapeHtml } from '../icons.js';
import { INITIAL_CLEANUP_ITEMS } from '../store.js';

function tierPill(tier, text) {
  const cls = tier === 1 ? 'green' : tier === 2 ? 'blue' : 'amber';
  const ico = tier === 1 ? 'checkCircle' : tier === 2 ? 'info' : 'alertTriangle';
  return `<span class="ss-pill ${cls}">${icon(ico, 'ss-ico xs')}${text}</span>`;
}

function renderRulesSubView(store) {
  const { cleanup } = store.getState();
  const checkedSet = new Set(cleanup.checkedIds);
  const cleanedSet = new Set(cleanup.cleanedIds);
  const flatItems = store.getFlatCleanupItems();

  const calcCatTotal = (cat) =>
    flatItems
      .filter((it) => it.category === cat && !cleanedSet.has(it.id))
      .reduce((s, x) => s + x.sizeGb, 0);

  const totalAll = flatItems.filter((it) => !cleanedSet.has(it.id)).reduce((s, x) => s + x.sizeGb, 0);
  const totalC = flatItems
    .filter((it) => !cleanedSet.has(it.id) && it.disks.includes('C:'))
    .reduce((s, x) => s + x.sizeGb, 0);
  const totalD = flatItems
    .filter((it) => !cleanedSet.has(it.id) && it.disks.includes('D:'))
    .reduce((s, x) => s + x.sizeGb, 0);

  const selectedItems = flatItems.filter((it) => checkedSet.has(it.id) && !cleanedSet.has(it.id));
  const selectedSize = selectedItems.reduce((s, x) => s + x.sizeGb, 0);

  const selectedDetail = flatItems.find((it) => it.id === cleanup.selectedItemId) || flatItems[3];

  const matchFilter = (item) => {
    if (cleanup.category !== 'all' && item.category !== cleanup.category) return false;
    if (item.category === 'caution' && !cleanup.showCaution && cleanup.category !== 'caution') return false;
    if (cleanup.diskFilter !== 'all' && !item.disks.includes(cleanup.diskFilter)) return false;
    return true;
  };

  const renderCard = (item) => {
    if (item.isGroup) {
      if (!matchFilter(item)) return '';
      const activeChildren = item.children.filter((c) => !cleanedSet.has(c.id));
      const allGroupDone = activeChildren.length === 0;
      const checkedChildren = activeChildren.filter((c) => checkedSet.has(c.id));
      const allChecked = activeChildren.length > 0 && checkedChildren.length === activeChildren.length;
      const groupSize = activeChildren.reduce((s, c) => s + c.sizeGb, 0);

      const childrenHtml = cleanup.devGroupExpanded
        ? `<div class="clean-group-children">
            ${item.children.map((ch) => {
              const isDone = cleanedSet.has(ch.id);
              const isChk = checkedSet.has(ch.id) && !isDone;
              const isSel = cleanup.selectedItemId === ch.id;
              return `
                <div class="clean-child-row ${isSel ? 'is-selected' : ''} ${isDone ? 'is-done' : ''}"
                     id="demoCleanRow_${ch.id}" data-action="clean-select-item" data-id="${ch.id}">
                  <button type="button" class="ss-checkbox ${isChk ? 'is-checked' : ''}" ${isDone ? 'disabled' : ''}
                    data-action="clean-toggle-check" data-id="${ch.id}" aria-label="勾选 ${escapeHtml(ch.title)}">
                    ${isChk ? icon('check') : ''}
                  </button>
                  <div class="clean-child-body">
                    <div class="clean-child-title">${escapeHtml(ch.title)}</div>
                    <div class="clean-child-sub">${escapeHtml(ch.subtitle)}</div>
                  </div>
                  <div class="clean-child-right tabular">
                    ${isDone ? '<span class="ss-pill green">已隔离</span>' : `<strong>${ch.sizeGb.toFixed(2)} GB</strong>`}
                  </div>
                </div>
              `;
            }).join('')}
          </div>`
        : '';

      return `
        <div class="clean-card is-group ${cleanup.devGroupExpanded ? 'is-expanded' : ''} ${allGroupDone ? 'is-done' : ''}" id="demoCleanGroupDev">
          <div class="clean-card-main" data-action="clean-toggle-group">
            <button type="button" class="ss-checkbox ${allChecked ? 'is-checked' : ''}" ${allGroupDone ? 'disabled' : ''}
              data-action="clean-toggle-check" data-id="dev-group" aria-label="全选开发者缓存分组">
              ${allChecked ? icon('check') : ''}
            </button>
            <div class="clean-card-body">
              <div class="clean-card-top">
                <div class="clean-card-title-row">
                  <span class="clean-group-chevron">${icon(cleanup.devGroupExpanded ? 'chevronDown' : 'chevronRight')}</span>
                  <strong>${escapeHtml(item.title)}</strong>
                  <span class="ss-chip neutral xs">${activeChildren.length} 款命中</span>
                  <span class="ss-chip blue xs">C: · D:</span>
                </div>
                <strong class="clean-card-size tabular">${allGroupDone ? '已隔离' : `${groupSize.toFixed(2)} GB`}</strong>
              </div>
              <div class="clean-card-sub">${escapeHtml(item.subtitle)}</div>
              <div class="clean-card-meta">
                ${tierPill(item.tier, item.tierText)}
                <span class="clean-channel-txt">${item.channel}</span>
              </div>
            </div>
          </div>
          ${childrenHtml}
        </div>
      `;
    }

    if (!matchFilter(item)) return '';
    const isDone = cleanedSet.has(item.id);
    const isChk = checkedSet.has(item.id) && !isDone;
    const isSel = cleanup.selectedItemId === item.id;

    return `
      <div class="clean-card ${isSel ? 'is-selected' : ''} ${isDone ? 'is-done' : ''}"
           id="demoCleanRow_${item.id}" data-action="clean-select-item" data-id="${item.id}">
        <div class="clean-card-main">
          <button type="button" class="ss-checkbox ${isChk ? 'is-checked' : ''}" ${isDone ? 'disabled' : ''}
            data-action="clean-toggle-check" data-id="${item.id}" aria-label="勾选 ${escapeHtml(item.title)}">
            ${isChk ? icon('check') : ''}
          </button>
          <div class="clean-card-body">
            <div class="clean-card-top">
              <div class="clean-card-title-row">
                <strong>${escapeHtml(item.title)}</strong>
                <span class="ss-chip neutral xs">${item.disks.join(' · ')}</span>
              </div>
              <strong class="clean-card-size tabular">${isDone ? '<span class="ss-pill green">已隔离</span>' : `${item.sizeGb.toFixed(2)} GB`}</strong>
            </div>
            <div class="clean-card-sub">${escapeHtml(item.subtitle)}</div>
            <div class="clean-card-meta">
              ${tierPill(item.tier, item.tierText)}
              <span class="clean-channel-txt">${item.channel}</span>
            </div>
          </div>
        </div>
      </div>
    `;
  };

  return `
    <div class="ss-page ss-cleanup-page" id="viewCleanupRules">
      <!-- Top Header -->
      <div class="clean-head">
        <div class="clean-head-left">
          <div class="clean-head-title-row">
            <h2 class="ss-page-title">独立垃圾清理与系统空间回收</h2>
            ${tierPill(1, '建议清理')}
            ${tierPill(2, '按需清理')}
            ${tierPill(3, '谨慎清理')}
          </div>
          <p class="ss-page-sub">文件缓存默认移入同卷隔离区（可恢复）；系统组件走官方接口；谨慎项附悬浮与右侧风险说明。</p>
        </div>
        <div class="clean-head-actions">
          <button type="button" class="ss-btn soft-primary sm" data-action="nav-page" data-page="ai">${icon('sparkles')}AI 诊断</button>
          <button type="button" class="ss-btn soft-amber sm" data-action="open-ai-review">${icon('bot')}AI 疑似残留 · ${cleanup.aiResidualCount}</button>
          <button type="button" class="ss-btn soft-primary sm" id="demoOpenQuarantineBtn" data-action="open-quarantine">
            ${icon('shield')}隔离区 · ${cleanup.quarantine.length}
          </button>
          <button type="button" class="ss-btn secondary sm" data-action="toast" data-msg="已完成全盘三档垃圾规则只读重扫">${icon('refresh')}重新扫描</button>
        </div>
      </div>

      <!-- Authentic 3-Column Layout -->
      <div class="clean-3col">
        <!-- Column 1: Categories + Permanent Exclusions -->
        <div class="ss-card clean-col-left">
          <div class="clean-cat-header">清理分类（共 ${totalAll.toFixed(2)} GB）</div>
          <div class="clean-cat-list">
            <button type="button" class="clean-cat-btn ${cleanup.category === 'all' ? 'is-active' : ''}" data-action="clean-set-cat" data-cat="all">
              ${icon('layers')}
              <div><strong>全部分类</strong><span>${totalAll.toFixed(2)} GB · 默认分层</span></div>
            </button>
            <button type="button" class="clean-cat-btn ${cleanup.category === 'temp' ? 'is-active' : ''}" data-action="clean-set-cat" data-cat="temp">
              ${icon('cpu')}
              <div><strong>系统临时与着色器缓存</strong><span>${calcCatTotal('temp').toFixed(2)} GB · 建议清理</span></div>
            </button>
            <button type="button" class="clean-cat-btn ${cleanup.category === 'system' ? 'is-active' : ''}" data-action="clean-set-cat" data-cat="system">
              ${icon('refresh')}
              <div><strong>系统更新与组件回收</strong><span>${calcCatTotal('system').toFixed(2)} GB · 官方接口</span></div>
            </button>
            <div class="clean-cat-row ${cleanup.category === 'dev' ? 'is-active' : ''}">
              <button type="button" class="clean-cat-btn clean-cat-main ${cleanup.category === 'dev' ? 'is-active' : ''}" data-action="clean-set-cat" data-cat="dev">
                ${icon('layers')}
                <div><strong>软件与开发者缓存</strong><span>${calcCatTotal('dev').toFixed(2)} GB · 含编译产物</span></div>
              </button>
              <button type="button" class="clean-cat-gear" id="demoOpenBuildSettingsBtn" data-action="clean-open-build-settings" title="配置项目编译产物扫描（自定义代码目录 / 活跃保护）" aria-label="配置项目编译产物扫描">
                ${icon('settings', 'ss-ico sm')}
              </button>
            </div>
            <button type="button" class="clean-cat-btn is-caution ${cleanup.category === 'caution' ? 'is-active' : ''}" data-action="clean-set-cat" data-cat="caution">
              ${icon('alertTriangle')}
              <div><strong>谨慎清理项（需展开）</strong><span>${calcCatTotal('caution').toFixed(2)} GB · 附风险说明</span></div>
            </button>
          </div>

          <div class="clean-excl-header">永久排除（永不可清理）</div>
          <div class="clean-excl-box">
            ${icon('archive')}
            <div><strong>迁移原始备份</strong><span>仅在备份管理处理</span></div>
          </div>
          <div class="clean-excl-box">
            ${icon('key')}
            <div><strong>凭据 / 文档 / 模型库</strong><span>永不触碰用户数据</span></div>
          </div>
        </div>

        <!-- Column 2: Filter Bar + Rules List -->
        <div class="ss-card clean-col-mid">
          <div class="clean-mid-head">
            <strong>清理项与建议度（默认安全不误勾）</strong>
            <div class="clean-mid-tools">
              <button type="button" class="ss-btn secondary xs ${cleanup.showCaution ? 'is-toggled' : ''}" data-action="clean-toggle-caution">
                ${icon('eye')} ${cleanup.showCaution ? '隐藏谨慎项' : '显示谨慎项'}
              </button>
              <button type="button" class="ss-btn soft-primary xs" id="demoCleanRecOnlyBtn" data-action="clean-select-rec">
                ${icon('checkCircle')} 仅勾选建议清理
              </button>
            </div>
          </div>

          <div class="clean-disk-filter">
            <span class="clean-disk-label">按磁盘筛选：</span>
            <button type="button" class="ss-filter-pill ${cleanup.diskFilter === 'all' ? 'is-active' : ''}" data-action="clean-disk-filter" data-disk="all">全部磁盘 (${totalAll.toFixed(2)} GB)</button>
            <button type="button" class="ss-filter-pill ${cleanup.diskFilter === 'C:' ? 'is-active' : ''}" data-action="clean-disk-filter" data-disk="C:">C: · ${totalC.toFixed(2)} GB</button>
            <button type="button" class="ss-filter-pill ${cleanup.diskFilter === 'D:' ? 'is-active' : ''}" data-action="clean-disk-filter" data-disk="D:">D: · ${totalD.toFixed(2)} GB</button>
          </div>

          <div class="clean-list-scroll">
            ${INITIAL_CLEANUP_ITEMS.map(renderCard).join('')}
          </div>
        </div>

        <!-- Column 3: Right Safety Explanation & Hit Details -->
        <div class="ss-card clean-col-right">
          <div class="clean-right-head">
            <strong>清理项安全说明与明细</strong>
            ${tierPill(selectedDetail.tier, selectedDetail.tierText)}
          </div>

          <div class="clean-detail-summary">
            <div class="clean-detail-title">${escapeHtml(selectedDetail.title)}</div>
            <p class="clean-detail-note">${escapeHtml(selectedDetail.safetyNote)}</p>
            <div class="clean-detail-status">就绪 · ${escapeHtml(selectedDetail.channel)}</div>
          </div>

          <div class="clean-hits-box">
            <div class="clean-hits-head">
              <span>已识别候选明细（共 ${selectedDetail.hits.length} 项）</span>
              <span>类型 · 大小</span>
            </div>
            <div class="clean-hits-list">
              ${selectedDetail.hits.map((h) => `
                <div class="clean-hit-row">
                  <span class="mono">${escapeHtml(h.name)}</span>
                  <strong class="green-text tabular">${escapeHtml(h.meta)}</strong>
                </div>
              `).join('')}
            </div>
          </div>

          <div class="clean-dark-callout">
            ${icon('sparkles')}
            <span>${escapeHtml(selectedDetail.safetyNote)}</span>
          </div>
        </div>
      </div>

      <!-- Bottom Execute Bar -->
      <div class="ss-card clean-bottom-bar">
        <div class="clean-bottom-left">
          ${icon('shieldCheck')}
          <span class="tabular">已勾选 <strong>${selectedItems.length}</strong> 项（<strong>${selectedSize.toFixed(2)} GB</strong> · 文件缓存默认移入同卷隔离区可原位恢复）。</span>
        </div>
        <button type="button" class="ss-btn primary" id="demoCleanExecBtn" data-action="clean-execute" ${selectedItems.length === 0 ? 'disabled' : ''}>
          ${icon('shieldCheck')} 执行所选清理 (${selectedSize.toFixed(2)} GB)
        </button>
      </div>
    </div>
  `;
}

function renderQuarantineSubView(store) {
  const { cleanup } = store.getState();
  const batches = cleanup.quarantine;
  const totalGb = batches.reduce((s, b) => s + b.sizeGb, 0);
  const checkedBatches = batches.filter((b) => b.checked);
  const checkedGb = checkedBatches.reduce((s, b) => s + b.sizeGb, 0);

  const rowsHtml = batches.map((b, idx) => `
    <div class="quar-row" id="demoQuarRow_${idx}">
      <div class="quar-col-chk">
        <button type="button" class="ss-checkbox ${b.checked ? 'is-checked' : ''}" data-action="quar-toggle-check" data-id="${b.id}">
          ${b.checked ? icon('check') : ''}
        </button>
      </div>
      <div class="quar-col-main">
        <div class="quar-title-row">
          <strong>${escapeHtml(b.title)}</strong>
          ${b.isFromAi ? '<span class="ss-pill amber">AI 疑似残留</span>' : ''}
        </div>
        <div class="quar-path mono">${escapeHtml(b.sourceSummary)}</div>
      </div>
      <div class="quar-col-vol">${escapeHtml(b.volume)} · ${escapeHtml(b.time)}</div>
      <div class="quar-col-size tabular"><strong>${b.sizeGb.toFixed(2)} GB</strong></div>
      <div class="quar-col-act">
        <button type="button" class="ss-btn secondary sm" id="demoQuarRestore_${idx}" data-action="quar-restore" data-id="${b.id}">
          ${icon('rotateCcw')} 原位恢复
        </button>
        <button type="button" class="ss-btn danger sm" id="demoQuarDelete_${idx}" data-action="quar-delete" data-id="${b.id}">
          ${icon('trash')} 永久删除
        </button>
      </div>
    </div>
  `).join('');

  return `
    <div class="ss-page ss-quar-page" id="viewCleanupQuarantine">
      <div class="ss-subview-head">
        <div>
          <h2 class="ss-page-title">清理隔离区管理</h2>
          <p class="ss-page-sub">同卷隔离采用 \\\\?\\ 长路径与短 ID 映射保存；先保留恢复机会，确认无碍后再手动永久删除以释放物理空间。</p>
        </div>
        <button type="button" class="ss-btn secondary sm" id="demoQuarBackBtn" data-action="close-quarantine">
          ${icon('arrowLeft')} 返回垃圾清理
        </button>
      </div>

      <!-- Blue Shield Banner -->
      <div class="quar-banner">
        <div class="quar-banner-left">
          ${icon('shield')}
          <div>
            <strong>当前共有 ${batches.length} 批隔离暂存（共 ${totalGb.toFixed(2)} GB）</strong>
            <p>无自动到期删除；迁移原始备份绝不会出现在此列表。需要腾出空间时，请逐项人工确认永久删除。</p>
          </div>
        </div>
        <span class="ss-chip blue">短 ID 映射 · 防 MAX_PATH</span>
      </div>

      <!-- Quarantine Table -->
      <div class="ss-card quar-table-card">
        <div class="quar-thead">
          <span></span>
          <span>隔离项目与原路径映射</span>
          <span>所在卷 / 时间</span>
          <span>占用空间</span>
          <span class="align-right">操作（风险分层防误点）</span>
        </div>
        <div class="quar-tbody">
          ${rowsHtml || '<div class="ss-empty-hint">当前隔离区暂无已隔离批次。在「垃圾清理」页执行文件级清理后，项目会安全移入此处并保留完整恢复机会。</div>'}
        </div>
      </div>

      <!-- Bottom Summary -->
      <div class="ss-card clean-bottom-bar">
        <span class="scan-bottom-hint">
          ${checkedBatches.length > 0 ? `已勾选 ${checkedBatches.length} 批（共 ${checkedGb.toFixed(2)} GB）待手动永久释放` : '点击任意批次「原位恢复」可秒级撤回原路径；确认无碍后点「永久删除」真正释放磁盘空间。'}
        </span>
        <button type="button" class="ss-btn danger sm" ${checkedBatches.length === 0 ? 'disabled' : ''} data-action="quar-delete-checked">
          ${icon('trash')} 批量永久删除 (${checkedBatches.length})
        </button>
      </div>
    </div>
  `;
}

export function renderCleanupView(store) {
  const { cleanup } = store.getState();
  if (cleanup.subView === 'quarantine') return renderQuarantineSubView(store);
  return renderRulesSubView(store);
}

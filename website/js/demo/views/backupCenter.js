/* ==========================================================================
   View: 全局备份管理与迁移记录 (Mirrors 06-backup-center.png)
   ========================================================================== */

import { icon, escapeHtml } from '../icons.js';

export function renderBackupCenterView(store) {
  const { backup } = store.getState();
  const items = backup.items;

  const pendingCount = items.filter((b) => b.status === 'pending').length;
  const verifiedCount = items.filter((b) => b.status === 'verified').length;
  const recycledCount = items.filter((b) => b.status === 'recycled').length;
  const activeCount = pendingCount + verifiedCount;

  const filtered = items.filter((b) => {
    if (backup.filter === 'all') return true;
    return b.status === backup.filter;
  });

  const cardsHtml = filtered.map((b) => {
    const isDone = b.status === 'recycled';
    const statusCls = b.status === 'pending' ? 'amber' : b.status === 'verified' ? 'blue' : 'green';
    const capPillText = isDone
      ? '备份已移入回收站'
      : b.status === 'verified'
        ? `可双确认释放 (${b.sizeGb.toFixed(1)} GB)`
        : `源盘备份保留中 (${b.sizeGb.toFixed(1)} GB)`;

    return `
      <div class="ss-card bak-item-card ${isDone ? 'is-done' : ''}" id="demoBakCard_${b.id}">
        <div class="bak-card-top">
          <div class="bak-card-badges">
            <strong>${escapeHtml(b.title)}</strong>
            <span class="ss-pill ${statusCls}">${escapeHtml(b.statusBadge)}</span>
            <span class="ss-pill blue">${escapeHtml(b.sourceTag)}</span>
            <span class="ss-pill neutral">${capPillText}</span>
            <span class="ss-pill neutral">${escapeHtml(b.verifyLevel)}</span>
          </div>
          <span class="bak-time">${escapeHtml(b.time)}</span>
        </div>

        <div class="bak-path-box mono">
          <div>
            <span class="bak-path-lbl">原路径链接：</span>
            <span>${escapeHtml(b.sourceLink)}</span>
            <span class="bak-arrow"> → </span>
            <span class="bak-path-lbl">目标：</span>
            <span class="blue-text">${escapeHtml(b.targetPath)}</span>
          </div>
          <div class="bak-path-bak ${isDone ? 'muted' : 'amber-text'}">
            <span class="bak-path-lbl">源盘原备份：</span>
            <span>${escapeHtml(b.backupPath)}</span>
          </div>
        </div>

        ${isDone ? `
          <div class="bak-stamp" aria-label="已处理，已移入回收站">
            <div class="bak-stamp-main">✓ 已处理</div>
            <div class="bak-stamp-sub">已移入回收站</div>
          </div>
        ` : ''}

        <div class="bak-card-actions">
          <div class="bak-actions-left">
            <button type="button" class="ss-btn secondary sm" data-action="toast" data-msg="桌面版将打开软链目录：${escapeHtml(b.sourceLink)}">${icon('folderOpen')}打开软件目录</button>
            ${!isDone ? `<button type="button" class="ss-btn secondary sm" data-action="toast" data-msg="桌面版将打开源盘原备份：${escapeHtml(b.backupPath)}">${icon('archive')}打开原始备份</button>` : ''}
            <button type="button" class="ss-btn secondary sm" data-action="bak-to-restore">${icon('rotateCcw')}还原回原盘</button>
            ${isDone ? `<button type="button" class="ss-btn secondary sm" data-action="toast" data-msg="回收站处理回执：通过 Windows Shell 安全移入回收站，零数据损坏">处理明细</button>` : ''}
          </div>
          ${!isDone ? `
            <button type="button" class="ss-btn primary sm" id="demoBakVerifyBtn_${b.id}" data-action="bak-open-confirm" data-id="${b.id}">
              ${icon('shieldCheck')} 验证与处理备份
            </button>
          ` : ''}
        </div>
      </div>
    `;
  }).join('');

  return `
    <div class="ss-page ss-backup-page" id="viewBackupCenter">
      <div class="ss-subview-head">
        <div>
          <h2 class="ss-page-title">全局备份管理与迁移记录</h2>
          <p class="ss-page-sub">共 ${items.length} 条事务记录（覆盖磁盘扫描与手动模式）· ${pendingCount} 项待验证 · ${verifiedCount} 项已验证保留 · ${recycledCount} 项已安全回收</p>
        </div>
        <button type="button" class="ss-btn secondary sm" data-action="toast" data-msg="已按 VolumeGuid + FileId 核验全部 ${items.length} 条备份身份，状态完好">${icon('refresh')}刷新状态核验</button>
      </div>

      ${activeCount > 0 ? `
        <div class="bak-warn-banner">
          <div class="bak-warn-left">
            ${icon('archive')}
            <div>
              <strong>有 ${activeCount} 项迁移备份尚未完成空间释放 —— 请先启动对应软件确认正常，再经双确认处理原盘备份</strong>
              <p>改名备份仍在源盘，暂未释放源盘空间；验证对应软件启动与加载正常后，点击「验证与处理备份」手动清理。</p>
            </div>
          </div>
          <span class="ss-chip amber">${icon('shield')}绝不自动删除</span>
        </div>
      ` : `
        <div class="bak-ok-banner">
          ${icon('checkCircle')}
          <strong>全部迁移备份均已完成核验并安全释放！C: 盘物理空间已真实回升。</strong>
        </div>
      `}

      <div class="bak-filter-bar">
        <div class="bak-filter-pills">
          <button type="button" class="ss-filter-pill ${backup.filter === 'all' ? 'is-active' : ''}" data-action="bak-filter" data-filter="all">全部 (${items.length})</button>
          <button type="button" class="ss-filter-pill ${backup.filter === 'pending' ? 'is-active' : ''}" data-action="bak-filter" data-filter="pending">待验证 (${pendingCount})</button>
          <button type="button" class="ss-filter-pill ${backup.filter === 'verified' ? 'is-active' : ''}" data-action="bak-filter" data-filter="verified">已验证可清理 (${verifiedCount})</button>
          <button type="button" class="ss-filter-pill ${backup.filter === 'recycled' ? 'is-active' : ''}" data-action="bak-filter" data-filter="recycled">历史已处理 (${recycledCount})</button>
        </div>
        <span class="bak-bind-hint">所有备份均通过 VolumeGuid + FileId 身份绑定，不依赖文件名猜测</span>
      </div>

      <div class="bak-list-scroll">
        ${cardsHtml || '<div class="ss-empty-hint">该筛选分类下暂无备份记录。</div>'}
      </div>
    </div>
  `;
}

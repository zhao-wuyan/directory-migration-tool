/* ==========================================================================
   In-Window Authentic Modals:
   1. AI 建议统一审阅弹窗 (Mirrors 07-mcp-review.png)
   2. 备份验证与双确认弹窗 (Mirrors BackupConfirmationWindow.xaml)
   ========================================================================== */

import { icon, escapeHtml } from '../icons.js';
import { INITIAL_AI_PROPOSALS } from '../store.js';

export function renderAiReviewModal(store) {
  const { ai } = store.getState();
  if (!ai.reviewModalOpen) return '';

  const checked = new Set(ai.reviewCheckedIds);
  const q = ai.reviewSearch.trim().toLowerCase();

  const visible = INITIAL_AI_PROPOSALS.filter((p) => {
    if (ai.reviewFilter !== 'all' && p.kind !== ai.reviewFilter) return false;
    if (ai.reviewOnlyAddable && !p.addable) return false;
    if (q && !`${p.title} ${p.path} ${p.reason}`.toLowerCase().includes(q)) return false;
    return true;
  });

  const addableCount = INITIAL_AI_PROPOSALS.filter((p) => p.addable).length;
  const totalGb = INITIAL_AI_PROPOSALS.reduce((s, p) => s + p.sizeGb, 0);

  const itemsHtml = visible.map((p) => {
    const isChk = checked.has(p.id);
    return `
      <div class="rev-item-card tone-${p.badgeTone} ${isChk ? 'is-checked' : ''} ${!p.addable ? 'is-locked' : ''}"
           id="demoRevItem_${p.id}" data-action="rev-toggle-item" data-id="${p.id}">
        <div class="rev-item-chk">
          <button type="button" class="ss-checkbox ${isChk ? 'is-checked' : ''}" ${!p.addable ? 'disabled' : ''} aria-label="勾选 ${escapeHtml(p.title)}">
            ${!p.addable ? icon('lock') : isChk ? icon('check') : ''}
          </button>
        </div>
        <div class="rev-item-body">
          <div class="rev-item-head">
            <span class="ss-pill ${p.badgeTone}">${escapeHtml(p.badge)}</span>
            <strong>${escapeHtml(p.title)}</strong>
            <span class="rev-item-path mono">${escapeHtml(p.path)}</span>
          </div>
          <p class="rev-item-reason">${escapeHtml(p.reason)}</p>
          <div class="rev-item-risk">
            ${icon('alertTriangle')} <span>风险：${escapeHtml(p.risk)}</span>
          </div>
        </div>
        <div class="rev-item-right">
          <strong class="rev-item-size tone-${p.badgeTone} tabular">${p.sizeGb.toFixed(2)} GB</strong>
          <span class="rev-item-link">${escapeHtml(p.actionLabel)}</span>
        </div>
      </div>
    `;
  }).join('');

  return `
    <div class="ss-modal-backdrop" id="demoAiReviewModal" data-action="close-modal-backdrop">
      <div class="ss-modal-window lg" role="dialog" aria-modal="true" aria-label="AI 建议统一审阅弹窗">
        <div class="ss-modal-titlebar">
          <div class="ss-modal-tb-left">
            <img src="assets/app-icon.svg" alt="" width="15" height="15">
            <span>AI 清理与迁移建议统一审阅（默认全不勾选 · 物理零执行权）</span>
          </div>
          <button type="button" class="ss-modal-close-x" data-action="close-ai-review" aria-label="关闭弹窗">${icon('x')}</button>
        </div>

        <div class="ss-modal-body">
          <div class="rev-header">
            <div>
              <h3>AI / MCP 建议汇总：迁移 1 条 + 规则 1 条 + 疑似残留 3 条</h3>
              <span class="ss-chip blue xs tabular">共 ${INITIAL_AI_PROPOSALS.length} 条建议 · 涉及约 ${totalGb.toFixed(2)} GB · 当前可勾选添加 ${addableCount} 项</span>
            </div>
            <span class="ss-chip amber">${icon('shield')}仅勾选加入清单 · 绝不立即执行</span>
          </div>

          <div class="rev-filter-row">
            <div class="rev-filter-pills">
              <button type="button" class="ss-filter-pill ${ai.reviewFilter === 'all' ? 'is-active' : ''}" data-action="rev-filter" data-filter="all">全部 (${INITIAL_AI_PROPOSALS.length})</button>
              <button type="button" id="demoRevFilterResidual" class="ss-filter-pill ${ai.reviewFilter === 'residual' ? 'is-active' : ''}" data-action="rev-filter" data-filter="residual">AI 疑似残留 (3)</button>
              <button type="button" class="ss-filter-pill ${ai.reviewFilter === 'migrate' ? 'is-active' : ''}" data-action="rev-filter" data-filter="migrate">L1 迁移 (1)</button>
              <button type="button" class="ss-filter-pill ${ai.reviewFilter === 'cleanup' ? 'is-active' : ''}" data-action="rev-filter" data-filter="cleanup">2档清理 (1)</button>
            </div>
          </div>

          <div class="rev-search-row">
            <div class="ss-search-box flex1">
              ${icon('search')}
              <input type="text" placeholder="按目录名、规则 ID、路径或理由搜索..." value="${escapeHtml(ai.reviewSearch)}" data-input-action="rev-search" aria-label="搜索 AI 建议">
            </div>
            <button type="button" class="ss-toggle-row" data-action="rev-only-addable">
              <span class="ss-switch ${ai.reviewOnlyAddable ? 'is-on' : ''}"><span></span></span>
              <span>仅看可添加</span>
            </button>
            <button type="button" class="ss-btn secondary sm" data-action="rev-select-all">全选当前可添加项</button>
          </div>

          <div class="rev-list-scroll">
            ${itemsHtml || '<div class="ss-empty-hint">无匹配建议项。</div>'}
          </div>

          <div class="rev-footer">
            <span class="rev-foot-hint">默认全不勾选 · 请先核实目标路径与风险后再勾选添加（绝不立即执行迁移或删除）</span>
            <div class="rev-foot-btns">
              <button type="button" class="ss-btn primary sm" id="demoRevConfirmBtn" data-action="rev-confirm" ${ai.reviewCheckedIds.length === 0 ? 'disabled' : ''}>
                ${ai.reviewCheckedIds.length > 0 ? `加入待办清单 (${ai.reviewCheckedIds.length} 项)` : '请先勾选要添加的项'}
              </button>
              <button type="button" class="ss-btn secondary sm" data-action="close-ai-review">关闭</button>
            </div>
          </div>
        </div>
      </div>
    </div>
  `;
}

export function renderBackupConfirmModal(store) {
  const { backup } = store.getState();
  if (!backup.confirmModalId) return '';

  const item = backup.items.find((b) => b.id === backup.confirmModalId);
  if (!item) return '';

  const isPerm = backup.confirmMode === 'permanent';
  const canConfirm = !isPerm || backup.permanentAck;

  return `
    <div class="ss-modal-backdrop" id="demoBackupConfirmModal" data-action="close-modal-backdrop">
      <div class="ss-modal-window md" role="dialog" aria-modal="true" aria-label="备份验证与双确认弹窗">
        <div class="ss-modal-titlebar">
          <div class="ss-modal-tb-left">
            <img src="assets/app-icon.svg" alt="" width="15" height="15">
            <span>验证并处理原盘备份 — ${escapeHtml(item.title)}</span>
          </div>
          <button type="button" class="ss-modal-close-x" data-action="bak-close-confirm" aria-label="关闭弹窗">${icon('x')}</button>
        </div>

        <div class="ss-modal-body">
          <div class="bak-modal-mode-tabs">
            <button type="button" class="ss-filter-pill ${!isPerm ? 'is-active' : ''}" data-action="bak-confirm-mode" data-mode="recycle">推荐：安全移入 Windows 回收站</button>
            <button type="button" class="ss-filter-pill amber ${isPerm ? 'is-active' : ''}" data-action="bak-confirm-mode" data-mode="permanent">永久删除（高危双确认）</button>
          </div>

          <div class="bak-modal-risk">
            <strong>${isPerm ? '永久删除原盘备份（不可撤销 · 跳过回收站）' : '即将把下方冻结的原始备份移入 Windows 回收站'}</strong>
            <p>只处理下方冻结的备份对象，绝不删除当前生效的目标盘数据；取消将完整保留备份及已记录的验证状态。</p>
          </div>

          <div class="ss-card bak-modal-paths">
            <div class="bak-modal-lbl">冻结的原盘备份路径（VolumeGuid + FileId 已绑定）</div>
            <div class="bak-modal-readonly mono">${escapeHtml(item.backupPath)}</div>
            <div class="bak-modal-lbl">当前生效符号链接路径</div>
            <div class="bak-modal-val mono">${escapeHtml(item.sourceLink)}</div>
            <div class="bak-modal-lbl">目标盘实体数据路径</div>
            <div class="bak-modal-val mono">${escapeHtml(item.targetPath)}</div>
            <div class="bak-modal-verify">核对状态：${escapeHtml(item.verifyLevel)} · 预计可释放原盘空间 <strong>${item.sizeGb.toFixed(1)} GB</strong></div>
          </div>

          ${isPerm ? `
            <div class="bak-perm-ack">
              <div class="bak-perm-head">永久删除高危确认 · 核对原目录名：<code>${escapeHtml(item.title)}</code></div>
              <label class="bak-perm-check" data-action="bak-toggle-perm-ack">
                <span class="ss-checkbox ${backup.permanentAck ? 'is-checked' : ''}">${backup.permanentAck ? icon('check') : ''}</span>
                <span>我已启动对应软件核实数据完好，确认永久删除上述备份对象</span>
              </label>
            </div>
          ` : ''}

          <div class="bak-modal-foot">
            <button type="button" class="ss-btn danger" id="demoBakConfirmExecBtn" data-action="bak-confirm-exec" ${canConfirm ? '' : 'disabled'}>
              ${isPerm ? '确认永久删除备份' : '确认移入 Windows 回收站'}
            </button>
            <button type="button" class="ss-btn primary" data-action="bak-close-confirm">取消并保留备份</button>
          </div>
        </div>
      </div>
    </div>
  `;
}

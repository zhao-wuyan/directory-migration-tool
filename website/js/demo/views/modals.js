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

export function renderBuildArtifactSettingsModal(store) {
  const { cleanup } = store.getState();
  if (!cleanup.buildSettingsOpen) return '';
  const cfg = cleanup.buildSettings;

  return `
    <div class="ss-modal-backdrop" id="demoBuildSettingsModal" data-action="close-modal-backdrop">
      <div class="ss-modal-window md" role="dialog" aria-modal="true" aria-label="项目编译产物扫描设置">
        <div class="ss-modal-titlebar">
          <div class="ss-modal-tb-left">
            <img src="assets/app-icon.svg" alt="" width="15" height="15">
            <span>项目编译产物安全清理设置（v2.1.1 Fluent UI）</span>
          </div>
          <button type="button" class="ss-modal-close-x" data-action="clean-close-build-settings" aria-label="关闭设置窗">${icon('x')}</button>
        </div>

        <div class="ss-modal-body bs-modal-body">
          <div class="bs-setting-row" data-action="clean-toggle-build-setting" data-key="smartDiscovery">
            <div class="bs-setting-copy">
              <strong>启用项目锚点智能发现（默认关闭）</strong>
              <span>开启后在常见工作区按同级项目锚点（pom.xml / package.json / Cargo.toml / *.csproj 等）自动发现 13 类构建产物；自定义代码目录始终精准扫描。</span>
            </div>
            <span class="ss-switch ${cfg.smartDiscovery ? 'is-on' : ''}" role="switch" aria-checked="${cfg.smartDiscovery}"><span></span></span>
          </div>

          <div class="bs-setting-row" data-action="clean-toggle-build-setting" data-key="scanNonNtfs">
            <div class="bs-setting-copy">
              <strong>智能发现包含非 NTFS 卷（ReFS / Dev Drive / exFAT）</strong>
              <span>默认关闭以减少外置盘扫描开销；按物理盘号严格单路限流。</span>
            </div>
            <span class="ss-switch ${cfg.scanNonNtfs ? 'is-on' : ''}" role="switch" aria-checked="${cfg.scanNonNtfs}"><span></span></span>
          </div>

          <div class="bs-segment-box">
            <div class="bs-segment-head">
              <strong>活跃项目保护阈值（含父级 Git 活跃度检测）</strong>
              <span>近期修改过的项目构建目录默认跳过</span>
            </div>
            <div class="bs-seg-pills">
              ${[3, 7, 14].map((d) => `
                <button type="button" class="ss-filter-pill ${cfg.activeDays === d ? 'is-active' : ''}" data-action="clean-set-build-days" data-days="${d}">
                  近 ${d} 天内跳过
                </button>
              `).join('')}
            </div>
          </div>

          <div class="bs-dirs-grid">
            <div class="ss-card bs-dir-card">
              <div class="bs-dir-lbl">自定义代码目录（支持 3 层嵌套工作区）</div>
              ${cfg.customDirs.map((dir) => `<div class="bs-dir-item mono">${escapeHtml(dir)}</div>`).join('')}
            </div>
            <div class="ss-card bs-dir-card">
              <div class="bs-dir-lbl">排除目录（叠加运行时与桌面软件指纹拦截）</div>
              ${cfg.excludeDirs.map((dir) => `<div class="bs-dir-item mono">${escapeHtml(dir)}</div>`).join('')}
            </div>
          </div>

          <div class="bak-modal-foot">
            <span class="bs-foot-note">${icon('shieldCheck', 'ss-ico xs')} 整目录同卷隔离可一键恢复 · 自动排除 npm/Bun/Cargo/JVM 与 Electron/IDE</span>
            <div class="rev-foot-btns">
              <button type="button" class="ss-btn secondary sm" data-action="clean-close-build-settings">取消</button>
              <button type="button" class="ss-btn primary sm" data-action="clean-save-build-settings">保存并刷新编译产物</button>
            </div>
          </div>
        </div>
      </div>
    </div>
  `;
}

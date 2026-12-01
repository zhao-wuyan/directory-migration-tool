/* ==========================================================================
   View: 空间概览 (Mirrors 01-overview.png, with 一键迁移 hidden as requested)
   ========================================================================== */

import { icon } from '../icons.js';

export function renderOverviewView(store) {
  const state = store.getState();
  const drives = store.getDriveStats();
  const unverifiedCount = store.getUnverifiedBackupCount();
  const qCount = state.cleanup.quarantine.length;
  const qSize = state.cleanup.quarantine.reduce((s, q) => s + q.sizeGb, 0);
  const availCleanSize = store.getFlatCleanupItems()
    .filter((it) => !state.cleanup.cleanedIds.includes(it.id) && it.tier <= 2)
    .reduce((s, x) => s + x.sizeGb, 0);

  const recentRows = state.backup.items.slice(0, 3).map((b) => {
    const isDone = b.status === 'recycled';
    const badgeCls = isDone ? 'green' : 'amber';
    const badgeText = isDone ? '已核验 · 备份已回收' : '待核验备份';
    return `
      <div class="ov-recent-row" data-action="nav-page" data-page="backup">
        <span class="ov-src-tag">${b.sourceTag.replace('迁移', '')}</span>
        <div class="ov-recent-mid">
          <div class="ov-recent-title">${b.title}</div>
          <div class="ov-recent-path mono">${b.sourceLink}</div>
        </div>
        <div class="ov-recent-right">
          <span class="ss-pill ${badgeCls}">${badgeText}</span>
          <span class="ov-recent-time">${b.time}</span>
        </div>
      </div>
    `;
  }).join('');

  return `
    <div class="ss-page ss-overview-page" id="viewOverview">
      <div class="ov-head">
        <div class="ov-head-left">
          <h2 class="ss-page-title">空间概览</h2>
          <span class="ov-head-sub">刚刚刷新 · 本机 3 块固定 NTFS 磁盘</span>
        </div>
        <div class="ov-head-right">
          <span class="ss-chip green">${icon('shieldCheck')}管理员权限就绪</span>
          <span class="ss-chip neutral">${icon('hardDrive')}2 块可用 NTFS 目标盘（共 1.48 TB 空闲）</span>
          <button type="button" class="ss-btn secondary sm" data-action="toast" data-msg="已刷新本机 3 块固定 NTFS 卷容量快照（模拟数据）">
            ${icon('refresh')}刷新
          </button>
        </div>
      </div>

      <!-- 3 Drive Cards -->
      <div class="ov-drive-grid">
        <div class="ov-drive-card ${drives.c.hot ? 'is-hot' : 'is-healthy'}" id="demoOvDriveC">
          <div class="ov-drive-top">
            <strong>${drives.c.label}</strong>
            <span class="ss-pill ${drives.c.hot ? 'red' : 'green'}" id="demoOvDriveCState">${drives.c.hot ? '空间紧张' : '空间充裕'}</span>
          </div>
          <div class="ss-progress-track">
            <div class="ss-progress-fill ${drives.c.hot ? 'red' : 'green'}" style="width: ${drives.c.pct}%"></div>
          </div>
          <div class="ov-drive-foot">
            <div>
              <div class="ov-drive-free tabular"><strong>${drives.c.free.toFixed(1)} GB 可用</strong> · 已用 ${drives.c.pct}%</div>
              <div class="ov-drive-cap tabular">${drives.c.used.toFixed(1)} GB / ${drives.c.total.toFixed(1)} GB</div>
            </div>
            <button type="button" class="ss-link-btn" id="demoOvGoScanC" data-action="open-scan-drive" data-drive="C:">去扫描</button>
          </div>
        </div>

        <div class="ov-drive-card">
          <div class="ov-drive-top">
            <strong>${drives.d.label}</strong>
            <span class="ss-pill green">推荐目标盘</span>
          </div>
          <div class="ss-progress-track">
            <div class="ss-progress-fill blue" style="width: ${drives.d.pct}%"></div>
          </div>
          <div class="ov-drive-foot">
            <div>
              <div class="ov-drive-free tabular"><strong>${drives.d.free.toFixed(1)} GB 可用</strong> · 已用 ${drives.d.pct}%</div>
              <div class="ov-drive-cap tabular">${drives.d.used.toFixed(1)} GB / 1.00 TB</div>
            </div>
            <button type="button" class="ss-link-btn" data-action="open-scan-drive" data-drive="D:">去扫描</button>
          </div>
        </div>

        <div class="ov-drive-card">
          <div class="ov-drive-top">
            <strong>${drives.e.label}</strong>
            <span class="ss-pill green">推荐目标盘</span>
          </div>
          <div class="ss-progress-track">
            <div class="ss-progress-fill blue" style="width: ${drives.e.pct}%"></div>
          </div>
          <div class="ov-drive-foot">
            <div>
              <div class="ov-drive-free tabular"><strong>${drives.e.free.toFixed(1)} GB 可用</strong> · 已用 ${drives.e.pct}%</div>
              <div class="ov-drive-cap tabular">${drives.e.used.toFixed(1)} GB / 1.00 TB</div>
            </div>
            <button type="button" class="ss-link-btn" data-action="open-scan-drive" data-drive="E:">去扫描</button>
          </div>
        </div>
      </div>

      <!-- 3 Primary Feature Cards -->
      <div class="ov-feat-grid">
        <div class="ov-feat-card" id="demoOvCardScan">
          <div class="ov-feat-head">
            <span class="ov-feat-icon blue">${icon('radar')}</span>
            <div>
              <div class="ov-feat-title">磁盘扫描</div>
              <div class="ov-feat-sub">定位空间占用大户</div>
            </div>
          </div>
          <p class="ov-feat-desc">只读高速扫描本机 NTFS 卷，定位大软件与目录树，支持批量无感迁移。</p>
          <div class="ov-feat-foot">
            <span class="ov-feat-meta blue">C: 已缓存 MFT 快照（2 分钟前）</span>
            <button type="button" class="ss-btn primary sm" id="demoOvBtnScan" data-action="open-scan-drive" data-drive="C:">
              进入扫描 ${icon('arrowRight')}
            </button>
          </div>
        </div>

        <div class="ov-feat-card" id="demoOvCardClean">
          <div class="ov-feat-head">
            <span class="ov-feat-icon green">${icon('sparklesClean')}</span>
            <div>
              <div class="ov-feat-title">垃圾清理</div>
              <div class="ov-feat-sub">安全释放系统与软件缓存</div>
            </div>
          </div>
          <p class="ov-feat-desc">按 3 档分级清理系统与应用缓存，默认先入同卷隔离区可随时原位撤回。</p>
          <div class="ov-feat-foot">
            <span class="ov-feat-meta green">已发现 ${availCleanSize.toFixed(1)} GB 可清理 · 隔离区兜底</span>
            <button type="button" class="ss-btn secondary sm" id="demoOvBtnClean" data-action="nav-page" data-page="cleanup">
              进入清理 ${icon('arrowRight')}
            </button>
          </div>
        </div>

        <div class="ov-feat-card" id="demoOvCardManual">
          <div class="ov-feat-head">
            <span class="ov-feat-icon slate">${icon('folderMove')}</span>
            <div>
              <div class="ov-feat-title">手动模式</div>
              <div class="ov-feat-sub">自定义目录迁移 / 还原</div>
            </div>
          </div>
          <p class="ov-feat-desc">自由指定源与目标目录，支持符号链接迁移、可逆橙色还原与绿色断链修复。</p>
          <div class="ov-feat-foot">
            <span class="ov-feat-meta muted">源盘保留备份 · 失败自动回滚</span>
            <button type="button" class="ss-btn secondary sm" data-action="nav-page" data-page="manual">
              进入手动 ${icon('arrowRight')}
            </button>
          </div>
        </div>
      </div>

      <!-- AI Assistant Wide Entry Strip (One-Click Migrate intentionally hidden) -->
      <div class="ov-ai-strip">
        <div class="ov-ai-strip-left">
          <div class="ov-ai-strip-title">
            ${icon('bot')}
            <strong>AI 空间助手 · 内置对话 &amp; 本地 MCP 只读接入</strong>
            <span class="ss-pill blue">物理零执行权</span>
          </div>
          <div class="ov-ai-strip-sub">不确定先清哪、先迁哪？联合 MFT 扫描与垃圾清理双快照给出 &lt;USER&gt; 脱敏腾空间规划，所有建议经统一审阅弹窗人工确认。</div>
        </div>
        <button type="button" class="ss-btn soft-primary sm" data-action="nav-page" data-page="ai">
          打开 AI 助手
        </button>
      </div>

      <!-- Bottom 2-Column: Safety Assets & Recent Migrations -->
      <div class="ov-bottom-grid">
        <div class="ss-card ov-panel">
          <div class="ov-panel-head">
            <strong>安全资产与待释放空间</strong>
            <span class="ov-panel-hint">原备份绝不自动删除</span>
          </div>

          <div class="ov-asset-row">
            <span class="ov-asset-ico amber">${icon('archive')}</span>
            <div class="ov-asset-body">
              <div class="ov-asset-title">${unverifiedCount > 0 ? `有 ${unverifiedCount} 项迁移备份待核验` : '全部迁移备份均已完成核验归档'}</div>
              <div class="ov-asset-desc">原目录备份安全保留在源盘，请先启动对应软件核实数据正常后再处理。</div>
            </div>
            <button type="button" class="ss-btn secondary sm" data-action="nav-page" data-page="backup">备份管理</button>
          </div>

          <div class="ov-asset-row">
            <span class="ov-asset-ico green">${icon('shieldCheck')}</span>
            <div class="ov-asset-body">
              <div class="ov-asset-title">隔离区暂存 ${qCount} 批（${qSize.toFixed(2)} GB）</div>
              <div class="ov-asset-desc">默认保留在同卷受保护隔离区，随时可一键原位恢复或手动永久释放。</div>
            </div>
            <button type="button" class="ss-btn secondary sm" data-action="open-quarantine">查看隔离区</button>
          </div>

          <div class="ov-asset-foot">
            ${icon('lock')}
            <span>VolumeGuid + FileId 身份绑定 · 失败自动回滚 · 清理优先同卷隔离</span>
          </div>
        </div>

        <div class="ss-card ov-panel">
          <div class="ov-panel-head">
            <strong>最近迁移记录</strong>
            <button type="button" class="ss-link-btn" data-action="nav-page" data-page="backup">查看全部</button>
          </div>
          <div class="ov-recent-list">
            ${recentRows}
          </div>
        </div>
      </div>
    </div>
  `;
}

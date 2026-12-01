/* ==========================================================================
   View: 手动模式 (Mirrors MainWindow.xaml 4-Step Wizard + 3 Smart Modes)
   ========================================================================== */

import { icon, escapeHtml } from '../icons.js';
import { MANUAL_PRESETS } from '../store.js';

export function renderManualView(store) {
  const { manual } = store.getState();
  const preset = MANUAL_PRESETS[manual.preset] || MANUAL_PRESETS.migrate;
  const isRestore = preset.key === 'restore';
  const step3Label = isRestore ? '3. 执行还原' : '3. 执行迁移';

  const steps = [
    { num: 1, label: '1. 选择路径' },
    { num: 2, label: '2. 扫描分析' },
    { num: 3, label: step3Label },
    { num: 4, label: '4. 完成' }
  ];

  const stepNavHtml = steps.map((st) => {
    const isActive = manual.step === st.num;
    const isDone = manual.step > st.num;
    return `
      <button type="button" class="manual-step-item ${isActive ? 'is-active' : ''} ${isDone ? 'is-done' : ''}"
        data-action="manual-set-step" data-step="${st.num}">
        <span class="manual-step-dot">${isActive ? '●' : isDone ? '✓' : '○'}</span>
        <span>${st.label}</span>
      </button>
    `;
  }).join('');

  let mainBodyHtml = '';
  if (manual.step === 1) {
    mainBodyHtml = `
      <div class="ss-card manual-main-card">
        <div class="manual-card-head">
          <h3>选择源目录和目标目录</h3>
          <span class="ss-pill ${preset.modeTone}" id="demoManualModeBadge">${preset.modeText}</span>
        </div>

        <!-- Quick Demo Preset Selector so web visitors can test all 3 real smart modes -->
        <div class="manual-preset-bar">
          <span class="manual-preset-label">模拟选目录体验智能模式识别：</span>
          <div class="manual-preset-btns">
            <button type="button" id="demoManualPresetMigrate" class="ss-filter-pill ${preset.key === 'migrate' ? 'is-active' : ''}" data-action="manual-preset" data-preset="migrate">普通 NTFS 目录</button>
            <button type="button" id="demoManualPresetRestore" class="ss-filter-pill amber ${preset.key === 'restore' ? 'is-active' : ''}" data-action="manual-preset" data-preset="restore">已迁移软链（橙色还原）</button>
            <button type="button" id="demoManualPresetRepair" class="ss-filter-pill green ${preset.key === 'repair' ? 'is-active' : ''}" data-action="manual-preset" data-preset="repair">断链目标完好（绿色修复）</button>
          </div>
        </div>

        <div class="manual-field">
          <label>源目录（要迁移或还原的目录）</label>
          <div class="manual-input-row">
            <input type="text" class="ss-input mono" value="${escapeHtml(preset.sourcePath)}" readonly>
            <button type="button" class="ss-btn secondary sm" data-action="toast" data-msg="上方可切换 3 种典型场景路径，观察手动模式自动变色识别">浏览...</button>
          </div>
        </div>

        <div class="manual-field">
          <label>${isRestore ? '目标目录（符号链接当前指向 · 自动锁定）' : '目标目录（迁移到的位置）'}</label>
          <div class="manual-input-row">
            <input type="text" class="ss-input mono ${preset.targetReadOnly ? 'is-readonly' : ''}" value="${escapeHtml(preset.targetPath)}" readonly>
            <button type="button" class="ss-btn secondary sm" ${preset.targetReadOnly ? 'disabled' : ''} data-action="toast" data-msg="桌面版支持任意本地固定 NTFS 卷目录">浏览...</button>
          </div>
        </div>

        <div class="manual-adv-row">
          <div class="manual-adv-item">
            <span>大文件阈值 (MB):</span>
            <input type="text" class="ss-input compact tabular" value="${manual.thresholdMb}" readonly>
          </div>
          <div class="manual-adv-item">
            <span>复制线程数:</span>
            <input type="text" class="ss-input compact tabular" value="${manual.threads}" readonly>
          </div>
          <button type="button" class="ss-toggle-row" data-action="manual-toggle-hash">
            <span class="ss-switch ${manual.useHash ? 'is-on' : ''}"><span></span></span>
            <span>完整内容哈希 SHA-256（可选；默认快速核对）</span>
          </button>
        </div>

        ${preset.canRepair ? `
          <div class="manual-repair-box" id="demoManualRepairBox">
            <div class="manual-repair-title">${icon('wrench')} 检测到可修复断链</div>
            <p>${escapeHtml(preset.repairHint)}</p>
          </div>
        ` : `
          <div class="manual-mode-box is-${preset.modeTone}" id="demoManualModeBox">
            <div class="manual-mode-title">${escapeHtml(preset.infoTitle)}</div>
            <p>${escapeHtml(preset.infoDesc)}</p>
            <ul>
              ${preset.tips.map((t) => `<li>${escapeHtml(t)}</li>`).join('')}
            </ul>
          </div>
        `}

        <div class="manual-actions-row">
          ${preset.canRepair ? `
            <button type="button" class="ss-btn green" id="demoManualRepairBtn" data-action="manual-repair">
              ${icon('wrench')} 修复链接（原地重建）
            </button>
          ` : ''}
          <button type="button" class="ss-btn primary" id="demoManualNextBtn" data-action="manual-set-step" data-step="2">
            ${preset.btnText} ${icon('arrowRight')}
          </button>
        </div>
      </div>
    `;
  } else if (manual.step === 2) {
    mainBodyHtml = `
      <div class="ss-card manual-main-card">
        <div class="manual-card-head">
          <h3>步骤 2 · 扫描分析与安全预检</h3>
          <span class="ss-pill green">全部检查通过</span>
        </div>
        <div class="manual-scan-grid">
          <div class="scan-metric-box"><span>待处理容量</span><strong class="tabular">${isRestore ? '56.80 GB' : '22.40 GB'}</strong></div>
          <div class="scan-metric-box"><span>文件总数</span><strong class="tabular">${isRestore ? '94,120 文件' : '68,410 文件'}</strong></div>
          <div class="scan-metric-box"><span>硬链接拓扑</span><strong class="green-text">零外部硬链接</strong></div>
          <div class="scan-metric-box"><span>目标盘可用空间</span><strong class="green-text tabular">653.4 GB 充裕</strong></div>
        </div>
        <div class="manual-mode-box is-${preset.modeTone}">
          <div class="manual-mode-title">安全事务预案已就绪</div>
          <p>${isRestore
            ? '将从 D:\\ShiftSpaceMigrated\\WeChat Files 镜像复制回 C: 原路径，并保留目标端 .bak_ 还原副本供核验。'
            : '将使用 Robocopy 8 线程镜像复制到目标盘，核验通过后原目录改名留存 .bak_ 备份并在原路径建透明符号链接。'}</p>
        </div>
        <div class="manual-actions-row">
          <button type="button" class="ss-btn secondary" data-action="manual-set-step" data-step="1">${icon('arrowLeft')} 上一步</button>
          <button type="button" class="ss-btn primary" data-action="manual-set-step" data-step="3">开始${isRestore ? '安全还原' : '安全迁移'} ${icon('arrowRight')}</button>
        </div>
      </div>
    `;
  } else if (manual.step === 3) {
    mainBodyHtml = `
      <div class="ss-card manual-main-card">
        <div class="manual-card-head">
          <h3>步骤 3 · ${isRestore ? '正在执行反向还原' : '正在执行镜像迁移'}</h3>
          <span class="ss-pill blue tabular">${manual.execProgress}% · 618 MB/s</span>
        </div>
        <div class="ss-progress-track lg"><div class="ss-progress-fill blue" style="width:${manual.execProgress}%"></div></div>
        <div class="manual-log-box mono">
          <div>[10:02:11] 事务已注册 · VolumeGuid + FileId 身份锁定</div>
          <div>[10:02:12] 进程占用与 L0–L3 安全准入复核通过</div>
          <div>[10:02:13] Robocopy /MIR /COPY:DATSO /MT:${manual.threads} 镜像复制中 (${manual.execProgress}%)...</div>
          <div>[10:02:15] ${manual.useHash ? '已启用完整 SHA-256 逐字节校验' : '快速完整性核对 + ACL 权限一致性校验就绪'}</div>
        </div>
        <div class="manual-actions-row">
          <button type="button" class="ss-btn secondary" data-action="manual-set-step" data-step="1">返回路径设置</button>
          <button type="button" class="ss-btn primary" data-action="manual-set-step" data-step="4">查看完成结果 ${icon('arrowRight')}</button>
        </div>
      </div>
    `;
  } else {
    mainBodyHtml = `
      <div class="ss-card manual-main-card">
        <div class="manual-done-hero">
          <span class="manual-done-ico">${icon('checkCircle')}</span>
          <h3>${manual.repairedDone ? '断链修复完成 · 未重复拷贝任何数据' : isRestore ? '安全还原完成 · 数据已完整迁回原盘' : '安全迁移完成 · 透明符号链接已就绪'}</h3>
          <p>${manual.repairedDone
            ? '已在原路径重新建立目录符号链接，指向完好的目标目录，软件可立即正常启动。'
            : '原目录/原目标均已安全改名保留 .bak_ 备份，请启动对应软件确认正常后再前往「备份管理」双确认释放。'}</p>
        </div>
        <div class="queue-path-flow mono">
          <span class="queue-path-src">${escapeHtml(preset.sourcePath)}</span>
          <span class="queue-path-arrow">${icon('arrowRight')}</span>
          <span class="queue-path-dst">${escapeHtml(preset.targetPath)}</span>
        </div>
        <div class="manual-actions-row">
          <button type="button" class="ss-btn secondary" data-action="manual-set-step" data-step="1">体验其他模式</button>
          <button type="button" class="ss-btn primary" data-action="nav-page" data-page="backup">前往备份管理核验</button>
        </div>
      </div>
    `;
  }

  return `
    <div class="ss-page ss-manual-page" id="viewManualMode">
      <div class="manual-split">
        <!-- Left 196px Step Navigator Card (Mirrors MainWindow.xaml) -->
        <div class="ss-card manual-step-card">
          <div class="manual-step-title">步骤</div>
          <div class="manual-step-list">${stepNavHtml}</div>
          <div class="manual-step-foot">
            ${icon('shieldCheck')}
            <span>单目录精控模式 · 自动识别迁移 / 橙色还原 / 绿色修复三态</span>
          </div>
        </div>

        <!-- Right Main Content -->
        <div class="manual-content-col">
          ${mainBodyHtml}
        </div>
      </div>
    </div>
  `;
}

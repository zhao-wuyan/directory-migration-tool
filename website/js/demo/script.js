/* ==========================================================================
   ShiftSpace Auto-Demo Choreography — 6 Functional Modules, 11 End-to-End Acts
   - Per-act natural durations (no dead pauses after clicking navigation)
   - Every cursor move either triggers a real UI response on arrival or spotlights
     a key visual change right as the narrator explains it.
   ========================================================================== */

export const DEMO_MODULES = [
  { id: 'overview', label: '空间概览', acts: [0] },
  { id: 'scan', label: '磁盘扫描 & 迁移', acts: [1, 2, 3] },
  { id: 'cleanup', label: '垃圾清理 & 隔离区', acts: [4, 5] },
  { id: 'manual', label: '手动模式', acts: [6] },
  { id: 'ai', label: 'AI & 外部 MCP', acts: [7, 8] },
  { id: 'backup', label: '备份核验 & 释放', acts: [9, 10] }
];

const RAW_ACTS = [
  // Module 1: Overview (Act 1 — snappy 6.4s)
  {
    id: 0,
    moduleId: 'overview',
    code: '01 / 11',
    duration: 6.4,
    title: '空间概览',
    setup(store) {
      store.reset();
      store.setPage('overview');
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 1 · 空间概览】一屏看清 3 块固定 NTFS 卷余量：C: 盘已用 88%（仅剩 59.2 GB）触发空间紧张预警',
        target: '#demoOvDriveC'
      },
      {
        t: 2.7,
        text: 'D:/E: 标记为推荐目标盘，底部实时汇总待核验备份与隔离区资产',
        target: '#demoOvCardScan'
      },
      {
        t: 5.0,
        text: '点击「进入扫描」，立即启动 NTFS MFT 极速只读扫盘',
        target: '#demoOvBtnScan',
        click: true
      }
    ]
  },

  // Module 2: Disk Scan & Batch Migration (Acts 2, 3, 4 — Complete End-to-End)
  {
    id: 1,
    moduleId: 'scan',
    code: '02 / 11',
    duration: 9.8,
    title: 'MFT 目录树与 L0–L3 准入',
    setup(store) {
      store.setPage('scan');
      store.state.scan.subView = 'tree';
      store.state.scan.viewMode = 'tree';
      store.state.scan.expandedIds = ['users'];
      store.state.scan.checkedIds = ['android-sdk'];
      store.state.scan.selectedId = 'android-sdk';
      store.emit();
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 2 · 磁盘扫描 1/3】2.4 秒只读解析 MFT，Android SDK 命中 L1 推荐迁移（56.80 GB）',
        target: '#demoScanRow_android-sdk'
      },
      {
        t: 2.1,
        text: '点击 Docker 目录：识别为 L2 原生引导，界面锁定直勾并在右侧给出官方设置迁移指引',
        target: '#demoScanRow_docker',
        click: true,
        action(store) { store.selectScanNode('docker'); }
      },
      {
        t: 4.5,
        text: '点击 Windows 目录：命中 L0 系统保护红线，内核硬性拒绝迁移',
        target: '#demoScanRow_windows',
        click: true,
        action(store) { store.selectScanNode('windows'); }
      },
      {
        t: 6.5,
        text: '勾选 L3 人工确认目录 Ollama 模型（31.60 GB），底部实时汇总 2 个目录 · 88.40 GB',
        target: '#demoScanCheck_ollama',
        click: true,
        action(store) {
          if (!store.state.scan.checkedIds.includes('ollama')) store.state.scan.checkedIds.push('ollama');
          store.selectScanNode('ollama');
        }
      },
      {
        t: 8.5,
        text: '点击右下角「前往迁移清单 (2)」，进入统一目标盘设置与安全预检',
        target: '#demoScanGoQueueBtn',
        click: true
      }
    ]
  },
  {
    id: 2,
    moduleId: 'scan',
    code: '03 / 11',
    duration: 7.0,
    title: '待迁移清单与安全预检',
    setup(store) {
      store.setPage('scan');
      store.state.scan.checkedIds = ['android-sdk', 'ollama'];
      store.state.scan.verifyLevel = 'fast';
      store.state.scan.subView = 'queue';
      store.emit();
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 2 · 磁盘扫描 2/3】统一设置目标盘 D:\\ShiftSpaceMigrated，全部待迁项自动通过进程占用与硬链接预检',
        target: '#viewDiskScanQueue .queue-config-bar'
      },
      {
        t: 2.5,
        text: '点击切换「完整 SHA-256」逐字节核对级别（默认快速核对，绝不虚标逐字节一致）',
        target: '#demoVerifyHashBtn',
        click: true,
        action(store) { store.setScanVerifyLevel('sha256'); }
      },
      {
        t: 5.5,
        text: '点击「开始安全批量迁移」，进入串行事务执行进度页',
        target: '#demoStartBatchBtn',
        click: true
      }
    ]
  },
  {
    id: 3,
    moduleId: 'scan',
    code: '04 / 11',
    duration: 8.2,
    title: '批量无感迁移执行',
    setup(store) {
      store.setPage('scan');
      store.state.scan.checkedIds = ['android-sdk', 'ollama'];
      store.state.scan.subView = 'exec';
      store.setBatchProgress(24, 0, false);
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 2 · 磁盘扫描 3/3】左侧串行执行队列，右侧 4 步执行流水线 + EMA 实时速度指标：Robocopy 8 线程镜像复制中',
        target: '#demoExecSteps',
        action(store) { store.setBatchProgress(52, 0, false); }
      },
      {
        t: 2.4,
        text: 'Android SDK 完成并开始第 2 项 Ollama：完整保留 ACL、内部闭环硬链接与 >260 超长路径',
        target: '#demoExecSteps',
        action(store) { store.setBatchProgress(84, 1, false); }
      },
      {
        t: 4.8,
        text: '全部迁移完成！原目录改名留存 .bak_ 备份（绝不自动删），已自动登记至全局备份中心',
        target: '#demoExecSteps',
        action(store) { store.setBatchProgress(100, 1, true); }
      },
      {
        t: 6.9,
        text: '磁盘扫描模块闭环结束！点击顶栏「垃圾清理」演示独立三档清理与隔离区',
        target: '#ssNavCleanup',
        click: true
      }
    ]
  },

  // Module 3: 3-Tier Cleanup & Quarantine (Acts 5, 6 — Complete End-to-End)
  {
    id: 4,
    moduleId: 'cleanup',
    code: '05 / 11',
    duration: 9.8,
    title: '三档安全垃圾清理',
    setup(store) {
      store.setPage('cleanup');
      store.state.cleanup.subView = 'rules';
      store.state.cleanup.category = 'all';
      store.state.cleanup.diskFilter = 'all';
      store.state.cleanup.devGroupExpanded = false;
      store.state.cleanup.cleanedIds = [];
      store.state.cleanup.checkedIds = ['temp-sys', 'temp-shader', 'temp-browser'];
      store.state.cleanup.selectedItemId = 'temp-sys';
      store.emit();
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 3 · 垃圾清理 1/2】三栏布局：左分类与永久排除红线，中按盘筛选与 1/2/3 档，右安全说明与命中明细',
        target: '#demoCleanRow_temp-sys'
      },
      {
        t: 2.2,
        text: '点击展开「开发者包管理器与构建缓存」分组，自动保护本地安装与企业私有源',
        target: '#demoCleanGroupDev',
        click: true,
        action(store) {
          store.state.cleanup.devGroupExpanded = true;
          store.emit();
        }
      },
      {
        t: 4.4,
        text: '勾选 npm 公开下载缓存（4.85 GB），右侧同步展示安全说明与候选明细，底部汇总实时更新',
        target: '#demoCleanRow_dev-npm',
        click: true,
        action(store) {
          if (!store.state.cleanup.checkedIds.includes('dev-npm')) store.state.cleanup.checkedIds.push('dev-npm');
          store.state.cleanup.selectedItemId = 'dev-npm';
          store.emit();
        }
      },
      {
        t: 6.6,
        text: '点击「执行所选清理」：文件级缓存原子移入同卷受保护隔离区，隔离区角标实时 +1',
        target: '#demoCleanExecBtn',
        click: true,
        action(store) { store.executeCleanupNow(); }
      },
      {
        t: 8.6,
        text: '点击右上角「隔离区」按钮，演示误清理后如何一键原位撤回',
        target: '#demoOpenQuarantineBtn',
        click: true
      }
    ]
  },
  {
    id: 5,
    moduleId: 'cleanup',
    code: '06 / 11',
    duration: 7.2,
    title: '同卷隔离区与原位恢复',
    setup(store) {
      store.setPage('cleanup');
      if (store.state.cleanup.quarantine.length < 2) {
        store.state.cleanup.checkedIds = ['temp-sys', 'dev-npm'];
        store.executeCleanupNow();
      }
      store.state.cleanup.subView = 'quarantine';
      store.emit();
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 3 · 垃圾清理 2/2】进入「清理隔离区管理」：\\\\?\\ 长路径与短 ID 映射保存，绝不自动到期静默删除',
        target: '#demoQuarRow_0'
      },
      {
        t: 2.8,
        text: '点击「原位恢复」：刚隔离的批次秒级无损撤回原始路径，用得彻底放心',
        target: '#demoQuarRestore_0',
        click: true,
        action(store) {
          const first = store.state.cleanup.quarantine[0];
          if (first) store.restoreQuarantineBatch(first.id);
        }
      },
      {
        t: 5.9,
        text: '垃圾清理模块闭环结束！点击顶栏「手动模式」体验迁移、橙色还原与绿色断链修复',
        target: '#ssNavManual',
        click: true
      }
    ]
  },

  // Module 4: Manual Mode (Act 7 — All 3 Smart Modes + Repair Closure)
  {
    id: 6,
    moduleId: 'manual',
    code: '07 / 11',
    duration: 9.8,
    title: '手动模式三态智能识别',
    setup(store) {
      store.setPage('manual');
      store.setManualPreset('migrate');
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 4 · 手动模式】左侧 4 步向导，普通目录进入蓝色迁移模式，可自定义线程数与 SHA-256 哈希核对',
        target: '#demoManualModeBox'
      },
      {
        t: 2.4,
        text: '点击切换「已迁移软链」：程序自动切入橙色「还原模式」并锁定指向，数据可完整无损搬回原盘',
        target: '#demoManualPresetRestore',
        click: true,
        action(store) { store.setManualPreset('restore'); }
      },
      {
        t: 4.9,
        text: '点击切换「软链丢失但目标完好」：自动出现绿色「修复链接」，无需重复拷贝 31.6 GB 数据',
        target: '#demoManualPresetRepair',
        click: true,
        action(store) { store.setManualPreset('repair'); }
      },
      {
        t: 7.0,
        text: '点击「修复链接」：毫秒级原地重建符号链接，直达完成页！',
        target: '#demoManualRepairBtn',
        click: true,
        action(store) { store.triggerManualRepair(); }
      },
      {
        t: 8.6,
        text: '手动模式闭环结束！点击顶栏「AI 助手」体验双快照诊断与外部 MCP',
        target: '#ssNavAi',
        click: true
      }
    ]
  },

  // Module 5: AI Diagnosis & External MCP (Acts 8, 9 — Complete End-to-End)
  {
    id: 7,
    moduleId: 'ai',
    code: '08 / 11',
    duration: 9.6,
    title: '内置 AI 与外部 MCP 接入',
    setup(store) {
      store.setPage('ai');
      store.state.ai.leftTab = 'context';
      store.state.ai.extraMessages = [];
      store.state.ai.reviewModalOpen = false;
      store.emit();
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 5 · AI & MCP 1/2】左侧双快照 <USER> 脱敏授权，右侧三会话隔离与只读工具调用流',
        target: '#demoAiChatScroll'
      },
      {
        t: 2.5,
        text: '点击右侧「全盘腾空间」快捷提问：AI 仅调用只读元数据工具，立即输出分步腾空间建议',
        target: '#demoAiQuickAll',
        click: true,
        action(store) { store.sendAiQuickPrompt('全盘腾空间'); }
      },
      {
        t: 5.3,
        text: '点击左侧「外部 MCP」标签：NativeAOT stdio 不开端口，顶部红框物理永久锁定零执行权',
        target: '#demoAiTabMcp',
        click: true,
        action(store) { store.setAiLeftTab('mcp'); }
      },
      {
        t: 8.2,
        text: '点击右下角「统一查看与添加」，打开 AI 与 MCP 共享的统一审阅弹窗',
        target: '#demoAiOpenReviewBtn',
        click: true
      }
    ]
  },
  {
    id: 8,
    moduleId: 'ai',
    code: '09 / 11',
    duration: 8.6,
    title: 'AI 建议统一审阅弹窗',
    setup(store) {
      store.setPage('ai');
      store.state.ai.leftTab = 'mcp';
      store.state.ai.reviewCheckedIds = [];
      store.openAiReviewModal(true);
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 5 · AI & MCP 2/2】统一审阅弹窗强制「默认全不勾选」：每项标明路径、理由与风险，受保护环境硬拦截',
        target: '#demoRevItem_prop-docker-old'
      },
      {
        t: 2.3,
        text: '人工核实后勾选 Android SDK 迁移建议（56.80 GB）',
        target: '#demoRevItem_prop-android-mig',
        click: true,
        action(store) {
          store.state.ai.reviewCheckedIds = ['prop-android-mig'];
          store.emit();
        }
      },
      {
        t: 4.3,
        text: '再勾选 npm 包下载缓存（4.85 GB），底部确认按钮实时变为「加入待办清单 (2 项)」',
        target: '#demoRevItem_prop-npm-cache',
        click: true,
        action(store) {
          store.state.ai.reviewCheckedIds = ['prop-android-mig', 'prop-npm-cache'];
          store.emit();
        }
      },
      {
        t: 6.1,
        text: '点击「加入待办清单」：仅暂存清单、绝不自动删除或迁移！',
        target: '#demoRevConfirmBtn',
        click: true,
        action(store) { store.confirmAiProposals(); }
      },
      {
        t: 7.4,
        text: 'AI & MCP 闭环结束！最后点击顶栏「备份管理」体验核验与释放原盘空间',
        target: '#ssNavBackup',
        click: true
      }
    ]
  },

  // Module 6: Global Backup Verification & Space Reclaimed (Acts 10, 11 — Grand Finale)
  {
    id: 9,
    moduleId: 'backup',
    code: '10 / 11',
    duration: 8.4,
    title: '全局备份核验与双确认',
    setup(store) {
      store.setPage('backup');
      store.state.ai.reviewModalOpen = false;
      store.state.backup.filter = 'all';
      store.state.backup.confirmModalId = null;
      const bak = store.state.backup.items.find((b) => b.id === 'bak-android');
      if (bak) {
        bak.status = 'pending';
        bak.statusBadge = '待用户验证';
      }
      store.state.reclaimedFromCGb = 0;
      store.emit();
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 6 · 备份核验 1/2】全模式原盘 .bak_ 备份按 VolumeGuid + FileId 绑定，绝不自动删除',
        target: '#demoBakCard_bak-android'
      },
      {
        t: 2.5,
        text: '启动 Android Studio 核验构建正常后，点击「验证与处理备份」弹出独立双确认弹窗（默认聚焦取消）',
        target: '#demoBakVerifyBtn_bak-android',
        click: true,
        action(store) { store.openBackupConfirmModal('bak-android'); }
      },
      {
        t: 5.8,
        text: '核对冻结备份路径无误，点击「确认移入 Windows 回收站」经 Shell 安全回收释放 56.8 GB',
        target: '#demoBakConfirmExecBtn',
        click: true,
        action(store) { store.confirmBackupRelease(); }
      }
    ]
  },
  {
    id: 10,
    moduleId: 'backup',
    code: '11 / 11',
    duration: 7.6,
    title: '盖章归档与空间释放成果',
    setup(store) {
      store.setPage('backup');
      const bak = store.state.backup.items.find((b) => b.id === 'bak-android');
      if (bak && bak.status !== 'recycled') {
        bak.status = 'recycled';
        bak.statusBadge = '已完成归档';
        store.state.reclaimedFromCGb = 56.8;
      }
      store.state.backup.confirmModalId = null;
      store.emit();
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 6 · 备份核验 2/2】Android SDK 原盘备份盖上绿色「✓ 已处理 · 已移入回收站」印章，顶栏待核验角标实时减 1',
        target: '#demoBakCard_bak-android'
      },
      {
        t: 3.1,
        text: '点击顶栏「概览」查看最终空间释放成果',
        target: '#ssNavOverview',
        click: true,
        action(store) { store.setPage('overview'); }
      },
      {
        t: 4.5,
        text: 'C: 盘已用由 88% 真实降至 77%（可用升至 116.0 GB，转绿充裕）！你可以随时点击任意控件自由试用',
        target: '#demoOvDriveC'
      }
    ]
  }
];

let cursorSec = 0;
export const DEMO_ACTS = RAW_ACTS.map((act) => {
  const start = cursorSec;
  cursorSec += act.duration;
  return { ...act, start, end: cursorSec };
});

export const TOTAL_DURATION = cursorSec;

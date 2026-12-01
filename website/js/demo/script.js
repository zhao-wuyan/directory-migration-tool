/* ==========================================================================
   ShiftSpace Auto-Demo Choreography — 6 Functional Modules, 11 End-to-End Acts
   Each module runs from start to complete closure before switching to the next.
   ========================================================================== */

export const DEMO_MODULES = [
  { id: 'overview', label: '空间概览', acts: [0] },
  { id: 'scan', label: '磁盘扫描 & 迁移', acts: [1, 2, 3] },
  { id: 'cleanup', label: '垃圾清理 & 隔离区', acts: [4, 5] },
  { id: 'manual', label: '手动模式', acts: [6] },
  { id: 'ai', label: 'AI & 外部 MCP', acts: [7, 8] },
  { id: 'backup', label: '备份核验 & 释放', acts: [9, 10] }
];

export const ACT_DURATION = 9.5; // seconds per act

export const DEMO_ACTS = [
  // Module 1: Overview (Act 1)
  {
    id: 0,
    moduleId: 'overview',
    code: '01 / 11',
    title: '空间概览',
    screenshot: 'assets/screenshots/01-overview.png',
    setup(store) {
      store.reset();
      store.setPage('overview');
    },
    beats: [
      { t: 0.0, text: '【模块 1 · 空间概览】一屏掌握 3 块固定 NTFS 卷余量、管理员权限与待核验备份资产', target: '#demoOvDriveC' },
      { t: 3.3, text: '系统盘 C: 已用 88%（仅剩 59.2 GB）触发红色紧张预警，D:/E: 标记为推荐目标盘', target: '#demoOvCardClean' },
      { t: 6.5, text: '点击 C: 盘「进入扫描」，启动 NTFS MFT 极速只读扫盘定位空间大户', target: '#demoOvBtnScan', click: true }
    ]
  },

  // Module 2: Disk Scan & Batch Migration (Acts 2, 3, 4 — Complete End-to-End)
  {
    id: 1,
    moduleId: 'scan',
    code: '02 / 11',
    title: 'MFT 目录树与 L0–L3 准入',
    screenshot: 'assets/screenshots/02-disk-scan.png',
    setup(store) {
      store.setPage('scan');
      store.state.scan.subView = 'tree';
      store.state.scan.viewMode = 'tree';
      store.state.scan.expandedIds = ['users'];
      store.state.scan.checkedIds = ['wechat'];
      store.state.scan.selectedId = 'wechat';
      store.emit();
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 2 · 磁盘扫描 1/3】只读解析原始 NTFS MFT，2.4 秒定位 612,480 文件占用分布',
        target: '#demoScanRow_wechat'
      },
      {
        t: 2.6,
        text: '点击 Docker 目录：命中 L2 原生引导，界面锁定勾选并在右侧展示官方迁移指引；Windows 由 L0 硬拒绝保护',
        target: '#demoScanRow_docker',
        click: true,
        action(store) { store.selectScanNode('docker'); }
      },
      {
        t: 5.3,
        text: '勾选 L3 人工确认目录 Ollama 模型（31.60 GB），与 L1 微信数据一起加入待迁移清单',
        target: '#demoScanCheck_ollama',
        click: true,
        action(store) {
          if (!store.state.scan.checkedIds.includes('ollama')) store.state.scan.checkedIds.push('ollama');
          store.selectScanNode('ollama');
        }
      },
      {
        t: 7.4,
        text: '仅勾选不会立即动盘！点击右下角「前往迁移清单 (2)」进入安全预检阶段',
        target: '#demoScanGoQueueBtn',
        click: true
      }
    ]
  },
  {
    id: 2,
    moduleId: 'scan',
    code: '03 / 11',
    title: '待迁移清单与安全预检',
    screenshot: 'assets/screenshots/02-disk-scan.png',
    setup(store) {
      store.setPage('scan');
      store.state.scan.checkedIds = ['wechat', 'ollama'];
      store.state.scan.verifyLevel = 'fast';
      store.state.scan.subView = 'queue';
      store.emit();
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 2 · 磁盘扫描 2/3】待迁移清单统一设置目标盘 D:\\ShiftSpaceMigrated，自动做进程与硬链接安全预检',
        target: '#viewDiskScanQueue .queue-config-bar'
      },
      {
        t: 3.4,
        text: '可按需切换「完整 SHA-256」逐字节完整性核对（默认快速核对，不虚标逐字节一致）',
        target: '#demoVerifyHashBtn',
        click: true,
        action(store) { store.setScanVerifyLevel('sha256'); }
      },
      {
        t: 6.5,
        text: '预检全部通过！点击「开始安全批量迁移」，进入串行事务执行视图',
        target: '#demoStartBatchBtn',
        click: true
      }
    ]
  },
  {
    id: 3,
    moduleId: 'scan',
    code: '04 / 11',
    title: '批量无感迁移执行',
    screenshot: 'assets/screenshots/02-disk-scan.png',
    setup(store) {
      store.setPage('scan');
      store.state.scan.checkedIds = ['wechat', 'ollama'];
      store.state.scan.subView = 'exec';
      store.setBatchProgress(24, 0, false);
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 2 · 磁盘扫描 3/3】左侧串行队列，右侧 6 阶段内嵌进度条：计划冻结 → 占用预检 → Robocopy 8 线程镜像',
        target: '#demoExecSteps',
        action(store) { store.setBatchProgress(54, 0, false); }
      },
      {
        t: 3.3,
        text: '完整保留根目录 ACL、内部闭环硬链接与 >260 超长路径，原目录改名留存 .bak_ 备份绝不自动删',
        target: '#demoExecSteps',
        action(store) { store.setBatchProgress(86, 1, false); }
      },
      {
        t: 6.5,
        text: '批量迁移闭环完成并登记备份中心！接下来切换到顶栏「垃圾清理」演示独立三档清理与隔离区',
        target: '#ssNavCleanup',
        click: true,
        action(store) { store.setBatchProgress(100, 1, true); }
      }
    ]
  },

  // Module 3: 3-Tier Cleanup & Quarantine (Acts 5, 6 — Complete End-to-End)
  {
    id: 4,
    moduleId: 'cleanup',
    code: '05 / 11',
    title: '三档安全垃圾清理',
    screenshot: 'assets/screenshots/03-cleanup.png',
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
        text: '【模块 3 · 垃圾清理 1/2】真实三栏布局：左侧分类与永久排除红线，中间按盘筛选与 1/2/3 档，右侧安全明细',
        target: '#demoCleanRow_temp-sys'
      },
      {
        t: 2.8,
        text: '点击展开「开发者包管理器与构建缓存」分组，自动保护本地与企业私有源，再勾选 npm 公开缓存',
        target: '#demoCleanGroupDev',
        click: true,
        action(store) {
          store.state.cleanup.devGroupExpanded = true;
          if (!store.state.cleanup.checkedIds.includes('dev-npm')) store.state.cleanup.checkedIds.push('dev-npm');
          store.state.cleanup.selectedItemId = 'dev-npm';
          store.emit();
        }
      },
      {
        t: 6.0,
        text: '点击「执行所选清理」：文件级缓存默认原子移入同卷受保护隔离区，随后点「隔离区」验证可撤回',
        target: '#demoCleanExecBtn',
        click: true,
        action(store) { store.executeCleanupNow(); }
      }
    ]
  },
  {
    id: 5,
    moduleId: 'cleanup',
    code: '06 / 11',
    title: '同卷隔离区与原位恢复',
    screenshot: 'assets/screenshots/03-cleanup.png',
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
        text: '【模块 3 · 垃圾清理 2/2】进入「清理隔离区管理」：采用 \\\\?\\ 长路径与短 ID 映射保存，无自动到期静默删除',
        target: '#demoQuarRow_0'
      },
      {
        t: 3.4,
        text: '后悔清理了某批缓存？直接点击「原位恢复」，秒级无损撤回原始路径，真正做到绝不误删',
        target: '#demoQuarRestore_0',
        click: true,
        action(store) {
          const first = store.state.cleanup.quarantine[0];
          if (first) store.restoreQuarantineBatch(first.id);
        }
      },
      {
        t: 6.8,
        text: '清理与隔离区闭环结束！点击顶栏「手动模式」体验单目录迁移、橙色还原与绿色断链修复',
        target: '#ssNavManual',
        click: true
      }
    ]
  },

  // Module 4: Manual Mode (Act 7 — All 3 Smart Modes)
  {
    id: 6,
    moduleId: 'manual',
    code: '07 / 11',
    title: '手动模式三态智能识别',
    screenshot: 'assets/screenshots/01-overview.png',
    setup(store) {
      store.setPage('manual');
      store.setManualPreset('migrate');
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 4 · 手动模式】左侧 4 步向导，支持单目录自定义线程数、大文件阈值与 SHA-256 哈希核对',
        target: '#demoManualModeBox'
      },
      {
        t: 3.0,
        text: '选中已迁移符号链接时自动切入橙色「还原模式」：锁定目标指向，数据可完整搬回原盘并留还原副本',
        target: '#demoManualPresetRestore',
        click: true,
        action(store) { store.setManualPreset('restore'); }
      },
      {
        t: 6.0,
        text: '若软链丢失但目标完好，自动弹出绿色「修复链接」：不重复拷贝数据直接原地重建软链；随后进入 AI 助手',
        target: '#demoManualPresetRepair',
        click: true,
        action(store) { store.setManualPreset('repair'); }
      }
    ]
  },

  // Module 5: AI Diagnosis & External MCP (Acts 8, 9 — Complete End-to-End)
  {
    id: 7,
    moduleId: 'ai',
    code: '08 / 11',
    title: '内置 AI 与外部 MCP 接入',
    screenshot: 'assets/screenshots/04-ai-assistant.png',
    setup(store) {
      store.setPage('ai');
      store.state.ai.leftTab = 'context';
      store.state.ai.reviewModalOpen = false;
      store.emit();
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 5 · AI & MCP 1/2】左侧展示脱敏双快照上下文（用户名脱敏为 <USER>），右侧三会话隔离与只读工具调用流',
        target: '#demoAiChatScroll'
      },
      {
        t: 3.4,
        text: '切换到「外部 MCP」：NativeAOT stdio 桥接不开放端口，顶部红框物理永久锁定零执行权，一键接入 Claude/Cursor/Codex',
        target: '#demoAiTabMcp',
        click: true,
        action(store) { store.setAiLeftTab('mcp'); }
      },
      {
        t: 6.8,
        text: '点击右侧「统一查看与添加」，打开 AI 与 MCP 共享的统一审阅弹窗逐条人工核实',
        target: '#demoAiOpenReviewBtn',
        click: true
      }
    ]
  },
  {
    id: 8,
    moduleId: 'ai',
    code: '09 / 11',
    title: 'AI 建议统一审阅弹窗',
    screenshot: 'assets/screenshots/07-mcp-review.png',
    setup(store) {
      store.setPage('ai');
      store.state.ai.leftTab = 'mcp';
      store.state.ai.reviewCheckedIds = [];
      store.openAiReviewModal(true);
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 5 · AI & MCP 2/2】统一审阅弹窗强制「默认全不勾选」：WSL 等整套环境硬拦截禁止直勾，每项附带风险说明',
        target: '#demoRevItem_prop-docker-old'
      },
      {
        t: 3.2,
        text: '人工核实路径与理由后，勾选 WeChat 迁移建议与 npm 缓存建议（仅加入待办清单，绝不触发删除或迁移）',
        target: '#demoRevItem_prop-wechat-mig',
        click: true,
        action(store) {
          store.state.ai.reviewCheckedIds = ['prop-wechat-mig', 'prop-npm-cache'];
          store.emit();
        }
      },
      {
        t: 6.4,
        text: '点击「加入待办清单」完成 AI 审阅闭环！最后点击顶栏「备份管理」体验核验与真正释放原盘空间',
        target: '#demoRevConfirmBtn',
        click: true,
        action(store) { store.confirmAiProposals(); }
      }
    ]
  },

  // Module 6: Global Backup Verification & Space Reclaimed (Acts 10, 11 — Grand Finale)
  {
    id: 9,
    moduleId: 'backup',
    code: '10 / 11',
    title: '全局备份核验与双确认',
    screenshot: 'assets/screenshots/06-backup-center.png',
    setup(store) {
      store.setPage('backup');
      store.state.ai.reviewModalOpen = false;
      store.state.backup.filter = 'all';
      store.state.backup.confirmModalId = null;
      const wc = store.state.backup.items.find((b) => b.id === 'bak-wechat');
      if (wc) {
        wc.status = 'pending';
        wc.statusBadge = '待用户验证';
      }
      store.state.reclaimedFromCGb = 0;
      store.emit();
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 6 · 备份核验 1/2】全模式备份统一按 VolumeGuid + FileId 身份绑定，原盘 .bak_ 备份绝不自动删除',
        target: '#demoBakCard_bak-wechat'
      },
      {
        t: 3.2,
        text: '启动微信核验数据正常后，点击「验证与处理备份」弹出独立双确认弹窗（默认聚焦「取消并保留备份」）',
        target: '#demoBakVerifyBtn_bak-wechat',
        click: true,
        action(store) { store.openBackupConfirmModal('bak-wechat'); }
      },
      {
        t: 6.5,
        text: '核对冻结备份路径无误，点击「确认移入 Windows 回收站」经 Shell 安全回收释放原盘空间',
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
    title: '盖章归档与空间释放成果',
    screenshot: 'assets/screenshots/06-backup-center.png',
    setup(store) {
      store.setPage('backup');
      const wc = store.state.backup.items.find((b) => b.id === 'bak-wechat');
      if (wc && wc.status !== 'recycled') {
        wc.status = 'recycled';
        wc.statusBadge = '已完成归档';
        store.state.reclaimedFromCGb = 56.8;
      }
      store.state.backup.confirmModalId = null;
      store.emit();
    },
    beats: [
      {
        t: 0.0,
        text: '【模块 6 · 备份核验 2/2】微信原盘备份盖上绿色「✓ 已处理 · 已移入回收站」印章，顶栏待核验角标实时减 1',
        target: '#demoBakCard_bak-wechat'
      },
      {
        t: 4.2,
        text: '切回「空间概览」：C: 盘已用空间由 88% 真实降至 77%（可用空间升至 116.0 GB）！你现在可以点击任意控件自由上手试用',
        target: '#demoOvDriveC',
        action(store) { store.setPage('overview'); }
      }
    ]
  }
];

export const TOTAL_DURATION = DEMO_ACTS.length * ACT_DURATION;

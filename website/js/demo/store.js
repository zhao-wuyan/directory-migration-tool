/* ==========================================================================
   ShiftSpace Interactive Demo — Unified Reactive State Store
   Drives both hands-on user interaction and module-by-module auto-playback.
   ========================================================================== */

export const INITIAL_SCAN_NODES = [
  {
    id: 'users',
    parentId: null,
    name: 'Users',
    fullPath: 'C:\\Users',
    tagHint: '',
    sizeGb: 198.0,
    ratioPct: 44.1,
    files: 318420,
    level: 'L0',
    levelText: 'L0 系统保护',
    checkable: false,
    isContainer: true,
    appTitle: 'Windows 用户配置容器根',
    summary: '承载系统用户凭据、注册表配置与桌面沙箱，禁止整目录迁移；请展开进入具体软件数据目录后再迁移。',
    advice: '展开 Users 节点，单独勾选 Android SDK、Ollama、JetBrains 等具体应用目录。',
    checks: ['命中 L0 容器根保护红线', '防止系统登录态与 UWP 权限损坏', '支持展开勾选内部子目录']
  },
  {
    id: 'android-sdk',
    parentId: 'users',
    name: 'Demo\\AppData\\Local\\Android\\Sdk',
    fullPath: 'C:\\Users\\Demo\\AppData\\Local\\Android\\Sdk',
    targetFolder: 'AndroidSdk',
    tagHint: 'Android SDK',
    sizeGb: 56.8,
    ratioPct: 28.7,
    files: 94120,
    level: 'L1',
    levelText: 'L1 推荐迁移',
    checkable: true,
    isAppDir: true,
    appTitle: 'Android SDK 与模拟器镜像',
    summary: '存放各版本 SDK Platforms、NDK 工具链与模拟器系统镜像，长期开发极易占满数十 GB 系统盘空间。',
    advice: '建议：关闭 Android Studio 与模拟器后通过符号链接迁至 D:/E: 本地 NTFS 盘，无需修改环境变量与项目配置。',
    checks: ['命中内置 L1 推荐规则（开发者 SDK 与工具链）', '无外部硬链接，无重解析点嵌套，扫描完整', '实占 56.80 GB（逻辑 56.40 GB，无膨胀）']
  },
  {
    id: 'docker',
    parentId: 'users',
    name: 'Demo\\AppData\\Local\\Docker',
    fullPath: 'C:\\Users\\Demo\\AppData\\Local\\Docker',
    tagHint: 'Docker Desktop',
    sizeGb: 42.3,
    ratioPct: 21.4,
    files: 1840,
    level: 'L2',
    levelText: 'L2 原生引导',
    checkable: false,
    isAppDir: true,
    appTitle: 'Docker Desktop / WSL2 虚拟磁盘',
    summary: '底层使用 ext4.vhdx 虚拟磁盘及 Hyper-V 挂载，直接建目录符号链接可能引起挂载异常。',
    advice: '原生引导：打开 Docker Desktop → Settings → Resources → Disk image location 修改至 D: 盘，或在垃圾清理页回收悬空镜像。',
    checks: ['命中 L2 原生引导策略（禁止直接勾选）', '内置原生迁移步骤与文档说明', '支持在「垃圾清理」页按冻结快照清理构建缓存']
  },
  {
    id: 'ollama',
    parentId: 'users',
    name: 'Demo\\.ollama\\models',
    fullPath: 'C:\\Users\\Demo\\.ollama\\models',
    targetFolder: 'OllamaModels',
    tagHint: 'Ollama 本地模型',
    sizeGb: 31.6,
    ratioPct: 16.0,
    files: 148,
    level: 'L3',
    levelText: 'L3 人工确认',
    checkable: true,
    isAppDir: true,
    appTitle: 'Ollama 本地模型权重',
    summary: '存放大模型 GGUF blobs 与 manifests，单文件动辄 4~15 GB，是系统盘爆红常见元凶。',
    advice: '非系统核心目录且无外部硬链接；经你显式确认后可安全加入无感迁移队列。',
    checks: ['未命中 L0/L2 拦截规则（普通个人数据）', '无外部硬链接与重解析点嵌套', '迁移后原路径保留透明软链，Ollama 无感读取']
  },
  {
    id: 'jetbrains',
    parentId: 'users',
    name: 'Demo\\AppData\\Local\\JetBrains',
    fullPath: 'C:\\Users\\Demo\\AppData\\Local\\JetBrains',
    tagHint: 'JetBrains 缓存',
    sizeGb: 22.4,
    ratioPct: 11.3,
    files: 68410,
    level: 'L1',
    levelText: 'L1 推荐迁移',
    checkable: true,
    isAppDir: true,
    appTitle: 'JetBrains IDE 索引与缓存',
    summary: 'IDEA / Rider / WebStorm 的代码索引、本地历史与插件缓存目录。',
    advice: '关闭 IDE 后迁至非系统盘，可完整保留索引避免首次打开长时间重建。',
    checks: ['命中内置 L1 推荐规则（JetBrains 缓存）', '无外部硬链接，支持多线程快速复制', '实占 22.40 GB · 68,410 个文件']
  },
  {
    id: 'gradle',
    parentId: 'users',
    name: 'Demo\\.gradle',
    fullPath: 'C:\\Users\\Demo\\.gradle',
    tagHint: 'Gradle 依赖缓存',
    sizeGb: 14.2,
    ratioPct: 7.2,
    files: 42910,
    level: 'L1',
    levelText: 'L1 推荐迁移',
    checkable: true,
    isAppDir: true,
    appTitle: 'Gradle 依赖与构建缓存',
    summary: '存放多版本 Gradle Wrapper 及 Maven/JCenter 依赖包，随项目增多持续膨胀。',
    advice: '通过符号链接无感迁往 D: 盘，无需修改现有项目的环境变量或 IDE 配置。',
    checks: ['命中内置 L1 推荐规则（开发包缓存）', '自动保留只读属性与内部硬链接', '迁移前自动检测 java.exe / gradle daemon 占用']
  },
  {
    id: 'steam',
    parentId: null,
    name: 'Program Files (x86)\\Steam\\steamapps',
    fullPath: 'C:\\Program Files (x86)\\Steam\\steamapps',
    tagHint: 'Steam 游戏库',
    sizeGb: 86.4,
    ratioPct: 19.3,
    files: 51290,
    level: 'MIGRATED',
    levelText: '已迁移',
    checkable: false,
    isAppDir: true,
    appTitle: 'Steam 游戏库（已通过符号链接迁移）',
    summary: '该目录已为有效目录符号链接，指向 D:\\ShiftSpaceMigrated\\steamapps，游戏读写完全无感。',
    advice: '如需迁回 C: 盘，可在「手动模式」或「备份管理」点击「还原回原盘」。',
    checks: ['ReparsePoint 符号链接校验正常', '目标路径 D:\\ShiftSpaceMigrated\\steamapps 完好', '原盘备份已在备份管理中安全回收']
  },
  {
    id: 'windows',
    parentId: null,
    name: 'Windows',
    fullPath: 'C:\\Windows',
    tagHint: '',
    sizeGb: 39.8,
    ratioPct: 8.9,
    files: 142890,
    level: 'L0',
    levelText: 'L0 系统保护',
    checkable: false,
    appTitle: 'Windows 操作系统核心目录',
    summary: '操作系统内核、驱动与 WinSxS 所在位置，严禁符号链接迁移。',
    advice: '如需释放 WinSxS 或更新缓存，请前往「垃圾清理」页通过微软官方 DISM 接口安全回收。',
    checks: ['命中 L0 系统核心硬拒绝红线', '无论手动模式还是 AI/MCP 均无法绕过', 'WinSxS 清理请改用垃圾清理页官方 DISM 通道']
  },
  {
    id: 'programdata',
    parentId: null,
    name: 'ProgramData',
    fullPath: 'C:\\ProgramData',
    tagHint: '',
    sizeGb: 27.5,
    ratioPct: 6.1,
    files: 39180,
    level: 'L0',
    levelText: 'L0 系统保护',
    checkable: false,
    appTitle: 'ProgramData 共享服务配置根',
    summary: 'Windows 系统服务、杀毒组件与权限 ACL 共享数据根目录，整目录锁定保护。',
    advice: '系统级根目录自动受 L0 保护，避免破坏 Windows Update 与安全中心权限继承。',
    checks: ['命中 L0 系统容器根硬拒绝', '保护服务 ACL 与安全策略完整']
  }
];

export const INITIAL_CLEANUP_ITEMS = [
  {
    id: 'dev-group',
    isGroup: true,
    category: 'dev',
    title: '开发者包管理器与构建缓存',
    subtitle: 'npm · NuGet · pip（默认保护本地与企业私有源）',
    tier: 2,
    tierText: '按需清理',
    disks: ['C:', 'D:'],
    sizeGb: 11.25,
    channel: '同卷隔离可恢复 · 点击展开单选',
    children: [
      {
        id: 'dev-npm',
        parentId: 'dev-group',
        category: 'dev',
        title: 'npm 包下载缓存 (_cacache)',
        subtitle: '仅清理公开 registry 缓存，自动保护本地 link 与私有源配置',
        tier: 2,
        tierText: '按需清理',
        disks: ['C:', 'D:'],
        sizeGb: 4.85,
        channel: '同卷隔离可恢复',
        safetyNote: '纯下载缓存，下次 npm install 时按需从镜像源重新拉取；默认先入同卷受保护隔离区。',
        hits: [
          { name: '_cacache\\content-v2\\sha512\\8a...', meta: '缓存文件 · 2.18 GB' },
          { name: '_cacache\\content-v2\\sha512\\3f...', meta: '缓存文件 · 1.54 GB' },
          { name: '_cacache\\index-v5\\package-meta', meta: '索引批次 · 1.13 GB' }
        ]
      },
      {
        id: 'dev-nuget',
        parentId: 'dev-group',
        category: 'dev',
        title: 'NuGet 全局包缓存 (packages)',
        subtitle: '自动跳过内网私有源包，仅纳入 NuGet.org 公开可重建包',
        tier: 2,
        tierText: '按需清理',
        disks: ['C:'],
        sizeGb: 4.1,
        channel: '同卷隔离可恢复',
        safetyNote: '自动识别 .nupkg.metadata 来源，默认保留非公开源包；移入隔离区后随时可一键恢复。',
        hits: [
          { name: 'microsoft.netcore.app.runtime...', meta: '缓存包 · 1.92 GB' },
          { name: 'microsoft.windowsdesktop.app...', meta: '缓存包 · 1.38 GB' },
          { name: 'avalonia / wpf / grpc 工具包', meta: '缓存包 · 802 MB' }
        ]
      },
      {
        id: 'dev-pip',
        parentId: 'dev-group',
        category: 'dev',
        title: 'Python pip Wheel 缓存',
        subtitle: 'AppData\\Local\\pip\\Cache 公开 wheel 压缩包',
        tier: 2,
        tierText: '按需清理',
        disks: ['C:'],
        sizeGb: 2.3,
        channel: '同卷隔离可恢复',
        safetyNote: '不会影响已安装的虚拟环境或 site-packages，仅隔离历史下载压缩包。',
        hits: [
          { name: 'torch-2.6.0-cp312-win_amd64.whl', meta: 'Wheel · 1.48 GB' },
          { name: 'onnxruntime / scipy 历史包', meta: 'Wheel · 820 MB' }
        ]
      }
    ]
  },
  {
    id: 'dev-build-artifacts',
    category: 'dev',
    title: '项目编译产物（Java / .NET / Rust / 前端等）',
    subtitle: '基于同级项目锚点识别 13 类构建目录；默认跳过活跃项目、运行时目录与桌面软件指纹。',
    tier: 2,
    tierText: '按需清理',
    disks: ['D:'],
    sizeGb: 5.42,
    channel: '整目录同卷隔离可恢复 · 左侧齿轮可配置',
    safetyNote: '扫描与执行前双重校验同级项目锚点及桌面软件/Electron/IDE 指纹，排除 npm/Bun/Cargo/JVM 运行时与近期活跃项目，整目录移入同卷隔离区随时可恢复。',
    hits: [
      { name: 'D:\\Code\\order-platform [order-api]\\target', meta: 'Maven · 2.14 GB' },
      { name: 'D:\\Code\\shiftspace\\MigrationCore\\obj & bin', meta: '.NET · 1.86 GB' },
      { name: 'D:\\Code\\web-portal\\.next', meta: 'Next.js · 1.42 GB' }
    ]
  },
  {
    id: 'sys-winsxs',
    category: 'system',
    title: '被取代的 WinSxS 组件（标准模式）',
    subtitle: '调用 Dism /StartComponentCleanup（保留近期更新卸载能力）；耗时 2~5 分钟。',
    tier: 2,
    tierText: '按需清理',
    disks: ['C:'],
    sizeGb: 6.2,
    channel: '官方 DISM 接口 · 不可恢复',
    isOfficialApi: true,
    safetyNote: '调用微软官方 DISM 组件存储清理接口，绝不直接暴力删除 C:\\Windows\\WinSxS 下的任何硬链接文件。',
    hits: [
      { name: 'Dism.exe /Online /Cleanup-Image', meta: '官方组件回收 · 6.20 GB' }
    ]
  },
  {
    id: 'sys-wu',
    category: 'system',
    title: 'Windows 更新下载缓存 (SoftwareDistribution\\Download)',
    subtitle: '仅清理已完成的更新下载暂存，绝不触碰 DataStore 更新历史库；清理前检测更新服务状态。',
    tier: 2,
    tierText: '按需清理',
    disks: ['C:'],
    sizeGb: 4.56,
    channel: '同卷隔离可恢复',
    safetyNote: '仅回收已完成安装的更新安装包暂存，完整保留更新历史数据库（DataStore）。',
    hits: [
      { name: 'Windows11.0-KB5051987-x64.cab', meta: '更新暂存 · 2.41 GB' },
      { name: 'CumulativeUpdate_Payload.psf', meta: '更新暂存 · 2.15 GB' }
    ]
  },
  {
    id: 'temp-sys',
    category: 'temp',
    title: '用户与系统临时文件（>24 小时）',
    subtitle: '%TEMP% 与 Windows\\Temp；自动跳过 24h 内新建、占用中及本工具目录。',
    tier: 1,
    tierText: '建议清理',
    disks: ['C:'],
    sizeGb: 3.42,
    channel: '同卷隔离可恢复',
    safetyNote: '100% 可重建临时文件；默认仅处理修改时间超过 24 小时的文件，无功能副作用。',
    hits: [
      { name: 'installer_pack_2026.tmp', meta: '缓存文件 · 1.14 GB' },
      { name: '历史缓存批次 #2', meta: '缓存文件 · 875.52 MB' },
      { name: '历史缓存批次 #3', meta: '缓存文件 · 700.42 MB' }
    ]
  },
  {
    id: 'temp-shader',
    category: 'temp',
    title: 'DirectX / NVIDIA / AMD 着色器缓存',
    subtitle: 'GPU 驱动与图形管线编译缓存，下次进入应用自动按需重建。',
    tier: 1,
    tierText: '建议清理',
    disks: ['C:'],
    sizeGb: 2.18,
    channel: '同卷隔离可恢复',
    safetyNote: '100% 可重建图形缓存；移入隔离区，若遇老游戏首次加载略慢可一键原位还原。',
    hits: [
      { name: 'DXCache\\shader_pipeline.bin', meta: '着色器 · 1.24 GB' },
      { name: 'NV_Cache\\vk_cache_04.toc', meta: '着色器 · 940 MB' }
    ]
  },
  {
    id: 'temp-browser',
    category: 'temp',
    title: 'Edge / Chrome 浏览器网络缓存',
    subtitle: '仅清理 Cache_Data 与 Code Cache，绝不触碰 Cookie、书签、密码与登录态。',
    tier: 1,
    tierText: '建议清理',
    disks: ['C:'],
    sizeGb: 1.86,
    channel: '同卷隔离可恢复',
    safetyNote: '严格限定在浏览器 Cache_Data 子目录，所有账号登录态与扩展数据零触碰。',
    hits: [
      { name: 'Edge\\Default\\Cache\\Cache_Data', meta: '网页缓存 · 1.05 GB' },
      { name: 'Chrome\\Default\\Code Cache', meta: '脚本缓存 · 810 MB' }
    ]
  },
  {
    id: 'caution-winold',
    category: 'caution',
    title: '旧版 Windows 升级备份（Windows.old）',
    subtitle: '清理后将无法通过系统设置回滚至上一 Windows 大版本，请确认当前系统稳定。',
    tier: 3,
    tierText: '谨慎清理',
    disks: ['C:'],
    sizeGb: 9.0,
    channel: '谨慎双确认 · 不可恢复',
    isOfficialApi: true,
    safetyNote: '高影响回收项：默认折叠隐藏，仅在你确认无需回退旧版本 Windows 时再勾选清理。',
    hits: [
      { name: 'C:\\Windows.old（24H2 升级快照）', meta: '系统备份 · 9.00 GB' }
    ]
  }
];

export const INITIAL_QUARANTINE = [
  {
    id: 'q-init-1',
    title: '浏览器历史网络缓存与安装包暂存',
    sourceSummary: 'C:\\Users\\Demo\\AppData\\Local\\Temp\\... → 短 ID #Q-20261129-01',
    volume: 'C: 卷',
    time: '今天 08:40',
    sizeGb: 4.26,
    isFromAi: false,
    checked: false
  }
];

export const INITIAL_AI_PROPOSALS = [
  {
    id: 'prop-docker-old',
    kind: 'residual',
    badge: 'AI 疑似残留',
    badgeTone: 'amber',
    title: 'DockerDesktopWSL / disk',
    path: 'D:\\DockerData\\DockerDesktopWSL\\disk',
    sizeGb: 59.85,
    reason: '单个 .vhdx 64.27 GB，最后修改 2025-03-12（约 20 个月未动）；同级新目录一周内仍在写，推断为合并数据盘遗留旧盘。',
    risk: '先用 wsl --list -v 与 Docker Desktop 确认未再挂载；若旧容器仍要用，先 docker export 备份。',
    actionLabel: '核实目录 · 目录树定位',
    addable: true
  },
  {
    id: 'prop-android-mig',
    kind: 'migrate',
    badge: 'L1 推荐迁移',
    badgeTone: 'green',
    title: 'Android SDK 与模拟器镜像',
    path: 'C:\\Users\\<USER>\\AppData\\Local\\Android\\Sdk',
    sizeGb: 56.8,
    reason: '命中内置 L1 推荐迁移规则，零外部硬链接；无感迁至 D:\\ShiftSpaceMigrated 可直接释放 C 盘 56.8 GB 且无需改环境变量。',
    risk: '迁移前请退出 Android Studio 与 ADB/模拟器进程；原盘保留 .bak_ 备份，核验正常后再双确认回收。',
    actionLabel: '加入待迁移清单',
    addable: true,
    scanNodeId: 'android-sdk'
  },
  {
    id: 'prop-feishu-cache',
    kind: 'residual',
    badge: 'AI 疑似残留',
    badgeTone: 'amber',
    title: 'LarkShell / aha（历史离线副本）',
    path: 'C:\\Users\\<USER>\\AppData\\Roaming\\LarkShell\\aha',
    sizeGb: 14.11,
    reason: '62,950 个文件，其中 8.45 GB 超过 90 天未动；内置规则未覆盖此路径，仅允许同卷隔离以便随时撤回。',
    risk: '含收到的图片/文件离线副本，隔离后如需查看历史大图需重新下载。',
    actionLabel: '核实目录 · 仅限同卷隔离',
    addable: true
  },
  {
    id: 'prop-npm-cache',
    kind: 'cleanup',
    badge: '清理 · 2档按需',
    badgeTone: 'blue',
    title: 'npm 包下载缓存 (_cacache)',
    path: 'dev-npm-cache',
    sizeGb: 4.85,
    reason: '命中开发者公开包缓存规则，自动保护企业私有源依赖；移入同卷隔离区可一键恢复。',
    risk: 'AI 推测结论，请确认无离线内网依赖后再决定是否隔离。',
    actionLabel: '清理页定位',
    addable: true,
    cleanupId: 'dev-npm'
  },
  {
    id: 'prop-wsl-ubuntu',
    kind: 'residual',
    badge: '原生指引 · 不可直删',
    badgeTone: 'red',
    title: 'WSL / Ubuntu（独立发行版）',
    path: 'D:\\WSL\\Ubuntu',
    sizeGb: 45.68,
    reason: '这是整套 Linux 环境而非缓存，不可直接勾选删除；如需释放请使用 wsl --unregister Ubuntu。',
    risk: '物理拦截：属于受保护虚拟环境，请通过官方 WSL 命令备份或注销。',
    actionLabel: '仅提示 · 禁止勾选',
    addable: false
  }
];

export const INITIAL_BACKUPS = [
  {
    id: 'bak-android',
    title: 'Android SDK 与模拟器镜像',
    status: 'pending', // pending | verified | recycled
    statusBadge: '待用户验证',
    sourceTag: '磁盘扫描迁移',
    verifyLevel: '完整内容 SHA-256 核对',
    sizeGb: 56.8,
    time: '10 分钟前',
    sourceLink: 'C:\\Users\\Demo\\AppData\\Local\\Android\\Sdk',
    targetPath: 'D:\\ShiftSpaceMigrated\\AndroidSdk',
    backupPath: 'C:\\Users\\Demo\\AppData\\Local\\Android\\Sdk.bak_20261129_2210',
    reclaimFromC: true
  },
  {
    id: 'bak-ollama',
    title: 'Ollama 本地模型权重',
    status: 'verified',
    statusBadge: '用户已验证',
    sourceTag: '手动模式迁移',
    verifyLevel: '完整内容 SHA-256 核对',
    sizeGb: 31.6,
    time: '昨天 19:20',
    sourceLink: 'C:\\Users\\Demo\\.ollama\\models',
    targetPath: 'D:\\ShiftSpaceMigrated\\OllamaModels',
    backupPath: 'C:\\Users\\Demo\\.ollama\\models.bak_20261128_1920',
    reclaimFromC: true
  },
  {
    id: 'bak-steam',
    title: 'Steam 游戏库（steamapps）',
    status: 'recycled',
    statusBadge: '已完成归档',
    sourceTag: '磁盘扫描迁移',
    verifyLevel: '基础项核对',
    sizeGb: 86.4,
    time: '2 天前',
    sourceLink: 'C:\\Program Files (x86)\\Steam\\steamapps',
    targetPath: 'D:\\ShiftSpaceMigrated\\steamapps',
    backupPath: 'C:\\Program Files (x86)\\Steam\\steamapps.bak_20261127_1415',
    reclaimFromC: false
  }
];

export const MANUAL_PRESETS = {
  migrate: {
    key: 'migrate',
    label: '普通 NTFS 目录（迁移模式）',
    modeText: '迁移模式',
    modeTone: 'blue',
    sourcePath: 'C:\\Users\\Demo\\AppData\\Local\\JetBrains',
    targetPath: 'D:\\ShiftSpaceMigrated\\JetBrains',
    targetReadOnly: false,
    canRepair: false,
    btnText: '开始扫描',
    infoTitle: '蓝色迁移模式（自定义目录无感搬家）',
    infoDesc: '将源目录按指定线程数镜像复制到目标盘，核对一致后改名保留 .bak_ 备份并在原路径创建透明目录符号链接。',
    tips: ['支持自定义 Robocopy 并发线程数（默认 8）与大文件阈值', '可选开启完整 SHA-256 逐字节校验，异常自动回滚']
  },
  restore: {
    key: 'restore',
    label: '已迁移符号链接（橙色还原）',
    modeText: '还原模式',
    modeTone: 'amber',
    sourcePath: 'C:\\Users\\Demo\\AppData\\Local\\Android\\Sdk',
    targetPath: 'D:\\ShiftSpaceMigrated\\AndroidSdk',
    targetReadOnly: true,
    canRepair: false,
    btnText: '开始验证',
    infoTitle: '橙色还原模式（独立安全事务 · 无损搬回原盘）',
    infoDesc: '检测到源路径为有效目录符号链接！程序已自动锁定目标指向，将数据反向复制回原盘并保留目标端还原备份。',
    tips: ['搬过去也能完整搬回来，原目标目录改名留存为还原副本直至核验', '同样受 L0–L3 安全准入与 ACL 权限保留保护']
  },
  repair: {
    key: 'repair',
    label: '软链丢失但目标完好（绿色修复）',
    modeText: '可修复断链',
    modeTone: 'green',
    sourcePath: 'C:\\Users\\Demo\\.ollama\\models',
    targetPath: 'D:\\ShiftSpaceMigrated\\OllamaModels',
    targetReadOnly: false,
    canRepair: true,
    btnText: '开始扫描',
    repairHint: '检测到原路径符号链接已丢失，但目标目录 D:\\ShiftSpaceMigrated\\OllamaModels 数据完好！无需重复复制 31.6 GB 数据，可直接点击「修复链接」原地重建。',
    infoTitle: '绿色断链修复模式',
    infoDesc: '不重复拷贝任何文件，直接原地验证权限并重建目录符号链接。',
    tips: ['毫秒级原地恢复软件访问，零磁盘写入损耗']
  }
};

function createInitialState() {
  return {
    activePage: 'overview', // overview | scan | cleanup | manual | ai | backup
    reclaimedFromCGb: 0,
    toast: null, // { text, tone }

    // 1. Disk Scan (3 real stages: tree -> queue -> exec)
    scan: {
      subView: 'tree', // tree | queue | exec
      drive: 'C:',
      viewMode: 'tree', // tree | apps
      showFiles: false,
      search: '',
      expandedIds: ['users'],
      selectedId: 'android-sdk',
      checkedIds: ['android-sdk', 'ollama'],
      unifiedTargetRoot: 'D:\\ShiftSpaceMigrated',
      verifyLevel: 'fast', // fast | sha256
      preflightChecked: true,
      execProgress: 0, // 0..100
      execActiveIndex: 0, // 0 or 1
      execFinished: false,
      execCancelled: false,
      showDetailedLogs: false,
      mcpStagedCount: 0
    },

    // 2. Cleanup (2 real subviews: rules | quarantine)
    cleanup: {
      subView: 'rules', // rules | quarantine
      category: 'all', // all | temp | system | dev | caution
      diskFilter: 'all', // all | C: | D:
      showCaution: false,
      devGroupExpanded: false,
      selectedItemId: 'temp-sys',
      checkedIds: ['temp-sys', 'temp-shader', 'temp-browser'],
      cleanedIds: [],
      executing: false,
      execProgress: 0,
      quarantine: INITIAL_QUARANTINE.map((q) => ({ ...q })),
      aiResidualCount: 3,
      buildSettingsOpen: false,
      buildSettings: {
        smartDiscovery: false,
        scanNonNtfs: false,
        activeDays: 7,
        customDirs: ['D:\\Code'],
        excludeDirs: ['D:\\Code\\active-prod']
      }
    },

    // 3. Manual Mode (4 real steps)
    manual: {
      step: 1, // 1..4
      preset: 'migrate', // migrate | restore | repair
      threads: 8,
      thresholdMb: 100,
      useHash: false,
      execProgress: 0,
      repairedDone: false
    },

    // 4. AI Assistant & External MCP
    ai: {
      leftTab: 'context', // context | model | mcp
      chatSession: 'general', // general | scan | cleanup
      effort: 'high', // low | medium | high
      inputText: '',
      customReplyCount: 0,
      extraMessages: [], // { role: 'user'|'ai', text, tools? }
      reviewModalOpen: false,
      reviewFilter: 'all', // all | residual | migrate | cleanup
      reviewSearch: '',
      reviewOnlyAddable: false,
      reviewCheckedIds: [],
      reviewAppliedCount: 0,
      mcpCopied: false
    },

    // 5. Global Backup Management
    backup: {
      filter: 'all', // all | pending | verified | recycled
      items: INITIAL_BACKUPS.map((b) => ({ ...b })),
      confirmModalId: null,
      confirmMode: 'recycle', // recycle | permanent
      permanentAck: false
    }
  };
}

export class DemoStore {
  constructor() {
    this.state = createInitialState();
    this.listeners = new Set();
    this._toastTimer = null;
  }

  getState() {
    return this.state;
  }

  subscribe(fn) {
    this.listeners.add(fn);
    return () => this.listeners.delete(fn);
  }

  emit() {
    this.listeners.forEach((fn) => fn(this.state));
  }

  reset() {
    this.state = createInitialState();
    this.emit();
  }

  showToast(text, tone = 'info') {
    this.state.toast = { text, tone };
    this.emit();
    if (this._toastTimer) clearTimeout(this._toastTimer);
    this._toastTimer = setTimeout(() => {
      this.state.toast = null;
      this.emit();
    }, 2800);
  }

  setPage(page) {
    this.state.activePage = page;
    this.emit();
  }

  // Computed helpers
  getDriveStats() {
    const cTotal = 512.0;
    const baseUsed = 452.8;
    const cUsed = Math.max(240, Number((baseUsed - this.state.reclaimedFromCGb).toFixed(1)));
    const cFree = Number((cTotal - cUsed).toFixed(1));
    const cPct = Math.round((cUsed / cTotal) * 100);
    return {
      c: { label: '系统盘 (C:)', used: cUsed, free: cFree, total: cTotal, pct: cPct, hot: cPct >= 80 },
      d: { label: '数据盘 (D:)', used: 370.6, free: 653.4, total: 1024.0, pct: 36, hot: false },
      e: { label: '工作盘 (E:)', used: 220.2, free: 803.8, total: 1024.0, pct: 22, hot: false }
    };
  }

  getUnverifiedBackupCount() {
    return this.state.backup.items.filter((b) => b.status === 'pending' || b.status === 'verified').length;
  }

  getFlatCleanupItems() {
    const out = [];
    for (const item of INITIAL_CLEANUP_ITEMS) {
      if (item.isGroup) {
        out.push(...item.children);
      } else {
        out.push(item);
      }
    }
    return out;
  }

  getSelectedCleanupSize() {
    const cleaned = new Set(this.state.cleanup.cleanedIds);
    const checked = new Set(this.state.cleanup.checkedIds);
    return this.getFlatCleanupItems()
      .filter((it) => checked.has(it.id) && !cleaned.has(it.id))
      .reduce((sum, it) => sum + it.sizeGb, 0);
  }

  // --- Disk Scan actions ---
  setScanSubView(subView) {
    this.state.scan.subView = subView;
    this.emit();
  }

  toggleScanExpand(id) {
    const idx = this.state.scan.expandedIds.indexOf(id);
    if (idx >= 0) this.state.scan.expandedIds.splice(idx, 1);
    else this.state.scan.expandedIds.push(id);
    this.emit();
  }

  selectScanNode(id) {
    this.state.scan.selectedId = id;
    this.emit();
  }

  toggleScanCheck(id) {
    const node = INITIAL_SCAN_NODES.find((n) => n.id === id);
    if (!node || !node.checkable) {
      if (node?.level === 'L0') this.showToast('L0 系统保护目录硬性拒绝迁移，无法勾选', 'danger');
      else if (node?.level === 'L2') this.showToast('Docker 为 L2 原生引导项，请按右侧步骤使用官方设置迁移', 'info');
      return;
    }
    const idx = this.state.scan.checkedIds.indexOf(id);
    if (idx >= 0) this.state.scan.checkedIds.splice(idx, 1);
    else this.state.scan.checkedIds.push(id);
    this.state.scan.selectedId = id;
    this.emit();
  }

  setScanViewMode(mode) {
    this.state.scan.viewMode = mode;
    this.emit();
  }

  setScanSearch(q) {
    this.state.scan.search = q;
    this.emit();
  }

  setScanVerifyLevel(level) {
    this.state.scan.verifyLevel = level;
    this.emit();
  }

  removeScanQueueItem(id) {
    this.state.scan.checkedIds = this.state.scan.checkedIds.filter((x) => x !== id);
    if (this.state.scan.checkedIds.length === 0) {
      this.state.scan.subView = 'tree';
    }
    this.emit();
  }

  startBatchExecution() {
    if (this.state.scan.checkedIds.length === 0) {
      this.showToast('请先在目录树勾选至少 1 个待迁移目录', 'amber');
      return;
    }
    this.state.scan.subView = 'exec';
    this.state.scan.execProgress = 12;
    this.state.scan.execActiveIndex = 0;
    this.state.scan.execFinished = false;
    this.state.scan.execCancelled = false;
    this.emit();
  }

  setBatchProgress(pct, activeIndex = 0, finished = false) {
    this.state.scan.execProgress = pct;
    this.state.scan.execActiveIndex = activeIndex;
    this.state.scan.execFinished = finished;
    this.emit();
  }

  toggleBatchDetailedLogs() {
    this.state.scan.showDetailedLogs = !this.state.scan.showDetailedLogs;
    this.emit();
  }

  // --- Cleanup & Quarantine actions ---
  setCleanupSubView(subView) {
    this.state.cleanup.subView = subView;
    this.emit();
  }

  setCleanupCategory(cat) {
    this.state.cleanup.category = cat;
    if (cat === 'caution') this.state.cleanup.showCaution = true;
    this.emit();
  }

  setCleanupDiskFilter(disk) {
    this.state.cleanup.diskFilter = disk;
    this.emit();
  }

  toggleShowCaution() {
    this.state.cleanup.showCaution = !this.state.cleanup.showCaution;
    this.emit();
  }

  toggleDevGroupExpand() {
    this.state.cleanup.devGroupExpanded = !this.state.cleanup.devGroupExpanded;
    this.emit();
  }

  selectCleanupItem(id) {
    this.state.cleanup.selectedItemId = id;
    this.emit();
  }

  toggleCleanupCheck(id) {
    if (this.state.cleanup.cleanedIds.includes(id)) return;
    if (id === 'dev-group') {
      const group = INITIAL_CLEANUP_ITEMS.find((x) => x.id === 'dev-group');
      const childIds = group.children.map((c) => c.id).filter((cid) => !this.state.cleanup.cleanedIds.includes(cid));
      const allChecked = childIds.every((cid) => this.state.cleanup.checkedIds.includes(cid));
      if (allChecked) {
        this.state.cleanup.checkedIds = this.state.cleanup.checkedIds.filter((x) => !childIds.includes(x));
      } else {
        childIds.forEach((cid) => {
          if (!this.state.cleanup.checkedIds.includes(cid)) this.state.cleanup.checkedIds.push(cid);
        });
      }
      this.emit();
      return;
    }
    const idx = this.state.cleanup.checkedIds.indexOf(id);
    if (idx >= 0) this.state.cleanup.checkedIds.splice(idx, 1);
    else this.state.cleanup.checkedIds.push(id);
    this.state.cleanup.selectedItemId = id;
    this.emit();
  }

  selectRecommendedCleanupOnly() {
    const cleaned = new Set(this.state.cleanup.cleanedIds);
    this.state.cleanup.checkedIds = this.getFlatCleanupItems()
      .filter((it) => it.tier === 1 && !cleaned.has(it.id))
      .map((it) => it.id);
    this.emit();
  }

  executeCleanupNow() {
    const cleanedSet = new Set(this.state.cleanup.cleanedIds);
    const toClean = this.getFlatCleanupItems().filter(
      (it) => this.state.cleanup.checkedIds.includes(it.id) && !cleanedSet.has(it.id)
    );
    if (toClean.length === 0) {
      this.showToast('当前没有待执行的勾选项', 'amber');
      return;
    }
    const totalGb = Number(toClean.reduce((s, x) => s + x.sizeGb, 0).toFixed(2));
    const titles = toClean.slice(0, 2).map((x) => x.title.split('（')[0]).join(' + ');
    const batchId = `q-batch-${Date.now()}`;

    toClean.forEach((it) => {
      if (!this.state.cleanup.cleanedIds.includes(it.id)) {
        this.state.cleanup.cleanedIds.push(it.id);
      }
    });
    this.state.cleanup.checkedIds = [];
    this.state.cleanup.quarantine.unshift({
      id: batchId,
      title: `${titles}${toClean.length > 2 ? ` 等 ${toClean.length} 项` : ''}`,
      sourceSummary: `同卷受保护隔离区 → 短 ID #Q-${String(Date.now()).slice(-4)}（防 MAX_PATH 超长路径）`,
      volume: 'C: 卷',
      time: '刚刚',
      sizeGb: totalGb,
      itemIds: toClean.map((x) => x.id),
      isFromAi: false,
      checked: false
    });
    this.showToast(`已安全移入同卷隔离区（${totalGb.toFixed(2)} GB），随时可在隔离区原位恢复`, 'success');
    this.emit();
  }

  restoreQuarantineBatch(batchId) {
    const idx = this.state.cleanup.quarantine.findIndex((q) => q.id === batchId);
    if (idx < 0) return;
    const batch = this.state.cleanup.quarantine[idx];
    this.state.cleanup.quarantine.splice(idx, 1);
    if (Array.isArray(batch.itemIds)) {
      this.state.cleanup.cleanedIds = this.state.cleanup.cleanedIds.filter((id) => !batch.itemIds.includes(id));
      batch.itemIds.forEach((id) => {
        if (!this.state.cleanup.checkedIds.includes(id)) this.state.cleanup.checkedIds.push(id);
      });
    }
    this.showToast(`已将「${batch.title}」一键原位恢复至原路径`, 'success');
    this.emit();
  }

  deleteQuarantineBatch(batchId) {
    const idx = this.state.cleanup.quarantine.findIndex((q) => q.id === batchId);
    if (idx < 0) return;
    const batch = this.state.cleanup.quarantine[idx];
    this.state.cleanup.quarantine.splice(idx, 1);
    if (batch.volume.startsWith('C:')) {
      this.state.reclaimedFromCGb = Number((this.state.reclaimedFromCGb + batch.sizeGb).toFixed(2));
    }
    this.showToast(`已永久清除隔离批次（+${batch.sizeGb.toFixed(2)} GB 物理空间已释放）`, 'success');
    this.emit();
  }

  toggleQuarantineCheck(batchId) {
    const b = this.state.cleanup.quarantine.find((q) => q.id === batchId);
    if (!b) return;
    b.checked = !b.checked;
    this.emit();
  }

  openBuildSettingsModal(open = true) {
    this.state.cleanup.buildSettingsOpen = open;
    this.emit();
  }

  toggleBuildSetting(key) {
    if (key !== 'smartDiscovery' && key !== 'scanNonNtfs') return;
    this.state.cleanup.buildSettings[key] = !this.state.cleanup.buildSettings[key];
    this.emit();
  }

  setBuildActiveDays(days) {
    const n = Number(days);
    if (![3, 7, 14].includes(n)) return;
    this.state.cleanup.buildSettings.activeDays = n;
    this.emit();
  }

  saveBuildSettings() {
    this.state.cleanup.buildSettingsOpen = false;
    this.state.cleanup.selectedItemId = 'dev-build-artifacts';
    this.showToast('已保存编译产物扫描配置，并局部刷新项目构建产物与 AI 诊断快照', 'success');
    this.emit();
  }

  // --- Manual Mode actions ---
  setManualPreset(presetKey) {
    if (!MANUAL_PRESETS[presetKey]) return;
    this.state.manual.preset = presetKey;
    this.state.manual.step = 1;
    this.state.manual.execProgress = 0;
    this.state.manual.repairedDone = false;
    this.emit();
  }

  setManualStep(step) {
    this.state.manual.step = Math.max(1, Math.min(4, step));
    if (step === 3) this.state.manual.execProgress = 64;
    if (step === 4) this.state.manual.execProgress = 100;
    this.emit();
  }

  toggleManualHash() {
    this.state.manual.useHash = !this.state.manual.useHash;
    this.emit();
  }

  triggerManualRepair() {
    this.state.manual.repairedDone = true;
    this.state.manual.step = 4;
    this.state.manual.execProgress = 100;
    this.showToast('已原地重建符号链接，未重复拷贝任何数据', 'success');
    this.emit();
  }

  // --- AI & MCP actions ---
  setAiLeftTab(tab) {
    this.state.ai.leftTab = tab;
    this.emit();
  }

  setAiSession(session) {
    this.state.ai.chatSession = session;
    this.emit();
  }

  cycleAiEffort() {
    const order = ['low', 'medium', 'high'];
    const next = order[(order.indexOf(this.state.ai.effort) + 1) % order.length];
    this.state.ai.effort = next;
    this.emit();
  }

  sendAiQuickPrompt(promptText) {
    const text = (promptText || this.state.ai.inputText || '').trim();
    if (!text) return;
    this.state.ai.inputText = '';
    const replyMap = {
      '全盘腾空间': '已联合 C: 盘扫描与清理快照：建议优先执行 1 档隔离清理（7.46 GB），再将 Android SDK 与 Ollama Models 无感迁至 D: 盘，合计安全腾出 95+ GB。',
      '迁移 vs 清理': '判定原则：临时缓存与包下载缓存走「同卷隔离清理」；SDK 工具链、模型权重、IDE 索引与游戏库等大体积数据走「符号链接无感迁移」。',
      '本机环境体检': '环境健康：管理员权限已就绪，D:/E: 均为本地固定 NTFS 卷（剩余 1.48 TB），当前有 2 项原盘备份待使用后核验释放。'
    };
    const answer = replyMap[text] || `已针对「${text}」完成只读元数据检索（未读取任何文件内容），共匹配 4 条建议，可点击下方「统一查看与添加」逐条人工核实。`;
    this.state.ai.extraMessages.push(
      { role: 'user', text },
      { role: 'ai', text: answer, tools: '已调用 2 次只读工具 · 耗时 1.9 s' }
    );
    this.emit();
  }

  openAiReviewModal(open = true) {
    this.state.ai.reviewModalOpen = open;
    if (open) {
      this.state.ai.reviewFilter = 'all';
      this.state.ai.reviewSearch = '';
    }
    this.emit();
  }

  setReviewFilter(f) {
    this.state.ai.reviewFilter = f;
    this.emit();
  }

  setReviewSearch(q) {
    this.state.ai.reviewSearch = q;
    this.emit();
  }

  toggleReviewOnlyAddable() {
    this.state.ai.reviewOnlyAddable = !this.state.ai.reviewOnlyAddable;
    this.emit();
  }

  toggleReviewProposal(id) {
    const item = INITIAL_AI_PROPOSALS.find((p) => p.id === id);
    if (!item || !item.addable) {
      this.showToast('该项为受保护环境或原生引导项，禁止直接勾选', 'danger');
      return;
    }
    const idx = this.state.ai.reviewCheckedIds.indexOf(id);
    if (idx >= 0) this.state.ai.reviewCheckedIds.splice(idx, 1);
    else this.state.ai.reviewCheckedIds.push(id);
    this.emit();
  }

  selectAllAddableProposals() {
    const addableIds = INITIAL_AI_PROPOSALS.filter((p) => p.addable).map((p) => p.id);
    const allSelected = addableIds.every((id) => this.state.ai.reviewCheckedIds.includes(id));
    this.state.ai.reviewCheckedIds = allSelected ? [] : addableIds;
    this.emit();
  }

  confirmAiProposals() {
    const picked = INITIAL_AI_PROPOSALS.filter((p) => this.state.ai.reviewCheckedIds.includes(p.id));
    if (picked.length === 0) return;
    picked.forEach((p) => {
      if (p.scanNodeId && !this.state.scan.checkedIds.includes(p.scanNodeId)) {
        this.state.scan.checkedIds.push(p.scanNodeId);
        this.state.scan.mcpStagedCount += 1;
      }
      if (p.cleanupId && !this.state.cleanup.checkedIds.includes(p.cleanupId)) {
        this.state.cleanup.checkedIds.push(p.cleanupId);
      }
    });
    this.state.ai.reviewAppliedCount += picked.length;
    this.state.ai.reviewCheckedIds = [];
    this.state.ai.reviewModalOpen = false;
    this.showToast(`已将 ${picked.length} 项人工核实建议加入待办清单（绝不自动执行删除或迁移）`, 'success');
    this.emit();
  }

  // --- Backup Management actions ---
  setBackupFilter(filter) {
    this.state.backup.filter = filter;
    this.emit();
  }

  openBackupConfirmModal(id) {
    const item = this.state.backup.items.find((b) => b.id === id);
    if (!item || item.status === 'recycled') return;
    this.state.backup.confirmModalId = id;
    this.state.backup.confirmMode = 'recycle';
    this.state.backup.permanentAck = false;
    this.emit();
  }

  closeBackupConfirmModal() {
    this.state.backup.confirmModalId = null;
    this.emit();
  }

  setBackupConfirmMode(mode) {
    this.state.backup.confirmMode = mode;
    this.state.backup.permanentAck = false;
    this.emit();
  }

  toggleBackupPermanentAck() {
    this.state.backup.permanentAck = !this.state.backup.permanentAck;
    this.emit();
  }

  confirmBackupRelease() {
    const id = this.state.backup.confirmModalId;
    const item = this.state.backup.items.find((b) => b.id === id);
    if (!item) return;
    if (this.state.backup.confirmMode === 'permanent' && !this.state.backup.permanentAck) {
      this.showToast('请先勾选永久删除高危确认复选框', 'amber');
      return;
    }
    item.status = 'recycled';
    item.statusBadge = '已完成归档';
    if (item.reclaimFromC) {
      this.state.reclaimedFromCGb = Number((this.state.reclaimedFromCGb + item.sizeGb).toFixed(1));
    }
    this.state.backup.confirmModalId = null;
    this.showToast(`已将「${item.title}」原盘备份安全移入 Windows 回收站（释放 ${item.sizeGb.toFixed(1)} GB）`, 'success');
    this.emit();
  }
}

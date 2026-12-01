/* ==========================================================================
   ShiftSpace Official Website — Interactive Controls & Widgets
   ========================================================================== */

import { initEffortEnergySlider } from './demo/effortSlider.js';

// 1. 3-Tier Cleanup Explorer Data
const TIER_DATA = {
  t1: {
    title: '1 档 · 建议清理（100% 可重建缓存）',
    badgeClass: 'green',
    badgeText: '优先同卷隔离可恢复',
    desc: '完全可安全重建的系统临时与着色器缓存；自动跳过 24 小时内新建文件、运行占用文件及本工具自身目录。',
    items: [
      { name: 'Windows & 用户临时目录（>24h）', sub: '%TEMP% / Windows\\Temp', tag: '同卷隔离可撤回', cls: 'green' },
      { name: 'DirectX / NVIDIA / AMD 着色器缓存', sub: '下次启动游戏或应用自动重建', tag: '同卷隔离可撤回', cls: 'green' },
      { name: '常见浏览器网络缓存', sub: '绝不触碰 Cookie、密码与登录态', tag: '同卷隔离可撤回', cls: 'green' }
    ]
  },
  t2: {
    title: '2 档 · 按需清理（开发缓存与系统组件）',
    badgeClass: 'blue',
    badgeText: '私有依赖默认保护',
    desc: '面向开发者与大体积系统组件：包缓存默认跳过本地安装与企业私有源，系统更新组件严格通过官方接口清理。',
    items: [
      { name: '被取代的 WinSxS 组件（标准模式）', sub: '调用 Dism /StartComponentCleanup 并显示实时进度', tag: '官方 DISM 接口', cls: 'blue' },
      { name: 'Maven / npm / NuGet / pip 包缓存', sub: '自动识别并默认保留私有仓库与本地安装依赖', tag: '私有依赖护航', cls: 'green' },
      { name: 'Windows 更新下载暂存（Download）', sub: '绝不触碰 DataStore 更新历史数据库', tag: '官方安全通道', cls: 'blue' }
    ]
  },
  t3: {
    title: '3 档 · 谨慎清理（默认折叠 + 三层风险提示）',
    badgeClass: 'amber',
    badgeText: '长按 / 短语分级确认',
    desc: '可能影响回退能力或需重新下载大文件的深度回收项：默认折叠隐藏，展示行内、悬浮与右侧三层风险说明。',
    items: [
      { name: '旧版 Windows 升级备份（Windows.old）', sub: '清理后将无法回滚上一 Windows 大版本', tag: '谨慎双确认', cls: 'amber' },
      { name: 'AI 疑似残留目录（规则库外）', sub: '经人工审阅导入后仅允许移入同卷隔离区', tag: '仅限同卷隔离', cls: 'amber' }
    ]
  },
  build: {
    title: 'v2.1.1 新增 · 多语言项目编译产物安全清理',
    badgeClass: 'blue',
    badgeText: '同级锚点 + 双重指纹拦截',
    desc: '基于同级项目锚点精准识别 13 类语言构建产物；支持自定义代码目录与排除目录，活跃项目默认受保护，全流程整目录同卷隔离可一键恢复。',
    items: [
      { name: '13 类构建产物（Maven / Gradle / .NET / Rust / 前端等）', sub: '支持 3 层嵌套工作区、多模块 Maven 展示名与逐项目明细勾选', tag: '整目录同卷隔离', cls: 'green' },
      { name: '活跃项目与父级 Git 活跃度保护', sub: '默认跳过近期修改项目；项目锚点智能发现与非 NTFS 卷默认关闭', tag: '按需精准扫描', cls: 'blue' },
      { name: '工具运行时与桌面软件指纹双重拦截', sub: '动态排除 npm/Bun/Cargo/JVM 路径，拦截 Electron 与 JetBrains IDE', tag: '扫描+执行双核验', cls: 'amber' }
    ]
  },
  docker: {
    title: 'Docker 独立资源清理',
    badgeClass: 'blue',
    badgeText: '冻结快照精准删除',
    desc: '按冻结快照逐项删除目标 Docker 资源，严格保留运行中或被引用的容器、镜像与数据卷，并补充 VHDX 空间占用诊断。',
    items: [
      { name: '悬空镜像与未使用镜像', sub: '精准区分悬空镜像与按摘要引用的镜像', tag: '保护运行中镜像', cls: 'blue' },
      { name: 'Docker Buildx 构建缓存', sub: '一键回收长期累积的层缓存空间', tag: '按冻结快照执行', cls: 'green' },
      { name: '已停止容器与未挂载数据卷', sub: '未挂载卷附高风险确认，防止误删数据库卷', tag: '高风险显式确认', cls: 'amber' }
    ]
  }
};

// 2. L0-L3 Path Admission Simulator Data
const SIM_DATA = {
  'l0-win': {
    level: 'L0',
    badgeClass: 'l0',
    badgeText: 'L0 硬拒绝',
    action: '绝对拦截 · 无法绕过',
    reason: '命中 Windows 系统核心目录红线。无论磁盘扫描、手动模式还是 AI/MCP 建议，内核均硬性拒绝迁移与清理，确保系统引导与核心服务绝对安全。'
  },
  'l1-android': {
    level: 'L1',
    badgeClass: 'l1',
    badgeText: 'L1 推荐迁移',
    action: '直接放行 · 支持批量无感迁移',
    reason: '命中内置已验证的开发者 SDK 迁移规则。迁移前自动检查 IDE 与模拟器进程占用及内部硬链接闭环，目标盘完整保留 ACL，原目录改名留作备份直至你启动验证构建正常。'
  },
  'l2-docker': {
    level: 'L2',
    badgeClass: 'l2',
    badgeText: 'L2 原生引导',
    action: '禁止直接勾选 · 弹出官方迁移指引',
    reason: 'Docker Desktop / WSL2 底层使用虚拟磁盘（VHDX）及 Hyper-V 挂载，直接建符号链接存在运行风险。界面自动锁定勾选，并提供原生数据目录迁移步骤与 v2.1.0 Docker 资源清理入口。'
  },
  'l3-ollama': {
    level: 'L3',
    badgeClass: 'l3',
    badgeText: 'L3 人工确认',
    action: '需显式勾选风险确认后放行',
    reason: '不属于 L0 系统红线的个人/工具大模型权重目录（无外部硬链接）。经你核实并勾选确认后，可与其他 L1 目录一起进入串行无感迁移队列。'
  },
  'l0-root': {
    level: 'L0',
    badgeClass: 'l0',
    badgeText: 'L0 硬拒绝',
    action: '容器根绝对拦截',
    reason: 'Users / AppData 容器根承载大量系统凭据、注册表配置与 UWP 应用沙箱，禁止整目录迁移；请展开进入具体软件子目录后再安全迁移。'
  }
};

// 3. External MCP Client Config Snippets (Fixed public ProgramData path without username)
const MCP_CONFIGS = {
  claude: {
    filename: 'claude_desktop_config.json',
    code: `{
  "mcpServers": {
    "shiftspace": {
      "command": "C:\\\\ProgramData\\\\ShiftSpace\\\\ShiftSpace.McpBridge.exe",
      "args": []
    }
  }
}`
  },
  cursor: {
    filename: '.cursor/mcp.json',
    code: `{
  "mcpServers": {
    "shiftspace": {
      "command": "C:\\\\ProgramData\\\\ShiftSpace\\\\ShiftSpace.McpBridge.exe",
      "args": []
    }
  }
}`
  },
  codex: {
    filename: 'mcp_config.json (Codex / Antigravity)',
    code: `{
  "mcpServers": {
    "shiftspace": {
      "command": "C:\\\\ProgramData\\\\ShiftSpace\\\\ShiftSpace.McpBridge.exe",
      "args": []
    }
  }
}`
  }
};

// 4. Real Screenshots Gallery Data
const GALLERY_SHOTS = [
  { src: 'assets/screenshots/01-overview.png', title: '空间概览首页', desc: '一屏掌握各盘容量、管理员权限、可用 NTFS 目标盘与待核验备份资产' },
  { src: 'assets/screenshots/02-disk-scan.png', title: 'NTFS MFT 极速磁盘扫描', desc: '秒级只读扫盘，「目录树 / 大软件目录」双视角叠加 L0–L3 安全准入等级' },
  { src: 'assets/screenshots/03-cleanup.png', title: '三档分级安全垃圾清理', desc: '1/2/3 档清晰分级、按盘筛选与同卷受保护隔离区，绝不静默删文件' },
  { src: 'assets/screenshots/04-ai-assistant.png', title: '内置 AI 空间诊断中心', desc: '双快照 <USER> 脱敏上下文 + 三会话隔离 + 像素点阵思考等级滑块' },
  { src: 'assets/screenshots/05-mcp-integration.png', title: '外部 Agent 本地 MCP 接入', desc: 'NativeAOT stdio 桥接不开放网络端口，一键复制客户端配置与场景提示词' },
  { src: 'assets/screenshots/07-mcp-review.png', title: 'AI / MCP 建议统一审阅弹窗', desc: '规则项与 AI 疑似残留统一汇总，默认全不勾选，逐条人工核实后才加入清单' },
  { src: 'assets/screenshots/06-backup-center.png', title: '全局备份管理与安全核验中心', desc: '全模式统一 VolumeGuid + FileId 身份绑定，验证软件正常后再双确认释放' }
];

function copyTextWithFeedback(text, buttonEl, defaultLabel) {
  const done = () => {
    const labelSpan = buttonEl.querySelector('span') || buttonEl;
    const prev = defaultLabel || labelSpan.textContent;
    labelSpan.textContent = '已复制';
    buttonEl.classList.add('is-copied');
    setTimeout(() => {
      labelSpan.textContent = prev;
      buttonEl.classList.remove('is-copied');
    }, 1800);
  };

  if (navigator.clipboard && navigator.clipboard.writeText) {
    navigator.clipboard.writeText(text).then(done).catch(() => fallbackCopy(text, done));
  } else {
    fallbackCopy(text, done);
  }
}

function fallbackCopy(text, cb) {
  const ta = document.createElement('textarea');
  ta.value = text;
  ta.style.position = 'fixed';
  ta.style.opacity = '0';
  document.body.appendChild(ta);
  ta.select();
  try {
    document.execCommand('copy');
    cb();
  } finally {
    document.body.removeChild(ta);
  }
}

// 6. Dynamic Release Metadata & GitHub Stars Sync (Same-origin release.json + Live GitHub API)
const RELEASE_CACHE_KEY = 'shiftspace_latest_release_v1';
const RELEASE_CACHE_TTL_MS = 30 * 60 * 1000;
const GITHUB_LATEST_API = 'https://api.github.com/repos/zhao-wuyan/ShiftSpaceTool/releases/latest';
const GITHUB_REPO_API = 'https://api.github.com/repos/zhao-wuyan/ShiftSpaceTool';
const STARS_CACHE_KEY = 'shiftspace_gh_stars_v1';
const STARS_CACHE_TTL_MS = 30 * 60 * 1000;

function parseSemverTuple(tag) {
  const m = String(tag || '').trim().match(/^v?(\d+)\.(\d+)\.(\d+)/i);
  if (!m) return null;
  return [Number(m[1]), Number(m[2]), Number(m[3])];
}

function compareSemver(a, b) {
  const ta = parseSemverTuple(a);
  const tb = parseSemverTuple(b);
  if (!ta || !tb) return 0;
  for (let i = 0; i < 3; i += 1) {
    if (ta[i] !== tb[i]) return ta[i] - tb[i];
  }
  return 0;
}

function formatSizeMB(bytes) {
  if (!Number.isFinite(bytes) || bytes <= 0) return '';
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

function formatUtc8Date(isoStr) {
  if (!isoStr) return '';
  const d = new Date(isoStr);
  if (Number.isNaN(d.getTime())) return '';
  return new Date(d.getTime() + 8 * 60 * 60 * 1000).toISOString().slice(0, 10);
}

function parseReleaseHighlights(body) {
  if (!body) return [];
  const lines = String(body).split(/\r?\n/);
  const firstPerSection = [];
  const all = [];
  let sawInSection = false;

  for (const raw of lines) {
    const line = raw.trim();
    if (/^###\s+/.test(line)) {
      sawInSection = false;
      continue;
    }
    const m = line.match(/^[-*]\s+\*\*([^*]+)\*\*[：:]\s*(.+)$/);
    if (m) {
      const clean = (s) =>
        String(s || '')
          .replace(/`([^`]+)`/g, '$1')
          .replace(/\*\*([^*]+)\*\*/g, '$1')
          .replace(/\[([^\]]+)\]\([^)]+\)/g, '$1')
          .replace(/\s+/g, ' ')
          .trim();
      let detail = clean(m[2]);
      if (detail.length > 74) {
        const cut = detail.slice(0, 74);
        const stop = Math.max(cut.lastIndexOf('。'), cut.lastIndexOf('；'), cut.lastIndexOf('，'));
        detail = stop >= 37 ? `${cut.slice(0, stop)}。` : `${cut.replace(/[（(][^)）]*$/, '').trimEnd()}…`;
      }
      const item = { title: clean(m[1]), detail };
      all.push(item);
      if (!sawInSection) {
        firstPerSection.push(item);
        sawInSection = true;
      }
    }
  }

  const picked = [...firstPerSection];
  for (const item of all) {
    if (picked.length >= 4) break;
    if (!picked.some((p) => p.title === item.title)) picked.push(item);
  }
  return picked.slice(0, 4);
}

function normalizeGitHubRelease(rel) {
  if (!rel || !rel.tag_name) return null;
  const assets = Array.isArray(rel.assets) ? rel.assets : [];
  const findAsset = (pred) => {
    const a = assets.find(pred);
    return a
      ? {
          name: a.name,
          sizeBytes: a.size,
          sizeLabel: formatSizeMB(a.size),
          downloadUrl: a.browser_download_url
        }
      : null;
  };
  return {
    version: rel.tag_name,
    publishedDate: formatUtc8Date(rel.published_at),
    htmlUrl: rel.html_url || 'https://github.com/zhao-wuyan/ShiftSpaceTool/releases/latest',
    fullAsset: findAsset((a) => /\.exe$/i.test(a.name) && !/-lite\.exe$/i.test(a.name) && !/-debug\.exe$/i.test(a.name)),
    liteAsset: findAsset((a) => /-lite\.exe$/i.test(a.name)),
    highlights: parseReleaseHighlights(rel.body)
  };
}

function applyReleaseMetadata(meta) {
  if (!meta || !meta.version) return;

  document.querySelectorAll('[data-release-version]').forEach((el) => {
    el.textContent = meta.version;
  });

  if (meta.publishedDate) {
    document.querySelectorAll('[data-release-date-line]').forEach((el) => {
      el.textContent = `${meta.publishedDate} · MIT License`;
    });
  }

  if (meta.htmlUrl) {
    document.querySelectorAll('[data-release-page-link]').forEach((el) => {
      el.href = meta.htmlUrl;
    });
  }

  if (meta.fullAsset && meta.fullAsset.downloadUrl) {
    document.querySelectorAll('[data-release-full-link]').forEach((el) => {
      el.href = meta.fullAsset.downloadUrl;
    });
    if (meta.fullAsset.sizeLabel) {
      document.querySelectorAll('[data-release-full-size]').forEach((el) => {
        el.textContent = `推荐 · ${meta.fullAsset.sizeLabel}`;
      });
    }
  }

  if (meta.liteAsset && meta.liteAsset.downloadUrl) {
    document.querySelectorAll('[data-release-lite-link]').forEach((el) => {
      el.href = meta.liteAsset.downloadUrl;
    });
    if (meta.liteAsset.sizeLabel) {
      document.querySelectorAll('[data-release-lite-size]').forEach((el) => {
        el.textContent = `体积更小 · ${meta.liteAsset.sizeLabel}`;
      });
    }
  }

  const listEl = document.getElementById('releaseHighlightsList');
  if (listEl && Array.isArray(meta.highlights) && meta.highlights.length > 0) {
    listEl.replaceChildren(
      ...meta.highlights.slice(0, 4).map((item) => {
        const li = document.createElement('li');
        const strong = document.createElement('strong');
        strong.textContent = item.title;
        li.appendChild(strong);
        li.appendChild(document.createTextNode(`：${item.detail}`));
        return li;
      })
    );
  }
}

async function initDynamicRelease() {
  let activeMeta = null;

  // 1. Instant same-origin release.json built by GitHub Actions (zero rate-limit, firewall-safe)
  try {
    const res = await fetch('release.json', { cache: 'no-cache' });
    if (res.ok) {
      const localMeta = await res.json();
      if (localMeta && localMeta.version) {
        activeMeta = localMeta;
        applyReleaseMetadata(localMeta);
      }
    }
  } catch {
    // Keep static HTML fallback silently
  }

  // 2. Check cached live GitHub Latest API result first
  try {
    const raw = localStorage.getItem(RELEASE_CACHE_KEY);
    if (raw) {
      const cached = JSON.parse(raw);
      if (cached && cached.ts && Date.now() - cached.ts < RELEASE_CACHE_TTL_MS && cached.data) {
        if (!activeMeta || compareSemver(cached.data.version, activeMeta.version) >= 0) {
          const merged = {
            ...activeMeta,
            ...cached.data,
            fullAsset: cached.data.fullAsset || (activeMeta ? activeMeta.fullAsset : null),
            liteAsset: cached.data.liteAsset || (activeMeta ? activeMeta.liteAsset : null),
            highlights:
              cached.data.highlights && cached.data.highlights.length
                ? cached.data.highlights
                : activeMeta
                  ? activeMeta.highlights
                  : []
          };
          applyReleaseMetadata(merged);
        }
        return;
      }
    }
  } catch {
    // Ignore storage unavailability
  }

  // 3. Background silent live check against GitHub Releases API (5s timeout)
  const controller = typeof AbortController !== 'undefined' ? new AbortController() : null;
  const timer = controller ? setTimeout(() => controller.abort(), 5000) : null;
  try {
    const resp = await fetch(GITHUB_LATEST_API, {
      headers: { Accept: 'application/vnd.github+json' },
      signal: controller ? controller.signal : undefined
    });
    if (!resp.ok) return;
    const liveMeta = normalizeGitHubRelease(await resp.json());
    if (!liveMeta) return;

    try {
      localStorage.setItem(RELEASE_CACHE_KEY, JSON.stringify({ ts: Date.now(), data: liveMeta }));
    } catch {
      // Ignore quota / privacy mode errors
    }

    if (!activeMeta || compareSemver(liveMeta.version, activeMeta.version) >= 0) {
      const isSameVersion = activeMeta && compareSemver(liveMeta.version, activeMeta.version) === 0;
      const merged = {
        ...activeMeta,
        ...liveMeta,
        fullAsset: liveMeta.fullAsset || (isSameVersion && activeMeta ? activeMeta.fullAsset : null),
        liteAsset: liveMeta.liteAsset || (isSameVersion && activeMeta ? activeMeta.liteAsset : null),
        highlights:
          liveMeta.highlights && liveMeta.highlights.length
            ? liveMeta.highlights
            : activeMeta
              ? activeMeta.highlights
              : []
      };
      applyReleaseMetadata(merged);
    }
  } catch {
    // Silently keep same-origin release.json when offline or rate-limited
  } finally {
    if (timer) clearTimeout(timer);
  }
}

function formatStarCount(count) {
  if (!Number.isFinite(count) || count < 0) return '';
  if (count >= 10000) return `${(count / 1000).toFixed(1)}k`;
  return count.toLocaleString('en-US');
}

function applyStarCount(count) {
  const label = formatStarCount(count);
  if (!label) return;
  document.querySelectorAll('[data-gh-star-count]').forEach((el) => {
    el.textContent = label;
  });
}

async function initGitHubStars() {
  try {
    const raw = localStorage.getItem(STARS_CACHE_KEY);
    if (raw) {
      const cached = JSON.parse(raw);
      if (cached && Number.isFinite(cached.count)) {
        applyStarCount(cached.count);
        if (cached.ts && Date.now() - cached.ts < STARS_CACHE_TTL_MS) return;
      }
    }
  } catch {
    // Ignore storage unavailability
  }

  const controller = typeof AbortController !== 'undefined' ? new AbortController() : null;
  const timer = controller ? setTimeout(() => controller.abort(), 5000) : null;
  try {
    const resp = await fetch(GITHUB_REPO_API, {
      headers: { Accept: 'application/vnd.github+json' },
      signal: controller ? controller.signal : undefined
    });
    if (!resp.ok) return;
    const repo = await resp.json();
    const count = Number(repo && repo.stargazers_count);
    if (!Number.isFinite(count)) return;
    applyStarCount(count);
    try {
      localStorage.setItem(STARS_CACHE_KEY, JSON.stringify({ ts: Date.now(), count }));
    } catch {
      // Ignore storage quota errors
    }
  } catch {
    // Silently keep Star button clean without empty pill when offline or rate-limited
  } finally {
    if (timer) clearTimeout(timer);
  }
}

document.addEventListener('DOMContentLoaded', () => {
  initDynamicRelease();
  initGitHubStars();

  // --- Mobile Navigation ---
  const mobileBtn = document.getElementById('mobileMenuBtn');
  const mobileDrawer = document.getElementById('mobileDrawer');
  if (mobileBtn && mobileDrawer) {
    mobileBtn.addEventListener('click', () => {
      const open = mobileDrawer.classList.toggle('is-open');
      mobileBtn.setAttribute('aria-expanded', String(open));
    });
    mobileDrawer.querySelectorAll('a').forEach((link) => {
      link.addEventListener('click', () => {
        mobileDrawer.classList.remove('is-open');
        mobileBtn.setAttribute('aria-expanded', 'false');
      });
    });
  }

  // --- Scroll-Spy Active Nav Pill ---
  const navLinks = Array.from(document.querySelectorAll('.nav-pill a'));
  const sectionMap = navLinks
    .map((a) => ({ a, el: document.querySelector(a.getAttribute('href')) }))
    .filter((item) => item.el);

  if (sectionMap.length && 'IntersectionObserver' in window) {
    const setActiveNav = (id) => {
      navLinks.forEach((link) => link.classList.toggle('is-active', link.getAttribute('href') === id));
    };
    const io = new IntersectionObserver(
      (entries) => {
        if (window.scrollY < 160) {
          setActiveNav('#cinema');
          return;
        }
        entries.forEach((entry) => {
          if (entry.isIntersecting) {
            setActiveNav(`#${entry.target.id}`);
          }
        });
      },
      { rootMargin: '-32% 0px -56% 0px', threshold: 0 }
    );
    sectionMap.forEach(({ el }) => io.observe(el));
    window.addEventListener('scroll', () => {
      if (window.scrollY < 160) setActiveNav('#cinema');
    }, { passive: true });
  }

  // --- 3-Tier Cleanup Explorer ---
  const tierBox = document.getElementById('tierDetailBox');
  const tierTabs = Array.from(document.querySelectorAll('.tier-tab'));

  function renderTier(key) {
    const data = TIER_DATA[key];
    if (!data || !tierBox) return;
    tierBox.innerHTML = `
      <div class="tier-detail-head">
        <span class="tier-detail-title">${data.title}</span>
        <span class="topo-pill ${data.badgeClass}">${data.badgeText}</span>
      </div>
      <p class="tier-detail-desc">${data.desc}</p>
      <div class="tier-items">
        ${data.items.map((item) => `
          <div class="tier-item-row">
            <div>
              <div class="tier-item-name">${item.name}</div>
              <div class="tier-item-sub">${item.sub}</div>
            </div>
            <span class="sc-pill ${item.cls}">${item.tag}</span>
          </div>
        `).join('')}
      </div>
    `;
  }

  tierTabs.forEach((tab) => {
    tab.addEventListener('click', () => {
      tierTabs.forEach((t) => {
        const active = t === tab;
        t.classList.toggle('is-active', active);
        t.setAttribute('aria-selected', String(active));
      });
      renderTier(tab.dataset.tier);
    });
  });
  renderTier('t1');

  // --- L0-L3 Path Admission Simulator ---
  const pathChips = Array.from(document.querySelectorAll('.path-chip'));
  const verdictEl = document.getElementById('simulatorVerdict');
  const safetyRows = Array.from(document.querySelectorAll('[data-level-row]'));

  function renderSim(key) {
    const data = SIM_DATA[key];
    if (!data || !verdictEl) return;
    verdictEl.innerHTML = `
      <div class="verdict-top">
        <span class="level-badge ${data.badgeClass}">${data.badgeText}</span>
        <span class="verdict-action">${data.action}</span>
      </div>
      <p class="verdict-reason">${data.reason}</p>
    `;
    safetyRows.forEach((row) => {
      row.classList.toggle('is-highlighted', row.dataset.levelRow === data.level);
    });
  }

  pathChips.forEach((chip) => {
    chip.addEventListener('click', () => {
      pathChips.forEach((c) => c.classList.toggle('is-active', c === chip));
      renderSim(chip.dataset.sim);
    });
  });
  renderSim('l0-win');

  // --- Compact Authentic Pixel-Matrix Energy Effort Slider ---
  initEffortEnergySlider();

  // --- MCP Config Tabs & Copy ---
  const mcpTabs = Array.from(document.querySelectorAll('.mcp-tab'));
  const mcpFilename = document.getElementById('mcpConfigFilename');
  const mcpCode = document.getElementById('mcpCodeBlock');
  const mcpCopyBtn = document.getElementById('mcpCopyBtn');
  let activeMcpKey = 'claude';

  function renderMcp(key) {
    activeMcpKey = key;
    const cfg = MCP_CONFIGS[key];
    if (!cfg) return;
    if (mcpFilename) mcpFilename.textContent = cfg.filename;
    if (mcpCode) mcpCode.textContent = cfg.code;
  }

  mcpTabs.forEach((tab) => {
    tab.addEventListener('click', () => {
      mcpTabs.forEach((t) => {
        const active = t === tab;
        t.classList.toggle('is-active', active);
        t.setAttribute('aria-selected', String(active));
      });
      renderMcp(tab.dataset.mcp);
    });
  });

  if (mcpCopyBtn) {
    mcpCopyBtn.addEventListener('click', () => {
      copyTextWithFeedback(MCP_CONFIGS[activeMcpKey].code, mcpCopyBtn, '复制配置');
    });
  }
  renderMcp('claude');

  // --- Winget Copy ---
  const wingetCopyBtn = document.getElementById('wingetCopyBtn');
  const wingetCmd = document.getElementById('wingetCmd');
  if (wingetCopyBtn && wingetCmd) {
    wingetCopyBtn.addEventListener('click', () => {
      copyTextWithFeedback(wingetCmd.textContent.trim(), wingetCopyBtn, '复制命令');
    });
  }

  // --- Real Screenshots Gallery & Shared Lightbox ---
  const galleryMain = document.getElementById('galleryMain');
  const galleryMainImg = document.getElementById('galleryMainImg');
  const galleryTitle = document.getElementById('galleryTitle');
  const galleryDesc = document.getElementById('galleryDesc');
  const galleryThumbs = Array.from(document.querySelectorAll('.gallery-thumb'));
  const lightbox = document.getElementById('screenshotLightbox');
  const lightboxImg = document.getElementById('lightboxImg');
  const lightboxCaption = document.getElementById('lightboxCaption');
  const lightboxCloseBtn = document.getElementById('lightboxCloseBtn');
  let activeShotIdx = 0;

  function openLightbox(src, title) {
    if (!lightbox || !lightboxImg) return;
    lightboxImg.src = src;
    lightboxImg.alt = title;
    if (lightboxCaption) lightboxCaption.textContent = title;
    lightbox.classList.add('is-open');
    document.body.style.overflow = 'hidden';
  }

  function closeLightbox() {
    if (!lightbox) return;
    lightbox.classList.remove('is-open');
    document.body.style.overflow = '';
  }

  function selectShot(idx) {
    const shot = GALLERY_SHOTS[idx];
    if (!shot) return;
    activeShotIdx = idx;
    if (galleryMainImg) {
      galleryMainImg.src = shot.src;
      galleryMainImg.alt = `${shot.title}真实软件截图`;
    }
    if (galleryTitle) galleryTitle.textContent = shot.title;
    if (galleryDesc) galleryDesc.textContent = shot.desc;
    galleryThumbs.forEach((btn, i) => {
      const active = i === idx;
      btn.classList.toggle('is-active', active);
      btn.setAttribute('aria-selected', String(active));
    });
  }

  galleryThumbs.forEach((thumb) => {
    thumb.addEventListener('click', () => selectShot(Number(thumb.dataset.shot || 0)));
  });

  if (galleryMain) {
    galleryMain.addEventListener('click', () => {
      const shot = GALLERY_SHOTS[activeShotIdx];
      openLightbox(shot.src, `${shot.title} — ${shot.desc}`);
    });
    galleryMain.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' || e.key === ' ') {
        e.preventDefault();
        const shot = GALLERY_SHOTS[activeShotIdx];
        openLightbox(shot.src, `${shot.title} — ${shot.desc}`);
      }
    });
  }

  if (lightboxCloseBtn) lightboxCloseBtn.addEventListener('click', closeLightbox);
  if (lightbox) {
    lightbox.addEventListener('click', (e) => {
      if (e.target === lightbox) closeLightbox();
    });
  }
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') closeLightbox();
  });
  window.addEventListener('shiftspace:open-lightbox', (e) => {
    if (e.detail && e.detail.src) openLightbox(e.detail.src, e.detail.title || '清移空间助手真实界面');
  });
});

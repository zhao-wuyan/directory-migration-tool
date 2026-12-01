/* ==========================================================================
   View: AI 空间诊断中心 + 外部 MCP 接入 (Mirrors 04-ai-assistant.png & 05-mcp-integration.png)
   ========================================================================== */

import { icon, escapeHtml } from '../icons.js';

const EFFORT_LABELS = {
  low: '思考 · 低',
  medium: '思考 · 中',
  high: '思考 · 高'
};

const MCP_JSON_SNIPPET = `{
  "mcpServers": {
    "shiftspace": {
      "command": "C:\\\\Users\\\\Demo\\\\AppData\\\\Local\\\\ShiftSpace\\\\McpBridge\\\\ShiftSpace.McpBridge.exe",
      "args": []
    }
  }
}`;

function renderLeftContext(store) {
  const drives = store.getDriveStats();
  const state = store.getState();
  const unverified = store.getUnverifiedBackupCount();
  const qCount = state.cleanup.quarantine.length;
  const qGb = state.cleanup.quarantine.reduce((s, q) => s + q.sizeGb, 0);

  return `
    <div class="ss-card ai-panel-card">
      <div class="ai-card-head">
        <strong>本机磁盘空间态势（多页共享缓存）</strong>
        <button type="button" class="ss-link-btn" data-action="toast" data-msg="已同步最新磁盘态势缓存">刷新状态</button>
      </div>
      <div class="ai-drive-mini">
        <div class="ai-drive-mini-row">
          <div class="ai-drive-mini-top">
            <strong>C: 系统盘 (NTFS)</strong>
            <span class="tabular muted">剩余 ${drives.c.free.toFixed(1)} GB / 512.0 GB</span>
            <span class="ss-pill ${drives.c.hot ? 'red' : 'green'}">${drives.c.hot ? '空间紧张' : '空间充裕'}</span>
          </div>
          <div class="ss-progress-track sm"><div class="ss-progress-fill ${drives.c.hot ? 'red' : 'green'}" style="width:${drives.c.pct}%"></div></div>
        </div>
        <div class="ai-drive-mini-row">
          <div class="ai-drive-mini-top">
            <strong>D: 数据盘 (NTFS)</strong>
            <span class="tabular muted">剩余 653.4 GB / 1.00 TB</span>
            <span class="ss-pill green">推荐目标盘</span>
          </div>
          <div class="ss-progress-track sm"><div class="ss-progress-fill blue" style="width:36%"></div></div>
        </div>
        <div class="ai-drive-mini-row">
          <div class="ai-drive-mini-top">
            <strong>E: 工作盘 (NTFS)</strong>
            <span class="tabular muted">剩余 803.8 GB / 1.00 TB</span>
            <span class="ss-pill blue">空间充裕</span>
          </div>
          <div class="ss-progress-track sm"><div class="ss-progress-fill blue" style="width:22%"></div></div>
        </div>
      </div>
    </div>

    <div class="ss-card ai-panel-card">
      <div class="ai-card-head">
        <strong>AI 只读数据授权（双快照上下文）</strong>
      </div>
      <div class="ai-auth-box">
        <div class="ai-auth-top">
          <div>
            <strong>已共享 1 块磁盘扫描快照 (C:)</strong>
            <p>所有路径中的用户名已脱敏为 &lt;USER&gt;，AI 仅可读元数据，绝不读取文件内容。</p>
          </div>
          <button type="button" class="ss-btn soft-primary xs" data-action="nav-page" data-page="scan">磁盘扫描</button>
        </div>
        <span class="ss-chip green">NTFS MFT · 448.6 GB · 61.2 万文件（已脱敏共享）</span>
      </div>

      <div class="ai-auth-box">
        <div class="ai-auth-top">
          <div>
            <strong>垃圾清理快照 · 可清理 34.80 GB（14 项可用）</strong>
            <p>建议清理 7.46 GB · 按需清理 18.34 GB · 谨慎清理 9.00 GB</p>
          </div>
          <button type="button" class="ss-btn soft-primary xs" data-action="nav-page" data-page="cleanup">垃圾清理</button>
        </div>
      </div>
    </div>

    <div class="ss-card ai-panel-card">
      <div class="ai-card-head"><strong>可直接安全释放的留存空间 &amp; 建议汇总</strong></div>
      <div class="ai-asset-mini-row">
        <span>迁移备份：${unverified} 项待核验（释放后可腾出原盘空间）</span>
        <button type="button" class="ss-btn secondary xs" data-action="nav-page" data-page="backup">备份管理</button>
      </div>
      <div class="ai-asset-mini-row">
        <span>清理隔离区：${qCount} 批暂存（${qGb.toFixed(2)} GB 可撤回或释放）</span>
        <button type="button" class="ss-btn secondary xs" data-action="open-quarantine">清理隔离区</button>
      </div>
    </div>
  `;
}

function renderLeftModel() {
  return `
    <div class="ss-card ai-panel-card">
      <div class="ai-card-head">
        <strong>模型接入配置（BYOK 云端 / 本地 Ollama）</strong>
        <span class="ss-pill green">DPAPI 本机加密</span>
      </div>
      <div class="ai-model-grid">
        <div class="ai-model-opt is-active">
          <strong>DeepSeek / 通义千问 / OpenAI 兼容</strong>
          <p>支持任意 OpenAI Chat Completions 兼容端点，API Key 经 Windows DPAPI 当前用户加密存储。</p>
          <span class="ss-pill blue">当前演示：DeepSeek-Reasoner</span>
        </div>
        <div class="ai-model-opt">
          <strong>本地 Ollama / LM Studio（完全离线）</strong>
          <p>指向 http://127.0.0.1:11434/v1，全部目录结构分析 100% 不出本机。</p>
          <span class="ss-pill neutral">零云端上传</span>
        </div>
      </div>
    </div>

    <div class="ss-card ai-panel-card">
      <div class="ai-card-head"><strong>隐私脱敏与只读边界</strong></div>
      <ul class="ai-bullet-list">
        <li>发送给模型的路径自动脱敏本机用户名（如 <code>C:\Users\&lt;USER&gt;\...</code>）。</li>
        <li>工具集仅暴露只读元数据查询与 <code>propose_items</code> 提案提交，无任何写盘/删文件工具定义。</li>
        <li>支持像素点阵思考强度调节（低 / 中 / 高），平衡响应速度与复杂依赖排查深度。</li>
      </ul>
    </div>
  `;
}

function renderLeftMcp(state) {
  return `
    <div class="ai-mcp-red-lock">
      <strong>永久锁定禁用（物理零执行权 · 不可开启）</strong>
      <p>严禁外部 MCP 启动迁移、执行清理或隔离、删除备份、清空回收站、修改安全规则、读取文件内容或执行 Shell 命令；所有实际写入必须由用户在工具界面人工核对确认。</p>
    </div>

    <div class="ss-card ai-panel-card">
      <div class="ai-card-head">
        <div>
          <strong>外部 Agent 接入配置 (stdio)</strong>
          <div class="ai-card-sub">Bridge 以普通权限启动并通过 DPAPI 令牌自动连接当前运行的主程序，不开放网络端口。</div>
        </div>
        <button type="button" class="ss-btn primary sm" id="demoCopyMcpBtn" data-action="ai-copy-mcp">
          ${icon('copy')} ${state.ai.mcpCopied ? '已复制配置' : '复制 MCP 配置'}
        </button>
      </div>
      <pre class="ai-code-block mono">${escapeHtml(MCP_JSON_SNIPPET)}</pre>
    </div>

    <div class="ss-card ai-panel-card">
      <div class="ai-card-head"><strong>接入后怎么触发？一键复制提示词发给外部 AI</strong></div>
      <div class="ai-prompt-grid">
        <div class="ai-prompt-card">
          <div>
            <strong>综合腾空间（推荐）</strong>
            <span class="ss-pill blue">清理 + 迁移</span>
            <p>先盘点磁盘与备份，再扫 C 盘和垃圾清理，汇总方案并弹出审阅窗。</p>
          </div>
          <button type="button" class="ss-btn secondary xs" data-action="toast" data-msg="已复制「综合腾空间」场景提示词（可直接粘贴给 Claude / Cursor / Codex）">复制</button>
        </div>
        <div class="ai-prompt-card">
          <div>
            <strong>C 盘大目录无感迁移</strong>
            <span class="ss-pill green">迁移规划</span>
            <p>找出 C 盘安全可迁移大目录，暂存到待迁移清单并跑安全预检。</p>
          </div>
          <button type="button" class="ss-btn secondary xs" data-action="toast" data-msg="已复制「C 盘大目录无感迁移」场景提示词">复制</button>
        </div>
      </div>
    </div>
  `;
}

export function renderAiCenterView(store) {
  const state = store.getState();
  const { ai } = state;

  const leftContent =
    ai.leftTab === 'mcp'
      ? renderLeftMcp(state)
      : ai.leftTab === 'model'
        ? renderLeftModel()
        : renderLeftContext(store);

  const sessionLeadText =
    ai.chatSession === 'scan'
      ? '我：帮我看看 C: 盘哪些大目录适合无感迁移，哪些必须避开？'
      : ai.chatSession === 'cleanup'
        ? '我：帮我排查有哪些可以安全放进隔离区清理的缓存和疑似残留？'
        : '我：C 盘只剩 59 GB 了，帮我结合扫描和清理结果制定一套最稳妥的腾空间方案。';

  const extraMsgsHtml = ai.extraMessages.map((m) => {
    if (m.role === 'user') {
      return `<div class="ai-msg-user">${escapeHtml(m.text)}</div>`;
    }
    return `
      <div class="ai-msg-ai">
        <div class="ai-tool-line"><span>AI 只读分析 · ${escapeHtml(m.tools)}</span></div>
        <p>${escapeHtml(m.text)}</p>
      </div>
    `;
  }).join('');

  return `
    <div class="ss-page ss-ai-page" id="viewAiCenter">
      <div class="ai-split">
        <!-- Left Main Column -->
        <div class="ai-left-col">
          <div class="ai-top-bar">
            <div class="ai-top-title">
              <div class="ai-title-row">
                <h2 class="ss-page-title">AI 空间诊断中心</h2>
                <span class="ss-pill blue">${icon('shield', 'ss-ico xs')}三会话隔离 · 零执行权</span>
              </div>
              <p class="ss-page-sub">智清移 · 知轻易 —— 联合各盘余量、双扫描快照与备份/隔离区做全局腾空间规划。</p>
            </div>
            <div class="ss-segmented ai-left-tabs">
              <button type="button" id="demoAiTabContext" class="${ai.leftTab === 'context' ? 'is-active' : ''}" data-action="ai-left-tab" data-tab="context">分析上下文</button>
              <button type="button" id="demoAiTabModel" class="${ai.leftTab === 'model' ? 'is-active' : ''}" data-action="ai-left-tab" data-tab="model">模型配置</button>
              <button type="button" id="demoAiTabMcp" class="${ai.leftTab === 'mcp' ? 'is-active' : ''}" data-action="ai-left-tab" data-tab="mcp">外部 MCP</button>
            </div>
          </div>

          <div class="ai-left-scroll">
            ${leftContent}
          </div>
        </div>

        <!-- Right Persistent AI Chat Drawer (Mirrors 04-ai-assistant.png right side) -->
        <div class="ss-card ai-chat-pane">
          <div class="ai-chat-head">
            <div class="ai-chat-brand">
              ${icon('bot')}
              <strong>AI 分析助手</strong>
              <span class="ss-pill amber">云端 · DeepSeek</span>
            </div>
            <button type="button" class="ss-icon-btn" data-action="toast" data-msg="已切换演示会话视图" title="会话设置">${icon('sparkles')}</button>
          </div>

          <div class="ai-session-tabs">
            <button type="button" class="${ai.chatSession === 'general' ? 'is-active' : ''}" data-action="ai-session" data-session="general">综合诊断 (1)</button>
            <button type="button" class="${ai.chatSession === 'scan' ? 'is-active' : ''}" data-action="ai-session" data-session="scan">磁盘扫描</button>
            <button type="button" class="${ai.chatSession === 'cleanup' ? 'is-active' : ''}" data-action="ai-session" data-session="cleanup">垃圾清理</button>
          </div>

          <div class="ai-quick-chips">
            <button type="button" id="demoAiQuickAll" data-action="ai-quick" data-prompt="全盘腾空间">全盘腾空间</button>
            <button type="button" data-action="ai-quick" data-prompt="迁移 vs 清理">迁移 vs 清理</button>
            <button type="button" data-action="ai-quick" data-prompt="本机环境体检">本机环境体检</button>
          </div>

          <div class="ai-chat-scroll" id="demoAiChatScroll">
            <div class="ai-msg-user">${escapeHtml(sessionLeadText)}</div>

            <div class="ai-msg-ai">
              <div class="ai-tool-line">
                <span class="blue-text">AI 只读分析 · 已调用 4 / 12 次工具</span>
                <span class="green-text tabular">分析完成 · 6.8 s</span>
              </div>
              <div class="ai-tool-steps">已获取系统环境、获取扫描概览、读取清理规则、提交 4 项建议</div>
              <div class="ai-reply-body">
                <strong>建议按「先安全清理 → 再无感迁移」释放约 100+ GB：</strong>
                <ul>
                  <li><strong>1 档清理 (7.46 GB)</strong>：临时文件、着色器与浏览器网络缓存；</li>
                  <li><strong>无感迁移 (88.4 GB)</strong>：WeChat Files (L1) 与 Ollama Models (L3) 迁至 D: 盘；</li>
                  <li><strong>Docker Desktop (42.3 GB · L2)</strong>：保留原生设置迁移指引，不直接建软链。</li>
                </ul>
              </div>

              <div class="ai-proposal-summary">
                <div class="ai-prop-head">${icon('listChecks')} 本轮生成 5 条建议 · 涉及约 181.3 GB</div>
                <div class="ai-prop-sub">共 4 项可人工勾选添加，点击下方弹窗逐条核实（默认全不勾选）</div>
                <div class="ai-prop-tags">
                  <span class="ss-pill green">迁移 1</span>
                  <span class="ss-pill blue">清理规则 1</span>
                  <span class="ss-pill amber">疑似残留 2</span>
                  <span class="ss-pill red">原生拦截 1</span>
                </div>
              </div>
            </div>

            ${extraMsgsHtml}
          </div>

          <div class="ai-review-cta-bar">
            <span>${ai.reviewAppliedCount > 0 ? `已人工核实加入 ${ai.reviewAppliedCount} 项到待办` : '已生成 5 条建议 · 4 项待审阅添加'}</span>
            <button type="button" class="ss-btn primary sm" id="demoAiOpenReviewBtn" data-action="open-ai-review">
              统一查看与添加 ${icon('externalLink')}
            </button>
          </div>

          <div class="ai-disclaimer">${icon('info')} AI 建议仅供参考，绝无自动执行权，请人工核实后自行决定。</div>

          <form class="ai-input-bar" data-form-action="ai-send">
            <input type="text" placeholder="例如：C 盘快满了先清什么再迁什么" value="${escapeHtml(ai.inputText)}" data-input-action="ai-input" aria-label="向 AI 分析助手提问">
            <button type="button" class="ai-effort-pill" data-action="ai-cycle-effort" title="点击切换思考等级">
              <span class="effort-dot is-${ai.effort}"></span>
              <span>${EFFORT_LABELS[ai.effort]}</span>
            </button>
            <button type="submit" class="ss-btn primary sm">发送</button>
          </form>
        </div>
      </div>
    </div>
  `;
}

/* ==========================================================================
   Compact Authentic PixelEnergyEngine Effort Slider
   Ported from docs/v2/effort-slider-preview.html (56x6 flame + Bloom + spring)
   ========================================================================== */

const ALL_EFFORTS = [
  {
    id: 'Default', wire: null, zh: '默认', en: 'AUTO', tickZh: '默认',
    desc: '自适应 · 由模型服务端决定',
    text: '#0284c7',
    ember: [0.06, 0.28, 0.45], mid: [0.16, 0.68, 0.92], hot: [0.88, 0.98, 1.00],
    glowHex: '#0ea5e9'
  },
  {
    id: 'None', wire: 'none', zh: '关闭', en: 'OFF', tickZh: '关闭',
    desc: '直出回答 · 不开启思维链',
    text: '#64748b',
    ember: [0.16, 0.16, 0.22], mid: [0.34, 0.36, 0.46], hot: [0.72, 0.75, 0.85],
    glowHex: '#64748b'
  },
  {
    id: 'Minimal', wire: 'minimal', zh: '极低', en: 'MIN', tickZh: '极低',
    desc: '极速轻量思考 · 低延迟',
    text: '#0d9488',
    ember: [0.05, 0.26, 0.32], mid: [0.14, 0.72, 0.68], hot: [0.85, 1.00, 0.96],
    glowHex: '#14b8a6'
  },
  {
    id: 'Low', wire: 'low', zh: '低', en: 'LOW', tickZh: '低',
    desc: '轻量推理 · 日常问答推荐',
    text: '#0284c7',
    ember: [0.08, 0.22, 0.50], mid: [0.22, 0.56, 0.98], hot: [0.88, 0.96, 1.00],
    glowHex: '#3b82f6'
  },
  {
    id: 'Medium', wire: 'medium', zh: '中', en: 'MEDIUM', tickZh: '中',
    desc: '均衡深度 · 速度与质量平衡',
    text: '#4f46e5',
    ember: [0.14, 0.16, 0.55], mid: [0.36, 0.44, 1.00], hot: [0.92, 0.95, 1.00],
    glowHex: '#6366f1'
  },
  {
    id: 'High', wire: 'high', zh: '高', en: 'HIGH', tickZh: '高',
    desc: '深度分析 · 适合复杂诊断',
    text: '#7c3aed',
    ember: [0.28, 0.10, 0.58], mid: [0.62, 0.32, 1.00], hot: [1.00, 0.94, 0.98],
    glowHex: '#8b5cf6'
  },
  {
    id: 'XHigh', wire: 'xhigh', zh: '超高', en: 'XHIGH', tickZh: '超高',
    desc: '高强多步推理 · 复杂规则推演',
    text: '#c026d3',
    ember: [0.46, 0.08, 0.48], mid: [0.88, 0.28, 0.92], hot: [1.00, 0.92, 0.98],
    glowHex: '#d946ef'
  },
  {
    id: 'Max', wire: 'max', zh: '极限', en: 'MAX', tickZh: '极限',
    desc: '极限超频推理 · 全算力输出',
    text: '#db2777',
    ember: [0.55, 0.12, 0.42], mid: [0.98, 0.34, 0.62], hot: [1.00, 0.96, 0.86],
    glowHex: '#ec4899'
  }
];

const MANUAL_EFFORTS = ALL_EFFORTS.slice(1); // None..Max (7 stops)

function hash2(x, y) {
  const s = Math.sin(x * 127.1 + y * 311.7) * 43758.5453123;
  return s - Math.floor(s);
}
function clamp01(v) { return v < 0 ? 0 : (v > 1 ? 1 : v); }
function smoothstep(e0, e1, x) {
  const t = clamp01((x - e0) / (e1 - e0));
  return t * t * (3 - 2 * t);
}
function lerp(a, b, t) { return a + (b - a) * t; }

class PixelEnergyEngine {
  constructor(canvas, cols = 56, rows = 6) {
    this.canvas = canvas;
    this.ctx = canvas.getContext('2d', { alpha: true });
    this.cols = cols;
    this.rows = rows;
    const n = cols * rows;
    this.prevR = new Float32Array(n);
    this.prevG = new Float32Array(n);
    this.prevB = new Float32Array(n);
    this.curR = new Float32Array(n);
    this.curG = new Float32Array(n);
    this.curB = new Float32Array(n);
    this.blurHR = new Float32Array(n);
    this.blurHG = new Float32Array(n);
    this.blurHB = new Float32Array(n);
    this.blurVR = new Float32Array(n);
    this.blurVG = new Float32Array(n);
    this.blurVB = new Float32Array(n);
    this.hashA = new Float32Array(n);
    this.hashB = new Float32Array(n);

    for (let r = 0; r < rows; r += 1) {
      for (let c = 0; c < cols; c += 1) {
        const i = r * cols + c;
        this.hashA[i] = hash2(c, r);
        this.hashB[i] = hash2(c + 99, r + 33);
      }
    }

    this.springPos = 0.67;
    this.springVel = 0;
    this.igniteStart = performance.now();
  }

  resize() {
    const rect = this.canvas.getBoundingClientRect();
    if (!rect.width || !rect.height) return;
    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    const w = Math.round(rect.width * dpr);
    const h = Math.round(rect.height * dpr);
    if (this.canvas.width !== w || this.canvas.height !== h) {
      this.canvas.width = w;
      this.canvas.height = h;
    }
  }

  render(nowMs, dtSec, sliderRatio, cfg) {
    this.resize();
    const w = this.canvas.width;
    const h = this.canvas.height;
    if (!w || !h) return;

    const target = cfg.isAuto ? 1.0 : (cfg.isOff ? 0.08 : (0.12 + sliderRatio * 0.88));
    if (this.springPos < target) {
      const force = (target - this.springPos) * 11.0;
      this.springVel += force * dtSec;
      this.springVel *= Math.max(0, 1 - 0.58 * dtSec * 6);
      this.springPos += this.springVel * dtSec;
      if (this.springPos > target) {
        this.springPos = target;
        this.springVel = 0;
      }
    } else {
      this.springPos = lerp(this.springPos, target, Math.min(1, dtSec * 18));
      this.springVel = 0;
    }

    const t = nowMs * 0.001;
    const elapsed = (nowMs - this.igniteStart) * 0.001;
    const cols = this.cols;
    const rows = this.rows;
    const uSlider = this.springPos;

    const [eR, eG, eB] = cfg.ember;
    const [mR, mG, mB] = cfg.mid;
    const [hR, hG, hB] = cfg.hot;
    const speedMul = cfg.isMax ? 1.32 : (cfg.dragging ? 1.15 : 1.0);
    const boost = cfg.isMax ? 1.18 : (cfg.dragging ? 1.12 : 1.0);

    // Pass 1: Cellular flame + 0.88 trail decay
    for (let r = 0; r < rows; r += 1) {
      const uvY = (r + 0.5) / rows;
      const vy = Math.abs(uvY - 0.5) * 2.0;
      const vf = Math.pow(Math.max(1.0 - vy * vy * 0.42, 0.0), 0.72);

      for (let c = 0; c < cols; c += 1) {
        const idx = r * cols + c;
        const uvX = (c + 0.5) / cols;
        const h1 = this.hashA[idx];
        const h2 = this.hashB[idx];

        if (cfg.isAuto) {
          const decayR = this.prevR[idx] * 0.86;
          const decayG = this.prevG[idx] * 0.86;
          const decayB = this.prevB[idx] * 0.86;
          const scanX = Math.sin(t * 1.35) * 0.42 + 0.5;
          const wave = Math.exp(-Math.pow((uvX - scanX) * 5.2, 2.0));
          const shimmer = 0.5 + 0.5 * Math.sin(uvX * 14.0 - t * 3.2 + h1 * 6.28);
          const spark = h2 > 0.86 ? (0.5 + 0.5 * Math.sin(t * 7.0 + h1 * 18.0)) * 0.35 : 0;
          const energy = (0.09 + wave * 0.48 + shimmer * 0.12 + spark) * vf;
          const cR = lerp(eR, mR, clamp01(wave * 0.85 + 0.15)) * energy + hR * Math.pow(wave, 3.0) * 0.32;
          const cG = lerp(eG, mG, clamp01(wave * 0.85 + 0.15)) * energy + hG * Math.pow(wave, 3.0) * 0.32;
          const cB = lerp(eB, mB, clamp01(wave * 0.85 + 0.15)) * energy + hB * Math.pow(wave, 3.0) * 0.32;
          this.curR[idx] = Math.min(decayR + cR * 0.35, 1.3);
          this.curG[idx] = Math.min(decayG + cG * 0.35, 1.3);
          this.curB[idx] = Math.min(decayB + cB * 0.35, 1.3);
          continue;
        }

        if (cfg.isOff) {
          const breathe = 0.05 + 0.03 * Math.sin(t * 1.8 + h1 * 6.28);
          const nearLeft = smoothstep(0.28, 0.0, uvX);
          const base = breathe * nearLeft * vf;
          this.curR[idx] = this.prevR[idx] * 0.82 + mR * base;
          this.curG[idx] = this.prevG[idx] * 0.82 + mG * base;
          this.curB[idx] = this.prevB[idx] * 0.82 + mB * base;
          continue;
        }

        const fadeMask = smoothstep(0.0, 0.24, uvX);
        const decayR = this.prevR[idx] * 0.88 * (0.35 + 0.65 * fadeMask);
        const decayG = this.prevG[idx] * 0.88 * (0.35 + 0.65 * fadeMask);
        const decayB = this.prevB[idx] * 0.88 * (0.35 + 0.65 * fadeMask);

        const intensity = smoothstep(0.0, 0.18, uSlider) * lerp(0.16, 1.0, Math.pow(uSlider, 0.55));
        const cellDelay = h1 * 0.75;
        const cellAge = Math.max(elapsed - cellDelay, 0.0);
        const ignited = cellAge > 0.001 ? 1.0 : 0.0;
        const cellSpd = 0.85 + h1 * 0.32;
        const eased = 1.0 - Math.pow(1.0 - clamp01(cellAge / 1.8), 3.0);
        const dist = eased * uSlider * cellSpd * ignited;
        const cellOff = (h1 - 0.5) * 0.05;
        const front = Math.max(uSlider - dist - cellOff, 0.01);
        const tail = Math.max(uSlider - front, 0.001);

        const inZ = uvX >= front - 0.004 && uvX <= uSlider + 0.006 ? 1.0 : 0.0;
        const dn = clamp01(Math.max(uSlider - uvX, 0.0) / tail);
        let bright = Math.pow(1.0 - dn, 0.62);
        bright = Math.max(bright, 0.06 * ignited) * inZ;
        bright *= 1.0 - smoothstep(0.92, 1.05, dn);

        const es = lerp(0.22, 0.56, Math.min(elapsed / 0.8, 1.0));
        const ts = lerp(0.85, 1.0, Math.min(elapsed / 1.2, 1.0)) * speedMul;

        const f1 = Math.sin(uvX * 28.0 + t * 14.0 * ts + h1 * 6.28);
        const f2 = Math.sin(uvX * 16.0 + t * 7.5 * ts + h1 * 3.14);
        const f3 = Math.sin(uvX * 48.0 + t * 23.0 * ts + h1 * 10.0);
        const flame = smoothstep(0.08, 0.92, (f1 + f2 * 0.5 + f3 * 0.25) * 0.35 + 0.5);

        const r1 = Math.sin(dn * 15.0 - t * 5.0 * ts + h1 * 3.0);
        const r2 = Math.sin(dn * 7.5 - t * 2.5 * ts + h1 * 5.0);
        let rhythm = smoothstep(-0.15, 0.55, r1) * (r2 * 0.5 + 0.5);
        rhythm = Math.pow(Math.max(rhythm, 0.0), 1.2);

        const avgSpd = dist / Math.max(cellAge, 0.001);
        const age = Math.max(cellAge - Math.max(uSlider - uvX, 0.0) / Math.max(avgSpd, 0.001), 0.0);
        const flash = Math.exp(-age * 3.4);

        const spRaw = t * (0.42 + h1 * 0.18) * speedMul + h1 * 7.0;
        const sp = spRaw - Math.floor(spRaw);
        const sX = uSlider - sp * tail;
        const sY = 0.5 + Math.sin(sp * 11.0 + h1 * 6.28) * 0.32;
        const spark = smoothstep(0.032, 0.0, Math.abs(uvX - sX))
          * smoothstep(0.24, 0.0, Math.abs(uvY - sY))
          * (1.0 - sp) * (1.0 - sp) * es;

        const twinklePhase = Math.sin(t * (3.2 + h2 * 5.0) * speedMul + h1 * 24.0);
        const starCell = (inZ > 0 && h2 > 0.78 && twinklePhase > 0.72)
          ? Math.pow((twinklePhase - 0.72) / 0.28, 1.8) * (0.35 + 0.65 * (1.0 - dn * 0.6)) * intensity
          : 0.0;

        let energy = bright * vf * (flame * 0.44 + rhythm * 0.38)
          + flash * bright * vf * 0.48
          + spark * 0.85 * inZ;
        energy *= es * intensity * boost;

        const edgeBase = Math.exp(-Math.pow((uvX - front) * 16.0, 2.0));
        const ef1 = Math.sin(uvX * 42.0 + t * 18.0 * ts + h1 * 6.28) * 0.5 + 0.5;
        const ef2 = Math.sin(uvX * 26.0 + t * 10.0 * ts + h1 * 3.14) * 0.5 + 0.5;
        const edge = edgeBase * (0.25 + ef1 * ef2 * 1.4) * 1.35 * intensity * es;

        const leadD = front - uvX;
        const leadZone = smoothstep(0.08, 0.0, leadD) * (leadD >= 0 ? 1.0 : 0.0) * vf;
        const leadF = Math.sin(leadD * 90.0 + t * 18.0 * ts + h2 * 6.28) * 0.5 + 0.5;
        const leadSpark = leadZone * (h2 > 0.6 ? 1.0 : 0.0) * leadF * intensity * es * 0.55;

        const total = energy + edge + leadSpark;
        const temp = 1.0 - dn;
        const hotMix = Math.pow(temp, 3.8);

        let cR = lerp(lerp(eR, mR, temp), hR, hotMix) * total + hR * starCell * 0.65;
        let cG = lerp(lerp(eG, mG, temp), hG, hotMix) * total + hG * starCell * 0.65;
        let cB = lerp(lerp(eB, mB, temp), hB, hotMix) * total + hB * starCell * 0.65;

        const pulse = Math.sin(t * 3.0 * speedMul) * 0.14 + 1.0;
        const core = Math.exp(-Math.pow((uvX - uSlider) * 14.0, 2.0));
        const aura = Math.exp(-Math.pow((uvX - uSlider) * 3.6, 2.0));
        cR += (hR * core * 1.55 * pulse + mR * aura * 0.16) * intensity * es * boost;
        cG += (hG * core * 1.55 * pulse + mG * aura * 0.16) * intensity * es * boost;
        cB += (hB * core * 1.55 * pulse + mB * aura * 0.16) * intensity * es * boost;

        const leftSoft = 0.25 + 0.75 * fadeMask;
        this.curR[idx] = Math.min(decayR + cR * leftSoft, 1.55);
        this.curG[idx] = Math.min(decayG + cG * leftSoft, 1.55);
        this.curB[idx] = Math.min(decayB + cB * leftSoft, 1.55);
      }
    }

    // Pass 2: Separable Bloom
    const w0 = 0.34, w1 = 0.24, w2 = 0.09;
    for (let r = 0; r < rows; r += 1) {
      const rowOff = r * cols;
      for (let c = 0; c < cols; c += 1) {
        let sr = 0, sg = 0, sb = 0;
        const add = (cc, weight) => {
          const k = rowOff + (cc < 0 ? 0 : (cc >= cols ? cols - 1 : cc));
          const rr = this.curR[k], gg = this.curG[k], bb = this.curB[k];
          if (rr * 0.2126 + gg * 0.7152 + bb * 0.0722 >= 0.24) {
            sr += rr * weight; sg += gg * weight; sb += bb * weight;
          }
        };
        add(c, w0); add(c - 1, w1); add(c + 1, w1); add(c - 2, w2); add(c + 2, w2);
        const i = rowOff + c;
        this.blurHR[i] = sr; this.blurHG[i] = sg; this.blurHB[i] = sb;
      }
    }
    for (let r = 0; r < rows; r += 1) {
      for (let c = 0; c < cols; c += 1) {
        let sr = 0, sg = 0, sb = 0;
        const addV = (rrIdx, weight) => {
          const k = (rrIdx < 0 ? 0 : (rrIdx >= rows ? rows - 1 : rrIdx)) * cols + c;
          sr += this.blurHR[k] * weight; sg += this.blurHG[k] * weight; sb += this.blurHB[k] * weight;
        };
        addV(r, 0.42); addV(r - 1, 0.29); addV(r + 1, 0.29);
        const i = r * cols + c;
        this.blurVR[i] = sr; this.blurVG[i] = sg; this.blurVB[i] = sb;
      }
    }

    this.prevR.set(this.curR);
    this.prevG.set(this.curG);
    this.prevB.set(this.curB);

    // Pass 3: Tone-mapped crisp pixel grid
    const ctx = this.ctx;
    ctx.clearRect(0, 0, w, h);
    const cellW = w / cols;
    const cellH = h / rows;
    const gap = Math.max(1, Math.round(Math.min(cellW, cellH) * 0.14));
    const drawW = Math.max(1, cellW - gap);
    const drawH = Math.max(1, cellH - gap);
    const radius = Math.min(2.0, drawW * 0.22);
    const clipPos = cfg.isAuto ? 1.05 : sliderRatio;

    for (let r = 0; r < rows; r += 1) {
      const py = r * cellH + gap * 0.5;
      for (let c = 0; c < cols; c += 1) {
        const uvX = (c + 0.5) / cols;
        const mask = cfg.isAuto ? 1.0 : (1.0 - smoothstep(clipPos - 0.015, clipPos + 0.025, uvX));
        const px = c * cellW + gap * 0.5;

        if (mask <= 0.005) {
          ctx.fillStyle = 'rgba(148, 163, 184, 0.05)';
          ctx.fillRect(px, py, drawW, drawH);
          continue;
        }

        const i = r * cols + c;
        const sR = this.curR[i], sG = this.curG[i], sB = this.curB[i];
        const gR = this.blurVR[i], gG = this.blurVG[i], gB = this.blurVB[i];
        const outR = (1.0 - Math.exp(-(sR + gR * 1.15 + sR * gR * 0.35) * 1.25)) * mask;
        const outG = (1.0 - Math.exp(-(sG + gG * 1.15 + sG * gG * 0.35) * 1.25)) * mask;
        const outB = (1.0 - Math.exp(-(sB + gB * 1.15 + sB * gB * 0.35) * 1.25)) * mask;

        if (outR * 0.299 + outG * 0.587 + outB * 0.114 < 0.02) {
          ctx.fillStyle = 'rgba(148, 163, 184, 0.055)';
          ctx.fillRect(px, py, drawW, drawH);
          continue;
        }

        ctx.fillStyle = `rgb(${Math.min(255, Math.round(outR * 255))},${Math.min(255, Math.round(outG * 255))},${Math.min(255, Math.round(outB * 255))})`;
        if (radius > 0.8 && ctx.roundRect) {
          ctx.beginPath();
          ctx.roundRect(px, py, drawW, drawH, radius);
          ctx.fill();
        } else {
          ctx.fillRect(px, py, drawW, drawH);
        }
      }
    }
  }
}

export function initEffortEnergySlider() {
  const widget = document.getElementById('effortEnergyWidget');
  const trackEl = document.getElementById('effortTrack');
  const ticksEl = document.getElementById('effortTicks');
  const dotsEl = document.getElementById('effortDots');
  const canvasEl = document.getElementById('effortCanvas');
  const lightEl = document.getElementById('effortLight');
  const thumbEl = document.getElementById('effortThumb');
  const statusWrapEl = document.getElementById('effortStatusWrap');
  const statusZhEl = document.getElementById('effortStatusZh');
  const statusEnEl = document.getElementById('effortStatusEn');
  const autoBtnEl = document.getElementById('effortAutoBtn');
  const descEl = document.getElementById('effortDesc');
  const wireTagEl = document.getElementById('effortTokenTag');

  if (!widget || !trackEl || !canvasEl) return;

  const THUMB_W = 26;
  const engine = new PixelEnergyEngine(canvasEl, 56, 6);
  const prefersReduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  const state = {
    effortId: 'High',
    dragging: false,
    rawPos: 4 / 6,
    displayPos: 4 / 6,
    snapTarget: 4 / 6,
    snapVel: 0,
    lastEffortKey: '',
    inView: true
  };

  function posCss(ratio) {
    const half = THUMB_W / 2;
    return `calc(${half}px + ${ratio.toFixed(5)} * (100% - ${THUMB_W}px))`;
  }

  function updateThumbDom(ratio) {
    const css = posCss(ratio);
    thumbEl.style.left = css;
    lightEl.style.left = css;
  }

  function getEffortObj() {
    return ALL_EFFORTS.find((x) => x.id === state.effortId) || ALL_EFFORTS[5];
  }

  function clientXToRatio(clientX) {
    const rect = trackEl.getBoundingClientRect();
    const usable = Math.max(1, rect.width - THUMB_W);
    return clamp01((clientX - rect.left - THUMB_W / 2) / usable);
  }

  function ratioToLevel(ratio) {
    const idx = Math.round(ratio * (MANUAL_EFFORTS.length - 1));
    return { level: MANUAL_EFFORTS[idx], idx, snappedRatio: idx / (MANUAL_EFFORTS.length - 1) };
  }

  function syncUi(snapNow = false) {
    const effort = getEffortObj();
    const isAuto = effort.id === 'Default';

    if (autoBtnEl) autoBtnEl.classList.toggle('is-active', isAuto);
    trackEl.classList.toggle('is-auto', isAuto);

    if (!state.dragging) {
      if (isAuto) {
        state.snapTarget = 0.5;
      } else {
        const idx = Math.max(0, MANUAL_EFFORTS.findIndex((x) => x.id === effort.id));
        state.snapTarget = idx / (MANUAL_EFFORTS.length - 1);
      }
      if (snapNow) {
        state.displayPos = state.snapTarget;
        state.rawPos = state.snapTarget;
        state.snapVel = 0;
      }
    }

    if (state.lastEffortKey !== effort.id) {
      state.lastEffortKey = effort.id;
      if (statusZhEl) statusZhEl.textContent = effort.zh;
      if (statusEnEl) statusEnEl.textContent = effort.en;
      if (statusWrapEl) {
        statusWrapEl.classList.remove('is-pop');
        void statusWrapEl.offsetWidth;
        statusWrapEl.classList.add('is-pop');
      }
    }

    if (statusZhEl) statusZhEl.style.color = effort.text;
    if (statusEnEl) statusEnEl.style.color = effort.text;
    if (descEl) {
      descEl.textContent = effort.desc;
      descEl.style.color = effort.text;
    }
    if (wireTagEl) {
      wireTagEl.textContent = effort.wire ? `reasoning_effort = "${effort.wire}"` : 'reasoning_effort = (自适应)';
    }

    widget.style.setProperty('--tier-color', effort.text);
    widget.style.setProperty('--tier-glow', effort.glowHex);
    trackEl.style.setProperty('--thumb-ring', `${effort.glowHex}88`);
    trackEl.style.setProperty('--thumb-halo', `${effort.glowHex}48`);
    trackEl.style.setProperty('--thumb-halo-strong', `${effort.glowHex}aa`);
    trackEl.style.setProperty('--thumb-core', effort.glowHex);
    lightEl.style.background = `radial-gradient(circle, ${effort.glowHex}56 0%, ${effort.glowHex}18 35%, transparent 70%)`;

    ticksEl.querySelectorAll('.effort-tick').forEach((el) => {
      el.classList.toggle('is-active', !isAuto && el.dataset.effortId === effort.id);
    });
    dotsEl.querySelectorAll('.effort-dot').forEach((el) => {
      el.classList.toggle('is-active', !isAuto && el.dataset.effortId === effort.id);
    });

    updateThumbDom(state.displayPos);
  }

  function selectEffort(id, snap = true) {
    state.effortId = id;
    syncUi(false);
    if (snap && !state.dragging) {
      // let spring carry displayPos smoothly to snapTarget
    }
  }

  function stepEffort(dir) {
    const curIdx = MANUAL_EFFORTS.findIndex((x) => x.id === state.effortId);
    const nextIdx = curIdx < 0
      ? (dir > 0 ? 3 : 2)
      : Math.max(0, Math.min(MANUAL_EFFORTS.length - 1, curIdx + dir));
    selectEffort(MANUAL_EFFORTS[nextIdx].id, true);
  }

  // Build ticks & dots aligned to thumb center travel
  MANUAL_EFFORTS.forEach((lv, idx) => {
    const ratio = idx / (MANUAL_EFFORTS.length - 1);
    const left = posCss(ratio);

    const lbl = document.createElement('button');
    lbl.type = 'button';
    lbl.className = 'effort-tick';
    lbl.style.left = left;
    lbl.textContent = lv.tickZh;
    lbl.dataset.effortId = lv.id;
    lbl.addEventListener('click', () => selectEffort(lv.id, true));
    ticksEl.appendChild(lbl);

    const dot = document.createElement('span');
    dot.className = 'effort-dot';
    dot.style.left = left;
    dot.dataset.effortId = lv.id;
    dotsEl.appendChild(dot);
  });

  // Pointer drag + wheel + keyboard
  trackEl.addEventListener('pointerdown', (e) => {
    e.preventDefault();
    trackEl.focus();
    state.dragging = true;
    trackEl.classList.add('is-dragging');
    trackEl.setPointerCapture(e.pointerId);
    const ratio = clientXToRatio(e.clientX);
    state.rawPos = ratio;
    state.displayPos = ratio;
    state.snapTarget = ratio;
    const { level } = ratioToLevel(ratio);
    state.effortId = level.id;
    syncUi(false);
    updateThumbDom(ratio);
  });

  trackEl.addEventListener('pointermove', (e) => {
    if (!state.dragging) return;
    const ratio = clientXToRatio(e.clientX);
    state.rawPos = ratio;
    state.displayPos = ratio;
    state.snapTarget = ratio;
    const { level } = ratioToLevel(ratio);
    if (level.id !== state.effortId) {
      state.effortId = level.id;
      syncUi(false);
    }
    updateThumbDom(ratio);
  });

  const endDrag = () => {
    if (!state.dragging) return;
    state.dragging = false;
    trackEl.classList.remove('is-dragging');
    const { level, snappedRatio } = ratioToLevel(state.rawPos);
    state.snapTarget = snappedRatio;
    state.effortId = level.id;
    syncUi(false);
  };
  trackEl.addEventListener('pointerup', endDrag);
  trackEl.addEventListener('pointercancel', endDrag);

  trackEl.addEventListener('wheel', (e) => {
    e.preventDefault();
    stepEffort(e.deltaY < 0 ? 1 : -1);
  }, { passive: false });

  trackEl.addEventListener('keydown', (e) => {
    if (e.key === 'ArrowRight' || e.key === 'ArrowUp') { e.preventDefault(); stepEffort(1); }
    else if (e.key === 'ArrowLeft' || e.key === 'ArrowDown') { e.preventDefault(); stepEffort(-1); }
  });

  if (autoBtnEl) {
    autoBtnEl.addEventListener('click', () => {
      selectEffort(state.effortId === 'Default' ? 'High' : 'Default', true);
    });
  }

  if (window.IntersectionObserver) {
    const io = new IntersectionObserver((entries) => {
      state.inView = entries[0]?.isIntersecting ?? true;
    }, { threshold: 0.05 });
    io.observe(widget);
  }

  syncUi(true);

  let lastTs = performance.now();
  function loop(now) {
    const dt = Math.min(0.05, Math.max(0.004, (now - lastTs) / 1000));
    lastTs = now;

    if (state.inView && !document.hidden) {
      if (!state.dragging) {
        const diff = state.snapTarget - state.displayPos;
        if (Math.abs(diff) > 0.0005 || Math.abs(state.snapVel) > 0.001) {
          const acc = diff * 240 - state.snapVel * 20;
          state.snapVel += acc * dt;
          state.displayPos = clamp01(state.displayPos + state.snapVel * dt);
          updateThumbDom(state.displayPos);
        } else {
          state.displayPos = state.snapTarget;
          state.snapVel = 0;
        }
      }

      const effort = getEffortObj();
      engine.render(now, dt, state.displayPos, {
        ember: effort.ember,
        mid: effort.mid,
        hot: effort.hot,
        isAuto: effort.id === 'Default',
        isOff: effort.id === 'None',
        isMax: effort.id === 'Max' || effort.id === 'XHigh',
        dragging: state.dragging
      });
    }

    if (!prefersReduced) requestAnimationFrame(loop);
  }

  // Paint initial frame immediately, then animate
  engine.render(performance.now(), 0.016, state.displayPos, {
    ember: getEffortObj().ember,
    mid: getEffortObj().mid,
    hot: getEffortObj().hot,
    isAuto: false,
    isOff: false,
    isMax: false,
    dragging: false
  });
  if (!prefersReduced) requestAnimationFrame(loop);
}

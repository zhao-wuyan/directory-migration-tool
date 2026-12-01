#!/usr/bin/env node
/**
 * Fetches the latest published GitHub Release for ShiftSpaceTool and writes
 * a static, firewall-friendly website/release.json consumed by the official site.
 */

import fs from 'node:fs';
import path from 'node:path';

const REPO = process.env.GITHUB_REPOSITORY || 'zhao-wuyan/ShiftSpaceTool';
const TOKEN = process.env.GH_TOKEN || process.env.GITHUB_TOKEN || '';
const OUTPUT_PATH = path.resolve(process.cwd(), 'website/release.json');
const ATOMGIT_RELEASES_URL = 'https://atomgit.com/zhao-wuyan/ShiftSpaceTool/releases';

function formatBytesMB(bytes) {
  if (!Number.isFinite(bytes) || bytes <= 0) return '';
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

function formatDateYMD(isoStr) {
  if (!isoStr) return '';
  const d = new Date(isoStr);
  if (Number.isNaN(d.getTime())) return '';
  // Format in Asia/Shanghai (UTC+8) to match Chinese changelog dates
  const utc8 = new Date(d.getTime() + 8 * 60 * 60 * 1000);
  return utc8.toISOString().slice(0, 10);
}

function cleanInlineMarkdown(text) {
  return String(text || '')
    .replace(/`([^`]+)`/g, '$1')
    .replace(/\*\*([^*]+)\*\*/g, '$1')
    .replace(/\[([^\]]+)\]\([^)]+\)/g, '$1')
    .replace(/\s+/g, ' ')
    .trim();
}

function truncateText(text, maxLen = 74) {
  if (text.length <= maxLen) return text;
  const cut = text.slice(0, maxLen);
  const stopIdx = Math.max(cut.lastIndexOf('。'), cut.lastIndexOf('；'), cut.lastIndexOf('，'));
  if (stopIdx >= Math.floor(maxLen * 0.5)) {
    return `${cut.slice(0, stopIdx)}。`;
  }
  return `${cut.replace(/[（(][^)）]*$/, '').trimEnd()}…`;
}

function parseHighlights(markdownBody) {
  if (!markdownBody) return [];
  const lines = String(markdownBody).split(/\r?\n/);
  const sectionFirstBullets = [];
  const allBullets = [];
  let sawBulletInSection = false;

  for (const rawLine of lines) {
    const line = rawLine.trim();
    if (/^###\s+/.test(line)) {
      sawBulletInSection = false;
      continue;
    }
    const bulletMatch = line.match(/^[-*]\s+\*\*([^*]+)\*\*[：:]\s*(.+)$/);
    if (bulletMatch) {
      const item = {
        title: cleanInlineMarkdown(bulletMatch[1]),
        detail: truncateText(cleanInlineMarkdown(bulletMatch[2]), 74)
      };
      allBullets.push(item);
      if (!sawBulletInSection) {
        sectionFirstBullets.push(item);
        sawBulletInSection = true;
      }
    }
  }

  const picked = [...sectionFirstBullets];
  for (const item of allBullets) {
    if (picked.length >= 4) break;
    if (!picked.some((p) => p.title === item.title)) picked.push(item);
  }
  return picked.slice(0, 4);
}

function pickAsset(assets, predicate) {
  const found = (assets || []).find(predicate);
  if (!found) return null;
  return {
    name: found.name,
    sizeBytes: found.size,
    sizeLabel: formatBytesMB(found.size),
    downloadUrl: found.browser_download_url
  };
}

async function main() {
  const headers = {
    Accept: 'application/vnd.github+json',
    'User-Agent': 'ShiftSpaceTool-Website-Builder'
  };
  if (TOKEN) {
    headers.Authorization = `Bearer ${TOKEN}`;
  }

  const apiUrl = `https://api.github.com/repos/${REPO}/releases/latest`;
  const resp = await fetch(apiUrl, { headers });
  if (!resp.ok) {
    const body = await resp.text().catch(() => '');
    throw new Error(`GitHub API ${resp.status} for ${apiUrl}: ${body.slice(0, 200)}`);
  }

  const rel = await resp.json();
  const assets = Array.isArray(rel.assets) ? rel.assets : [];

  const fullAsset = pickAsset(
    assets,
    (a) => /\.exe$/i.test(a.name) && !/-lite\.exe$/i.test(a.name) && !/-debug\.exe$/i.test(a.name)
  );
  const liteAsset = pickAsset(assets, (a) => /-lite\.exe$/i.test(a.name));

  const payload = {
    repo: REPO,
    version: rel.tag_name,
    name: rel.name || rel.tag_name,
    publishedAt: rel.published_at || '',
    publishedDate: formatDateYMD(rel.published_at),
    htmlUrl: rel.html_url || `https://github.com/${REPO}/releases/latest`,
    atomgitUrl: ATOMGIT_RELEASES_URL,
    fullAsset,
    liteAsset,
    highlights: parseHighlights(rel.body),
    generatedAt: new Date().toISOString()
  };

  fs.mkdirSync(path.dirname(OUTPUT_PATH), { recursive: true });
  fs.writeFileSync(OUTPUT_PATH, `${JSON.stringify(payload, null, 2)}\n`, 'utf8');
  console.log(
    `Generated website/release.json for ${payload.version} (${payload.publishedDate}) — full: ${fullAsset?.sizeLabel || 'n/a'}, lite: ${liteAsset?.sizeLabel || 'n/a'}, highlights: ${payload.highlights.length}`
  );
}

main().catch((err) => {
  console.warn(`Warning: failed to refresh website/release.json (${err.message})`);
  if (fs.existsSync(OUTPUT_PATH)) {
    console.warn('Keeping existing website/release.json as fallback.');
    process.exit(0);
  }
  process.exit(1);
});

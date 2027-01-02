#!/usr/bin/env node
// generate-store-screenshots.mjs — optional marketing frames for the README, website and hero art (v2.1, spec §6.5).
//
// The Microsoft Store requires REAL app screenshots (see store/screenshots/README.md and
// scripts/capture-store-screenshots.ps1). This script only renders renderer-only scenes (diagram, visual diff
// overlay, lint hotspots) from the deterministic sample workspace in store/screenshots/scenes with the bundled
// MermaidDiagramApp/Assets/mermaid.min.js, at exactly 1920x1080, into store/screenshots/generated/.
//
// Node >= 22, no npm dependencies: drives a headless Chrome/Edge through the DevTools protocol (built-in WebSocket),
// the same helper style as generate-store-assets.mjs. Pages are file:// with a strict CSP; DNS is mapped to nothing,
// so the browser never reaches the network.
//
// Usage:
//   node scripts/generate-store-screenshots.mjs                # render every frame
//   node scripts/generate-store-screenshots.mjs --check        # verify only: every frame exists at 1920x1080
//   node scripts/generate-store-screenshots.mjs --browser "/usr/bin/google-chrome"

import { spawn } from 'node:child_process';
import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const scenesDir = path.join(repoRoot, 'store', 'screenshots', 'scenes');
const outDir = path.join(repoRoot, 'store', 'screenshots', 'generated');
const mermaidJs = path.join(repoRoot, 'MermaidDiagramApp', 'Assets', 'mermaid.min.js');
const WIDTH = 1920;
const HEIGHT = 1080;

/** Frames: file name, caption, theme, and how to build the diagram from the scene files. */
export const FRAMES = [
  { out: 'hero-architecture.png', caption: 'Architecture diagrams that stay in sync with your docs', theme: 'default', scene: 'architecture.md', diagram: 0 },
  { out: 'hero-payments-dark.png', caption: 'Dark theme, live preview, offline', theme: 'dark', scene: 'payments.mmd', diagram: 0 },
  { out: 'hero-visual-diff.png', caption: 'Visual diff: see exactly what changed', theme: 'default', scene: 'payments.mmd', diagram: 0, diff: true,
    marks: { Manual: 'added', Receipt: 'added', Risk: 'modified' } },
  { out: 'hero-lint.png', caption: 'Architecture linter with a health score', theme: 'default', scene: 'architecture.md', diagram: 0, lint: true,
    marks: { Orders: 'warn', Payments: 'error', Ledger: 'error' } },
];

export function readPngSize(buffer) {
  const signature = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
  if (buffer.length < 24 || signature.some((b, i) => buffer[i] !== b)) return null;
  return { width: buffer.readUInt32BE(16), height: buffer.readUInt32BE(20) };
}

function extractDiagram(file, index) {
  const text = readFileSync(path.join(scenesDir, file), 'utf8').replace(/\r\n/g, '\n');
  if (file.endsWith('.mmd')) return text;
  const blocks = [...text.matchAll(/```mermaid\n([\s\S]*?)```/g)].map(m => m[1]);
  return blocks[index] ?? blocks[0] ?? 'flowchart LR\n  A --> B';
}

function escapeHtml(s) {
  return s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
}

function pageHtml(frame, code) {
  const dark = frame.theme === 'dark';
  const style = `html,body{margin:0;width:${WIDTH}px;height:${HEIGHT}px;overflow:hidden;font-family:'Segoe UI',system-ui,sans-serif;` +
    `background:${dark ? '#0d1117' : '#f6f8fa'};color:${dark ? '#e6edf3' : '#1f2328'}}` +
    `h1{font-size:44px;font-weight:600;margin:56px 80px 24px}#stage{margin:0 80px;height:860px;display:flex;align-items:center;justify-content:center}` +
    `#stage svg{max-width:100%;max-height:100%}` +
    `.added{outline:3px solid #1a7f37}.badge{position:absolute;right:96px;top:64px;padding:8px 16px;border-radius:999px;font-size:24px;` +
    `background:${dark ? '#161b22' : '#ffffff'};border:2px solid ${dark ? '#30363d' : '#d0d7de'}}`;
  const badge = frame.lint ? '<div class="badge">Health B · 84</div>' : frame.diff ? '<div class="badge">+2 added · −1 removed · ~1 modified</div>' : '';
  return `<!DOCTYPE html><html lang="en"><head><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'self' 'unsafe-inline'; style-src 'unsafe-inline'; img-src data:">
<style>${style}</style><script src="mermaid.min.js"></script></head><body>
<h1>${escapeHtml(frame.caption)}</h1>${badge}<div id="stage"></div>
<script type="application/json" id="job">${JSON.stringify({ code, theme: frame.theme, marks: frame.marks || {} }).replace(/</g, '\\u003c')}</script>
<script>
(async function () {
  const job = JSON.parse(document.getElementById('job').textContent);
  window.mermaid.initialize({ startOnLoad: false, securityLevel: 'strict', theme: job.theme });
  const r = await window.mermaid.render('frame', job.code);
  const doc = new DOMParser().parseFromString(r.svg, 'image/svg+xml');
  const svg = document.getElementById('stage').appendChild(document.importNode(doc.documentElement, true));
  // Highlight the sample's changed / offending nodes the way the app does (Primer palette, dashed for errors).
  const colours = { added: '#1a7f37', modified: '#9a6700', removed: '#cf222e', warn: '#9a6700', error: '#cf222e' };
  for (const [id, kind] of Object.entries(job.marks || {})) {
    const node = [...svg.querySelectorAll('[data-ast^="n:"], g.node')].find(g =>
      g.getAttribute('data-ast') === 'n:' + id || g.getAttribute('data-id') === id || new RegExp('(^|-)flowchart-' + id + '-\\d+$').test(g.id));
    if (!node) continue;
    for (const shape of node.querySelectorAll('rect, polygon, path, circle')) {
      shape.style.stroke = colours[kind] || colours.modified;
      shape.style.strokeWidth = '4px';
      if (kind === 'error') shape.style.strokeDasharray = '8 4';
    }
  }
  document.title = 'done';
})();
</script></body></html>`;
}

function findBrowser(explicit) {
  if (explicit) return explicit;
  const candidates = process.platform === 'win32'
    ? [
        path.join(process.env['ProgramFiles(x86)'] ?? 'C:\\Program Files (x86)', 'Microsoft', 'Edge', 'Application', 'msedge.exe'),
        path.join(process.env.ProgramFiles ?? 'C:\\Program Files', 'Google', 'Chrome', 'Application', 'chrome.exe'),
      ]
    : process.platform === 'darwin'
      ? ['/Applications/Google Chrome.app/Contents/MacOS/Google Chrome', '/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge']
      : ['/usr/bin/google-chrome', '/usr/bin/google-chrome-stable', '/usr/bin/chromium', '/usr/bin/chromium-browser', '/usr/bin/microsoft-edge'];
  const found = candidates.find(c => existsSync(c));
  if (!found) throw new Error('No Chrome/Edge found; pass --browser <path>');
  return found;
}

async function launchBrowser(executable) {
  const profile = mkdtempSync(path.join(tmpdir(), 'md-store-shots-'));
  const args = ['--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check', '--hide-scrollbars',
    '--host-resolver-rules=MAP * ~NOTFOUND', '--remote-debugging-port=0', `--user-data-dir=${profile}`, 'about:blank'];
  if (process.platform === 'linux') args.unshift('--no-sandbox');
  const child = spawn(executable, args, { stdio: ['ignore', 'ignore', 'pipe'] });
  const endpoint = await new Promise((resolve, reject) => {
    let text = '';
    const timer = setTimeout(() => reject(new Error('browser did not report a DevTools endpoint')), 20000);
    child.stderr.on('data', chunk => {
      text += chunk;
      const match = /DevTools listening on (ws:\/\/\S+)/.exec(text);
      if (match) { clearTimeout(timer); resolve(match[1]); }
    });
    child.on('exit', code => { clearTimeout(timer); reject(new Error(`browser exited (${code})`)); });
  });
  const ws = new WebSocket(endpoint);
  await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = reject; });
  let nextId = 1;
  const pending = new Map();
  ws.onmessage = event => {
    const msg = JSON.parse(typeof event.data === 'string' ? event.data : event.data.toString());
    if (msg.id && pending.has(msg.id)) {
      const { resolve, reject } = pending.get(msg.id);
      pending.delete(msg.id);
      if (msg.error) reject(new Error(msg.error.message)); else resolve(msg.result);
    }
  };
  const send = (method, params = {}, sessionId) => new Promise((resolve, reject) => {
    const id = nextId++;
    pending.set(id, { resolve, reject });
    ws.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) }));
  });
  const close = async () => {
    try { await send('Browser.close'); } catch { /* already gone */ }
    ws.close();
    child.kill();
    await new Promise(r => setTimeout(r, 300));
    try { rmSync(profile, { recursive: true, force: true }); } catch { /* best effort */ }
  };
  return { send, close };
}

async function render(options) {
  const browser = await launchBrowser(findBrowser(options.browser));
  const work = mkdtempSync(path.join(tmpdir(), 'md-store-frames-'));
  try {
    copyFileSync(mermaidJs, path.join(work, 'mermaid.min.js'));
    mkdirSync(outDir, { recursive: true });
    const { targetId } = await browser.send('Target.createTarget', { url: 'about:blank' });
    const { sessionId } = await browser.send('Target.attachToTarget', { targetId, flatten: true });
    await browser.send('Emulation.setDeviceMetricsOverride', { width: WIDTH, height: HEIGHT, deviceScaleFactor: 1, mobile: false }, sessionId);
    for (const frame of FRAMES) {
      const page = path.join(work, frame.out.replace(/\.png$/, '.html'));
      writeFileSync(page, pageHtml(frame, extractDiagram(frame.scene, frame.diagram)));
      await browser.send('Page.navigate', { url: pathToFileURL(page).href }, sessionId);
      let done = false;
      for (let i = 0; i < 100 && !done; i++) {
        await new Promise(r => setTimeout(r, 100));
        const { result } = await browser.send('Runtime.evaluate', { expression: 'document.title', returnByValue: true }, sessionId);
        done = result.value === 'done';
      }
      if (!done) throw new Error(`frame did not render: ${frame.out}`);
      const { data } = await browser.send('Page.captureScreenshot', { format: 'png', clip: { x: 0, y: 0, width: WIDTH, height: HEIGHT, scale: 1 } }, sessionId);
      writeFileSync(path.join(outDir, frame.out), Buffer.from(data, 'base64'));
      console.log(`  ${path.relative(repoRoot, path.join(outDir, frame.out))}`);
    }
  } finally {
    await browser.close();
    rmSync(work, { recursive: true, force: true });
  }
}

function check() {
  const problems = [];
  for (const frame of FRAMES) {
    const file = path.join(outDir, frame.out);
    if (!existsSync(file)) { problems.push(`missing: ${frame.out}`); continue; }
    const size = readPngSize(readFileSync(file));
    if (!size || size.width !== WIDTH || size.height !== HEIGHT) problems.push(`wrong size: ${frame.out}`);
  }
  for (const p of problems) console.error(`  ${p}`);
  console.log(problems.length === 0 ? `Generated frames OK (${FRAMES.length})` : `${problems.length} frame problem(s)`);
  return problems.length === 0;
}

function parseArgs(argv) {
  const options = { check: false, browser: null };
  for (let i = 0; i < argv.length; i++) {
    if (argv[i] === '--check') options.check = true;
    else if (argv[i] === '--browser') options.browser = argv[++i];
    else throw new Error(`unknown argument: ${argv[i]}`);
  }
  return options;
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const options = parseArgs(process.argv.slice(2));
  if (options.check) process.exit(check() ? 0 : 1);
  render(options).then(() => console.log('Done.'), err => { console.error(err.message); process.exit(1); });
}

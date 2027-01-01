#!/usr/bin/env node
// generate-store-assets.mjs — renders every Microsoft Store / MSIX image of Mermaid Diagram (v1.9, spec §6.4)
// from the vector masters in MermaidDiagramApp/Assets/Branding/*.svg at exact pixel sizes, plus the
// multi-size app.ico and the Store listing images in docs/store/.
//
// Node >= 22, no npm dependencies: drives a headless Chrome/Edge through the DevTools protocol
// (built-in WebSocket), transparent page background, Page.captureScreenshot at deviceScaleFactor 1.
// The generated PNGs are committed, so builds never need Node.
//
// Usage:
//   node scripts/generate-store-assets.mjs                 # render everything
//   node scripts/generate-store-assets.mjs --check         # verify only: every file exists at its exact size (used by build-msix.ps1)
//   node scripts/generate-store-assets.mjs --browser "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"
//   node scripts/generate-store-assets.mjs --background "#0EA5E9"   # opaque tiles if Partner Center ever rejects transparency (R13)

import { spawn } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, unlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const assetsDir = path.join(repoRoot, 'MermaidDiagramApp', 'Assets');
const brandingDir = path.join(assetsDir, 'Branding');
const storeListingDir = path.join(repoRoot, 'docs', 'store');
const icoPath = path.join(repoRoot, 'MermaidDiagramApp', 'app.ico');

const SCALES = [100, 125, 150, 200, 400];
const ICO_SIZES = [16, 20, 24, 32, 40, 48, 64, 256];
const LISTING_BACKGROUND = '#E0F2FE';

// Files that must not exist any more: an unqualified StoreLogo.png next to scale-* variants is a duplicate PRI
// candidate, LockScreenLogo is not referenced, and the old art had wrong sizes.
export const OBSOLETE = ['StoreLogo.png', 'LockScreenLogo.scale-200.png', 'Square44x44Logo.png', 'Square150x150Logo.png',
  'Wide310x150Logo.png', 'SplashScreen.png', 'SmallTile.png', 'LargeTile.png'];

/**
 * One job per PNG. art = master SVG; box = fraction of the canvas the art occupies (centred);
 * dy = vertical offset as a fraction of the height (tiles leave room for the name); small = hide fine detail.
 */
function buildJobs() {
  const jobs = [];
  const add = (dir, file, w, h, art, opts = {}) => jobs.push({ out: path.join(dir, file), w, h, art, box: 1, dy: 0, ...opts });
  const round = (base, scale) => Math.round(base * scale / 100);

  for (const s of SCALES) {
    add(assetsDir, `StoreLogo.scale-${s}.png`, round(50, s), round(50, s), 'AppLogo.svg', { small: round(50, s) <= 24 });
    add(assetsDir, `Square44x44Logo.scale-${s}.png`, round(44, s), round(44, s), 'AppLogo.svg', { small: round(44, s) <= 24 });
    add(assetsDir, `SmallTile.scale-${s}.png`, round(71, s), round(71, s), 'AppLogo.svg', { box: 0.7, tile: true });
    add(assetsDir, `Square150x150Logo.scale-${s}.png`, round(150, s), round(150, s), 'AppLogo.svg', { box: 0.6, dy: -0.06, tile: true });
    add(assetsDir, `Wide310x150Logo.scale-${s}.png`, round(310, s), round(150, s), 'AppLogoWide.svg', { tile: true });
    add(assetsDir, `LargeTile.scale-${s}.png`, round(310, s), round(310, s), 'AppLogo.svg', { box: 0.5, dy: -0.05, tile: true });
    add(assetsDir, `SplashScreen.scale-${s}.png`, round(620, s), round(300, s), 'SplashArt.svg');
  }
  for (const t of [16, 24, 32, 48, 256]) {
    add(assetsDir, `Square44x44Logo.targetsize-${t}.png`, t, t, 'AppLogo.svg', { small: t <= 24 });
    add(assetsDir, `Square44x44Logo.targetsize-${t}_altform-unplated.png`, t, t, 'AppLogo.svg', { small: t <= 24 });
    // Light taskbar: no white sticker halo, dark outline only.
    add(assetsDir, `Square44x44Logo.targetsize-${t}_altform-lightunplated.png`, t, t, 'AppLogo.svg', { small: t <= 24, light: true });
  }
  const fileIcons = path.join(assetsDir, 'FileIcons');
  for (const [name, art] of [['MermaidFile', 'FileMermaid.svg'], ['MarkdownFile', 'FileMarkdown.svg'], ['DrawioFile', 'FileDrawio.svg']]) {
    for (const t of [16, 32, 48, 256]) add(fileIcons, `${name}.targetsize-${t}.png`, t, t, art, { small: t <= 16 });
  }
  // Store listing images (uploaded to Partner Center, not packaged).
  add(storeListingDir, 'StoreLogo-300.png', 300, 300, 'AppLogo.svg');
  add(storeListingDir, 'BoxArt-1080.png', 1080, 1080, 'AppLogo.svg', { box: 0.62, background: LISTING_BACKGROUND });
  add(storeListingDir, 'BoxArt-2160.png', 2160, 2160, 'AppLogo.svg', { box: 0.62, background: LISTING_BACKGROUND });
  return jobs;
}

// ---------------------------------------------------------------- PNG / ICO helpers

export function readPngSize(buffer) {
  const signature = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
  if (buffer.length < 24 || signature.some((b, i) => buffer[i] !== b)) return null;
  if (buffer.toString('ascii', 12, 16) !== 'IHDR') return null;
  return { width: buffer.readUInt32BE(16), height: buffer.readUInt32BE(20) };
}

function buildIco(pngs) {
  const header = Buffer.alloc(6 + 16 * pngs.length);
  header.writeUInt16LE(0, 0);
  header.writeUInt16LE(1, 2);
  header.writeUInt16LE(pngs.length, 4);
  let offset = header.length;
  pngs.forEach(({ size, data }, i) => {
    const e = 6 + 16 * i;
    header.writeUInt8(size >= 256 ? 0 : size, e);
    header.writeUInt8(size >= 256 ? 0 : size, e + 1);
    header.writeUInt8(0, e + 2);
    header.writeUInt8(0, e + 3);
    header.writeUInt16LE(1, e + 4);
    header.writeUInt16LE(32, e + 6);
    header.writeUInt32LE(data.length, e + 8);
    header.writeUInt32LE(offset, e + 12);
    offset += data.length;
  });
  return Buffer.concat([header, ...pngs.map(p => p.data)]);
}

export function readIcoSizes(buffer) {
  if (buffer.length < 6 || buffer.readUInt16LE(0) !== 0 || buffer.readUInt16LE(2) !== 1) return null;
  const count = buffer.readUInt16LE(4);
  const sizes = [];
  for (let i = 0; i < count; i++) {
    const w = buffer.readUInt8(6 + 16 * i);
    sizes.push(w === 0 ? 256 : w);
  }
  return sizes;
}

// ---------------------------------------------------------------- check mode

function check(jobs) {
  const problems = [];
  for (const job of jobs) {
    const rel = path.relative(repoRoot, job.out);
    if (!existsSync(job.out)) { problems.push(`missing: ${rel}`); continue; }
    const size = readPngSize(readFileSync(job.out));
    if (!size) problems.push(`not a PNG: ${rel}`);
    else if (size.width !== job.w || size.height !== job.h) problems.push(`wrong size: ${rel} is ${size.width}x${size.height}, expected ${job.w}x${job.h}`);
  }
  for (const name of OBSOLETE) {
    if (existsSync(path.join(assetsDir, name))) problems.push(`obsolete file still present: MermaidDiagramApp/Assets/${name}`);
  }
  const ico = existsSync(icoPath) ? readIcoSizes(readFileSync(icoPath)) : null;
  if (!ico) problems.push('app.ico missing or invalid');
  else if (ico.join(',') !== ICO_SIZES.join(',')) problems.push(`app.ico sizes ${ico.join(',')} != ${ICO_SIZES.join(',')}`);
  for (const p of problems) console.error(`  ${p}`);
  console.log(problems.length === 0 ? `Store assets OK (${jobs.length} PNGs + app.ico)` : `${problems.length} Store asset problem(s)`);
  return problems.length === 0;
}

// ---------------------------------------------------------------- browser (CDP)

function findBrowser(explicit) {
  if (explicit) return explicit;
  const candidates = process.platform === 'win32'
    ? [
        path.join(process.env['ProgramFiles(x86)'] ?? 'C:\\Program Files (x86)', 'Microsoft', 'Edge', 'Application', 'msedge.exe'),
        path.join(process.env.ProgramFiles ?? 'C:\\Program Files', 'Microsoft', 'Edge', 'Application', 'msedge.exe'),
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
  const profile = mkdtempSync(path.join(tmpdir(), 'md-store-assets-'));
  const args = ['--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check', '--hide-scrollbars',
    '--force-color-profile=srgb', '--font-render-hinting=none', '--remote-debugging-port=0', `--user-data-dir=${profile}`, 'about:blank'];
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
  const listeners = [];
  ws.onmessage = event => {
    const msg = JSON.parse(typeof event.data === 'string' ? event.data : event.data.toString());
    if (msg.id && pending.has(msg.id)) {
      const { resolve, reject } = pending.get(msg.id);
      pending.delete(msg.id);
      if (msg.error) reject(new Error(`${msg.error.message}`)); else resolve(msg.result);
    } else if (msg.method) {
      listeners.slice().forEach(l => l(msg));
    }
  };
  const send = (method, params = {}, sessionId) => new Promise((resolve, reject) => {
    const id = nextId++;
    pending.set(id, { resolve, reject });
    ws.send(JSON.stringify({ id, method, params, ...(sessionId ? { sessionId } : {}) }));
  });
  const waitFor = (method, sessionId) => new Promise(resolve => {
    const l = msg => {
      if (msg.method === method && msg.sessionId === sessionId) { listeners.splice(listeners.indexOf(l), 1); resolve(msg.params); }
    };
    listeners.push(l);
  });
  const close = async () => {
    try { await send('Browser.close'); } catch { /* already gone */ }
    ws.close();
    child.kill();
    await new Promise(r => setTimeout(r, 300));
    try { rmSync(profile, { recursive: true, force: true }); } catch { /* best effort */ }
  };
  return { send, waitFor, close };
}

function pageHtml(job, svgText, background) {
  const artW = job.w * job.box, artH = job.h * job.box;
  // Fit the master's aspect ratio inside the art box.
  const vb = /viewBox="([\d.\s-]+)"/.exec(svgText)[1].trim().split(/\s+/).map(Number);
  const scale = Math.min(artW / vb[2], artH / vb[3]);
  const w = vb[2] * scale, h = vb[3] * scale;
  const left = (job.w - w) / 2, top = (job.h - h) / 2 + job.dy * job.h;
  const svg = svgText
    .replace(/<svg([^>]*?)\swidth="[^"]*"/, '<svg$1')
    .replace(/<svg([^>]*?)\sheight="[^"]*"/, '<svg$1')
    .replace('<svg', `<svg width="${w}" height="${h}" style="position:absolute;left:${left}px;top:${top}px"`);
  // Small sizes: drop fine detail and thicken the outline so it stays crisp at 16-24 px.
  const hide = [job.small ? '.detail{display:none}#sheet,#fold{stroke-width:22px}' : '', job.light ? '#sticker{display:none}' : ''].join('');
  return `<!doctype html><html><head><meta charset="utf-8"><style>html,body{margin:0;padding:0;overflow:hidden;` +
    `width:${job.w}px;height:${job.h}px;background:${background ?? 'transparent'}}${hide}</style></head><body>${svg}</body></html>`;
}

async function render(jobs, options) {
  const browser = await launchBrowser(findBrowser(options.browser));
  try {
    const { targetId } = await browser.send('Target.createTarget', { url: 'about:blank' });
    const { sessionId } = await browser.send('Target.attachToTarget', { targetId, flatten: true });
    const s = (m, p) => browser.send(m, p, sessionId);
    await s('Page.enable');
    await s('Emulation.setDefaultBackgroundColorOverride', { color: { r: 0, g: 0, b: 0, a: 0 } });
    const { frameTree } = await s('Page.getFrameTree');
    const svgCache = new Map();

    for (const job of jobs) {
      if (!svgCache.has(job.art)) svgCache.set(job.art, readFileSync(path.join(brandingDir, job.art), 'utf8'));
      const background = job.background ?? (job.tile ? options.background : undefined);
      await s('Emulation.setDeviceMetricsOverride', { width: job.w, height: job.h, deviceScaleFactor: 1, mobile: false });
      await s('Page.setDocumentContent', { frameId: frameTree.frame.id, html: pageHtml(job, svgCache.get(job.art), background) });
      await s('Runtime.evaluate', { expression: 'document.fonts.ready.then(() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r))))', awaitPromise: true });
      const { data } = await s('Page.captureScreenshot', {
        format: 'png', captureBeyondViewport: true, clip: { x: 0, y: 0, width: job.w, height: job.h, scale: 1 },
      });
      const png = Buffer.from(data, 'base64');
      const size = readPngSize(png);
      if (!size || size.width !== job.w || size.height !== job.h) {
        throw new Error(`${path.relative(repoRoot, job.out)}: rendered ${size?.width}x${size?.height}, expected ${job.w}x${job.h}`);
      }
      mkdirSync(path.dirname(job.out), { recursive: true });
      writeFileSync(job.out, png);
      console.log(`  ${path.relative(repoRoot, job.out)}  ${job.w}x${job.h}`);
    }

    const icoPngs = [];
    for (const size of ICO_SIZES) {
      const job = { w: size, h: size, art: 'AppLogo.svg', box: 1, dy: 0, small: size <= 24 };
      await s('Emulation.setDeviceMetricsOverride', { width: size, height: size, deviceScaleFactor: 1, mobile: false });
      await s('Page.setDocumentContent', { frameId: frameTree.frame.id, html: pageHtml(job, svgCache.get('AppLogo.svg'), undefined) });
      await s('Runtime.evaluate', { expression: 'new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))', awaitPromise: true });
      const { data } = await s('Page.captureScreenshot', { format: 'png', clip: { x: 0, y: 0, width: size, height: size, scale: 1 } });
      icoPngs.push({ size, data: Buffer.from(data, 'base64') });
    }
    writeFileSync(icoPath, buildIco(icoPngs));
    console.log(`  ${path.relative(repoRoot, icoPath)}  ${ICO_SIZES.join('/')}`);
  } finally {
    await browser.close();
  }

  for (const name of OBSOLETE) {
    const file = path.join(assetsDir, name);
    if (existsSync(file)) { unlinkSync(file); console.log(`  removed obsolete ${path.relative(repoRoot, file)}`); }
  }
}

// ---------------------------------------------------------------- main

function parseArgs(argv) {
  const options = { check: false, browser: undefined, background: undefined };
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    if (a === '--check') options.check = true;
    else if (a === '--browser') options.browser = argv[++i];
    else if (a === '--background') options.background = argv[++i];
    else if (a === '--help' || a === '-h') { options.help = true; }
    else throw new Error(`unknown argument: ${a}`);
  }
  return options;
}

const isMain = process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url);
if (isMain) {
  try {
    const options = parseArgs(process.argv.slice(2));
    if (options.help) {
      console.log('node scripts/generate-store-assets.mjs [--check] [--browser <path>] [--background <css colour>]');
      process.exit(0);
    }
    const jobs = buildJobs();
    if (options.check) process.exit(check(jobs) ? 0 : 1);
    console.log(`Rendering ${jobs.length} PNGs + app.ico from ${path.relative(repoRoot, brandingDir)}`);
    await render(jobs, options);
    process.exit(check(jobs) ? 0 : 1);
  } catch (err) {
    console.error(`generate-store-assets: ${err.message}`);
    process.exit(2);
  }
}

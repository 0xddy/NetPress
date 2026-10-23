// 无头 Chrome：量每张画板在 1440 宽下的实际高度，并截图。
// 先在 docs/prototype/ui 起一个静态服务：python -m http.server 8765 --directory docs/prototype/ui
// node shot.mjs C1-Buttons C2-Inputs ...   （不给参数 = 全部）
// 选项：--clip y0,y1   只截这一段（全尺寸），便于看细节；--w 宽度
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const outDir = path.join(here, 'out', 'shots');
fs.mkdirSync(outDir, { recursive: true });
const args = process.argv.slice(2);
let clip = null, width = 1440, scale = 1;
const names = [];
for (let i = 0; i < args.length; i++) {
  if (args[i] === '--clip') { const [a, b] = args[++i].split(',').map(Number); clip = { y0: a, y1: b }; }
  else if (args[i] === '--w') width = Number(args[++i]);
  else if (args[i] === '--scale') scale = Number(args[++i]);
  else names.push(args[i]);
}
const manifest = JSON.parse(fs.readFileSync(path.join(here, 'manifest.json'), 'utf8'));
const stems = names.length ? names : manifest.map((m) => m.stem);

const port = 9333;
const chrome = spawn('C:/Program Files/Google/Chrome/Application/chrome.exe', [
  '--headless=new', '--disable-gpu', '--hide-scrollbars', `--remote-debugging-port=${port}`,
  `--user-data-dir=${path.join(here, 'out', 'chrome-prof')}`, '--no-first-run', '--no-default-browser-check', 'about:blank'
], { stdio: 'ignore' });

async function sleep(ms) { return new Promise((r) => setTimeout(r, ms)); }
let ver;
for (let i = 0; i < 50; i++) {
  try { ver = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json(); if (ver.length) break; } catch { }
  await sleep(200);
}
const page = ver.find((t) => t.type === 'page');
const ws = new WebSocket(page.webSocketDebuggerUrl);
await new Promise((r) => ws.addEventListener('open', r, { once: true }));
let id = 0; const pending = new Map(); const waiters = [];
ws.addEventListener('message', (ev) => {
  const msg = JSON.parse(ev.data);
  if (msg.id && pending.has(msg.id)) { pending.get(msg.id)(msg); pending.delete(msg.id); }
  else if (msg.method) waiters.forEach((w) => w(msg));
});
const send = (method, params = {}) => new Promise((r) => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
const waitEvent = (name) => new Promise((r) => { const f = (m) => { if (m.method === name) { waiters.splice(waiters.indexOf(f), 1); r(m); } }; waiters.push(f); });

await send('Page.enable');
await send('Emulation.setDeviceMetricsOverride', { width, height: 900, deviceScaleFactor: scale, mobile: false });
const heights = {};
for (const stem of stems) {
  const loaded = waitEvent('Page.loadEventFired');
  await send('Page.navigate', { url: `http://localhost:8765/${stem}.html` });
  await loaded; await sleep(250);
  const r = await send('Runtime.evaluate', { returnByValue: true, expression: `(() => { const bar = document.querySelector('.proto-bar'); if (bar) bar.style.display = 'none'; const el = document.body.firstElementChild === bar ? bar.nextElementSibling : document.body.firstElementChild; return Math.ceil(document.documentElement.scrollHeight); })()` });
  const h = r.result.result.value;
  heights[stem] = h;
  // 视口拉到整页高度再截，粘底的保存条等才会落在自然位置
  await send('Emulation.setDeviceMetricsOverride', { width, height: Math.max(900, h), deviceScaleFactor: scale, mobile: false });
  await sleep(150);
  const c = clip ? { x: 0, y: clip.y0, width, height: Math.min(clip.y1, h) - clip.y0, scale: 1 } : { x: 0, y: 0, width, height: h, scale: 1 };
  const shot = await send('Page.captureScreenshot', { format: 'png', clip: c, captureBeyondViewport: true });
  const file = path.join(outDir, stem + (clip ? `-${clip.y0}` : '') + '.png');
  fs.writeFileSync(file, Buffer.from(shot.result.data, 'base64'));
  console.log(stem, h, file);
  await send('Emulation.setDeviceMetricsOverride', { width, height: 900, deviceScaleFactor: scale, mobile: false });
}
const hf = path.join(here, 'heights.json');
const prev = fs.existsSync(hf) ? JSON.parse(fs.readFileSync(hf, 'utf8')) : {};
if (width === 1440) fs.writeFileSync(hf, JSON.stringify({ ...prev, ...heights }, null, 1));
ws.close(); chrome.kill();
process.exit(0);

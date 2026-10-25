// 把几组截图拼成一张对照图：node compose.cjs <out.png> <列宽> <行1文件,文件,...> <行2...>
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require(path.join(__dirname, '..', '..', 'artifacts', 'bin', 'NetPress.E2E.Tests', 'debug', '.playwright', 'package'));
const [out, width, ...rows] = process.argv.slice(2);
const html = '<!doctype html><body style="margin:0;background:#888;display:flex;flex-direction:column;gap:6px;padding:6px">' +
  rows.map((r) => '<div style="display:flex;gap:6px">' + r.split(',').map((f) => `<img style="width:${width}px" src="data:image/png;base64,${fs.readFileSync(path.resolve(f)).toString('base64')}">`).join('') + '</div>').join('') + '</body>';
(async () => {
  const browser = await chromium.launch({ headless: true });
  const page = await (await browser.newContext({ viewport: { width: 2000, height: 400 } })).newPage();
  await page.setContent(html);
  await page.screenshot({ path: out, fullPage: true });
  await browser.close();
})();

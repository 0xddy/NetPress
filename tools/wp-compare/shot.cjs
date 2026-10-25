// 后台照 WordPress 复刻时的对照截图：登录本地 WordPress 参考站或 NetPress，逐页截图，并可导出页面 HTML 与关键元素的计算样式。
//
//   node tools/wp-compare/shot.cjs wp <输出目录> /wp-admin/upload.php /wp-admin/edit-comments.php ...
//   node tools/wp-compare/shot.cjs np <输出目录> /admin/media /admin/comments ...
//
// 环境变量：
//   WP_BASE（缺省 http://localhost:8080）、WP_USER（admin）、WP_PASS（缺省从 G:\Development\Project\wp-reference\README.md 的「密码」行读）
//   NP_BASE（缺省 http://localhost:5080）、NP_USER、NP_PASS（NetPress 本地测试管理员）
//   W 视口宽（1440）、H 视口高（900）、FULL=0 只截首屏、HTML=1 同时存 .html、STYLES=1 同时存 .json（选择器见 SELECTORS）、
//   SCALE 设备像素比（1）、WAIT 打开后再等多少毫秒（500；区块编辑器要 4000）
// 需要先 dotnet build tests/NetPress.E2E.Tests（带出 Playwright 与浏览器）。
const fs = require('node:fs');
const path = require('node:path');
const repo = path.resolve(__dirname, '..', '..');
const { chromium } = require(path.join(repo, 'artifacts', 'bin', 'NetPress.E2E.Tests', 'debug', '.playwright', 'package'));

const [site, outDir, ...pages] = process.argv.slice(2);
if (!['wp', 'np'].includes(site) || !outDir || pages.length === 0) {
  console.error('用法：node shot.cjs <wp|np> <输出目录> <路径...>');
  process.exit(2);
}

const SELECTORS = [
  'body', '.wrap', '.wrap h1', '.page-title-action', '.subsubsub', 'p.search-box', '.tablenav', '.wp-list-table', '.wp-list-table thead th',
  '.wp-list-table tbody td', '.row-actions', '.button', '.button-primary', 'input[type=text]', 'select', 'textarea', '.form-table th', '.form-table td',
  '.notice', '.postbox', '.postbox-header h2', '.postbox .inside', '.nav-tab', '.wp-filter', '.media-toolbar', '.attachment', '.theme-browser .theme',
  '.np-main', '.np-main .np-h1', '.np-views', '.np-search-box', '.np-toolbar', '.np-table', '.np-table thead th', '.np-table tbody td', '.np-btn',
  '.np-btn--primary', '.np-input', '.np-select', '.np-textarea', '.np-settings__label', '.np-settings__control', '.np-banner', '.np-card', '.np-card__title',
];
const PROPS = ['display', 'width', 'height', 'margin', 'padding', 'font-size', 'line-height', 'font-weight', 'color', 'background-color', 'border', 'border-radius', 'box-shadow', 'gap'];

function wpPassword() {
  if (process.env.WP_PASS) return process.env.WP_PASS;
  try {
    const readme = fs.readFileSync('G:/Development/Project/wp-reference/README.md', 'utf8');
    const m = readme.match(/密码[：:]\s*(\S+)/);
    return m ? m[1] : '';
  } catch {
    return '';
  }
}

(async () => {
  fs.mkdirSync(outDir, { recursive: true });
  const browser = await chromium.launch({ headless: true });
  const context = await browser.newContext({
    viewport: { width: Number(process.env.W || 1440), height: Number(process.env.H || 900) },
    deviceScaleFactor: Number(process.env.SCALE || 1),
    locale: 'zh-CN',
  });
  const page = await context.newPage();
  const base = site === 'wp' ? (process.env.WP_BASE || 'http://localhost:8080') : (process.env.NP_BASE || 'http://localhost:5080');
  if (site === 'wp') {
    await page.goto(base + '/wp-login.php');
    await page.fill('#user_login', process.env.WP_USER || 'admin');
    await page.fill('#user_pass', wpPassword());
    await Promise.all([page.waitForNavigation(), page.click('#wp-submit')]);
  } else {
    await page.goto(base + '/admin/login', { waitUntil: 'networkidle' });
    await page.fill('#login-user', process.env.NP_USER || '');
    await page.fill('#login-pass', process.env.NP_PASS || '');
    await Promise.all([page.waitForNavigation({ waitUntil: 'networkidle' }), page.click('button[type=submit]')]);
  }

  for (const url of pages) {
    const name = url.replace(/^\/(wp-admin|admin)\/?/, '').replace(/[^a-z0-9]+/gi, '_').replace(/^_|_$/g, '') || 'index';
    try {
      await page.goto(base + url, { waitUntil: 'load', timeout: 60000 });
      await page.waitForLoadState('networkidle', { timeout: 5000 }).catch(() => {});
      await page.waitForTimeout(Number(process.env.WAIT || 500));
      await page.screenshot({ path: path.join(outDir, name + '.png'), fullPage: process.env.FULL !== '0' });
      if (process.env.HTML === '1') fs.writeFileSync(path.join(outDir, name + '.html'), await page.content());
      if (process.env.STYLES === '1') {
        const styles = await page.evaluate(({ sels, props }) => {
          const out = {};
          for (const s of sels) {
            const el = document.querySelector(s);
            if (!el) continue;
            const cs = getComputedStyle(el);
            const r = el.getBoundingClientRect();
            const o = { rect: [Math.round(r.x), Math.round(r.y), Math.round(r.width), Math.round(r.height)] };
            for (const k of props) o[k] = cs.getPropertyValue(k);
            out[s] = o;
          }
          return out;
        }, { sels: SELECTORS, props: PROPS });
        fs.writeFileSync(path.join(outDir, name + '.json'), JSON.stringify(styles, null, 1));
      }
      console.log('ok', url, '→', name + '.png');
    } catch (e) {
      console.log('fail', url, e.message.split('\n')[0]);
    }
  }
  await browser.close();
})();

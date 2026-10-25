// 登录 WordPress 参考站或 NetPress，在某一页上执行一段 JS 并打印结果（量尺寸、查计算样式、看结构）。
//   node tools/wp-compare/eval.cjs wp /wp-admin/upload.php "getComputedStyle(document.querySelector('.media-toolbar')).padding"
//   node tools/wp-compare/eval.cjs np /admin/media "document.querySelector('.np-main').outerHTML.length"
// 账号与地址的环境变量同 shot.cjs。Git Bash 里路径参数前加 MSYS_NO_PATHCONV=1，否则 /admin 会被改写成 Windows 路径。
const fs = require('node:fs');
const path = require('node:path');
const repo = path.resolve(__dirname, '..', '..');
const { chromium } = require(path.join(repo, 'artifacts', 'bin', 'NetPress.E2E.Tests', 'debug', '.playwright', 'package'));

const [site, url, expr] = process.argv.slice(2);

function wpPassword() {
  if (process.env.WP_PASS) return process.env.WP_PASS;
  try {
    const m = fs.readFileSync('G:/Development/Project/wp-reference/README.md', 'utf8').match(/密码[：:]\s*(\S+)/);
    return m ? m[1] : '';
  } catch {
    return '';
  }
}

(async () => {
  const browser = await chromium.launch({ headless: true });
  const page = await (await browser.newContext({ viewport: { width: Number(process.env.W || 1440), height: 900 }, locale: 'zh-CN' })).newPage();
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
  await page.goto(base + url, { waitUntil: 'load' });
  await page.waitForLoadState('networkidle', { timeout: 5000 }).catch(() => {});
  const result = await page.evaluate(expr);
  console.log(typeof result === 'string' ? result : JSON.stringify(result, null, 1));
  await browser.close();
})();

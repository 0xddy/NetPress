// 把 ui-src/pages/*.html 片段生成两份：仓库里的静态页（docs/prototype/ui）与设计画布的 .dc.html。
// 用法：node build.mjs [--check] [--only F1,C2] [--canvas-out <目录>]
//   --check 只校验不写；--only 只处理这几张；--canvas-out 画布文件输出目录（默认 _src/out/canvas/project，发布时把它的上一级当 root）
// 片段第一行是页面信息：<!--page {"id":"C1","stem":"C1-Buttons","title":"按钮","h":1600,"shell":null} -->
// 片段里：<np-icon name="posts" size="18"></np-icon> → 图标；href="@P04" → 指向另一张画板；<!--overlay--> 之后的内容放到外壳最外层（对话框、抽屉）。
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const repoUi = path.resolve(here, '..');                       // docs/prototype/ui：本地静态副本
const outArg = process.argv.indexOf('--canvas-out');
const canvasProject = outArg > 0 ? path.resolve(process.argv[outArg + 1]) : path.join(here, 'out', 'canvas', 'project');
const canvasSrc = path.join(here, 'canvas-components');           // 画布里的 Icon / Sidebar 组件副本（图标路径与菜单数据的来源）
const checkOnly = process.argv.includes('--check');
const onlyArg = process.argv.indexOf('--only');
const only = onlyArg > 0 ? new Set(process.argv[onlyArg + 1].split(',')) : null; // 只校验、生成这几张（并行写画板时互不干扰）

// ── 从画布组件里取图标路径与菜单数据（单一来源） ──
function loadComponent(file) {
  const html = fs.readFileSync(path.join(canvasSrc, file), 'utf8');
  const m = html.match(/<script type="text\/x-dc" data-dc-script[^>]*>([\s\S]*?)<\/script>/);
  return new Function('DCLogic', m[1] + '\nreturn Component;')(class {});
}
const ICONS = loadComponent('Icon.dc.html').paths();
const SidebarClass = loadComponent('Sidebar.dc.html');
const MENU = SidebarClass.menu();
const MENU_AUTHOR = SidebarClass.authorView(MENU); // 作者能看到的菜单（按能力过滤后的样子）

const pagesDir = path.join(here, 'pages');
const files = fs.readdirSync(pagesDir).filter((f) => f.endsWith('.html')).sort();
const pages = files.map((f) => {
  const src = fs.readFileSync(path.join(pagesDir, f), 'utf8');
  const m = src.match(/^<!--page (\{[\s\S]*?\}) -->\s*/);
  if (!m) throw new Error(f + ': 缺少 <!--page {...} --> 头');
  const meta = JSON.parse(m[1]);
  let rest = src.slice(m[0].length);
  let css = '';
  const sm = rest.match(/^<style>([\s\S]*?)<\/style>\s*/);
  if (sm) { css = sm[1].trim(); rest = rest.slice(sm[0].length); }
  const [body, overlay = ''] = rest.split('<!--overlay-->');
  return { file: f, meta, css, body: body.trim(), overlay: overlay.trim() };
});
const byId = Object.fromEntries(pages.map((p) => [p.meta.id, p]));
const MEASURED = fs.existsSync(path.join(here, 'heights.json')) ? JSON.parse(fs.readFileSync(path.join(here, 'heights.json'), 'utf8')) : {}; // shot.mjs 实测的 1440 宽高度
const blobs = JSON.parse(fs.readFileSync(path.join(here, 'blobs.json'), 'utf8'));
const extra = JSON.parse(fs.readFileSync(path.join(here, 'links.json'), 'utf8')); // 菜单项 → 画板 id

// ── 外壳 ──
const LOGO = '<svg class="np-logo" width="28" height="28" viewBox="0 0 28 28" aria-hidden="true"><rect width="28" height="28" rx="7" style="fill: #1F2329;"></rect><path d="M9.5 19V9l9 10V9" style="fill: none; stroke: #FFFFFF; stroke-width: 2.4; stroke-linecap: round; stroke-linejoin: round;"></path></svg>';

function topbar(opt = {}) {
  const n = opt.notices ?? 3;
  const who = opt.role === 'author' ? ['林', '林舟'] : ['周', '周以宁'];
  return `<header class="np-topbar">
  <div class="np-topbar__start">
    <button type="button" class="np-icon-btn np-icon-btn--lg np-topbar__menu" aria-label="打开菜单"><np-icon name="panel" size="20"></np-icon></button>
    <a class="np-brand" href="@P02">${LOGO}<span>山海笔记</span></a>
    <a class="np-icon-btn" href="#" aria-label="查看站点（新窗口）"><np-icon name="external" size="16"></np-icon></a>
  </div>
  <button type="button" class="np-search-trigger"><np-icon name="search" size="18"></np-icon><span class="np-search-trigger__text">搜索内容，或输入命令…</span><kbd class="np-kbd">Ctrl K</kbd></button>
  <div class="np-topbar__end">
    <button type="button" class="np-btn"><np-icon name="plus" size="18"></np-icon><span class="np-btn__label-wide">新建</span><np-icon name="chevron-down" size="16"></np-icon></button>
    <button type="button" class="np-icon-btn np-icon-btn--lg" aria-label="通知，${n} 条未读"><np-icon name="bell" size="20"></np-icon>${n ? `<span class="np-dot-count" aria-hidden="true">${n}</span>` : ''}</button>
    <button type="button" class="np-icon-btn np-icon-btn--lg np-topbar__help" aria-label="帮助"><np-icon name="help" size="20"></np-icon></button>
    <button type="button" class="np-user-btn" aria-label="账户菜单：${who[1]}"><span class="np-avatar np-avatar--sm" aria-hidden="true">${who[0]}</span><span class="np-user-btn__name">${who[1]}</span><np-icon name="chevron-down" size="16"></np-icon></button>
  </div>
</header>`;
}

function sidebar(cur, sub, role) {
  const out = ['<nav class="np-side" aria-label="主菜单">', '  <div class="np-side__list">'];
  for (const g of (role === 'author' ? MENU_AUTHOR : MENU)) {
    if (g.g) out.push(`    <div class="np-side__group">${g.g}</div>`);
    for (const it of g.items) {
      const isCur = it.k === cur;
      const kids = it.c || [];
      const link = '@' + (extra[it.k + ':' + (kids.length ? 0 : -1)] || '');
      const badge = it.b ? `<span class="np-nav__badge${it.bt === 'alert' ? ' np-nav__badge--alert' : ''}">${it.b}</span>` : '';
      const aria = isCur && !kids.length ? ' aria-current="page"' : '';
      out.push(`    <a class="np-nav${isCur ? ' is-current' : ''}" href="${link}"${aria}><np-icon name="${it.i}" size="18"></np-icon><span class="np-nav__label">${it.t}</span>${badge}</a>`);
      if (isCur && kids.length) {
        out.push('    <div class="np-nav-sub">');
        kids.forEach((c, j) => {
          const on = j === sub;
          const kl = '@' + (extra[it.k + ':' + j] || '');
          const kb = c[1] ? `<span class="np-nav__badge">${c[1]}</span>` : '';
          out.push(`      <a class="np-nav-sub__item${on ? ' is-current' : ''}" href="${kl}"${on ? ' aria-current="page"' : ''}><span class="np-nav__label">${c[0]}</span>${kb}</a>`);
        });
        out.push('    </div>');
      }
    }
  }
  out.push('  </div>');
  out.push('  <div class="np-side__foot"><span>NetPress 1.0 预览版</span><button type="button" class="np-icon-btn np-icon-btn--sm" aria-label="收起菜单"><np-icon name="panel" size="16"></np-icon></button></div>');
  out.push('</nav>');
  return out.join('\n');
}

// ── 规范与组件文档的两栏版式（左侧组件导航，仿 Element Plus 文档站） ──
const DOC_NAV = [
  ['开始', [['F0', '概览', 'Overview']]],
  ['设计令牌', [['F1', '色彩', 'Color'], ['F2', '文字', 'Typography'], ['F3', '尺寸与布局', 'Spacing']]],
  ['基础', [['C1', '按钮', 'Button'], ['C4', '标签与容器', 'Tag · Card'], ['C5', '导航与页头', 'Navigation']]],
  ['表单', [['C2', '输入框与字段', 'Input'], ['C10', '选择器', 'Select'], ['C11', '日期与时间', 'DatePicker'], ['C14', '复选、单选与开关', 'Checkbox'], ['C3', '表单布局与校验', 'Form']]],
  ['数据', [['C6', '数据视图', 'Table'], ['C13', '上传、时间线与预览', 'Upload']]],
  ['反馈', [['C7', '提示与横幅', 'Alert'], ['C12', '通知与确认', 'Notification'], ['C8', '浮层与对话框', 'Overlay']]],
  ['外壳', [['C9', '顶栏、侧栏、页头', 'Shell']]],
];
const isDoc = (p) => /^[FC]\d/.test(p.meta.id);
function docsWrap(p, inner) {
  const nav = DOC_NAV.map(([g, items]) => `      <div class="sbd__group">${g}</div>\n` + items.map(([id, zh, en]) => {
    const on = id === p.meta.id;
    return `      <a class="sbd__link${on ? ' is-current' : ''}" href="@${id}"${on ? ' aria-current="page"' : ''}><span>${zh}</span><span class="sbd__en">${en}</span></a>`;
  }).join('\n')).join('\n');
  return `<div class="np-scope sbd">
  <header class="sbd__top">
    <a class="sbd__brand" href="@F0">${LOGO}<span>NetPress 后台设计规范</span></a>
    <span class="np-badge np-badge--outline">石墨 · 1.0</span>
    <span class="np-spacer"></span>
    <nav class="sbd__toplinks" aria-label="规范分区"><a href="@F0">概览</a><a href="@F1">设计令牌</a><a href="@C1">组件</a></nav>
  </header>
  <div class="sbd__body">
    <nav class="sbd__nav" aria-label="组件导航">
${nav}
    </nav>
    <div class="sbd__main">
${inner}
    </div>
  </div>
</div>`;
}

function expandDirectives(html) {
  html = html.replace(/<!--@topbar(?: (\{[^}]*\}))?-->/g, (_, j) => topbar(j ? JSON.parse(j) : {}));
  html = html.replace(/<!--@sidebar (\{[^}]*\})-->/g, (_, j) => {
    const o = JSON.parse(j);
    let s = sidebar(o.cur, o.sub ?? 0);
    if (o.open) s = s.replace('<nav class="np-side"', '<nav class="np-side is-open"');
    return s;
  });
  return html;
}

// 连接状态条（顶栏下方横贯整页）
function connBar(kind) {
  if (kind === 'offline') return '<div class="np-conn np-conn--offline" role="status"><span class="np-ico"><np-icon name="ban" size="16"></np-icon></span>网络已断开。改动保留在本页，恢复后再保存。</div>';
  return '<div class="np-conn" role="status"><span class="np-spinner np-spinner--sm" aria-hidden="true"></span>连接已断开，正在重连…（第 2 次）<button type="button" class="np-btn np-btn--link np-btn--sm">立即重试</button></div>';
}

function shellWrap(p) {
  const s = p.meta.shell;
  if (!s) return p.body + (p.overlay ? '\n' + p.overlay : '');
  return `<div class="np-app">
${topbar(s)}${s.conn ? '\n' + connBar(s.conn) : ''}
<div class="np-body">
${sidebar(s.cur, s.sub ?? 0, s.role)}
<main class="np-main">
${p.body}
</main>
</div>
${p.overlay}
</div>`;
}

// ── 变换：图标、链接 ──
function svgIcon(name, size) {
  const d = ICONS[name];
  if (!d) throw new Error('未知图标：' + name);
  return `<svg data-icon="${name}" width="${size}" height="${size}" viewBox="0 0 24 24" aria-hidden="true" focusable="false" style="display: block; flex-shrink: 0; fill: none; stroke: currentColor; stroke-width: 1.75; stroke-linecap: round; stroke-linejoin: round;"><path d="${d}"></path></svg>`;
}
const ICON_RE = /<np-icon name="([a-z0-9-]+)"(?: size="(\d+)")?><\/np-icon>/g;
function render(html, target) {
  html = html.replace(ICON_RE, (_, n, s = '18') => {
    if (!ICONS[n]) throw new Error('未知图标：' + n);
    return target === 'local' ? svgIcon(n, s)
      : `<dc-import name="Icon" icon="${n}" size="${s}" style="display: contents" hint-size="${s}px,${s}px"></dc-import>`;
  });
  if (target !== 'local') html = html.replace(/href="index\.html"/g, 'href="#"');
  html = html.replace(/href="@([A-Za-z0-9-]*)"/g, (_, id) => {
    const t = byId[id];
    if (!t) return 'href="#"';
    return `href="${t.meta.stem}${target === 'local' ? '.html' : '.dc.html'}"`;
  });
  return html;
}

// ── 校验：画布格式要求每个非空元素闭合、属性带引号、没有 {{ ──
const VOID = new Set(['area', 'base', 'br', 'col', 'embed', 'hr', 'img', 'input', 'link', 'meta', 'source', 'track', 'wbr']);
function validate(name, html) {
  const errs = [];
  if (html.includes('{{')) errs.push('出现 {{');
  if (/<[a-z][^>]*\/>/.test(html.replace(/<!--[\s\S]*?-->/g, ''))) errs.push('有自闭合标签 />');
  if (/<np-icon(?![^>]*><\/np-icon>)/.test(html)) errs.push('np-icon 写法不对');
  const stack = [];
  const re = /<!--[\s\S]*?-->|<(\/?)([a-zA-Z][\w-]*)((?:\s+[^\s=>]+(?:="[^"]*"|='[^']*')?)*)\s*>/g;
  const loose = /<([a-zA-Z][\w-]*)\s[^>]*?\s[\w-]+=[^"'\s>]/g;
  let m;
  if (loose.test(html)) errs.push('有不带引号的属性');
  const stripped = html.replace(/<style>[\s\S]*?<\/style>/g, '').replace(/<script[\s\S]*?<\/script>/g, '');
  while ((m = re.exec(stripped))) {
    if (m[0].startsWith('<!--')) continue;
    const [, close, tag0] = m;
    const tag = tag0.toLowerCase();
    if (VOID.has(tag)) continue;
    if (close) {
      const top = stack.pop();
      if (top !== tag) { errs.push(`闭合不配对：期望 </${top}>，遇到 </${tag}>（位置 ${m.index}）`); break; }
    } else stack.push(tag);
  }
  if (stack.length && !errs.length) errs.push('未闭合：' + stack.slice(-5).join(' > '));
  // 页面里不该出现的东西
  if (/\son[a-z]+="/i.test(stripped.replace(/<np-icon[^>]*>/g, ''))) errs.push('有内联事件处理器');
  if (/<(iframe|object|embed)\b/.test(stripped)) errs.push('有 iframe / object / embed');
  if (/data:image/.test(stripped)) errs.push('有 data: 图片');
  return errs.map((e) => name + '：' + e);
}

// ── 输出 ──
const order = pages.filter((p) => !isDoc(p)).map((p) => p.meta.id).sort((a, b) => (a[0] === 'M') - (b[0] === 'M') || a.localeCompare(b)); // 本地原型导航条的上下页：只在页面之间走
function protoBar(p) {
  const i = order.indexOf(p.meta.id);
  const prev = byId[order[i - 1]], next = byId[order[i + 1]];
  const a = (q, label) => q ? `<a href="${q.meta.stem}.html">${label}：${q.meta.id} ${q.meta.title}</a>` : '';
  return `<div class="proto-bar"><a href="index.html">← 目录</a><span>${p.meta.id} ${p.meta.title}</span><span class="proto-bar__sp"></span>${a(prev, '上一张')}${a(next, '下一张')}</div>`;
}

let errors = [];
const built = [];
for (const p of pages) {
  if (only && !only.has(p.meta.id)) continue;
  const raw = expandDirectives(isDoc(p) ? docsWrap(p, shellWrap(p)) : shellWrap(p));
  errors.push(...validate(p.file, raw));
  const local = render(raw, 'local');
  const canvas = render(raw, 'canvas');
  const css = p.css ? '\n' + p.css : '';
  const localHtml = `<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>NetPress 后台设计 · ${p.meta.id} ${p.meta.title}</title>
<link rel="stylesheet" href="assets/admin.css">
<link rel="stylesheet" href="assets/board.css">${css ? `\n<style>${css}\n</style>` : ''}
</head>
<body class="proto">
${isDoc(p) ? '' : protoBar(p) + '\n'}${local}
</body>
</html>
`;
  const h = MEASURED[p.meta.stem] || p.meta.h || 1200, w = p.meta.w || 1440;
  const dcHtml = `<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<title>${p.meta.id} ${p.meta.title}</title>
<script src="./support.js"></script>
<link rel="stylesheet" href="${blobs.admin}">
<link rel="stylesheet" href="${blobs.board}">
</head>
<body>
<x-dc>
<helmet>
<style>
body{margin:0}${css}
</style>
</helmet>
${canvas}
</x-dc>
<script type="text/x-dc" data-dc-script data-props='{"$preview":{"width":${w},"height":${h}}}'>
class Component extends DCLogic {
  renderVals() {
    return {};
  }
}
</script>
</body>
</html>
`;
  built.push({ p, localHtml, dcHtml });
}

if (errors.length) { console.error(errors.join('\n')); process.exit(1); }
if (checkOnly) { console.log('校验通过：' + pages.length + ' 张'); process.exit(0); }

fs.mkdirSync(canvasProject, { recursive: true });
for (const b of built) {
  fs.writeFileSync(path.join(repoUi, b.p.meta.stem + '.html'), b.localHtml);
  if (b.p.meta.index) fs.writeFileSync(path.join(repoUi, 'index.html'), b.localHtml);
  fs.writeFileSync(path.join(canvasProject, b.p.meta.stem + '.dc.html'), b.dcHtml);
}
if (!only) fs.writeFileSync(path.join(here, 'manifest.json'), JSON.stringify(pages.map((p) => p.meta), null, 1));
console.log('已生成 ' + built.length + ' 张：' + built.map((b) => b.p.meta.stem).join('、'));

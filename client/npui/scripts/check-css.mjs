// 等价校验：构建产物（src/NetPress.UI/wwwroot/npui.css）== 设计规范原文件（docs/prototype/ui/assets/admin.css）
// + 任务里明确允许的新增（见下面 ALLOWED_ADDITIONS）。去掉注释、规范化选择器与声明块空白后按规则多重集比较，
// 缺一条或多一条都报出来并退出码 1。
// 用法：node scripts/check-css.mjs（在 client/npui 下）。
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(here, "..", "..", "..");
const originalPath = path.join(repoRoot, "docs", "prototype", "ui", "assets", "admin.css");
const builtPath = path.join(repoRoot, "src", "NetPress.UI", "wwwroot", "npui.css");

// 任务里明确允许的新增（不在 docs/prototype/ui/assets/admin.css 里，但构建产物里必须有）。
const ALLOWED_ADDITIONS = `
svg[data-icon] { display: block; flex-shrink: 0; fill: none; stroke: currentColor; stroke-width: 1.75; stroke-linecap: round; stroke-linejoin: round; }

.np-logo__box { fill: var(--npa-accent); }
.np-logo__mark { fill: none; stroke: var(--npa-on-accent); stroke-width: 2.4; stroke-linecap: round; stroke-linejoin: round; }
.np-logo--muted .np-logo__box { fill: var(--npa-text-3); }
.np-logo--muted .np-logo__mark { stroke: var(--npa-surface); }

.np-app.is-rail .np-side { width: var(--npa-rail-w); padding: 12px 0; align-items: center; }
.np-app.is-rail .np-side__group { width: 24px; height: 1px; padding: 0; margin: 8px 0; background: var(--npa-border); font-size: 0; }
.np-app.is-rail .np-side__list { align-items: center; }
.np-app.is-rail .np-nav { width: 40px; height: 40px; padding: 0; justify-content: center; border-radius: var(--npa-r-md); }
.np-app.is-rail .np-nav__label, .np-app.is-rail .np-nav-sub, .np-app.is-rail .np-side__foot > span { display: none; }
.np-app.is-rail .np-nav__badge { position: absolute; top: 2px; right: 1px; min-width: 16px; height: 16px; padding: 0 4px; font-size: var(--npa-fs-xs); line-height: 16px; box-shadow: var(--npa-ring-surface); }
.np-app.is-rail .np-nav__badge:not(.np-nav__badge--alert) { background: var(--npa-neutral-solid); color: var(--npa-text-inverse); }
.np-app.is-rail .np-side__foot { border-top: 0; padding: 0; }
.np-app.is-rail .np-topbar__start { min-width: 0; }

.np-nav-flyout { position: fixed; z-index: var(--npa-z-popover); min-width: 196px; padding: 6px; display: flex; flex-direction: column; gap: 1px; background: var(--npa-surface); border: 1px solid var(--npa-border); border-radius: var(--npa-r-lg); box-shadow: var(--npa-shadow-3); }
.np-nav-flyout .np-nav-sub__item { padding-left: 10px; }
.np-nav-flyout__title { padding: 6px 10px 4px; font-size: var(--npa-fs-xs); line-height: var(--npa-lh-xs); font-weight: var(--npa-fw-medium); color: var(--npa-text-3); }

.np-dropdown[popover], .np-popover[popover] { position: fixed; inset: auto; margin: 0; }
.np-dropdown:popover-open { display: flex; }
.np-popover:popover-open { display: block; }
.np-dropdown__form { display: contents; }

.np-app [hidden], .np-scope [hidden] { display: none; }
.np-dropdown[popover]:not(:popover-open), .np-popover[popover]:not(:popover-open) { display: none; }
.np-cmdk__empty { padding: 24px 16px; text-align: center; color: var(--npa-text-3); font-size: var(--npa-fs-sm); line-height: var(--npa-lh-sm); }
.np-toast-stack[data-np-toasts] { position: fixed; right: 24px; bottom: 24px; z-index: var(--npa-z-toast); }
.np-seg__item[aria-current="page"] { background: var(--npa-surface); color: var(--npa-text); font-weight: var(--npa-fw-semibold); box-shadow: var(--npa-shadow-seg); }

/* 媒体选择器弹窗（P11）与媒体字段的缩略图：设计稿里是 pg-* 的页面级样式，组件库里按 np-picker__* 落下来 */
dialog.np-picker { padding: 0; border: 0; color: var(--npa-text); }
dialog.np-picker:not([open]) { display: none; }
dialog.np-picker::backdrop { background: var(--npa-scrim); }
.np-picker__tabs { padding: 0 24px; }
.np-picker__split { display: grid; grid-template-columns: minmax(0, 1fr) 300px; min-height: 0; }
.np-picker__main { display: flex; flex-direction: column; min-width: 0; }
.np-picker__grid { padding: 16px; max-height: 420px; overflow: auto; }
.np-picker__grid .np-media-grid { grid-template-columns: repeat(auto-fill, minmax(120px, 1fr)); }
.np-picker__side { padding: 16px; display: flex; flex-direction: column; gap: 14px; max-height: 480px; overflow: auto; border-left: 1px solid var(--npa-border); background: var(--npa-surface-subtle); color: var(--npa-text); }
.np-picker__preview { aspect-ratio: 3 / 2; display: flex; align-items: center; justify-content: center; overflow: hidden; border: 1px solid var(--npa-border); border-radius: var(--npa-r-md); background: var(--npa-surface-muted); color: var(--npa-text-3); }
.np-picker__preview > img { max-width: 100%; max-height: 100%; object-fit: contain; }
.np-picker__upload { padding: 20px 24px; gap: 16px; }
.np-media-tile__thumb > img { width: 100%; height: 100%; object-fit: cover; }
.np-media-field__thumb > img { width: 100%; height: 100%; object-fit: cover; }
.np-media-field--wide { flex-direction: column; align-items: stretch; }
@media (max-width: 860px) {
  .np-picker__split { grid-template-columns: minmax(0, 1fr); }
  .np-picker__side { max-height: none; border-left: 0; border-top: 1px solid var(--npa-border); }
}

/* 区块编辑器（P05 正文）：设计稿 P05-ContentEdit.html 页内 <style> 的 pg-blocks / pg-block / pg-unknown
   规则按 np-editor / np-block 重命名搬进组件库，连同设计稿用行内样式画的外框与工具条；
   .is-hover / .is-focus（静态图才要的类）换成 :hover / :focus-within */
.np-editor { overflow: hidden; background: var(--npa-surface); border: 1px solid var(--npa-border-input); border-radius: var(--npa-r-md); }
.np-editor__toolbar { gap: 2px; padding: 4px 6px; background: var(--npa-surface-subtle); border-bottom: 1px solid var(--npa-border); }
.np-editor__blocks { display: flex; flex-direction: column; gap: 4px; padding: 12px 12px 16px; }
.np-block { display: grid; grid-template-columns: 28px minmax(0, 1fr) auto; align-items: start; gap: 8px; padding: 8px 8px 8px 4px; border: 1px solid transparent; border-radius: var(--npa-r-md); }
.np-block:hover { background: var(--npa-surface-subtle); border-color: var(--npa-border); }
.np-block:focus-within { background: var(--npa-surface); border-color: var(--npa-border-strong); box-shadow: var(--npa-shadow-2); }
.np-block__body { min-width: 0; }
.np-block__tools { display: flex; gap: 2px; visibility: hidden; }
.np-block:hover .np-block__tools, .np-block:focus-within .np-block__tools { visibility: visible; }
.np-block__kind { display: flex; align-items: center; gap: 6px; margin-bottom: 2px; color: var(--npa-text-3); font-size: var(--npa-fs-xs); line-height: var(--npa-lh-xs); }
.np-block__opt { height: 18px; padding: 0 6px; color: var(--npa-text-2); font-size: var(--npa-fs-xs); line-height: 16px; background: var(--npa-surface); border: 1px solid var(--npa-border); border-radius: var(--npa-r-xs); cursor: pointer; }
.np-block__opt:hover { color: var(--npa-text); border-color: var(--npa-border-strong); }
.np-block__opt[aria-pressed="true"] { color: var(--npa-text); background: var(--npa-accent-soft); border-color: var(--npa-border-strong); }
.np-block__text { line-height: 26px; }
.np-block__text:focus-visible { outline: none; }
.np-block h1.np-block__text, .np-block h2.np-block__text { font-size: var(--npa-fs-xl); line-height: var(--npa-lh-xl); font-weight: var(--npa-fw-semibold); }
.np-block h3.np-block__text, .np-block h4.np-block__text, .np-block h5.np-block__text, .np-block h6.np-block__text { font-size: var(--npa-fs-lg); line-height: var(--npa-lh-lg); font-weight: var(--npa-fw-semibold); }
.np-block__list { margin: 0; padding-left: 20px; line-height: 26px; }
.np-block__quote { display: flex; flex-direction: column; gap: 6px; margin: 0; padding-left: 12px; color: var(--npa-text-2); border-left: 3px solid var(--npa-border-strong); }
.np-block__rule { margin: 8px 0; border: 0; border-top: 1px solid var(--npa-border); }
.np-block__img { display: block; max-width: 100%; height: auto; border-radius: var(--npa-r-md); }
.np-block__empty { margin: 0; padding: 10px 12px; color: var(--npa-text-3); font-size: var(--npa-fs-sm); line-height: var(--npa-lh-sm); border: 1px dashed var(--npa-border); border-radius: var(--npa-r-md); }
.np-block__unknown { display: flex; align-items: center; gap: 10px; padding: 10px 12px; color: var(--npa-text-2); font-size: var(--npa-fs-sm); border: 1px dashed var(--npa-border-emphasis); border-radius: var(--npa-r-md); }
`;

function stripComments(css) {
  return css.replace(/\/\*[\s\S]*?\*\//g, "");
}

function splitTopLevel(str, sep) {
  const parts = [];
  let depth = 0;
  let cur = "";
  for (const ch of str) {
    if (ch === "(") depth++;
    else if (ch === ")") depth--;
    if (ch === sep && depth === 0) {
      parts.push(cur);
      cur = "";
    } else {
      cur += ch;
    }
  }
  parts.push(cur);
  return parts;
}

function normalizeSelector(sel) {
  return splitTopLevel(sel, ",")
    .map((s) => s.trim().replace(/\s+/g, " "))
    .filter(Boolean)
    .join(", ");
}

function normalizeAtPrelude(p) {
  return p.trim().replace(/\s+/g, " ");
}

function normalizeDecl(decl) {
  return splitTopLevel(decl, ";")
    .map((d) => d.trim().replace(/\s+/g, " "))
    .filter(Boolean)
    .join("; ");
}

/** 递归解析 CSS，返回规则多重集（数组，可重复）。嵌套在 @media / @container 里的规则连同外层 prelude 一起作为规则身份的一部分。 */
function parseRules(css, ancestors, out) {
  let i = 0;
  const n = css.length;
  while (i < n) {
    while (i < n && /\s/.test(css[i])) i++;
    if (i >= n) break;
    let j = i;
    let depth = 0;
    while (j < n) {
      const c = css[j];
      if (c === "(") depth++;
      else if (c === ")") depth--;
      else if (depth === 0 && (c === "{" || c === ";")) break;
      j++;
    }
    const prelude = css.slice(i, j).trim();
    if (j >= n) break;
    if (css[j] === ";") {
      i = j + 1;
      continue;
    }
    let bdepth = 1;
    let k = j + 1;
    while (k < n && bdepth > 0) {
      if (css[k] === "{") bdepth++;
      else if (css[k] === "}") bdepth--;
      if (bdepth === 0) break;
      k++;
    }
    const blockContent = css.slice(j + 1, k);
    i = k + 1;
    if (prelude.startsWith("@")) {
      // @layer 只是构建时按层组织的包装，不改变规则本身，比较时当透明层：不进祖先链。
      const nextAncestors = /^@layer\b/.test(prelude) ? ancestors : [...ancestors, normalizeAtPrelude(prelude)];
      parseRules(blockContent, nextAncestors, out);
    } else {
      const normSel = normalizeSelector(prelude);
      const normDecl = normalizeDecl(blockContent);
      out.push([...ancestors, normSel].join(" § ") + " { " + normDecl + " }");
    }
  }
  return out;
}

function toRules(css) {
  return parseRules(stripComments(css), [], []);
}

function multisetDiff(expected, actual) {
  const count = (arr) => {
    const m = new Map();
    for (const item of arr) m.set(item, (m.get(item) ?? 0) + 1);
    return m;
  };
  const e = count(expected);
  const a = count(actual);
  const missing = [];
  const extra = [];
  for (const [rule, n] of e) {
    const have = a.get(rule) ?? 0;
    if (have < n) missing.push({ rule, missing: n - have });
  }
  for (const [rule, n] of a) {
    const want = e.get(rule) ?? 0;
    if (n > want) extra.push({ rule, extra: n - want });
  }
  return { missing, extra };
}

if (!fs.existsSync(originalPath)) {
  console.error(`找不到原文件：${originalPath}`);
  process.exit(1);
}
if (!fs.existsSync(builtPath)) {
  console.error(`找不到构建产物：${builtPath}（先跑 pnpm build）`);
  process.exit(1);
}

const originalCss = fs.readFileSync(originalPath, "utf8");
const builtCss = fs.readFileSync(builtPath, "utf8");

const expectedRules = [...toRules(originalCss), ...toRules(ALLOWED_ADDITIONS)];
const actualRules = toRules(builtCss);

const { missing, extra } = multisetDiff(expectedRules, actualRules);

if (missing.length === 0 && extra.length === 0) {
  console.log(`等价校验通过：${actualRules.length} 条规则（原文件 ${toRules(originalCss).length} 条 + 新增 ${toRules(ALLOWED_ADDITIONS).length} 条）`);
  process.exit(0);
}

if (missing.length) {
  console.log(`缺失 ${missing.length} 条（产物里没有，原文件 + 新增里有）：`);
  for (const { rule, missing: m } of missing) console.log(`  ×${m}  ${rule}`);
}
if (extra.length) {
  console.log(`多出 ${extra.length} 条（产物里有，原文件 + 新增里没有）：`);
  for (const { rule, extra: e } of extra) console.log(`  ×${e}  ${rule}`);
}
process.exit(1);

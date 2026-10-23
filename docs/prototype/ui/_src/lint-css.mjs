// admin.css 的令牌纪律检查（与 36 §六 计划的 stylelint 规则一致）：
// 令牌段（第 1、2 节）之外——不许十六进制颜色与 rgb()/rgba()；font-size、border-radius、box-shadow、z-index 只能用 var(--npa-*)；不许 !important（减少动态那条除外）；
// 组件段不许直接引用基础色板（--npa-gray-*、--npa-ink-*、--npa-green-* 等），只能用语义令牌。
// 用法：node lint-css.mjs [文件]，有问题时退出码 1。
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const file = process.argv[2] || path.join(here, '..', 'assets', 'admin.css');
const lines = fs.readFileSync(file, 'utf8').split(/\r?\n/);
const start = lines.findIndex((l) => l.includes('3. 基础'));
const PRIMITIVE = /--npa-(gray|ink|green|amber|red|blue|white|black)-[a-z0-9]+/;
const problems = [];
let inReducedMotion = false;
for (let i = start; i < lines.length; i++) {
  const line = lines[i].replace(/\/\*.*?\*\//g, '');
  if (line.includes('prefers-reduced-motion')) inReducedMotion = true;
  const add = (msg) => problems.push(`${i + 1}: ${msg} | ${lines[i].trim().slice(0, 110)}`);
  if (/#[0-9a-fA-F]{3,8}\b/.test(line)) add('十六进制颜色');
  if (/\brgba?\(/.test(line)) add('rgb()');
  if (!inReducedMotion && /!important/.test(line)) add('!important');
  if (PRIMITIVE.test(line)) add('直接用了基础色板');
  for (const m of line.matchAll(/(font-size|border-radius|box-shadow|z-index)\s*:\s*([^;}]+)/g)) {
    const v = m[2].trim();
    const ok = /^var\(--npa-[a-z0-9-]+\)$/.test(v) || /^calc\(var\(--npa-[a-z0-9-]+\)[^)]*\)$/.test(v) || v === 'none' || v === '0' || v === 'inherit'
      || (m[1] === 'border-radius' && /^(var\(--npa-[a-z0-9-]+\)|0)( (var\(--npa-[a-z0-9-]+\)|0)){1,3}$/.test(v))
      || (m[1] === 'box-shadow' && /^var\(--npa-[a-z0-9-]+\)(, var\(--npa-[a-z0-9-]+\))*$/.test(v));
    if (!ok) add(`${m[1]} 没用令牌`);
  }
}
if (problems.length) { console.log(problems.join('\n')); console.log(`共 ${problems.length} 处`); process.exit(1); }
console.log('令牌纪律检查通过');

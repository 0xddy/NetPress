// 把规范板与页面排进画布索引：读画布当前的 canvas.json（先用 Artifact read 取下来），按左侧导航与页面分组排成几行，高度取 heights.json 的实测值。
// 用法：node canvas-layout.mjs <读到的 canvas.json> [输出，默认 out/canvas/project/canvas.json]
// 只改这里列出的画板与 t2 起的标题，其它画板（图标集、S1 早期稿、侧栏组件）和笔记原样保留。
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const src = process.argv[2];
const out = process.argv[3] || path.join(here, 'out', 'canvas', 'project', 'canvas.json');
const c = JSON.parse(fs.readFileSync(src, 'utf8'));
const H = JSON.parse(fs.readFileSync(path.join(here, 'heights.json'), 'utf8'));
const metas = Object.fromEntries(JSON.parse(fs.readFileSync(path.join(here, 'manifest.json'), 'utf8')).map((m) => [m.id, m]));

// 每行：标题笔记 id、标题、画板 id（与 build.mjs 的 DOC_NAV、F0 概览的页面分组同序）
const ROWS = [
  ['t2', '设计规范 · 概览与设计令牌', ['F0', 'F1', 'F2', 'F3']],
  ['t3', '设计规范 · 常用组件（左侧导航可点）', ['C1', 'C4', 'C5', 'C2', 'C10', 'C11', 'C14', 'C3', 'C6', 'C13', 'C7', 'C12', 'C8', 'C9']],
  ['t4', '页面 · 外壳、登录与内容', ['P01', 'P02', 'P03', 'P03b', 'P04', 'P05', 'P06', 'P06b']],
  ['t5', '页面 · 分类、评论、菜单、媒体与用户', ['P07', 'P08', 'P09', 'P10', 'P11', 'P12', 'P13', 'P14', 'P15']],
  ['t6', '页面 · 外观与插件', ['P16', 'P17', 'P17b', 'P18', 'P19', 'P20', 'P21']],
  ['t7', '页面 · 设置与工具', ['P22', 'P23', 'P24', 'P25', 'P25b', 'P26']],
  ['t8', '页面 · 安装、整页状态与手机', ['P27', 'P27b', 'P28', 'P28b', 'P28c', 'P28d', 'M01']],
];
const Y0 = 4400, GAP_X = 1520, ROW_GAP = 380;
const prefix = (id) => (id === 'F0' ? '规范 · ' : id[0] === 'F' ? '令牌 · ' : id[0] === 'C' ? '组件 · ' : id + ' · ');

let y = Y0;
for (const [note, text, ids] of ROWS) {
  const present = ids.filter((id) => metas[id] && H[metas[id].stem]);
  if (!present.length) continue;
  present.forEach((id, i) => {
    const m = metas[id];
    const key = m.stem + '.dc.html';
    c.boards[key] = { x: i * GAP_X, y, w: 1440, h: H[m.stem], title: prefix(id) + m.title, expand: 'fill', is_interactive: true };
    if (!c.order.includes(key)) c.order.push(key);
  });
  c.notes[note] = { ...(c.notes[note] || {}), x: 0, y: y - 260, text, kind: 'title1', maxW: present.length * GAP_X - 80 };
  console.log(note, 'y =', y, '·', present.length, '张');
  y += Math.max(...present.map((id) => H[metas[id].stem])) + ROW_GAP;
}
fs.mkdirSync(path.dirname(out), { recursive: true });
fs.writeFileSync(out, JSON.stringify(c, null, 1));

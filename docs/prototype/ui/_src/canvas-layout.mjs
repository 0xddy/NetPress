// 把规范板排进画布索引：读画布当前的 canvas.json（先用 Artifact read 取下来），按左侧导航的顺序排两行，高度取 heights.json 的实测值。
// 用法：node canvas-layout.mjs <读到的 canvas.json> [输出，默认 out/canvas/project/canvas.json]
// 只改 F* / C* 画板与 t2、t3 两条标题，其它画板和笔记原样保留。
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const src = process.argv[2];
const out = process.argv[3] || path.join(here, 'out', 'canvas', 'project', 'canvas.json');
const c = JSON.parse(fs.readFileSync(src, 'utf8'));
const H = JSON.parse(fs.readFileSync(path.join(here, 'heights.json'), 'utf8'));
const metas = Object.fromEntries(JSON.parse(fs.readFileSync(path.join(here, 'manifest.json'), 'utf8')).map((m) => [m.id, m]));

// 与 build.mjs 的 DOC_NAV 同序
const row1 = ['F0', 'F1', 'F2', 'F3'];
const row2 = ['C1', 'C4', 'C5', 'C2', 'C10', 'C11', 'C14', 'C3', 'C6', 'C13', 'C7', 'C12', 'C8', 'C9'];
const Y1 = 4400, GAP_X = 1520, ROW_GAP = 380;
const y2 = Y1 + Math.max(...row1.map((id) => H[metas[id].stem])) + ROW_GAP;
const title = (m) => (m.id.startsWith('F') ? (m.id === 'F0' ? '规范 · ' : '令牌 · ') : '组件 · ') + m.title;

for (const [row, y] of [[row1, Y1], [row2, y2]]) {
  row.forEach((id, i) => {
    const m = metas[id];
    const key = m.stem + '.dc.html';
    c.boards[key] = { x: i * GAP_X, y, w: 1440, h: H[m.stem], title: title(m), expand: 'fill', is_interactive: true };
    if (!c.order.includes(key)) c.order.push(key);
  });
}
c.notes.t2 = { ...(c.notes.t2 || {}), x: 0, y: Y1 - 260, text: '设计规范 · 概览与设计令牌', kind: 'title1', maxW: row1.length * GAP_X - 80 };
c.notes.t3 = { ...(c.notes.t3 || {}), x: 0, y: y2 - 260, text: '设计规范 · 常用组件（左侧导航可点）', kind: 'title1', maxW: row2.length * GAP_X - 80 };
fs.mkdirSync(path.dirname(out), { recursive: true });
fs.writeFileSync(out, JSON.stringify(c, null, 1));
console.log('第二行 y =', y2, '；画板', row1.length + row2.length, '张');

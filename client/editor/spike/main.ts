/**
 * 第 1 周技术验证页：起一个 N 段的文档（?blocks=200），量每次按键到下一帧的延迟，暴露 window.spike 给 Playwright。
 */
import type { BlockTree } from "@netpress/editor-sdk";
import { h, render } from "preact";
import { redo, undo } from "prosemirror-history";
import { TextSelection } from "prosemirror-state";
import { createCanvas, wrapSelectionInList } from "../src/canvas/create";
import { CORE_BLOCKS } from "../src/schema/definitions";
import { BlockTools } from "../src/toolbar/BlockTools";
import { createStore, type EditorStore } from "../src/ui/store";
import "../src/editor.css";

const params = new URLSearchParams(location.search);
const count = Math.max(1, Number(params.get("blocks") ?? "200"));

function sampleTree(n: number): BlockTree {
  const blocks: BlockTree["blocks"][number][] = [];
  for (let i = 0; i < n; i++) {
    const kind = i % 10;
    if (kind === 0)
      blocks.push({
        id: `h${i}`,
        type: "core/heading",
        attrs: { text: `第 ${i / 10 + 1} 节`, level: 2 },
      });
    else if (kind === 5)
      blocks.push({
        id: `l${i}`,
        type: "core/list",
        children: [
          { id: `l${i}a`, type: "core/list-item", attrs: { text: "第一点" } },
          { id: `l${i}b`, type: "core/list-item", attrs: { text: "第二点 <strong>加粗</strong>" } },
        ],
      });
    else
      blocks.push({
        id: `p${i}`,
        type: "core/paragraph",
        attrs: {
          text: `第 ${i} 段。这是一段用来验证输入延迟的中文文字，长度与普通文章接近，<em>含行内格式</em>与<a href="/x">链接</a>。`,
        },
      });
  }
  return { v: 1, blocks };
}

const samples: number[] = [];
let pending: number | null = null;
let store: EditorStore | undefined;

const canvas = createCanvas(document.getElementById("editor")!, {
  definitions: CORE_BLOCKS,
  tree: sampleTree(count),
  onTransaction(transaction) {
    store?.notify(transaction);
    if (pending === null || !transaction.docChanged) return;
    const started = pending;
    pending = null;
    requestAnimationFrame(() => samples.push(performance.now() - started));
  },
});

// 仅拖动验收挂载生产工具栏，长文延迟基准仍只运行画布。
if (params.get("tools") === "1") {
  store = createStore(canvas, null);
  render(
    h(BlockTools, {
      store,
      container: document.getElementById("editor-container")!,
      announce: (text: string) => {
        document.getElementById("stats")!.textContent = text;
      },
    }),
    document.getElementById("block-tools")!,
  );
}

// 起点用 beforeinput：键盘按键与输入法、Playwright 的 insertText 都会触发它；keydown 只在物理按键时有
canvas.view.dom.addEventListener("beforeinput", () => {
  pending = performance.now();
});

document.getElementById("count")!.textContent = String(canvas.view.state.doc.childCount);
document
  .getElementById("undo")!
  .addEventListener("click", () => undo(canvas.view.state, canvas.view.dispatch));
document
  .getElementById("redo")!
  .addEventListener("click", () => redo(canvas.view.state, canvas.view.dispatch));
document
  .getElementById("list")!
  .addEventListener("click", () => wrapSelectionInList(canvas, false));

function percentile(values: number[], p: number): number {
  if (values.length === 0) return 0;
  const sorted = [...values].sort((a, b) => a - b);
  return sorted[Math.min(sorted.length - 1, Math.floor((sorted.length - 1) * p))]!;
}

const spike = {
  canvas,
  samples,
  stats() {
    const stats = {
      count: samples.length,
      p50: percentile(samples, 0.5),
      p95: percentile(samples, 0.95),
      max: Math.max(0, ...samples),
    };
    document.getElementById("stats")!.textContent =
      `n=${stats.count} p50=${stats.p50.toFixed(1)}ms p95=${stats.p95.toFixed(1)}ms max=${stats.max.toFixed(1)}ms`;
    return stats;
  },
  reset() {
    samples.length = 0;
  },
  /** 把光标放到最后一个区块末尾。 */
  focusEnd() {
    const { view } = canvas;
    const end = view.state.doc.content.size - 1;
    view.focus();
    view.dispatch(
      view.state.tr
        .setSelection(TextSelection.near(view.state.doc.resolve(end), -1))
        .scrollIntoView(),
    );
  },
  /** 选中最后一个区块里的全部文字。 */
  selectLast() {
    const { view } = canvas;
    const doc = view.state.doc;
    const last = doc.child(doc.childCount - 1);
    const from = doc.content.size - last.nodeSize + 1;
    view.focus();
    view.dispatch(
      view.state.tr.setSelection(TextSelection.create(doc, from, from + last.content.size)),
    );
  },
  /** 在文档末尾插一份第一个区块的副本（id 相同，由编辑器补成新 id）。 */
  insertCopyOfFirst() {
    const { view } = canvas;
    view.dispatch(view.state.tr.insert(view.state.doc.content.size, view.state.doc.child(0)));
  },
  tree: () => canvas.getTree(),
  text: () => canvas.view.state.doc.textContent,
  blockCount: () => canvas.view.state.doc.childCount,
};

declare global {
  interface Window {
    spike: typeof spike;
  }
}
window.spike = spike;

// 调试：最后一次到达文档的按键（Playwright 发的键长什么样、编辑器有没有处理）
document.addEventListener("keydown", (event) => {
  (window as unknown as { lastKey: unknown }).lastKey = {
    key: event.key,
    code: event.code,
    ctrl: event.ctrlKey,
    target: (event.target as HTMLElement | null)?.className ?? "",
    prevented: event.defaultPrevented,
    active: document.activeElement?.className ?? "",
    selection: [canvas.view.state.selection.from, canvas.view.state.selection.to],
  };
});

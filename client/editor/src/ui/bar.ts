/**
 * 编辑器工具条（E1 顶部那一行）：第 4 周只有撤销 / 重做与字数、块数；插入器、列表视图、检查器的按钮第 5、6 周补上。
 * 纯 DOM，用 npui 的类名；图标路径与规范图标集一致。
 */
import { redo, undo, redoDepth, undoDepth } from "prosemirror-history";
import type { EditorView } from "prosemirror-view";

const ICONS: Record<string, string> = {
  undo: "M9 14L4 9l5-5M4 9h10.5a5.5 5.5 0 0 1 0 11H11",
  redo: "M15 14l5-5-5-5M20 9H9.5a5.5 5.5 0 0 0 0 11H13",
};

function icon(name: string): SVGElement {
  const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
  svg.setAttribute("width", "18");
  svg.setAttribute("height", "18");
  svg.setAttribute("viewBox", "0 0 24 24");
  svg.setAttribute("aria-hidden", "true");
  svg.setAttribute("focusable", "false");
  svg.setAttribute("fill", "none");
  svg.setAttribute("stroke", "currentColor");
  svg.setAttribute("stroke-width", "1.75");
  svg.setAttribute("stroke-linecap", "round");
  svg.setAttribute("stroke-linejoin", "round");
  const path = document.createElementNS("http://www.w3.org/2000/svg", "path");
  path.setAttribute("d", ICONS[name] ?? "");
  svg.appendChild(path);
  return svg;
}

function button(label: string, name: string, onClick: () => void): HTMLButtonElement {
  const el = document.createElement("button");
  el.type = "button";
  el.className = "np-icon-btn";
  el.setAttribute("aria-label", label);
  el.title = label;
  el.appendChild(icon(name));
  el.addEventListener("mousedown", (event) => event.preventDefault()); // 别把焦点从画布抢走
  el.addEventListener("click", onClick);
  return el;
}

/** 字数（中文按字、英文按词粗略数）与块数。 */
export function countWords(text: string): number {
  const cjk = (text.match(/[㐀-鿿豈-﫿]/g) ?? []).length;
  const words = (text.replace(/[㐀-鿿豈-﫿]/g, " ").match(/[A-Za-z0-9_'-]+/g) ?? []).length;
  return cjk + words;
}

/** 工具条句柄。 */
export interface Bar {
  readonly element: HTMLElement;
  /** 文档变了之后刷新按钮可用态与计数。 */
  update(): void;
}

/** 建工具条。 */
export function createBar(view: EditorView): Bar {
  const element = document.createElement("div");
  element.className = "npe-bar";
  element.setAttribute("role", "toolbar");
  element.setAttribute("aria-label", "编辑器");

  const undoButton = button("撤销", "undo", () => undo(view.state, view.dispatch));
  const redoButton = button("重做", "redo", () => redo(view.state, view.dispatch));
  const stats = document.createElement("span");
  stats.className = "npe-bar__stats np-text-sm np-muted";

  element.append(undoButton, redoButton, stats);

  const update = () => {
    undoButton.disabled = undoDepth(view.state) === 0;
    redoButton.disabled = redoDepth(view.state) === 0;
    const words = countWords(view.state.doc.textContent);
    stats.textContent = `${words.toLocaleString("zh-CN")} 字 · ${view.state.doc.childCount} 个区块`;
  };
  update();
  return { element, update };
}

/**
 * 节点视图的「外壳」DOM 小件：空态盒、提示条、按钮、隐藏的文件框。
 * 都是 contenteditable=false 的普通 DOM（ProseMirror 管不到的地方），样式在 editor.css 的 .npe-ph / .npe-notice 一节。
 * 文案按规范（_src/COPY.md）：短句、说用户此刻要做的事。
 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { h, render } from "preact";
import { NodeSelection } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { iconSvg } from "../../ui/icon";
import "./media-placeholder.css";

export interface ChromeButton {
  readonly label: string;
  readonly icon?: string | undefined;
  readonly primary?: boolean | undefined;
  readonly danger?: boolean | undefined;
  readonly onClick: () => void;
}

/** 造元素。 */
export function el<K extends keyof HTMLElementTagNameMap>(
  tag: K,
  className?: string,
  text?: string,
): HTMLElementTagNameMap[K] {
  const element = document.createElement(tag);
  if (className) element.className = className;
  if (text !== undefined) element.textContent = text;
  return element;
}

/** 规范按钮（np-btn）；按下不抢画布焦点。 */
export function button(spec: ChromeButton): HTMLButtonElement {
  const classes = ["np-btn", "np-btn--sm"];
  if (spec.primary) classes.push("np-btn--primary");
  if (spec.danger) classes.push("np-btn--ghost", "np-btn--danger");
  const node = el("button", classes.join(" "));
  node.type = "button";
  if (spec.icon) node.appendChild(iconSvg(spec.icon, 16));
  node.appendChild(document.createTextNode(spec.label));
  node.addEventListener("mousedown", (event) => event.preventDefault());
  node.addEventListener("click", (event) => {
    event.preventDefault();
    spec.onClick();
  });
  return node;
}

/** 图标按钮（np-icon-btn），给角标与格子上的小操作。 */
export function iconButton(label: string, icon: string, onClick: () => void): HTMLButtonElement {
  const node = el("button", "np-icon-btn np-icon-btn--sm");
  node.type = "button";
  node.setAttribute("aria-label", label);
  node.title = label;
  node.appendChild(iconSvg(icon, 16));
  node.addEventListener("mousedown", (event) => event.preventDefault());
  node.addEventListener("click", (event) => {
    event.preventDefault();
    onClick();
  });
  return node;
}

export interface PlaceholderSpec {
  readonly icon: string;
  readonly title: string;
  /** 使用后台组件的空态外观，提示放在标题和操作之间。 */
  readonly media?: boolean;
  /** 一句提示（没有可做的事时说去哪里填）。 */
  readonly hint?: string | undefined;
  readonly actions: readonly ChromeButton[];
}

/**
 * 空态盒（E1 原子区块的虚线框，第 7 周补成「图标 + 名字 + 动作 + 提示」）：
 * 选择 / 上传 / 粘贴地址之类的动作放一行，提示用小字。
 */
export function placeholderBox(spec: PlaceholderSpec): HTMLElement {
  const box = el("div", spec.media ? "npe-ph npe-ph--media" : "npe-ph");
  box.setAttribute("contenteditable", "false");
  const head = el("div", "npe-ph__head");
  const icon = el("span", "npe-ph__icon");
  if (spec.media) render(h(WpIcon, { name: spec.icon }), icon);
  else icon.appendChild(iconSvg(spec.icon, 20));
  head.appendChild(icon);
  head.appendChild(el("span", "npe-ph__title", spec.title));
  box.appendChild(head);
  const hint = spec.hint ? el("p", "npe-ph__hint", spec.hint) : null;
  if (spec.media && hint) box.appendChild(hint);
  if (spec.actions.length > 0) {
    const row = el("div", "npe-ph__actions");
    for (const action of spec.actions) row.appendChild(button(action));
    box.appendChild(row);
  }
  if (!spec.media && hint) box.appendChild(hint);
  return box;
}

export interface NoticeSpec {
  readonly tone: "warning" | "error" | "info";
  readonly text: string;
  readonly actions: readonly ChromeButton[];
}

/** 提示条（E1「图片找不到了…」那种）：图标 + 一句话 + 动作。 */
export function notice(spec: NoticeSpec): HTMLElement {
  const bar = el("div", `npe-notice npe-notice--${spec.tone}`);
  bar.setAttribute("contenteditable", "false");
  bar.setAttribute("role", spec.tone === "info" ? "status" : "alert");
  const icon = el("span", "npe-notice__icon");
  icon.appendChild(iconSvg(spec.tone === "info" ? "info" : "warning", 16));
  bar.appendChild(icon);
  bar.appendChild(el("span", "npe-notice__text", spec.text));
  if (spec.actions.length > 0) {
    const row = el("span", "npe-notice__actions");
    for (const action of spec.actions) row.appendChild(button(action));
    bar.appendChild(row);
  }
  return bar;
}

/** 隐藏的文件框：点「上传」时打开系统选文件；选完回调。 */
export function fileInput(
  accept: string,
  multiple: boolean,
  onFiles: (files: File[]) => void,
): HTMLInputElement {
  const input = el("input", "npe-file");
  input.type = "file";
  input.accept = accept;
  input.multiple = multiple;
  input.tabIndex = -1;
  input.setAttribute("aria-hidden", "true");
  input.addEventListener("change", () => {
    const files = input.files ? [...input.files] : [];
    input.value = "";
    if (files.length > 0) onFiles(files);
  });
  return input;
}

/** 上传中的遮罩（预览图上盖一条「上传中…」）。 */
export function uploadingOverlay(): HTMLElement {
  const overlay = el("div", "npe-uploading");
  overlay.setAttribute("contenteditable", "false");
  overlay.setAttribute("role", "status");
  overlay.appendChild(el("span", "npe-uploading__bar"));
  overlay.appendChild(el("span", "npe-uploading__text", __("Chrome.Uploading")));
  return overlay;
}

/**
 * 点外壳（图、格子、预览框——不是按钮 / 输入框 / 链接）就把整块选中：与原子区块同一个手感，
 * 工具栏与检查器跟着过来。ProseMirror 自己对「有内容的节点」只会把光标放进内容里（说明），所以这里接管。
 */
export function selectOnMouseDown(
  chrome: HTMLElement,
  view: EditorView,
  getPos: () => number | undefined,
): void {
  chrome.addEventListener("mousedown", (event) => {
    if (event.button !== 0) return;
    // 按钮 / 输入框 / 链接自己处理；别拿 [contenteditable] 当条件——整个画布都是 contenteditable
    const target = event.target;
    if (target instanceof Element && target.closest("button, input, a, textarea, select") !== null)
      return;
    const pos = getPos();
    if (pos === undefined) return;
    event.preventDefault();
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
    view.focus();
  });
}

/** 事件是不是落在外壳（按钮、输入框）里——是就不交给 ProseMirror。 */
export function inChrome(event: Event, chrome: Element): boolean {
  const target = event.target;
  return target instanceof Node && chrome.contains(target);
}

/** 自定义媒体节点由视图持有根元素，采用与前台相同的区块宽度和浮动类。 */
export function alignMediaView(dom: HTMLElement, alignment: unknown): void {
  for (const value of ["left", "center", "right", "wide", "full"])
    dom.classList.toggle(`align${value}`, alignment === value);
}

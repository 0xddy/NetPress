// 最小区块编辑器（规范 35 的 P05「正文」、规范 36 的行为层）。
// 挂载：[data-np-blocks="<存区块树 JSON 的 textarea 的选择器>"]，可选 data-np-media="<MIME 前缀>"（选图时传给媒体选择器）。
// 容器里的结构全由脚本生成：工具条（段落 / 标题 / 列表 / 引用 / 图片 / 分隔线六个插入按钮）+ 区块列表；
// 每个区块一行：拖柄（这周只是视觉）、内容、上移 / 下移 / 删除（悬停或聚焦时出现）。
// 每次改动都把新 JSON 写回 textarea 并在它上面派发 input（冒泡）——页面的离开确认（behaviors/leave.ts）
// 与自动保存（behaviors/editor.ts）靠这个事件感知。textarea 被页面改了（纯文本模式切回来）则在它的 change 上重新读一遍。
// 编辑器不认识的区块只显示一条提示，能上下移动、能删，保存时原样写回（见 editor/model.ts）。
// init() 幂等：document 级事件委托只装一次，容器挂载按元素记（增强导航换了 DOM 会重新挂）。

import type { MediaChoice } from "../behaviors/media-picker";
import { closestFrom, make } from "../behaviors/util";
import { icon } from "./icons";
import type { BlockDoc, EditorBlock, KnownKind } from "./model";
import { createBlock, parse, serialize } from "./model";
import { sanitizeInline, textToInline } from "./sanitize";

export { toText } from "./model";

/** 媒体选择器在不在（由 behaviors/media-picker 挂上来，可能还没接上）。 */
function hasPicker(): boolean {
  return typeof window.npui?.pickMedia === "function";
}

interface EditorState {
  container: HTMLElement;
  textarea: HTMLTextAreaElement;
  doc: BlockDoc;
  /** 最后有焦点的区块序号（插入位置按它算）；-1 表示没有。 */
  active: number;
}

/** 工具条上的六个插入按钮。 */
const INSERTS: ReadonlyArray<{ kind: KnownKind; icon: string; label: string }> = [
  { kind: "paragraph", icon: "paragraph", label: "段落" },
  { kind: "heading", icon: "heading", label: "标题" },
  { kind: "list", icon: "list", label: "列表" },
  { kind: "quote", icon: "quote", label: "引用" },
  { kind: "image", icon: "media", label: "图片" },
  { kind: "separator", icon: "divider", label: "分隔线" },
];

const KIND_LABEL: Readonly<Record<KnownKind, string>> = {
  paragraph: "段落",
  heading: "标题",
  list: "列表",
  quote: "引用",
  image: "图片",
  separator: "分隔线",
};

const states = new WeakMap<HTMLElement, EditorState>();
let installed = false;

/** 装上区块编辑器（幂等）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
    document.addEventListener("input", onInput);
    document.addEventListener("change", onChange);
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("paste", onPaste);
    document.addEventListener("focusin", onFocusIn);
  }

  for (const container of document.querySelectorAll<HTMLElement>("[data-np-blocks]")) {
    mount(container);
  }
}

function mount(container: HTMLElement): void {
  const selector = container.dataset["npBlocks"] ?? "";
  const textarea = selector.length > 0 ? document.querySelector<HTMLTextAreaElement>(selector) : null;
  if (textarea === null) {
    return;
  }

  const existing = states.get(container);
  if (existing !== undefined && existing.textarea === textarea) {
    // 已经挂过了：别把用户改到一半的东西冲掉
    return;
  }

  const state: EditorState = { container, textarea, doc: parse(textarea.value), active: -1 };
  states.set(container, state);
  container.classList.add("np-editor");
  container.replaceChildren(toolbar(), make("div", "np-editor__blocks"));
  render(state);
}

function stateOf(element: Element): EditorState | null {
  const container = element.closest<HTMLElement>("[data-np-blocks]");
  return container === null ? null : (states.get(container) ?? null);
}

// ——— 画 ———

function toolbar(): HTMLElement {
  const bar = make("div", "np-editor__toolbar np-row");
  bar.setAttribute("role", "toolbar");
  bar.setAttribute("aria-label", "插入区块");
  for (const entry of INSERTS) {
    const button = make("button", "np-icon-btn");
    button.type = "button";
    button.dataset["npInsert"] = entry.kind;
    button.setAttribute("aria-label", entry.label);
    button.title = entry.label;
    button.append(icon(entry.icon, 18));
    bar.append(button);
  }

  return bar;
}

function tool(name: string, label: string, iconName: string): HTMLButtonElement {
  const button = make("button", "np-icon-btn np-icon-btn--sm");
  button.type = "button";
  button.dataset[name] = "";
  button.setAttribute("aria-label", label);
  button.title = label;
  button.append(icon(iconName, 16));
  return button;
}

function option(label: string, pressed: boolean, data: Record<string, string>): HTMLButtonElement {
  const button = make("button", "np-block__opt", label);
  button.type = "button";
  button.setAttribute("aria-pressed", pressed ? "true" : "false");
  for (const [key, value] of Object.entries(data)) {
    button.dataset[key] = value;
  }

  return button;
}

/** 区块上方那行小字（种类，带这个种类自己的开关）。段落没有这一行。 */
function kindRow(block: EditorBlock): HTMLElement | null {
  if (block.kind === "paragraph" || block.kind === "unknown") {
    return null;
  }

  const row = make("div", "np-block__kind");
  row.append(make("span", undefined, KIND_LABEL[block.kind]));
  if (block.kind === "heading") {
    for (const level of [2, 3]) {
      const button = option(String(level), block.level === level, { npLevel: String(level) });
      button.setAttribute("aria-label", `标题 ${level}`);
      row.append(button);
    }
  }

  if (block.kind === "list") {
    row.append(option("编号", block.ordered, { npOrdered: "" }));
  }

  return row;
}

function editable(tag: "p" | "h1" | "h2" | "h3" | "h4" | "h5" | "h6" | "li", html: string, label: string): HTMLElement {
  const element = make(tag, "np-block__text");
  element.contentEditable = "true";
  element.dataset["npText"] = "";
  element.setAttribute("role", "textbox");
  element.setAttribute("aria-label", label);
  element.setAttribute("aria-multiline", "false");
  element.innerHTML = sanitizeInline(html);
  return element;
}

function attrInput(name: string, label: string, value: string): HTMLInputElement {
  const input = make("input", "np-input np-input--sm");
  input.type = "text";
  input.dataset["npAttr"] = name;
  input.setAttribute("aria-label", label);
  input.placeholder = label;
  input.value = value;
  return input;
}

function headingTag(level: number): "h1" | "h2" | "h3" | "h4" | "h5" | "h6" {
  switch (level) {
    case 1:
      return "h1";
    case 3:
      return "h3";
    case 4:
      return "h4";
    case 5:
      return "h5";
    case 6:
      return "h6";
    default:
      return "h2";
  }
}

function imageBody(block: Extract<EditorBlock, { kind: "image" }>): HTMLElement {
  const body = make("div", "np-stack np-stack--sm");
  if (block.url.length > 0) {
    const image = make("img", "np-block__img");
    image.src = block.url;
    image.alt = block.alt;
    if (block.width !== null) {
      image.width = block.width;
    }

    if (block.height !== null) {
      image.height = block.height;
    }

    body.append(image);
  } else {
    body.append(make("div", "np-block__empty", "还没选图片"));
  }

  const row = make("div", "np-row");
  const pick = make("button", "np-btn np-btn--sm", block.url.length > 0 ? "更换" : "选择图片");
  pick.type = "button";
  pick.dataset["npPick"] = "";
  row.append(pick);
  if (!hasPicker()) {
    pick.disabled = true;
    row.append(make("span", "np-help", "媒体选择器不可用"));
  }

  body.append(row, attrInput("alt", "替代文本", block.alt), attrInput("caption", "说明", block.caption));
  return body;
}

function blockBody(block: EditorBlock): HTMLElement {
  const body = make("div", "np-block__body");
  const kind = kindRow(block);
  if (kind !== null) {
    body.append(kind);
  }

  switch (block.kind) {
    case "paragraph":
      body.append(editable("p", block.text, "段落"));
      break;
    case "heading":
      body.append(editable(headingTag(block.level), block.text, `标题 ${block.level}`));
      break;
    case "list": {
      const list = make(block.ordered ? "ol" : "ul", "np-block__list");
      block.items.forEach((item, index) => {
        const li = editable("li", item, `列表项 ${index + 1}`);
        li.dataset["npItem"] = String(index);
        list.append(li);
      });
      body.append(list);
      break;
    }
    case "quote": {
      const quote = make("blockquote", "np-block__quote");
      quote.append(editable("p", block.text, "引用"));
      quote.append(attrInput("citation", "出处", block.citation));
      body.append(quote);
      break;
    }
    case "image":
      body.append(imageBody(block));
      break;
    case "separator":
      body.append(make("hr", "np-block__rule"));
      break;
    case "unknown": {
      const note = make("div", "np-block__unknown");
      note.append(icon("code", 16));
      const text = make("span");
      text.append(make("code", undefined, block.type.length > 0 ? block.type : "未知区块"));
      text.append(make("span", undefined, " 不能在这里编辑，保存时原样保留。"));
      note.append(text);
      body.append(note);
      break;
    }
  }

  return body;
}

function blockRow(block: EditorBlock, index: number, total: number): HTMLElement {
  const row = make("div", "np-block");
  row.dataset["npBlock"] = String(index);
  const grip = make("span", "np-grip");
  grip.setAttribute("aria-hidden", "true");
  grip.append(icon("grip", 16));
  const tools = make("div", "np-block__tools");
  const up = tool("npMoveUp", "上移", "chevron-up");
  up.disabled = index === 0;
  const down = tool("npMoveDown", "下移", "chevron-down");
  down.disabled = index === total - 1;
  tools.append(up, down, tool("npRemove", "删除区块", "trash"));
  row.append(grip, blockBody(block), tools);
  return row;
}

function render(state: EditorState): void {
  const list = state.container.querySelector<HTMLElement>(".np-editor__blocks");
  if (list === null) {
    return;
  }

  const total = state.doc.blocks.length;
  list.replaceChildren(...state.doc.blocks.map((block, index) => blockRow(block, index, total)));
  if (total === 0) {
    list.append(make("p", "np-block__empty", "还没有内容。用上面的按钮插入第一个区块。"));
  }
}

// ——— 存 ———

function commit(state: EditorState): void {
  state.textarea.value = serialize(state.doc);
  state.textarea.dispatchEvent(new Event("input", { bubbles: true }));
}

// ——— 焦点 ———

function rowAt(state: EditorState, index: number): HTMLElement | null {
  return state.container.querySelector<HTMLElement>(`.np-block[data-np-block="${index}"]`);
}

function placeCaret(element: HTMLElement, where: "start" | "end"): void {
  const selection = window.getSelection();
  if (selection === null) {
    return;
  }

  const range = document.createRange();
  range.selectNodeContents(element);
  range.collapse(where === "start");
  selection.removeAllRanges();
  selection.addRange(range);
}

/** 聚焦某个区块里第一个能编辑的地方（没有就聚焦它的工具按钮）。 */
function focusBlock(state: EditorState, index: number, where: "start" | "end", item?: number): void {
  const row = rowAt(state, index);
  if (row === null) {
    return;
  }

  const field =
    (item === undefined ? null : row.querySelector<HTMLElement>(`[data-np-text][data-np-item="${item}"]`)) ??
    row.querySelector<HTMLElement>("[data-np-text]");
  if (field !== null) {
    field.focus();
    placeCaret(field, where);
    return;
  }

  row.querySelector<HTMLElement>("[data-np-pick], [data-np-attr], [data-np-move-down], [data-np-move-up]")?.focus();
}

/** 聚焦某个区块的移动按钮（连续点上移 / 下移时焦点跟着走）；按钮禁用了就换另一个。 */
function focusTool(state: EditorState, index: number, which: "up" | "down"): void {
  const row = rowAt(state, index);
  if (row === null) {
    return;
  }

  const up = row.querySelector<HTMLButtonElement>("[data-np-move-up]");
  const down = row.querySelector<HTMLButtonElement>("[data-np-move-down]");
  const first = which === "up" ? up : down;
  const second = which === "up" ? down : up;
  if (first !== null && !first.disabled) {
    first.focus();
    return;
  }

  second?.focus();
}

// ——— 改 ———

function insertAfterActive(state: EditorState, kind: KnownKind): void {
  const at = state.active >= 0 && state.active < state.doc.blocks.length ? state.active + 1 : state.doc.blocks.length;
  state.doc.blocks.splice(at, 0, createBlock(kind));
  state.active = at;
  render(state);
  commit(state);
  focusBlock(state, at, "end");
}

function move(state: EditorState, index: number, delta: number): void {
  const to = index + delta;
  if (to < 0 || to >= state.doc.blocks.length) {
    return;
  }

  const [block] = state.doc.blocks.splice(index, 1);
  if (block === undefined) {
    return;
  }

  state.doc.blocks.splice(to, 0, block);
  state.active = to;
  render(state);
  commit(state);
  focusTool(state, to, delta < 0 ? "up" : "down");
}

function remove(state: EditorState, index: number): void {
  if (index < 0 || index >= state.doc.blocks.length) {
    return;
  }

  state.doc.blocks.splice(index, 1);
  const next = Math.min(index, state.doc.blocks.length - 1);
  state.active = next;
  render(state);
  commit(state);
  if (next >= 0) {
    focusBlock(state, next, "end");
  } else {
    state.container.querySelector<HTMLElement>("[data-np-insert]")?.focus();
  }
}

function setText(state: EditorState, index: number, item: number | null, html: string): void {
  const block = state.doc.blocks[index];
  if (block === undefined) {
    return;
  }

  if (block.kind === "list") {
    if (item !== null && item >= 0 && item < block.items.length) {
      block.items[item] = html;
    }

    return;
  }

  if (block.kind === "paragraph" || block.kind === "heading" || block.kind === "quote") {
    block.text = html;
  }
}

function setAttr(state: EditorState, index: number, name: string, value: string): void {
  const block = state.doc.blocks[index];
  if (block === undefined) {
    return;
  }

  if (block.kind === "image") {
    if (name === "alt") {
      block.alt = value;
    } else if (name === "caption") {
      block.caption = value;
    }

    return;
  }

  if (block.kind === "quote" && name === "citation") {
    block.citation = value;
  }
}

/** 把某个 contenteditable 的当前内容读进模型并保存（不重画，光标不动）。 */
function syncField(state: EditorState, field: HTMLElement): void {
  const index = blockIndexOf(field);
  if (index < 0) {
    return;
  }

  const raw = field.dataset["npItem"];
  setText(state, index, raw === undefined ? null : Number.parseInt(raw, 10), sanitizeInline(field.innerHTML));
  commit(state);
}

function blockIndexOf(element: Element): number {
  const row = element.closest<HTMLElement>(".np-block");
  const raw = row?.dataset["npBlock"];
  return raw === undefined ? -1 : Number.parseInt(raw, 10);
}

function isEmptyField(field: HTMLElement): boolean {
  return (field.textContent ?? "").trim().length === 0;
}

function insertInline(field: HTMLElement, html: string): void {
  const template = document.createElement("template");
  template.innerHTML = html;
  const fragment = template.content;
  const last = fragment.lastChild;
  const selection = window.getSelection();
  const range = selection !== null && selection.rangeCount > 0 ? selection.getRangeAt(0) : null;
  if (range === null || !field.contains(range.commonAncestorContainer)) {
    field.append(fragment);
    return;
  }

  range.deleteContents();
  range.insertNode(fragment);
  if (last !== null) {
    range.setStartAfter(last);
    range.collapse(true);
    selection?.removeAllRanges();
    selection?.addRange(range);
  }
}

// ——— 事件 ———

function onFocusIn(event: FocusEvent): void {
  const target = closestFrom<HTMLElement>(event.target, ".np-block");
  if (target === null) {
    return;
  }

  const state = stateOf(target);
  const index = blockIndexOf(target);
  if (state !== null && index >= 0) {
    state.active = index;
  }
}

function onClick(event: MouseEvent): void {
  const control = closestFrom<HTMLElement>(
    event.target,
    "[data-np-insert], [data-np-move-up], [data-np-move-down], [data-np-remove], [data-np-level], [data-np-ordered], [data-np-pick]",
  );
  if (control === null) {
    return;
  }

  const state = stateOf(control);
  if (state === null) {
    return;
  }

  event.preventDefault();
  const insert = control.dataset["npInsert"];
  if (insert !== undefined) {
    insertAfterActive(state, insert as KnownKind);
    return;
  }

  const index = blockIndexOf(control);
  if (index < 0) {
    return;
  }

  if (control.hasAttribute("data-np-move-up")) {
    move(state, index, -1);
    return;
  }

  if (control.hasAttribute("data-np-move-down")) {
    move(state, index, 1);
    return;
  }

  if (control.hasAttribute("data-np-remove")) {
    remove(state, index);
    return;
  }

  const level = control.dataset["npLevel"];
  if (level !== undefined) {
    const block = state.doc.blocks[index];
    if (block?.kind === "heading") {
      block.level = Number.parseInt(level, 10);
      render(state);
      commit(state);
      focusBlock(state, index, "end");
    }

    return;
  }

  if (control.hasAttribute("data-np-ordered")) {
    const block = state.doc.blocks[index];
    if (block?.kind === "list") {
      block.ordered = !block.ordered;
      render(state);
      commit(state);
      focusBlock(state, index, "end");
    }

    return;
  }

  if (control.hasAttribute("data-np-pick")) {
    void pick(state, index);
  }
}

function onInput(event: Event): void {
  const target = event.target;
  if (!(target instanceof HTMLElement) || target instanceof HTMLTextAreaElement) {
    return;
  }

  const state = stateOf(target);
  if (state === null) {
    return;
  }

  if (target.hasAttribute("data-np-text")) {
    syncField(state, target);
    return;
  }

  const attr = target.dataset["npAttr"];
  if (attr !== undefined && target instanceof HTMLInputElement) {
    const index = blockIndexOf(target);
    if (index >= 0) {
      setAttr(state, index, attr, target.value);
      commit(state);
    }
  }
}

/** textarea 被页面改了（纯文本模式切回区块模式）：重新读一遍。 */
function onChange(event: Event): void {
  const target = event.target;
  if (!(target instanceof HTMLTextAreaElement)) {
    return;
  }

  for (const container of document.querySelectorAll<HTMLElement>("[data-np-blocks]")) {
    const state = states.get(container);
    if (state !== undefined && state.textarea === target && state.textarea.value !== serialize(state.doc)) {
      state.doc = parse(state.textarea.value);
      state.active = -1;
      render(state);
    }
  }
}

function onKeyDown(event: KeyboardEvent): void {
  const field = closestFrom<HTMLElement>(event.target, "[data-np-text]");
  if (field === null || event.isComposing) {
    return;
  }

  const state = stateOf(field);
  const index = blockIndexOf(field);
  if (state === null || index < 0) {
    return;
  }

  const block = state.doc.blocks[index];
  if (block === undefined) {
    return;
  }

  const raw = field.dataset["npItem"];
  const item = raw === undefined ? null : Number.parseInt(raw, 10);
  if (event.key === "Enter") {
    event.preventDefault();
    if (event.shiftKey) {
      insertInline(field, "<br>");
      syncField(state, field);
      return;
    }

    if (block.kind === "list" && item !== null) {
      block.items.splice(item + 1, 0, "");
      render(state);
      commit(state);
      focusBlock(state, index, "start", item + 1);
      return;
    }

    insertAfterActive(state, "paragraph");
    return;
  }

  if (event.key !== "Backspace" || !isEmptyField(field)) {
    return;
  }

  if (block.kind === "list" && item !== null) {
    event.preventDefault();
    block.items.splice(item, 1);
    if (block.items.length === 0) {
      remove(state, index);
      return;
    }

    render(state);
    commit(state);
    focusBlock(state, index, "end", Math.max(0, item - 1));
    return;
  }

  if (state.doc.blocks.length > 1) {
    event.preventDefault();
    const previous = Math.max(0, index - 1);
    state.doc.blocks.splice(index, 1);
    state.active = previous;
    render(state);
    commit(state);
    focusBlock(state, previous, "end");
  }
}

function onPaste(event: ClipboardEvent): void {
  const field = closestFrom<HTMLElement>(event.target, "[data-np-text]");
  if (field === null) {
    return;
  }

  const state = stateOf(field);
  if (state === null) {
    return;
  }

  event.preventDefault();
  const data = event.clipboardData;
  const html = data?.getData("text/html") ?? "";
  const inline = html.length > 0 ? sanitizeInline(html) : textToInline(data?.getData("text/plain") ?? "");
  insertInline(field, inline);
  syncField(state, field);
}

// ——— 选图 ———

function numberOrNull(value: unknown): number | null {
  return typeof value === "number" && Number.isFinite(value) ? Math.round(value) : null;
}

async function pick(state: EditorState, index: number): Promise<void> {
  const block = state.doc.blocks[index];
  if (block?.kind !== "image") {
    return;
  }

  const npui = window.npui;
  if (npui === undefined || !hasPicker()) {
    npui?.toast({ tone: "warning", text: "媒体选择器不可用" });
    return;
  }

  const mime = state.container.dataset["npMedia"] ?? "image/";
  let picked: MediaChoice[] | null = null;
  try {
    picked = await npui.pickMedia({ mime, multiple: false });
  } catch {
    window.npui?.toast({ tone: "warning", text: "没能打开媒体库。" });
    return;
  }

  const first = picked?.[0];
  if (first === undefined || typeof first.url !== "string" || first.url.length === 0) {
    return;
  }

  block.url = first.url;
  block.alt = typeof first.alt === "string" && first.alt.length > 0 ? first.alt : block.alt;
  block.width = numberOrNull(first.width);
  block.height = numberOrNull(first.height);
  block.mediaId = numberOrNull(first.id);
  render(state);
  commit(state);
  focusBlock(state, index, "end");
}

// 经典编辑器（照 WordPress 的「可视化 / 代码」编辑器）：@netpress/editor/classic，挂在内容编辑页的经典模式上。
// 服务端渲染了外壳（添加媒体、两个标签、textarea[name=content]、字数统计），没有脚本时就是一个能提交的 HTML 文本框；
// 这里补上：可视化视图（ProseMirror + TinyMCE 那样的两行工具条）、代码视图的快捷标签按钮、视图切换（记在 localStorage）、
// 添加媒体（window.npui.pickMedia）、字数统计、无干扰写作（全屏）。可视化里的改动随时写回 textarea 并派发 input，
// 表单级的自动保存与离开确认照常工作。

import { baseKeymap } from "prosemirror-commands";
import { history, redo, undo } from "prosemirror-history";
import { keymap } from "prosemirror-keymap";
import type { Node as PmNode } from "prosemirror-model";
import { EditorState, type Command } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { splitListItem } from "prosemirror-schema-list";
import { __, mediaPicker, type MediaChoice } from "@netpress/editor-sdk";
import { DASHICON_PATHS, FILLED_ICON_PATHS } from "../../../editor-sdk/src/ui/icons.g";
import {
  clearFormatting,
  currentAlign,
  currentFormat,
  currentLink,
  indent,
  inQuote,
  insertBlock,
  listType,
  mark,
  markActive,
  outdent,
  setAlign,
  setFormat,
  setLink,
  toggleList,
  toggleQuote,
} from "./commands";
import { countWords, parseHtml, serializeHtml } from "./html";
import { schema } from "./schema";
import { FormatMenu, formatShortcutModifiers } from "./format-menu";
import "./classic.css";

/** 挂载点 ctx（服务端写在 script[data-np-ctx] 里）。 */
interface ClassicContext {
  /** 编辑器外壳（.npc-wrap）的选择器。 */
  wrap?: string;
}

type Mode = "tmce" | "html";

const MODE_KEY = "np.editor.mode";
const SINK_KEY = "np.editor.kitchensink";

/** 挂载：返回卸载函数。 */
export default function mount(_el: HTMLElement, ctx: ClassicContext): () => void {
  const wrap = document.querySelector<HTMLElement>(ctx.wrap ?? ".npc-wrap");
  const textarea = wrap?.querySelector<HTMLTextAreaElement>("textarea.npc-area");
  const container = wrap?.querySelector<HTMLElement>(".npc-container");
  if (!wrap || !textarea || !container) {
    return () => {};
  }

  const editor = new ClassicEditor(wrap, container, textarea);
  return () => editor.destroy();
}

class ClassicEditor {
  private readonly wrap: HTMLElement;
  private readonly container: HTMLElement;
  private readonly textarea: HTMLTextAreaElement;
  private readonly toolbar: HTMLElement;
  private readonly formatMenu = new FormatMenu((value) => this.run(setFormat(value)));
  private readonly quicktags: HTMLElement;
  private readonly surface: HTMLElement;
  private readonly counter: HTMLElement | null;
  private view: EditorView | null = null;
  private mode: Mode = "html";
  private pastePlain = false;
  private readonly cleanup: Array<() => void> = [];

  constructor(wrap: HTMLElement, container: HTMLElement, textarea: HTMLTextAreaElement) {
    this.wrap = wrap;
    this.container = container;
    this.textarea = textarea;
    this.counter = document.getElementById(wrap.dataset["npWordCount"] ?? "");
    this.toolbar = this.buildToolbar();
    this.quicktags = this.buildQuicktags();
    this.surface = el("div", "npc-visual");
    container.prepend(this.toolbar, this.quicktags);
    textarea.before(this.surface);
    wrap.classList.add("is-ready");

    this.on(wrap, "click", (event) => this.onToolsClick(event as MouseEvent));
    this.on(textarea, "input", () => this.scheduleCount());
    const form = textarea.form;
    if (form) {
      this.on(form, "submit", () => this.sync(), true);
      this.on(form, "formdata", () => this.sync(), true);
    }

    this.switchTo(readSetting(MODE_KEY) === "html" ? "html" : "tmce");
    this.setKitchenSink(readSetting(SINK_KEY) === "1");
    this.updateCount();
  }

  destroy(): void {
    // 增强导航按服务端 HTML 同步过页面（工具条已经不在文档里）：文本框可能已经是下一页的了，别把这一页的内容写回去
    if (this.toolbar.isConnected) {
      this.sync();
    }

    this.view?.destroy();
    this.view = null;
    this.formatMenu.destroy();
    for (const undo of this.cleanup) {
      undo();
    }

    this.toolbar.remove();
    this.quicktags.remove();
    this.surface.remove();
    this.wrap.classList.remove("is-ready", "is-tmce", "is-html", "is-dfw");
    this.textarea.hidden = false;
  }

  // ───────── 视图切换 ─────────

  private switchTo(mode: Mode): void {
    if (mode === this.mode && (mode === "html" || this.view !== null)) {
      return;
    }

    if (mode === "tmce") {
      this.view = this.createView(parseHtml(this.textarea.value));
      this.textarea.hidden = true;
    } else {
      this.sync();
      this.view?.destroy();
      this.view = null;
      this.textarea.hidden = false;
    }

    this.mode = mode;
    this.wrap.classList.toggle("is-tmce", mode === "tmce");
    this.wrap.classList.toggle("is-html", mode === "html");
    for (const tab of this.wrap.querySelectorAll<HTMLButtonElement>("[data-np-classic-mode]")) {
      tab.setAttribute("aria-pressed", tab.dataset["npClassicMode"] === mode ? "true" : "false");
    }

    writeSetting(MODE_KEY, mode);
    if (mode === "tmce") {
      this.updateToolbar();
    }
  }

  private createView(doc: PmNode): EditorView {
    const listItem = schema.nodes["list_item"]!;
    const state = EditorState.create({
      doc,
      plugins: [
        history(),
        keymap({
          "Mod-z": undo,
          "Mod-y": redo,
          "Shift-Mod-z": redo,
          "Mod-b": mark("strong"),
          "Mod-i": mark("em"),
          Enter: splitListItem(listItem),
          Tab: indent,
          "Shift-Tab": outdent,
          "Shift-Enter": (state, dispatch) => {
            dispatch?.(
              state.tr.replaceSelectionWith(schema.nodes["hard_break"]!.create()).scrollIntoView(),
            );
            return true;
          },
        }),
        keymap(baseKeymap),
      ],
    });
    return new EditorView(this.surface, {
      state,
      attributes: {
        class: "npc-content",
        role: "textbox",
        "aria-multiline": "true",
        "aria-label": __("正文"),
      },
      transformPastedHTML: (html) => (this.pastePlain ? escapeText(stripTags(html)) : html),
      handleKeyDown: (view, event) => {
        // 使用物理数字键，兼容 Shift+数字在不同键盘布局上产生的符号。
        const digit = /^Digit([1-7])$/.exec(event.code)?.[1];
        const mac = formatShortcutModifiers === "Ctrl+Alt";
        if (!digit || !event.altKey || event.metaKey || event.ctrlKey !== mac || event.shiftKey === mac || event.isComposing) {
          return false;
        }
        return setFormat(digit === "7" ? "p" : `h${digit}`)(view.state, view.dispatch);
      },
      dispatchTransaction: (tr) => {
        const view = this.view;
        if (view === null) {
          return;
        }

        view.updateState(view.state.apply(tr));
        if (tr.docChanged) {
          this.sync();
          this.textarea.dispatchEvent(new Event("input", { bubbles: true }));
        }

        this.updateToolbar();
      },
    });
  }

  /** 可视化里的内容写回 textarea。 */
  private sync(): void {
    if (this.view !== null) {
      this.textarea.value = serializeHtml(this.view.state.doc);
    }

    this.scheduleCount();
  }

  private countTimer: number | undefined;

  /** 照 WordPress post.js：输入停 1 秒再数（_.debounce(update, 1000)）。 */
  private scheduleCount(): void {
    window.clearTimeout(this.countTimer);
    this.countTimer = window.setTimeout(() => this.updateCount(), 1000);
  }

  private updateCount(): void {
    window.clearTimeout(this.countTimer);
    if (this.counter !== null) {
      this.counter.textContent = String(countWords(this.textarea.value));
    }
  }

  // ───────── 可视化工具条 ─────────

  private buildToolbar(): HTMLElement {
    const bar = el("div", "npc-toolbar");
    bar.setAttribute("role", "toolbar");
    bar.setAttribute("aria-label", __("格式"));
    const row1 = el("div", "npc-toolbar__row");
    row1.append(
      this.formatMenu.element,
      button("bold", __("粗体（Ctrl+B）"), icon("editor-bold")),
      button("italic", __("斜体（Ctrl+I）"), icon("editor-italic")),
      button("ul", __("项目符号列表"), icon("editor-ul")),
      button("ol", __("编号列表"), icon("editor-ol")),
      button("quote", __("块引用"), icon("editor-quote")),
      button("alignleft", __("左对齐"), icon("editor-alignleft")),
      button("aligncenter", __("居中"), icon("editor-aligncenter")),
      button("alignright", __("右对齐"), icon("editor-alignright")),
      button("link", __("插入 / 编辑链接"), icon("editor-link")),
      button("more", __("插入「阅读更多」标签"), icon("editor-more")),
      button("sink", __("工具栏开关"), icon("editor-kitchensink")),
      button("dfw", __("无干扰写作模式"), icon("editor-expand"), "npc-btn--dfw"),
    );
    const row2 = el("div", "npc-toolbar__row npc-toolbar__row--2");
    row2.hidden = true;
    row2.append(
      button("strike", __("删除线"), icon("editor-strikethrough")),
      button("hr", __("水平线"), icon("editor-hr")),
      button("pastetext", __("粘贴为文本"), icon("editor-paste-text")),
      button("clear", __("清除格式"), icon("editor-removeformatting")),
      button("outdent", __("减少缩进"), icon("editor-outdent")),
      button("indent", __("增加缩进"), icon("editor-indent")),
      button("undo", __("撤销（Ctrl+Z）"), icon("editor-undo")),
      button("redo", __("重做（Ctrl+Y）"), icon("editor-redo")),
    );
    bar.append(row1, row2);
    return bar;
  }

  private updateToolbar(): void {
    const view = this.view;
    if (view === null) {
      return;
    }

    const state = view.state;
    this.formatMenu.update(currentFormat(state));

    const align = currentAlign(state);
    const list = listType(state);
    const pressed: Record<string, boolean> = {
      bold: markActive(state, "strong"),
      italic: markActive(state, "em"),
      strike: markActive(state, "del"),
      ul: list === "bullet_list",
      ol: list === "ordered_list",
      quote: inQuote(state),
      alignleft: align === "left",
      aligncenter: align === "center",
      alignright: align === "right",
      link: currentLink(state) !== null,
      pastetext: this.pastePlain,
      sink: !this.toolbar.querySelector<HTMLElement>(".npc-toolbar__row--2")!.hidden,
      dfw: this.wrap.classList.contains("is-dfw"),
    };
    for (const btn of this.toolbar.querySelectorAll<HTMLButtonElement>("[data-cmd]")) {
      const key = btn.dataset["cmd"] ?? "";
      if (key in pressed) {
        btn.setAttribute("aria-pressed", pressed[key] ? "true" : "false");
      }
    }
  }

  private run(command: Command): void {
    const view = this.view;
    if (view === null) {
      return;
    }

    command(view.state, view.dispatch, view);
    view.focus();
  }

  private onCommand(name: string): void {
    switch (name) {
      case "bold":
        return this.run(mark("strong"));
      case "italic":
        return this.run(mark("em"));
      case "strike":
        return this.run(mark("del"));
      case "ul":
        return this.run(toggleList("bullet_list"));
      case "ol":
        return this.run(toggleList("ordered_list"));
      case "quote":
        return this.run(toggleQuote);
      case "alignleft":
        return this.run(setAlign("left"));
      case "aligncenter":
        return this.run(setAlign("center"));
      case "alignright":
        return this.run(setAlign("right"));
      case "more":
        return this.run(insertBlock("more"));
      case "hr":
        return this.run(insertBlock("horizontal_rule"));
      case "clear":
        return this.run(clearFormatting);
      case "outdent":
        return this.run(outdent);
      case "indent":
        return this.run(indent);
      case "undo":
        return this.run(undo);
      case "redo":
        return this.run(redo);
      case "link":
        return this.editLink();
      case "pastetext":
        this.pastePlain = !this.pastePlain;
        return this.updateToolbar();
      case "sink": {
        const row = this.toolbar.querySelector<HTMLElement>(".npc-toolbar__row--2")!;
        return this.setKitchenSink(row.hidden);
      }
      case "dfw":
        this.wrap.classList.toggle("is-dfw");
        document.documentElement.classList.toggle(
          "npc-dfw-open",
          this.wrap.classList.contains("is-dfw"),
        );
        this.updateToolbar();
        return this.view?.focus();
    }
  }

  private setKitchenSink(open: boolean): void {
    const row = this.toolbar.querySelector<HTMLElement>(".npc-toolbar__row--2");
    if (row !== null) {
      row.hidden = !open;
    }

    writeSetting(SINK_KEY, open ? "1" : "0");
    this.updateToolbar();
  }

  /** 插入 / 编辑链接：工具条下方弹一个小框（地址 + 在新标签页打开），回车应用、Esc 取消、清空地址等于去掉链接。 */
  private editLink(): void {
    const view = this.view;
    if (view === null) {
      return;
    }

    this.wrap.querySelector(".npc-linkbox")?.remove();
    const box = el("div", "npc-linkbox");
    box.setAttribute("role", "dialog");
    box.setAttribute("aria-label", __("插入 / 编辑链接"));
    const input = document.createElement("input");
    input.type = "url";
    input.className = "npc-linkbox__url";
    input.placeholder = __("粘贴网址或输入以搜索");
    input.value = currentLink(view.state) ?? "";
    const apply = el("button", "npc-linkbox__apply");
    (apply as HTMLButtonElement).type = "button";
    apply.innerHTML = svg("editor-link");
    apply.setAttribute("aria-label", __("应用"));
    const newTab = document.createElement("label");
    newTab.className = "npc-linkbox__tab";
    const check = document.createElement("input");
    check.type = "checkbox";
    newTab.append(check, document.createTextNode(__("在新标签页中打开链接")));
    const row = el("div", "npc-linkbox__row");
    row.append(input, apply);
    box.append(row, newTab);
    const coords = view.coordsAtPos(view.state.selection.from);
    const host = this.container.getBoundingClientRect();
    box.style.left = `${Math.max(0, coords.left - host.left)}px`;
    box.style.top = `${coords.bottom - host.top + 6}px`;
    this.container.append(box);
    input.focus();
    input.select();

    const done = (commit: boolean): void => {
      if (commit) {
        this.run(setLink(input.value, check.checked));
      } else {
        view.focus();
      }

      box.remove();
    };
    apply.addEventListener("click", () => done(true));
    input.addEventListener("keydown", (event) => {
      if (event.key === "Enter") {
        event.preventDefault();
        done(true);
      } else if (event.key === "Escape") {
        event.preventDefault();
        done(false);
      }
    });
  }

  // ───────── 代码视图的快捷标签（WordPress quicktags） ─────────

  private buildQuicktags(): HTMLElement {
    const bar = el("div", "npc-quicktags");
    bar.setAttribute("role", "toolbar");
    bar.setAttribute("aria-label", __("快捷标签"));
    const tags: Array<[string, string, string, string]> = [
      ["b", "<strong>", "</strong>", __("粗体")],
      ["i", "<em>", "</em>", __("斜体")],
      ["link", "", "</a>", __("插入链接")],
      ["b-quote", "\n\n<blockquote>", "</blockquote>\n\n", __("块引用")],
      ["del", "<del>", "</del>", __("删除的文本（删除线）")],
      ["ins", "<ins>", "</ins>", __("插入的文本")],
      ["img", "", "", __("插入图片")],
      ["ul", "<ul>\n", "</ul>\n\n", __("项目符号列表")],
      ["ol", "<ol>\n", "</ol>\n\n", __("编号列表")],
      ["li", "\t<li>", "</li>\n", __("列表项")],
      ["code", "<code>", "</code>", __("代码")],
      ["more", "<!--more-->", "", __("插入「阅读更多」标签")],
    ];
    for (const [label, open, close, title] of tags) {
      const b = document.createElement("input");
      b.type = "button";
      b.className = "npc-qt";
      b.value = label;
      b.title = title;
      b.dataset["qtOpen"] = open;
      b.dataset["qtClose"] = close;
      bar.append(b);
    }

    const closeAll = document.createElement("input");
    closeAll.type = "button";
    closeAll.className = "npc-qt";
    closeAll.value = __("关闭标签");
    closeAll.title = __("关闭所有打开的标签");
    closeAll.dataset["qtCloseAll"] = "";
    bar.append(closeAll);
    const dfw = el("button", "npc-qt-dfw");
    (dfw as HTMLButtonElement).type = "button";
    dfw.dataset["cmd"] = "dfw";
    dfw.title = __("无干扰写作模式");
    dfw.innerHTML = svg("editor-expand");
    bar.append(dfw);
    this.on(bar, "click", (event) => this.onQuicktag(event as MouseEvent));
    return bar;
  }

  /** 打开着、还没关的快捷标签（按打开顺序）。 */
  private readonly openTags: HTMLInputElement[] = [];

  private onQuicktag(event: MouseEvent): void {
    const b = (event.target as HTMLElement).closest<HTMLInputElement>("input.npc-qt");
    if (b === null) {
      return;
    }

    const area = this.textarea;
    const start = area.selectionStart;
    const end = area.selectionEnd;
    const selected = area.value.slice(start, end);
    if (b.dataset["qtCloseAll"] !== undefined) {
      const closing = this.openTags
        .reverse()
        .map((t) => t.dataset["qtClose"] ?? "")
        .join("");
      for (const t of this.openTags) {
        t.value = t.value.replace(/^\//, "");
      }

      this.openTags.length = 0;
      this.insertText(closing, closing.length);
      return;
    }

    let open = b.dataset["qtOpen"] ?? "";
    const close = b.dataset["qtClose"] ?? "";
    if (b.value === "link" || b.value === "/link") {
      if (b.value === "link") {
        const href = window.prompt(__("输入目标网址"), "https://");
        if (href === null) {
          return;
        }

        open = `<a href="${href.replace(/"/g, "&quot;")}">`;
      }
    } else if (b.value === "img") {
      const src = window.prompt(__("输入图片的网址"), "https://");
      if (src === null) {
        return;
      }

      const alt = window.prompt(__("输入图片的描述"), "") ?? "";
      const tag = `<img src="${src.replace(/"/g, "&quot;")}" alt="${alt.replace(/"/g, "&quot;")}" />`;
      this.insertText(tag, tag.length);
      return;
    }

    if (selected.length > 0 || close.length === 0) {
      const text = open + selected + close;
      this.insertText(text, text.length);
      return;
    }

    // 没选字：第一次点插入开标签、按钮变成「/b」，再点插入闭标签
    if (b.value.startsWith("/")) {
      this.insertText(close, close.length);
      b.value = b.value.slice(1);
      this.openTags.splice(this.openTags.indexOf(b), 1);
    } else {
      this.insertText(open, open.length);
      b.value = "/" + b.value;
      this.openTags.push(b);
    }
  }

  /** 在代码视图的光标处插入文字（替换选区），光标放到插入内容的 caret 处。 */
  private insertText(text: string, caret: number): void {
    const area = this.textarea;
    const start = area.selectionStart;
    area.setRangeText(text, start, area.selectionEnd, "end");
    area.selectionStart = area.selectionEnd = start + caret;
    area.focus();
    area.dispatchEvent(new Event("input", { bubbles: true }));
  }

  // ───────── 添加媒体、标签点击 ─────────

  private onToolsClick(event: MouseEvent): void {
    const target = event.target as HTMLElement;
    const tab = target.closest<HTMLButtonElement>("[data-np-classic-mode]");
    if (tab !== null) {
      event.preventDefault();
      this.switchTo(tab.dataset["npClassicMode"] === "html" ? "html" : "tmce");
      return;
    }

    if (target.closest("[data-np-classic-media]") !== null) {
      event.preventDefault();
      void this.addMedia();
      return;
    }

    const cmd = target.closest<HTMLElement>("[data-cmd]");
    if (cmd !== null && this.wrap.contains(cmd)) {
      event.preventDefault();
      this.onCommand(cmd.dataset["cmd"] ?? "");
    }
  }

  private async addMedia(): Promise<void> {
    const pick = mediaPicker();
    if (pick === undefined) {
      return;
    }

    const parent = Number(this.wrap.dataset["npContentId"] ?? "");
    const chosen = await pick({
      multiple: true,
      title: __("添加媒体"),
      button: __("插入至文章"),
      ...(Number.isFinite(parent) && parent > 0 ? { attachedTo: parent } : {}),
    });
    if (chosen === null || chosen.length === 0) {
      return;
    }

    const html = chosen
      .filter((m) => m.url !== undefined)
      .map((m) => sendToEditor(m))
      .join("\n");
    if (this.mode === "html" || this.view === null) {
      this.insertText(html, html.length);
      return;
    }

    const view = this.view;
    const doc = parseHtml(html);
    const tr = view.state.tr.replaceSelection(doc.slice(0, doc.content.size));
    view.dispatch(tr.scrollIntoView());
    view.focus();
  }

  private on(
    target: EventTarget,
    type: string,
    listener: (event: Event) => void,
    capture = false,
  ): void {
    target.addEventListener(type, listener, capture);
    this.cleanup.push(() => target.removeEventListener(type, listener, capture));
  }
}

// ───────── 小工具 ─────────

function el(tag: string, className: string): HTMLElement {
  const node = document.createElement(tag);
  node.className = className;
  return node;
}

function svg(name: string): string {
  const dashicon = DASHICON_PATHS[name];
  const path =
    dashicon !== undefined
      ? `<path d="${dashicon}"></path>`
      : `<path fill-rule="evenodd" d="${FILLED_ICON_PATHS[name] ?? ""}"></path>`;
  return `<svg width="20" height="20" viewBox="0 0 20 20" aria-hidden="true" focusable="false">${path}</svg>`;
}

function icon(name: string): string {
  return svg(name);
}

function button(cmd: string, label: string, content: string, extra = ""): HTMLButtonElement {
  const b = document.createElement("button");
  b.type = "button";
  b.className = `npc-btn ${extra}`.trim();
  b.dataset["cmd"] = cmd;
  b.title = label;
  b.setAttribute("aria-label", label);
  b.innerHTML = content;
  return b;
}

/**
 * 媒体窗口「插入至文章」的 HTML，照 WordPress 的 get_image_send_to_editor / get_image_tag / img_caption_shortcode：
 * - 图片：`<img src alt width height class="align{对齐} size-{尺寸名} wp-image-{id}" />`（对齐 none 也写 alignnone）；
 *   「链接到」不是无时整体包 `<a href>`；有说明时按前台 HTML5 的输出包 `<figure class="wp-caption align{对齐}">`，
 *   这时 img 的 class 里没有 align（同 image_add_caption 的做法），对齐在 figure 上。
 * - 非图片：`<a href>标题</a>`。
 */
export function sendToEditor(media: MediaChoice): string {
  const url = media.url ?? "";
  const image = media.mimeType?.startsWith("image/") === true || media.width !== undefined;
  if (!image) {
    return `<a href="${attr(url)}">${escapeText(media.title ?? url)}</a>`;
  }

  const size = media.size ?? "full";
  const variant = size !== "full" ? media.variants?.[size] : undefined;
  const src = variant?.url ?? url;
  const width = variant?.width ?? media.width;
  const height = variant?.height ?? media.height;
  const align = media.align ?? "none";
  const caption = media.caption ?? "";
  // 有说明时对齐挪到 figure 上
  const classes = [
    ...(caption ? [] : [`align${align}`]),
    `size-${size}`,
    `wp-image-${String(media.id)}`,
  ];
  let html =
    `<img src="${attr(src)}" alt="${attr(media.alt ?? "")}"` +
    (width ? ` width="${String(width)}"` : "") +
    (height ? ` height="${String(height)}"` : "") +
    ` class="${attr(classes.join(" "))}" />`;
  // 附件页（post）与自定义（custom）的地址都由媒体窗口放在 linkUrl 里
  const href =
    media.link === "file"
      ? url
      : media.link === "custom" || media.link === "post"
        ? (media.linkUrl ?? "")
        : "";
  if (href) {
    html = `<a href="${attr(href)}">${html}</a>`;
  }

  // 说明要有宽才能出 figure（同 image_add_caption：匹配不到 width= 就原样返回）
  if (!caption || !width) {
    return html;
  }

  const id = `attachment_${String(media.id)}`;
  const captionId = `caption-attachment-${String(media.id)}`;
  return (
    `<figure id="${attr(id)}" aria-describedby="${attr(captionId)}" style="width: ${String(width)}px" class="wp-caption align${attr(align)}">` +
    html +
    `<figcaption id="${attr(captionId)}" class="wp-caption-text">${escapeText(caption)}</figcaption>` +
    `</figure>`
  );
}

function attr(value: string): string {
  return value.replace(/&/g, "&amp;").replace(/"/g, "&quot;").replace(/</g, "&lt;");
}

function escapeText(value: string): string {
  return value.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
}

function stripTags(html: string): string {
  const doc = new window.DOMParser().parseFromString(html, "text/html");
  return (doc.body.textContent ?? "").split(String.fromCharCode(160)).join(" ");
}

function readSetting(key: string): string | null {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

function writeSetting(key: string, value: string): void {
  try {
    localStorage.setItem(key, value);
  } catch {
    // 存储不可用：只在本页生效
  }
}

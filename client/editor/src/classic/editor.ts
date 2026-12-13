// 经典编辑器（照 WordPress 的「可视化 / 代码」编辑器）：挂载在内容编辑页的经典模式与经典区块弹窗上。
// 支持短代码可视化卡片（shortcode_atom）与框内直编容器（shortcode_container），以及插件异步乱序注册后的静默升级。

import { baseKeymap, chainCommands } from "prosemirror-commands";
import { gapCursor } from "prosemirror-gapcursor";
import { history, redo, redoDepth, undo, undoDepth } from "prosemirror-history";
import { keymap } from "prosemirror-keymap";
import type { Node as PmNode } from "prosemirror-model";
import { EditorState, NodeSelection, Selection, TextSelection, type Command } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { splitListItem } from "prosemirror-schema-list";
import { __, mediaPicker, type MediaChoice } from "@netpress/editor-sdk";
import { readStorage, writeStorage } from "../app/storage";
import { DASHICON_PATHS, FILLED_ICON_PATHS } from "../../../editor-sdk/src/ui/icons.g";
import {
  clearFormatting,
  applyClassicLink,
  currentAlign,
  currentFormat,
  currentLink,
  indent,
  indentList,
  inQuote,
  insertBlock,
  listType,
  mark,
  markActive,
  outdent,
  outdentList,
  setAlign,
  setFormat,
  setTextColor,
  toggleList,
  toggleQuote,
} from "./commands";
import { countWords, parseHtml, parsePreservedHtml, serializeHtml } from "./html";
import { classicPreview } from "./preview";
import { schema } from "./schema";
import { FormatMenu, formatShortcutModifiers } from "./format-menu";
import { ClassicLinkToolbar } from "./link-toolbar";
import { ColorControl } from "./color-control";
import { showCharacterDialog, showShortcutsDialog } from "./tools-dialog";
import {
  formatShortcodeContainer,
  formatShortcodeOpen,
  getRegisteredShortcodeKinds,
  isHtmlRangeInsideShortcodeContainer,
  normalizeShortcodeAttrs,
  registerEditorHandle,
  subscribeShortcodeRegistry,
  unregisterEditorHandle,
  type ClassicEditorHandle,
  type ClassicShortcodeActionResult,
} from "./shortcodes";
import {
  containerDepthAt,
  createShortcodeAtomNodeView,
  createShortcodeContainerNodeView,
  exitShortcodeContainerAfter,
  exitShortcodeContainerBefore,
  exitShortcodeContainerOnEnter,
  guardShortcodeContainerBackspace,
  insertOrWrapShortcodeContainerInView,
  insertShortcodeAtomInView,
  serializeClipboardText,
  sliceContainsShortcode,
  unwrapShortcodeContainersInSlice,
  type ShortcodeViewHost,
} from "./shortcode-views";
import "./classic.css";

type Mode = "tmce" | "html";

const MODE_KEY = "np.editor.mode";
const SINK_KEY = "np.editor.kitchensink";
const SILENT_UPGRADE_META = "np.classic.silentUpgrade";

export class ClassicEditor {
  private readonly wrap: HTMLElement;
  private readonly container: HTMLElement;
  private readonly textarea: HTMLTextAreaElement;
  private readonly toolbar: HTMLElement;
  private readonly formatMenu = new FormatMenu((value) => this.run(setFormat(value)));
  private readonly colorControl = new ColorControl((color) => this.run(setTextColor(color)));
  private readonly quicktags: HTMLElement;
  private readonly surface: HTMLElement;
  private readonly counter: HTMLElement | null;
  private readonly serverShortcodes: ReadonlySet<string>;
  private readonly handle: ClassicEditorHandle;
  private readonly activeViews = new Set<() => void>();
  private linkToolbar: ClassicLinkToolbar | null = null;
  private view: EditorView | null = null;
  private mode: Mode = "html";
  private pastePlain = false;
  private destroyed = false;
  private initialized = false;
  private readonly cleanup: Array<() => void> = [];

  private initialDoc: PmNode | null = null;
  private readonly initialHtml: string;
  private cleanSourceHtml: string;
  private cleanProjectionDoc: PmNode | null = null;
  private hasUserEditedInTmce = false;

  constructor(
    wrap: HTMLElement,
    container: HTMLElement,
    textarea: HTMLTextAreaElement,
    private readonly preserve = false,
    serverShortcodeTags: readonly string[] = [],
  ) {
    this.initialHtml = textarea.value;
    this.cleanSourceHtml = textarea.value;
    this.serverShortcodes = new Set(serverShortcodeTags);
    this.wrap = wrap;
    this.container = container;
    this.textarea = textarea;
    this.counter = document.getElementById(wrap.dataset["npWordCount"] ?? "");
    this.toolbar = this.buildToolbar();
    this.quicktags = this.buildQuicktags();
    this.surface = el("div", "npc-visual");
    try {
      container.prepend(this.toolbar, this.quicktags);
      textarea.before(this.surface);
      wrap.classList.add("is-ready");

      this.handle = this.createHandle();

      this.on(wrap, "click", (event) => this.onToolsClick(event as MouseEvent));
      this.on(textarea, "input", () => this.scheduleCount());
      const form = textarea.form;
      if (form) {
        this.on(form, "submit", () => this.sync(), true);
        this.on(form, "formdata", () => this.sync(), true);
      }

      if (!this.preserve) {
        this.cleanup.push(
          subscribeShortcodeRegistry(() => {
            this.onShortcodeRegistryChanged();
          }),
        );
      }

      this.switchTo(!preserve && readSetting(MODE_KEY) === "html" ? "html" : "tmce");
      this.setKitchenSink(readSetting(SINK_KEY) === "1");
      this.updateCount();

      if (!this.preserve) {
        this.cleanup.push(() => unregisterEditorHandle(this.wrap, this.handle));
        registerEditorHandle(this.wrap, this.handle);
      }
      this.initialized = true;
    } catch (error) {
      this.destroy();
      throw error;
    }
  }

  destroy(): void {
    this.destroyed = true;
    // 增强导航按服务端 HTML 同步过页面（工具条已经不在文档里）：文本框可能已经是下一页的了，别把这一页的内容写回去
    if (this.initialized && this.toolbar.isConnected) {
      this.sync();
    }

    window.clearTimeout(this.countTimer);
    this.linkToolbar?.destroy();
    this.view?.destroy();
    this.view = null;
    this.activeViews.clear();
    this.formatMenu.destroy();
    this.colorControl.destroy();
    for (const undo of this.cleanup) {
      undo();
    }

    this.toolbar.remove();
    this.quicktags.remove();
    this.surface.remove();
    this.wrap.classList.remove("is-ready", "is-tmce", "is-html", "is-dfw");
    this.textarea.hidden = false;
  }

  // ───────── 公共句柄与短代码乱序升级 ─────────

  private isReadonly(): boolean {
    return this.textarea.readOnly || this.textarea.disabled;
  }

  private isEditableTarget(): boolean {
    if (this.destroyed || !this.wrap.isConnected || this.isReadonly()) {
      return false;
    }

    return window.getComputedStyle(this.wrap).display !== "none";
  }

  private createHandle(): ClassicEditorHandle {
    return {
      element: this.wrap,
      getMode: () => this.mode,
      isActive: () => this.isEditableTarget(),
      focus: () => {
        if (this.mode === "tmce" && this.view !== null) {
          this.view.focus();
        } else {
          this.textarea.focus();
        }
      },
      getSelectionText: () => {
        if (this.mode === "html" || this.view === null) {
          const start = this.textarea.selectionStart ?? 0;
          const end = this.textarea.selectionEnd ?? start;
          return this.textarea.value.slice(start, end);
        }

        const { from, to } = this.view.state.selection;
        return this.view.state.doc.textBetween(from, to, "\n");
      },
      insertHtml: (html: string): boolean => {
        if (!this.isEditableTarget()) {
          return false;
        }

        if (this.mode === "html" || this.view === null) {
          this.insertText(html, html.length);
          return true;
        }

        const view = this.view;
        const parsed = this.preserve
          ? parsePreservedHtml(html)
          : parseHtml(html, getRegisteredShortcodeKinds());
        let slice = parsed.slice(0, parsed.content.size);
        if (!this.preserve && containerDepthAt(view.state.selection.$from) > 0) {
          slice = unwrapShortcodeContainersInSlice(slice);
        }
        view.dispatch(view.state.tr.replaceSelection(slice).scrollIntoView());
        view.focus();
        return true;
      },
      insertShortcodeAtom: (
        tag: string,
        attrs?: Readonly<Record<string, string>>,
        raw?: string,
      ): boolean => {
        if (!this.isEditableTarget()) {
          return false;
        }

        const cleanTag = tag.trim();
        if (!cleanTag) {
          return false;
        }

        if (this.mode === "html" || this.view === null) {
          const snippet =
            raw && raw.length > 0
              ? raw
              : formatShortcodeOpen(cleanTag, normalizeShortcodeAttrs(attrs));
          this.insertText(snippet, snippet.length);
          return true;
        }

        return insertShortcodeAtomInView(this.view, cleanTag, attrs, raw);
      },
      insertOrWrapShortcodeContainer: (
        tag: string,
        attrs?: Readonly<Record<string, string>>,
        fallbackText?: string,
      ): ClassicShortcodeActionResult => {
        if (this.isReadonly()) {
          return { ok: false, reason: "readonly" };
        }
        if (!this.isEditableTarget()) {
          return { ok: false, reason: "inactive" };
        }

        const cleanTag = tag.trim();
        if (!cleanTag) {
          return { ok: false, reason: "unsupported-selection" };
        }

        if (this.mode === "html" || this.view === null) {
          const area = this.textarea;
          const start = area.selectionStart ?? area.value.length;
          const end = area.selectionEnd ?? start;
          if (
            isHtmlRangeInsideShortcodeContainer(
              area.value,
              start,
              end,
              getRegisteredShortcodeKinds(),
            )
          ) {
            return { ok: false, reason: "nested" };
          }

          const selected = area.value.slice(start, end);
          const inner = selected.length > 0 ? selected : (fallbackText ?? "");
          const cleanAttrs = normalizeShortcodeAttrs(attrs);
          const compact =
            !inner.includes("\n") &&
            !/<(?:p|h[1-6]|ul|ol|blockquote|pre|div)\b/i.test(inner);
          const snippet = formatShortcodeContainer(cleanTag, cleanAttrs, [], "", inner, compact);
          this.insertText(snippet, snippet.length);
          return { ok: true };
        }

        return insertOrWrapShortcodeContainerInView(this.view, cleanTag, attrs, fallbackText);
      },
    };
  }

  private createViewHost(): ShortcodeViewHost {
    return {
      getView: () => this.view,
      getHandle: () => this.handle,
      isReadonly: () => this.isReadonly(),
      trackView: (refresh) => {
        this.activeViews.add(refresh);
        return () => {
          this.activeViews.delete(refresh);
        };
      },
    };
  }

  private onShortcodeRegistryChanged(): void {
    if (this.destroyed || this.preserve) {
      return;
    }

    for (const refresh of [...this.activeViews]) {
      refresh();
    }

    const view = this.view;
    if (
      this.mode === "tmce" &&
      view !== null &&
      !this.hasUserEditedInTmce &&
      !view.composing &&
      undoDepth(view.state) === 0 &&
      redoDepth(view.state) === 0 &&
      this.cleanProjectionDoc !== null &&
      view.state.doc.eq(this.cleanProjectionDoc)
    ) {
      const nextDoc = parseHtml(this.cleanSourceHtml, getRegisteredShortcodeKinds());
      if (!nextDoc.eq(view.state.doc)) {
        const oldDoc = view.state.doc;
        const oldSel = view.state.selection;
        let tr = view.state.tr.replaceWith(0, oldDoc.content.size, nextDoc.content);
        tr = tr.setSelection(mapSelectionAcrossUpgrade(oldDoc, tr.doc, oldSel));
        tr = tr.setMeta("addToHistory", false).setMeta(SILENT_UPGRADE_META, true);
        this.cleanProjectionDoc = nextDoc;
        view.dispatch(tr);
      }
    }

    this.updateCount();
  }

  // ───────── 视图切换 ─────────

  private switchTo(mode: Mode): void {
    if (mode === this.mode && (mode === "html" || this.view !== null)) {
      return;
    }

    if (mode === "tmce") {
      const source = this.textarea.value;
      const doc = this.preserve
        ? parsePreservedHtml(source)
        : parseHtml(source, getRegisteredShortcodeKinds());
      this.initialDoc ??= doc;
      this.cleanSourceHtml = source;
      this.cleanProjectionDoc = doc;
      this.hasUserEditedInTmce = false;
      this.view = this.createView(doc);
      this.linkToolbar = new ClassicLinkToolbar(
        this.view,
        this.container,
        this.toolbar.querySelector<HTMLButtonElement>("[data-cmd=link]")!,
      );
      this.textarea.hidden = true;
    } else {
      this.sync();
      this.linkToolbar?.destroy();
      this.linkToolbar = null;
      this.view?.destroy();
      this.view = null;
      this.activeViews.clear();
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
    const enterCommand: Command = this.preserve
      ? splitListItem(listItem)
      : chainCommands(splitListItem(listItem), exitShortcodeContainerOnEnter);

    const plugins = [
      history(),
      ...(!this.preserve ? [gapCursor()] : []),
      keymap({
        "Mod-z": undo,
        "Mod-y": redo,
        "Shift-Mod-z": redo,
        "Mod-k": () => {
          this.linkToolbar?.edit();
          return true;
        },
        "Mod-b": mark("strong"),
        "Mod-i": mark("em"),
        Enter: enterCommand,
        ...(!this.preserve
          ? {
              "Mod-Enter": exitShortcodeContainerAfter,
              "Shift-Mod-Enter": exitShortcodeContainerBefore,
              Backspace: guardShortcodeContainerBackspace,
            }
          : {}),
        Tab: indentList,
        "Shift-Tab": outdentList,
        "Shift-Enter": (state, dispatch) => {
          dispatch?.(
            state.tr.replaceSelectionWith(schema.nodes["hard_break"]!.create()).scrollIntoView(),
          );
          return true;
        },
      }),
      keymap(baseKeymap),
    ];

    const state = EditorState.create({ doc, plugins });
    const viewHost = this.createViewHost();

    return new EditorView(this.surface, {
      state,
      editable: () => !this.isReadonly(),
      ...(this.preserve
        ? {
            nodeViews: {
              raw: (node: PmNode) => ({ dom: classicPreview(String(node.attrs["html"])) }),
              image: (node: PmNode) => {
                const image = document.createElement("img");
                const src = String(node.attrs["src"] ?? "");
                if (/^(https?:\/\/|\/|\.\.?\/)/i.test(src)) image.src = src;
                image.alt = String(node.attrs["alt"] ?? "");
                return { dom: image };
              },
            },
            handleDOMEvents: {
              click: (_view: EditorView, event: Event) => {
                if (event.target instanceof Element && event.target.closest("a"))
                  event.preventDefault();
                return false;
              },
            },
          }
        : {
            nodeViews: {
              shortcode_atom: createShortcodeAtomNodeView(viewHost),
              shortcode_container: createShortcodeContainerNodeView(viewHost),
            },
            clipboardTextSerializer: (slice) => serializeClipboardText(slice),
          }),
      attributes: {
        class: "npc-content",
        role: "textbox",
        "aria-multiline": "true",
        "aria-label": __("Create.Content"),
      },
      transformPastedHTML: (html) =>
        this.pastePlain || this.preserve ? escapeText(stripTags(html)) : html,
      handlePaste: (view, _event, slice) => {
        if (this.preserve) {
          if (sliceContainsShortcode(slice)) {
            const plain = slice.content.textBetween(0, slice.content.size, "\n");
            view.dispatch(view.state.tr.insertText(plain).scrollIntoView());
            return true;
          }
          return false;
        }

        if (
          containerDepthAt(view.state.selection.$from) > 0 &&
          sliceContainsShortcode(slice, "container")
        ) {
          const unwrapped = unwrapShortcodeContainersInSlice(slice);
          view.dispatch(view.state.tr.replaceSelection(unwrapped).scrollIntoView());
          return true;
        }

        return false;
      },
      handleDrop: (view, event, slice, moved) => {
        if (this.preserve) {
          return sliceContainsShortcode(slice);
        }

        const coords = view.posAtCoords({ left: event.clientX, top: event.clientY });
        if (!coords) {
          return false;
        }

        const $drop = view.state.doc.resolve(coords.pos);
        if (containerDepthAt($drop) > 0 && sliceContainsShortcode(slice, "container")) {
          if (moved) {
            // 内部拖放把整块权限框拖进另一权限框时拒绝并保留源块，避免误拆边界。
            return true;
          }

          const unwrapped = unwrapShortcodeContainersInSlice(slice);
          view.dispatch(
            view.state.tr.replaceRange(coords.pos, coords.pos, unwrapped).scrollIntoView(),
          );
          return true;
        }

        return false;
      },
      handleKeyDown: (view, event) => {
        // 使用物理数字键，兼容 Shift+数字在不同键盘布局上产生的符号。
        const digit = /^Digit([1-7])$/.exec(event.code)?.[1];
        const mac = formatShortcutModifiers === "Ctrl+Alt";
        if (
          !digit ||
          !event.altKey ||
          event.metaKey ||
          event.ctrlKey !== mac ||
          event.shiftKey === mac ||
          event.isComposing
        ) {
          return false;
        }
        return setFormat(digit === "7" ? "p" : `h${digit}`)(view.state, view.dispatch);
      },
      dispatchTransaction: (tr) => {
        const view = this.view;
        if (view === null) {
          return;
        }

        const isSilentUpgrade = tr.getMeta(SILENT_UPGRADE_META) === true;
        view.updateState(view.state.apply(tr));
        if (tr.docChanged) {
          if (isSilentUpgrade) {
            this.updateCount();
          } else {
            this.hasUserEditedInTmce = true;
            this.sync();
            this.textarea.dispatchEvent(new Event("input", { bubbles: true }));
          }
        }

        this.updateToolbar();
        if (!isSilentUpgrade && (tr.selectionSet || tr.docChanged)) {
          this.linkToolbar?.selectionChanged();
        }
      },
    });
  }

  /** 可视化里的内容写回 textarea。 */
  private sync(): void {
    if (this.view !== null) {
      if (this.preserve) {
        this.textarea.value = this.initialDoc?.eq(this.view.state.doc)
          ? this.initialHtml
          : serializeHtml(this.view.state.doc, true);
      } else if (
        this.cleanProjectionDoc !== null &&
        this.view.state.doc.eq(this.cleanProjectionDoc)
      ) {
        this.textarea.value = this.cleanSourceHtml;
      } else {
        this.textarea.value = serializeHtml(this.view.state.doc, false);
      }
    }

    this.scheduleCount();
  }

  /** 同步当前草稿；模态保存前读取，不写宿主文档。 */
  getHtml(): string {
    this.sync();
    return this.textarea.value;
  }

  private countTimer: number | undefined;

  /** 照 WordPress post.js：输入停 1 秒再数（_.debounce(update, 1000)）。 */
  private scheduleCount(): void {
    window.clearTimeout(this.countTimer);
    this.countTimer = window.setTimeout(() => this.updateCount(), 1000);
  }

  private knownWordCountTags(): ReadonlySet<string> {
    const tags = new Set(this.serverShortcodes);
    for (const tag of getRegisteredShortcodeKinds().keys()) {
      tags.add(tag);
    }
    return tags;
  }

  private updateCount(): void {
    window.clearTimeout(this.countTimer);
    if (this.counter !== null) {
      this.counter.textContent = String(countWords(this.textarea.value, this.knownWordCountTags()));
    }
  }

  // ───────── 可视化工具条 ─────────

  private buildToolbar(): HTMLElement {
    const bar = el("div", "npc-toolbar");
    bar.setAttribute("role", "toolbar");
    bar.setAttribute("aria-label", __("Main.Format"));
    const row1 = el("div", "npc-toolbar__row");
    row1.append(
      this.formatMenu.element,
      button("bold", __("Main.BoldCtrlB"), icon("editor-bold")),
      button("italic", __("Main.ItalicCtrlI"), icon("editor-italic")),
      button("ul", __("Main.BulletedList"), icon("editor-ul")),
      button("ol", __("Main.NumberedList"), icon("editor-ol")),
      button("quote", __("Main.Blockquote"), icon("editor-quote")),
      button("alignleft", __("Main.AlignLeft"), icon("editor-alignleft")),
      button("aligncenter", __("Main.AlignCenter"), icon("editor-aligncenter")),
      button("alignright", __("Main.AlignRight"), icon("editor-alignright")),
      button("link", __("Linktoolbar.InsertEditLink"), icon("editor-link")),
      ...(this.preserve
        ? [button("unlink", __("Linktoolbar.RemoveLink"), icon("editor-unlink"))]
        : []),
      button("more", __("Main.InsertReadMoreTag"), icon("editor-more")),
      ...(this.preserve && mediaPicker()
        ? [button("media", __("Main.AddMedia"), icon("media"))]
        : []),
      button("sink", __("Main.ToolbarToggle"), icon("editor-kitchensink")),
      button("dfw", __("Main.DistractionFreeWritingMode"), icon("editor-expand"), "npc-btn--dfw"),
    );
    const row2 = el("div", "npc-toolbar__row npc-toolbar__row--2");
    row2.hidden = true;
    row2.append(
      button("strike", __("Main.Strikethrough"), icon("editor-strikethrough")),
      button("hr", __("Main.HorizontalLine"), icon("editor-hr")),
      this.colorControl.element,
      button("pastetext", __("Main.PasteAsText"), icon("editor-paste-text")),
      button("clear", __("Main.ClearFormatting"), icon("editor-removeformatting")),
      button("charmap", __("Main.SpecialCharacter"), icon("editor-customchar")),
      button("outdent", __("Main.DecreaseIndent"), icon("editor-outdent")),
      button("indent", __("Main.IncreaseIndent"), icon("editor-indent")),
      button("undo", __("Main.UndoCtrlZ"), icon("editor-undo")),
      button("redo", __("Main.RedoCtrlY"), icon("editor-redo")),
      button("shortcuts", __("CommandPalette.KeyboardShortcuts"), icon("editor-help")),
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
      if (key === "undo" || key === "redo") {
        btn.disabled = (key === "undo" ? undoDepth(state) : redoDepth(state)) === 0;
      }
      if (key === "unlink") btn.disabled = currentLink(state) === null;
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

  private onCommand(name: string, trigger: HTMLElement): void {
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
      case "charmap":
        return showCharacterDialog(trigger, (character) => {
          const view = this.view;
          if (view) {
            view.dispatch(view.state.tr.insertText(character).scrollIntoView());
            view.focus();
          }
        });
      case "shortcuts":
        return showShortcutsDialog(trigger);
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
        return this.linkToolbar?.edit();
      case "unlink":
        return this.run(applyClassicLink("", false));
      case "media":
        void this.addMedia();
        return;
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

  // ───────── 代码视图的快捷标签（WordPress quicktags） ─────────

  private buildQuicktags(): HTMLElement {
    const bar = el("div", "npc-quicktags");
    bar.setAttribute("role", "toolbar");
    bar.setAttribute("aria-label", __("Main.QuickTags"));
    const tags: Array<[string, string, string, string]> = [
      ["b", "<strong>", "</strong>", __("Main.Bold")],
      ["i", "<em>", "</em>", __("Main.Italic")],
      ["link", "", "</a>", __("Main.InsertLink")],
      ["b-quote", "\n\n<blockquote>", "</blockquote>\n\n", __("Main.Blockquote")],
      ["del", "<del>", "</del>", __("Main.DeletedTextStrikethrough")],
      ["ins", "<ins>", "</ins>", __("Main.InsertedText")],
      ["img", "", "", __("Main.InsertImage")],
      ["ul", "<ul>\n", "</ul>\n\n", __("Main.BulletedList")],
      ["ol", "<ol>\n", "</ol>\n\n", __("Main.NumberedList")],
      ["li", "\t<li>", "</li>\n", __("Main.ListItem")],
      ["code", "<code>", "</code>", __("Decorations.Code")],
      ["more", "<!--more-->", "", __("Main.InsertReadMoreTag")],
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
    closeAll.value = __("Main.CloseTags");
    closeAll.title = __("Main.CloseAllOpenTags");
    closeAll.dataset["qtCloseAll"] = "";
    bar.append(closeAll);
    const dfw = el("button", "npc-qt-dfw");
    (dfw as HTMLButtonElement).type = "button";
    dfw.dataset["cmd"] = "dfw";
    dfw.title = __("Main.DistractionFreeWritingMode");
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
        const href = window.prompt(__("Main.EnterTheDestinationURL"), "https://");
        if (href === null) {
          return;
        }

        open = `<a href="${href.replace(/"/g, "&quot;")}">`;
      }
    } else if (b.value === "img") {
      const src = window.prompt(__("Main.EnterTheImageURL"), "https://");
      if (src === null) {
        return;
      }

      const alt = window.prompt(__("Main.EnterADescriptionOfTheImage"), "") ?? "";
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
    if (cmd !== null && (this.toolbar.contains(cmd) || this.quicktags.contains(cmd))) {
      event.preventDefault();
      this.onCommand(cmd.dataset["cmd"] ?? "", cmd);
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
      title: __("Main.AddMedia"),
      button: __("Main.InsertIntoPost"),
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
    const doc = this.preserve
      ? parsePreservedHtml(html)
      : parseHtml(html, getRegisteredShortcodeKinds());
    let slice = doc.slice(0, doc.content.size);
    if (!this.preserve && containerDepthAt(view.state.selection.$from) > 0) {
      slice = unwrapShortcodeContainersInSlice(slice);
    }
    const tr = view.state.tr.replaceSelection(slice);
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
 * 媒体窗口「插入至文章」的 HTML，照 WordPress 的 get_image_send_to_editor / get_image_tag / img_caption_shortcode。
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
  const href =
    media.link === "file"
      ? url
      : media.link === "custom" || media.link === "post"
        ? (media.linkUrl ?? "")
        : "";
  if (href) {
    html = `<a href="${attr(href)}">${html}</a>`;
  }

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
  const template = document.createElement("template");
  template.innerHTML = html;
  return (template.content.textContent ?? "").split(String.fromCharCode(160)).join(" ");
}

function readSetting(key: string): string | null {
  return readStorage(key);
}

function mapSelectionAcrossUpgrade(oldDoc: PmNode, newDoc: PmNode, oldSel: Selection): Selection {
  const diffStart = oldDoc.content.findDiffStart(newDoc.content);
  const diffEnd = oldDoc.content.findDiffEnd(newDoc.content);

  const mapPos = (pos: number): number => {
    if (diffStart === null || diffEnd === null) {
      return Math.min(pos, newDoc.content.size);
    }
    if (pos <= diffStart) {
      return Math.min(pos, newDoc.content.size);
    }
    if (pos >= diffEnd.a) {
      return Math.max(0, Math.min(pos + (diffEnd.b - diffEnd.a), newDoc.content.size));
    }
    const clamped = diffStart + Math.min(pos - diffStart, Math.max(0, diffEnd.b - diffStart));
    return Math.max(0, Math.min(clamped, newDoc.content.size));
  };

  if (oldSel instanceof NodeSelection) {
    const mapped = mapPos(oldSel.from);
    const $pos = newDoc.resolve(mapped);
    if ($pos.nodeAfter && NodeSelection.isSelectable($pos.nodeAfter)) {
      return NodeSelection.create(newDoc, mapped);
    }
    return Selection.near($pos, 1);
  }

  const $anchor = newDoc.resolve(mapPos(oldSel.anchor));
  const $head = newDoc.resolve(mapPos(oldSel.head));
  return TextSelection.between($anchor, $head);
}

function writeSetting(key: string, value: string): void {
  writeStorage(key, value);
}

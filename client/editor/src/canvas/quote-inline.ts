/** 引文字段的独立 PM：只容纳文字与既有行内标记，历史由父文档统一管理。 */
import { toggleMark } from "prosemirror-commands";
import { closeHistory, redo, undo } from "prosemirror-history";
import { keymap } from "prosemirror-keymap";
import { Schema, Slice, Fragment, type Node } from "prosemirror-model";
import { EditorState, TextSelection, type Command } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { bindingsOf } from "../bindings/service";
import {
  INLINE_IMAGE,
  inlineImageSpec,
  INLINE_MATH,
  inlineMathSpec,
  FOOTNOTE,
  footnoteSpec,
  quoteCitationText,
  nodeName,
} from "../schema/schema";
import { parseInline } from "../serialize/inline";
import { safeAddress, supportedInline } from "./figure-html";
import { notifyQuoteFormat } from "./quote-format";
import { importFootnoteClipboard } from "./footnotes";

const inlineViews = new WeakMap<Element, EditorView>();
export const quoteInlineView = (dom: Element): EditorView | undefined => inlineViews.get(dom);

export class QuoteInlineEditor {
  readonly view: EditorView;
  private node: Node;
  private shown = false;

  constructor(
    readonly dom: HTMLElement,
    private readonly owner: EditorView,
    node: Node,
    private readonly onFocus: () => void,
    private readonly onChange: (previous: Node) => void,
    private readonly onSplitAtEnd?: () => boolean,
    private readonly options?: {
      readonly attribute: string;
      readonly label: string;
      /** 文章字段仅收纯文本；值来自宿主草稿，不由区块属性承载。 */
      readonly plainText?: boolean;
      readonly singleLine?: boolean;
      readonly readText?: () => string;
      /** 绑定图注的标记来自当前文章字段，格式和写权限由字段决定。 */
      readonly readMarkup?: () => string;
      readonly handleEnter?: (soft: boolean) => boolean;
      readonly restoreHistoryFocus?: () => void;
      readonly editable?: () => boolean;
      readonly withoutInteractiveFormatting?: boolean;
      readonly allowedMarks?: readonly string[];
      readonly allowMath?: boolean;
      readonly allowFootnotes?: boolean;
    },
  ) {
    this.node = node;
    const plain = options?.plainText === true;
    const math = !plain && options?.allowMath !== false;
    const footnotes = !plain && !options?.withoutInteractiveFormatting && options?.allowFootnotes !== false;
    let marks = owner.state.schema.spec.marks;
    if (options?.withoutInteractiveFormatting) marks = marks.remove("link");
    if (plain || options?.allowedMarks) {
      for (const name of Object.keys(owner.state.schema.marks))
        if (plain || !options?.allowedMarks?.includes(name)) marks = marks.remove(name);
    }
    const schema = new Schema<string, string>({
      nodes: {
        doc: {
          content: plain ? "(text | hard_break)*" : `(text | hard_break | ${INLINE_IMAGE} ${math ? `| ${INLINE_MATH}` : ""} ${footnotes ? `| ${FOOTNOTE}` : ""})*`,
          whitespace: "pre",
        },
        text: {},
        hard_break: {
          inline: true,
          selectable: false,
          parseDOM: [{ tag: "br" }],
          toDOM: () => ["br"],
        },
        ...(!plain ? { [INLINE_IMAGE]: inlineImageSpec } : {}),
        ...(math ? { [INLINE_MATH]: inlineMathSpec } : {}),
        ...(footnotes ? { [FOOTNOTE]: footnoteSpec } : {}),
      },
      marks,
    });
    const parentHistory =
      (command: Command): Command =>
      () => {
        const hadFocus = dom.ownerDocument.activeElement === dom;
        const changed = command(owner.state, owner.dispatch, owner);
        if (changed && hadFocus && !dom.isConnected) options?.restoreHistoryFocus?.();
        return changed;
      };
    const toggle = (name: string): Command => schema.marks[name] ? toggleMark(schema.marks[name]) : () => true;
    const link: Command = () => {
      if (!this.options?.withoutInteractiveFormatting) this.notify("link");
      return true;
    };
    const exit: Command = () => {
      owner.focus();
      this.notify("close");
      return true;
    };
    const inlineTerms = node.type.name === nodeName("core/post-terms");
    const fieldEdge = (end: boolean, extend = false): Command => (state, dispatch) => {
      const position = end ? state.doc.content.size : 0;
      const selection = TextSelection.create(state.doc, extend ? state.selection.anchor : position, position);
      dispatch?.(state.tr.setSelection(selection));
      return true;
    };
    this.view = new EditorView(
      { mount: dom },
      {
        ...(owner.someProp("clipboardSerializer")
          ? { clipboardSerializer: owner.someProp("clipboardSerializer")! }
          : {}),
        state: EditorState.create({
          doc: schema.topNodeType.create(null, this.fragment(schema)),
          plugins: [
            keymap({
              "Mod-b": toggle("strong"),
              "Mod-i": toggle("em"),
              "Mod-u": toggle("underline"),
              "Mod-k": link,
              "Mod-z": parentHistory(undo),
              "Shift-Mod-z": parentHistory(redo),
              "Mod-y": parentHistory(redo),
              ...(inlineTerms || plain && options?.attribute === "excerpt" ? {
                "Mod-Home": fieldEdge(false),
                "Mod-End": fieldEdge(true),
                "Mod-Shift-Home": fieldEdge(false, true),
                "Mod-Shift-End": fieldEdge(true, true),
              } : {}),
              // 同一视觉行有两个可编辑槽；浏览器默认的行末可能落进另一个槽。
              ...(inlineTerms ? {
                Home: fieldEdge(false),
                End: fieldEdge(true),
                "Shift-Home": fieldEdge(false, true),
                "Shift-End": fieldEdge(true, true),
              } : {}),
              Enter: (state, dispatch) => {
                if (options?.handleEnter?.(false)) return true;
                if (
                  this.onSplitAtEnd &&
                  state.selection.empty &&
                  state.selection.to === state.doc.content.size
                )
                  return this.onSplitAtEnd();
                if (plain && options?.singleLine) return true;
                dispatch?.(state.tr.replaceSelectionWith(schema.nodes.hard_break!.create()));
                return true;
              },
              "Shift-Enter": (state, dispatch) => {
                if (options?.handleEnter?.(true)) return true;
                if (plain && options?.singleLine) return true;
                dispatch?.(state.tr.replaceSelectionWith(schema.nodes.hard_break!.create()));
                return true;
              },
              Tab: exit,
              Escape: exit,
            }),
          ],
        }),
        editable: () => this.editable(),
        attributes: { role: "textbox", "aria-multiline": options?.singleLine ? "false" : "true" },
        dispatchTransaction: (tr) => {
          if ((!owner.editable || !this.view.editable) && (tr.docChanged || tr.storedMarksSet))
            return;
          const previous = this.view.state.doc;
          this.view.updateState(this.view.state.apply(tr));
          if (!this.view.state.doc.eq(previous) && !(plain && this.view.composing)) this.onChange(previous);
          this.notify("selection");
        },
        handleDOMEvents: {
          compositionend: () => {
            if (plain) setTimeout(() => { if (!this.view.isDestroyed) this.onChange(this.view.state.doc); }, 0);
            return false;
          },
          keydown: (_view, event) => {
            this.readSelection();
            if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k")
              event.stopPropagation();
            return false;
          },
          keyup: () => {
            this.readSelection();
            return false;
          },
          mouseup: () => {
            this.readSelection();
            return false;
          },
          focus: () => {
            if (!this.view.editable) return false;
            owner.dispatch(closeHistory(owner.state.tr).setMeta("addToHistory", false));
            this.onFocus();
            this.notify("selection");
            return false;
          },
          blur: () => {
            queueMicrotask(() => this.checkFocus());
            return false;
          },
        },
        handlePaste: (view, event) => {
          if (plain) {
            const text = event.clipboardData?.getData("text/plain") ?? "";
            view.dispatch(view.state.tr.insertText(options?.singleLine ? text.replace(/[\r\n]+/gu, " ") : text));
            return true;
          }
          const html = event.clipboardData?.getData("text/html") ?? "";
          if (footnotes) importFootnoteClipboard(owner, html);
          const template = document.createElement("template");
          template.innerHTML = html;
          if (
            html &&
            Array.from(template.content.childNodes).every(supportedInline)
          ) {
            const fragment = parseInline(schema, html, schema.topNodeType.create(), true);
            view.dispatch(view.state.tr.replaceSelection(new Slice(fragment, 0, 0)));
          } else
            view.dispatch(
              view.state.tr.insertText(event.clipboardData?.getData("text/plain") ?? ""),
            );
          return true;
        },
        handleDrop: (view, event) => {
          const text = event.dataTransfer?.getData("text/plain") ?? "";
          view.dispatch(view.state.tr.insertText(plain && options?.singleLine ? text.replace(/[\r\n]+/gu, " ") : text));
          return true;
        },
      },
    );
    inlineViews.set(dom, this.view);
    dom.ownerDocument.addEventListener("focusin", this.focusChanged);
    dom.ownerDocument.addEventListener("pointerdown", this.pointerDown);
  }

  private editable(): boolean {
    return this.owner.editable && (this.options?.readMarkup || !bindingsOf(this.node)[this.options?.attribute ?? "citation"]) && (this.options?.editable?.() ?? true);
  }

  private fragment(schema: Schema): Fragment {
    if (this.options?.readMarkup) {
      const template = this.dom.ownerDocument.createElement("template");
      template.innerHTML = this.options.readMarkup();
      for (const node of template.content.querySelectorAll("script,style,iframe,object,embed,template,svg")) node.remove();
      for (const link of template.content.querySelectorAll("a[href]"))
        if (!safeAddress(link.getAttribute("href"), true)) link.removeAttribute("href");
      return parseInline(schema, template.innerHTML, schema.topNodeType.create(), true);
    }
    if (this.options?.plainText) {
      const text = this.options.readText?.() ?? "";
      const lines = (this.options.singleLine ? text.replace(/[\r\n]+/gu, " ") : text.replace(/\r\n?/gu, "\n")).split("\n");
      return Fragment.fromArray(lines.flatMap((line, index) => [
        ...(index ? [schema.nodes.hard_break!.create()] : []), ...(line ? [schema.text(line)] : []),
      ]));
    }
    if (this.options || this.node.type.name === nodeName("core/pullquote"))
      return parseInline(
        schema,
        String(this.node.attrs[this.options?.attribute ?? "citation"] ?? ""),
        schema.topNodeType.create(),
        true,
      );
    const html = this.node.attrs.citation;
    if (this.node.attrs.citationFormat === "html" && typeof html === "string") {
      const template = document.createElement("template");
      template.innerHTML = html;
      if (Array.from(template.content.childNodes).every(supportedInline))
        return parseInline(schema, html, schema.topNodeType.create(), true);
    }
    const text = quoteCitationText(this.node);
    return text ? Fragment.from(schema.text(text)) : Fragment.empty;
  }

  update(node: Node): void {
    this.node = node;
    const view = this.view;
    const next = this.fragment(view.state.schema);
    if (!view.composing && !next.eq(view.state.doc.content)) {
      const tr = view.state.tr.replaceWith(0, view.state.doc.content.size, next);
      const end = tr.doc.content.size;
      tr.setSelection(
        TextSelection.create(
          tr.doc,
          Math.min(view.state.selection.anchor, end),
          Math.min(view.state.selection.head, end),
        ),
      );
      view.updateState(view.state.apply(tr));
    }
    view.setProps({ editable: () => this.editable() });
    if (!view.editable || this.dom.hidden) this.notify("close");
  }

  private notify(action: "selection" | "link" | "close"): void {
    if (this.options?.plainText) return;
    if (this.view.isDestroyed || (action !== "close" && !this.view.editable)) return;
    if (action === "close" && !this.shown) return;
    this.shown = action !== "close";
    notifyQuoteFormat(this.owner, { blockId: this.node.attrs.id, view: this.view, action,
      ...(this.options ? { label: this.options.label, withoutInteractiveFormatting: this.options.withoutInteractiveFormatting ?? false } : {}) });
  }

  /** 原生扩选先于 selectionchange；命令和工具栏接管焦点前同步最后一次浏览器选区。 */
  private readSelection(): void {
    const view = this.view;
    const selection = this.dom.ownerDocument.getSelection();
    if (
      view.composing ||
      !view.hasFocus() ||
      !(view.state.selection instanceof TextSelection) ||
      !selection?.anchorNode ||
      !selection.focusNode ||
      !this.dom.contains(selection.anchorNode) ||
      !this.dom.contains(selection.focusNode)
    )
      return;
    const anchor = view.posAtDOM(selection.anchorNode, selection.anchorOffset);
    const head = view.posAtDOM(selection.focusNode, selection.focusOffset);
    if (anchor !== view.state.selection.anchor || head !== view.state.selection.head)
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, anchor, head)));
  }

  private related(target: EventTarget | null): boolean {
    return (
      target instanceof globalThis.Node &&
      (this.dom.contains(target) ||
        (target instanceof Element && !!target.closest(".npe-quote-format-toolbar")))
    );
  }

  private checkFocus(): void {
    if (!this.related(this.dom.ownerDocument.activeElement)) this.notify("close");
  }
  private readonly focusChanged = () => this.checkFocus();
  private readonly pointerDown = (event: Event) => {
    if (!this.shown || this.related(event.target)) return;
    // 内层选中对象时，外层仍选着整块引用。切回正文先同步其插入点，随后的文字扩选才沿用刚点击的区块。
    if (
      event instanceof MouseEvent &&
      event.button === 0 &&
      !event.shiftKey &&
      !event.ctrlKey &&
      !event.metaKey &&
      !event.altKey &&
      event.target instanceof Element &&
      this.owner.dom.contains(event.target) &&
      !event.target.closest('[contenteditable="false"],button,input,textarea,a,img,math')
    ) {
      const hit = this.owner.posAtCoords({ left: event.clientX, top: event.clientY });
      if (hit && this.owner.state.doc.resolve(hit.pos).parent.inlineContent)
        this.owner.dispatch(
          this.owner.state.tr
            .setSelection(TextSelection.create(this.owner.state.doc, hit.pos))
            .setMeta("addToHistory", false),
        );
    }
    this.notify("close");
  };

  destroy(): void {
    inlineViews.delete(this.dom);
    this.notify("close");
    this.dom.ownerDocument.removeEventListener("focusin", this.focusChanged);
    this.dom.ownerDocument.removeEventListener("pointerdown", this.pointerDown);
    this.view.destroy();
  }
}

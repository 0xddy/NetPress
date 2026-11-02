/** 引文保存在父引用属性中；空输入框的开合只属于本次编辑会话。 */
import { __ } from "@netpress/editor-sdk";
import { closeHistory, redo, undo } from "prosemirror-history";
import { DOMSerializer, type Node } from "prosemirror-model";
import {
  NodeSelection,
  Plugin,
  PluginKey,
  type Command,
  type EditorState,
} from "prosemirror-state";
import {
  Decoration,
  DecorationSet,
  type EditorView,
  type NodeView,
  type ViewMutationRecord,
} from "prosemirror-view";
import { bindingsOf } from "../bindings/service";
import { nodeName, quoteCitationText } from "../schema/schema";
import { findById } from "../serialize/ids";
import "./quote-citation.css";

const key = new PluginKey<ReadonlySet<string>>("quoteCitation");
const citation = quoteCitationText;

/** 新输入以文本节点编码，真实尖括号永远不会被当作 HTML 格式。 */
function encodeCitation(value: string): string {
  const template = document.createElement("template");
  template.content.append(document.createTextNode(value));
  return template.innerHTML;
}

/** 嵌套可编辑元素仅获得焦点时，浏览器可能仍把原生光标留在 PM 正文中。 */
function ensureCitationCaret(cite: HTMLElement): void {
  if (cite.ownerDocument.activeElement !== cite) return;
  const selection = cite.ownerDocument.getSelection();
  if (!selection || (cite.contains(selection.anchorNode) && cite.contains(selection.focusNode)))
    return;
  const range = cite.ownerDocument.createRange();
  range.selectNodeContents(cite);
  range.collapse(false);
  selection.removeAllRanges();
  selection.addRange(range);
}

export function quoteCitationOpen(state: EditorState, node: Node): boolean {
  return !!citation(node) || !!key.getState(state)?.has(node.attrs.id);
}

export function toggleQuoteCitation(id: string): Command {
  return (state, dispatch, view) => {
    const target = findById(state.doc, id);
    if (
      !key.getState(state) ||
      target?.node.type.name !== nodeName("core/quote") ||
      bindingsOf(target.node).citation
    )
      return false;
    if (!dispatch) return true;
    const open = !quoteCitationOpen(state, target.node);
    const tr = closeHistory(state.tr).setMeta(key, { id, open });
    if (!open && (target.node.attrs.citation || target.node.attrs.citationFormat)) {
      tr.setNodeMarkup(target.pos, undefined, {
        ...target.node.attrs,
        citation: "",
        citationFormat: null,
      });
    } else tr.setMeta("addToHistory", false);
    dispatch(tr);
    if (open && view) {
      const selection = view.state.selection;
      // 工具栏同步调用 view.focus() 后再聚焦，避免它把焦点抢回正文。
      queueMicrotask(() => {
        const current = findById(view.state.doc, id);
        if (
          view.isDestroyed ||
          !current ||
          bindingsOf(current.node).citation ||
          !view.state.selection.eq(selection) ||
          !quoteCitationOpen(view.state, current.node)
        )
          return;
        const dom = view.nodeDOM(current.pos);
        if (dom instanceof HTMLElement) {
          const cite = dom.querySelector<HTMLElement>(":scope > [data-quote-citation] > cite");
          if (cite) {
            cite.focus();
            ensureCitationCaret(cite);
          }
        }
      });
    }
    return true;
  };
}

export function quoteCitationPlugin(): Plugin {
  return new Plugin<ReadonlySet<string>>({
    key,
    state: {
      init: () => new Set(),
      apply(tr, previous) {
        const next = new Set(previous);
        const change = tr.getMeta(key) as { id: string; open: boolean } | undefined;
        if (change?.open) next.add(change.id);
        else if (change) next.delete(change.id);
        if (tr.docChanged) for (const id of next) if (!findById(tr.doc, id)) next.delete(id);
        return next;
      },
    },
    appendTransaction(transactions, _old, state) {
      return transactions.some((tr) => tr.docChanged && tr.getMeta(key)?.open === false)
        ? closeHistory(state.tr).setMeta("addToHistory", false)
        : null;
    },
    props: {
      decorations(state) {
        const decorations: Decoration[] = [];
        state.doc.descendants((node, pos) => {
          if (node.type.name === nodeName("core/quote"))
            decorations.push(
              Decoration.node(pos, pos + node.nodeSize, {
                "data-citation-open": String(quoteCitationOpen(state, node)),
              }),
            );
        });
        return DecorationSet.create(state.doc, decorations);
      },
    },
  });
}

/** 正文由 PM 管理；独立的纯文本引文保留自己的原生光标和输入法状态。 */
export class QuoteCitationView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement;
  private readonly cite = document.createElement("cite");
  private composing = false;
  private node: Node;
  private ownAttrs: Set<string>;
  private ownClasses: Set<string>;

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
  ) {
    this.node = node;
    const rendered = DOMSerializer.renderSpec(document, node.type.spec.toDOM!(node));
    this.dom = rendered.dom as HTMLElement;
    this.ownAttrs = new Set(this.dom.getAttributeNames().filter((name) => name !== "class"));
    this.ownClasses = new Set(this.dom.classList);
    this.contentDOM = rendered.contentDOM as HTMLElement;
    this.dom.querySelector(":scope > cite")?.remove();
    // 非可编辑的间隔使 cite 成为独立 editing host，原生 input 才以 cite 为目标。
    const host = document.createElement("div");
    host.setAttribute("contenteditable", "false");
    host.setAttribute("data-quote-citation", "");
    host.append(this.cite);
    this.dom.append(host);
    this.cite.setAttribute("role", "textbox");
    this.cite.tabIndex = 0;
    this.cite.setAttribute("data-placeholder", __("Quote.CitationPlaceholder"));
    this.cite.setAttribute("aria-label", __("Quote.CitationPlaceholder"));
    this.cite.addEventListener("focus", () => {
      const pos = this.getPos();
      if (pos === undefined || bindingsOf(this.node).citation) return;
      const tr = closeHistory(view.state.tr).setMeta("addToHistory", false);
      tr.setSelection(NodeSelection.create(tr.doc, pos));
      view.dispatch(tr);
      queueMicrotask(() => ensureCitationCaret(this.cite));
    });
    this.cite.addEventListener("compositionstart", () => {
      this.composing = true;
    });
    this.cite.addEventListener("compositionend", () => {
      this.composing = false;
      this.write();
    });
    this.cite.addEventListener("input", () => {
      if (!this.composing) this.write();
    });
    this.cite.addEventListener("paste", (event) => {
      event.preventDefault();
      if (!bindingsOf(this.node).citation)
        this.insert(event.clipboardData?.getData("text/plain") ?? "");
    });
    this.cite.addEventListener("drop", (event) => {
      event.preventDefault();
      if (!bindingsOf(this.node).citation)
        this.insert(event.dataTransfer?.getData("text/plain") ?? "");
    });
    this.cite.addEventListener("beforeinput", (event) => {
      if (event.inputType.startsWith("format")) event.preventDefault();
      else if (
        !this.composing &&
        ["insertParagraph", "insertLineBreak"].includes(event.inputType)
      ) {
        event.preventDefault();
        this.insert("\n");
      }
    });
    this.cite.addEventListener("keydown", (event) => {
      if (event.isComposing || this.composing) return;
      if ((event.ctrlKey || event.metaKey) && ["z", "y"].includes(event.key.toLowerCase())) {
        event.preventDefault();
        const command = event.shiftKey || event.key.toLowerCase() === "y" ? redo : undo;
        command(view.state, view.dispatch, view);
      } else if (["Enter", "Tab", "Escape"].includes(event.key)) {
        event.preventDefault();
        if (event.key === "Enter") this.insert("\n");
        else view.focus();
      } else if (
        (event.ctrlKey || event.metaKey) &&
        ["b", "i", "u"].includes(event.key.toLowerCase())
      )
        event.preventDefault();
    });
    this.paint();
  }

  private insert(text: string) {
    const selection = this.dom.ownerDocument.getSelection();
    if (!selection?.rangeCount || !this.cite.contains(selection.anchorNode)) return;
    const range = selection.getRangeAt(0);
    range.deleteContents();
    const node = document.createTextNode(text);
    range.insertNode(node);
    range.setStartAfter(node);
    range.collapse(true);
    selection.removeAllRanges();
    selection.addRange(range);
    this.write();
  }

  private write() {
    const pos = this.getPos();
    if (pos === undefined) return;
    if (bindingsOf(this.node).citation) {
      this.paint();
      return;
    }
    const value = this.cite.textContent ?? "";
    if (value === citation(this.node) && (value || !this.node.attrs.citationFormat)) return;
    const tr = this.view.state.tr.setNodeMarkup(pos, undefined, {
      ...this.node.attrs,
      citation: encodeCitation(value),
      citationFormat: value ? "html" : null,
    });
    if (this.dom.ownerDocument.activeElement === this.cite)
      tr.setSelection(NodeSelection.create(tr.doc, pos));
    // 清空文字仍保留输入框，真正移除由工具栏命令完成。
    tr.setMeta(key, { id: this.node.attrs.id, open: true });
    this.view.dispatch(tr);
  }

  private paint() {
    this.cite.hidden = !quoteCitationOpen(this.view.state, this.node);
    this.cite.contentEditable = bindingsOf(this.node).citation ? "false" : "true";
    this.cite.setAttribute("contenteditable", this.cite.contentEditable);
    this.cite.setAttribute("aria-readonly", String(!!bindingsOf(this.node).citation));
    const value = citation(this.node);
    if (!this.composing && this.cite.textContent !== value) this.cite.textContent = value;
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node;
    const rendered = DOMSerializer.renderSpec(document, node.type.spec.toDOM!(node))
      .dom as HTMLElement;
    // 只更新外壳属性，不重建引文 DOM，父引用的样式更新不会打断输入。
    for (const attr of this.ownAttrs)
      if (!rendered.hasAttribute(attr)) this.dom.removeAttribute(attr);
    for (const attr of rendered.getAttributeNames())
      if (attr !== "class" && this.dom.getAttribute(attr) !== rendered.getAttribute(attr))
        this.dom.setAttribute(attr, rendered.getAttribute(attr)!);
    this.ownAttrs = new Set(rendered.getAttributeNames().filter((name) => name !== "class"));
    for (const name of this.ownClasses)
      if (!rendered.classList.contains(name)) this.dom.classList.remove(name);
    for (const name of rendered.classList) this.dom.classList.add(name);
    this.ownClasses = new Set(rendered.classList);
    this.paint();
    return true;
  }

  stopEvent(event: Event): boolean {
    return event.target instanceof globalThis.Node && this.cite.contains(event.target);
  }
  ignoreMutation(record: ViewMutationRecord): boolean {
    // PM 只管理 contentDOM 的正文；外壳的选中属性与引文的原生输入不应触发整块重读。
    if (record.type === "selection")
      return (
        this.cite.contains(record.target) || this.dom.ownerDocument.activeElement === this.cite
      );
    return !this.contentDOM.contains(record.target);
  }
}

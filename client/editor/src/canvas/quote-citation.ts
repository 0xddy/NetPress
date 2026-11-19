/** 引文保存在父引用属性中；空输入框的开合只属于本次编辑会话。 */
import { __ } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import { DOMSerializer, type Node } from "prosemirror-model";
import {
  NodeSelection,
  TextSelection,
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
import { findById, newId } from "../serialize/ids";
import { canInsert, insertionPoint } from "./blocks";
import { codeInlineFragment, serializeInline } from "../serialize/inline";
import { QuoteInlineEditor } from "./quote-inline";
import "./quote-citation.css";
import "./pullquote.css";

const key = new PluginKey<ReadonlySet<string>>("quoteCitation");
const citation = quoteCitationText;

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
  const pullquote = node.type.name === nodeName("core/pullquote");
  if (pullquote) {
    if (
      state.selection instanceof NodeSelection &&
      state.selection.node.type === node.type &&
      state.selection.node.attrs.id === node.attrs.id
    )
      return true;
    for (let depth = state.selection.$from.depth; depth > 0; depth--)
      if (
        state.selection.$from.node(depth).type === node.type &&
        state.selection.$from.node(depth).attrs.id === node.attrs.id
      )
        return true;
  }
  if (citation(node) || (!pullquote && key.getState(state)?.has(node.attrs.id))) return true;
  const paragraph = state.schema.nodes[nodeName("core/paragraph")];
  return (
    !!paragraph &&
    (node.attrs.citationFormat === "html" || node.type.name === nodeName("core/pullquote")) &&
    codeInlineFragment(state.schema, paragraph.create(), "", node.attrs.citation).size > 0
  );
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
          if ([nodeName("core/quote"), nodeName("core/pullquote")].includes(node.type.name))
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

/** 正文与引文各由自己的 PM 管理；父引用属性承载引文的保存与撤销。 */
export class QuoteCitationView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement;
  private readonly cite = document.createElement("cite");
  private readonly inline: QuoteInlineEditor;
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
    const pullquote = node.type.name === nodeName("core/pullquote");
    const citationParent = pullquote ? this.dom.querySelector("blockquote")! : this.dom;
    citationParent.querySelector(":scope > cite")?.remove();
    // 非可编辑的间隔使 cite 成为独立 editing host，原生 input 才以 cite 为目标。
    const host = document.createElement("div");
    host.setAttribute("contenteditable", "false");
    host.setAttribute("data-quote-citation", "");
    host.append(this.cite);
    citationParent.append(host);
    this.cite.setAttribute("role", "textbox");
    this.cite.tabIndex = 0;
    this.cite.setAttribute(
      "data-placeholder",
      (pullquote ? __("Pullquote.CitationPlaceholder") : __("Quote.CitationPlaceholder")),
    );
    this.cite.setAttribute(
      "aria-label",
      (pullquote ? __("Pullquote.CitationText") : __("Quote.CitationPlaceholder")),
    );
    if (pullquote) {
      this.contentDOM.setAttribute("role", "textbox");
      this.contentDOM.setAttribute("aria-label", __("Pullquote.Text"));
      this.contentDOM.setAttribute("data-placeholder", __("Pullquote.QuotePlaceholder"));
    }
    this.inline = new QuoteInlineEditor(
      this.cite,
      view,
      node,
      () => {
        const pos = this.getPos();
        if (pos === undefined || bindingsOf(this.node).citation) return;
        view.dispatch(
          view.state.tr
            .setSelection(NodeSelection.create(view.state.doc, pos))
            .setMeta("addToHistory", false),
        );
      },
      () => this.write(),
      pullquote ? () => this.splitAfter() : undefined,
    );
    view.dom.addEventListener("npe:layout", this.repaint);
    this.paint();
  }

  private write() {
    const pos = this.getPos();
    if (pos === undefined || this.view.state.doc.nodeAt(pos)?.attrs.id !== this.node.attrs.id)
      return;
    if (!this.view.editable || bindingsOf(this.node).citation) {
      this.paint();
      return;
    }
    const value = serializeInline(
      this.inline.view.state.schema,
      this.inline.view.state.doc.content,
    );
    const pullquote = this.node.type.name === nodeName("core/pullquote");
    if (
      value === this.node.attrs.citation &&
      (pullquote || this.node.attrs.citationFormat === "html")
    )
      return;
    const tr = this.view.state.tr.setNodeMarkup(pos, undefined, {
      ...this.node.attrs,
      citation: value,
      ...(!pullquote ? { citationFormat: value ? "html" : null } : {}),
    });
    if (this.dom.ownerDocument.activeElement === this.cite)
      tr.setSelection(NodeSelection.create(tr.doc, pos));
    // 清空文字仍保留输入框，真正移除由工具栏命令完成。
    if (!pullquote) tr.setMeta(key, { id: this.node.attrs.id, open: true });
    this.view.dispatch(tr);
  }

  private splitAfter(): boolean {
    const pos = this.getPos();
    if (!this.view.editable || pos === undefined || bindingsOf(this.node).citation) return false;
    const node = this.view.state.doc.nodeAt(pos);
    const paragraph = this.view.state.schema.nodes[nodeName("core/paragraph")];
    if (!node || node.attrs.id !== this.node.attrs.id || !paragraph) return false;
    const at = pos + node.nodeSize;
    if (!canInsert(insertionPoint(this.view.state, at), paragraph)) return false;
    const next = paragraph.createAndFill({ id: newId() });
    if (!next) return false;
    const tr = closeHistory(this.view.state.tr).insert(at, next);
    this.view.dispatch(tr.setSelection(TextSelection.create(tr.doc, at + 1)).scrollIntoView());
    this.view.dispatch(closeHistory(this.view.state.tr));
    this.view.focus();
    return true;
  }

  private readonly repaint = () => this.paint();

  private paint() {
    this.cite.hidden = !quoteCitationOpen(this.view.state, this.node);
    this.inline.update(this.node);
    this.cite.setAttribute(
      "aria-readonly",
      String(!this.view.editable || !!bindingsOf(this.node).citation),
    );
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

  destroy(): void {
    this.view.dom.removeEventListener("npe:layout", this.repaint);
    this.inline.destroy();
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

/** 脚注引用、编号及注释共享父文档历史，编辑宿主仅承载当前注释光标。 */
import { __, sprintf } from "@netpress/editor-sdk";
import { DOMSerializer, Fragment, Schema, type Node } from "prosemirror-model";
import {
  EditorState,
  NodeSelection,
  Plugin,
  TextSelection,
  type Transaction,
  type Command,
} from "prosemirror-state";
import { EditorView, type NodeView } from "prosemirror-view";
import { closeHistory, undo, redo } from "prosemirror-history";
import { keymap } from "prosemirror-keymap";
import { toggleMark } from "prosemirror-commands";
import { FOOTNOTE, INLINE_IMAGE, INLINE_MATH, nodeName } from "../schema/schema";
import { footnoteId, footnoteNotes, type Footnote } from "../schema/footnote";
import { bindingsOf } from "../bindings/service";
import { newId } from "../serialize/ids";
import { parseInline, serializeInline } from "../serialize/inline";
import { preservePreHtmlNewlines } from "../serialize/clipboard";
import type { EditorStore } from "../ui/store";
import { definitionOf } from "./blocks";
import { notifyQuoteFormat } from "./quote-format";
import { quoteInlineView } from "./quote-inline";
import { safeAddress } from "./figure-html";
import { el, placeholderBox, selectOnMouseDown } from "./views/chrome";
import "./footnotes.css";

const editors = new WeakMap<EditorView, Map<string, EditorView>>();
const caches = new WeakMap<EditorView, Map<string, string>>();
const noteSchemas = new WeakMap<Schema, Schema>();
function noteSchema(owner: Schema): Schema {
  let schema = noteSchemas.get(owner);
  if (!schema) {
    const specs = owner.spec.nodes;
    schema = new Schema({
      nodes: {
        doc: { content: "inline*" },
        text: { group: "inline" },
        hard_break: specs.get("hard_break")!,
        [INLINE_IMAGE]: specs.get(INLINE_IMAGE)!,
        [INLINE_MATH]: specs.get(INLINE_MATH)!,
      },
      marks: owner.spec.marks,
    });
    noteSchemas.set(owner, schema);
  }
  return schema;
}
function safeNoteMarkup(html: string): string {
  const template = document.createElement("template");
  template.innerHTML = html;
  for (const link of template.content.querySelectorAll("a[href]"))
    if (!safeAddress(link.getAttribute("href"), true)) link.removeAttribute("href");
  return template.innerHTML;
}
function cleanNote(schema: Schema, html: string): string {
  const inner = noteSchema(schema);
  return serializeInline(
    inner,
    parseInline(inner, safeNoteMarkup(html), inner.topNodeType.create(), true),
  );
}
const uuid = () => {
  if (typeof crypto.randomUUID === "function") return crypto.randomUUID();
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6]! & 15) | 64;
  bytes[8] = (bytes[8]! & 63) | 128;
  const hex = [...bytes].map((value) => value.toString(16).padStart(2, "0")).join("");
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
};
function notesEditable(owner: EditorView): boolean {
  if (owner.isDestroyed || !owner.editable) return false;
  let allowed = true;
  owner.state.doc.descendants((node) => {
    if (node.type.name === nodeName("core/footnotes") && bindingsOf(node).notes) allowed = false;
  });
  return allowed;
}

/** 剪贴板附带注释内容，仅在粘贴阶段消费，绝不进入正文持久化 HTML。 */
export function importFootnoteClipboard(owner: EditorView, html: string): void {
  const cache = caches.get(owner);
  if (!cache || !html.includes("data-np-note")) return;
  const template = document.createElement("template");
  template.innerHTML = html;
  for (const ref of template.content.querySelectorAll("sup[data-fn][data-np-note]")) {
    const id = footnoteId(ref.getAttribute("data-fn"));
    if (id) cache.set(id, cleanNote(owner.state.schema, ref.getAttribute("data-np-note") ?? ""));
  }
}

/** 引用阅读顺序是正文、子区块、出处；被删注释内容缓存仅供本次编辑的撤销恢复。 */
export function syncFootnotes(
  state: EditorState,
  cache = new Map<string, string>(),
): Transaction | null {
  const tailType = state.schema.nodes[nodeName("core/footnotes")];
  if (!tailType || !state.schema.nodes[FOOTNOTE]) return null;
  const tails: { node: Node; pos: number }[] = [];
  const seenNotes = new Set<string>();
  state.doc.descendants((node, pos) => {
    if (node.type === tailType) {
      tails.push({ node, pos });
      for (const note of footnoteNotes(node.attrs.notes))
        if (!seenNotes.has(note.id)) {
          cache.set(note.id, cleanNote(state.schema, note.content));
          seenNotes.add(note.id);
        }
      return false;
    }
    return true;
  });
  const used = new Set<string>(),
    notes: Footnote[] = [];
  let tr: Transaction | null = null;
  const reference = (node: Node) => {
    const original = footnoteId(node.attrs.id);
    let id = original ?? uuid();
    while (used.has(id)) id = uuid();
    used.add(id);
    const number = notes.length + 1;
    const content = original ? (cache.get(original) ?? "") : "";
    cache.set(id, content);
    notes.push({ id, content });
    return node.type.create({ id, number });
  };
  const visit = (node: Node, pos: number) => {
    if (node.type === tailType) return;
    if (node.type.name === FOOTNOTE) {
      const next = reference(node);
      if (!next.eq(node)) {
        tr ??= state.tr;
        tr.setNodeMarkup(pos, undefined, next.attrs, []);
      }
      return;
    }
    node.forEach((child, offset) => visit(child, pos + 1 + offset));
    if (
      (node.type.name === nodeName("core/pullquote") || node.type.name === nodeName("core/quote") && node.attrs.citationFormat === "html") &&
      String(node.attrs.citation).includes("data-fn")
    ) {
      const paragraph = state.schema.nodes[nodeName("core/paragraph")]!;
      const content = parseInline(
        state.schema,
        String(node.attrs.citation),
        paragraph.create(),
        true,
      );
      const nodes: Node[] = [];
      content.forEach((child) =>
        nodes.push(child.type.name === FOOTNOTE ? reference(child) : child),
      );
      const html = serializeInline(state.schema, Fragment.from(nodes));
      if (html !== node.attrs.citation) {
        tr ??= state.tr;
        tr.setNodeAttribute(pos, "citation", html);
      }
    }
  };
  state.doc.forEach((node, pos) => visit(node, pos));
  for (const tail of tails)
    if (JSON.stringify(tail.node.attrs.notes) !== JSON.stringify(notes)) {
      tr ??= state.tr;
      tr.setNodeAttribute(tail.pos, "notes", notes);
    }
  if (!tails.length && notes.length) {
    tr ??= state.tr;
    tr.insert(tr.doc.content.size, tailType.create({ id: newId(), notes }));
  }
  return tr?.setMeta("addToHistory", false) ?? null;
}
export function footnotesPlugin(): Plugin {
  const cache = new Map<string, string>();
  const clipboard = new (class extends DOMSerializer {
    constructor() {
      super({}, {});
    }
    override serializeFragment(
      fragment: Fragment,
      options: Parameters<DOMSerializer["serializeFragment"]>[1] = {},
      target?: Parameters<DOMSerializer["serializeFragment"]>[2],
    ) {
      const dom = fragment.firstChild
        ? DOMSerializer.fromSchema(fragment.firstChild.type.schema).serializeFragment(
            fragment,
            options,
            target,
          )
        : (target ?? (options.document ?? document).createDocumentFragment());
      for (const ref of dom.querySelectorAll("sup[data-fn]")) {
        const id = footnoteId(ref.getAttribute("data-fn"));
        if (id && cache.has(id)) ref.setAttribute("data-np-note", cache.get(id)!);
      }
      preservePreHtmlNewlines(dom);
      return dom;
    }
  })();
  return new Plugin({
    props: {
      clipboardSerializer: clipboard,
      handlePaste(owner, event) {
        importFootnoteClipboard(owner, event.clipboardData?.getData("text/html") ?? "");
        return false;
      },
    },
    appendTransaction: (transactions, _old, state) =>
      transactions.some((tr) => tr.docChanged) ? syncFootnotes(state, cache) : null,
    view(owner) {
      caches.set(owner, cache);
      owner.state.doc.descendants((node) => {
        if (node.type.name === nodeName("core/footnotes"))
          for (const note of footnoteNotes(node.attrs.notes))
            if (!cache.has(note.id)) cache.set(note.id, note.content);
      });
      const click = (event: MouseEvent) => {
        const reference =
          event.target instanceof Element ? event.target.closest("sup[data-fn]") : null;
        const id = footnoteId(reference?.getAttribute("data-fn"));
        if (!id) return;
        event.preventDefault();
        event.stopPropagation();
        queueMicrotask(() => {
          if (!owner.isDestroyed) focusFootnote(owner, id);
        });
      };
      owner.dom.addEventListener("click", click, true);
      return {
        update() {
          for (const inner of editors.get(owner)?.values() ?? [])
            inner.setProps({ editable: () => notesEditable(owner) });
        },
        destroy() {
          caches.delete(owner);
          owner.dom.removeEventListener("click", click, true);
        },
      };
    },
  });
}

export function canInsertFootnote(store: EditorStore, targetView = store.canvas.view): boolean {
  if (
    store.canvas.view.isDestroyed ||
    !store.canvas.view.editable ||
    targetView.isDestroyed ||
    !targetView.editable ||
    !targetView.state.schema.nodes[FOOTNOTE] ||
    !store.state.schema.nodes[nodeName("core/footnotes")]
  )
    return false;
  if (targetView === store.canvas.view) {
    const position = targetView.state.selection.$from;
    for (let depth = 1; depth <= position.depth; depth++) {
      const node = position.node(depth);
      if (node.type.name === nodeName("core/read-more")) return false;
      const field = definitionOf(store.canvas.codec, node.type)?.content.attribute;
      const bindings = bindingsOf(node);
      if ((field && bindings[field]) || bindings.caption || bindings.rows) return false;
    }
  } else if (!store.canvas.view.dom.contains(targetView.dom)) return false;
  let bound = false;
  store.state.doc.descendants((node) => {
    if (node.type.name === nodeName("core/footnotes") && bindingsOf(node).notes) bound = true;
  });
  return !bound && targetView.state.selection.$from.parent.inlineContent;
}
export function focusFootnote(owner: EditorView, id: string): boolean {
  const target = editors.get(owner)?.get(id);
  if (!target || target.isDestroyed || !target.editable) return false;
  target.dispatch(target.state.tr.setSelection(TextSelection.atEnd(target.state.doc)));
  target.focus();
  return true;
}
export function returnToFootnote(owner: EditorView, id: string): boolean {
  const normalized = footnoteId(id);
  if (!normalized) return false;
  id = normalized;
  if (owner.isDestroyed) return false;
  let position: number | null = null;
  owner.state.doc.descendants((node, pos) => {
    if (node.type.name === FOOTNOTE && node.attrs.id === id) position = pos + node.nodeSize;
  });
  if (position !== null) {
    owner.dispatch(owner.state.tr.setSelection(TextSelection.create(owner.state.doc, position)));
    owner.focus();
    return true;
  }
  const ref = owner.dom.querySelector<HTMLElement>(`sup[data-fn="${id}"]`);
  const cite = ref?.closest("cite");
  if (cite) {
    const target = quoteInlineView(cite);
    let pos: number | null = null;
    target?.state.doc.descendants((node, offset) => {
      if (node.type.name === FOOTNOTE && node.attrs.id === id) pos = offset + node.nodeSize;
    });
    if (target && pos !== null)
      target.dispatch(target.state.tr.setSelection(TextSelection.create(target.state.doc, pos)));
    cite.focus();
    return true;
  }
  return false;
}
export function insertFootnote(store: EditorStore, targetView = store.canvas.view): boolean {
  if (!canInsertFootnote(store, targetView)) return false;
  const selected = targetView.state.selection;
  const id =
    selected instanceof NodeSelection && selected.node.type.name === FOOTNOTE
      ? String(selected.node.attrs.id)
      : uuid();
  if (!(selected instanceof NodeSelection && selected.node.type.name === FOOTNOTE)) {
    const position = selected.to;
    const node = targetView.state.schema.nodes[FOOTNOTE]!.create({ id, number: 1 });
    const before = targetView.state.doc;
    const tr = targetView.state.tr.insert(position, node);
    tr.setSelection(TextSelection.create(tr.doc, position + 1));
    targetView.dispatch(closeHistory(tr));
    if (before.eq(targetView.state.doc)) return false;
  }
  queueMicrotask(() => {
    if (!store.canvas.view.isDestroyed) focusFootnote(store.canvas.view, id);
  });
  return true;
}

export class FootnotesView implements NodeView {
  readonly dom = document.createElement("ol");
  private node: Node;
  private emptyState?: HTMLLIElement;
  private readonly children = new Map<string, { li: HTMLLIElement; view: EditorView }>();
  constructor(
    node: Node,
    private readonly owner: EditorView,
    private readonly getPos: () => number | undefined,
  ) {
    this.node = node;
    this.dom.className = "wp-block-footnotes np-block-footnotes npe-footnotes";
    this.dom.contentEditable = "false";
    this.paint();
  }
  private paint() {
    const rendered = DOMSerializer.renderSpec(document, this.node.type.spec.toDOM!(this.node))
      .dom as HTMLElement;
    this.dom.className =
      rendered.className +
      " npe-footnotes" +
      (this.dom.classList.contains("ProseMirror-selectednode") ? " ProseMirror-selectednode" : "");
    this.dom.style.cssText = rendered.style.cssText;
    if (rendered.id) this.dom.id = rendered.id;
    else this.dom.removeAttribute("id");
    const notes = footnoteNotes(this.node.attrs.notes);
    const live = new Set(notes.map((note) => note.id));
    for (const [id, child] of this.children)
      if (!live.has(id)) {
        child.view.destroy();
        child.li.remove();
        this.children.delete(id);
        editors.get(this.owner)?.delete(id);
      }
    if (notes.length === 0) {
      this.dom.classList.add("is-empty-footnotes");
      this.dom.setAttribute("role", "presentation");
      if (!this.emptyState) {
        this.emptyState = el("li");
        this.emptyState.setAttribute("role", "presentation");
        const box = placeholderBox({
          icon: "format-list-numbered", title: __("Footnotes.Title"), media: true,
          hint: __("Footnotes.Empty"), actions: [],
        });
        selectOnMouseDown(box, this.owner, this.getPos);
        this.emptyState.append(box);
      }
      if (this.emptyState.parentElement !== this.dom) this.dom.append(this.emptyState);
      return;
    }
    this.dom.removeAttribute("role");
    this.emptyState?.remove();
    const schema = noteSchema(this.owner.state.schema);
    for (const [index, note] of notes.entries()) {
      let child = this.children.get(note.id);
      if (!child) {
        const li = document.createElement("li"),
          body = document.createElement("span"),
          back = document.createElement("a");
        body.id = note.id;
        body.dataset.footnoteEditable = "";
        body.tabIndex = 0;
        body.setAttribute("role", "textbox");
        body.setAttribute("aria-multiline", "true");
        back.href = `#${note.id}-link`;
        back.textContent = "↩︎";
        back.setAttribute("aria-label", sprintf(__("Footnotes.Backlink"), index + 1));
        back.onclick = (event) => {
          event.preventDefault();
          event.stopPropagation();
          returnToFootnote(this.owner, note.id);
        };
        li.append(body, document.createTextNode(" "), back);
        const notify = (action: "selection" | "link" | "close") =>
          notifyQuoteFormat(this.owner, { blockId: this.node.attrs.id, view: inner, action });
        const enter: Command = (state, dispatch) => {
          dispatch?.(
            state.tr.replaceSelectionWith(state.schema.nodes.hard_break!.create()).scrollIntoView(),
          );
          return true;
        };
        const inner = new EditorView(
          { mount: body },
          {
            state: EditorState.create({
              schema,
              doc: schema.topNodeType.create(
                null,
                parseInline(schema, note.content, schema.topNodeType.create(), true),
              ),
              plugins: [
                keymap({
                  Enter: enter,
                  "Shift-Enter": enter,
                  "Mod-b": toggleMark(schema.marks.strong!),
                  "Mod-i": toggleMark(schema.marks.em!),
                  "Mod-u": toggleMark(schema.marks.underline!),
                  "Mod-k": () => {
                    notify("link");
                    return true;
                  },
                  "Mod-z": () => undo(this.owner.state, this.owner.dispatch, this.owner),
                  "Shift-Mod-z": () => redo(this.owner.state, this.owner.dispatch, this.owner),
                  Escape: () => returnToFootnote(this.owner, note.id),
                }),
              ],
            }),
            editable: () => notesEditable(this.owner),
            transformPastedHTML: safeNoteMarkup,
            dispatchTransaction: (tr) => {
              if (!notesEditable(this.owner) && (tr.docChanged || tr.storedMarksSet)) return;
              const previous = inner.state.doc;
              inner.updateState(inner.state.apply(tr));
              if (!inner.state.doc.eq(previous)) {
                const pos = this.getPos();
                if (pos !== undefined && !bindingsOf(this.node).notes) {
                  const content = serializeInline(inner.state.schema, inner.state.doc.content);
                  const transaction = this.owner.state.tr;
                  this.owner.state.doc.descendants((tail, offset) => {
                    if (tail.type === this.node.type)
                      transaction.setNodeAttribute(
                        offset,
                        "notes",
                        footnoteNotes(tail.attrs.notes).map((current) =>
                          current.id === note.id ? { id: note.id, content } : current,
                        ),
                      );
                  });
                  this.owner.dispatch(transaction);
                }
              }
              notify("selection");
            },
            handleDOMEvents: {
              focus: () => {
                const pos = this.getPos();
                if (pos !== undefined)
                  this.owner.dispatch(
                    this.owner.state.tr
                      .setSelection(NodeSelection.create(this.owner.state.doc, pos))
                      .setMeta("addToHistory", false),
                  );
                notify("selection");
                return false;
              },
              keydown: (_view, event) => {
                if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k")
                  event.stopPropagation();
                return false;
              },
              blur: () => {
                queueMicrotask(() => {
                  if (
                    !inner.isDestroyed &&
                    !body.contains(document.activeElement) &&
                    !(
                      document.activeElement instanceof Element &&
                      document.activeElement.closest(".npe-quote-format-toolbar")
                    )
                  )
                    notify("close");
                });
                return false;
              },
            },
          },
        );
        child = { li, view: inner };
        this.children.set(note.id, child);
        let registry = editors.get(this.owner);
        if (!registry) {
          registry = new Map();
          editors.set(this.owner, registry);
        }
        registry.set(note.id, inner);
      }
      const expected = parseInline(
        child.view.state.schema,
        note.content,
        child.view.state.schema.topNodeType.create(),
        true,
      );
      if (!expected.eq(child.view.state.doc.content)) {
        const tr = child.view.state.tr.replaceWith(0, child.view.state.doc.content.size, expected);
        const end = tr.doc.content.size;
        tr.setSelection(
          TextSelection.create(
            tr.doc,
            Math.min(child.view.state.selection.anchor, end),
            Math.min(child.view.state.selection.head, end),
          ),
        );
        child.view.updateState(child.view.state.apply(tr));
      }
      child.view.setProps({ editable: () => notesEditable(this.owner) });
      child.li
        .querySelector(":scope > a")
        ?.setAttribute("aria-label", sprintf(__("Footnotes.Backlink"), index + 1));
      if (this.dom.children[index] !== child.li)
        this.dom.insertBefore(child.li, this.dom.children[index] ?? null);
    }
  }
  update(node: Node): boolean {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node;
    this.paint();
    return true;
  }
  stopEvent(event: Event): boolean {
    return event.target instanceof globalThis.Node && this.dom.contains(event.target);
  }
  ignoreMutation(): boolean {
    return true;
  }
  destroy() {
    for (const [id, child] of this.children) {
      child.view.destroy();
      editors.get(this.owner)?.delete(id);
    }
    this.children.clear();
  }
}

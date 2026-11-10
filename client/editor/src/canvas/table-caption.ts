import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, Plugin, PluginKey, TextSelection, type Command, type EditorState } from "prosemirror-state";
import { Decoration, DecorationSet, type EditorView } from "prosemirror-view";
import { bindingsOf } from "../bindings/service";
import { TABLE_SETUP } from "../schema/canvas";
import { nodeName } from "../schema/schema";
import { findById, newId } from "../serialize/ids";
import { serializeInline } from "../serialize/inline";
import { blockTarget, canInsert, insertionPoint, setBlockMarkup } from "./blocks";
import { finiteBlocked } from "./finite";
import { QuoteInlineEditor, quoteInlineView } from "./quote-inline";

const key = new PluginKey<string | null>("table-caption");
const table = nodeName("core/table");

export function tableCaptionOpen(state: EditorState, node: Node): boolean {
  return !!node.attrs.caption || key.getState(state) === node.attrs.id;
}

export function tableCaptionPlugin(): Plugin<string | null> {
  return new Plugin<string | null>({
    key,
    state: {
      init: () => null,
      apply(tr, previous) {
        const id = tr.getMeta(key) as string | null | undefined;
        return id !== undefined ? id : blockTarget(tr)?.node.attrs.id === previous ? previous : null;
      },
    },
    props: {
      decorations(state) {
        const id = key.getState(state);
        const found = id ? findById(state.doc, id) : null;
        return found ? DecorationSet.create(state.doc, [
          Decoration.node(found.pos, found.pos + found.node.nodeSize, { "data-table-caption-open": "" }),
        ]) : null;
      },
    },
  });
}

export function toggleTableCaption(id: string): Command {
  return (state, dispatch, view) => {
    const found = findById(state.doc, id);
    if (!found || found.node.type.name !== table || found.node.attrs[TABLE_SETUP] ||
      view?.editable === false || bindingsOf(found.node).caption || finiteBlocked(state, found.pos)) return false;
    if (!dispatch) return true;
    const open = !tableCaptionOpen(state, found.node);
    const tr = closeHistory(state.tr).setMeta(key, open ? id : null);
    if (!open && found.node.attrs.caption) tr.setNodeAttribute(found.pos, "caption", "");
    else tr.setMeta("addToHistory", false);
    tr.setSelection(NodeSelection.create(tr.doc, found.pos));
    dispatch(tr);
    if (tr.docChanged && view && !view.isDestroyed) view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
    if (open && view) queueMicrotask(() => {
      if (view.isDestroyed || key.getState(view.state) !== id) return;
      const current = findById(view.state.doc, id);
      const dom = current ? view.nodeDOM(current.pos) : null;
      const input = dom instanceof HTMLElement ? dom.querySelector("[data-table-caption] [contenteditable=true]") : null;
      if (input) quoteInlineView(input)?.focus();
    });
    return true;
  };
}

/** 表格正文仍由外层格网管理，图注借用属性型富文本编辑器和外层历史。 */
export class TableCaptionEditor {
  readonly dom: HTMLElement;
  private readonly input: HTMLElement;
  private inline: QuoteInlineEditor | undefined;

  constructor(private readonly owner: EditorView, private readonly getPos: () => number | undefined) {
    const doc = owner.dom.ownerDocument;
    this.dom = doc.createElement("figcaption");
    this.dom.className = "npe-caption";
    this.dom.dataset.tableCaption = "";
    this.dom.contentEditable = "false";
    this.input = doc.createElement("div");
    this.input.setAttribute("aria-label", __("Table.CaptionText"));
    this.input.dataset.placeholder = __("VideoControls.AddCaption");
    this.dom.append(this.input);
  }

  update(node: Node): void {
    this.dom.hidden = !tableCaptionOpen(this.owner.state, node);
    if (this.dom.hidden) {
      this.inline?.destroy();
      this.inline = undefined;
      return;
    }
    if (!this.inline) this.inline = new QuoteInlineEditor(
      this.input, this.owner, node, () => this.select(node.attrs.id), () => this.write(node.attrs.id),
      () => this.split(node.attrs.id), {
        attribute: "caption", label: __("Table.CaptionText"),
        editable: () => this.editable(node.attrs.id), allowFootnotes: false, allowMath: false,
      },
    );
    this.inline.update(node);
    this.input.setAttribute("aria-readonly", String(!this.editable(node.attrs.id)));
  }

  private live(id: string) {
    const pos = this.getPos();
    if (pos === undefined || this.owner.isDestroyed) return null;
    const node = this.owner.state.doc.nodeAt(pos);
    return node?.type.name === table && node.attrs.id === id ? { pos, node } : null;
  }

  private editable(id: string): boolean {
    const found = this.live(id);
    return !!found && this.owner.editable && !bindingsOf(found.node).caption && !finiteBlocked(this.owner.state, found.pos);
  }

  private select(id: string): void {
    const found = this.live(id);
    if (!found || !this.editable(id)) return;
    const tr = this.owner.state.tr;
    this.owner.dispatch(tr.setSelection(NodeSelection.create(tr.doc, found.pos)).setMeta(key, id).setMeta("addToHistory", false));
  }

  private write(id: string): void {
    const found = this.live(id);
    const state = this.inline?.view.state;
    if (!found || !state || !this.editable(id)) return;
    const caption = serializeInline(state.schema, state.doc.content);
    if (caption === found.node.attrs.caption) return;
    const tr = this.owner.state.tr.setMeta(key, id);
    this.owner.dispatch(setBlockMarkup(tr, found.pos, { ...found.node.attrs, caption }));
  }

  private split(id: string): boolean {
    const found = this.live(id);
    if (!found || !this.editable(id)) return false;
    const state = this.owner.state;
    const paragraph = state.schema.nodes[nodeName("core/paragraph")];
    const at = found.pos + found.node.nodeSize;
    if (!paragraph || !canInsert(insertionPoint(state, at), paragraph)) return false;
    const next = paragraph.createAndFill({ id: newId() });
    if (!next) return false;
    const tr = closeHistory(state.tr).insert(at, next);
    this.owner.dispatch(tr.setSelection(TextSelection.create(tr.doc, at + 1)).scrollIntoView());
    this.owner.focus();
    return true;
  }

  destroy(): void { this.inline?.destroy(); }
}

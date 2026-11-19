import { __ } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import { Fragment, type Node } from "prosemirror-model";
import { NodeSelection, TextSelection, type Transaction } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { stageBindingValue, type AttributeBindingControl } from "../../bindings/control";
import { serializeInline } from "../../serialize/inline";
import { findById } from "../../serialize/ids";
import { QuoteInlineEditor } from "../quote-inline";
import { canInsertAt } from "../blocks";
import { exitEmptyBoundListItem } from "../lists";
import { nodeName } from "../../schema/schema";

export interface RichFieldPort {
  readonly key: string;
  read(): string | undefined;
  editable(): boolean;
  stage(tr: Transaction, value: string): boolean;
  subscribe?(update: () => void): () => void;
}

export function formRichField(form: HTMLFormElement, key: string, source: AttributeBindingControl): RichFieldPort {
  return {
    key,
    read: () => source.read(),
    editable: () => source.editable(),
    stage: (tr, value) => stageBindingValue(tr, form, source, value),
  };
}

/** 就地编辑来源字段，区块正文保留解除绑定时的回退内容。 */
export class BoundRichText {
  readonly dom: HTMLElement;
  private readonly editor: QuoteInlineEditor;
  private readonly unsubscribe: (() => void) | undefined;
  private node: Node;
  private group = 0;
  private lastInput = 0;

  constructor(
    private readonly owner: EditorView,
    node: Node,
    private readonly getPos: () => number | undefined,
    private readonly source: RichFieldPort,
    attribute: string,
    title: string,
  ) {
    this.node = node;
    this.dom = owner.dom.ownerDocument.createElement("span");
    const isCaption = attribute === "caption";
    const isButton = node.type.name === "core_button";
    const label = isCaption ? __("ImageDialog.Caption") : isButton ? __("Decorations.ButtonText") : title;
    this.dom.setAttribute("aria-label", label);
    this.dom.dataset.npBoundField = source.key;
    this.dom.dataset.richtextEditable = "";
    this.dom.dataset.placeholder = isCaption ? __("VideoControls.AddCaption") :
      node.type.name === "core_paragraph" ? __("Decorations.TypeToChooseABlock") : label;
    this.editor = new QuoteInlineEditor(this.dom, owner, node, () => {
      const pos = getPos();
      if (pos !== undefined && owner.state.doc.nodeAt(pos) === this.node)
        owner.dispatch(owner.state.tr.setSelection(NodeSelection.create(owner.state.doc, pos)));
      this.lastInput = 0;
    }, (previous) => this.write(previous), undefined, {
      attribute,
      label,
      readMarkup: () => source.read() ?? serializeInline(this.node.type.schema,
        this.node.type.name === "core_list_item" ? this.node.firstChild?.content ?? Fragment.empty : this.node.content),
      ...(!isCaption && { handleEnter: (soft: boolean) => this.enter(soft) }),
      restoreHistoryFocus: () => this.focusAfterMove(),
      editable: () => source.editable(),
      withoutInteractiveFormatting: isButton,
      allowMath: false,
      allowFootnotes: false,
    });
    this.sync(node);
    this.unsubscribe = source.subscribe?.(() => this.sync(this.node));
  }

  sync(node: Node): void {
    this.node = node;
    this.editor.update(node);
    const { view } = this.editor;
    this.dom.tabIndex = view.editable ? 0 : -1;
    this.dom.setAttribute("aria-readonly", String(!view.editable));
    this.dom.toggleAttribute("data-np-field-empty", view.state.doc.content.size === 0);
  }

  focus(): void {
    this.editor.view.focus();
  }

  destroy(): void {
    this.unsubscribe?.();
    this.editor.destroy();
  }

  private enter(soft: boolean): boolean {
    const { state } = this.owner;
    const pos = this.getPos();
    if (pos === undefined || !this.source.editable() || state.doc.nodeAt(pos) !== this.node) return true;
    const list = this.node.type.name === "core_list_item";
    if (list && !this.node.firstChild?.content.size && this.editor.view.state.doc.content.size === 0) {
      if (exitEmptyBoundListItem(pos)(state, this.owner.dispatch, this.owner) && this.owner.state.doc !== state.doc)
        this.focusAfterMove();
      return true;
    }
    if (soft) return false;
    const sibling = list || this.node.type.name === "core_button";
    const type = sibling ? this.node.type : state.schema.nodes[nodeName("core/paragraph")]!;
    const at = pos + this.node.nodeSize;
    if (!canInsertAt(state, at, type)) return false;
    const next = type.createAndFill();
    if (!next) return false;
    const tr = closeHistory(state.tr.insert(at, next));
    tr.setSelection(TextSelection.near(tr.doc.resolve(at + (list ? 2 : 1)), 1));
    this.owner.dispatch(tr.scrollIntoView());
    this.owner.focus();
    return true;
  }

  private focusAfterMove(): void {
    const found = findById(this.owner.state.doc, this.node.attrs.id);
    const moved = found ? this.owner.nodeDOM(found.pos) : null;
    const bound = moved instanceof Element ? moved.querySelector<HTMLElement>("[data-np-bound-field]") : null;
    if (bound?.isContentEditable) bound.focus();
    else this.owner.focus();
  }

  private write(previous: Node): void {
    const { doc, schema } = this.editor.view.state;
    const tr = this.owner.state.tr;
    if (!this.source.stage(tr, serializeInline(schema, doc.content)) || !tr.steps.length) {
      this.sync(this.node);
      return;
    }
    // 仅样式变化独立撤销，连续键入仍合并为一组。
    const now = Date.now();
    const format = previous.textContent === doc.textContent;
    if (format || now - this.lastInput > 500) {
      closeHistory(tr);
      this.group++;
    }
    this.lastInput = format ? 0 : now;
    this.owner.dispatch(tr.setMeta("composition", `npBoundRichText:${this.node.attrs.id}:${this.group}`));
    this.sync(this.node);
  }
}

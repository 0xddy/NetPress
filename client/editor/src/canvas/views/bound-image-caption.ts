import { __ } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { stageBindingValue, type AttributeBindingControl } from "../../bindings/control";
import { serializeInline } from "../../serialize/inline";
import { QuoteInlineEditor } from "../quote-inline";

/** 图注编辑的是来源字段，图片正文只保留解除绑定时的回退内容。 */
export class BoundImageCaption {
  readonly dom: HTMLElement;
  private readonly editor: QuoteInlineEditor;
  private node: Node;
  private group = 0;
  private lastInput = 0;

  constructor(
    private readonly owner: EditorView,
    node: Node,
    getPos: () => number | undefined,
    private readonly form: HTMLFormElement,
    private readonly source: AttributeBindingControl,
    key: string,
  ) {
    this.node = node;
    this.dom = owner.dom.ownerDocument.createElement("span");
    const label = __("ImageDialog.Caption");
    this.dom.setAttribute("aria-label", label);
    this.dom.dataset.npBoundField = key;
    this.dom.dataset.richtextEditable = "";
    this.dom.dataset.placeholder = __("VideoControls.AddCaption");
    this.editor = new QuoteInlineEditor(this.dom, owner, node, () => {
      const pos = getPos();
      if (pos !== undefined && owner.state.doc.nodeAt(pos) === this.node)
        owner.dispatch(owner.state.tr.setSelection(NodeSelection.create(owner.state.doc, pos)));
      this.lastInput = 0;
    }, (previous) => this.write(previous), undefined, {
      attribute: "caption",
      label,
      readMarkup: () => source.read() ?? serializeInline(this.node.type.schema, this.node.content),
      editable: () => source.editable(),
      allowMath: false,
      allowFootnotes: false,
    });
    this.sync(node);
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
    this.editor.destroy();
  }

  private write(previous: Node): void {
    const { doc, schema } = this.editor.view.state;
    const tr = this.owner.state.tr;
    if (!stageBindingValue(tr, this.form, this.source, serializeInline(schema, doc.content)) || !tr.steps.length) {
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
    this.owner.dispatch(tr.setMeta("composition", `npRichCaption:${this.node.attrs.id}:${this.group}`));
    this.sync(this.node);
  }
}

import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, TextSelection } from "prosemirror-state";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import { bindingsOf } from "../../bindings/service";
import type { BlockDefinition } from "../../schema/definitions";
import { nodeName } from "../../schema/schema";
import { newId } from "../../serialize/ids";
import { canInsert, insertionPoint, setBlockMarkup } from "../blocks";
import { selectOnMouseDown } from "./chrome";
import "./content-boundary.css";

/** 内容边界保留同一个文字控件，输入不重建邻块或正文容器。 */
export class ContentBoundaryView implements NodeView {
  readonly dom = document.createElement("div");
  private readonly label = document.createElement("span");
  private readonly input: HTMLInputElement | null;
  private composing = false;
  private compositionValid = false;
  private destroyed = false;

  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
  ) {
    this.dom.className = "npe-content-boundary";
    this.dom.dataset.block = definition.name;
    this.dom.contentEditable = "false";
    this.label.className = "npe-content-boundary__label";
    this.input = definition.name === "core/more" ? document.createElement("input") : null;
    if (this.input) {
      this.input.type = "text";
      this.input.maxLength = 8192;
      this.input.placeholder = __("ContentBoundary.ReadMore");
      this.input.setAttribute("aria-label", __("ContentBoundary.ReadMoreText"));
      this.input.addEventListener("focus", this.focus);
      this.input.addEventListener("blur", this.blur);
      this.input.addEventListener("input", this.change);
      this.input.addEventListener("compositionstart", () => {
        this.composing = true;
        this.compositionValid = this.canEdit();
      });
      this.input.addEventListener("compositionend", () => {
        const valid = this.compositionValid;
        this.composing = false;
        this.compositionValid = false;
        if (valid) this.change();
        else this.paint();
      });
      this.input.addEventListener("keydown", this.keydown);
      this.label.append(this.input);
    } else this.label.textContent = __("ContentBoundary.PageBreak");
    this.dom.append(this.label);
    selectOnMouseDown(this.dom, view, getPos);
    view.dom.addEventListener("npe:layout", this.paint);
    this.paint();
  }

  private current() {
    const pos = this.getPos();
    if (this.destroyed || pos === undefined) return null;
    const node = this.view.state.doc.nodeAt(pos);
    return node?.type === this.node.type && node.attrs.id === this.node.attrs.id
      ? { node, pos }
      : null;
  }

  private canEdit() {
    const found = this.current();
    const selection = this.view.state.selection;
    return !!(
      found &&
      this.view.editable &&
      !bindingsOf(found.node).customText &&
      selection instanceof NodeSelection &&
      selection.from === found.pos
    );
  }

  private readonly focus = () => {
    const found = this.current();
    if (!found || !this.view.editable) return;
    this.view.dispatch(
      closeHistory(this.view.state.tr).setSelection(
        NodeSelection.create(this.view.state.doc, found.pos),
      ),
    );
    this.paint();
  };

  private readonly blur = () => {
    this.composing = false;
    this.compositionValid = false;
    if (!this.destroyed) {
      this.view.dispatch(closeHistory(this.view.state.tr));
      this.paint();
    }
  };

  private readonly change = () => {
    if (this.composing || !this.input) return;
    if (!this.canEdit()) {
      this.paint();
      return;
    }
    const found = this.current()!;
    const customText = this.input.value.replace(/[\r\n\u2028\u2029]/g, "").slice(0, 8192);
    if (customText !== found.node.attrs.customText)
      this.view.dispatch(
        setBlockMarkup(this.view.state.tr, found.pos, { ...found.node.attrs, customText }),
      );
    this.paint();
  };

  private readonly keydown = (event: KeyboardEvent) => {
    if (event.key !== "Enter" || event.isComposing || this.composing || event.keyCode === 229)
      return;
    event.preventDefault();
    if (!this.canEdit()) return;
    this.change();
    const found = this.current();
    const type = this.view.state.schema.nodes[nodeName("core/paragraph")];
    if (!found || !type) return;
    const at = found.pos + found.node.nodeSize;
    if (!canInsert(insertionPoint(this.view.state, at), type)) return;
    const paragraph = type.createAndFill({ id: newId() });
    if (!paragraph) return;
    const tr = closeHistory(this.view.state.tr).insert(at, paragraph);
    tr.setSelection(TextSelection.create(tr.doc, at + 1));
    this.view.dispatch(tr.scrollIntoView());
    this.view.dispatch(closeHistory(this.view.state.tr));
    this.view.focus();
  };

  private readonly paint = () => {
    if (!this.input) return;
    this.input.readOnly = !this.view.editable || !!bindingsOf(this.node).customText;
    if (!this.composing) {
      const value = String(this.node.attrs.customText ?? "");
      if (this.input.value !== value) this.input.value = value;
    }
    this.input.style.width = `${Math.max(
      1,
      (this.input.value || this.input.placeholder).length,
    )}ch`;
    this.dom.dataset.block = this.definition.name;
  };

  update(node: Node): boolean {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    if (this.composing && node.attrs !== this.node.attrs) this.compositionValid = false;
    this.node = node;
    this.paint();
    return true;
  }
  selectNode() {
    this.dom.classList.add("ProseMirror-selectednode");
    this.dom.draggable = false;
    this.paint();
  }
  deselectNode() {
    this.dom.classList.remove("ProseMirror-selectednode");
    this.compositionValid = false;
  }
  stopEvent(event: Event): boolean {
    return event.target === this.input;
  }
  ignoreMutation(mutation: ViewMutationRecord): boolean {
    return mutation.type !== "selection";
  }
  destroy() {
    this.destroyed = true;
    this.view.dom.removeEventListener("npe:layout", this.paint);
  }
}

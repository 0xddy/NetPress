import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import type { BlockDefinition } from "../../schema/definitions";
import { spacerStyle } from "../../schema/layout";
import { wrapperAttrs } from "../../schema/supports";
import { bindingsOf } from "../../bindings/service";
import { selectOnMouseDown } from "./chrome";
import { setBlockAttrs } from "../blocks";
import "./spacer.css";

/** 拖动只预览 DOM，释放时提交一次事务，整个手势只占一个撤销步骤。 */
export class SpacerView implements NodeView {
  readonly dom = document.createElement("div");
  private readonly handle = document.createElement("div");
  private classes: string[] = [];
  private drag: {
    id: number;
    start: number;
    size: number;
    next: number;
    horizontal: boolean;
    flex: boolean;
  } | null = null;
  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
  ) {
    this.dom.className = "np-block-spacer npe-spacer";
    this.dom.contentEditable = "false";
    this.dom.dataset.block = "core/spacer";
    this.handle.className = "npe-spacer__handle";
    this.handle.setAttribute("role", "separator");
    this.dom.append(this.handle);
    selectOnMouseDown(this.dom, view, getPos);
    this.handle.addEventListener("pointerdown", this.start);
    this.handle.addEventListener("pointermove", this.move);
    this.handle.addEventListener("pointerup", this.finish);
    this.handle.addEventListener("pointercancel", this.cancel);
    this.handle.addEventListener("lostpointercapture", this.cancel);
    this.handle.addEventListener("keydown", (event) => {
      if (
        !["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight"].includes(event.key) ||
        !this.canEdit()
      )
        return;
      event.preventDefault();
      const { flex, horizontal } = this.context();
      const size = horizontal
        ? this.dom.getBoundingClientRect().width
        : this.dom.getBoundingClientRect().height;
      const next = Math.max(
        0,
        Math.round(size) +
          (["ArrowUp", "ArrowRight"].includes(event.key) ? 1 : -1) * (event.shiftKey ? 10 : 1),
      );
      this.commit(next, horizontal, flex);
    });
    this.view.dom.addEventListener("npe:layout", this.refresh);
    this.paint();
  }
  private context() {
    const pos = this.getPos();
    const parent = pos === undefined ? null : this.view.state.doc.resolve(pos).parent;
    const flex = parent?.attrs.layout?.type === "flex";
    return { flex, horizontal: flex && parent?.attrs.layout?.orientation !== "vertical" };
  }
  private canEdit() {
    if (!this.view.editable) return false;
    const selection = this.view.state.selection;
    const pos = this.getPos();
    const { flex, horizontal } = this.context();
    const bindings = bindingsOf(this.node);
    return (
      pos !== undefined &&
      selection instanceof NodeSelection &&
      selection.from === pos &&
      !bindings[flex ? "flexItem" : "height"] &&
      !bindings[horizontal ? "width" : "height"]
    );
  }
  private readonly start = (event: PointerEvent) => {
    if (event.button !== 0 || event.isPrimary === false || !this.canEdit()) return;
    event.preventDefault();
    event.stopPropagation();
    const { horizontal, flex } = this.context();
    const rect = this.dom.getBoundingClientRect();
    const size = horizontal ? rect.width : rect.height;
    this.drag = {
      id: event.pointerId,
      start: horizontal ? event.clientX : event.clientY,
      size,
      next: size,
      horizontal,
      flex,
    };
    this.handle.setPointerCapture(event.pointerId);
  };
  private readonly move = (event: PointerEvent) => {
    const drag = this.drag;
    if (!drag || drag.id !== event.pointerId) return;
    if (!this.canEdit()) {
      this.cancel();
      return;
    }
    const current = this.context();
    if (current.flex !== drag.flex || current.horizontal !== drag.horizontal) {
      this.cancel();
      return;
    }
    event.preventDefault();
    drag.next = Math.max(
      0,
      Math.round(drag.size + (drag.horizontal ? event.clientX : event.clientY) - drag.start),
    );
    if (drag.flex) {
      this.dom.style.flexBasis = `${drag.next}px`;
      this.dom.style.flexGrow = "0";
    } else this.dom.style.height = `${drag.next}px`;
  };
  private readonly finish = (event: PointerEvent) => {
    const drag = this.drag;
    if (!drag || drag.id !== event.pointerId) return;
    this.drag = null;
    if (drag.next !== drag.size && this.canEdit())
      this.commit(drag.next, drag.horizontal, drag.flex);
    this.paint();
    if (this.handle.hasPointerCapture(event.pointerId))
      this.handle.releasePointerCapture(event.pointerId);
  };
  private readonly cancel = () => {
    this.drag = null;
    this.paint();
  };
  private commit(size: number, horizontal: boolean, flex: boolean) {
    const value = `${size}px`;
    const patch = flex
      ? {
          [horizontal ? "width" : "height"]: value,
          flexItem: {
            ...this.node.attrs.flexItem,
            selfStretch:
              this.node.attrs.flexItem?.selfStretch === "fixedNoShrink" ? "fixedNoShrink" : "fixed",
            flexSize: value,
          },
        }
      : { height: value };
    setBlockAttrs(patch)(this.view.state, (tr) => {
      this.view.dispatch(closeHistory(tr));
      this.view.dispatch(closeHistory(this.view.state.tr));
    });
  }
  private readonly refresh = () => {
    if (!this.canEdit()) this.drag = null;
    this.paint();
  };
  private paint() {
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    this.dom.classList.remove(...this.classes);
    this.classes = attrs.class?.split(/\s+/).filter(Boolean) ?? [];
    this.dom.classList.add(...this.classes);
    this.dom.style.cssText = [attrs.style, spacerStyle(this.node.attrs)].filter(Boolean).join(";");
    if (attrs.id) this.dom.id = attrs.id;
    else this.dom.removeAttribute("id");
    const { flex, horizontal } = this.context();
    this.dom.dataset.spacerDirection = horizontal ? "horizontal" : flex ? "vertical" : "flow";
    if (horizontal) this.dom.style.height = "24px";
    if (this.drag) {
      if (this.drag.flex) {
        this.dom.style.flexBasis = `${this.drag.next}px`;
        this.dom.style.flexGrow = "0";
      } else this.dom.style.height = `${this.drag.next}px`;
    }
    const editable = this.canEdit();
    this.handle.hidden = !editable;
    this.handle.tabIndex = editable ? 0 : -1;
    this.handle.setAttribute(
      "aria-label",
      horizontal ? __("Spacer.ResizeWidth") : __("Spacer.ResizeHeight"),
    );
    this.handle.setAttribute("aria-orientation", horizontal ? "vertical" : "horizontal");
    this.handle.setAttribute(
      "aria-valuenow",
      String(parseFloat(this.node.attrs.flexItem?.flexSize ?? this.node.attrs.height) || 0),
    );
    this.handle.setAttribute("aria-valuemin", "0");
  }
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node;
    this.paint();
    return true;
  }
  selectNode() {
    this.dom.classList.add("ProseMirror-selectednode");
    this.paint();
  }
  deselectNode() {
    this.dom.classList.remove("ProseMirror-selectednode");
    this.cancel();
  }
  stopEvent(event: Event) {
    return event.target === this.handle && this.canEdit();
  }
  ignoreMutation(m: ViewMutationRecord) {
    return m.type !== "selection";
  }
  destroy() {
    this.drag = null;
    this.view.dom.removeEventListener("npe:layout", this.refresh);
  }
}

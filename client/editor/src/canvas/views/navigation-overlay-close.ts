/** 关闭浮层按钮的文字交给 ProseMirror；切到图标模式仅隐藏文字，不删除作者内容。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { el } from "./chrome";
import "./navigation-overlay-close.css";

export class NavigationOverlayCloseView implements NodeView {
  readonly dom = el("button", "np-navigation__custom-close npe-navigation-overlay-close");
  readonly contentDOM = el("span", "np-navigation__custom-close-text");
  private readonly icon: SVGSVGElement;
  private classes: string[] = [];

  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
  ) {
    this.dom.type = "button";
    this.dom.dataset.block = definition.name;
    this.contentDOM.setAttribute("role", "textbox");
    this.contentDOM.setAttribute("aria-multiline", "true");
    this.contentDOM.dataset.placeholder = __("Common.Close");
    this.contentDOM.setAttribute("aria-label", __("Elements.Text"));
    this.icon = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    this.icon.setAttribute("viewBox", "0 0 24 24");
    this.icon.setAttribute("width", "24");
    this.icon.setAttribute("height", "24");
    this.icon.setAttribute("aria-hidden", "true");
    this.icon.setAttribute("focusable", "false");
    this.icon.setAttribute("contenteditable", "false");
    const path = document.createElementNS("http://www.w3.org/2000/svg", "path");
    path.setAttribute("d", "m5 5 14 14m0-14L5 19");
    path.setAttribute("fill", "none");
    path.setAttribute("stroke", "currentColor");
    path.setAttribute("stroke-width", "1.5");
    this.icon.append(path);
    this.dom.append(this.icon, this.contentDOM);
    this.dom.addEventListener("mousedown", (event) => {
      if (this.contentDOM.contains(event.target as globalThis.Node)) return;
      const pos = this.getPos();
      if (pos === undefined) return;
      event.preventDefault();
      this.view.dispatch(
        this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos)),
      );
      this.view.focus();
    });
    this.paint();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.paint();
    return true;
  }

  ignoreMutation(record: ViewMutationRecord): boolean {
    return (
      record.type !== "selection" &&
      (record.target === this.dom ||
        (record.type === "attributes" && record.target === this.contentDOM) ||
        !this.contentDOM.contains(record.target))
    );
  }

  private paint(): void {
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    this.dom.classList.remove(...this.classes);
    this.classes = attrs.class?.split(/\s+/).filter(Boolean) ?? [];
    this.dom.classList.add(...this.classes);
    if (attrs.id) this.dom.id = attrs.id;
    else this.dom.removeAttribute("id");
    if (attrs.style) this.dom.setAttribute("style", attrs.style);
    else this.dom.removeAttribute("style");
    const mode = this.node.attrs.displayMode;
    this.icon.style.display = mode === "text" ? "none" : "";
    this.contentDOM.hidden = mode !== "text" && mode !== "both";
    this.contentDOM.dataset.empty = String(this.node.content.size === 0);
    if (this.contentDOM.hidden)
      this.dom.setAttribute("aria-label", this.node.textContent || __("Common.Close"));
    else this.dom.removeAttribute("aria-label");
  }
}

/** 导航树保留每个子项的节点视图与富文本编辑边界。 */
import { __, previewKey } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { nodeName } from "../../schema/schema";
import { addNavigationLink, isSharedNavigation } from "../navigation-menu";
import { blockOf, type Codec } from "../../serialize/json";
import type { ViewContext } from "./types";
import { button, el } from "./chrome";
import "./navigation-menu.css";

export class NavigationMenuView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement;
  private readonly appendButton: HTMLButtonElement | null;
  private classes: string[] = [];

  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
  ) {
    const menu = definition.name === "core/navigation";
    const link = definition.name === "core/navigation-link";
    this.dom = el(
      menu ? "nav" : "div",
      menu ? "npe-navigation" : link ? "npe-navigation-link" : "npe-navigation-submenu",
    );
    this.dom.dataset.block = definition.name;
    this.contentDOM = el(
      link ? "span" : "div",
      link ? "npe-navigation-label" : "npe-navigation-items",
    );
    this.dom.append(this.contentDOM);
    if (link) this.contentDOM.dataset.placeholder = __("Navigation.LinkPlaceholder");
    this.appendButton = link
      ? null
      : button({
          label: __("Navigation.AddLink"),
          icon: "plus",
          onClick: () => {
            const pos = this.getPos();
            if (pos === undefined) return;
            this.view.dispatch(
              this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos)),
            );
            addNavigationLink()(this.view.state, this.view.dispatch);
            this.view.focus();
          },
        });
    if (this.appendButton) {
      this.appendButton.contentEditable = "false";
      this.appendButton.classList.add("npe-navigation-appender");
      this.dom.append(this.appendButton);
    }
    this.paint();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type || isSharedNavigation(node)) return false;
    this.node = node;
    this.paint();
    return true;
  }

  private paint(): void {
    this.dom.classList.remove(...this.classes);
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    this.classes = attrs.class?.split(/\s+/).filter(Boolean) ?? [];
    this.dom.classList.add(...this.classes);
    if (attrs.id) this.dom.id = attrs.id;
    else this.dom.removeAttribute("id");
    this.dom.dataset.empty = String(
      this.node.type.name === nodeName("core/navigation-submenu")
        ? this.node.childCount === 1
        : this.node.content.size === 0,
    );
    this.contentDOM.dataset.empty = String(this.node.content.size === 0);
    if (this.dom.tagName === "NAV")
      this.dom.setAttribute(
        "aria-label",
        this.node.attrs.ariaLabel || __("CommandPalette.Navigation"),
      );
    if (this.appendButton)
      this.appendButton.disabled =
        !this.view.editable || !addNavigationLink(this.node.attrs.id ?? undefined)(this.view.state);
  }

  stopEvent(event: Event): boolean {
    return !!this.appendButton?.contains(event.target as globalThis.Node);
  }

  ignoreMutation(record: ViewMutationRecord): boolean {
    return (
      record.type !== "selection" &&
      (record.target === this.dom ||
        (record.type === "attributes" && record.target === this.contentDOM) ||
        !this.contentDOM.contains(record.target))
    );
  }
}

/** 共享导航只展示服务器渲染结果，隐藏本地 children，保留原文以供往返。 */
export class SharedNavigationView implements NodeView {
  readonly dom = el("nav", "npe-navigation npe-navigation-shared");
  private readonly body = el("div", "npe-navigation-preview");
  private readonly styles = el("style");
  private key = "";
  private controller: AbortController | null = null;
  private readonly unsubscribe: (() => void) | undefined;

  constructor(
    private node: Node,
    private readonly context: ViewContext,
    private readonly codec: Codec,
  ) {
    this.dom.dataset.block = "core/navigation";
    this.dom.contentEditable = "false";
    this.dom.append(this.body);
    this.unsubscribe = context.plugins?.preview.subscribe?.(() => {
      this.key = "";
      this.refresh();
    });
    this.refresh();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type || !isSharedNavigation(node)) return false;
    this.node = node;
    this.refresh();
    return true;
  }

  private refresh(): void {
    const block = blockOf(this.codec, this.node);
    const key = previewKey(block);
    if (key === this.key) return;
    this.key = key;
    this.controller?.abort();
    const controller = new AbortController();
    this.controller = controller;
    this.body.textContent = __("CommandPalette.Navigation");
    const client = this.context.plugins?.preview;
    if (!client) return;
    this.dom.setAttribute("aria-busy", "true");
    void client.render(block, controller.signal).then(
      (result) => {
        if (controller.signal.aborted) return;
        this.dom.removeAttribute("aria-busy");
        this.body.innerHTML = result.html;
        this.styles.textContent = result.styles?.join("\n") ?? "";
        if (result.styles?.length) this.dom.prepend(this.styles);
        else this.styles.remove();
      },
      () => {
        if (controller.signal.aborted) return;
        this.dom.removeAttribute("aria-busy");
        this.body.textContent = __("Preview.PreviewFailed");
      },
    );
  }

  ignoreMutation(): boolean {
    return true;
  }
  stopEvent(event: Event): boolean {
    if (event.type === "click") event.preventDefault();
    return false;
  }
  destroy(): void {
    this.controller?.abort();
    this.unsubscribe?.();
  }
}

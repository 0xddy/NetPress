/** 导航树保留每个子项的节点视图与富文本编辑边界。 */
import { h, render } from "preact";
import { NavigationOverlayPreview } from "../../inspector/NavigationOverlayPreview";
import { layoutStyle } from "../../schema/layout";
import { __, previewKey } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { flexLayoutClasses, nodeName } from "../../schema/schema";
import { addNavigationLink, isSharedNavigation } from "../navigation-menu";
import { findById } from "../../serialize/ids";
import { blockOf, type Codec } from "../../serialize/json";
import type { ViewContext } from "./types";
import { button, el } from "./chrome";
import { RegionNavigation } from "./region-navigation";
import "./navigation-menu.css";

export class NavigationMenuView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement;
  private readonly appendButton: HTMLButtonElement | null;
  private readonly region: RegionNavigation | undefined;
  private classes: string[] = [];
  private preview: NavigationPreview | null = null;
  private readonly trigger = el("div");
  private selected = false;

  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
    private readonly context: ViewContext,
    private readonly codec: Codec,
  ) {
    const menu = definition.name === "core/navigation";
    const link = definition.name === "core/navigation-link";
    this.dom = el(
      menu ? "nav" : "div",
      menu ? "npe-navigation np-navigation" : link ? "npe-navigation-link" : "npe-navigation-submenu",
    );
    this.dom.dataset.block = definition.name;
    this.contentDOM = el(
      link ? "span" : "div",
      link ? "npe-navigation-label" : "npe-navigation-items",
    );
    if (menu && context.plugins?.host.contentType !== "navigation-overlay") {
      this.trigger.contentEditable = "false";
      this.dom.append(this.trigger);
    }
    if (menu && context.regionNavigation)
      this.region = new RegionNavigation(this.dom, this.view, this.getPos);
    const itemsHost = this.region?.panel ?? this.dom;
    itemsHost.append(this.contentDOM);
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
      itemsHost.append(this.appendButton);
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
    const layout = this.definition.name === "core/navigation" ? layoutStyle(this.definition, this.node.attrs) : null;
    this.classes = (attrs.class?.split(/\s+/).filter(Boolean) ?? [])
      .filter((name) => !layout || (name !== layout.className && name !== `is-layout-${layout.mode}`));
    this.dom.classList.add(...this.classes);
    if (attrs.id) this.dom.id = attrs.id;
    else this.dom.removeAttribute("id");
    this.dom.dataset.empty = String(
      this.node.type.name === nodeName("core/navigation-submenu")
        ? this.node.childCount === 1
        : this.node.content.size === 0,
    );
    if (this.definition.name === "core/navigation") {
      this.contentDOM.className = ["npe-navigation-items", "np-navigation__list", ...flexLayoutClasses(this.node.attrs.layout),
        ...(layout ? [`is-layout-${layout.mode}`, layout.className] : [])].join(" ");
      this.paintTrigger();
      this.region?.update(this.node);
      this.dom.dataset.submenuIcon = String(this.node.attrs.showSubmenuIcon !== false);
    }
    this.contentDOM.dataset.empty = String(this.node.content.size === 0);
    if (this.dom.tagName === "NAV")
      this.dom.setAttribute(
        "aria-label",
        this.node.attrs.ariaLabel || __("CommandPalette.Navigation"),
      );
    const fallback =
      this.dom.tagName === "NAV" && this.node.attrs.ref == null && this.node.content.size === 0 && !!this.context.plugins?.preview;
    if (fallback) {
      if (!this.preview) {
        this.preview = new NavigationPreview(this.node, this.context, this.codec);
        this.contentDOM.before(this.preview.dom);
      } else this.preview.update(this.node);
    } else if (this.preview) {
      this.preview.destroy();
      this.preview.dom.remove();
      this.preview = null;
    }
    this.contentDOM.hidden = fallback;
    this.contentDOM.style.display = fallback ? "none" : "";
    if (this.appendButton)
      this.appendButton.disabled =
        !this.view.editable || !addNavigationLink(this.node.attrs.id ?? undefined)(this.view.state);
  }

  private paintTrigger(): void {
    if (this.trigger.parentElement) render(h(NavigationOverlayPreview, { node: this.node, view: this.view, selected: this.selected }), this.trigger);
  }
  selectNode(): void { this.selected = true; this.dom.classList.add("ProseMirror-selectednode"); this.paintTrigger(); }
  deselectNode(): void { this.selected = false; this.dom.classList.remove("ProseMirror-selectednode"); this.paintTrigger(); }

  stopEvent(event: Event): boolean {
    if (this.trigger.contains(event.target as globalThis.Node) || this.region?.stopEvent(event)) return true;
    if (this.preview?.dom.contains(event.target as globalThis.Node)) this.preview.stopEvent(event);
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
  destroy(): void {
    render(null, this.trigger);
    this.region?.destroy();
    this.preview?.destroy();
  }
}

/** 服务端导航预览供共享菜单与空内联菜单复用，不写入作者文档。 */
class NavigationPreview {
  readonly dom = el("div", "npe-navigation-preview");
  private readonly body = el("div");
  private readonly styles = el("style");
  private key = "";
  private controller: AbortController | null = null;
  private readonly unsubscribe: (() => void) | undefined;

  constructor(
    private node: Node,
    private readonly context: ViewContext,
    private readonly codec: Codec,
  ) {
    this.dom.contentEditable = "false";
    // ProseMirror 不会把所有 click 交给 stopEvent，直接阻止预览链接的默认跳转。
    this.dom.addEventListener("click", (event) => event.preventDefault());
    this.dom.addEventListener("auxclick", (event) => event.preventDefault());
    this.dom.append(this.body);
    this.unsubscribe = context.plugins?.preview.subscribe?.(() => {
      this.key = "";
      this.refresh();
    });
    this.refresh();
  }

  update(node: Node): void {
    this.node = node;
    this.refresh();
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
        if (isSharedNavigation(this.node) && !result.html.trim()) this.body.textContent = __("Navigation.MenuMissing");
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

  stopEvent(event: Event): boolean {
    if (event.type === "click") event.preventDefault();
    return false;
  }
  destroy(): void {
    this.controller?.abort();
    this.unsubscribe?.();
  }
}

/** 共享导航只展示服务器渲染结果，隐藏本地 children，保留原文以供往返。 */
export class SharedNavigationView implements NodeView {
  readonly dom = el("nav", "npe-navigation npe-navigation-shared");
  private readonly preview: NavigationPreview;
  private readonly region: RegionNavigation | undefined;
  private readonly trigger = el("div");
  private selected = false;

  constructor(
    private node: Node,
    context: ViewContext,
    codec: Codec,
    private readonly view?: EditorView,
  ) {
    this.dom.dataset.block = "core/navigation";
    this.dom.contentEditable = "false";
    this.preview = new NavigationPreview(node, context, codec);
    if (context.plugins?.host.contentType !== "navigation-overlay") this.dom.append(this.trigger);
    if (view && context.regionNavigation) {
      this.region = new RegionNavigation(this.dom, view, () =>
        findById(view.state.doc, String(this.node.attrs.id))?.pos,
      );
      this.region.update(node);
    }
    (this.region?.panel ?? this.dom).append(this.preview.dom);
    this.paintTrigger();
  }

  private paintTrigger(): void {
    if (this.view && this.trigger.parentElement) render(h(NavigationOverlayPreview, { node: this.node, view: this.view, selected: this.selected }), this.trigger);
  }
  selectNode(): void { this.selected = true; this.dom.classList.add("ProseMirror-selectednode"); this.paintTrigger(); }
  deselectNode(): void { this.selected = false; this.dom.classList.remove("ProseMirror-selectednode"); this.paintTrigger(); }

  update(node: Node): boolean {
    if (node.type !== this.node.type || !isSharedNavigation(node)) return false;
    this.node = node;
    this.preview.update(node);
    this.region?.update(node);
    this.paintTrigger();
    return true;
  }

  ignoreMutation(): boolean {
    return true;
  }

  stopEvent(event: Event): boolean {
    return this.trigger.contains(event.target as globalThis.Node) || !!this.region?.stopEvent(event) || this.preview.stopEvent(event);
  }

  destroy(): void {
    render(null, this.trigger);
    this.region?.destroy();
    this.preview.destroy();
  }
}

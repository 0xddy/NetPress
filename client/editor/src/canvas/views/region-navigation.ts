/** 区域预览的折叠外壳。链接和追加器仍由同一个 ProseMirror 视图管理。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { h, render } from "preact";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { newId } from "../../serialize/ids";
import { el } from "./chrome";

const MOBILE_BREAKPOINT = 600;

export class RegionNavigation {
  readonly panel = el("div", "npe-region-navigation-panel");
  private readonly openButton = el("button", "npe-region-navigation-button");
  private readonly closeButton = el("button", "npe-region-navigation-button npe-region-navigation-close");
  private readonly observer: ResizeObserver | undefined;
  private measureRequest: number | null = null;
  private frame: HTMLElement | null = null;
  private mode = "mobile";
  private narrow = false;
  private collapsed = false;
  private open = false;

  constructor(
    private readonly nav: HTMLElement,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
  ) {
    this.panel.id = `npe-region-navigation-${newId()}`;
    this.panel.setAttribute("aria-label", __("Navigation.Menu"));
    this.openButton.type = this.closeButton.type = "button";
    this.openButton.contentEditable = this.closeButton.contentEditable = "false";
    this.openButton.setAttribute("aria-label", __("NpText.OpenMenu"));
    this.openButton.setAttribute("aria-controls", this.panel.id);
    this.openButton.setAttribute("aria-haspopup", "dialog");
    this.closeButton.setAttribute("aria-label", __("Navigation.CloseMenu"));
    this.openButton.addEventListener("mousedown", this.keepSelection);
    this.closeButton.addEventListener("mousedown", this.keepSelection);
    this.openButton.addEventListener("click", this.show);
    this.closeButton.addEventListener("click", this.close);
    this.panel.append(this.closeButton);
    this.nav.append(this.openButton, this.panel);
    this.paint();

    // 初始 EditorView 在应用外构建。等画布插入舞台后，切换为观察实际的区域框。
    this.observer = typeof ResizeObserver === "undefined" ? undefined : new ResizeObserver(this.scheduleMeasure);
    this.observer?.observe(this.view.dom);
    this.measure();
  }

  update(node: Node): void {
    this.mode = node.attrs.overlayMenu;
    const hasIcon = node.attrs.hasIcon !== false;
    render(hasIcon ? h("svg", {
      width: 24, height: 24, viewBox: "0 0 24 24", fill: "currentColor",
      "aria-hidden": "true", focusable: "false",
    }, node.attrs.icon === "menu"
      ? h("path", { d: "M5 5v1.5h14V5H5zm0 7.8h14v-1.5H5v1.5zM5 19h14v-1.5H5V19z" })
      : h("path", { d: "M4 7.5h16V9H4zM4 15h16v1.5H4z" })) : __("Navigation.Menu"), this.openButton);
    render(hasIcon ? h(WpIcon, { name: "close" }) : __("Common.Close"), this.closeButton);
    this.sync();
  }

  stopEvent(event: Event): boolean {
    const target = event.target as globalThis.Node;
    return this.openButton.contains(target) || this.closeButton.contains(target);
  }

  destroy(): void {
    this.observer?.disconnect();
    if (this.measureRequest !== null) cancelAnimationFrame(this.measureRequest);
    this.view.dom.removeEventListener("keydown", this.keydown, true);
    this.openButton.removeEventListener("mousedown", this.keepSelection);
    this.closeButton.removeEventListener("mousedown", this.keepSelection);
    this.openButton.removeEventListener("click", this.show);
    this.closeButton.removeEventListener("click", this.close);
    render(null, this.openButton);
    render(null, this.closeButton);
  }

  private scheduleMeasure = (): void => {
    if (this.measureRequest !== null) return;
    // 折叠会改变区域框高度，将布局写入留到下一帧。
    this.measureRequest = requestAnimationFrame(() => {
      this.measureRequest = null;
      this.measure();
    });
  };

  private measure = (): void => {
    const frame = this.view.dom.closest<HTMLElement>(".npe-app__frame");
    if (!frame) return;
    if (this.frame !== frame) {
      this.observer?.disconnect();
      this.observer?.observe(frame);
      this.frame = frame;
    }
    const width = frame.getBoundingClientRect().width;
    if (width === 0) return;
    this.narrow = width < MOBILE_BREAKPOINT;
    this.sync();
  };

  private sync(): void {
    const collapsed = this.mode === "always" || (this.mode !== "never" && this.narrow);
    if (collapsed !== this.collapsed) {
      const active = this.nav.ownerDocument.activeElement;
      const focusInPanel = this.panel.contains(active) ||
        (active === this.view.dom && this.panel.contains(this.nav.ownerDocument.getSelection()?.anchorNode ?? null));
      const focusOnButton = active === this.openButton || active === this.closeButton;
      this.collapsed = collapsed;
      this.open = false;
      this.paint();
      if (collapsed && focusInPanel) this.openButton.focus({ preventScroll: true });
      if (!collapsed && focusOnButton) this.view.dom.focus({ preventScroll: true });
    }
    if (this.open) this.positionPanel();
  }

  private paint(): void {
    this.nav.dataset.regionNavigation = this.collapsed ? (this.open ? "open" : "closed") : "inline";
    this.openButton.hidden = !this.collapsed;
    this.openButton.setAttribute("aria-expanded", String(this.open));
    this.closeButton.hidden = !this.open;
    this.panel.hidden = this.collapsed && !this.open;
    if (this.open) {
      this.panel.setAttribute("role", "dialog");
      this.view.dom.addEventListener("keydown", this.keydown, true);
    } else {
      this.panel.removeAttribute("role");
      this.view.dom.removeEventListener("keydown", this.keydown, true);
    }
  }

  private positionPanel(): void {
    const frame = this.frame?.getBoundingClientRect();
    if (!frame || !frame.width) return;
    const nav = this.nav.getBoundingClientRect();
    this.panel.style.setProperty("--npe-region-menu-left", `${frame.left - nav.left}px`);
    this.panel.style.setProperty("--npe-region-menu-width", `${frame.width}px`);
  }

  private selectNode(): void {
    const pos = this.getPos();
    if (pos !== undefined)
      this.view.dispatch(this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos)));
  }

  private focusOpenButton(): void {
    this.selectNode();
    this.openButton.focus({ preventScroll: true });
  }

  // 与画布追加器一致，在激活前保留当前选区和焦点，避免按下时重排工具栏。
  private keepSelection = (event: MouseEvent): void => event.preventDefault();

  private show = (): void => {
    if (!this.collapsed || this.open) return;
    this.selectNode();
    this.open = true;
    this.positionPanel();
    this.paint();
    this.closeButton.focus({ preventScroll: true });
  };

  private close = (): void => {
    this.open = false;
    this.paint();
    this.focusOpenButton();
  };

  private keydown = (event: KeyboardEvent): void => {
    if (event.key !== "Escape" || event.isComposing) return;
    const target = event.target as globalThis.Node;
    // 富文本的键盘事件以画布根为目标，实际光标仍在菜单项内。
    if (!this.panel.contains(target) &&
        !(target === this.view.dom && this.panel.contains(this.nav.ownerDocument.getSelection()?.anchorNode ?? null))) return;
    event.preventDefault();
    event.stopPropagation();
    this.close();
  };
}

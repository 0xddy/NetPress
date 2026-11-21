/** 页面列表是不可编辑的动态层级，页面文字及地址始终由站点数据提供。 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { EditorView, NodeView } from "prosemirror-view";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { pageBranches, pageListData, pageListNavigation, type PageBranch } from "../../page-list";
import { selectOnMouseDown } from "./chrome";
import { regionSubmenuLabel, regionSubmenuToggle } from "./region-submenu";
import type { ViewContext } from "./types";
import "./page-list.css";

export class PageListView implements NodeView {
  readonly dom = document.createElement("div");
  private readonly data;
  private readonly unsubscribe: () => void;
  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
    private readonly context: ViewContext,
  ) {
    this.dom.contentEditable = "false";
    this.dom.dataset.block = "core/page-list";
    selectOnMouseDown(this.dom, view, getPos);
    this.dom.addEventListener("click", (event) => event.preventDefault());
    this.data = pageListData(view, context.plugins?.host.apiBase);
    this.unsubscribe = this.data.subscribe(() => this.paint());
    this.paint();
  }
  update(node: Node) {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.paint();
    return true;
  }
  private paint() {
    const { pages, status } = this.data.snapshot;
    const pos = this.getPos();
    const navigation = pos !== undefined && pageListNavigation(this.view.state.doc, pos) !== null;
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    this.dom.className = [
      "npe-page-list",
      "np-page-list",
      "wp-block-page-list",
      navigation ? "is-navigation" : "",
      attrs.class,
    ]
      .filter(Boolean)
      .join(" ");
    this.dom.style.cssText = attrs.style ?? "";
    if (attrs.id) this.dom.id = attrs.id;
    else this.dom.removeAttribute("id");
    this.dom.replaceChildren();
    const branches =
      status === "ready" ? pageBranches(pages, Number(this.node.attrs.parentPageID ?? 0)) : [];
    if (!branches.length) {
      const notice = document.createElement("div");
      notice.className = "npe-page-list__notice";
      notice.setAttribute("role", status === "error" ? "alert" : "status");
      const parent = pages.find((page) => page.id === this.node.attrs.parentPageID);
      if (status === "loading") notice.textContent = __("PageList.Loading");
      else if (status === "error") notice.textContent = __("PageList.Empty");
      else if (parent) notice.textContent = sprintf(__("PageList.NoChildren"), parent.title);
      else notice.textContent = pages.length ? __("SiteEditor.NoPages") : __("PageList.NoPublishedPages");
      this.dom.append(notice);
      return;
    }
    const list = (items: readonly PageBranch[]): HTMLUListElement => {
      const ul = document.createElement("ul");
      for (const { page, children } of items) {
        const li = document.createElement("li"),
          label = document.createElement("span");
        label.textContent = page.title.trim() ? page.title : __("PageList.NoTitle");
        li.append(label);
        if (children.length) {
          const childList = list(children);
          if (navigation) {
            const chevron = document.createElement("span");
            const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
            svg.setAttribute("width", "12");
            svg.setAttribute("height", "12");
            svg.setAttribute("viewBox", "0 0 12 12");
            svg.setAttribute("fill", "none");
            const path = document.createElementNS(svg.namespaceURI, "path");
            path.setAttribute("d", "M1.50002 4L6.00002 8L10.5 4");
            path.setAttribute("stroke", "currentColor");
            path.setAttribute("stroke-width", "1.5");
            svg.append(path);
            chevron.append(svg);
            chevron.setAttribute("aria-hidden", "true");
            chevron.className = "npe-page-list__submenu-indicator";
            li.append(chevron);
            if (this.context.regionNavigation) li.append(regionSubmenuToggle(regionSubmenuLabel(label.textContent), childList));
          }
          li.append(childList);
        }
        ul.append(li);
      }
      return ul;
    };
    this.dom.append(list(branches));
  }
  ignoreMutation() {
    return true;
  }
  stopEvent(event: Event) {
    return event.target instanceof Element && !!event.target.closest(".npe-region-submenu-toggle");
  }
  destroy() {
    this.unsubscribe();
  }
}

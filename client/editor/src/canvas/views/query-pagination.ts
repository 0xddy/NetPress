/** 查询分页的编辑示例与始终可编辑的无结果容器。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { NodeView, ViewMutationRecord } from "prosemirror-view";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { el } from "./chrome";
import "./query-pagination.css";

/** 保留 ProseMirror 的选中装饰，只更新区块自身的包装属性。 */
export class QueryView {
  private classes: string[] = [];

  constructor(
    readonly dom: HTMLElement,
    protected node: Node,
    private readonly definition: BlockDefinition,
  ) {
    dom.dataset.block = definition.name;
    this.paintWrapper();
  }

  protected paintWrapper(): void {
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    this.dom.classList.remove(...this.classes);
    this.classes = attrs.class?.split(/\s+/).filter(Boolean) ?? [];
    this.dom.classList.add(...this.classes);
    this.dom.style.cssText = attrs.style ?? "";
    if (attrs.id) this.dom.id = attrs.id;
    else this.dom.removeAttribute("id");
  }
}

/** 箭头与标签可见性留在父容器，子区块富文本无需重建。 */
export class QueryContainerView extends QueryView implements NodeView {
  readonly contentDOM: HTMLElement;

  constructor(node: Node, definition: BlockDefinition) {
    const pagination = definition.name === "core/query-pagination";
    super(
      el(pagination ? "nav" : "div", pagination ? "np-query-pagination" : "np-query-no-results"),
      node,
      definition,
    );
    this.contentDOM = this.dom;
    if (pagination) this.dom.setAttribute("aria-label", __("Querypagination.Pagination"));
    this.paint();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.paint();
    return true;
  }

  ignoreMutation(record: ViewMutationRecord): boolean {
    return record.type === "attributes" && record.target === this.dom;
  }

  private paint(): void {
    this.paintWrapper();
    if (this.dom.tagName !== "NAV") return;
    this.dom.dataset.paginationArrow = String(this.node.attrs.paginationArrow ?? "none");
    this.dom.dataset.showLabel = String(this.node.attrs.showLabel !== false);
  }
}

/** 上下页的 label 由 ProseMirror 直接编辑，装饰箭头不进入正文。 */
export class QueryPaginationLinkView extends QueryView implements NodeView {
  readonly contentDOM = el("span", "np-query-pagination__label");

  constructor(node: Node, definition: BlockDefinition) {
    const previous = definition.name === "core/query-pagination-previous";
    super(
      el("a", previous ? "np-query-pagination-previous" : "np-query-pagination-next"),
      node,
      definition,
    );
    this.contentDOM.contentEditable = "true";
    this.contentDOM.setAttribute("role", "textbox");
    this.contentDOM.setAttribute(
      "aria-label",
      previous ? __("Querypagination.PreviousPageLink") : __("Querypagination.NextPageLink"),
    );
    this.contentDOM.dataset.placeholder = previous
      ? __("Querypagination.PreviousPage")
      : __("Querypagination.NextPage");
    const arrow = el("span", "np-query-pagination__arrow");
    arrow.contentEditable = "false";
    arrow.setAttribute("aria-hidden", "true");
    arrow.append(el("span", "npe-query-arrow", previous ? "←" : "→"));
    arrow.append(el("span", "npe-query-chevron", previous ? "«" : "»"));
    this.dom.append(...(previous ? [arrow, this.contentDOM] : [this.contentDOM, arrow]));
    this.paint();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.paint();
    return true;
  }

  ignoreMutation(record: ViewMutationRecord): boolean {
    if (record.type === "attributes" && record.target === this.contentDOM) return true;
    return record.type !== "selection" && !this.contentDOM.contains(record.target);
  }

  private paint(): void {
    this.paintWrapper();
    this.contentDOM.classList.toggle("is-empty", this.node.content.size === 0);
  }
}

/** 普通查询的示例随链接数更新，评论页码使用固定示例。 */
export class QueryPaginationNumbersView extends QueryView implements NodeView {
  private readonly isCommentsPagination: boolean;

  constructor(node: Node, definition: BlockDefinition) {
    super(el("div", "np-query-pagination-numbers"), node, definition);
    this.isCommentsPagination = definition.name === "core/comments-pagination-numbers";
    this.dom.contentEditable = "false";
    this.paint();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.paint();
    return true;
  }

  ignoreMutation(record: ViewMutationRecord): boolean {
    return record.type !== "selection";
  }

  private paint(): void {
    this.paintWrapper();
    const value = this.node.attrs.midSize;
    const midSize = !this.isCommentsPagination && Number.isInteger(value)
      ? Math.max(0, Math.min(5, value as number))
      : 2;
    const current = midSize + 1;
    const pages: HTMLElement[] = [];
    for (let page = 1; page <= 2 * midSize + 1; page++) {
      const item = el(page === current ? "span" : "a", "page-numbers", String(page));
      if (page === current) {
        item.classList.add("current");
        item.setAttribute("aria-current", "page");
      }
      pages.push(item);
    }
    pages.push(el("span", "page-numbers dots", "..."));
    pages.push(el("a", "page-numbers", String(this.isCommentsPagination ? 8 : 2 * midSize + 3)));
    this.dom.replaceChildren(...pages);
  }
}

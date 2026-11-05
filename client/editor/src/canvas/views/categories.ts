/** 术语列表的稳定动态画布；标签富文本的历史只写入父文档。 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView } from "prosemirror-view";
import { bindingsOf } from "../../bindings/service";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { serializeInline } from "../../serialize/inline";
import { termsListData, type TermItem } from "../../terms-list";
import { QuoteInlineEditor } from "../quote-inline";
import { selectOnMouseDown } from "./chrome";
import type { ViewContext } from "./types";
import "./categories.css";

export class CategoriesView implements NodeView {
  readonly dom = document.createElement("div");
  private readonly label = document.createElement("div");
  private readonly body = document.createElement("div");
  private readonly inline: QuoteInlineEditor;
  private readonly data;
  private readonly unsubscribe: () => void;
  private rendered = "";
  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
    private readonly context: ViewContext,
  ) {
    this.dom.contentEditable = "false";
    this.dom.dataset.block = "core/categories";
    this.label.className = "wp-block-categories__label";
    this.label.dataset.richtextEditable = "";
    this.label.setAttribute("aria-label", __("TermsList.LabelText"));
    this.dom.append(this.label, this.body);
    selectOnMouseDown(this.body, view, getPos);
    this.inline = new QuoteInlineEditor(
      this.label,
      view,
      node,
      () => {
        const pos = getPos();
        if (
          pos === undefined ||
          !view.editable ||
          bindingsOf(this.node).label ||
          view.state.doc.nodeAt(pos)?.attrs.id !== this.node.attrs.id
        )
          return;
        view.dispatch(
          view.state.tr
            .setSelection(NodeSelection.create(view.state.doc, pos))
            .setMeta("addToHistory", false),
        );
      },
      () => this.write(),
      undefined,
      { attribute: "label", label: __("TermsList.LabelText"), withoutInteractiveFormatting: true },
    );
    this.data = termsListData(view, context.plugins?.host.apiBase);
    this.unsubscribe = this.data.subscribe(() => this.paint());
    view.dom.addEventListener("npe:layout", this.repaint);
    this.paint();
  }
  private readonly repaint = () => this.paint();
  private write() {
    const pos = this.getPos(),
      live = pos === undefined ? null : this.view.state.doc.nodeAt(pos);
    if (
      pos === undefined ||
      !live ||
      live.type !== this.node.type ||
      live.attrs.id !== this.node.attrs.id
    )
      return;
    if (!this.view.editable || bindingsOf(live).label) {
      this.inline.update(live);
      return;
    }
    const label = serializeInline(
      this.inline.view.state.schema,
      this.inline.view.state.doc.content,
    );
    if (label === live.attrs.label) return;
    const tr = this.view.state.tr.setNodeMarkup(pos, undefined, { ...live.attrs, label });
    this.view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, pos)));
  }
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node;
    this.paint();
    return true;
  }
  private paint() {
    const attrs = this.node.attrs,
      taxonomy = String(attrs.taxonomy || "category"),
      data = this.data.get(taxonomy),
      taxonomies = this.data.taxonomies;
    const tax = taxonomies.items.find((item) => item.name === taxonomy);
    const wrapper = wrapperAttrs(this.definition, attrs);
    this.dom.className = [
      "npe-categories",
      "wp-block-categories",
      `wp-block-categories-taxonomy-${taxonomy}`,
      attrs.displayAsDropdown ? "wp-block-categories-dropdown" : "wp-block-categories-list",
      wrapper.class,
    ]
      .filter(Boolean)
      .join(" ");
    this.dom.style.cssText = wrapper.style ?? "";
    if (wrapper.id) this.dom.id = wrapper.id;
    else this.dom.removeAttribute("id");
    const hierarchical = tax?.hierarchical === true;
    const included = new Set(
      data.items.filter((item) => attrs.showEmpty || item.count > 0).map((item) => item.id),
    );
    // 非空子术语保留祖先，避免直属计数为零时层级视图吞掉子项。
    if (hierarchical && !attrs.showEmpty) {
      const byId = new Map(data.items.map((item) => [item.id, item]));
      for (const id of [...included]) {
        let parent = byId.get(id)?.parentId;
        const visited = new Set<number>([id]);
        while (parent && !visited.has(parent)) {
          visited.add(parent);
          included.add(parent);
          parent = byId.get(parent)?.parentId;
        }
      }
    }
    const items = data.items.filter(
      (item) =>
        included.has(item.id) && (!hierarchical || !attrs.showOnlyTopLevel || !item.parentId),
    );
    const status =
      taxonomies.status === "error" || data.status === "error"
        ? "error"
        : taxonomies.status === "loading" || data.status === "loading"
          ? "loading"
          : "ready";
    this.label.hidden = !(
      status === "ready" &&
      items.length &&
      attrs.displayAsDropdown &&
      attrs.showLabel
    );
    this.label.dataset.placeholder = tax?.label ?? "";
    this.inline.update(this.node);
    this.label.setAttribute(
      "aria-readonly",
      String(!this.view.editable || !!bindingsOf(this.node).label),
    );
    const signature = JSON.stringify([
      items,
      status,
      taxonomy,
      tax?.label,
      tax?.itemLabel,
      hierarchical,
      attrs.displayAsDropdown,
      attrs.showHierarchy,
      attrs.showOnlyTopLevel,
      attrs.showPostCounts,
    ]);
    if (signature === this.rendered) return;
    this.rendered = signature;
    this.body.replaceChildren();
    if (status !== "ready" || !items.length) {
      const notice = document.createElement("p");
      notice.setAttribute("role", status === "error" ? "alert" : "status");
      notice.textContent =
        status === "loading"
          ? __("TermsList.Loading")
          : status === "error"
            ? __("TermsList.LoadError")
            : sprintf(__("TermsList.NoTerms"), tax?.label ?? taxonomy);
      this.body.append(notice);
      if (status === "error") {
        const retry = document.createElement("button");
        retry.type = "button";
        retry.textContent = __("Preview.Retry");
        retry.onclick = () => this.data.retry(taxonomy);
        this.body.append(retry);
      }
      return;
    }
    const hierarchy = hierarchical && attrs.showHierarchy && !attrs.showOnlyTopLevel;
    const groups = new Map<number, TermItem[]>();
    for (const item of items) {
      const parent = item.parentId ?? 0,
        group = groups.get(parent) ?? [];
      group.push(item);
      groups.set(parent, group);
    }
    const children = (parent: number): readonly TermItem[] => groups.get(parent) ?? [];
    const roots = hierarchy ? children(0) : items;
    const text = (item: TermItem) =>
      `${item.name.trim() || __("Common.Untitled")}${attrs.showPostCounts ? ` (${item.count})` : ""}`;
    if (attrs.displayAsDropdown) {
      const select = document.createElement("select");
      select.setAttribute("aria-label", tax?.label ?? __("TermsList.LabelText"));
      const placeholder = document.createElement("option");
      placeholder.textContent = sprintf(
        __("TermsList.Select"),
        tax?.itemLabel ?? tax?.label ?? taxonomy,
      );
      select.append(placeholder);
      const append = (terms: readonly TermItem[], level: number, visited: Set<number>) => {
        for (const item of terms) {
          if (visited.has(item.id)) continue;
          visited.add(item.id);
          const option = document.createElement("option");
          option.textContent = "\u00a0".repeat(level * 3) + text(item);
          option.value = String(item.id);
          select.append(option);
          if (hierarchy) append(children(item.id), level + 1, visited);
        }
      };
      append(roots, 0, new Set());
      this.body.append(select);
    } else {
      const list = (terms: readonly TermItem[], visited: Set<number>): HTMLUListElement => {
        const ul = document.createElement("ul");
        for (const item of terms) {
          if (visited.has(item.id)) continue;
          visited.add(item.id);
          const li = document.createElement("li"),
            link = document.createElement("a");
          li.className = `cat-item cat-item-${item.id}`;
          link.href = item.url;
          link.textContent = item.name.trim() || __("Common.Untitled");
          link.onclick = (event) => {
            event.preventDefault();
            this.context.announce(__("TermsList.LinksDisabled"));
          };
          li.append(link);
          if (attrs.showPostCounts) li.append(` (${item.count})`);
          if (hierarchy && children(item.id).length) {
            const nested = list(children(item.id), visited);
            nested.className = "children";
            li.append(nested);
          }
          ul.append(li);
        }
        return ul;
      };
      this.body.append(list(roots, new Set()));
    }
  }
  stopEvent(event: Event) {
    return (
      this.label.contains(event.target as globalThis.Node) ||
      event.target instanceof HTMLSelectElement ||
      event.target instanceof HTMLButtonElement
    );
  }
  ignoreMutation() {
    return true;
  }
  destroy() {
    this.view.dom.removeEventListener("npe:layout", this.repaint);
    this.unsubscribe();
    this.inline.destroy();
  }
}

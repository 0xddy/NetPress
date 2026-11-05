/** 评论容器和只读动态叶子，共用宿主预览、绑定及重试生命周期。 */
import type { Node } from "prosemirror-model";
import type { NodeView, ViewMutationRecord } from "prosemirror-view";
import { NodeSelection } from "prosemirror-state";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import type { Codec } from "../../serialize/json";
import { pluginView } from "./plugin";
import type { ViewContext } from "./types";
import { el } from "./chrome";

export class CommentsContainerView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement;
  constructor(
    private node: Node,
    private readonly definition: BlockDefinition,
  ) {
    const pagination = definition.name === "core/comments-pagination";
    const tag = pagination
      ? "nav"
      : ["section", "aside"].includes(String(node.attrs.tagName))
        ? String(node.attrs.tagName)
        : "div";
    this.dom = el(
      tag as keyof HTMLElementTagNameMap,
      pagination
        ? "np-query-pagination np-comments-pagination wp-block-comments-pagination"
        : "np-block-comments wp-block-comments",
    );
    this.dom.dataset.block = definition.name;
    this.contentDOM = this.dom;
    this.paint();
  }
  update(node: Node): boolean {
    if (
      node.type !== this.node.type ||
      node.attrs.legacy !== this.node.attrs.legacy ||
      node.attrs.tagName !== this.node.attrs.tagName
    )
      return false;
    this.node = node;
    this.paint();
    return true;
  }
  ignoreMutation(record: ViewMutationRecord): boolean {
    return record.type === "attributes" && record.target === this.dom;
  }
  private paint(): void {
    const selected = this.dom.classList.contains("ProseMirror-selectednode");
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    this.dom.className = `${this.definition.name === "core/comments-pagination" ? "np-query-pagination np-comments-pagination wp-block-comments-pagination" : "np-block-comments wp-block-comments"} ${attrs.class ?? ""}`;
    if (selected) this.dom.classList.add("ProseMirror-selectednode");
    if (attrs.id) this.dom.id = attrs.id;
    else this.dom.removeAttribute("id");
    this.dom.style.cssText = attrs.style ?? "";
    if (this.definition.name === "core/comments-pagination") {
      this.dom.dataset.paginationArrow = String(this.node.attrs.paginationArrow ?? "none");
      this.dom.style.display = "flex";
      this.dom.style.flexDirection = this.node.attrs.orientation === "vertical" ? "column" : "row";
      this.dom.style.justifyContent =
        (
          {
            left: "flex-start",
            right: "flex-end",
            center: "center",
            "space-between": "space-between",
          } as Record<string, string>
        )[String(this.node.attrs.justifyContent)] ?? "flex-start";
      this.dom.style.flexWrap = this.node.attrs.flexWrap === false ? "nowrap" : "wrap";
    }
  }
}

export function commentsPreview(context: ViewContext, codec: Codec, definition: BlockDefinition) {
  const plugins = context.plugins;
  const adapted =
    plugins && definition.name !== "core/comments"
      ? {
          ...context,
          plugins: {
            ...plugins,
            preview: {
              ...plugins.preview,
              render: async (...args: Parameters<typeof plugins.preview.render>) => {
                const result = await plugins.preview.render(...args);
                const template = document.createElement("template");
                template.innerHTML = result.html;
                // 单叶子的 SSR 仍含回复树；按同一顺序取每行自身内容，避免当前作者带出后代作者。
                for (const list of Array.from(
                  template.content.querySelectorAll<HTMLElement>(".np-comment-template"),
                ).reverse()) {
                  const rows = Array.from(
                    list.querySelectorAll<HTMLElement>("li[data-np-comment-id]"),
                  ).filter((row) => row.closest(".np-comment-template") === list);
                  const copies = rows.map((row) => {
                    const copy = row.cloneNode(true) as HTMLElement;
                    for (const child of Array.from(copy.children))
                      if (child.matches("ol.children")) child.remove();
                    return copy;
                  });
                  list.replaceChildren(...copies);
                }
                return { ...result, html: template.innerHTML };
              },
            },
          },
        }
      : context;
  const factory = pluginView(adapted, codec, definition);
  return (...args: Parameters<typeof factory>) => {
    const result = factory(...args);
    if (definition.name === "core/comments") {
      const legacy = args[0].attrs.legacy;
      const update = result.update.bind(result);
      result.update = (node) => node.attrs.legacy === legacy && update(node);
    }
    const [, view, getPos] = args;
    // SSR 链接禁止跳转和 Tab 聚焦，点击仍可选中整个区块。
    const disable = () => {
      for (const item of result.dom.querySelectorAll("a,input,select,textarea"))
        item.setAttribute("tabindex", "-1");
    };
    const observer = new MutationObserver(disable);
    observer.observe(result.dom, { childList: true, subtree: true });
    disable();
    result.dom.addEventListener("click", (event) => {
      if (!(event.target instanceof Element) || !event.target.closest("a")) return;
      event.preventDefault();
      const pos = getPos();
      if (pos !== undefined)
        view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
    });
    const destroy = result.destroy?.bind(result);
    result.destroy = () => {
      observer.disconnect();
      destroy?.();
    };
    return result;
  };
}

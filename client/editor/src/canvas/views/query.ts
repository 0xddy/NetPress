/** 文章模板：一份可编辑模板，其余查询结果是服务端预览，点选后在对应文章上编辑。 */
import { __, PREVIEW_DEBOUNCE, previewKey } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import { blockOf, type Codec } from "../../serialize/json";
import { wrapperAttrs } from "../../schema/supports";
import { effectiveLayout } from "../../schema/layout";
import { nodeName } from "../../schema/schema";
import { queryContext, queryContextItems, queryItemId, queryItemIndex, queryPreviewBlock, queryPreviewKey } from "../query";
import { el } from "./chrome";
import type { ViewContext } from "./types";
import "./query.css";

export class PostTemplateView implements NodeView {
  readonly dom = el("div", "npe-query-template");
  readonly contentDOM = el("li", "npe-query-template__active");
  private readonly list = el("ul", "np-post-template npe-query-template__list");
  private readonly notice = el("div", "npe-query-template__notice");
  private readonly styles = document.createElement("style");
  private node: Node;
  private key = "";
  private queryKey = "";
  private html: string | null = null;
  private controller: AbortController | null = null;
  private timer: ReturnType<typeof setTimeout> | null = null;
  private readonly unsubscribe: (() => void) | undefined;

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
    private readonly codec: Codec,
  ) {
    this.node = node;
    this.styles.dataset.npPreviewStyles = "";
    this.dom.dataset.block = this.templateName;
    this.notice.contentEditable = "false";
    this.notice.hidden = true;
    // 编辑画布里的非当前文章是选择按钮，列表语义留给前台输出。
    this.list.setAttribute("role", "presentation");
    this.list.append(this.contentDOM);
    this.dom.append(this.notice, this.list);
    this.unsubscribe = context.plugins?.preview.subscribe?.(() => {
      this.key = "";
      this.refresh();
    });
    this.refresh();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.refresh();
    return true;
  }

  ignoreMutation(record: ViewMutationRecord): boolean {
    if (record.type === "attributes" && record.target === this.contentDOM) return true;
    return record.type !== "selection" && !this.contentDOM.contains(record.target);
  }

  stopEvent(event: Event): boolean {
    return (
      event.target instanceof Element &&
      event.target.closest(".npe-query-template__preview") !== null
    );
  }

  destroy(): void {
    this.styles.remove();
    this.unsubscribe?.();
    this.controller?.abort();
    if (this.timer !== null) clearTimeout(this.timer);
  }

  private refresh(): void {
    const attrs = wrapperAttrs(this.codec.definitions.get(this.templateName)!, this.node.attrs);
    const layout = effectiveLayout(this.codec.definitions.get(this.templateName)!, this.node.attrs);
    this.list.dataset.layout = String(layout?.type ?? "default");
    this.list.className = `${this.templateName === "core/term-template" ? "np-term-template" : "np-post-template"} npe-query-template__list ${attrs.class ?? ""}`.trim();
    if (attrs.id) this.list.id = attrs.id;
    else this.list.removeAttribute("id");
    if (attrs.style) this.list.setAttribute("style", attrs.style);
    else this.list.removeAttribute("style");
    const query = queryContext(this.view.state, this.getPos());
    const client = this.context.plugins?.preview;
    if (!query || !client) return;
    const block = queryPreviewBlock(this.codec, query, blockOf(this.codec, this.node));
    const key = previewKey(block);
    if (key === this.key) {
      this.paint();
      return;
    }
    const first = this.key === "";
    this.key = key;
    const queryAttrs = [];
    for (let current: typeof query | null = query; current; current = current.parent) {
      queryAttrs.push(current.node.attrs);
    }
    const queryKey = JSON.stringify(queryAttrs);
    if (this.queryKey !== queryKey) {
      this.queryKey = queryKey;
      this.html = null;
      this.contentDOM.hidden = true;
      for (const item of Array.from(this.list.children)) {
        if (item !== this.contentDOM) item.remove();
      }
      this.notice.hidden = true;
      this.dom.setAttribute("aria-busy", "true");
    }
    this.controller?.abort();
    if (this.timer !== null) clearTimeout(this.timer);
    const controller = new AbortController();
    this.controller = controller;
    const run = () => {
      this.timer = null;
      this.dom.setAttribute("aria-busy", "true");
      void client.render(block, controller.signal).then(
        (result) => {
          if (controller.signal.aborted) return;
          this.dom.removeAttribute("aria-busy");
          this.html = result.html;
          this.styles.textContent = result.styles?.join("\n") ?? "";
          if (result.styles?.length) this.dom.prepend(this.styles);
          else this.styles.remove();
          this.paint();
        },
        () => {
          if (controller.signal.aborted) return;
          this.dom.removeAttribute("aria-busy");
          this.notice.hidden = false;
          this.notice.replaceChildren(document.createTextNode(__("Preview.PreviewFailed")));
          const retry = el("button", "np-btn np-btn--sm", __("Preview.Retry"));
          retry.type = "button";
          retry.onclick = () => {
            this.key = "";
            this.refresh();
          };
          this.notice.append(retry);
        },
      );
    };
    if (first) run();
    else this.timer = setTimeout(run, PREVIEW_DEBOUNCE);
  }

  private get templateName(): string {
    return this.node.type.name === nodeName("core/term-template") ? "core/term-template" : "core/post-template";
  }

  private paint(): void {
    if (this.html === null) return;
    const query = queryContext(this.view.state, this.getPos());
    if (!query) return;
    const items = queryContextItems(this.html, query);
    const selected = queryItemIndex(items, query);
    this.notice.hidden = items.length !== 0;
    this.notice.textContent = items.length === 0
      ? this.templateName === "core/term-template" ? __("TermsQuery.NoTerms") : __("CommandPalette.NoResultsFound")
      : "";
    this.contentDOM.hidden = selected < 0;
    // 保留 ProseMirror 正在管理的 DOM，只替换不可编辑的文章预览。
    for (const item of Array.from(this.list.children)) {
      if (item !== this.contentDOM) item.remove();
    }
    items.forEach((source, index) => {
      if (index === selected) return;
      const item = source.cloneNode(true) as HTMLElement;
      item.classList.add("npe-query-template__preview");
      item.contentEditable = "false";
      item.setAttribute("role", "button");
      item.tabIndex = 0;
      for (const link of item.querySelectorAll("a,button,input,select,textarea,[tabindex]")) {
        link.setAttribute("tabindex", "-1");
      }
      const select = () => {
        const pos = this.getPos();
        if (pos === undefined) return;
        const tr = this.view.state.tr.setMeta(queryPreviewKey, { pos: query.pos, index, id: queryItemId(source, query.template) });
        tr.setSelection(NodeSelection.create(tr.doc, pos));
        this.view.dispatch(tr);
        this.view.focus();
      };
      item.addEventListener("mousedown", (event) => event.preventDefault());
      item.addEventListener("click", (event) => {
        event.preventDefault();
        select();
      });
      item.addEventListener("keydown", (event) => {
        if (event.key === "Enter" || event.key === " ") {
          event.preventDefault();
          select();
        }
      });
      this.list.insertBefore(item, index < selected ? this.contentDOM : null);
    });
  }
}

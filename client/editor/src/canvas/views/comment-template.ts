/** 评论模板保留服务端回复树；仅当前评论正文承载唯一可编辑模板。 */
import { __, PREVIEW_DEBOUNCE, previewKey } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import { blockOf, type Codec } from "../../serialize/json";
import { wrapperAttrs } from "../../schema/supports";
import { queryContext, queryContextItems, queryItemId, queryItemIndex, queryPreviewBlock, queryPreviewKey } from "../query";
import { el } from "./chrome";
import type { ViewContext } from "./types";
import "./query.css";
import "./comment-template.css";

export class CommentTemplateView implements NodeView {
  readonly dom = el("div", "npe-query-template");
  readonly contentDOM = el("div", "npe-query-template__active");
  private readonly list = el(
    "ol",
    "np-comment-template wp-block-comment-template npe-query-template__list",
  );
  private readonly notice = el("div", "npe-query-template__notice");
  private readonly styles = document.createElement("style");
  private node: Node;
  private key = "";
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
      event.target.closest(".npe-comment-template__body") !== null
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
    this.list.className =
      `np-comment-template wp-block-comment-template npe-query-template__list ${attrs.class ?? ""}`.trim();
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
    this.controller?.abort();
    if (this.timer !== null) clearTimeout(this.timer);
    const controller = new AbortController();
    this.controller = controller;
    const run = () => {
      this.timer = null;
      this.dom.setAttribute("aria-busy", "true");
      this.notice.hidden = false;
      this.notice.textContent = __("Embed.LoadingPreview");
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
    return "core/comment-template";
  }

  private paint(): void {
    if (this.html === null) return;
    const query = queryContext(this.view.state, this.getPos());
    if (!query) return;
    const items = queryContextItems(this.html, query, true);
    const selected = queryItemIndex(items, query);
    this.notice.hidden = items.length !== 0;
    this.notice.textContent = items.length === 0 ? __("CommandPalette.NoResultsFound") : "";
    this.contentDOM.hidden = selected < 0;
    // 克隆整棵 SSR 树一次；活动行仅替换自身正文，后代回复仍保留原层级。
    this.contentDOM.remove();
    this.list.replaceChildren();
    const first = items[0];
    const sourceList = first?.closest(".np-comment-template");
    if (!sourceList) {
      this.list.append(this.contentDOM);
      return;
    }
    const mirror = sourceList.cloneNode(true) as HTMLElement;
    const rows = Array.from(mirror.querySelectorAll<HTMLElement>("li[data-np-comment-id]")).filter(
      (item) => item.closest(".np-comment-template") === mirror,
    );
    rows.forEach((item, index) => {
      const children = Array.from(item.children).filter((child) => child.matches("ol.children"));
      if (index === selected) {
        item.replaceChildren(this.contentDOM, ...children);
        return;
      }
      item.classList.add("npe-comment-template__preview");
      // 正文独立禁写，不能把含活动后代的祖先 li 设为不可编辑。
      const body = el("div", "npe-comment-template__body");
      body.contentEditable = "false";
      for (const child of Array.from(item.childNodes))
        if (!children.includes(child as Element)) body.append(child);
      item.prepend(body);
      body.setAttribute("role", "button");
      body.tabIndex = 0;
      for (const link of body.querySelectorAll("a,button,input,select,textarea,[tabindex]"))
        link.setAttribute("tabindex", "-1");
      const select = () => {
        const pos = this.getPos();
        if (pos === undefined) return;
        const tr = this.view.state.tr.setMeta(queryPreviewKey, { pos: query.pos, index, id: queryItemId(item, query.template) });
        tr.setSelection(NodeSelection.create(tr.doc, pos));
        this.view.dispatch(tr);
        this.view.focus();
      };
      body.onmousedown = (event) => event.preventDefault();
      body.onclick = (event) => {
        event.preventDefault();
        event.stopPropagation();
        select();
      };
      body.onkeydown = (event) => {
        if (["Enter", " "].includes(event.key)) {
          event.preventDefault();
          event.stopPropagation();
          select();
        }
      };
    });
    this.list.append(...Array.from(mirror.childNodes));
    if (selected < 0) this.list.append(this.contentDOM);
  }
}

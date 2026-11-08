/** 用父查询的服务端渲染结果更新计数；画布文字不写入区块正文。 */
import { __, PREVIEW_DEBOUNCE, previewKey } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import type { BlockDefinition } from "../../schema/definitions";
import { nodeName } from "../../schema/schema";
import { blockOf, type Codec } from "../../serialize/json";
import { queryContext, queryContextItems, queryPreviewBlock } from "../query";
import { el } from "./chrome";
import { QueryView } from "./query-pagination";
import type { ViewContext } from "./types";

export class QueryTotalView extends QueryView implements NodeView {
  private key = "";
  private controller: AbortController | undefined;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private readonly unsubscribe: (() => void) | undefined;

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    definition: BlockDefinition,
    private readonly context: ViewContext,
    private readonly codec: Codec,
  ) {
    super(el("div", "np-block-query-total wp-block-query-total"), node, definition);
    this.dom.contentEditable = "false";
    this.unsubscribe = context.plugins?.preview.subscribe?.(() => {
      this.key = "";
      this.refresh();
    });
    this.refresh();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.paintWrapper();
    this.refresh();
    return true;
  }

  ignoreMutation(record: ViewMutationRecord): boolean {
    return record.type !== "selection";
  }

  destroy(): void {
    this.unsubscribe?.();
    this.cancel();
  }

  private cancel(): void {
    this.controller?.abort();
    if (this.timer !== undefined) clearTimeout(this.timer);
    this.timer = undefined;
  }

  private refresh(): void {
    let query = queryContext(this.view.state, this.getPos());
    while (query && query.node.type.name !== nodeName("core/query")) query = query.parent;
    const client = this.context.plugins?.preview;
    if (!query || !client) {
      this.cancel();
      this.key = "";
      this.dom.removeAttribute("aria-busy");
      this.dom.textContent = __("QueryTotal.Title");
      return;
    }

    // 总数与当前页结果列表独立：零结果时文章模板不渲染任何子块。
    const current = { ...blockOf(this.codec, query.node), children: [blockOf(this.codec, this.node)] };
    const outer = query.parent;
    const block = outer ? queryPreviewBlock(this.codec, outer, current) : current;
    const indexes: number[] = [];
    for (let parent = outer; parent; parent = parent.parent) indexes.push(parent.index);
    const key = JSON.stringify([previewKey(block), indexes]);
    if (key === this.key) return;
    const first = this.key === "";
    this.key = key;
    this.cancel();
    const controller = new AbortController();
    this.controller = controller;
    this.dom.setAttribute("aria-busy", "true");
    this.dom.textContent = __("Embed.LoadingPreview");
    const run = () => {
      this.timer = undefined;
      void client.render(block, controller.signal).then(
        ({ html }) => {
          if (controller.signal.aborted) return;
          const fragment = document.createElement("template");
          fragment.innerHTML = html;
          const parents = outer ? queryContextItems(html, outer) : [];
          const scope = outer ? parents[Math.min(outer.index, parents.length - 1)] : fragment.content;
          this.dom.removeAttribute("aria-busy");
          this.dom.textContent = scope?.querySelector(".np-block-query-total, .wp-block-query-total")?.textContent ?? __("QueryTotal.Title");
        },
        () => {
          if (controller.signal.aborted) return;
          this.dom.removeAttribute("aria-busy");
          this.dom.textContent = __("Preview.PreviewFailed");
        },
      );
    };
    if (first) run();
    else this.timer = setTimeout(run, PREVIEW_DEBOUNCE);
  }
}

/** 文章术语：关联结果只读，前后缀复用父文档历史的行内编辑器。 */
import { __, PREVIEW_DEBOUNCE, previewKey, type Block } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import type { Node } from "prosemirror-model";
import { NodeSelection, TextSelection } from "prosemirror-state";
import type { EditorView, NodeView } from "prosemirror-view";
import { bindingsOf } from "../../bindings/service";
import type { BlockDefinition } from "../../schema/definitions";
import { nodeName } from "../../schema/schema";
import { wrapperAttrs } from "../../schema/supports";
import { typographyStyle } from "../../schema/typography";
import { serializeInline } from "../../serialize/inline";
import { blockOf, type Codec } from "../../serialize/json";
import { termsListData } from "../../terms-list";
import { canInsertAt } from "../blocks";
import { safeAddress } from "../figure-html";
import { queryContext, queryContextItems, queryPreviewBlock } from "../query";
import { QuoteInlineEditor } from "../quote-inline";
import type { ViewContext } from "./types";
import "./post-terms.css";

export class PostTermsView implements NodeView {
  readonly dom = document.createElement("div");
  private readonly prefix = document.createElement("span");
  private readonly body = document.createElement("span");
  private readonly suffix = document.createElement("span");
  private readonly styles = document.createElement("style");
  private readonly editors: Record<"prefix" | "suffix", QuoteInlineEditor>;
  private readonly data;
  private readonly unsubscribers: (() => void)[] = [];
  private key = "";
  private controller?: AbortController;
  private timer?: ReturnType<typeof setTimeout>;
  private links: { name: string; url: string }[] = [];
  private status: "ready" | "loading" | "error" = "ready";
  private selected = false;
  private resolved: Readonly<Record<string, unknown>> = {};
  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
    private readonly context: ViewContext,
    private readonly codec: Codec,
  ) {
    this.dom.contentEditable = "false";
    this.dom.dataset.block = definition.name;
    this.prefix.className = "np-post-terms__prefix";
    this.suffix.className = "np-post-terms__suffix";
    this.body.className = "npe-post-terms__items";
    this.dom.append(this.styles, this.prefix, this.body, this.suffix);
    this.editors = Object.fromEntries(
      (["prefix", "suffix"] as const).map((attribute) => {
        const dom = this[attribute];
        dom.dataset.placeholder =
          attribute === "prefix" ? `${__("PostTerms.Prefix")} ` : ` ${__("PostTerms.Suffix")}`;
        dom.setAttribute(
          "aria-label",
          __(attribute === "prefix" ? "PostTerms.Prefix" : "PostTerms.Suffix"),
        );
        const editor = new QuoteInlineEditor(
          dom,
          view,
          node,
          () => this.focus(),
          () => this.write(attribute),
          attribute === "suffix" ? () => this.split() : undefined,
          {
            attribute,
            label: __(attribute === "prefix" ? "PostTerms.Prefix" : "PostTerms.Suffix"),
            allowedMarks: ["strong", "em", "strike", "link", "mark"],
            allowMath: false,
            allowFootnotes: false,
          },
        );
        return [attribute, editor];
      }),
    ) as Record<"prefix" | "suffix", QuoteInlineEditor>;
    this.body.addEventListener("click", (event) => {
      if ((event.target as Element).closest("a")) event.preventDefault();
    });
    this.body.addEventListener("mousedown", (event) => {
      if (event.button !== 0 || (event.target as Element).closest("button")) return;
      event.preventDefault();
      this.focus();
      this.view.focus();
    });
    this.data = termsListData(view, context.plugins?.host.apiBase);
    this.unsubscribers.push(this.data.subscribe(() => this.paint()));
    const unsubscribe = context.plugins?.preview.subscribe?.(() => this.paint());
    if (unsubscribe) this.unsubscribers.push(unsubscribe);
    view.dom.addEventListener("npe:layout", this.repaint);
    this.paint();
  }
  private readonly repaint = () => this.paint();
  private live() {
    const pos = this.getPos();
    if (pos === undefined || this.view.isDestroyed) return null;
    const node = this.view.state.doc.nodeAt(pos);
    return node?.type === this.node.type && node.attrs.id === this.node.attrs.id
      ? { pos, node }
      : null;
  }
  private focus() {
    const live = this.live();
    if (!live) return;
    this.view.dispatch(
      this.view.state.tr
        .setSelection(NodeSelection.create(this.view.state.doc, live.pos))
        .setMeta("addToHistory", false),
    );
  }
  private write(attribute: "prefix" | "suffix") {
    const live = this.live();
    if (!live) return;
    if (!this.view.editable || bindingsOf(live.node)[attribute]) {
      this.paintEditors();
      return;
    }
    const editor = this.editors[attribute].view;
    const value = serializeInline(editor.state.schema, editor.state.doc.content);
    if (value === live.node.attrs[attribute]) return;
    const tr = this.view.state.tr.setNodeAttribute(live.pos, attribute, value);
    this.view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, live.pos)));
  }
  private split() {
    const live = this.live(),
      paragraph = this.view.state.schema.nodes[nodeName("core/paragraph")];
    if (
      !live ||
      !paragraph ||
      !this.view.editable ||
      bindingsOf(live.node).suffix ||
      this.editors.suffix.view.composing
    )
      return true;
    const after = live.pos + live.node.nodeSize;
    if (!canInsertAt(this.view.state.doc, after, paragraph)) return true;
    const tr = closeHistory(this.view.state.tr).insert(after, paragraph.createAndFill()!);
    this.view.dispatch(tr.setSelection(TextSelection.create(tr.doc, after + 1)).scrollIntoView());
    this.view.dispatch(closeHistory(this.view.state.tr));
    this.view.focus();
    return true;
  }
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node;
    this.paint();
    return true;
  }
  selectNode() {
    this.selected = true;
    this.paint();
  }
  deselectNode() {
    this.selected = false;
    this.paint();
  }
  stopEvent() {
    return true;
  }
  ignoreMutation() {
    return true;
  }
  private paint() {
    const selection = this.view.state.selection;
    this.selected =
      selection instanceof NodeSelection && selection.node.attrs.id === this.node.attrs.id;
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    this.dom.className = `npe-post-terms np-post-terms taxonomy-${String(this.node.attrs.term ?? "")} ${attrs.class ?? ""}`;
    this.dom.classList.toggle("ProseMirror-selectednode", this.selected);
    this.dom.style.cssText = `${attrs.style ?? ""};${typographyStyle(this.definition, this.node.attrs) ?? ""}`;
    this.dom.style.textAlign = this.node.attrs.textAlign ?? "";
    this.dom.id = attrs.id ?? "";
    const client = this.context.plugins?.preview,
      ctx = client?.getContext?.() ?? this.context.plugins?.host;
    const query = queryContext(this.view.state, this.getPos());
    const declarations = blockOf(this.codec, this.node).bindings ?? {};
    const bindings = Object.fromEntries(
      Object.entries(declarations).filter(([key]) => key === "prefix" || key === "suffix"),
    );
    const hasBindings = Object.keys(bindings).length > 0;
    const raw: Block = {
      id: String(this.node.attrs.id),
      type: this.definition.name,
      attrs: {
        term: this.node.attrs.term,
        ...Object.fromEntries(Object.keys(bindings).map((key) => [key, this.node.attrs[key]])),
      },
      ...(hasBindings ? { bindings } : {}),
    };
    const block = query ? queryPreviewBlock(this.codec, query, raw) : raw;
    const indices: number[] = [];
    for (let current = query; current; current = current.parent) indices.push(current.index);
    const version = ctx && "contentVersion" in ctx ? ctx.contentVersion : undefined;
    const key = JSON.stringify([
      ctx?.contentId,
      ctx?.contentType,
      version,
      previewKey(block),
      indices,
      hasBindings && ctx && "draft" in ctx ? ctx.draft : undefined,
    ]);
    if (key !== this.key) {
      const first = !this.key;
      this.key = key;
      this.controller?.abort();
      clearTimeout(this.timer);
      this.links = [];
      this.resolved = {};
      this.styles.textContent = "";
      const hasPost = !!query || !!(ctx?.contentId && ctx.contentType);
      if (client && ((hasPost && this.node.attrs.term) || hasBindings)) {
        this.status = "loading";
        const controller = new AbortController();
        this.controller = controller;
        const run = () => {
          void client.render(block, controller.signal).then(
            (result) => {
              if (controller.signal.aborted || this.view.isDestroyed) return;
              let html = result.html;
              let contentId = ctx?.contentId ?? null;
              let termId: number | null = null;
              let hasOwner = true;
              // 每层循环都以当前 LI 的实体 ID 为准，避免同一模板的解析值串项。
              const chain = [];
              for (let current = query; current; current = current.parent) chain.unshift(current);
              for (const current of chain) {
                const items = queryContextItems(result.html, current);
                const item = items[Math.min(current.index, items.length - 1)];
                const post = item?.className.match(/(?:^|\s)post-(\d+)(?:\s|$)/);
                const term = item?.className.match(/(?:^|\s)term-(\d+)(?:\s|$)/);
                if (post) contentId = Number(post[1]);
                else if (term) termId = Number(term[1]);
                else hasOwner = false;
              }
              this.resolved = hasOwner
                ? (result.bindingValues?.find(
                    (value) =>
                      value.blockId === raw.id &&
                      value.contentId === contentId &&
                      value.termId === termId,
                  )?.values ?? {})
                : {};
              if (query) {
                const items = queryContextItems(html, query);
                html = items[Math.min(query.index, items.length - 1)]?.innerHTML ?? "";
              }
              const template = document.createElement("template");
              template.innerHTML = html;
              this.links = Array.from(
                template.content.querySelectorAll<HTMLAnchorElement>(
                  ".np-post-terms a[rel~='tag']",
                ),
              )
                .filter((link) => safeAddress(link.getAttribute("href") ?? "", true))
                .map((link) => ({ name: link.textContent ?? "", url: link.getAttribute("href")! }));
              this.styles.textContent = result.styles?.join("\n") ?? "";
              this.status = "ready";
              this.paintEditors();
              this.paintBody();
            },
            () => {
              if (!controller.signal.aborted && !this.view.isDestroyed) {
                this.status = "error";
                this.paintBody();
              }
            },
          );
        };
        if (first) run();
        else this.timer = setTimeout(run, PREVIEW_DEBOUNCE);
      } else this.status = "ready";
    }
    this.paintEditors();
    this.paintBody();
  }
  private paintEditors() {
    const attrs = { ...this.node.attrs };
    for (const attribute of ["prefix", "suffix"] as const) {
      if (bindingsOf(this.node)[attribute] && typeof this.resolved[attribute] === "string")
        attrs[attribute] = this.resolved[attribute];
    }
    // 只构造临时节点，保留绑定声明以让相应子编辑器保持只读。
    const effectiveNode = this.node.type.create(attrs, this.node.content, this.node.marks);
    for (const attribute of ["prefix", "suffix"] as const) {
      this[attribute].hidden = !this.selected && !effectiveNode.attrs[attribute];
      this.editors[attribute].update(effectiveNode);
      this[attribute].setAttribute(
        "aria-readonly",
        String(!this.view.editable || !!bindingsOf(this.node)[attribute]),
      );
    }
  }
  private paintBody() {
    this.body.replaceChildren();
    this.body.setAttribute("aria-busy", String(this.status === "loading"));
    if (this.status === "error") {
      const retry = document.createElement("button");
      retry.type = "button";
      retry.textContent = __("Preview.Retry");
      retry.onclick = () => {
        this.key = "";
        this.paint();
      };
      this.body.append(retry);
      return;
    }
    if (this.links.length) {
      this.links.forEach((item, index) => {
        if (index) {
          const separator = document.createElement("span");
          separator.className = "np-post-terms__separator";
          separator.textContent = this.node.attrs.separator || " ";
          this.body.append(separator);
        }
        const link = document.createElement("a");
        link.href = item.url;
        link.rel = "tag";
        link.textContent = item.name;
        this.body.append(link);
      });
      return;
    }
    if (this.status === "loading") {
      this.body.textContent = __("PostTerms.Loading");
      return;
    }
    const ctx = this.context.plugins?.preview.getContext?.() ?? this.context.plugins?.host;
    const hasPost =
      !!queryContext(this.view.state, this.getPos()) || !!(ctx?.contentId && ctx.contentType);
    const term = this.node.attrs.term;
    const tax = this.data.taxonomies.items.find((item) => item.name === term);
    const variation = this.definition.variations?.find((item) => item.attributes.term === term);
    this.body.textContent =
      hasPost && term
        ? __(
            tax?.hierarchical || term === "category"
              ? "PostTerms.NoCategories"
              : "PostTerms.NoTags",
          )
        : (variation?.title ?? this.definition.title);
  }
  destroy() {
    this.view.dom.removeEventListener("npe:layout", this.repaint);
    this.controller?.abort();
    clearTimeout(this.timer);
    this.unsubscribers.forEach((fn) => fn());
    this.editors.prefix.destroy();
    this.editors.suffix.destroy();
  }
}

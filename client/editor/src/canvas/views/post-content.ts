/** 正文动态叶：文章正文内自引停止；查询正文只读，绝不把服务端 HTML 写进文档。 */
import { __, PREVIEW_DEBOUNCE, previewKey } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView } from "prosemirror-view";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { canvasTypographyStyle } from "../../schema/typography";
import { blockOf, type Codec } from "../../serialize/json";
import { safeAddress } from "../figure-html";
import { queryContext, queryContextItems, queryPreviewBlock } from "../query";
import type { ViewContext } from "./types";
import "./post-content.css";

/** 保留正文显示结构；主动内容与编辑/表单能力不能进入只读画布。 */
function sanitize(root: HTMLElement): void {
  for (const element of Array.from(root.querySelectorAll("*"))) {
    const tag = element.localName.toLowerCase();
    if (["script", "style", "link", "meta", "base", "iframe", "frame", "frameset", "object", "embed", "portal", "template", "foreignobject", "animate", "set", "animatemotion", "animatetransform", "discard", "annotation-xml"].includes(tag)) {
      element.remove(); continue;
    }
    for (const attribute of Array.from(element.attributes)) {
      const name = attribute.name.toLowerCase();
      if (name.startsWith("on") || ["srcdoc", "srcset", "action", "formaction", "form", "target", "download", "ping", "autofocus", "contenteditable", "autoplay", "controls", "tabindex", "is"].includes(name) ||
        (["href", "src", "poster", "background", "xlink:href"].includes(name) && !safeAddress(attribute.value, name === "href"))) element.removeAttribute(attribute.name);
      if (name === "style") {
        const style = (element as HTMLElement).style;
        for (const property of Array.from(style ?? [])) {
          const value = style.getPropertyValue(property);
          const urls = [...value.matchAll(/url\s*\(\s*(?:"([^"]*)"|'([^']*)'|([^)]*))\s*\)/giu)];
          if (/expression|@import|javascript:|behavior|-moz-binding|user-modify|\\/iu.test(`${property}:${value}`) ||
            (/url\s*\(/iu.test(value) && (!urls.length || urls.some(url => !safeAddress((url[1] ?? url[2] ?? url[3] ?? "").trim())))))
            style.removeProperty(property);
        }
      }
    }
    if (["input", "button", "select", "textarea"].includes(tag)) element.setAttribute("disabled", "");
    if (tag === "form") element.replaceWith(...Array.from(element.childNodes));
    if (["video", "audio"].includes(tag)) element.setAttribute("preload", "none");
  }
}

export class PostContentView implements NodeView {
  readonly dom = document.createElement("div");
  private readonly styles = document.createElement("style");
  private key = "";
  private controller?: AbortController;
  private timer?: ReturnType<typeof setTimeout>;
  private readonly unsubscribe: (() => void) | undefined;
  private readonly unsubscribeText: (() => void) | undefined;
  private destroyed = false;
  constructor(private node: Node, private readonly view: EditorView,
    private readonly getPos: () => number | undefined, private readonly definition: BlockDefinition,
    private readonly context: ViewContext, private readonly codec: Codec) {
    this.dom.contentEditable = "false";
    this.dom.dataset.block = definition.name;
    this.dom.append(this.styles);
    this.dom.addEventListener("click", event => event.preventDefault());
    this.dom.addEventListener("submit", event => event.preventDefault());
    this.dom.addEventListener("mousedown", event => {
      if (event.button !== 0) return;
      event.preventDefault();
      const live = this.live();
      if (!live) return;
      this.view.dispatch(this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, live.pos)).setMeta("addToHistory", false));
      this.view.focus();
    });
    this.unsubscribe = context.plugins?.preview.subscribe?.(this.paint);
    this.unsubscribeText = context.postText?.subscribe(this.paint);
    view.dom.addEventListener("npe:layout", this.paint);
    this.paint();
  }
  private live() {
    const pos = this.getPos();
    if (this.destroyed || pos === undefined || this.view.isDestroyed) return null;
    const node = this.view.state.doc.nodeAt(pos);
    return node?.type === this.node.type && node.attrs.id === this.node.attrs.id ? { pos, node } : null;
  }
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node; this.paint(); return true;
  }
  selectNode() { this.dom.classList.add("ProseMirror-selectednode"); }
  deselectNode() { this.dom.classList.remove("ProseMirror-selectednode"); }
  stopEvent() { return true; }
  ignoreMutation() { return true; }
  private placeholder(recursive = false) {
    this.styles.textContent = "";
    this.dom.dataset.state = recursive ? "recursive" : "placeholder";
    const messages = recursive
      ? [__("PostContent.Recursive")]
      : [__("PostContent.Placeholder"), __("PostContent.PlaceholderComposition"), __("PostContent.PlaceholderCustomTypes")];
    this.dom.replaceChildren(this.styles, ...messages.map(message => {
      const paragraph = document.createElement("p"); paragraph.textContent = message; return paragraph;
    }));
  }
  private readonly paint = () => {
    if (this.destroyed) return;
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    const selected = this.view.state.selection instanceof NodeSelection && this.view.state.selection.node.attrs.id === this.node.attrs.id;
    // 原生画布固定 div；保存的语义标签只影响访客输出。
    this.dom.className = `npe-post-content np-post-content entry-content ${attrs.class ?? ""}`;
    this.dom.classList.toggle("ProseMirror-selectednode", selected);
    this.dom.id = attrs.id ?? "";
    this.dom.style.cssText = `${attrs.style ?? ""};${canvasTypographyStyle(this.definition, this.node.attrs) ?? ""}`;
    const query = queryContext(this.view.state, this.getPos());
    const client = this.context.plugins?.preview;
    const ctx = client?.getContext?.() ?? this.context.plugins?.host;
    const raw = blockOf(this.codec, this.node);
    const block = query ? queryPreviewBlock(this.codec, query, raw) : raw;
    const indices: number[] = [];
    for (let current = query; current; current = current.parent) indices.push(current.index);
    const recursive = !query && !!this.context.postText?.get();
    const draft = ctx && "draft" in ctx ? ctx.draft : undefined;
    const key = JSON.stringify([previewKey(block), indices, ctx?.contentId, ctx?.contentType,
      ctx && "contentVersion" in ctx ? ctx.contentVersion : undefined, draft, recursive]);
    if (key === this.key) return;
    const first = !this.key; this.key = key;
    this.controller?.abort(); clearTimeout(this.timer);
    // 身份变化立即清掉旧正文；慢回包和失败不能残留另一篇文章。
    this.placeholder(recursive);
    if (!query || !client) return;
    const controller = new AbortController(); this.controller = controller;
    const valid = () => !controller.signal.aborted && !!this.live() && this.key === key;
    const run = () => { void client.render(block, controller.signal).then(result => {
      if (!valid()) return;
      const items = queryContextItems(result.html, query);
      const item = items[Math.min(query.index, items.length - 1)];
      const root = item?.querySelector<HTMLElement>(".np-post-content");
      if (!root) { this.placeholder(); return; }
      sanitize(root);
      this.styles.textContent = result.styles?.join("\n") ?? "";
      this.dom.replaceChildren(this.styles, ...Array.from(root.childNodes));
      this.dom.dataset.state = "preview";
    }, () => { if (valid()) this.placeholder(); }); };
    if (first) run(); else this.timer = setTimeout(run, PREVIEW_DEBOUNCE);
  };
  destroy() {
    this.destroyed = true; this.controller?.abort(); clearTimeout(this.timer);
    this.unsubscribe?.(); this.unsubscribeText?.();
    this.view.dom.removeEventListener("npe:layout", this.paint);
  }
}

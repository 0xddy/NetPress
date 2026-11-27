/** 文章动态叶：服务端读取当前循环项，安全行内槽复用父文档历史。 */
import { __, PREVIEW_DEBOUNCE, previewKey } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView } from "prosemirror-view";
import { bindingsOf } from "../../bindings/service";
import type { PostTextField } from "../../post-text";
import { nodeName } from "../../schema/schema";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { borderDeclarations } from "../../schema/border";
import { imageDimension, imageDimensionStyle } from "../../schema/dimensions";
import { canvasTypographyStyle } from "../../schema/typography";
import { spacingAttrs } from "../../schema/spacing";
import { serializeInline } from "../../serialize/inline";
import { blockOf, type Codec } from "../../serialize/json";
import { insertParagraph } from "../blocks";
import { blockEditingMode } from "../editing-mode";
import { chooseFeaturedMedia, editableFeaturedBlock } from "../featured-media";
import { closePostTextHistory, editPostText } from "../post-text";
import { safeAddress } from "../figure-html";
import { queryContext, queryContextItem, queryPreviewBlock, querySelectionPath } from "../query";
import { QuoteInlineEditor } from "../quote-inline";
import { duotonePaletteChanged, imageDuotone, safePreviewDuotone } from "./image-duotone";
import type { ViewContext } from "./types";
import "./post-leaf.css";

export class PostLeafView implements NodeView {
  readonly dom = document.createElement("div");
  private readonly body = document.createElement("div");
  private readonly styles = document.createElement("style");
  private readonly slot: HTMLElement;
  private readonly excerptGap = document.createTextNode(" ");
  private readonly excerptLine = document.createElement("p");
  private readonly editor?: QuoteInlineEditor;
  private readonly attribute: "moreText" | "byline" | null;
  private readonly entitySlot = document.createElement("span");
  private readonly entityEditor?: QuoteInlineEditor;
  private readonly field: PostTextField | null;
  private unsubscribeText: (() => void) | undefined;
  private identityKey = "";
  private identity: { id: number; type: string } | null = null;
  private excerptSource = "";
  private entityTarget: HTMLElement | undefined;
  private featuredPlaceholder: HTMLElement | undefined;
  private featuredMediaTools?: HTMLElement;
  private key = "";
  private querySelectionKey = "";
  private controller?: AbortController;
  private timer?: ReturnType<typeof setTimeout>;
  private unsubscribe: (() => void) | undefined;
  private destroyed = false;
  constructor(private node: Node, private readonly view: EditorView,
    private readonly getPos: () => number | undefined, private readonly definition: BlockDefinition,
    private readonly context: ViewContext, private readonly codec: Codec) {
    this.dom.contentEditable = "false";
    this.dom.dataset.block = definition.name;
    this.body.className = "npe-post-leaf__body";
    this.dom.append(this.styles, this.body);
    this.attribute = definition.name === "core/post-excerpt" ? "moreText" : definition.name === "core/post-author" ? "byline" : null;
    this.slot = document.createElement(this.attribute === "moreText" ? "a" : "span");
    this.excerptLine.className = "np-post-excerpt__more np-post-excerpt__more-text";
    if (this.attribute) {
      const label = this.attribute === "moreText" ? __("ReadMore.LinkText") : __("PostLeafSettings.Byline");
      this.slot.className = `npe-post-leaf__inline np-${definition.name.slice(5)}__${this.attribute === "moreText" ? "more-link" : "byline"}`;
      this.slot.dataset.placeholder = this.attribute === "moreText" ? __("PostLeafSettings.MoreText") : label;
      this.slot.setAttribute("aria-label", label);
      this.editor = new QuoteInlineEditor(this.slot, view, node, () => this.focus(), () => this.write(), undefined,
        { attribute: this.attribute, label, withoutInteractiveFormatting: this.attribute === "moreText",
          allowedMarks: ["strong", "em", "strike", "mark", ...(this.attribute === "byline" ? ["link"] : [])],
          editable: () => this.canEditSlot(), allowMath: false, allowFootnotes: false });
    }
    this.field = definition.name === "core/post-title" ? "title" : definition.name === "core/post-excerpt" ? "excerpt" : null;
    if (this.field) {
      const label = this.field === "title" ? __("PostLeafSettings.NoTitle") : __("PostExcerpt.ExcerptText");
      this.entitySlot.className = "npe-post-leaf__entity";
      this.entitySlot.dataset.placeholder = this.field === "excerpt" ? __("PostLeafSettings.NoExcerpt") : label;
      this.entitySlot.setAttribute("aria-label", label);
      this.entityEditor = new QuoteInlineEditor(this.entitySlot, view, node,
        () => { closePostTextHistory(view); this.focus(); }, () => this.writeEntity(),
        this.field === "title" ? () => {
          if (!this.canEditEntity()) return false;
          this.focus();
          return insertParagraph("after")(view.state, view.dispatch, view);
        } : undefined,
        { attribute: this.field, label, plainText: true, singleLine: this.field === "title",
          readText: () => this.entityText(), editable: () => this.canEditEntity() });
      this.unsubscribeText = context.postText?.subscribe(this.paint);
    }
    this.dom.addEventListener("click", event => {
      if (!(event.target instanceof Element) || !event.target.closest("a")) return;
      event.preventDefault();
      if (this.attribute === "moreText" && this.slot.contains(event.target) && this.canEditSlot() &&
          this.slot.ownerDocument.activeElement !== this.slot) this.editor?.view.focus();
    });
    this.body.addEventListener("mousedown", event => {
      if (event.button !== 0 || (this.slot.contains(event.target as globalThis.Node) || this.entitySlot.contains(event.target as globalThis.Node))) return;
      event.preventDefault(); this.focus(); this.view.focus();
    });
    const canReadBody =
      definition.name === "core/post-excerpt" || definition.name === "core/post-featured-image";
    this.unsubscribe = context.plugins?.preview.subscribe?.(
      this.paint,
      canReadBody || Object.keys(bindingsOf(node)).length > 0 ? "full" : "meta",
    );
    view.dom.addEventListener("npe:layout", this.paint);
    context.events.addEventListener(duotonePaletteChanged, this.paintFilter);
    if (definition.name === "core/post-featured-image") context.events.addEventListener("npe:featured-media", this.featuredChanged);
    if (definition.name === "core/post-featured-image") context.media.changes?.addEventListener("change", this.featuredChanged);
    this.paint();
  }
  private live() {
    const pos = this.getPos();
    if (pos === undefined || this.view.isDestroyed) return null;
    const node = this.view.state.doc.nodeAt(pos);
    return node?.type === this.node.type && node.attrs.id === this.node.attrs.id ? { pos, node } : null;
  }
  private focus() {
    const live = this.live();
    if (live) this.view.dispatch(this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, live.pos)).setMeta("addToHistory", false));
  }
  private canEditSlot(): boolean {
    const live = this.live();
    return !!(live && this.attribute && this.view.editable && !bindingsOf(live.node)[this.attribute] &&
      blockEditingMode(this.view.state, live.pos) !== "disabled");
  }
  private write() {
    const live = this.live(), attribute = this.attribute;
    if (!live || !attribute || !this.editor || !this.canEditSlot()) return;
    const value = serializeInline(this.editor.view.state.schema, this.editor.view.state.doc.content);
    if (value === live.node.attrs[attribute]) return;
    const tr = this.view.state.tr.setNodeAttribute(live.pos, attribute, value);
    this.view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, live.pos)));
  }
  /** 每次输入重新核对实际节点、宿主和服务端身份，循环选择不能沿用旧证明。 */
  private canEditEntity(): boolean {
    const live = this.live(), state = this.context.postText?.get(), field = this.field;
    if (!live || this.destroyed || !this.view.editable || !state || !field || bindingsOf(live.node)[field] ||
      !state[field === "title" ? "editableTitle" : "editableExcerpt"]) return false;
    const ctx = this.context.plugins?.preview.getContext?.() ?? this.context.plugins?.host;
    if (ctx?.contentId !== state.contentId || ctx?.contentType !== state.contentType) return false;
    const resolved = this.view.state.doc.resolve(live.pos);
    for (let depth = 1; depth <= resolved.depth; depth++) {
      const ancestor = resolved.node(depth);
      if (ancestor.type.name === nodeName("core/query")) return false;
      if (state.contentId === null) {
        const definition = [...this.codec.definitions.values()].find(item => nodeName(item.name) === ancestor.type.name);
        if (ancestor.attrs.contentId != null || ancestor.attrs.contentType != null ||
          definition?.providesContext?.some(name => name === "contentId" || name === "contentType")) return false;
      }
    }
    if (state.contentId === null) return !queryContext(this.view.state, live.pos);
    return this.identity?.id === state.contentId && this.identity.type === state.contentType;
  }
  private entityText(): string {
    const raw = this.field && this.context.postText?.get()?.[this.field];
    if (this.field === "title") return raw || "";
    if (!raw) return this.excerptSource;
    // 摘要是无格式 RichText；历史仍保留宿主原始值，显示不回写规范化结果。
    const template = document.createElement("template"); template.innerHTML = raw;
    template.content.querySelectorAll("br").forEach(br => br.replaceWith("\n"));
    return template.content.textContent ?? "";
  }
  private writeEntity() {
    if (!this.canEditEntity() || !this.entityEditor || !this.field) return;
    const value = this.entityEditor.view.state.doc.textBetween(0, this.entityEditor.view.state.doc.content.size, "\n", "\n");
    if (value === this.entityText()) return;
    const stored = this.field === "excerpt"
      ? serializeInline(this.entityEditor.view.state.schema, this.entityEditor.view.state.doc.content)
      : value;
    editPostText(this.view, this.context.postText, this.field, stored);
  }
  private attachEntity() {
    if (!this.entityEditor || !this.entityTarget) return;
    const selected = this.view.state.selection instanceof NodeSelection && this.view.state.selection.node.attrs.id === this.node.attrs.id;
    const show = this.canEditEntity() && (this.field === "title" || selected);
    this.entityEditor.update(this.node);
    this.entitySlot.setAttribute("aria-readonly", String(!this.canEditEntity()));
    this.entityTarget.hidden = show;
    if (show && this.entitySlot.parentElement !== this.entityTarget.parentElement) this.entityTarget.after(this.entitySlot);
    this.entitySlot.hidden = !show;
  }
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node; this.paint(); return true;
  }
  selectNode() { this.paint(); }
  deselectNode() { this.paint(); }
  stopEvent() { return true; }
  ignoreMutation() { return true; }
  private readonly paint = () => {
    if (this.destroyed) return;
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    const selected = this.view.state.selection instanceof NodeSelection && this.view.state.selection.node.attrs.id === this.node.attrs.id;
    this.dom.className = `npe-post-leaf np-${this.definition.name.slice(5)} ${attrs.class ?? ""}`;
    this.dom.classList.toggle("ProseMirror-selectednode", selected);
    this.dom.id = attrs.id ?? "";
    this.dom.style.cssText = `${attrs.style ?? ""};${canvasTypographyStyle(this.definition, this.node.attrs) ?? ""}`;
    if (this.field === "title") {
      const margins = spacingAttrs(this.definition, this.node.attrs, true).style?.split(";") ?? [];
      for (const side of ["top", "bottom"])
        if (margins.some(value => value.startsWith(`margin-${side}:`)))
          this.dom.style.setProperty(`--npe-query-title-margin-${side}`, "0px");
    }
    this.dom.style.textAlign = this.node.attrs.textAlign ?? "";
    this.editor?.update(this.node);
    this.paintPrefix();
    if (this.attribute !== "moreText") this.slot.hidden = !selected && !this.node.attrs[this.attribute ?? ""];
    this.slot.setAttribute("aria-readonly", String(!this.canEditSlot()));
    if (this.attribute === "moreText") this.paintExcerptSlot();
    const client = this.context.plugins?.preview;
    const ctx = client?.getContext?.() ?? this.context.plugins?.host;
    const query = queryContext(this.view.state, this.getPos());
    const raw = blockOf(this.codec, this.node);
    const block = query ? queryPreviewBlock(this.codec, query, raw) : raw;
    const indices = querySelectionPath(query);
    const selectionKey = JSON.stringify(indices);
    const switched = !!query && this.querySelectionKey !== selectionKey;
    this.querySelectionKey = selectionKey;
    const stableRaw = { ...raw, attrs: { ...raw.attrs, ...(this.attribute ? { [this.attribute]: "" } : {}) } };
    const stableBlock = query ? queryPreviewBlock(this.codec, query, stableRaw) : stableRaw;
    const draft = ctx && "draft" in ctx ? ctx.draft : undefined;
    const currentFeatured = this.definition.name === "core/post-featured-image" && !query;
    const usesDraftBody = (this.field === "excerpt" && !draft?.excerpt) ||
      (currentFeatured && raw.attrs?.useFirstImageFromPost === true);
    const key = JSON.stringify([previewKey(stableBlock), indices, ctx?.contentId, ctx?.contentType,
      ctx && "contentVersion" in ctx ? ctx.contentVersion : undefined, draft?.title, draft?.excerpt,
      this.definition.name === "core/post-author" || this.definition.name === "core/post-author-name" ? draft?.authorId : undefined,
      usesDraftBody ? draft?.body : undefined,
      raw.bindings && Object.keys(raw.bindings).length ? draft?.fields : undefined,
      currentFeatured ? [this.context.featuredImage?.(), this.context.featuredMediaId?.(), draft?.featuredMediaId, draft?.featuredImageUrl, draft?.featuredImageAlt] : undefined]);
    const identityKey = JSON.stringify([previewKey(stableBlock), indices, ctx?.contentId, ctx?.contentType]);
    if (identityKey !== this.identityKey) { this.identityKey = identityKey; this.identity = null; this.excerptSource = ""; }
    this.attachEntity();
    this.paintFilter();
    if (key === this.key) return;
    const first = !this.key;
    this.key = key;
    this.controller?.abort(); clearTimeout(this.timer);
    if (first) this.placeholder();
    // 作者归档可由服务端上下文解析；其他叶没有文章上下文时只显示原生名称。
    if (!client || (!query && !(ctx?.contentId && ctx.contentType) && !["core/post-author", "core/post-author-name"].includes(this.definition.name))) { this.placeholder(); return; }
    const dependency =
      usesDraftBody || (raw.bindings && Object.keys(raw.bindings).length > 0) ? "full" : "meta";
    const controller = new AbortController(); this.controller = controller;
    const run = () => { void client.render(block, controller.signal, undefined, undefined, dependency).then(result => {
      const apply = () => {
        if (controller.signal.aborted || this.destroyed || !this.live() || key !== this.key) return;
        // 输入法期间保持原 DOM；回包只在组合输入结束后应用。
        if (this.entityEditor?.view.composing || this.editor?.view.composing) { this.timer = setTimeout(apply, 50); return; }
        const activeEditor = this.entitySlot.contains(document.activeElement) ? this.entityEditor?.view
          : this.slot.contains(document.activeElement) ? this.editor?.view : undefined;
        let html = result.html;
        if (query) {
          html = queryContextItem(html, query)?.innerHTML ?? "";
        }
        const template = document.createElement("template"); template.innerHTML = html;
        const root = template.content.querySelector<HTMLElement>(`.np-${this.definition.name.slice(5)}`);
        if (!root) { this.placeholder(); return; }
        if (this.definition.name === "core/post-featured-image" && !root.querySelector("img")) {
          this.placeholder(); return;
        }
        const id = Number(root.dataset.npPostId), type = root.dataset.npPostType;
        this.identity = root.hasAttribute("data-np-post-id") && Number.isFinite(id) && type ? { id, type } : null;
        this.excerptSource = root.dataset.npExcerptSource ?? "";
        // 预览只接受显示标签；链接地址复用画布的安全地址规则。
        const img = this.filterImage(root);
        const filter = img && safePreviewDuotone(img);
        for (const element of Array.from(root.querySelectorAll("*"))) {
          if (filter?.contains(element)) continue;
          if (!["A", "IMG", "SPAN", "DIV", "P", "STRONG", "EM", "S", "MARK", "BR"].includes(element.tagName)) { element.remove(); continue; }
          for (const attr of Array.from(element.attributes))
            if (attr.name.startsWith("on") || attr.name === "srcdoc" || ((attr.name === "href" || attr.name === "src") && !safeAddress(attr.value, true))) element.removeAttribute(attr.name);
        }
        this.styles.textContent = result.styles?.join("\n") ?? "";
        this.placeFeaturedMediaTools(this.dom);
        if (this.field === "excerpt") {
          // 保留「阅读更多」的输入 DOM，摘要预览更新时焦点仍留在原处。
          for (const child of Array.from(this.body.childNodes))
            if (child !== this.slot && child !== this.excerptLine && child !== this.excerptGap) child.remove();
        } else this.body.replaceChildren();
        this.entityTarget = undefined;
        if (this.definition.name === "core/post-title") {
          const level = Number(this.node.attrs.level);
          const heading = document.createElement(level >= 1 && level <= 6 ? `h${level}` : "p");
          const content = document.createElement("span");
          content.append(...Array.from(root.childNodes));
          if (!content.textContent) content.textContent = __("PostLeafSettings.NoTitle");
          const link = content.querySelector<HTMLElement>("a");
          this.entityTarget = document.createElement("span");
          this.entityTarget.append(...Array.from((link ?? content).childNodes));
          (link ?? content).append(this.entityTarget);
          heading.append(content);
          // 显式文字外观从区块根继承，未设置时仍使用当前标题级别的默认字形。
          for (const name of ["font-family", "font-size", "font-weight", "font-style", "line-height", "letter-spacing", "text-transform", "text-decoration"])
            if (this.dom.style.getPropertyValue(name)) heading.style.setProperty(name, "inherit");
          if (this.dom.classList.contains("has-text-color")) heading.style.color = "inherit";
          this.body.append(heading);
        } else {
          if (this.field === "excerpt") {
            const excerpt = root.querySelector<HTMLElement>(".np-post-excerpt__excerpt");
            if (excerpt) {
              // 摘要编辑器只接收文章文字；链接和空白由单独的画布槽接管。
              excerpt.querySelector(".np-post-excerpt__more-link")?.remove();
              const value = excerpt.textContent?.trimEnd() || __("PostLeafSettings.NoExcerpt");
              this.entityTarget = document.createElement("span");
              this.entityTarget.textContent = value;
              excerpt.replaceChildren(this.entityTarget);
              this.body.prepend(excerpt);
            }
          } else this.body.append(...Array.from(root.childNodes));
        }
        this.attachEntity(); this.attachSlot(); this.paintPrefix(); this.paintFilter();
        if (activeEditor?.editable && activeEditor.dom.isConnected) activeEditor.focus();
      };
      apply();
    }, () => { if (!controller.signal.aborted && !this.destroyed && this.live() && key === this.key) this.placeholder(); }); };
    if (first || switched) run(); else this.timer = setTimeout(run, PREVIEW_DEBOUNCE);
  };
  private placeholder() {
    this.identity = null; this.entityTarget = undefined; this.entitySlot.remove();
    this.styles.textContent = "";
    if (this.definition.name === "core/post-featured-image") {
      this.paintFeaturedPlaceholder();
      return;
    }
    const label = document.createElement("span"); label.className = "npe-post-leaf__placeholder";
    label.textContent = this.definition.title;
    this.body.replaceChildren(label);
    // 新草稿没有可请求的 ID，仍可编辑宿主已拥有的同类型文字字段。
    if (this.context.postText?.get()?.contentId === null && this.canEditEntity()) {
      const level = Number(this.node.attrs.level);
      const container = document.createElement(this.field === "title" && level >= 1 && level <= 6 ? `h${level}` : "p");
      if (this.field === "excerpt") container.className = "np-post-excerpt__excerpt";
      this.entityTarget = document.createElement("span"); container.append(this.entityTarget);
      this.body.replaceChildren(container); this.attachEntity();
    }
    this.attachSlot();
  }
  private paintFeaturedPlaceholder() {
    const frame = this.featuredPlaceholder ??= document.createElement("div");
    if (!frame.firstChild) {
      frame.className = "npe-post-featured-placeholder";
      const label = document.createElement("span");
      label.className = "npe-post-leaf__placeholder";
      label.textContent = this.definition.title;
      frame.append(label);
    }
    const { aspectRatio, width } = this.node.attrs;
    const height = imageDimension(this.node.attrs.height);
    frame.style.cssText = imageDimensionStyle({ aspectRatio, width, height }) ?? "";
    frame.toggleAttribute("data-npe-fixed-height", !!height && height !== "auto");
    for (const [name, value] of Object.entries(borderDeclarations(this.node.attrs))) frame.style.setProperty(name, value);
    const id = String(this.node.attrs.id);
    const existing = frame.querySelector(":scope > button");
    const canChoose = this.context.setFeaturedMediaId && this.context.media.canPick &&
      !this.context.featuredMediaId?.() && editableFeaturedBlock(this.view, id);
    if (!canChoose) existing?.remove();
    else if (!existing) {
      const button = document.createElement("button");
      button.className = "np-btn";
      button.type = "button";
      button.textContent = __("Content.SetFeaturedImage");
      button.addEventListener("mousedown", event => { event.preventDefault(); event.stopPropagation(); });
      button.addEventListener("click", () => {
        button.disabled = true;
        void chooseFeaturedMedia(this.context, () => !!editableFeaturedBlock(this.view, id))
          .catch(error => this.context.announce(error instanceof Error ? error.message : __("ImageReplace.Failed")))
          .finally(() => { button.disabled = false; });
      });
      frame.append(button);
    }
    // 首次预览返回空图时复用空位，保留正在操作的按钮和焦点。
    if (this.body.firstElementChild !== frame) this.body.replaceChildren(frame);
    this.placeFeaturedMediaTools(frame);
  }
  attachFeaturedMediaTools(tools: HTMLElement) {
    this.featuredMediaTools = tools;
    const frame = this.featuredPlaceholder;
    this.placeFeaturedMediaTools(frame?.parentElement === this.body ? frame : this.dom);
  }
  private placeFeaturedMediaTools(host: HTMLElement) {
    const tools = this.featuredMediaTools;
    if (tools && tools.parentElement !== host) host.appendChild(tools);
  }
  private readonly featuredChanged = () => { this.key = ""; this.paint(); };
  private attachSlot() {
    if (!this.attribute) return;
    if (this.attribute === "byline") {
      this.body.querySelector(".np-post-author__byline")?.remove();
      if (this.node.attrs.byline) this.body.querySelector(".np-post-author__prefix")?.remove();
      (this.body.querySelector(".np-post-author__content") ?? this.body).prepend(this.slot);
    } else this.paintExcerptSlot();
  }
  private paintExcerptSlot() {
    const excerpt = this.body.querySelector(".np-post-excerpt__excerpt");
    const inline = this.node.attrs.showMoreOnNewLine === false;
    const selection = this.view.state.selection;
    const selected = selection instanceof NodeSelection && selection.node.attrs.id === this.node.attrs.id;
    this.slot.hidden = !this.node.attrs.moreText && !(this.canEditSlot() && (excerpt || selected));
    excerpt?.classList.toggle("is-inline", inline);
    this.excerptLine.hidden = this.slot.hidden;
    if (inline) {
      this.excerptLine.remove();
      if (this.slot.parentNode !== this.body) this.body.append(this.slot);
      if (!this.slot.hidden && this.excerptGap.parentNode !== this.body) this.slot.before(this.excerptGap);
      if (this.slot.hidden) this.excerptGap.remove();
    } else {
      this.excerptGap.remove();
      if (this.slot.parentNode !== this.excerptLine) this.excerptLine.append(this.slot);
      if (this.excerptLine.parentNode !== this.body) this.body.append(this.excerptLine);
    }
  }
  private paintPrefix() {
    if (this.attribute !== "byline") return;
    const content = this.body.querySelector(".np-post-author__content");
    if (!content) return;
    const existing = content.querySelector(".np-post-author__prefix");
    if (this.node.attrs.byline || !this.node.attrs.prefix) { existing?.remove(); return; }
    if (!existing) {
      const prefix = document.createElement("span"); prefix.className = "np-post-author__prefix";
      prefix.textContent = String(this.node.attrs.prefix);
      content.querySelector(".np-post-author__name")?.before(prefix);
    }
  }
  private filterImage(root: ParentNode): HTMLImageElement | null {
    if (this.definition.name === "core/post-author")
      return root.querySelector<HTMLImageElement>(".np-post-author__avatar img");
    return this.definition.name === "core/post-featured-image" ? root.querySelector("img") : null;
  }
  private readonly paintFilter = () => {
    const img = this.filterImage(this.body);
    if (!img) return;
    const filter = imageDuotone(img, this.definition.name, this.node.attrs, this.context.events);
    if (filter) img.parentElement?.append(filter);
  };
  destroy() {
    this.destroyed = true; this.controller?.abort(); clearTimeout(this.timer); this.unsubscribe?.(); this.unsubscribeText?.(); this.editor?.destroy(); this.entityEditor?.destroy();
    this.view.dom.removeEventListener("npe:layout", this.paint);
    this.context.events.removeEventListener(duotonePaletteChanged, this.paintFilter);
    this.context.events.removeEventListener("npe:featured-media", this.featuredChanged);
    this.context.media.changes?.removeEventListener("change", this.featuredChanged);
  }
}

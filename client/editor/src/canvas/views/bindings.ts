/** 绑定区块的只读渲染；未绑定的行内内容仍交给 ProseMirror，服务端结果不写回正文。 */
import { __, PREVIEW_DEBOUNCE, previewKey } from "@netpress/editor-sdk";
import { DOMSerializer, type Node } from "prosemirror-model";
import { NodeSelection, TextSelection } from "prosemirror-state";
import type {
  EditorView,
  NodeView,
  NodeViewConstructor,
  ViewMutationRecord,
} from "prosemirror-view";
import { bindingsOf, boundContent, hasBindings } from "../../bindings/service";
import { BoundFieldText, formFieldText, type FieldTextPort } from "../../bindings/field-text";
import { FieldEdit } from "../../bindings/field-edits";
import type { QueryFieldTarget } from "../../bindings/query-field-drafts";
import { bindingControl, BINDING_CONTROL_READY } from "../../bindings/control";
import { consumedAttribute } from "../../schema/canvas";
import { imageSource } from "../../schema/schema";
import type { BlockDefinition } from "../../schema/definitions";
import { blockOf, type Codec } from "../../serialize/json";
import { queryContext, queryContextItem, queryItemId, queryPreviewBlock, querySelectionPath } from "../query";
import { el } from "./chrome";
import type { ViewContext } from "./types";
import { imagePlaceholder, imageEmptyCard } from "./image-placeholder";
import { attachImageResize } from "./image-resize";
import { BoundRichText, formRichField, type RichFieldPort } from "./bound-rich-text";
import { imageDimension } from "../../schema/dimensions";
import { imageEffects } from "../../schema/image-effects";
import { wrapperAttrs } from "../../schema/supports";
import { replaceImage, type ImageReplacement } from "../image-replace";
import { findById } from "../../serialize/ids";
import { blockEditingMode } from "../editing-mode";
import "./bindings.css";

/** 原生 PM 视图也要能在新增绑定时换成预览；未绑定时保留 schema 的 DOM 和编辑行为。 */
export function bindingView(
  original: NodeViewConstructor | undefined,
  context: ViewContext,
  codec: Codec,
  definition: BlockDefinition,
): NodeViewConstructor {
  const needsPreview = (node: Node) =>
    definition.name === "core/list-item" ? boundContent(node, definition) : hasBindings(node);
  return (node, view, getPos, decorations, innerDecorations) => {
    if (needsPreview(node) && context.plugins) {
      return new BoundBlockView(node, view, getPos, context, codec, definition);
    }
    let current = node;
    const native = (): NodeView => {
      const dom = DOMSerializer.renderSpec(document, node.type.spec.toDOM!(node));
      return {
        dom: dom.dom,
        ...(dom.contentDOM ? { contentDOM: dom.contentDOM } : {}),
        update(next) {
          if (!next.sameMarkup(current)) return false;
          current = next;
          return true;
        },
        // 自适应测量临时改写外壳样式；不能把这些测量记录重新解析成作者正文。
        ignoreMutation(record) {
          return (!dom.contentDOM && record.type !== "selection") || record.type === "attributes" && record.attributeName === "style"
            && record.target === dom.dom && definition.supports?.fitText === true
            && current.attrs.fitText === true;
        },
      };
    };
    const base = original?.(node, view, getPos, decorations, innerDecorations) ?? native();
    const update = base.update?.bind(base);
    base.update = (next, outer, inner) => {
      if (needsPreview(next) && context.plugins) return false;
      return update?.(next, outer, inner) ?? false;
    };
    return base;
  };
}

class BoundBlockView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM?: HTMLElement;
  private readonly listText?: HTMLElement;
  private node: Node;
  private key = "";
  private querySelectionKey = "";
  private controller: AbortController | null = null;
  private timer: ReturnType<typeof setTimeout> | null = null;
  private readonly styles = document.createElement("style");
  private pendingPaint: { fragment: DocumentFragment; styles: readonly string[] } | null = null;
  private readonly unsubscribe: (() => void) | undefined;
  private field: BoundFieldText | BoundRichText | undefined;
  private queryField: { key: string; previewKey: string } | undefined;
  private destroyed = false;
  private readonly bindingKey: string;
  private emptyObserver?: ResizeObserver;
  private stopImageResize: (() => void) | undefined;
  private imageClasses: string[] = [];
  private localImageEmpty: boolean | undefined;

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
    private readonly codec: Codec,
    private readonly definition: BlockDefinition,
  ) {
    this.node = node;
    this.bindingKey = JSON.stringify(bindingsOf(node));
    this.styles.dataset.npPreviewStyles = "";
    this.dom = el(definition.name === "core/list-item" ? "li" : definition.name === "core/image" ? "figure" : "div", "npe-bound-block");
    this.dom.dataset.block = definition.name;
    if (definition.name === "core/list-item") {
      this.listText = el("span", "npe-bound-list-text");
      this.listText.contentEditable = "false";
      // 首段只是持久化原文。内层列表留在 PM 的 contentDOM，预览刷新不会替换它。
      this.contentDOM = el("div", "npe-bound-list-children");
      this.dom.append(this.listText, this.contentDOM);
    } else {
      this.dom.contentEditable = "false";
    }
    if (boundContent(node, definition)) this.dom.dataset.bindingContent = "true";
    // 图片的说明、仅绑定链接的按钮文字仍可编辑；其他部分仅显示服务端结果。
    if (!boundContent(node, definition) && node.inlineContent) {
      this.contentDOM = el(definition.name === "core/image" ? "figcaption" : "span");
      this.contentDOM.contentEditable = "true";
      if (definition.name === "core/image") {
        this.contentDOM.className = "npe-caption";
        this.contentDOM.dataset.placeholder = __("VideoControls.AddCaption");
      }
    }
    const selectBlock = () => {
      const pos = this.getPos();
      if (pos === undefined || !view.editable || view.state.doc.nodeAt(pos) !== this.node) return;
      if (!(view.state.selection instanceof NodeSelection) || view.state.selection.from !== pos)
        view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
      view.focus();
    };
    this.dom.addEventListener("mousedown", (event) => {
      if (
        event.target instanceof Element &&
        event.target.closest(
          ".npe-image-empty-card button, .npe-image-empty-card input, .npe-image-empty-card form",
        )
      )
        return;
      // 只读外壳中的按钮文字和图片说明有独立的浏览器光标。点击时同步 PM，
      // 否则随即打开的侧栏仍会操作上一个区块。原生拖选和双击继续处理。
      const { selection } = view.state;
      const enteringText = this.listText
        ? selection instanceof NodeSelection &&
          selection.from === getPos() &&
          event.target instanceof Element &&
          !!event.target.closest("p")
        : this.node.inlineContent && selection.$from.parent !== this.node;
      if (
        enteringText &&
        event.button === 0 &&
        !event.shiftKey &&
        !event.ctrlKey &&
        !event.metaKey &&
        !event.altKey &&
        this.contentDOM?.contains(event.target as globalThis.Node)
      ) {
        const hit = view.posAtCoords({ left: event.clientX, top: event.clientY });
        const parent = hit && view.state.doc.resolve(hit.pos).parent;
        if (hit && parent?.inlineContent && (this.listText || parent === this.node))
          view.dispatch(
            view.state.tr
              .setSelection(TextSelection.create(view.state.doc, hit.pos))
              .setMeta("pointer", true),
          );
        return;
      }
      if (
        event.button !== 0 ||
        (event.target instanceof Element &&
          event.target.closest(".npe-image-empty-card") &&
          event.target.closest("button, input, textarea, select, a")) ||
        this.contentDOM?.contains(event.target as globalThis.Node) ||
        this.field?.dom.contains(event.target as globalThis.Node)
      )
        return;
      const pos = getPos();
      if (pos === undefined) return;
      event.preventDefault();
      if (this.field && event.target === this.field.dom.parentElement) {
        if (this.field instanceof BoundRichText) this.field.focus();
        else this.field.dom.focus();
        return;
      }
      selectBlock();
    });
    this.dom.addEventListener("click", (event) => {
      if (event.target instanceof Element && event.target.closest("a")) event.preventDefault();
      const field = this.field?.dom;
      if (field && event.target instanceof globalThis.Node &&
          field.contains(event.target) && field.isContentEditable && field.ownerDocument.activeElement !== field) {
        // 手机点空占位时，浏览器可能没有给可编辑行设置光标。
        if (this.field instanceof BoundRichText) this.field.focus();
        else {
          field.focus();
          field.ownerDocument.getSelection()?.collapse(field, field.childNodes.length);
        }
        return;
      }
      // 触屏点击图片时浏览器可直接发出 click，补齐与鼠标相同的区块选区。
      if (definition.name === "core/image" && event.target instanceof Element &&
          this.field?.dom !== this.dom.ownerDocument.activeElement &&
          !event.target.closest("button,input,textarea,select,form,figcaption,.npe-image-resize")) selectBlock();
    });
    // 服务端预览里的表单同样只供查看，不能从绑定视图提交或离开编辑器。
    this.dom.addEventListener("submit", (event) => event.preventDefault());
    this.paintFallback();
    this.view.dom.addEventListener("compositionend", this.afterComposition);
    this.view.dom.addEventListener(BINDING_CONTROL_READY, this.refreshField);
    context.bindingForm?.addEventListener("input", this.refreshField);
    context.bindingForm?.addEventListener("change", this.refreshField);
    this.unsubscribe = context.plugins?.preview.subscribe?.(() => {
      this.key = "";
      this.refresh();
    });
    this.refresh();
    // 构造 NodeView 时 EditorView.docView 尚未就绪，公共控件随后核对真实挂载目标。
    queueMicrotask(this.refreshField);
  }

  update(node: Node): boolean {
    if (
      node.type !== this.node.type ||
      !hasBindings(node) ||
      boundContent(node, this.definition) !== boundContent(this.node, this.definition) ||
      JSON.stringify(bindingsOf(node)) !== this.bindingKey
    )
      return false;
    this.node = node;
    this.refresh();
    return true;
  }

  ignoreMutation(record: ViewMutationRecord): boolean {
    if (this.field?.dom.contains(record.target)) return true;
    return record.type !== "selection" &&
      (record.type === "attributes" && record.target === this.contentDOM ||
        !this.contentDOM?.contains(record.target));
  }

  stopEvent(event: Event): boolean {
    if (event.target instanceof Element && event.target.closest(".npe-image-resize")) return true;
    if (event.target instanceof Element && event.target.closest(".npe-image-empty-card"))
      return true;
    if (event.target instanceof globalThis.Node && this.field?.dom.contains(event.target))
      return true;
    return event.target instanceof Element && !!event.target.closest(".npe-bound-block__error");
  }

  destroy(): void {
    this.stopImageResize?.();
    this.destroyed = true;
    this.emptyObserver?.disconnect();
    this.pendingPaint = null;
    this.field?.destroy();
    this.styles.remove();
    this.view.dom.removeEventListener("compositionend", this.afterComposition);
    this.view.dom.removeEventListener(BINDING_CONTROL_READY, this.refreshField);
    this.context.bindingForm?.removeEventListener("input", this.refreshField);
    this.context.bindingForm?.removeEventListener("change", this.refreshField);
    this.unsubscribe?.();
    this.controller?.abort();
    if (this.timer !== null) clearTimeout(this.timer);
  }

  private controlFor(attribute: string, queryOwner?: QueryFieldTarget) {
    return bindingControl(
      {
        view: this.view,
        codec: this.codec,
        plugins: this.context.plugins,
        bindingForm: this.context.bindingForm,
      },
      this.node,
      this.getPos,
      attribute,
      "edit",
      queryOwner,
    );
  }

  private paintFallback(): void {
    const serializer = DOMSerializer.fromSchema(this.codec.schema);
    const fragment = document.createDocumentFragment();
    if (this.listText) {
      const item = el("li");
      if (this.node.firstChild)
        item.append(serializer.serializeFragment(this.node.firstChild.content));
      fragment.append(item);
    } else {
      fragment.append(serializer.serializeNode(this.node));
    }
    this.paint(fragment);
  }

  private imageEmpty(node = this.node): boolean {
    const bindings = bindingsOf(node);
    return bindings.src
      ? this.controlFor("src")?.isCleared() === true
      : !bindings.media && !imageSource(node.attrs) && !node.attrs.media;
  }

  private prepareImage(fragment: DocumentFragment): void {
    this.emptyObserver?.disconnect();
    const figure = fragment.querySelector("figure") ?? el("figure");
    const img = figure.querySelector("img");
    const empty = this.imageEmpty() || img?.getAttribute("src") === "";
    const attrs = this.node.attrs;
    const wrapper = wrapperAttrs(this.definition, attrs);
    const width = imageDimension(attrs.width);
    this.dom.classList.remove(...this.imageClasses);
    this.imageClasses = [...new Set([
      ...figure.classList,
      ...(wrapper.class?.split(/\s+/).filter(Boolean) ?? []),
      ...(width || imageDimension(attrs.height) ? ["is-resized"] : []),
      "np-image",
    ])].filter((name) => name !== "npe-bound-block");
    this.dom.classList.add(...this.imageClasses);
    const id = figure.id || wrapper.id;
    if (id) this.dom.id = id;
    else this.dom.removeAttribute("id");
    this.dom.style.cssText = [wrapper.style, figure.getAttribute("style")].filter(Boolean).join(";");
    if (this.contentDOM) this.contentDOM.toggleAttribute("hidden", empty || attrs.isDecorative === true);
    if (empty) {
      const effects = imageEffects(attrs, this.definition);
      const render = (container: HTMLElement) => {
        const available = this.dom.getBoundingClientRect().width;
        const authored = width && width !== "auto" ? Number.parseFloat(width) : 0;
        const measured = authored ? (available ? Math.min(available, authored) : authored) : available || 200;
        const compact = measured < 160;
        this.dom.toggleAttribute("data-binding-image-compact", compact);
        this.dom.dataset.emptySize = compact ? "small" : measured < 480 ? "medium" : "large";
        const existing = container.querySelector(":scope > [data-npe-bound-image-placeholder]");
        if (existing?.getAttribute("data-npe-bound-image-placeholder") === String(compact)) return;
        const placeholder = compact ? imagePlaceholder(measured, attrs.height) : this.emptyCard();
        placeholder.setAttribute("data-npe-bound-image-placeholder", String(compact));
        placeholder.setAttribute("style", [placeholder.getAttribute("style"), effects.style, width && `width:${width}`].filter(Boolean).join(";"));
        if (existing) existing.replaceWith(placeholder);
        else if (container !== this.dom) container.replaceChildren(placeholder);
      };
      render(figure);
      if (typeof ResizeObserver !== "undefined") {
        this.emptyObserver = new ResizeObserver(() => {
          if (!this.destroyed) render(this.dom);
        });
        this.emptyObserver.observe(this.dom);
      }
      this.dom.dataset.bindingImageEmpty = "true";
    } else {
      delete this.dom.dataset.bindingImageEmpty;
      delete this.dom.dataset.bindingImageCompact;
      delete this.dom.dataset.emptySize;
      figure.querySelector(":scope > .np-image__enlarge")?.remove();
      const link = img?.closest("a");
      if (link) {
        link.setAttribute("aria-disabled", "true");
        link.tabIndex = -1;
        link.removeAttribute("target");
        link.removeAttribute("rel");
        link.removeAttribute("class");
      }
    }
    if (!fragment.contains(figure)) fragment.replaceChildren(figure);
  }

  private paint(fragment: DocumentFragment, styles: readonly string[] = []): void {
    const image = this.definition.name === "core/image";
    if (this.listText) {
      this.dom.querySelector(":scope > .npe-bound-block__error")?.remove();
      const item = fragment.querySelector("li");
      this.styles.textContent = styles.join("\n");
      if (this.field) {
        if (!this.listText.contains(this.field.dom)) this.listText.replaceChildren(this.field.dom);
      } else {
        // 查询预览也可能返回完整列表项，内层列表仅由下面的 PM 视图呈现。
        item?.querySelectorAll(":scope > ul, :scope > ol").forEach((list) => list.remove());
        this.listText.replaceChildren(...(item?.childNodes ?? fragment.childNodes));
      }
      if (styles.length) this.listText.prepend(this.styles);
      else this.styles.remove();
      this.listText.className = ["npe-bound-list-text", item?.className].filter(Boolean).join(" ");
      this.listText.style.cssText = item?.style.cssText ?? "";
      return;
    }
    if (this.contentDOM && this.view.composing) {
      this.pendingPaint = { fragment, styles };
      return;
    }
    if (!image && this.field && this.field.dom === this.dom.ownerDocument.activeElement) {
      // 挂载到新外壳会使浏览器丢失输入焦点与 IME；离开后再换最新预览。
      this.pendingPaint = { fragment, styles };
      this.field.dom.onblur = (event) => {
        if (this.field instanceof BoundRichText && event.relatedTarget instanceof Element &&
            event.relatedTarget.closest(".npe-quote-format-toolbar")) return;
        this.afterComposition();
      };
      return;
    }
    this.pendingPaint = null;
    if (image) this.prepareImage(fragment);
    let caption: HTMLElement | undefined;
    if (this.field) {
      const field = this.field.dom;
      let slot =
        this.definition.name === "core/image"
          ? fragment.querySelector("figcaption")
          : this.definition.name === "core/button"
            ? fragment.querySelector("a,button")
            : this.definition.name === "core/navigation-link"
              ? fragment.querySelector(".np-navigation-item__label")
              : fragment.firstElementChild;
      if (!slot && this.definition.name === "core/image" && fragment.querySelector("figure"))
        slot = fragment.querySelector("figure")!.appendChild(document.createElement("figcaption"));
      if (image && slot instanceof HTMLElement) {
        caption = field.parentElement ?? slot;
        caption.className = slot.className;
        caption.style.cssText = slot.style.cssText;
        caption.hidden = this.dom.dataset.bindingImageEmpty === "true" || this.node.attrs.isDecorative === true;
        if (caption === slot) caption.replaceChildren(field);
      } else {
        (slot ?? fragment).replaceChildren(field);
      }
    }
    const selection = this.dom.ownerDocument.getSelection();
    const saved =
      this.contentDOM &&
      selection?.anchorNode &&
      selection.focusNode &&
      this.contentDOM.contains(selection.anchorNode) &&
      this.contentDOM.contains(selection.focusNode)
        ? {
            anchor: selection.anchorNode,
            anchorOffset: selection.anchorOffset,
            focus: selection.focusNode,
            focusOffset: selection.focusOffset,
          }
        : null;
    if (this.contentDOM) {
      const slot =
        this.definition.name === "core/image"
          ? fragment.querySelector("figcaption")
          : this.definition.name === "core/button"
            ? fragment.querySelector("a,button")
            : this.definition.name === "core/navigation-link"
              ? fragment.querySelector(".np-navigation-item__label")
              : fragment.firstElementChild;
      if (slot && this.definition.name !== "core/image") slot.replaceChildren(this.contentDOM);
      else if (slot) slot.replaceWith(this.contentDOM);
      else (fragment.querySelector("figure") ?? fragment).append(this.contentDOM);
    }
    this.styles.textContent = styles.join("\n");
    this.stopImageResize?.();
    this.stopImageResize = undefined;
    const output = image ? Array.from(fragment.querySelector("figure")!.childNodes) : [fragment];
    const children = styles.length ? [this.styles, ...output] : output;
    const slot = caption ? children.findIndex((child) => child instanceof HTMLElement && child.localName === "figcaption") : -1;
    if (caption?.parentElement === this.dom && slot >= 0) {
      // 图注有自己的浏览器选区；预览刷新只换外壳中的其他节点。
      for (const child of Array.from(this.dom.childNodes)) {
        if (child !== caption) child.remove();
      }
      caption.before(...children.slice(0, slot));
      caption.after(...children.slice(slot + 1));
    } else {
      this.dom.replaceChildren(...children);
    }
    if (image) {
      const img = this.dom.querySelector<HTMLImageElement>("img");
      if (img) this.stopImageResize = attachImageResize(this.view, this.node, this.dom, img);
    }
    if (saved)
      selection!.setBaseAndExtent(saved.anchor, saved.anchorOffset, saved.focus, saved.focusOffset);
  }

  private emptyCard(): HTMLElement {
    const id = String(this.node.attrs.id),
      signature = JSON.stringify(bindingsOf(this.node));
    const current = () => {
      const live = findById(this.view.state.doc, id);
      return (
        !this.destroyed &&
        this.view.editable &&
        live &&
        JSON.stringify(bindingsOf(live.node)) === signature &&
        this.imageEmpty(live.node) &&
        (!bindingsOf(live.node).src || this.controlFor("src")?.editable())
      );
    };
    const apply = (value: ImageReplacement) =>
      !!current() &&
      replaceImage(id, value, {
        view: this.view,
        codec: this.codec,
        plugins: this.context.plugins,
        bindingForm: this.context.bindingForm,
      })(this.view.state, this.view.dispatch, this.view);
    const choose = async (file?: File) => {
      if (!current()) return;
      try {
        const item = file
          ? await this.context.media.upload(file)
          : (await this.context.media.pick({ mime: "image/" }))?.[0];
        if (item && item.mimeType.startsWith("image/") && current()) apply({ kind: "media", item });
      } catch {
        if (!this.destroyed) this.context.announce(__("ImageReplace.Failed"));
      }
    };
    const input = document.createElement("input");
    input.type = "file";
    input.accept = "image/*";
    input.hidden = true;
    input.onchange = () => {
      const file = input.files?.[0];
      input.value = "";
      if (file) void choose(file);
    };
    const editable = !!current();
    const card = imageEmptyCard({
      height: this.node.attrs.height,
      pick: editable && this.context.media.canPick ? () => void choose() : undefined,
      upload: editable && this.context.media.canUpload ? () => input.click() : undefined,
      url: editable
        ? (url) => apply({ kind: "url", url, size: this.context.media.defaultImageSize ?? "large" })
        : undefined,
    });
    card.append(input);
    return card;
  }

  private readonly afterComposition = () => {
    queueMicrotask(() => {
      if (this.destroyed) return;
      if (this.field instanceof BoundRichText &&
          this.dom.ownerDocument.activeElement?.closest(".npe-quote-format-toolbar")) return;
      const pending = this.pendingPaint;
      this.pendingPaint = null;
      if (pending) this.paint(pending.fragment, pending.styles);
    });
  };

  private readonly refreshField = () => {
    if (this.destroyed) return;
    if (this.queryField) {
      this.field?.sync(this.node);
      return;
    }
    if (this.definition.name === "core/image") {
      const cleared = this.imageEmpty();
      const previous = this.localImageEmpty;
      this.localImageEmpty = cleared;
      if (cleared !== (previous ?? false)) {
        this.key = "";
        this.paintFallback();
        // 来源恢复时重新请求预览；明确清空期间不显示服务器旧值或区块原始回退。
        if (!cleared)
          queueMicrotask(() => {
            if (!this.destroyed) this.refresh();
          });
      }
    }
    const attribute = consumedAttribute(this.definition) ?? this.definition.content.attribute;
    const binding = attribute ? bindingsOf(this.node)[attribute] : undefined;
    const source = attribute ? this.controlFor(attribute) : undefined;
    const value = source?.read();
    // 旧只读元框仍使用服务端预览；按钮和自定义来源提供本地只读镜像。
    const project =
      source &&
      (source.richTextKey || value !== undefined) &&
      (binding?.source !== "core/field" ||
        this.definition.name === "core/button" ||
        source.editable());
    if (!project) {
      if (this.field) {
        this.field.destroy();
        this.field = undefined;
        this.paintFallback();
      }
      return;
    }
    if (this.field) {
      this.field.sync(this.node);
      return;
    }
    const key =
      binding!.source === "core/field" && typeof binding!.args?.key === "string"
        ? binding!.args.key
        : binding!.source;
    this.field = source.richTextKey ? new BoundRichText(
      this.view, this.node, this.getPos, formRichField(this.context.bindingForm!, key, source), attribute!, this.definition.title,
    ) : new BoundFieldText(
      this.view,
      this.getPos,
      formFieldText(
        this.context.bindingForm!, key, source,
        this.definition.name === "core/image"
          ? { label: __("ImageDialog.Caption"), placeholder: __("VideoControls.AddCaption") }
          : undefined,
      ),
      () => !this.destroyed && this.view.editable,
    );
    if (binding!.source !== "core/field") this.field.dom.dataset.npBoundSource = binding!.source;
    this.paintFallback();
    this.key = "";
    this.refresh();
  };

  private clearQueryField() {
    if (!this.queryField) return;
    this.queryField = undefined;
    this.field?.destroy();
    this.field = undefined;
    this.paintFallback();
  }

  private attachQueryField(item: HTMLElement | undefined, previewKey: string, fallback: Element | null) {
    const drafts = this.context.queryFieldDrafts;
    if (!drafts) return;
    const binding = bindingsOf(this.node).text;
    const target = item && queryFieldTarget(item);
    if (!target || binding?.source !== "core/field" || binding.args?.key !== target.name) {
      this.clearQueryField();
      return;
    }
    const key = drafts.seed(target);
    if (this.queryField?.key === key && this.queryField.previewKey === previewKey) return;
    this.clearQueryField();
    const host = this.context.plugins?.host;
    const sameOwner = host?.contentId === target.id && host.contentType === target.type;
    const form = this.context.bindingForm;
    const source = sameOwner ? this.controlFor("text", target) : undefined;
    if (sameOwner && (!form || !source?.editable())) return;
    this.queryField = { key, previewKey };
    const canEdit = () => {
      const pos = this.getPos();
      return !this.destroyed && this.view.editable && this.queryField?.previewKey === previewKey &&
        pos !== undefined && this.view.state.doc.nodeAt(pos) === this.node &&
        blockEditingMode(this.view.state, pos) !== "disabled";
    };
    const fallbackValue = (target.richText ? fallback?.innerHTML : fallback?.textContent) ?? "";
    const draftPort: FieldTextPort = {
      key: target.name,
      label: target.label,
      multiline: target.multiline,
      read: () => drafts.read(key) ?? fallbackValue,
      editable: canEdit,
      steps(value) {
        const before = drafts.read(key);
        return before === value ? [] : [new FieldEdit(key, before, value, "queryField")];
      },
      subscribe: (update) => drafts.subscribe(key, update),
    };
    if (target.richText) {
      const port: RichFieldPort = form && source ? formRichField(form, target.name, source) : {
        ...draftPort,
        stage(tr, value) {
          if (!canEdit()) return false;
          for (const step of draftPort.steps(value) ?? []) tr.step(step);
          return true;
        },
      };
      this.field = new BoundRichText(this.view, this.node, this.getPos, {
        ...port, editable: () => canEdit() && port.editable(),
      }, "text", this.definition.title);
    } else {
      this.field = new BoundFieldText(this.view, this.getPos, form && source ? formFieldText(form, target.name, source) : draftPort, canEdit);
    }
  }

  private refresh(): void {
    if (this.destroyed) return;
    this.refreshField();
    const client = this.context.plugins!.preview;
    const query = queryContext(this.view.state, this.getPos());
    const previewNode =
      this.listText && this.node.firstChild
        ? this.node.cut(0, this.node.firstChild.nodeSize)
        : this.node;
    const raw = blockOf(this.codec, previewNode);
    const block = query ? queryPreviewBlock(this.codec, query, raw) : raw;
    const selectionKey = JSON.stringify(querySelectionPath(query));
    const switched = !!query && this.querySelectionKey !== selectionKey;
    this.querySelectionKey = selectionKey;
    const key = JSON.stringify([previewKey(block), selectionKey]);
    if (this.key === key) return;
    if (this.queryField?.previewKey !== key) this.clearQueryField();
    const first = this.key === "";
    this.key = key;
    this.pendingPaint = null;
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
          const item = query ? queryContextItem(result.html, query) : undefined;
          const html = query ? item?.innerHTML ?? "" : result.html;
          const template = document.createElement("template");
          // 服务端行尾换行属于 HTML 排版；画布继承 pre-wrap，不能让它多占一行。
          template.innerHTML = html.trim();
          this.attachQueryField(item, key, template.content.firstElementChild);
          const binding = bindingsOf(this.node).text;
          const slot = template.content.firstElementChild;
          if (binding?.source === "core/content" && binding.args?.key === "format" && slot?.matches(":empty")) {
            const placeholder = el("span", "npe-bound-block__format-placeholder");
            placeholder.textContent = __("BlockBindingRegistry.PostFormatName");
            slot.appendChild(placeholder);
          }
          this.paint(template.content, result.styles);
        },
        () => {
          if (controller.signal.aborted) return;
          this.dom.removeAttribute("aria-busy");
          this.dom.querySelector(":scope > .npe-bound-block__error")?.remove();
          const error = el("div", "npe-preview npe-preview--error npe-bound-block__error");
          error.setAttribute("role", "alert");
          error.append(document.createTextNode(__("Preview.PreviewFailed")));
          const retry = el("button", "np-btn np-btn--sm", __("Preview.Retry"));
          retry.type = "button";
          retry.onclick = () => {
            error.remove();
            this.key = "";
            this.refresh();
          };
          error.append(retry);
          this.dom.append(error);
        },
      );
    };
    if (first || switched) run();
    else this.timer = setTimeout(run, PREVIEW_DEBOUNCE);
  }
}

function queryFieldTarget(item: HTMLElement): QueryFieldTarget | undefined {
  const data = item.dataset;
  const id = Number(queryItemId(item, "core/post-template")?.slice("post-".length));
  const version = Number(data.npQueryFieldVersion);
  if (!data.npQueryField || !data.npQueryFieldType || !Number.isSafeInteger(id) || id < 1 ||
    !Number.isSafeInteger(version) || version < 0) return;
  return {
    id, version, type: data.npQueryFieldType, name: data.npQueryField,
    title: data.npQueryFieldOwnerTitle ?? "", typeLabel: data.npQueryFieldTypeLabel || data.npQueryFieldType,
    label: data.npQueryFieldLabel || data.npQueryField,
    multiline: data.npQueryFieldMultiline === "true",
    richText: data.npQueryFieldRichtext === "true",
    value: data.npQueryFieldValue ?? null,
  };
}

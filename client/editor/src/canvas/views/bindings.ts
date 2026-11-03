/** 绑定区块的只读渲染；未绑定的行内内容仍交给 ProseMirror，服务端结果不写回正文。 */
import { __, PREVIEW_DEBOUNCE, previewKey, type BindingEditorContext } from "@netpress/editor-sdk";
import { DOMSerializer, type Node } from "prosemirror-model";
import { NodeSelection, TextSelection } from "prosemirror-state";
import type {
  EditorView,
  NodeView,
  NodeViewConstructor,
  ViewMutationRecord,
} from "prosemirror-view";
import { bindingsOf, boundContent, hasBindings } from "../../bindings/service";
import { BoundFieldText } from "../../bindings/field-text";
import { readableTextField, textField } from "../../bindings/field-edits";
import { customTextSource } from "../../bindings/custom-text";
import { consumedAttribute } from "../../schema/canvas";
import type { BlockDefinition } from "../../schema/definitions";
import { blockOf, type Codec } from "../../serialize/json";
import { queryContext, queryContextItems, queryPreviewBlock } from "../query";
import { el } from "./chrome";
import type { ViewContext } from "./types";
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
  private controller: AbortController | null = null;
  private timer: ReturnType<typeof setTimeout> | null = null;
  private readonly styles = document.createElement("style");
  private pendingPaint: { fragment: DocumentFragment; styles: readonly string[] } | null = null;
  private readonly unsubscribe: (() => void) | undefined;
  private field: BoundFieldText | undefined;
  private destroyed = false;
  private readonly bindingKey: string;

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
    this.dom = el(definition.name === "core/list-item" ? "li" : "div", "npe-bound-block");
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
    const fieldKey = this.writableKey(node);
    if (fieldKey && context.bindingForm)
      this.field = new BoundFieldText(
        view,
        getPos,
        context.bindingForm,
        fieldKey,
        () => this.writableKey(this.node) === fieldKey,
      );
    if (boundContent(node, definition)) this.dom.dataset.bindingContent = "true";
    // 图片的说明、仅绑定链接的按钮文字仍可编辑；其他部分仅显示服务端结果。
    if (!boundContent(node, definition) && node.inlineContent) {
      this.contentDOM = el(definition.name === "core/image" ? "figcaption" : "span");
      this.contentDOM.contentEditable = "true";
      if (definition.name === "core/image") this.contentDOM.className = "npe-caption";
    }
    this.dom.addEventListener("mousedown", (event) => {
      // 选中的父项带有 draggable。Chrome 可能在首个 beforeinput 时仍保留整项选区。
      // 点击内层文字时先定位实际光标，再由浏览器继续处理拖选与双击。
      if (
        this.listText &&
        event.button === 0 &&
        !event.shiftKey &&
        this.view.state.selection instanceof NodeSelection &&
        this.view.state.selection.from === getPos() &&
        event.target instanceof Element &&
        event.target.closest("p") &&
        this.contentDOM?.contains(event.target)
      ) {
        const hit = view.posAtCoords({ left: event.clientX, top: event.clientY });
        if (hit && view.state.doc.resolve(hit.pos).parent.inlineContent)
          view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, hit.pos)));
        return;
      }
      if (
        event.button !== 0 ||
        this.contentDOM?.contains(event.target as globalThis.Node) ||
        this.field?.dom.contains(event.target as globalThis.Node)
      )
        return;
      const pos = getPos();
      if (pos === undefined) return;
      event.preventDefault();
      if (this.field && event.target === this.field.dom.parentElement) {
        this.field.dom.focus();
        return;
      }
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
      view.focus();
    });
    this.dom.addEventListener("click", (event) => {
      if (event.target instanceof Element && event.target.closest("a")) event.preventDefault();
    });
    this.paintFallback();
    this.view.dom.addEventListener("compositionend", this.afterComposition);
    this.unsubscribe = context.plugins?.preview.subscribe?.(() => {
      this.key = "";
      this.refresh();
    });
    this.refresh();
    this.loadCustomText();
  }

  update(node: Node): boolean {
    if (
      node.type !== this.node.type ||
      !hasBindings(node) ||
      boundContent(node, this.definition) !== boundContent(this.node, this.definition) ||
      JSON.stringify(bindingsOf(node)) !== this.bindingKey ||
      (!this.field?.dom.dataset.npBoundSource && this.field?.key !== this.writableKey(node)) ||
      (this.field?.dom.dataset.npBoundSource && !this.isCurrentArticle())
    )
      return false;
    this.node = node;
    this.field?.sync();
    this.refresh();
    return true;
  }

  ignoreMutation(record: ViewMutationRecord): boolean {
    if (this.field?.dom.contains(record.target)) return true;
    return record.type !== "selection" && !this.contentDOM?.contains(record.target);
  }

  stopEvent(event: Event): boolean {
    if (event.target instanceof globalThis.Node && this.field?.dom.contains(event.target))
      return true;
    return event.target instanceof Element && !!event.target.closest(".npe-bound-block__error");
  }

  destroy(): void {
    this.destroyed = true;
    this.pendingPaint = null;
    this.field?.destroy();
    this.styles.remove();
    this.view.dom.removeEventListener("compositionend", this.afterComposition);
    this.unsubscribe?.();
    this.controller?.abort();
    if (this.timer !== null) clearTimeout(this.timer);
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

  private paint(fragment: DocumentFragment, styles: readonly string[] = []): void {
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
    if (this.field) {
      const field = this.field.dom;
      if (field === field.ownerDocument.activeElement) {
        // 挂载到新外壳会使浏览器丢失输入焦点与 IME；离开后再换最新预览。
        this.pendingPaint = { fragment, styles };
        field.onblur = this.afterComposition;
        return;
      }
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
      (slot ?? fragment).replaceChildren(field);
    }
    if (this.contentDOM && this.view.composing) {
      this.pendingPaint = { fragment, styles };
      return;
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
    this.dom.replaceChildren(...(styles.length ? [this.styles, fragment] : [fragment]));
    if (saved)
      selection!.setBaseAndExtent(saved.anchor, saved.anchorOffset, saved.focus, saved.focusOffset);
  }

  private readonly afterComposition = () => {
    queueMicrotask(() => {
      if (this.destroyed) return;
      const pending = this.pendingPaint;
      this.pendingPaint = null;
      if (pending) this.paint(pending.fragment, pending.styles);
    });
  };

  private isCurrentArticle(): boolean {
    const plugins = this.context.plugins;
    const pos = this.getPos();
    if (
      this.destroyed ||
      !plugins ||
      !this.context.bindingForm ||
      pos === undefined ||
      pos < 0 ||
      pos > this.view.state.doc.content.size ||
      queryContext(this.view.state, pos)
    )
      return false;
    const host = plugins.host;
    const preview = plugins.preview.getContext?.();
    // 模板、其它文章的预览不可读取当前表单的字段。
    return (
      !!host.contentType &&
      (preview?.contentId == null || preview.contentId === host.contentId) &&
      (preview?.contentType == null || preview.contentType === host.contentType)
    );
  }

  private customContext(): BindingEditorContext | undefined {
    if (!this.isCurrentArticle()) return;
    const host = this.context.plugins!.host;
    const form = this.context.bindingForm!;
    const attribute = consumedAttribute(this.definition) ?? this.definition.content.attribute;
    const binding = attribute && bindingsOf(this.node)[attribute];
    if (!attribute || !binding) return;
    return {
      block: blockOf(this.codec, this.node),
      attribute,
      binding,
      contentId: host.contentId ?? null,
      contentType: host.contentType!,
      getField: (key) =>
        typeof key === "string" && this.isCurrentArticle()
          ? readableTextField(form, key)?.value
          : undefined,
    };
  }

  private loadCustomText(): void {
    if (!["core/paragraph", "core/heading", "core/list-item"].includes(this.definition.name))
      return;
    const current = this.customContext();
    if (!current || current.binding.source.startsWith("core/")) return;
    let pending;
    try {
      pending = this.context.plugins?.bindingModules?.load(current.binding.source);
    } catch {
      return;
    }
    void pending
      ?.then((editor) => {
        if (!editor || !this.isCurrentArticle()) return;
        const source = customTextSource(editor, () =>
          this.destroyed ? undefined : this.customContext(),
        );
        if (source.read() === undefined) return;
        this.field = new BoundFieldText(
          this.view,
          this.getPos,
          this.context.bindingForm!,
          current.binding.source,
          () => this.view.editable && this.isCurrentArticle(),
          source,
        );
        this.field.dom.dataset.npBoundSource = current.binding.source;
        this.paintFallback();
        this.key = "";
        this.refresh();
      })
      .catch(() => {
        /* 加载失败保留服务端只读预览。 */
      });
  }

  private writableKey(node: Node): string | undefined {
    if (
      !this.context.bindingForm ||
      !this.view.editable ||
      queryContext(this.view.state, this.getPos())
    )
      return;
    const attribute = consumedAttribute(this.definition) ?? this.definition.content.attribute;
    const binding = attribute && bindingsOf(node)[attribute];
    const key = binding && binding.source === "core/field" && binding.args?.key;
    return typeof key === "string" && textField(this.context.bindingForm, key) ? key : undefined;
  }

  private refresh(): void {
    if (this.destroyed) return;
    if (this.field?.dom.dataset.npBoundSource && !this.isCurrentArticle()) {
      this.field.destroy();
      this.field = undefined;
      this.paintFallback();
    }
    this.field?.sync();
    const client = this.context.plugins!.preview;
    const query = queryContext(this.view.state, this.getPos());
    const previewNode =
      this.listText && this.node.firstChild
        ? this.node.cut(0, this.node.firstChild.nodeSize)
        : this.node;
    const raw = blockOf(this.codec, previewNode);
    const block = query ? queryPreviewBlock(this.codec, query, raw) : raw;
    const indexes: number[] = [];
    for (let current = query; current; current = current.parent) indexes.push(current.index);
    const key = `${previewKey(block)}:${indexes.join(",")}`;
    if (this.key === key) return;
    const first = this.key === "";
    this.key = key;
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
          const items = query ? queryContextItems(result.html, query) : null;
          const html = items
            ? (items[Math.min(query!.index, items.length - 1)]?.innerHTML ?? "")
            : result.html;
          const template = document.createElement("template");
          // 服务端行尾换行属于 HTML 排版；画布继承 pre-wrap，不能让它多占一行。
          template.innerHTML = html.trim();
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
    if (first) run();
    else this.timer = setTimeout(run, PREVIEW_DEBOUNCE);
  }
}

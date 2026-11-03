/** 绑定区块的只读渲染；未绑定的行内内容仍交给 ProseMirror，服务端结果不写回正文。 */
import { __, PREVIEW_DEBOUNCE, previewKey } from "@netpress/editor-sdk";
import { DOMSerializer, type Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type {
  EditorView,
  NodeView,
  NodeViewConstructor,
  ViewMutationRecord,
} from "prosemirror-view";
import { bindingsOf, boundContent, hasBindings } from "../../bindings/service";
import { BoundFieldText } from "../../bindings/field-text";
import { textField } from "../../bindings/field-edits";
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
  return (node, view, getPos, decorations, innerDecorations) => {
    if (hasBindings(node) && context.plugins) {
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
      if (hasBindings(next) && context.plugins) return false;
      return update?.(next, outer, inner) ?? false;
    };
    return base;
  };
}

class BoundBlockView implements NodeView {
  readonly dom = el("div", "npe-bound-block");
  readonly contentDOM?: HTMLElement;
  private node: Node;
  private key = "";
  private controller: AbortController | null = null;
  private timer: ReturnType<typeof setTimeout> | null = null;
  private readonly styles = document.createElement("style");
  private pendingPaint: { fragment: DocumentFragment; styles: readonly string[] } | null = null;
  private readonly unsubscribe: (() => void) | undefined;
  private readonly field?: BoundFieldText;

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
    private readonly codec: Codec,
    private readonly definition: BlockDefinition,
  ) {
    this.node = node;
    this.styles.dataset.npPreviewStyles = "";
    this.dom.dataset.block = definition.name;
    this.dom.contentEditable = "false";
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
  }

  update(node: Node): boolean {
    if (
      node.type !== this.node.type ||
      !hasBindings(node) ||
      boundContent(node, this.definition) !== boundContent(this.node, this.definition) ||
      this.field?.key !== this.writableKey(node)
    )
      return false;
    this.node = node;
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
    this.pendingPaint = null;
    this.field?.destroy();
    this.styles.remove();
    this.view.dom.removeEventListener("compositionend", this.afterComposition);
    this.unsubscribe?.();
    this.controller?.abort();
    if (this.timer !== null) clearTimeout(this.timer);
  }

  private paintFallback(): void {
    const rendered = DOMSerializer.fromSchema(this.codec.schema).serializeNode(this.node);
    const fragment = document.createDocumentFragment();
    fragment.append(rendered);
    this.paint(fragment);
  }

  private paint(fragment: DocumentFragment, styles: readonly string[] = []): void {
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
            ? fragment.querySelector("a")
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
            ? fragment.querySelector("a")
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
      const pending = this.pendingPaint;
      this.pendingPaint = null;
      if (pending) this.paint(pending.fragment, pending.styles);
    });
  };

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
    const client = this.context.plugins!.preview;
    const query = queryContext(this.view.state, this.getPos());
    const raw = blockOf(this.codec, this.node);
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
          this.dom.querySelector(".npe-bound-block__error")?.remove();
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

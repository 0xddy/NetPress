/** 站点文案属于共享草稿；内层管理输入法和光标，撤销与正文共用外层历史。 */
import { __ } from "@netpress/editor-sdk";
import { Schema, type Node } from "prosemirror-model";
import { EditorState, NodeSelection, Plugin } from "prosemirror-state";
import { EditorView, type NodeView } from "prosemirror-view";
import { closeHistory, redo, undo } from "prosemirror-history";
import { FieldEdit } from "../../bindings/field-edits";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { canvasTypographyStyle } from "../../schema/typography";
import type { ViewContext } from "./types";
import "./site-identity.css";

const textSchema = new Schema({ nodes: { doc: { content: "text*" }, text: {} } });

export class SiteIdentityView implements NodeView {
  readonly dom = document.createElement("div");
  private heading: HTMLElement = document.createElement("p");
  private readonly editor: EditorView;
  private readonly unsubscribe: () => void;
  private readonly field: "name" | "description";
  private anchor: HTMLAnchorElement | null = null;
  private publishing = false;
  private destroyed = false;
  private lastInput = 0;
  private group = 0;

  constructor(
    private node: Node,
    private readonly outer: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
    private readonly context: ViewContext,
  ) {
    this.field = definition.name === "core/site-title" ? "name" : "description";
    this.dom.contentEditable = "false";
    this.dom.append(this.heading);
    const text = context.siteIdentity?.get()[this.field] ?? "";
    this.editor = new EditorView(this.heading, {
      state: EditorState.create({
        schema: textSchema,
        doc: textSchema.node("doc", null, text ? textSchema.text(text) : undefined),
        plugins: [
          new Plugin({ filterTransaction: (tr) => !tr.docChanged || tr.getMeta("siteIdentitySync") === true || outer.editable && context.siteIdentity?.get().editable === true })],
      }),
      editable: () => outer.editable && context.siteIdentity?.get().editable === true,
      attributes: { role: "textbox", "aria-label": definition.title, "aria-multiline": "false" },
      handleKeyDown: (_view, event) => {
        if (event.isComposing) return false;
        if ((event.ctrlKey || event.metaKey) && !event.altKey && ["z", "y"].includes(event.key.toLowerCase())) {
          (event.key.toLowerCase() === "y" || event.shiftKey ? redo : undo)(outer.state, outer.dispatch);
          this.lastInput = 0;
          return true;
        }
        if (event.key === "Enter") return true;
        if (event.key !== "Escape") return false;
        this.select();
        outer.focus();
        return true;
      },
      handlePaste: (view, event) => {
        const text = event.clipboardData?.getData("text/plain");
        if (text === undefined) return false;
        view.dispatch(view.state.tr.insertText(text.replace(/[\r\n]+/g, " ")));
        return true;
      },
      handleDOMEvents: {
        focus: () => { this.select(); this.lastInput = 0; return false; },
        compositionend: () => { setTimeout(() => this.publish(), 0); return false; },
      },
      dispatchTransaction: (transaction) => {
        this.editor.updateState(this.editor.state.applyTransaction(transaction).state);
        if (transaction.docChanged && !this.editor.composing) this.publish();
        this.empty();
      },
    });
    this.unsubscribe = context.siteIdentity?.subscribe(() => this.refresh()) ?? (() => {});
    this.paint();
    void context.siteIdentity?.load().catch(() => {});
  }

  private select(): void {
    const pos = this.getPos();
    if (pos === undefined || this.outer.state.selection instanceof NodeSelection && this.outer.state.selection.from === pos) return;
    this.outer.dispatch(this.outer.state.tr.setSelection(NodeSelection.create(this.outer.state.doc, pos)));
  }

  private publish(): void {
    if (this.destroyed || !this.outer.editable || !this.context.siteIdentity?.get().editable) return;
    const before = this.context.siteIdentity.get()[this.field];
    const after = this.editor.state.doc.textContent;
    if (before === after) return;
    const tr = this.outer.state.tr;
    const now = Date.now();
    if (now - this.lastInput > 500) { closeHistory(tr); this.group++; }
    this.lastInput = now;
    this.publishing = true;
    try { this.outer.dispatch(tr.step(new FieldEdit(this.field, before, after, "site"))
      .setMeta("composition", `npSite:${this.field}:${this.group}`)); }
    finally { this.publishing = false; }
  }

  private empty(): void {
    this.editor.dom.dataset.empty = String(!this.editor.state.doc.textContent);
  }

  private refresh(): void {
    const value = this.context.siteIdentity?.get()[this.field] ?? "";
    if (!this.publishing && !this.editor.composing && value !== this.editor.state.doc.textContent) {
      const tr = this.editor.state.tr.replaceWith(0, this.editor.state.doc.content.size,
        value ? textSchema.text(value) : []).setMeta("addToHistory", false).setMeta("siteIdentitySync", true);
      this.editor.updateState(this.editor.state.apply(tr));
    }
    this.editor.setProps({ editable: () => this.outer.editable && this.context.siteIdentity?.get().editable === true });
    this.empty();
    this.link();
  }

  private link(): void {
    const link = this.field === "name" && this.node.attrs.isLink !== false;
    if (link && !this.anchor) {
      this.anchor = document.createElement("a");
      this.anchor.addEventListener("click", (event) => event.preventDefault());
      this.heading.append(this.anchor);
      this.anchor.append(this.editor.dom);
    } else if (!link && this.anchor) {
      this.heading.append(this.editor.dom);
      this.anchor.remove();
      this.anchor = null;
    }
    if (this.anchor) {
      const url = this.context.siteIdentity?.get().url ?? "";
      if (/^https?:\/\//i.test(url)) this.anchor.href = url;
      else this.anchor.removeAttribute("href");
      this.anchor.target = this.node.attrs.linkTarget === "_blank" ? "_blank" : "_self";
      this.anchor.rel = this.anchor.target === "_blank" ? "noopener" : "";
    }
  }

  private paint(): void {
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    this.dom.className = `${attrs.class ?? ""} npe-site-identity`;
    this.dom.dataset.block = this.definition.name;
    this.dom.style.cssText = attrs.style ?? "";
    this.dom.id = attrs.id ?? "";
    const level = typeof this.node.attrs.level === "number" ? Math.max(0, Math.min(6, Math.round(this.node.attrs.level))) : this.field === "name" ? 1 : 0;
    const tag = level ? `h${level}` : "p";
    if (this.heading.localName !== tag) {
      const heading = document.createElement(tag);
      heading.append(this.anchor ?? this.editor.dom);
      this.heading.replaceWith(heading);
      this.heading = heading;
    }
    this.heading.className = this.field === "name" ? "np-site-title" : "np-site-tagline";
    this.heading.style.cssText = "";
    // 作者值只在外壳计算一次；内层标题覆盖浏览器默认字号/字重时继承结果，避免 em 二次缩放。
    for (const declaration of (canvasTypographyStyle(this.definition, this.node.attrs) ?? "").split(";")) {
      const property = declaration.split(":", 1)[0];
      if (property) this.heading.style.setProperty(property, "inherit");
    }
    this.heading.style.textAlign = String(this.node.attrs.textAlign ?? "");
    this.editor.dom.dataset.placeholder = this.field === "name" ? __("SiteIdentity.TitlePlaceholder") : __("SiteIdentity.TaglinePlaceholder");
    this.refresh();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.paint();
    return true;
  }
  stopEvent(event: Event): boolean { return this.editor.dom.contains(event.target as globalThis.Node); }
  ignoreMutation(): boolean { return true; }
  destroy(): void { this.destroyed = true; this.unsubscribe(); this.editor.destroy(); }
}

/** 搜索框内的字段使用独立行内编辑器，所有修改进入父文档历史。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView } from "prosemirror-view";
import { bindingsOf } from "../../bindings/service";
import type { BlockDefinition } from "../../schema/definitions";
import { borderDeclarations } from "../../schema/border";
import { colorAttrs } from "../../schema/colors";
import { blockCssDeclarations } from "../../schema/block-css";
import { wrapperAttrs } from "../../schema/supports";
import { serializeInline } from "../../serialize/inline";
import { QuoteInlineEditor } from "../quote-inline";
import { attachSearchResize } from "./search-resize";
import "./search.css";

export class SearchView implements NodeView {
  readonly dom: HTMLElement;
  private readonly label = document.createElement("label");
  private readonly inner = document.createElement("div");
  private readonly input = document.createElement("input");
  private readonly button = document.createElement("button");
  private readonly text = document.createElement("span");
  private readonly icon = document.createElementNS("http://www.w3.org/2000/svg", "svg");
  private readonly labelEditor: QuoteInlineEditor;
  private readonly buttonEditor: QuoteInlineEditor;
  private disposeResize?: () => void;
  private selected = false;
  constructor(private node: Node, private readonly view: EditorView,
    private readonly getPos: () => number | undefined, private readonly definition: BlockDefinition) {
    this.dom = document.createElement(node.attrs.tagName === "search" ? "search" : "div");
    this.dom.contentEditable = "false";
    this.dom.dataset.block = definition.name;
    this.input.type = "search";
    this.input.id = `npe-search-${String(node.attrs.id)}`;
    this.label.htmlFor = this.input.id;
    this.input.setAttribute("aria-label", __("SearchBlock.Placeholder"));
    this.input.placeholder = __("SearchBlock.Placeholder");
    this.label.setAttribute("aria-label", __("SearchBlock.Label"));
    this.text.setAttribute("aria-label", __("SearchBlock.ButtonText"));
    this.label.dataset.placeholder = __("SearchBlock.AddLabel");
    this.text.dataset.placeholder = __("SearchBlock.AddButtonText");
    this.button.type = "button";
    this.icon.setAttribute("viewBox", "0 0 24 24");
    this.icon.setAttribute("aria-hidden", "true");
    const path = document.createElementNS(this.icon.namespaceURI, "path");
    path.setAttribute("d", "M13 5c-3.3 0-6 2.7-6 6 0 1.4.5 2.7 1.3 3.7l-3.8 3.8 1.1 1.1 3.8-3.8c1 .8 2.3 1.3 3.7 1.3 3.3 0 6-2.7 6-6S16.3 5 13 5zm0 10.5c-2.5 0-4.5-2-4.5-4.5s2-4.5 4.5-4.5 4.5 2 4.5 4.5-2 4.5-4.5 4.5z");
    this.icon.append(path);
    this.button.append(this.text, this.icon);
    this.inner.append(this.input, this.button);
    this.dom.append(this.label, this.inner);
    this.dom.addEventListener("submit", event => { event.preventDefault(); event.stopPropagation(); });
    this.dom.addEventListener("click", event => { event.preventDefault(); event.stopPropagation(); });
    this.dom.addEventListener("mousedown", event => {
      if (event.button !== 0 || this.label.contains(event.target as globalThis.Node) || this.inner.contains(event.target as globalThis.Node)) return;
      event.preventDefault(); this.focus(); this.view.focus();
    });
    this.input.addEventListener("focus", () => this.focus());
    this.input.addEventListener("input", () => this.write("placeholder", this.input.value));
    this.input.addEventListener("keydown", event => { event.stopPropagation(); if (event.key === "Enter") event.preventDefault(); });
    const options = { withoutInteractiveFormatting: true, allowMath: false, allowFootnotes: false };
    this.labelEditor = new QuoteInlineEditor(this.label, view, this.node, () => this.focus(), () => this.writeInline("label"), undefined,
      { ...options, attribute: "label", label: __("SearchBlock.Label") });
    this.buttonEditor = new QuoteInlineEditor(this.text, view, this.node, () => this.focus(), () => this.writeInline("buttonText"), undefined,
      { ...options, attribute: "buttonText", label: __("SearchBlock.ButtonText") });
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
  private writeInline(key: "label" | "buttonText") {
    const editor = key === "label" ? this.labelEditor.view : this.buttonEditor.view;
    this.write(key, serializeInline(editor.state.schema, editor.state.doc.content));
  }
  private write(key: string, value: unknown) {
    const live = this.live();
    if (!live || !this.view.editable || bindingsOf(live.node)[key] || live.node.attrs[key] === value) return;
    const tr = this.view.state.tr.setNodeAttribute(live.pos, key, value);
    this.view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, live.pos)));
  }
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id || node.attrs.tagName !== this.node.attrs.tagName) return false;
    this.node = node; this.paint(); return true;
  }
  private paint() {
    this.disposeResize?.();
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    // 将生成的样式逐项搬到原生内部元素；作者自定义类仍留在根上。
    const colorClasses = colorAttrs(this.definition, this.node.attrs).classes;
    const borderColor = borderDeclarations(this.node.attrs)["border-color"];
    const borderPreset = borderColor && /^var\(--np-color-([a-z0-9][a-z0-9-]*)\)$/.exec(borderColor);
    const classes = [...colorClasses, ...(borderColor ? ["has-border-color", ...(borderPreset ? [`has-${borderPreset[1]}-border-color`] : [])] : [])];
    const own = new Set(String(this.node.attrs.className ?? "").split(/\s+/));
    const rootClasses = (attrs.class ?? "").split(/\s+/).filter(value => !classes.includes(value) || own.has(value));
    const savedPosition = String(this.node.attrs.buttonPosition);
    const position = ["button-outside", "button-inside", "no-button", "button-only"].includes(savedPosition) ? savedPosition : "button-outside";
    const inside = position === "button-inside", noButton = position === "no-button";
    this.dom.className = `np-block-search wp-block-search npe-search wp-block-search__${position} ${noButton ? "" : this.node.attrs.buttonUseIcon ? "wp-block-search__icon-button" : "wp-block-search__text-button"} ${rootClasses.join(" ")}`;
    this.dom.id = attrs.id ?? "";
    this.dom.style.cssText = wrapperAttrs(this.definition, { ...this.node.attrs, customCss: null }).style ?? "";
    this.inner.style.cssText = this.label.style.cssText = this.input.style.cssText = this.button.style.cssText = "";
    this.inner.className = "wp-block-search__inside-wrapper";
    this.label.className = "wp-block-search__label";
    this.input.className = "wp-block-search__input";
    this.button.className = `wp-block-search__button wp-element-button${this.node.attrs.buttonUseIcon ? " has-icon" : ""}`;
    const color = noButton ? this.input : this.button;
    for (const cls of classes) {
      const targets = colorClasses.includes(cls) ? [color] : inside ? [this.inner] : [this.input, this.button];
      for (const target of targets) target.classList.add(cls);
    }
    for (const property of Array.from(this.dom.style)) {
      const value = this.dom.style.getPropertyValue(property);
      const typography = /^(font-|line-height|letter-spacing|text-decoration|text-transform)/.test(property);
      const border = property.startsWith("border-");
      const colors = property === "color" || property.startsWith("background");
      if (!typography && !border && !colors) continue;
      this.dom.style.removeProperty(property);
      const radius = border && property.includes("radius");
      const targets = typography ? [this.label, this.input, this.button] : colors ? [color]
        : inside && !radius ? [this.inner] : [this.input, this.button];
      for (const target of targets) if (!(target === this.input && property.startsWith("text-decoration"))) target.style.setProperty(property, value);
      if (inside && radius && value !== "0px" && value !== "0") this.inner.style.setProperty(property, `calc(${value} + 4px)`);
    }
    const customCss = blockCssDeclarations(this.node.attrs.customCss);
    if (customCss) this.dom.style.cssText += `;${customCss}`;
    const width = this.node.attrs.width;
    const unit = this.node.attrs.widthUnit;
    if (typeof width === "number" && Number.isFinite(width) && (unit === "%" || unit === "px")) this.inner.style.width = `${Math.max(unit === "%" ? 0 : 220, unit === "%" ? Math.min(100, width) : width)}${unit}`;
    this.input.value = String(this.node.attrs.placeholder ?? "");
    this.input.disabled = !this.view.editable || !!bindingsOf(this.node).placeholder;
    this.label.classList.toggle("np-sr", !this.node.attrs.showLabel);
    const focusLabel = this.node.attrs.showLabel && !bindingsOf(this.node).label;
    this.label.toggleAttribute("data-npe-insert-focus", focusLabel);
    this.input.toggleAttribute("data-npe-insert-focus", !focusLabel && !this.input.disabled);
    this.button.hidden = noButton;
    this.text.hidden = !!this.node.attrs.buttonUseIcon;
    this.icon.style.display = this.node.attrs.buttonUseIcon ? "" : "none";
    this.labelEditor.update(this.node); this.buttonEditor.update(this.node);
    this.button.setAttribute("aria-label", this.buttonEditor.view.state.doc.textContent || __("SearchBlock.Title"));
    this.selection();
    this.disposeResize = attachSearchResize(this.view, this.node, this.dom, this.inner);
  }
  private selection() {
    this.selected = this.view.state.selection instanceof NodeSelection && this.view.state.selection.node.attrs.id === this.node.attrs.id;
    this.dom.classList.toggle("ProseMirror-selectednode", this.selected);
    this.dom.classList.toggle("wp-block-search__searchfield-hidden", this.node.attrs.buttonPosition === "button-only" && !this.selected);
    this.input.hidden = this.node.attrs.buttonPosition === "button-only" && !this.selected;
  }
  selectNode() { this.paint(); }
  deselectNode() { this.paint(); }
  stopEvent() { return true; }
  ignoreMutation() { return true; }
  destroy() { this.disposeResize?.(); this.labelEditor.destroy(); this.buttonEditor.destroy(); }
}

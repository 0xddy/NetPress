/** 展开和图标切换只更新装饰，标题层级改变时替换语义标题元素。 */
import type { Node } from "prosemirror-model";
import type { Decoration, EditorView, NodeView } from "prosemirror-view";
import { __ } from "@netpress/editor-sdk";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import "../../../../../src/NetPress.Blocks/Core/finite.css";
import { nodeName } from "../../schema/schema";
import { toggleFinite } from "../finite";
import "./finite.css";

function headingTag(decorations: readonly Decoration[]): string {
  const level = decorations.find(decoration => decoration.spec.accordionHeadingLevel !== undefined)?.spec.accordionHeadingLevel;
  return Number.isInteger(level) && level >= 1 && level <= 6 ? `h${level}` : "h3";
}

export class FiniteView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement;
  private node: Node;
  private readonly toggle: HTMLButtonElement | null;
  private readonly icon: HTMLElement | null;
  constructor(node: Node, private readonly view: EditorView, private readonly getPos: () => number | undefined, private readonly definition: BlockDefinition, decorations: readonly Decoration[]) {
    this.node = node;
    const name = node.type.name;
    const details = name === nodeName("core/details");
    const heading = name === nodeName("core/accordion-heading");
    this.dom = document.createElement(details ? "details" : heading ? headingTag(decorations) : name === nodeName("core/tab-panel") ? "section" : "div");
    this.dom.className = `wp-block-${name.replace(/^core_/, "").replaceAll("_", "-")} npe-finite`;
    if (details) {
      (this.dom as HTMLDetailsElement).open = true;
      this.contentDOM = this.dom;
      this.toggle = null; this.icon = null;
      this.dom.addEventListener("click", event => {
        const element = event.target instanceof Element ? event.target : null;
        if (!element?.closest("summary") || event.detail > 1) return;
        // 文字点击保留选区，原生 marker 点击才切换局部展开。
        event.preventDefault();
        const summary = element.closest("summary")!;
        if (event.clientX <= summary.getBoundingClientRect().left + 20) toggleFinite(this.node.attrs.id)(this.view.state, this.view.dispatch, this.view);
      });
    } else if (heading) {
      this.dom.className = "wp-block-accordion-heading npe-finite";
      this.contentDOM = document.createElement("span");
      this.contentDOM.className = "wp-block-accordion-heading__toggle-title";
      this.toggle = document.createElement("button");
      this.toggle.type = "button"; this.toggle.contentEditable = "false";
      this.toggle.className = "wp-block-accordion-heading__toggle";
      this.toggle.removeAttribute("contenteditable");
      this.icon = document.createElement("span");
      this.icon.className = "wp-block-accordion-heading__toggle-icon";
      this.icon.textContent = "+"; this.icon.contentEditable = "false";
      this.icon.setAttribute("aria-hidden", "true");
      this.toggle.setAttribute("aria-label", __("Finite.Toggle"));
      this.toggle.append(this.contentDOM, this.icon);
      this.dom.append(this.toggle);
      this.toggle.addEventListener("mousedown", event => { if (!this.contentDOM.contains(event.target as globalThis.Node)) event.preventDefault(); });
      this.toggle.addEventListener("click", event => {
        event.preventDefault();
        if (this.contentDOM.contains(event.target as globalThis.Node)) return;
        const pos = this.getPos(); if (pos === undefined || this.view.isDestroyed) return;
        const parent = this.view.state.doc.resolve(pos).parent;
        toggleFinite(parent.attrs.id)(this.view.state, this.view.dispatch, this.view);
      });
    } else {
      this.contentDOM = this.dom;
      this.toggle = null; this.icon = null;
      if (name === nodeName("core/tab-list")) this.dom.setAttribute("role", "tablist");
      if (name === nodeName("core/tab-panel")) { this.dom.setAttribute("role", "tabpanel"); this.dom.tabIndex = 0; }
      if (name === nodeName("core/accordion")) this.dom.setAttribute("role", "group");
    }
    this.refresh();
  }
  private refresh() {
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    this.dom.className = `wp-block-${this.definition.name.slice(5)} npe-finite ${attrs.class ?? ""}`;
    if (attrs.style) this.dom.setAttribute("style", attrs.style); else this.dom.removeAttribute("style");
    if (attrs.id) this.dom.id = attrs.id; else this.dom.removeAttribute("id");
    if (this.definition.name === "core/tab-list") {
      for (const className of Array.from(this.dom.classList)) if (/^has-(?:.*color|background|border)$/.test(className)) this.dom.classList.remove(className);
      for (const key of Array.from(this.dom.style)) if (/^(?:color|background|border|padding|box-shadow)/.test(key)) this.dom.style.removeProperty(key);
    }
    if (this.toggle) {
      this.toggle.removeAttribute("style"); this.contentDOM.removeAttribute("style");
      for (const key of Array.from(this.dom.style)) {
        const target = /^(?:padding|border|box-shadow)/.test(key) ? this.toggle : /^(?:letter-spacing|text-decoration)/.test(key) ? this.contentDOM : null;
        if (target) { target.style.setProperty(key, this.dom.style.getPropertyValue(key)); this.dom.style.removeProperty(key); }
      }
    }
    if (this.node.type.name === nodeName("core/details")) this.dom.removeAttribute("name");
  }
  update(node: Node, decorations: readonly Decoration[]) {
    if (node.type !== this.node.type || (this.icon && this.dom.localName !== headingTag(decorations))) return false;
    this.node = node;
    this.refresh();
    return true;
  }
  ignoreMutation(mutation: MutationRecord | { type: "selection"; target: globalThis.Node }) {
    return mutation.type !== "selection" && (mutation.target === this.dom && mutation.type === "attributes" || (mutation.target === this.toggle || mutation.target === this.icon));
  }
}

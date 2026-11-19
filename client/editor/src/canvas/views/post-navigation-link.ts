/** 标签通过父画布历史编辑，示例标题与装饰箭头只供预览。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView } from "prosemirror-view";
import { bindingsOf } from "../../bindings/service";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { serializeInline } from "../../serialize/inline";
import { QuoteInlineEditor } from "../quote-inline";
import "./post-navigation-link.css";

export class PostNavigationLinkView implements NodeView {
  readonly dom = document.createElement("div");
  private readonly label = document.createElement("a");
  private readonly title = document.createElement("a");
  private readonly titleSpace = document.createTextNode("");
  private readonly before = document.createElement("span");
  private readonly after = document.createElement("span");
  private readonly editor: QuoteInlineEditor;
  constructor(private node: Node, private readonly view: EditorView,
    private readonly getPos: () => number | undefined, private readonly definition: BlockDefinition) {
    this.dom.contentEditable = "false";
    this.dom.dataset.block = definition.name;
    this.label.className = "npe-post-navigation-label";
    this.title.href = "#post-navigation-pseudo-link";
    this.title.textContent = __("PostNavigation.ExampleTitle");
    this.before.setAttribute("aria-hidden", "true");
    this.after.setAttribute("aria-hidden", "true");
    this.dom.append(this.before, this.label, this.titleSpace, this.title, this.after);
    this.dom.addEventListener("click", event => event.preventDefault());
    this.dom.addEventListener("mousedown", event => {
      if (event.button !== 0 || this.label.contains(event.target as globalThis.Node)) return;
      event.preventDefault(); this.focus(); this.view.focus();
    });
    this.editor = new QuoteInlineEditor(this.label, view, node, () => this.focus(), () => this.write(), undefined,
      { attribute: "label", label: __("PostNavigation.Label"), withoutInteractiveFormatting: true, allowMath: false, allowFootnotes: false });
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
  private write() {
    const live = this.live();
    if (!live || !this.view.editable || bindingsOf(live.node).label) return;
    const editor = this.editor.view;
    const label = serializeInline(editor.state.schema, editor.state.doc.content);
    if (label === live.node.attrs.label) return;
    const tr = this.view.state.tr.setNodeAttribute(live.pos, "label", label);
    this.view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, live.pos)));
  }
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node; this.paint(); return true;
  }
  private paint() {
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    const previous = this.node.attrs.type === "previous";
    const direction = previous ? "previous" : "next";
    this.dom.className = `np-block-post-navigation-link npe-post-navigation-link post-navigation-link-${direction} ${attrs.class ?? ""}`;
    this.dom.classList.toggle("ProseMirror-selectednode", this.view.state.selection instanceof NodeSelection && this.view.state.selection.node.attrs.id === this.node.attrs.id);
    this.dom.style.cssText = attrs.style ?? "";
    this.dom.style.textAlign = this.node.attrs.textAlign ?? "";
    this.dom.id = attrs.id ?? "";
    this.label.dataset.placeholder = (previous ? (this.node.attrs.showTitle ? __("PostNavigation.PreviousPrefix") : __("PostNavigation.Previous")) : (this.node.attrs.showTitle ? __("PostNavigation.NextPrefix") : __("PostNavigation.Next")));
    if (this.node.attrs.showTitle) this.label.dataset.placeholder = `${this.label.dataset.placeholder.trimEnd()} `;
    this.label.setAttribute("aria-label", (previous ? __("PostNavigation.PreviousPost") : __("PostNavigation.NextPost")));
    this.title.hidden = !this.node.attrs.showTitle;
    this.titleSpace.textContent = this.node.attrs.showTitle ? " " : "";
    const arrow = this.node.attrs.arrow === "arrow" ? previous ? "←" : "→"
      : this.node.attrs.arrow === "chevron" ? previous ? "«" : "»" : "";
    this.before.className = `np-block-post-navigation-link__arrow-previous is-arrow-${String(this.node.attrs.arrow)}`;
    this.after.className = `np-block-post-navigation-link__arrow-next is-arrow-${String(this.node.attrs.arrow)}`;
    this.before.hidden = !previous || !arrow;
    this.after.hidden = previous || !arrow;
    this.before.textContent = previous ? arrow : "";
    this.after.textContent = previous ? "" : arrow;
    this.editor.update(this.node);
  }
  selectNode() { this.dom.classList.add("ProseMirror-selectednode"); }
  deselectNode() { this.dom.classList.remove("ProseMirror-selectednode"); }
  stopEvent() { return true; }
  ignoreMutation() { return true; }
  destroy() { this.editor.destroy(); }
}

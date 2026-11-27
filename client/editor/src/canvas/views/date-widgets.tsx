/** 日期组件直接复用外层文章的预览上下文，不把临时月份写入文档。 */
import { __, ServerPreview, WpIcon, useServerPreview, type Block, type PreviewClient } from "@netpress/editor-sdk";
import { render } from "preact";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView } from "prosemirror-view";
import type { BlockDefinition } from "../../schema/definitions";
import { blockOf, type Codec } from "../../serialize/json";
import type { ViewContext } from "./types";
import { previewDependencyFor } from "../../plugins/props";
import "./date-widgets.css";

function Preview({ client, block, title }: { readonly client: PreviewClient; readonly block: Block; readonly title: string }) {
  const state = useServerPreview(client, block, undefined, undefined, previewDependencyFor(block));
  const html = document.createElement("div");
  html.innerHTML = state.html ?? "";
  const empty = html.querySelector(".npe-date-widget-empty");
  if (block.type === "core/calendar" && empty && !state.error) return <div class="npe-date-widgets__placeholder">
    <div class="npe-date-widgets__label"><WpIcon name="calendar" />{title}</div>
    <div>{empty.textContent}</div>
  </div>;
  // 原生的 Disabled 包裹不会让下拉框、链接参与画布的键盘导航。
  html.querySelectorAll("select").forEach(select => { select.disabled = true; });
  html.querySelectorAll("a, select").forEach(element => element.setAttribute("tabindex", "-1"));
  return <ServerPreview state={{ ...state, html: state.html === null ? null : html.innerHTML }} title={title} />;
}

export class DateWidgetsView implements NodeView {
  readonly dom = document.createElement("div");
  private node: Node;
  constructor(node: Node, private readonly view: EditorView, private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition, private readonly context: ViewContext, private readonly codec: Codec) {
    this.node = node;
    this.dom.className = "npe-date-widgets";
    this.dom.dataset.block = definition.name;
    this.dom.contentEditable = "false";
    this.dom.addEventListener("click", event => {
      if (event.target instanceof Element && event.target.closest("a, select")) event.preventDefault();
    });
    this.dom.addEventListener("mousedown", event => {
      if (event.button !== 0 || (event.target instanceof Element && event.target.closest("button"))) return;
      const pos = this.getPos();
      if (pos === undefined || this.view.isDestroyed) return;
      event.preventDefault();
      this.view.dispatch(this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos)));
      this.view.focus();
    });
    this.draw();
  }
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node; this.draw(); return true;
  }
  selectNode() { this.dom.classList.add("ProseMirror-selectednode"); }
  deselectNode() { this.dom.classList.remove("ProseMirror-selectednode"); }
  stopEvent() { return true; }
  ignoreMutation() { return true; }
  destroy() { render(null, this.dom); }
  private draw() {
    const client = this.context.plugins?.preview;
    render(client ? <Preview client={client} block={blockOf(this.codec, this.node)} title={this.definition.title} />
      : <p>{__(this.definition.name === "core/calendar" ? "CalendarBlock.NoPosts" : "ArchivesBlock.Empty")}</p>, this.dom);
  }
}

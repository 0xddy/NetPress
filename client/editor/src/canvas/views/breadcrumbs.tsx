/** 面包屑层级完全由服务端预览决定；画布仅处理加载与只读交互。 */
import { __, ServerPreview, useServerPreview, type Block, type PreviewClient } from "@netpress/editor-sdk";
import { render } from "preact";
import { useLayoutEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView } from "prosemirror-view";
import type { BlockDefinition } from "../../schema/definitions";
import { blockOf, type Codec } from "../../serialize/json";
import type { ViewContext } from "./types";
import { previewDependencyFor } from "../../plugins/props";
import "./breadcrumbs.css";

function Preview({ client, block, title }: { readonly client: PreviewClient; readonly block: Block; readonly title: string }) {
  const state = useServerPreview(client, block, undefined, undefined, previewDependencyFor(block));
  const [showLoader, setShowLoader] = useState(false);
  useLayoutEffect(() => {
    if (!state.loading) { setShowLoader(false); return; }
    const timer = setTimeout(() => setShowLoader(true), 400);
    return () => clearTimeout(timer);
  }, [state.loading]);
  if (state.error !== null) return <ServerPreview state={state} title={title} />;
  if (state.html === null) return <div class="npe-breadcrumbs__loading" role="status" aria-label={__("Preview.RenderingPreview")}>
    <span class="npe-breadcrumbs__spinner" />
  </div>;
  const html = document.createElement("div");
  html.innerHTML = state.html;
  html.querySelectorAll("a").forEach(link => link.setAttribute("tabindex", "-1"));
  return <>
    {state.styles?.length ? <style data-np-preview-styles>{state.styles.join("\n")}</style> : null}
    <div class="npe-breadcrumbs__preview" aria-busy={state.loading} style={{ opacity: state.loading && showLoader ? 0.3 : 1 }}
      dangerouslySetInnerHTML={{ __html: html.innerHTML }} />
  </>;
}

export class BreadcrumbsView implements NodeView {
  readonly dom = document.createElement("div");
  private node: Node;
  constructor(node: Node, private readonly view: EditorView, private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition, private readonly context: ViewContext, private readonly codec: Codec) {
    this.node = node;
    this.dom.className = "npe-breadcrumbs";
    this.dom.dataset.block = definition.name;
    this.dom.contentEditable = "false";
    this.dom.addEventListener("click", event => {
      if (event.target instanceof Element && event.target.closest("a")) event.preventDefault();
    });
    this.dom.addEventListener("keydown", event => {
      if (["Enter", " "].includes(event.key) && event.target instanceof Element && event.target.closest("a")) event.preventDefault();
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
  stopEvent(event: Event) { return event.type !== "dragstart" && event.type !== "dragover" && event.type !== "drop"; }
  ignoreMutation() { return true; }
  destroy() { render(null, this.dom); }
  private draw() {
    const client = this.context.plugins?.preview;
    render(client ? <Preview client={client} block={blockOf(this.codec, this.node)} title={this.definition.title} />
      : <p>{this.definition.title}</p>, this.dom);
  }
}

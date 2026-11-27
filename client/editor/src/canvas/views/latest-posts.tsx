/** 最新文章只展示宿主预览，正文与查询始终由动态区块负责。 */
import {
  __,
  ServerPreview,
  useServerPreview,
  type Block,
  type PreviewClient,
} from "@netpress/editor-sdk";
import { render } from "preact";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView } from "prosemirror-view";
import type { BlockDefinition } from "../../schema/definitions";
import { blockOf, type Codec } from "../../serialize/json";
import type { ViewContext } from "./types";
import { previewDependencyFor } from "../../plugins/props";
import "./latest-posts.css";

function Preview({
  client,
  block,
  title,
}: {
  readonly client: PreviewClient;
  readonly block: Block;
  readonly title: string;
}) {
  const state = useServerPreview(client, block, undefined, undefined, previewDependencyFor(block));
  return <ServerPreview state={state} title={title} emptyText={__("LatestPosts.NoPosts")} />;
}

export class LatestPostsView implements NodeView {
  readonly dom = document.createElement("div");
  private node: Node;
  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
    private readonly context: ViewContext,
    private readonly codec: Codec,
  ) {
    this.node = node;
    this.dom.className = "npe-latest-posts";
    this.dom.dataset.block = definition.name;
    this.dom.contentEditable = "false";
    this.dom.addEventListener("click", (event) => {
      if (event.target instanceof Element && event.target.closest("a")) {
        event.preventDefault();
        this.context.announce(__("TermsList.LinksDisabled"));
      }
    });
    this.dom.addEventListener("mousedown", (event) => {
      if (event.button !== 0 || (event.target instanceof Element && event.target.closest("button")))
        return;
      const pos = this.getPos();
      if (pos === undefined || this.view.isDestroyed) return;
      event.preventDefault();
      this.view.dispatch(
        this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos)),
      );
      this.view.focus();
    });
    this.draw();
  }
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node;
    this.draw();
    return true;
  }
  selectNode() {
    this.dom.classList.add("ProseMirror-selectednode");
  }
  deselectNode() {
    this.dom.classList.remove("ProseMirror-selectednode");
  }
  stopEvent() {
    return true;
  }
  ignoreMutation() {
    return true;
  }
  destroy() {
    render(null, this.dom);
  }
  private draw() {
    const client = this.context.plugins?.preview;
    render(
      client ? (
        <Preview
          client={client}
          block={blockOf(this.codec, this.node)}
          title={this.definition.title}
        />
      ) : (
        <p class="npe-latest-posts__empty">{__("LatestPosts.NoPosts")}</p>
      ),
      this.dom,
    );
  }
}

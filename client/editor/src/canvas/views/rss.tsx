/** RSS 地址实时写属性；提交才离开占位器，正文由宿主安全读取并预览。 */
import {
  __,
  WpIcon,
  ServerPreview,
  useServerPreview,
  type Block,
  type PreviewClient,
} from "@netpress/editor-sdk";
import { render } from "preact";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../../bindings/service";
import { findById } from "../../serialize/ids";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView } from "prosemirror-view";
import type { BlockDefinition } from "../../schema/definitions";
import { blockOf, type Codec } from "../../serialize/json";
import type { ViewContext } from "./types";
import { RSS_EDIT_EVENT, setRssEditing } from "./rss-state";
import { previewDependencyFor } from "../../plugins/props";
import "./rss.css";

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
  return <ServerPreview state={state} title={title} emptyText={__("RssBlock.EmptyError")} />;
}

export class RssView implements NodeView {
  readonly dom = document.createElement("div");
  private node: Node;
  private editing: boolean;
  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
    private readonly context: ViewContext,
    private readonly codec: Codec,
  ) {
    this.node = node;
    this.editing = !node.attrs.feedURL;
    setRssEditing(context.events, String(node.attrs.id), this.editing);
    context.events.addEventListener(RSS_EDIT_EVENT, this.edit);
    this.dom.className = "npe-rss";
    this.dom.dataset.block = definition.name;
    this.dom.contentEditable = "false";
    this.dom.addEventListener("click", (event) => {
      if (event.target instanceof Element && event.target.closest("a")) {
        event.preventDefault();
        this.context.announce(__("TermsList.LinksDisabled"));
      }
    });
    this.dom.addEventListener("mousedown", (event) => {
      if (
        event.button !== 0 ||
        (event.target instanceof Element && event.target.closest("button, input"))
      )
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
  private readonly edit = (event: Event) => {
    if ((event as CustomEvent<{ id: string }>).detail.id !== this.node.attrs.id || !this.canEdit())
      return;
    this.editing = true;
    setRssEditing(this.context.events, String(this.node.attrs.id), true);
    this.draw();
    this.dom.querySelector("input")?.focus();
  };
  update(node: Node) {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    this.node = node;
    if (!node.attrs.feedURL) {
      this.editing = true;
      setRssEditing(this.context.events, String(node.attrs.id), true);
    }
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
    this.context.events.removeEventListener(RSS_EDIT_EVENT, this.edit);
    setRssEditing(this.context.events, String(this.node.attrs.id), null);
    render(null, this.dom);
  }
  private canEdit() {
    return (
      !this.view.isDestroyed &&
      this.view.editable &&
      findById(this.view.state.doc, String(this.node.attrs.id))?.node === this.node &&
      !bindingsOf(this.node).feedURL
    );
  }
  private setURL(value: string, separate = false) {
    if (!this.canEdit() || value.length > 4096) return;
    const pos = this.getPos();
    if (pos === undefined || this.node.attrs.feedURL === value) return;
    const tr = this.view.state.tr.setNodeAttribute(pos, "feedURL", value);
    this.view.dispatch(separate ? closeHistory(tr) : tr);
    if (separate)
      this.view.dispatch(closeHistory(this.view.state.tr).setMeta("addToHistory", false));
  }
  private draw() {
    const client = this.context.plugins?.preview;
    render(
      this.editing ? (
        <div class="npe-rss__placeholder">
          <h2>
            <WpIcon name="rss" />
            {__("Rss.URL")}
          </h2>
          <p>{__("RssBlock.Description")}</p>
          <form
            class="npe-rss__form"
            noValidate
            onSubmit={(event) => {
              event.preventDefault();
              const value = String(this.node.attrs.feedURL ?? "").trim();
              if (!value || !this.canEdit()) return;
              const normalized = /^(?:[a-z][a-z0-9+.-]*:)?\/\//iu.test(value)
                ? value.startsWith("//")
                  ? `https:${value}`
                  : value
                : /^[a-z][a-z0-9+.-]*:/iu.test(value)
                  ? value
                  : `https://${value}`;
              if (normalized.length > 4096) return;
              this.setURL(normalized, true);
              this.editing = false;
              setRssEditing(this.context.events, String(this.node.attrs.id), false);
              this.draw();
            }}
          >
            <input
              type="url"
              aria-label={__("Rss.URL")}
              placeholder={__("Rss.Placeholder")}
              value={String(this.node.attrs.feedURL ?? "")}
              maxLength={4096}
              disabled={!this.canEdit()}
              onInput={(event) => this.setURL(event.currentTarget.value)}
            />
            <button type="submit" class="np-btn np-btn--primary" disabled={!this.canEdit()}>
              {__("Rss.Apply")}
            </button>
          </form>
        </div>
      ) : client ? (
        <Preview
          client={client}
          block={blockOf(this.codec, this.node)}
          title={this.definition.title}
        />
      ) : (
        <p role="alert">{__("RssBlock.FetchError")}</p>
      ),
      this.dom,
    );
  }
}

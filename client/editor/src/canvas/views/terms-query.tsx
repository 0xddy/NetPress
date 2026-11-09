/** 术语查询的空态和三个只读动态叶子；实体快照不写回文档。 */
import {
  __,
  newBlockId,
  PREVIEW_DEBOUNCE,
  previewKey,
  WpIcon,
  type Block,
} from "@netpress/editor-sdk";
import { render } from "preact";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import { Button } from "../../app/components/Button";
import type { BlockDefinition } from "../../schema/definitions";
import { nodeName } from "../../schema/schema";
import { wrapperAttrs } from "../../schema/supports";
import { canvasTypographyStyle } from "../../schema/typography";
import { blockOf, treeToDoc, type Codec } from "../../serialize/json";
import { findById } from "../../serialize/ids";
import { canChangeBlocks, canInsertChildren } from "../locks";
import { queryContext, queryContextItems, queryPreviewBlock } from "../query";
import type { ViewContext } from "./types";
import "./query-starter.css";
import "./terms-query.css";

const queryTag = (node: Node): string => ["main", "section", "aside"].includes(node.attrs.tagName) ? node.attrs.tagName : "div";

export class TermsQueryView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM = document.createElement("div");
  private readonly starter = document.createElement("div");
  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly codec: Codec,
  ) {
    this.dom = document.createElement(queryTag(node));
    this.dom.dataset.block = "core/terms-query";
    this.starter.contentEditable = "false";
    this.dom.append(this.starter, this.contentDOM);
    this.paint();
  }
  update(node: Node) {
    if (node.type !== this.node.type || queryTag(node) !== queryTag(this.node)) return false;
    this.node = node;
    this.paint();
    return true;
  }
  stopEvent(event: Event) {
    return event.target instanceof globalThis.Node && this.starter.contains(event.target);
  }
  ignoreMutation(record: ViewMutationRecord) {
    return (
      (record.type === "attributes" && record.target === this.contentDOM) ||
      (record.type !== "selection" && !this.contentDOM.contains(record.target))
    );
  }
  destroy() {
    render(null, this.starter);
  }
  private canChoose() {
    const pos = this.getPos();
    return (
      pos !== undefined &&
      !this.view.isDestroyed &&
      this.view.editable &&
      findById(this.view.state.doc, String(this.node.attrs.id))?.node === this.node &&
      canInsertChildren(this.view.state, pos) &&
      canChangeBlocks(this.view.state, pos + 1, pos + this.node.nodeSize - 1, "remove")
    );
  }
  private choose = (count: boolean) => {
    const pos = this.getPos();
    if (pos === undefined || !this.canChoose()) return;
    const name: Block = { id: newBlockId(), type: "core/term-name", attrs: { isLink: true } };
    const children: Block[] = [
      {
        id: newBlockId(),
        type: "core/term-template",
        children: count
          ? [
              {
                id: newBlockId(),
                type: "core/group",
                attrs: { layout: { type: "flex", flexWrap: "nowrap" } },
                children: [name, { id: newBlockId(), type: "core/term-count" }],
              },
            ]
          : [name],
      },
    ];
    const block = { ...blockOf(this.codec, this.node), children };
    const replacement = treeToDoc(this.codec, { v: 1, blocks: [block] }).firstChild!;
    const tr = closeHistory(this.view.state.tr).replaceWith(
      pos,
      pos + this.node.nodeSize,
      replacement,
    );
    tr.setSelection(NodeSelection.create(tr.doc, pos));
    this.view.dispatch(tr);
    this.view.dispatch(closeHistory(this.view.state.tr));
    this.view.focus();
  };
  private paint() {
    const attrs = wrapperAttrs(this.codec.definitions.get("core/terms-query")!, this.node.attrs);
    const selected = this.dom.classList.contains("ProseMirror-selectednode");
    this.dom.className = `npe-block npe-query-block ${attrs.class ?? ""}`;
    this.dom.classList.toggle("ProseMirror-selectednode", selected);
    this.dom.style.cssText = attrs.style ?? "";
    this.dom.id = attrs.id ?? "";
    const child = this.node.firstChild;
    const block = child ? blockOf(this.codec, child) : null;
    const empty =
      !child ||
      (this.node.childCount === 1 &&
        child.type.name === nodeName("core/paragraph") &&
        child.content.size === 0 &&
        !block?.bindings &&
        !block?.ignoredHookedBlocks &&
        Object.keys(block?.attrs ?? {}).length === 0);
    this.starter.hidden = !empty;
    this.contentDOM.hidden = empty;
    render(
      empty ? (
        <div class="npe-query-starter">
          <h2 class="npe-query-starter__title">
            <WpIcon name="category" />
            {__("TermsQuery.Title")}
          </h2>
          <p class="npe-query-starter__description">{__("TermsQuery.ChooseVariation")}</p>
          <ul class="npe-query-starter__variations" aria-label={__("TermsQuery.Variations")}>
            {[false, true].map((count) => (
              <li key={String(count)}>
                <Button
                  variant="tertiary"
                  class="npe-query-starter__variation"
                  label={(count ? __("TermsQuery.NamesAndCounts") : __("TermsQuery.DisplayNames"))}
                  disabled={!this.canChoose()}
                  onClick={() => this.choose(count)}
                >
                  <svg
                    viewBox="0 0 48 48"
                    width="48"
                    height="48"
                    fill="currentColor"
                    aria-hidden="true"
                  >
                    <path
                      d={
                        count
                          ? "M7 9h27v3H7zm0 9h27v3H7zm0 9h27v3H7zm0 9h27v3H7zm31-27h3v3h-3zm0 9h3v3h-3zm0 9h3v3h-3zm0 9h3v3h-3z"
                          : "M7 9h34v3H7zm0 9h34v3H7zm0 9h34v3H7zm0 9h34v3H7z"
                      }
                    />
                  </svg>
                </Button>
                <span>{(count ? __("TermsQuery.NamesAndCounts") : __("TermsQuery.DisplayNames"))}</span>
              </li>
            ))}
          </ul>
        </div>
      ) : null,
      this.starter,
    );
  }
}

export class TermLeafView implements NodeView {
  readonly dom = document.createElement("div");
  private key = "";
  private controller: AbortController | undefined;
  private timer: ReturnType<typeof setTimeout> | undefined;
  private readonly unsubscribe: (() => void) | undefined;
  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly definition: BlockDefinition,
    private readonly context: ViewContext,
    private readonly codec: Codec,
  ) {
    this.dom.dataset.block = definition.name;
    this.dom.contentEditable = "false";
    this.dom.addEventListener("click", (event) => {
      if (event.target instanceof Element && event.target.closest("a")) event.preventDefault();
    });
    this.dom.addEventListener("mousedown", (event) => {
      const pos = this.getPos();
      if (event.button !== 0 || pos === undefined || this.view.isDestroyed) return;
      event.preventDefault();
      this.view.dispatch(
        this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos)),
      );
      this.view.focus();
    });
    this.unsubscribe = context.plugins?.preview.subscribe?.(() => {
      this.key = "";
      this.paint();
    });
    this.paint();
  }
  update(node: Node) {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.paint();
    return true;
  }
  stopEvent() {
    return true;
  }
  ignoreMutation() {
    return true;
  }
  selectNode() {
    this.dom.classList.add("ProseMirror-selectednode");
  }
  deselectNode() {
    this.dom.classList.remove("ProseMirror-selectednode");
  }
  destroy() {
    this.unsubscribe?.();
    this.controller?.abort();
    clearTimeout(this.timer);
  }
  private paint() {
    const query = queryContext(this.view.state, this.getPos());
    const raw = blockOf(this.codec, this.node);
    const block = query ? queryPreviewBlock(this.codec, query, raw) : raw;
    const indices: number[] = [];
    for (let current = query; current; current = current.parent) indices.push(current.index);
    const key = `${previewKey(block)}:${indices.join(",")}`;
    if (key === this.key) return;
    const first = !this.key;
    this.key = key;
    this.controller?.abort();
    clearTimeout(this.timer);
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    const selected = this.dom.classList.contains("ProseMirror-selectednode");
    this.dom.className = `npe-term-leaf ${attrs.class ?? ""}`;
    this.dom.classList.toggle("ProseMirror-selectednode", selected);
    this.dom.style.cssText = attrs.style ?? "";
    this.dom.id = attrs.id ?? "";
    const client = this.context.plugins?.preview;
    if (!query || !client) {
      const name = this.definition.name === "core/term-name";
      const count = this.definition.name === "core/term-count";
      const level =
        name && Number.isInteger(this.node.attrs.level)
          ? Math.max(0, Math.min(6, this.node.attrs.level))
          : 0;
      const text = document.createElement(level ? `h${level}` : "p");
      text.style.cssText = canvasTypographyStyle(this.definition, this.node.attrs) ?? "";
      if (!count) text.style.textAlign = this.node.attrs.textAlign ?? "";
      const brackets: Record<string, readonly [string, string]> = {
        round: ["(", ")"],
        square: ["[", "]"],
        curly: ["{", "}"],
        angle: ["<", ">"],
        none: ["", ""],
      };
      const pair = brackets[String(this.node.attrs.bracketType)] ?? brackets.round!;
      text.textContent = name
        ? __("TermsQuery.NamePlaceholder")
        : count
          ? `${pair[0]}0${pair[1]}`
          : __("TermsQuery.DescriptionPlaceholder");
      this.dom.replaceChildren(text);
      return;
    }
    const controller = new AbortController();
    this.controller = controller;
    const run = () => {
      this.dom.setAttribute("aria-busy", "true");
      void client.render(block, controller.signal).then(
        (result) => {
          if (controller.signal.aborted) return;
          const items = queryContextItems(result.html, query);
          const template = document.createElement("template");
          template.innerHTML =
            items[Math.min(query.index, items.length - 1)]?.innerHTML.trim() ?? "";
          const style = document.createElement("style");
          style.textContent = result.styles?.join("\n") ?? "";
          this.dom.replaceChildren(style, template.content);
          this.dom.removeAttribute("aria-busy");
        },
        () => {
          if (controller.signal.aborted) return;
          this.dom.removeAttribute("aria-busy");
          const error = document.createElement("button");
          error.type = "button";
          error.textContent = __("Preview.Retry");
          error.onclick = () => {
            this.key = "";
            this.paint();
          };
          this.dom.replaceChildren(error);
        },
      );
    };
    if (first) run();
    else this.timer = setTimeout(run, PREVIEW_DEBOUNCE);
  }
}

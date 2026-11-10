/** 循环查询的空态选择器；选择后仍是一棵普通的可编辑区块树。 */
import type { Block } from "@netpress/editor-sdk";
import { h, render } from "preact";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import { EXTRA_ATTRS, nodeName } from "../../schema/schema";
import { wrapperAttrs } from "../../schema/supports";
import { layoutStyle } from "../../schema/layout";
import { blockOf, treeToDoc, type Codec } from "../../serialize/json";
import { canChangeBlocks, canInsertChildren } from "../locks";
import { canReplaceQueryDesign, replaceQueryDesign } from "../../patterns/commands";
import { queryDesignContext } from "../../patterns/query-design";
import type { PatternInfo } from "../../patterns/service";
import { el } from "./chrome";
import { QueryStarter } from "./QueryStarter";
import type { ViewContext } from "./types";

/** 一个空段落是本站 schema 的占位；有作者数据时作为正常子块处理。 */
export function isEmptyQuery(node: Node, codec: Codec): boolean {
  if (node.childCount === 0) return true;
  const child = node.firstChild;
  if (node.childCount !== 1 || child?.type.name !== nodeName("core/paragraph") || child.content.size !== 0) return false;
  const block = blockOf(codec, child);
  return !block.name && block.visibility === undefined && !block.bindings &&
    !block.ignoredHookedBlocks && Object.keys(block.attrs ?? {}).length === 0;
}

export class QueryBlockView implements NodeView {
  readonly dom = el("div", "np-query npe-block npe-query-block");
  readonly contentDOM = el("div", "npe-query-block__content");
  private readonly starter = el("div", "npe-query-block__starter");
  private node: Node;
  private classes: string[] = [];

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
    private readonly codec: Codec,
  ) {
    this.node = node;
    this.dom.dataset.block = "core/query";
    this.starter.contentEditable = "false";
    this.dom.append(this.starter, this.contentDOM);
    this.paint();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.paint();
    return true;
  }

  stopEvent(event: Event): boolean {
    return event.target instanceof globalThis.Node && this.starter.contains(event.target);
  }

  ignoreMutation(record: ViewMutationRecord): boolean {
    if (record.type === "attributes" && record.target === this.contentDOM) return true;
    return record.type !== "selection" && !this.contentDOM.contains(record.target);
  }

  destroy(): void {
    render(null, this.starter);
  }

  private choose = (children: readonly Block[]): void => {
    const pos = this.getPos();
    if (pos === undefined || !this.view.editable ||
        !canInsertChildren(this.view.state, pos) ||
        !canChangeBlocks(this.view.state, pos + 1, pos + this.node.nodeSize - 1, "remove")) return;
    const current = blockOf(this.codec, this.node);
    const block = { ...current, children };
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

  private choosePattern = (pattern: PatternInfo): boolean => {
    const id = this.node.attrs.id;
    if (typeof id !== "string" || !replaceQueryDesign(this.codec, id, pattern)(this.view.state, this.view.dispatch, this.view)) return false;
    if (!this.view.isDestroyed) this.view.focus();
    return true;
  };

  private paint(): void {
    const definition = this.codec.definitions.get("core/query")!;
    const attrs = wrapperAttrs(definition, this.node.attrs);
    const layout = layoutStyle(definition, this.node.attrs);
    this.dom.classList.remove(...this.classes);
    this.classes = attrs.class?.split(/\s+/).filter((name) => name && name !== layout?.className && name !== `is-layout-${layout?.mode}`) ?? [];
    this.dom.classList.add(...this.classes);
    this.dom.style.cssText = attrs.style ?? "";
    // 追加器和编辑器多出的外壳不参与作者布局；真正的模板/分页子项位于 contentDOM。
    this.contentDOM.className = `npe-query-block__content${layout ? ` is-layout-${layout.mode} ${layout.className}` : ""}`;
    if (attrs.id) this.dom.id = attrs.id;
    else this.dom.removeAttribute("id");
    const empty = isEmptyQuery(this.node, this.codec);
    this.starter.hidden = !empty;
    this.contentDOM.hidden = empty;
    this.contentDOM.style.display = empty ? "none" : "";
    const pos = this.getPos();
    const context = queryDesignContext({ ...this.node.attrs, namespace: this.node.attrs[EXTRA_ATTRS]?.namespace });
    render(empty ? h(QueryStarter, {
      onChoose: this.choose,
      onPattern: pos !== undefined && this.view.editable && canReplaceQueryDesign(this.view.state, pos)
        ? this.choosePattern : undefined,
      patterns: this.context.patterns,
      postType: context.postType,
      namespace: context.namespace,
    }) : null, this.starter);
  }
}

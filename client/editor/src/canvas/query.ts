/** 查询循环的编辑位置。结果选择和预览上下文只留在编辑器，不写进文章。 */
import type { Block } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { Plugin, PluginKey, type EditorState } from "prosemirror-state";
import { Decoration, DecorationSet } from "prosemirror-view";
import { nodeName } from "../schema/schema";
import { blockOf, type Codec } from "../serialize/json";

interface QuerySelection {
  readonly index: number;
  readonly id?: string;
}

interface QueryPreviewState {
  readonly selected: ReadonlyMap<number, QuerySelection>;
  readonly decorations: DecorationSet;
}

export const queryPreviewKey = new PluginKey<QueryPreviewState>("npe-query-preview");

export interface QueryContext {
  readonly node: Node;
  readonly pos: number;
  readonly index: number;
  readonly selectedId?: string;
  readonly template: string | null;
  readonly parent: QueryContext | null;
}

const isQuery = (node: Node) => [nodeName("core/query"), nodeName("core/terms-query"), nodeName("core/comments")].includes(node.type.name);

/** 最近一层循环；嵌套查询分别选择正在编辑的结果。 */
export function queryContext(state: EditorState, pos: number | undefined): QueryContext | null {
  if (pos === undefined) return null;
  const resolved = state.doc.resolve(pos);
  let context: QueryContext | null = null;
  for (let depth = 1; depth <= resolved.depth; depth++) {
    const node = resolved.node(depth);
    if (!isQuery(node)) continue;
    const queryPos = resolved.before(depth);
    const child = depth < resolved.depth ? resolved.node(depth + 1) : resolved.nodeAfter;
    // 评论标题和表单共享文章上下文，只有评论模板及其子块随所选评论变化。
    const template = node.type.name === nodeName("core/comments")
      ? child?.type.name === nodeName("core/comment-template") ? "core/comment-template" : null
      : node.type.name === nodeName("core/terms-query") ? "core/term-template" : "core/post-template";
    const choice = template ? queryPreviewKey.getState(state)?.selected.get(queryPos) : undefined;
    context = {
      node,
      pos: queryPos,
      index: choice?.index ?? 0,
      ...(choice?.id && { selectedId: choice.id }),
      template,
      parent: context,
    };
  }
  return context;
}

/** 各级选择用于动态子块的预览键，避免同一位置的两篇文章复用旧显示。 */
export function querySelectionPath(context: QueryContext | null): (string | number)[] {
  const path = [];
  for (let current = context; current; current = current.parent) path.push(current.selectedId ?? current.index);
  return path;
}

/** 服务器列表已有实体标识，可跨筛选和排序定位编辑的项目。 */
export function queryItemId(item: HTMLElement, kind: string | null): string | undefined {
  if (kind === "core/comment-template") return item.dataset.npCommentId;
  const prefix = kind === "core/term-template" ? "term-" : "post-";
  return Array.from(item.classList).find(name => name.startsWith(prefix) && /^\d+$/.test(name.slice(prefix.length)));
}

export function queryItemIndex(items: readonly HTMLElement[], context: QueryContext): number {
  return context.selectedId
    ? items.findIndex(item => queryItemId(item, context.template) === context.selectedId)
    : Math.min(context.index, items.length - 1);
}

export function queryContextItem(html: string, context: QueryContext): HTMLElement | undefined {
  const items = queryContextItems(html, context);
  return items[queryItemIndex(items, context)];
}

/** 让服务器沿用完整查询条件为模板或其中一个动态区块提供文章上下文。 */
export function queryPreviewBlock(codec: Codec, context: QueryContext, block: Block): Block {
  const wrapped: Block = {
    ...blockOf(codec, context.node),
    children: [
      !context.template || block.type === context.template
        ? block
        : { id: "query-preview-template", type: context.template, children: [block] },
    ],
  };
  return context.parent ? queryPreviewBlock(codec, context.parent, wrapped) : wrapped;
}

/** 从查询渲染结果中取每一篇；不会把嵌套循环的结果误认为外层文章。 */
export function queryItems(html: string, kind: string | null = "core/post-template", directSelector = ".np-block-comments"): HTMLElement[] {
  const template = document.createElement("template");
  template.innerHTML = html;
  if (!kind) {
    const container = template.content.querySelector<HTMLElement>(directSelector);
    return container ? [container] : [];
  }
  const list = template.content.querySelector(kind === "core/comment-template" ? ".np-comment-template" : kind === "core/term-template" ? ".np-term-template" : ".np-post-template");
  if (list && kind === "core/comment-template") {
    return Array.from(list.querySelectorAll<HTMLElement>("li[data-np-comment-id]")).filter(item => item.closest(".np-comment-template") === list);
  }
  return list
    ? Array.from(list.children).filter((item): item is HTMLElement => item instanceof HTMLElement)
    : [];
}

/** 嵌套循环先进入外层当前项。单块预览只取评论自身，评论模板视图可保留完整回复树。 */
export function queryContextItems(html: string, context: QueryContext, includeCommentReplies = false): HTMLElement[] {
  if (context.parent) {
    const parent = queryContextItem(html, context.parent);
    if (!parent) return [];
    html = parent.innerHTML;
  }
  const kind = context.template;
  const items = kind === null && context.node.type.name === nodeName("core/query")
    ? queryItems(html, null, ".np-query") : queryItems(html, kind);
  if (!includeCommentReplies && kind === "core/comment-template") {
    for (const item of items) item.querySelector(":scope > ol.children")?.remove();
  }
  return items;
}

function decorations(doc: Node, selected: ReadonlyMap<number, QuerySelection>): DecorationSet {
  const result: Decoration[] = [];
  const visit = (parent: Node, start: number, context: string | null) => {
    parent.forEach((node, offset) => {
      const pos = start + offset;
      const next =
        isQuery(node)
          ? JSON.stringify([context, node.attrs, selected.get(pos) ?? 0])
          : context;
      if (next !== null && !node.isText) {
        // 查询条件改变时，即使子节点本身未变，也通知其 NodeView 更新预览。
        result.push(Decoration.node(pos, pos + node.nodeSize, {}, { query: next }));
      }
      if (!node.isLeaf) visit(node, pos + 1, next);
    });
  };
  visit(doc, 0, null);
  return DecorationSet.create(doc, result);
}

export function queryPreviewPlugin(): Plugin<QueryPreviewState> {
  return new Plugin<QueryPreviewState>({
    key: queryPreviewKey,
    state: {
      init: (_, state) => ({ selected: new Map(), decorations: decorations(state.doc, new Map()) }),
      apply(tr, previous, oldState) {
        const choice = tr.getMeta(queryPreviewKey) as (QuerySelection & { pos: number }) | undefined;
        if (!tr.docChanged && !choice) return previous;
        const selected = new Map<number, QuerySelection>();
        for (const [pos, selection] of previous.selected) {
          const mapped = tr.mapping.mapResult(pos, 1);
          const node = tr.doc.nodeAt(mapped.pos);
          const oldNode = oldState.doc.nodeAt(pos);
          if (
            node && isQuery(node) &&
            node.type === oldNode?.type &&
            (node.attrs.id ? node.attrs.id === oldNode.attrs.id : !mapped.deleted && node === oldNode)
          ) {
            if (selection.id || JSON.stringify(node.attrs) === JSON.stringify(oldNode.attrs))
              selected.set(mapped.pos, selection);
          }
        }
        if (choice) {
          const current = selected.get(choice.pos);
          const node = tr.doc.nodeAt(choice.pos);
          if (node && isQuery(node) && (current?.id ?? current?.index) !== (choice.id ?? choice.index)) {
            for (const pos of selected.keys())
              if (pos > choice.pos && pos < choice.pos + node.nodeSize) selected.delete(pos);
          }
          const { pos, ...selection } = choice;
          selected.set(pos, selection);
        }
        return { selected, decorations: decorations(tr.doc, selected) };
      },
    },
    props: {
      decorations: (state) => queryPreviewKey.getState(state)?.decorations ?? DecorationSet.empty,
    },
  });
}

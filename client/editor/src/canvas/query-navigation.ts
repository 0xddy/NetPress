/** 查询局部翻页只允许由明确声明兼容能力的实际区块组成。 */
import type { Block } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { Plugin, PluginKey, type EditorState, type Transaction } from "prosemirror-state";
import { effectiveLayout } from "../schema/layout";
import { bindingsOf } from "../bindings/service";
import { EXTRA_ATTRS, nodeName } from "../schema/schema";
import { blockOf, type Codec } from "../serialize/json";

export const queryCompatibilityKey = new PluginKey<{ readonly reset: readonly string[] }>("npe-query-compatibility");

/** 原版画布为无编号的查询补号，复制保留编号，原始正文等到实际保存才更新。 */
export function identifyWordPressQueries(tr: Transaction): void {
  type QueryExtras = {
    query?: { inherit?: unknown };
    queryId?: unknown;
    metadata?: { netpressQuery?: { wordpressPagination?: unknown } };
  };
  const used = new Set<number>();
  const missing: { node: Node; pos: number; extra: QueryExtras; preferred: number }[] = [];
  let index = 0;
  tr.doc.descendants((node, pos) => {
    if (node.type.name !== nodeName("core/query")) return;
    const extra = node.attrs[EXTRA_ATTRS] as QueryExtras | null;
    const projection = extra?.metadata?.netpressQuery;
    if (typeof extra?.query?.inherit !== "boolean" ||
        (projection && typeof projection === "object" && !Array.isArray(projection) &&
          projection.wordpressPagination !== true)) return;

    const id = extra.queryId;
    if (typeof id === "number" && Number.isInteger(id) && id >= 0 && id <= 2147483647) used.add(id);
    else missing.push({ node, pos, extra, preferred: index });
    index++;
  });
  for (const { node, pos, extra, preferred } of missing) {
    let queryId = preferred;
    while (used.has(queryId)) queryId++;
    used.add(queryId);
    tr.setNodeMarkup(pos, undefined, { ...node.attrs, [EXTRA_ATTRS]: { ...extra, queryId } });
  }
}

/** 文章模板的宽幅跟随最近的查询约束布局，不借用更外层查询的条件。 */
export function postTemplateAllowsWidth(state: EditorState, pos: number, codec: Codec): boolean {
  const target = state.doc.resolve(pos);
  for (let depth = target.depth; depth > 0; depth--) {
    const parent = target.node(depth);
    if (parent.type.name !== nodeName("core/query")) continue;
    const definition = codec.definitions.get("core/query");
    return !!definition && effectiveLayout(definition, parent.attrs)?.type === "constrained";
  }
  return false;
}

/** 经序列化树检查，跳过列表说明、标签和文本等画布合成节点。 */
export function querySupportsClientNavigation(node: Node, codec: Codec): boolean {
  const compatible = (block: Block): boolean => {
    const support = codec.definitions.get(block.type)?.supports?.interactivity;
    return (support === true || (support != null && typeof support === "object" && support.clientNavigation === true)) &&
      (block.children ?? []).every(compatible);
  };
  return (blockOf(codec, node).children ?? []).every(compatible);
}

/** 自动回退并入触发它的编辑历史；元数据包含回退的查询 ID，供外壳提示。 */
export function createQueryCompatibilityPlugin(codec: Codec, canEdit: () => boolean): Plugin {
  return new Plugin({
    key: queryCompatibilityKey,
    state: {
      init: () => ({ reset: [] }),
      apply: (tr) => ({ reset: (tr.getMeta(queryCompatibilityKey) as { reset?: readonly string[] } | undefined)?.reset ?? [] }),
    },
    view(view) {
      const needsCheck = () => {
        let pending = false;
        view.state.doc.descendants(node => {
          if (node.type.name === nodeName("core/query") && node.attrs.enhancedPagination === true &&
              !Object.hasOwn(bindingsOf(node), "enhancedPagination") && !querySupportsClientNavigation(node, codec)) pending = true;
        });
        return pending;
      };
      queueMicrotask(() => {
        if (!view.isDestroyed && canEdit() && needsCheck())
          view.dispatch(view.state.tr.setMeta(queryCompatibilityKey, { check: true }));
      });
      return {};
    },
    appendTransaction(transactions, _oldState, state) {
      if (!canEdit() || !transactions.some((tr) => tr.docChanged ||
        (tr.getMeta(queryCompatibilityKey) as { check?: boolean } | undefined)?.check)) return null;
      const tr = state.tr;
      const ids: string[] = [];
      state.doc.descendants((node, pos) => {
        if (node.type.name !== nodeName("core/query") || node.attrs.enhancedPagination !== true ||
          Object.hasOwn(bindingsOf(node), "enhancedPagination") || querySupportsClientNavigation(node, codec)) return;
        tr.setNodeMarkup(pos, undefined, { ...node.attrs, enhancedPagination: false });
        if (typeof node.attrs.id === "string") ids.push(node.attrs.id);
      });
      return tr.docChanged ? tr.setMeta(queryCompatibilityKey, { reset: ids }) : null;
    },
  });
}

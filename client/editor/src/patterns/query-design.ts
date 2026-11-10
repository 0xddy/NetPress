import type { Block, BlockTree } from "@netpress/editor-sdk";
import type { PatternInfo } from "./service";

export interface QueryDesignContext {
  readonly postType: string;
  readonly inherit?: boolean;
  readonly namespace?: string | undefined;
}

export function queryDesignContext(attrs: Block["attrs"]): QueryDesignContext {
  return {
    postType: typeof attrs?.postType === "string" ? attrs.postType : "post",
    inherit: attrs?.inherit === true,
    namespace: typeof attrs?.namespace === "string" ? attrs.namespace : undefined,
  };
}

/** 与原版一样，只使用登记给查询且以查询为第一根的非同步设计。 */
export function queryDesigns(patterns: readonly PatternInfo[], namespace?: string): PatternInfo[] {
  const candidates = patterns.filter((pattern) =>
    !pattern.synced && pattern.content.blocks[0]?.type === "core/query");
  const scoped = namespace && candidates.filter((pattern) => pattern.blockTypes?.includes(`core/query/${namespace}`));
  return scoped && scoped.length > 0 ? scoped : candidates.filter((pattern) => pattern.blockTypes?.includes("core/query"));
}

/** 预览只投影当前内容类型；应用时另外带入当前继承模式和命名空间。 */
export function projectQueryDesign(tree: BlockTree, context: QueryDesignContext): BlockTree {
  const visit = (block: Block): Block => {
    const children = block.children?.map(visit);
    if (block.type !== "core/query") return children ? { ...block, children } : block;
    const { postType, inherit, namespace } = context;
    const query = block.attrs?.query;
    const values = { postType, ...(inherit !== undefined && { inherit }) };
    return {
      ...block,
      attrs: {
        ...block.attrs,
        ...values,
        ...(typeof query === "object" && query !== null && !Array.isArray(query) ? { query: { ...query, ...values } } : {}),
        ...(namespace ? { namespace } : {}),
      },
      ...(children && { children }),
    };
  };
  return { ...tree, blocks: tree.blocks.map(visit) };
}

import { useLayoutEffect, useState } from "preact/hooks";
import type { RelatedDiscussions } from "../../related-discussions";

/** 外部文章状态变化时重画审阅与保存入口，不混入当前文章的 dirty。 */
export function useRelatedDiscussions(store: RelatedDiscussions | undefined) {
  const [, refresh] = useState(0);
  useLayoutEffect(() => store?.subscribe(() => refresh((value) => value + 1)), [store]);
  return store;
}

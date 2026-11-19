/** 页面列表只读取完整站点层级；动态预览不进入文章区块树。 */
import { __, type Block } from "@netpress/editor-sdk";
import { useEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { NodeSelection, type Command } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { closeHistory } from "prosemirror-history";
import { nodeName, EXTRA_ATTRS } from "./schema/schema";
import { safeAddress } from "./canvas/figure-html";
import { isSharedNavigation } from "./canvas/navigation-menu";
import { canInsertChildren, canRemoveBlock } from "./canvas/locks";
import { bindingsOf } from "./bindings/service";
import { blocksToNodes, blockOf, type Codec } from "./serialize/json";
import { findById, newId } from "./serialize/ids";

export interface PageItem {
  readonly id: number;
  readonly parentId: number | null;
  readonly title: string;
  readonly url: string;
}
export interface PageBranch {
  readonly page: PageItem;
  readonly children: readonly PageBranch[];
}
export interface PageListSnapshot {
  readonly pages: readonly PageItem[];
  readonly status: "loading" | "ready" | "error";
}
interface PageResponse {
  items: PageItem[];
  page: number;
  pageSize: number;
  total: number;
  totalPages: number;
}

/** 按服务端稳定顺序逐页加载，分页不一致或重复数据必须失败，不能把部分页面转换成静态菜单。 */
export async function fetchPageList(apiBase: string): Promise<readonly PageItem[]> {
  const pages: PageItem[] = [];
  const seen = new Set<number>();
  let total = -1,
    totalPages = 1;
  for (let page = 1; page <= totalPages; page++) {
    const response = await fetch(
      `${apiBase.replace(/\/+$/, "")}/blocks/page-list?page=${page}&pageSize=100`,
      {
        credentials: "same-origin",
        headers: { Accept: "application/json" },
      },
    );
    if (!response.ok) throw new Error("page-list");
    const body = (await response.json()) as PageResponse;
    if (
      !Array.isArray(body.items) ||
      body.page !== page ||
      !Number.isSafeInteger(body.total) ||
      body.total < 0 ||
      !Number.isSafeInteger(body.totalPages) ||
      body.totalPages < 0 ||
      !Number.isSafeInteger(body.pageSize) ||
      body.pageSize < 1 ||
      (total >= 0 && (body.total !== total || body.totalPages !== totalPages))
    )
      throw new Error("page-list");
    total = body.total;
    totalPages = body.totalPages;
    if (total > 0 && (totalPages < 1 || body.items.length === 0)) throw new Error("page-list");
    for (const item of body.items) {
      if (
        !Number.isSafeInteger(item.id) ||
        item.id <= 0 ||
        seen.has(item.id) ||
        !(item.parentId === null || (Number.isSafeInteger(item.parentId) && item.parentId >= 0)) ||
        typeof item.title !== "string" ||
        typeof item.url !== "string" ||
        !safeAddress(item.url, true)
      )
        throw new Error("page-list");
      seen.add(item.id);
      pages.push(item);
    }
  }
  if (pages.length !== total) throw new Error("page-list");
  const byId = new Map(pages.map((item) => [item.id, item]));
  const verified = new Set<number>();
  for (const item of pages) {
    if (verified.has(item.id)) continue;
    const path = new Set<number>();
    let parent: PageItem | undefined = item;
    while (parent && !verified.has(parent.id)) {
      if (path.has(parent.id)) throw new Error("page-list");
      path.add(parent.id);
      parent = byId.get(parent.parentId ?? 0);
    }
    for (const id of path) verified.add(id);
  }
  return pages;
}

class PageListData {
  snapshot: PageListSnapshot = { pages: [], status: "loading" };
  private listeners = new Set<() => void>();
  constructor(private readonly apiBase: string) {
    this.load();
  }
  private load() {
    this.snapshot = { pages: [], status: "loading" };
    this.notify();
    void fetchPageList(this.apiBase).then(
      (pages) => {
        this.snapshot = { pages, status: "ready" };
        this.notify();
      },
      () => {
        this.snapshot = { pages: [], status: "error" };
        this.notify();
      },
    );
  }
  private notify() {
    for (const listener of this.listeners) listener();
  }
  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    // 重新打开设置或重新挂载该动态块时重试，不添加原生参考没有的按钮。
    if (this.snapshot.status === "error") this.load();
    return () => {
      this.listeners.delete(listener);
    };
  };
}
const datasets = new WeakMap<EditorView, PageListData>();
export function pageListData(view: EditorView, apiBase = "/api/v1") {
  let data = datasets.get(view);
  if (!data) {
    data = new PageListData(apiBase);
    datasets.set(view, data);
  }
  return data;
}
const unloaded: PageListSnapshot = { pages: [], status: "loading" };
export function usePageList(view: EditorView, apiBase?: string, enabled = true) {
  const data = enabled ? pageListData(view, apiBase) : null;
  const [snapshot, setSnapshot] = useState(data?.snapshot ?? unloaded);
  useEffect(() => {
    setSnapshot(data?.snapshot ?? unloaded);
    return data?.subscribe(() => setSnapshot(data.snapshot));
  }, [data]);
  return snapshot;
}
export function pageBranches(pages: readonly PageItem[], parent: number): readonly PageBranch[] {
  const groups = new Map<number, PageItem[]>();
  for (const page of pages) {
    const id = page.parentId ?? 0;
    const group = groups.get(id) ?? [];
    group.push(page);
    groups.set(id, group);
  }
  type MutableBranch = { page: PageItem; children: MutableBranch[] };
  const roots: MutableBranch[] = [];
  const visited = new Set<number>(parent > 0 ? [parent] : []);
  const stack: { id: number; children: MutableBranch[] }[] = [{ id: parent, children: roots }];
  while (stack.length) {
    const current = stack.pop()!;
    for (const page of groups.get(current.id) ?? []) {
      // 外部调用未必来自经过校验的接口快照；循环和重复 id 也不能无限展开。
      if (visited.has(page.id)) continue;
      visited.add(page.id);
      const branch: MutableBranch = { page, children: [] };
      current.children.push(branch);
      stack.push({ id: page.id, children: branch.children });
    }
  }
  return roots;
}
export function pageListNavigation(doc: Node, pos: number): number | null {
  const resolved = doc.resolve(pos);
  for (let depth = resolved.depth; depth > 0; depth--) {
    const parent = resolved.node(depth);
    if (isSharedNavigation(parent)) return null;
    if (parent.type.name === nodeName("core/navigation")) return resolved.before(depth);
  }
  // 共享导航实体本身就是菜单，根里直接保存链接与页面列表。
  const topLevel = doc.type.spec.topLevelBlocks as readonly string[] | undefined;
  return resolved.depth === 0 && topLevel?.includes("core/navigation-link") ? pos : null;
}
/** 选择父级或重置属于一次作者编辑；未编辑的跨站待解析标记保持原样。 */
export function setPageListParent(id: string, parentPageID: number): Command {
  return (state, dispatch, view) => {
    const found = findById(state.doc, id);
    if (
      !found ||
      found.node.type.name !== nodeName("core/page-list") ||
      view?.editable === false ||
      bindingsOf(found.node).parentPageID ||
      !Number.isSafeInteger(parentPageID) ||
      parentPageID < 0
    )
      return false;
    const extra = { ...found.node.attrs[EXTRA_ATTRS] };
    delete extra.wpPendingNavigationTarget;
    if (dispatch) {
      dispatch(
        closeHistory(state.tr).setNodeMarkup(found.pos, undefined, {
          ...found.node.attrs,
          parentPageID,
          [EXTRA_ATTRS]: Object.keys(extra).length ? extra : null,
        }),
      );
      if (view) dispatch(closeHistory(view.state.tr));
    }
    return true;
  };
}
function escapeTitle(title: string) {
  return title
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;")
    .replace(/'/g, "&#39;");
}
/** 转换仅使用完整已解析快照，保留原块身份与扩展，替换一段后选中父导航。 */
export function convertPageList(
  codec: Codec,
  id: string,
  pages: readonly PageItem[],
  expected?: Node,
): Command {
  return (state, dispatch, view) => {
    const found = findById(state.doc, id);
    if (
      !found ||
      found.node.type.name !== nodeName("core/page-list") ||
      view?.editable === false ||
      (expected && !found.node.eq(expected)) ||
      bindingsOf(found.node).parentPageID ||
      !canRemoveBlock(state, found.pos)
    )
      return false;
    const navigation = pageListNavigation(state.doc, found.pos);
    const resolved = state.doc.resolve(found.pos);
      const parent = resolved.depth > 0 ? resolved.before(resolved.depth) : null;
      if (navigation === null || !canInsertChildren(state, parent))
      return false;
    const branches = pageBranches(pages, Number(found.node.attrs.parentPageID ?? 0));
    if (!branches.length) return false;
    const original = blockOf(codec, found.node);
    const toBlock = ({ page, children }: PageBranch): Block => ({
      id: newId(),
      type: children.length ? "core/navigation-submenu" : "core/navigation-link",
      attrs: {
        label: escapeTitle(page.title.trim() ? page.title : __("PageList.NoTitle")),
        url: page.url,
        kind: "post-type",
        entityType: "page",
        targetId: page.id,
      },
      ...(children.length ? { children: children.map(toBlock) } : {}),
    });
    const blocks = branches.map(toBlock);
    const author = { ...original.attrs };
    delete author.parentPageID;
    delete author.wpPendingNavigationTarget;
    blocks[0] = {
      ...original,
      ...blocks[0]!,
      id: original.id,
      attrs: { ...author, ...blocks[0]!.attrs },
    };
    const nodes = blocksToNodes(codec, blocks);
    if (
      !resolved.parent.canReplace(
        resolved.index(),
        resolved.index() + 1,
        state.schema.nodes.doc!.create(null, nodes).content,
      )
    )
      return false;
    if (dispatch) {
      const tr = closeHistory(state.tr).replaceWith(
        found.pos,
        found.pos + found.node.nodeSize,
        nodes,
      );
      tr.setSelection(NodeSelection.create(tr.doc, navigation));
      dispatch(tr.scrollIntoView());
      if (view) dispatch(closeHistory(view.state.tr));
    }
    return true;
  };
}

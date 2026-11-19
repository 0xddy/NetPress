/** 容器的动态新增限制不进入 schema，已有正文与孙级编辑始终保留。 */
import { isHistoryTransaction } from "prosemirror-history";
import type { Node, NodeType } from "prosemirror-model";
import { Plugin, type EditorState, type Transaction } from "prosemirror-state";
import { nodeName, UNKNOWN } from "../schema/schema";

const RESTRICTED_CONTAINERS = new Set([nodeName("core/quote"), nodeName("core/media-text"), nodeName("core/details"), nodeName("core/accordion-panel")]);

function allowedTypes(parent: Node): Set<string> | null {
  if (parent.type.name === nodeName("core/navigation") && parent.attrs.ref != null &&
      parent.attrs.npSharedNavigationEditable !== true)
    return new Set();
  return RESTRICTED_CONTAINERS.has(parent.type.name) && Array.isArray(parent.attrs.allowedBlocks)
    ? new Set(
        parent.attrs.allowedBlocks
          .filter((value: unknown): value is string => typeof value === "string")
          .flatMap((name: string) => [nodeName(name), `unknown:${name}`]),
      )
    : null;
}

export function allowsBlockTypes(parent: Node, types: readonly NodeType[]): boolean {
  const allowed = allowedTypes(parent);
  return !allowed || types.every((type) => allowed.has(type.name));
}

const nameOf = (node: Node) =>
  node.type.name === UNKNOWN && typeof node.attrs.type === "string"
    ? `unknown:${node.attrs.type}`
    : node.type.name;

export function allowsBlockNodes(parent: Node, nodes: readonly Node[]): boolean {
  const allowed = allowedTypes(parent);
  return !allowed || nodes.every((node) => allowed.has(nameOf(node)));
}

/** 单实例只限制新增，不拒绝打开既有多实例正文；历史由原事务恢复。 */
export function permitsMultipleBlocks(tr: Transaction, state: Pick<EditorState, "doc">): boolean {
  if (!tr.docChanged || isHistoryTransaction(tr)) return true;
  const count = (doc: Node) => {
    const counts = new Map<string, number>();
    doc.descendants((node) => {
      if (node.type.spec.multiple === false)
        counts.set(node.type.name, (counts.get(node.type.name) ?? 0) + 1);
    });
    return counts;
  };
  const before = count(state.doc),
    after = count(tr.doc);
  return [...after].every(([name, total]) => total <= Math.max(1, before.get(name) ?? 0));
}
export function canAddBlockType(doc: Node, type: NodeType): boolean {
  if (type.spec.multiple !== false) return true;
  let found = false;
  doc.descendants((node) => {
    if (node.type === type) found = true;
  });
  return !found;
}

/** 只审核已有受限容器的新增直接孩子；身份多重集也能识别补 ID 之前的重复副本。 */
export function permitsAllowedBlocks(tr: Transaction, state: Pick<EditorState, "doc">): boolean {
  if (!permitsMultipleBlocks(tr, state)) return false;
  if (!tr.docChanged || isHistoryTransaction(tr)) return true;
  const containers = new Map<unknown, Node>();
  state.doc.descendants((node) => {
    if (RESTRICTED_CONTAINERS.has(node.type.name) && node.attrs.id)
      containers.set(node.attrs.id, node);
  });
  let valid = true;
  tr.doc.descendants((node) => {
    if (!valid) return false;
    const before = RESTRICTED_CONTAINERS.has(node.type.name)
      ? containers.get(node.attrs.id)
      : undefined;
    if (before === node) return false;
    const allowed = before && allowedTypes(node);
    if (!before || !allowed) return;
    const counts = new Map<unknown, Map<string, number>>();
    before.forEach((child) => {
      const types = counts.get(child.attrs.id) ?? new Map<string, number>();
      types.set(nameOf(child), (types.get(nameOf(child)) ?? 0) + 1);
      counts.set(child.attrs.id, types);
    });
    node.forEach((child, _offset, index) => {
      const types = counts.get(child.attrs.id);
      const remaining = types?.get(nameOf(child)) ?? 0;
      if (remaining) types!.set(nameOf(child), remaining - 1);
      else {
        const old = index < before.childCount ? before.child(index) : null;
        const oldTypes = old && counts.get(old.attrs.id);
        const oldCount = oldTypes?.get(nameOf(child)) ?? 0;
        // 补 ID 或修正重复身份不是新增正文，仍须消耗旧槽位，不能借此多复制一块。
        if (
          old &&
          oldCount &&
          nameOf(old) === nameOf(child) &&
          old.content.eq(child.content) &&
          old.sameMarkup(
            child.type.create({ ...child.attrs, id: old.attrs.id }, child.content, child.marks),
          )
        )
          oldTypes!.set(nameOf(child), oldCount - 1);
        else if (!allowed.has(nameOf(child))) valid = false;
      }
    });
    return valid;
  });
  return valid;
}

/** 覆盖原生 Enter、粘贴、拖放和第三方命令；不重写合法原事务。 */
export function allowedBlocksPlugin(): Plugin {
  return new Plugin({
    filterTransaction: permitsAllowedBlocks,
    appendTransaction(transactions, _old, state) {
      if (!transactions.some((tr) => tr.docChanged)) return null;
      let tr: Transaction | null = null;
      state.doc.descendants((node, pos) => {
        if (node.type.name !== nodeName("core/quote")) return;
        node.forEach((child, offset, index) => {
          if (index > 0 && child.attrs.quoteLead === true) {
            tr ??= state.tr;
            tr.setNodeAttribute(pos + 1 + offset, "quoteLead", false);
          }
        });
      });
      return tr;
    },
  });
}

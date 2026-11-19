/** 原生 ancestor 限制允许中间容器；保留既有孤立导入块，拒绝新增非法放置。 */
import { isHistoryTransaction } from "prosemirror-history";
import type { Node, NodeType } from "prosemirror-model";
import { Plugin, type EditorState, type Transaction } from "prosemirror-state";
import { ReplaceStep } from "prosemirror-transform";

export function allowsAncestor(doc: Node, pos: number, type: NodeType): boolean {
  const required = type.spec.ancestor as readonly string[] | undefined;
  if (!required?.length) return true;
  const resolved = doc.resolve(pos);
  for (let depth = resolved.depth; depth > 0; depth--)
    if (required.includes(resolved.node(depth).type.name)) return true;
  return false;
}

function invalidAncestors(doc: Node): Map<unknown, number> {
  const invalid = new Map<unknown, number>();
  const visit = (node: Node, ancestors: readonly string[]) => {
    const required = node.type.spec.ancestor as readonly string[] | undefined;
    if (required?.length && !required.some((name) => ancestors.includes(name))) {
      const key = node.attrs.id ? `${node.type.name}:${String(node.attrs.id)}` : node;
      invalid.set(key, (invalid.get(key) ?? 0) + 1);
    }
    if (!node.isLeaf) {
      const next = [...ancestors, node.type.name];
      node.forEach((child) => visit(child, next));
    }
  };
  visit(doc, []);
  return invalid;
}

export function permitsAncestors(tr: Transaction, state: Pick<EditorState, "doc">): boolean {
  if (!tr.docChanged || isHistoryTransaction(tr)) return true;
  const structural = tr.steps.some((step, index) => {
    if (!(step instanceof ReplaceStep)) {
      let changed = false;
      step.getMap().forEach(() => {
        changed = true;
      });
      return changed;
    }
    const before = tr.docs[index]!;
    const from = before.resolve(step.from),
      to = before.resolve(step.to);
    if (!from.sameParent(to)) return true;
    let block = false;
    step.slice.content.forEach((node) => {
      if (node.isBlock) block = true;
    });
    return block;
  });
  if (!structural) return true;
  const before = invalidAncestors(state.doc);
  return [...invalidAncestors(tr.doc)].every(([key, count]) => count <= (before.get(key) ?? 0));
}

export function ancestorPlugin(): Plugin {
  return new Plugin({ filterTransaction: permitsAncestors });
}

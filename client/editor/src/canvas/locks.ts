/** 区块锁定约束编辑结构；正文仍可编辑，撤销与重做照常恢复历史。 */
import type { Node } from "prosemirror-model";
import { closeHistory, isHistoryTransaction } from "prosemirror-history";
import { Plugin, type Command, type EditorState, type Transaction } from "prosemirror-state";
import { blockEditingMode, editedSectionId, editingDocument, hasEditingRestrictions, type EditingContext } from "./editing-mode";

export const TEMPLATE_DESIGN_META = "npe.template-design";

/** 已解析继承关系的锁定选项。 */
export interface BlockLock {
  readonly move: boolean;
  readonly remove: boolean;
}

export type TemplateLock = "all" | "insert" | "contentOnly" | false;

/** 容器自己的模板锁优先；显式 false 可解除从外层继承的模板锁。 */
export function templateLockFor(context: EditingContext, parentPos: number | null): TemplateLock {
  if (parentPos === null) return false;
  const doc = editingDocument(context);
  const activeSection = editedSectionId(context);
  const $inside = doc.resolve(parentPos + 1);
  for (let depth = $inside.depth; depth > 0; depth--) {
    const value: unknown = $inside.node(depth).attrs.templateLock;
    if (value === "contentOnly" && activeSection && $inside.node(depth).attrs.id === activeSection) return false;
    if (value === "all" || value === "insert" || value === "contentOnly" || value === false) return value;
  }
  return false;
}

/** 单项显式 true / false 覆盖父容器的模板锁。 */
export function lockAt(context: EditingContext, pos: number): BlockLock {
  const doc = editingDocument(context);
  const node = doc.nodeAt(pos);
  const $pos = doc.resolve(pos);
  const inherited = templateLockFor(context, $pos.depth > 0 ? $pos.before() : null);
  if (blockEditingMode(context, pos) !== "default" || inherited === "contentOnly") return { move: true, remove: true };
  const own = node?.attrs.lock as Partial<BlockLock> | null | undefined;
  return {
    move: typeof own?.move === "boolean" ? own.move : inherited === "all",
    remove: typeof own?.remove === "boolean" ? own.remove : inherited !== false,
  };
}

export function canMoveBlock(context: EditingContext, pos: number): boolean {
  return !lockAt(context, pos).move;
}

export function canRemoveBlock(context: EditingContext, pos: number): boolean {
  const $pos = editingDocument(context).resolve(pos);
  if ($pos.nodeAfter?.type.name === "core_tab_panel" && $pos.parent.type.name === "core_tab_panels" && $pos.parent.childCount === 1) return false;
  return !lockAt(context, pos).remove;
}

export function canInsertChildren(context: EditingContext, parentPos: number | null): boolean {
  if (parentPos === null ? editedSectionId(context) !== null : blockEditingMode(context, parentPos) !== "default") return false;
  return templateLockFor(context, parentPos) === false;
}

/** 命令的选区是同父级的一段完整区块；不把子块锁升级成父块锁。 */
export function canChangeBlocks(
  context: EditingContext,
  from: number,
  to: number,
  kind: keyof BlockLock,
): boolean {
  const doc = editingDocument(context);
  const $from = doc.resolve(from);
  let pos = from;
  for (let index = $from.index(); pos < to && index < $from.parent.childCount; index++) {
    if (lockAt(context, pos)[kind]) return false;
    pos += $from.parent.child(index).nodeSize;
  }
  return true;
}

/** 按稳定 ID 应用弹窗结果；模板锁未传时保持原值，null 清除本容器的模板锁。 */
export function setBlockLock(
  id: string,
  lock: BlockLock,
  templateLock?: TemplateLock | null,
): Command {
  return (state, dispatch) => {
    let found: { node: Node; pos: number } | null = null;
    state.doc.descendants((node, pos) => {
      if (node.attrs.id === id) found = { node, pos };
      return found === null;
    });
    if (found === null) return false;
    const { node, pos } = found as { node: Node; pos: number };
    if (blockEditingMode(state, pos) !== "default") return false;
    const attrs: Record<string, unknown> = { ...node.attrs, lock: { ...node.attrs.lock, ...lock } };
    if (templateLock !== undefined) attrs.templateLock = templateLock;
    dispatch?.(closeHistory(state.tr).setNodeMarkup(pos, undefined, attrs));
    return true;
  };
}

interface Entry {
  readonly node: Node;
  readonly pos: number;
  readonly parent: string | null;
}

/** 复制事务中 ID 在补 ID 插件运行前会短暂重复，因此同一 ID 可有多个位置。 */
function indexBlocks(doc: Node): Map<string, Entry[]> {
  const entries = new Map<string, Entry[]>();
  const walk = (parent: Node, start: number, parentId: string | null) => {
    parent.forEach((node, offset) => {
      if (!node.isBlock) return;
      const pos = start + offset;
      const id = node.attrs.id as string | null | undefined;
      if (id) {
        const same = entries.get(id) ?? [];
        same.push({ node, pos, parent: parentId });
        entries.set(id, same);
      }
      walk(node, pos + 1, id ?? parentId);
    });
  };
  walk(doc, 0, null);
  return entries;
}

/** 是否向已有容器加入了新区块（重复 ID 的副本也算新增）。 */
function addedChildren(before: Node, after: Node): boolean {
  const counts = new Map<unknown, number>();
  before.forEach((node) => {
    if ("id" in node.attrs) counts.set(node.attrs.id, (counts.get(node.attrs.id) ?? 0) + 1);
  });
  let added = false;
  after.forEach((node) => {
    if (!("id" in node.attrs)) return;
    const count = counts.get(node.attrs.id) ?? 0;
    if (count === 0) added = true;
    else counts.set(node.attrs.id, count - 1);
  });
  return added;
}

function permitsTransaction(tr: Transaction, state: EditorState): boolean {
  if (!tr.docChanged || isHistoryTransaction(tr) || tr.getMeta(TEMPLATE_DESIGN_META) === true) return true;
  const { doc, selection } = state;
  let hasLocks = hasEditingRestrictions(state);
  doc.descendants((node) => {
    hasLocks ||=
      node.attrs.lock?.move === true ||
      node.attrs.lock?.remove === true ||
      node.attrs.templateLock === "all" ||
      node.attrs.templateLock === "insert" ||
      node.attrs.templateLock === "contentOnly";
    return !hasLocks;
  });
  if (!hasLocks) return true;
  const activeSection = editedSectionId(state);
  if (activeSection && addedChildren(doc, tr.doc)) {
    let remains = false;
    tr.doc.descendants(node => { remains ||= node.attrs.id === activeSection; return !remains; });
    if (remains) return false;
  }
  const before = indexBlocks(doc);
  const after = indexBlocks(tr.doc);
  const wrapped = tr.getMeta("npe.block-wrap") as { from: number; to: number } | undefined;
  const corresponding = (id: string, old: Entry): Entry | undefined => {
    const candidates = after.get(id);
    return candidates?.find((entry) => entry.pos === tr.mapping.map(old.pos, 1)) ?? candidates?.[0];
  };
  for (const [id, [old]] of before) {
    if (!old) continue;
    const current = corresponding(id, old);
    const sameType = current?.node.type === old.node.type;
    // 移动或删除整个父容器是父块的操作，内部块的锁不反向锁住父块。
    const parent = old.parent === null ? undefined : before.get(old.parent)?.[0];
    const nextParent = parent && corresponding(old.parent!, parent);
    // 删除最后一个子块时，ProseMirror 可能连空父块一并收起；这不等于用户选中了整个父块。
    const parentSelected =
      parent && selection.from <= parent.pos && selection.to >= parent.pos + parent.node.nodeSize;
    const parentStayed =
      !parentSelected ||
      (nextParent?.node.type === parent!.node.type &&
        nextParent.pos === tr.mapping.map(parent!.pos, 1));
    if (parentStayed) {
      const lock = lockAt(state, old.pos);
      if (lock.remove && (!sameType || current?.parent !== old.parent)) return false;
      if (
        lock.move &&
        !(wrapped && old.pos >= wrapped.from && old.pos < wrapped.to) &&
        current &&
        sameType &&
        (current.parent !== old.parent || current.pos !== tr.mapping.map(old.pos, 1))
      )
        return false;
    }
    if (
      sameType &&
      current &&
      !canInsertChildren(state, old.pos) &&
      addedChildren(old.node, current.node)
    )
      return false;
  }
  return true;
}

/** 统一处理原生删除、合并、剪切、粘贴、输入规则及拖放，避免绕过菜单命令。 */
export function blockLocksPlugin(): Plugin {
  return new Plugin({ filterTransaction: permitsTransaction });
}

/** 区块锁定约束编辑结构；正文仍可编辑，撤销与重做照常恢复历史。 */
import type { Node, NodeType } from "prosemirror-model";
import { closeHistory, isHistoryTransaction } from "prosemirror-history";
import { Plugin, type Command, type EditorState, type Transaction } from "prosemirror-state";
import { blockEditingMode, editedSectionId, editingDocument, hasEditingRestrictions, hasExplicitEditingLock, isTemplatePartContentOnly, type EditingContext } from "./editing-mode";
import { nodeName } from "../schema/schema";
import { canAddNavigationSubmenuAt } from "./navigation-depth";

export const TEMPLATE_DESIGN_META = "npe.template-design";

/** 已解析继承关系的锁定选项。 */
export interface BlockLock {
  readonly move: boolean;
  readonly remove: boolean;
}

export type TemplateLock = "all" | "insert" | "contentOnly" | false;
const paragraph = nodeName("core/paragraph");

/** 手风琴条目和标签组的直属外壳由专用命令维护。 */
export function hasFixedChildren(node: Node | null): boolean {
  return node?.type.name === "core_accordion_item" || node?.type.name === "core_tabs";
}

function paragraphs(parent: Node): number {
  let count = 0;
  parent.forEach(child => { if (child.type.name === paragraph) count++; });
  return count;
}

function partContentContainer(context: EditingContext, parentPos: number | null): boolean {
  return parentPos !== null && blockEditingMode(context, parentPos) === "contentOnly";
}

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
function resolveBlockLock(context: EditingContext, pos: number, includeFixedChildren: boolean): BlockLock {
  const doc = editingDocument(context);
  const node = doc.nodeAt(pos);
  const $pos = doc.resolve(pos);
  if (includeFixedChildren && hasFixedChildren($pos.parent)) return { move: true, remove: true };
  const parentPos = $pos.depth > 0 ? $pos.before() : null;
  const inherited = templateLockFor(context, parentPos);
  const mode = blockEditingMode(context, pos);
  const own = node?.attrs.lock as Partial<BlockLock> | null | undefined;
  if (mode === "contentOnly" && isTemplatePartContentOnly(context) && inherited !== "contentOnly") {
    const contentParent = partContentContainer(context, parentPos);
    return {
      move: own?.move ?? (inherited === "all" || !contentParent),
      remove: own?.remove ?? (inherited !== false || !(contentParent || node?.type.name === paragraph && paragraphs($pos.parent) > 1)),
    };
  }
  if (mode !== "default" || inherited === "contentOnly") return { move: true, remove: true };
  return {
    move: typeof own?.move === "boolean" ? own.move : inherited === "all",
    remove: typeof own?.remove === "boolean" ? own.remove : inherited !== false,
  };
}

export function lockAt(context: EditingContext, pos: number): BlockLock {
  return resolveBlockLock(context, pos, true);
}

export function canMoveBlock(context: EditingContext, pos: number): boolean {
  return !lockAt(context, pos).move;
}

export function canRemoveBlock(context: EditingContext, pos: number): boolean {
  const $pos = editingDocument(context).resolve(pos);
  if ($pos.nodeAfter?.type.name === "core_tab_panel" && $pos.parent.type.name === "core_tab_panels" && $pos.parent.childCount === 1) return false;
  return !lockAt(context, pos).remove;
}

export function canInsertChildren(context: EditingContext, parentPos: number | null, types?: readonly NodeType[]): boolean {
  if (parentPos !== null) {
    const doc = editingDocument(context);
    const parent = doc.nodeAt(parentPos);
    if (hasFixedChildren(parent)) return false;
    const submenu = nodeName("core/navigation-submenu");
    if (parent?.type.name === submenu && types?.some(type => type.name === submenu) &&
        !canAddNavigationSubmenuAt(doc, parentPos)) return false;
  }
  return canInsertByTemplateLock(context, parentPos, types);
}

/** 检查作者与编辑模式的锁，供专用命令补齐缺失的标签外壳。 */
export function canInsertByTemplateLock(context: EditingContext, parentPos: number | null, types?: readonly NodeType[]): boolean {
  if (isTemplatePartContentOnly(context)) {
    if (templateLockFor(context, parentPos) !== false ||
        parentPos !== null && hasExplicitEditingLock(context, parentPos)) return false;
    const contentParent = partContentContainer(context, parentPos);
    const doc = editingDocument(context);
    const parent = parentPos === null ? doc : doc.nodeAt(parentPos);
    if (!parent || !(contentParent || paragraphs(parent))) return false;
    return !types || types.every(type => type.spec.contentRole === true && (contentParent || type.name === paragraph));
  }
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
  let removedParagraphs = 0;
  for (let index = $from.index(); pos < to && index < $from.parent.childCount; index++) {
    if (lockAt(context, pos)[kind]) return false;
    const child = $from.parent.child(index);
    if (kind === "remove" && child.type.name === paragraph) removedParagraphs++;
    pos += child.nodeSize;
  }
  return !removedParagraphs || !isTemplatePartContentOnly(context) ||
    partContentContainer(context, $from.depth > 0 ? $from.before() : null) ||
    removedParagraphs < paragraphs($from.parent);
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
function addedChildren(before: Node, after: Node): NodeType[] {
  const counts = new Map<unknown, number>();
  before.forEach((node) => {
    if ("id" in node.attrs) counts.set(node.attrs.id, (counts.get(node.attrs.id) ?? 0) + 1);
  });
  const added: NodeType[] = [];
  after.forEach((node) => {
    if (!("id" in node.attrs)) return;
    const count = counts.get(node.attrs.id) ?? 0;
    if (count === 0) added.push(node.type);
    else counts.set(node.attrs.id, count - 1);
  });
  return added;
}

function permitsChildren(state: EditorState, parentPos: number | null, before: Node, after: Node): boolean {
  const added = addedChildren(before, after);
  if (added.length && !canInsertByTemplateLock(state, parentPos, added)) return false;
  return !isTemplatePartContentOnly(state) || partContentContainer(state, parentPos) ||
    paragraphs(before) === 0 || paragraphs(after) > 0;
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
  if (isTemplatePartContentOnly(state) && !permitsChildren(state, null, doc, tr.doc)) return false;
  if (activeSection && addedChildren(doc, tr.doc).length) {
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
      // 固定外壳按直属结构检查，移动整个条目或标签组时不限制内部位置映射。
      const lock = resolveBlockLock(state, old.pos, false);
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
      !permitsChildren(state, old.pos, old.node, current.node)
    )
      return false;
  }
  return true;
}

/** 统一处理原生删除、合并、剪切、粘贴、输入规则及拖放，避免绕过菜单命令。 */
export function blockLocksPlugin(): Plugin {
  return new Plugin({ filterTransaction: permitsTransaction });
}

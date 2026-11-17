/**
 * 样板的文档操作（纯 ProseMirror 命令）：插样板、把选中的区块换成同步样板、脱离同步。
 * 都是一个事务（撤销一步回去）；界面在 inserter/ 与 toolbar/ 里。
 */
import type { Block, BlockTree } from "@netpress/editor-sdk";
import { Fragment, type Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, Selection, type Command, type EditorState, type Transaction } from "prosemirror-state";
import { blockSpan, definitionOf, globalInsertionPoint, insertionPoint, setBlockMarkup } from "../canvas/blocks";
import { allowsBlockNodes, allowsBlockTypes } from "../canvas/allowed-blocks";
import { blockEditingMode, sectionMetadata, type EditingContext } from "../canvas/editing-mode";
import { canChangeBlocks, canInsertChildren, lockAt, TEMPLATE_DESIGN_META } from "../canvas/locks";
import { EXTRA_ATTRS, NAME_ATTR, nodeName } from "../schema/schema";
import { blockOf, blocksToNodes, treeToDoc, type Codec } from "../serialize/json";
import { findById, newId } from "../serialize/ids";
import { PATTERN_REF, type PatternInfo } from "./service";
import { projectPattern } from "./overrides";
import { projectQueryDesign, queryDesignContext } from "./query-design";

// WordPress 核心区块元数据中明确声明 supports.reusable 为 false 的类型。
const NON_REUSABLE_CORE_BLOCKS = new Set([
  "core/button", "core/column", "core/comment-template", "core/comments-pagination",
  "core/comments-pagination-next", "core/comments-pagination-numbers", "core/comments-pagination-previous",
  "core/footnotes", "core/freeform", "core/home-link", "core/legacy-widget", "core/missing",
  "core/navigation-link", "core/navigation-submenu", "core/page-list", "core/page-list-item",
  "core/playlist-track", "core/post-navigation-link", "core/post-template", "core/query-no-results",
  "core/query-pagination", "core/query-pagination-next", "core/query-pagination-numbers",
  "core/query-pagination-previous", "core/social-link", "core/template-part", "core/term-template", "core/widget-group",
]);

/** 区块的深拷贝，为每层分配新 ID；未知区块的原始子树也有独立身份。 */
export function copyBlocks(blocks: readonly Block[]): Block[] {
  const strip = (block: Block): Block => {
    const { children, ...rest } = block;
    return children
      ? { ...rest, id: newId(), children: children.map(strip) }
      : { ...rest, id: newId() };
  };
  return (JSON.parse(JSON.stringify(blocks)) as Block[]).map(strip);
}

/** 指向样板的引用块；schema 里没有这种节点（离线用的本地镜像）给 null。 */
export function patternRefNode(codec: Codec, ref: number): Node | null {
  const type = codec.schema.nodes[nodeName(PATTERN_REF)];
  return type ? type.create({ ref }) : null;
}

/** 是不是同步样板的引用块。 */
export function isPatternRef(node: Node): boolean {
  return node.type.name === nodeName(PATTERN_REF);
}

/** 实例正文只写引用的内容映射；外层编辑器继续负责历史、草稿和保存。 */
export function setPatternInstanceContent(pos: number, content: Readonly<Record<string, unknown>>, separate = false): Command {
  return (state, dispatch, view) => {
    const node = state.doc.nodeAt(pos);
    if (!node || !isPatternRef(node) || view?.editable === false || node.attrs.lock?.editing === true ||
        blockEditingMode(state, pos) === "disabled") return false;
    const value = Object.keys(content).length > 0 ? content : null;
    if (JSON.stringify(node.attrs.content ?? null) === JSON.stringify(value)) return false;
    if (dispatch) {
      const transaction = separate ? closeHistory(state.tr) : state.tr;
      dispatch(setBlockMarkup(transaction, pos, { ...node.attrs, content: value }));
      if (separate && view && !view.isDestroyed) view.dispatch(closeHistory(view.state.tr));
    }
    return true;
  };
}

/** 样板插进来是哪些节点：同步样板是一个引用块，别的是内容的副本（不认识的类型照树里的规矩进未知节点）。 */
export function patternNodes(codec: Codec, pattern: PatternInfo): Node[] {
  if (pattern.synced && pattern.id !== null) {
    const ref = patternRefNode(codec, pattern.id);
    if (ref) return [ref];
  }
  return blocksToNodes(codec, copyBlocks(pattern.content.blocks));
}

/** 选区里的区块（创建样板时发给服务端）：[from, to) 是同一个父节点里的几个完整区块。 */
export function spanBlocks(codec: Codec, doc: Node, from: number, to: number): Block[] {
  const blocks: Block[] = [];
  doc.slice(from, to).content.forEach((node) => blocks.push(blockOf(codec, node)));
  return blocks;
}

/** 画布、列表和提交共用创建条件；锁住移除的区块仍可保存为非同步副本。 */
export function patternCreationMode(codec: Codec, state: EditorState, from: number, to: number): "synced" | "unsynced" | null {
  if (from < 0 || from >= to || to > state.doc.content.size) return null;
  const $from = state.doc.resolve(from);
  const $to = state.doc.resolve(to);
  const parent = $from.parent;
  const start = $from.index();
  const end = $to.index();
  const ref = codec.schema.nodes[nodeName(PATTERN_REF)];
  if ($to.parent !== parent || $from.textOffset || $to.textOffset || !ref ||
      !canInsertChildren(state, $from.depth ? $from.before() : null, [ref]) ||
      !allowsBlockTypes(parent, [ref]) || !parent.canReplaceWith(start, end, ref)) return null;
  const first = $from.nodeAfter;
  if (end === start + 1 && first && (isPatternRef(first) || sectionMetadata(first).patternName)) return null;
  for (let index = start, pos = from; index < end; index++) {
    const node = parent.child(index);
    const definition = definitionOf(codec, node.type);
    if (!definition || definition.parent?.length || NON_REUSABLE_CORE_BLOCKS.has(definition.name) ||
        blockEditingMode(state, pos) !== "default") return null;
    pos += node.nodeSize;
  }
  return canChangeBlocks(state, from, to, "remove") ? "synced" : "unsynced";
}

/** 当前区块或同父级多选中，可以从工具栏或列表创建样板的完整范围。 */
export function patternCreationSpan(codec: Codec, state: EditorState) {
  const span = blockSpan(state);
  return span && patternCreationMode(codec, state, span.from, span.to) ? span : null;
}

/** 非同步样板的单块来源保留原区块，并记录可供列表显示、再次分离的名称。 */
export function markUnsyncedPattern(state: EditorState, from: number, to: number, pattern: PatternInfo): Transaction | null {
  const node = state.doc.nodeAt(from);
  if (!node || from + node.nodeSize !== to) return null;
  const metadata = { ...sectionMetadata(node), patternName: pattern.name, name: pattern.title };
  const attrs: Record<string, unknown> = { ...node.attrs, [NAME_ATTR]: pattern.title };
  if ("metadata" in node.attrs) attrs.metadata = metadata;
  else attrs[EXTRA_ATTRS] = { ...node.attrs[EXTRA_ATTRS], metadata };
  return setBlockMarkup(closeHistory(state.tr), from, attrs);
}

/** 把 [from, to)（同一父节点里的完整区块，或一个位置）换成这些节点，选中换进来的第一块。放不下给 false。 */
function replaceRange(context: EditingContext, tr: Transaction, from: number, to: number, nodes: readonly Node[], allowEmpty = false): boolean {
  if (nodes.length === 0 && (!allowEmpty || from === to)) return false;
  const $from = tr.doc.resolve(from);
  const $to = tr.doc.resolve(to);
  if ($from.parent !== $to.parent) return false;
  if (
    !canInsertChildren(context, $from.depth > 0 ? $from.before() : null) ||
    (from !== to && !canChangeBlocks(context, from, to, "remove"))
  )
    return false;
  const fragment = Fragment.from(nodes);
  if (!allowsBlockNodes($from.parent, nodes)) return false;
  if (!$from.parent.canReplace($from.index(), $to.index(), fragment)) return false;
  tr.replaceWith(from, to, fragment);
  const $start = tr.doc.resolve(from);
  tr.setSelection(Selection.findFrom($start, 1) ?? Selection.near($start));
  tr.scrollIntoView();
  return true;
}

/** 在插入点插样板（插入器的「样板」页签）：位置规则与插区块相同（见 insertionPoint）。 */
export function insertPattern(
  codec: Codec,
  pattern: PatternInfo,
  at?: number,
  allowOuter = false,
): Command {
  return (state, dispatch) => {
    const nodes = patternNodes(codec, pattern);
    const point = allowOuter ? globalInsertionPoint(state, nodes, at) : insertionPoint(state, at);
    if (!point) return false;
    const tr = state.tr;
    if (!replaceRange(state, tr, point.from, point.to, nodes)) return false;
    dispatch?.(tr);
    return true;
  };
}

/** 用样板替换区域正文。仍走已有插入限制、移除锁和文档事务。 */
export function replaceWithPattern(codec: Codec, pattern: PatternInfo): Command {
  return (state, dispatch) => {
    const nodes = patternNodes(codec, pattern);
    const tr = closeHistory(state.tr);
    if (!replaceRange(state, tr, 0, state.doc.content.size, nodes)) return false;
    dispatch?.(tr);
    return true;
  };
}

/** 查询的换版式入口与提交都遵守选区位置、插入限制和移除／移动锁。 */
export function canReplaceQueryDesign(state: EditorState, pos: number): boolean {
  if (state.doc.nodeAt(pos)?.type.name !== nodeName("core/query")) return false;
  const lock = lockAt(state, pos);
  const $pos = state.doc.resolve(pos);
  return !lock.move && !lock.remove && canInsertChildren(state, $pos.depth > 0 ? $pos.before() : null);
}

/** 复用通用样板替换事务，选中新查询；旧筛选与外壳由新设计接管。 */
export function replaceQueryDesign(codec: Codec, id: string, pattern: PatternInfo): Command {
  return (state, dispatch, view) => {
    const found = findById(state.doc, id);
    if (!found || view?.editable === false || !canReplaceQueryDesign(state, found.pos) ||
        pattern.synced || pattern.content.blocks[0]?.type !== "core/query") return false;
    const context = queryDesignContext(blockOf(codec, found.node).attrs);
    const blocks = copyBlocks(projectQueryDesign(pattern.content, context).blocks);
    if (blocks.length === 1) {
      const root = blocks[0]!;
      const metadata = root.attrs?.metadata;
      blocks[0] = {
        ...root,
        name: root.name ?? pattern.title,
        attrs: {
          ...root.attrs,
          metadata: {
            ...(typeof metadata === "object" && metadata !== null && !Array.isArray(metadata) ? metadata : {}),
            patternName: pattern.name,
            categories: pattern.categories,
          },
        },
      };
    }
    const nodes = blocksToNodes(codec, blocks);
    const tr = closeHistory(state.tr);
    if (!replaceRange(state, tr, found.pos, found.pos + found.node.nodeSize, nodes)) return false;
    tr.setSelection(NodeSelection.create(tr.doc, found.pos));
    dispatch?.(tr);
    if (dispatch && view && !view.isDestroyed) view.dispatch(closeHistory(view.state.tr));
    return true;
  };
}

/** 切换模板的整页设计。区块锁继续限制设计内部的手工操作。 */
export function replaceTemplateDesign(codec: Codec, pattern: PatternInfo): Command {
  return (state, dispatch) => {
    if (!pattern.content.blocks.length) return false;
    const design = treeToDoc(codec, { ...pattern.content, blocks: copyBlocks(pattern.content.blocks) });
    const tr = closeHistory(state.tr).replaceWith(0, state.doc.content.size, design.content);
    for (const key of Object.keys(design.attrs)) tr.setDocAttribute(key, design.attrs[key]);
    tr.setSelection(Selection.atStart(tr.doc));
    dispatch?.(tr.setMeta(TEMPLATE_DESIGN_META, true));
    return true;
  };
}

/** 把 [from, to) 换成指向样板的引用块（创建同步样板之后）。 */
export function replaceWithPatternRef(
  codec: Codec,
  from: number,
  to: number,
  ref: number,
): Command {
  return (state, dispatch) => {
    const node = patternRefNode(codec, ref);
    const tr = closeHistory(state.tr);
    if (!node || !replaceRange(state, tr, from, to, [node])) return false;
    tr.setSelection(NodeSelection.create(tr.doc, from));
    dispatch?.(tr);
    return true;
  };
}

/** 脱离同步：按实例值展开独立区块，空样板移除引用。 */
export function detachPatternRef(codec: Codec, pos: number, tree: BlockTree): Command {
  return (state, dispatch) => {
    const node = state.doc.nodeAt(pos);
    if (!node || !isPatternRef(node)) return false;
    const independent = (block: Block): Block => {
      const rest = { ...block };
      delete rest.bindings;
      const attrs = { ...rest.attrs };
      delete attrs.wpBindingDeclarations;
      if (attrs.metadata && typeof attrs.metadata === "object" && !Array.isArray(attrs.metadata)) {
        const metadata = { ...attrs.metadata } as Record<string, unknown>;
        delete metadata.id;
        delete metadata.bindings;
        if (Object.keys(metadata).length) attrs.metadata = metadata;
        else delete attrs.metadata;
      }
      return { ...rest, attrs, ...(block.children && { children: block.children.map(independent) }) };
    };
    let nodes = blocksToNodes(codec, copyBlocks(projectPattern(tree, node.attrs.content).blocks.map(independent)));
    const $pos = state.doc.resolve(pos);
    const paragraph = codec.schema.nodes[nodeName("core/paragraph")];
    if (nodes.length === 0 && !$pos.parent.canReplace($pos.index(), $pos.index() + 1) && paragraph) nodes = [paragraph.create()];
    const tr = closeHistory(state.tr);
    if (!replaceRange(state, tr, pos, pos + node.nodeSize, nodes, true)) return false;
    const last = nodes.at(-1);
    if (last && NodeSelection.isSelectable(last)) {
      const end = tr.mapping.map(pos + node.nodeSize, 1);
      tr.setSelection(NodeSelection.create(tr.doc, end - last.nodeSize));
    }
    dispatch?.(tr);
    return true;
  };
}

/**
 * 找引用块现在的位置（读原样板是异步的，回来时文档可能变了）：先看原来的位置，不对就按区块 id 找。
 * 找不到给 null。
 */
export function findPatternRef(doc: Node, id: unknown, ref: unknown, hint: number): number | null {
  const same = (node: Node | null | undefined) =>
    node !== null &&
    node !== undefined &&
    isPatternRef(node) &&
    node.attrs.ref === ref &&
    (id === null || id === undefined || node.attrs.id === id);
  if (hint >= 0 && hint < doc.content.size && same(doc.nodeAt(hint))) return hint;
  if (id === null || id === undefined) return null;
  let found: number | null = null;
  doc.descendants((node, pos) => {
    if (found !== null) return false;
    if (same(node)) found = pos;
    return found === null;
  });
  return found;
}

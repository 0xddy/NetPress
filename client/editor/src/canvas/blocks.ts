import { convertShortcodeGallery } from "./shortcode";
import { columnsFromLayout, gridFromColumns } from "./column-transforms";
import { directMediaReplacement, directMediaTransformNames, isMediaLayout } from "./media-transforms";
import { __ } from "@netpress/editor-sdk";
import { fileMedia, fileMediaScopes } from "./file";
import { gifImageId, gifVideoSource } from "./gif-video";
import { safeAddress } from "./figure-html";
import type { MediaInfo } from "../media/service";
import { finiteBlocked } from "./finite";
import { finiteTemplate } from "./finite";
import { editingDocument, type EditingContext } from "./editing-mode";
/**
 * 区块级操作（第 5 周）：当前区块（工具栏锚点）、同级多选范围、移动 / 重复 / 删除 / 变换 / 包进 / 在前后插入 / 插入新区块。
 * 全是纯 ProseMirror 命令（state, dispatch），界面在 ui/ 与 toolbar/ 里；界面层只负责把这些命令挂到按钮和快捷键上。
 */
import { Fragment, type Node, type NodeType } from "prosemirror-model";
import { allowsAncestor } from "./ancestors";
import { closeHistory } from "prosemirror-history";
import {
  AllSelection,
  type Command,
  type EditorState,
  NodeSelection,
  Selection,
  TextSelection,
  type Transaction,
} from "prosemirror-state";
import { DETAILS_SUMMARY, TABLE_SETUP, canvasModel, hasPlainInlineContent, PLAYLIST_CAPTION } from "../schema/canvas";
import { colorCounterpart } from "../schema/colors";
import { spacingBindingBlocked, SPACING_ATTRIBUTES } from "../schema/spacing";
import { layoutBindingBlocked } from "../schema/layout";
import { imageDimension } from "../schema/dimensions";
import type { AttributeType, BlockDefinition } from "../schema/definitions";
import {
  BINDINGS_ATTR,
  EXTRA_ATTRS,
  NAME_ATTR,
  VISIBILITY_ATTR,
  UNKNOWN,
  INLINE_MATH,
  FOOTNOTE,
  canvasKind,
  nodeName,
} from "../schema/schema";
import { captionedNode, tableRows, type Codec } from "../serialize/json";
import { canChangeBlocks, canInsertChildren, canRemoveBlock } from "./locks";
import { bindingsOf } from "../bindings/service";
import { newId } from "../serialize/ids";
import { codeInlineFragment, parseInline, serializeInline } from "../serialize/inline";
import { SiblingSelection } from "./block-selection";
import {
  allowsBlockNodes,
  allowsBlockTypes,
  canAddBlockType,
  permitsMultipleBlocks,
} from "./allowed-blocks";

/** 命令只用得到文档与选区；EditorState 与 Transaction 都满足。 */
export interface DocState {
  readonly doc: Node;
  readonly selection: Selection;
}

/** 当前区块：工具栏锚在它上面，移动 / 删除 / 变换都作用于它。 */
export interface BlockTarget {
  readonly node: Node;
  /** 节点前的位置。 */
  readonly pos: number;
  /** 节点后的位置。 */
  readonly end: number;
  /** 节点深度（顶层为 1）。 */
  readonly depth: number;
  readonly parent: Node;
  /** 在父节点里的序号。 */
  readonly index: number;
}

/** 完整的同级区块范围。普通文字选区仍沿用顶层多选规则。 */
export interface BlockRange {
  readonly from: number;
  readonly to: number;
  readonly count: number;
  readonly parent: Node;
  /** 第一个区块在父节点里的序号。 */
  readonly index: number;
}

/** 自由容器：孩子可以是任何区块（文档、分组、栏）；多列与列表的孩子是固定类型，不算。 */
export function isFreeContainer(type: NodeType): boolean {
  return type.name === "doc" || type.spec.freeContainer === true;
}

/**
 * 当前区块的边界：父级是自由容器的节点算一个区块；按钮组里的每个按钮也各算一个
 * 按钮与列表项都有自己的属性和工具栏，栏仍归其容器。
 */
function isTargetBoundary(parent: NodeType): boolean {
  return (
    isFreeContainer(parent) ||
    ["core/accordion", "core/accordion-item", "core/tabs", "core/tab-panels"].some(name => parent.name === nodeName(name)) ||
    parent.name === nodeName("core/buttons") ||
    parent.name === nodeName("core/navigation") ||
    parent.name === nodeName("core/navigation-submenu") ||
    parent.name === nodeName("core/list")
  );
}

/**
 * 当前区块。节点选区就是选中的那个节点（列表视图点一行、Esc 选中整块）；
 * 光标在文字里时，取最深的可独立选择区块；嵌套列表定位实际正在编辑的列表项。
 */
export function blockTarget(state: DocState): BlockTarget | null {
  const sel = state.selection;
  if (sel instanceof NodeSelection && sel.node.isBlock) {
    const $pos = sel.$from;
    if (
      $pos.index() === 0 &&
      ((sel.node.attrs.quoteLead === true && $pos.parent.type.name === nodeName("core/quote")) ||
        (sel.node.type.name === nodeName("core/paragraph") &&
          [nodeName("core/list-item"), nodeName("core/navigation-submenu")].includes(
            $pos.parent.type.name,
          )))
    )
      return {
        node: $pos.parent,
        pos: $pos.before(),
        end: $pos.after(),
        depth: $pos.depth,
        parent: $pos.node(-1),
        index: $pos.index(-1),
      };
    return {
      node: sel.node,
      pos: sel.from,
      end: sel.to,
      depth: $pos.depth + 1,
      parent: $pos.parent,
      index: $pos.index(),
    };
  }
  const $from = sel.$from;
  if ($from.depth === 0) {
    // 间隙光标 / 全选：落在文档层，取后面那个节点
    const node = state.doc.nodeAt($from.pos);
    if (!node || !node.isBlock) return null;
    return {
      node,
      pos: $from.pos,
      end: $from.pos + node.nodeSize,
      depth: 1,
      parent: state.doc,
      index: $from.index(0),
    };
  }
  let depth = 1;
  for (let d = 1; d <= $from.depth; d++) if (isTargetBoundary($from.node(d - 1).type)) depth = d;
  if (
    depth > 1 &&
    $from.node(depth).type.name === nodeName("core/paragraph") &&
    $from.node(depth - 1).type.name === nodeName("core/navigation-submenu") &&
    $from.index(depth - 1) === 0
  )
    depth--;
  if (
    depth > 1 &&
    $from.node(depth).attrs.quoteLead === true &&
    $from.node(depth - 1).type.name === nodeName("core/quote") &&
    $from.index(depth - 1) === 0
  )
    depth--;
  return {
    node: $from.node(depth),
    pos: $from.before(depth),
    end: $from.after(depth),
    depth,
    parent: $from.node(depth - 1),
    index: $from.index(depth - 1),
  };
}

function atBlockStart(pos: number, $p: { depth: number; start(d: number): number }): boolean {
  for (let d = $p.depth; d >= 1; d--) {
    if ($p.start(d) !== pos) return false;
    pos--;
  }
  return true;
}

function atBlockEnd(pos: number, $p: { depth: number; end(d: number): number }): boolean {
  for (let d = $p.depth; d >= 1; d--) {
    if ($p.end(d) !== pos) return false;
    pos++;
  }
  return true;
}

function childPos(parent: Node, index: number): number {
  let pos = 0;
  for (let i = 0; i < index; i++) pos += parent.child(i).nodeSize;
  return pos;
}

/** 显式整块选区返回同级范围；跨顶层的文字选区和全选仍沿用原有规则。 */
export function blockRange(state: DocState): BlockRange | null {
  const sel = state.selection;
  const doc = state.doc;
  if (sel instanceof AllSelection)
    return doc.childCount > 1
      ? { from: 0, to: doc.content.size, count: doc.childCount, index: 0, parent: doc }
      : null;
  if (sel instanceof SiblingSelection)
    return {
      from: sel.from,
      to: sel.to,
      index: sel.$from.index(),
      count: sel.$to.index() - sel.$from.index(),
      parent: sel.$from.parent,
    };
  if (sel.empty || sel instanceof NodeSelection) return null;
  const $from = sel.$from;
  const $to = sel.$to;
  if ($from.depth === 0 || $to.depth === 0) return null;
  let first = $from.index(0);
  let last = $to.index(0);
  // 选区尾巴刚好落在下一块开头、或起点在上一块末尾：那一块没真被选中
  if (last > first && atBlockStart($to.pos, $to)) last--;
  if (last > first && atBlockEnd($from.pos, $from)) first++;
  if (last <= first) return null;
  const from = childPos(doc, first);
  const to = childPos(doc, last) + doc.child(last).nodeSize;
  return { from, to, count: last - first + 1, index: first, parent: doc };
}

/** 只访问范围里的同级节点，位置为文档坐标。 */
export function forEachSelectedBlock(
  range: BlockRange,
  visit: (node: Node, pos: number) => void,
): void {
  let pos = range.from;
  for (let i = range.index; i < range.index + range.count; i++) {
    const node = range.parent.child(i);
    visit(node, pos);
    pos += node.nodeSize;
  }
}

/** 命令作用的那一段：多选范围，或当前区块。 */
export interface BlockSpan {
  readonly from: number;
  readonly to: number;
  readonly parent: Node;
  readonly index: number;
  readonly count: number;
}

/** 多选优先，其次当前区块。 */
export function blockSpan(state: DocState): BlockSpan | null {
  const range = blockRange(state);
  if (range) return range;
  const target = blockTarget(state);
  return target
    ? { from: target.pos, to: target.end, parent: target.parent, index: target.index, count: 1 }
    : null;
}

function shiftSelection(sel: Selection, doc: Node, delta: number): Selection {
  if (sel instanceof SiblingSelection)
    return SiblingSelection.fromJSON(doc, { anchor: sel.anchor + delta, head: sel.head + delta });
  if (sel instanceof NodeSelection) return NodeSelection.create(doc, sel.from + delta);
  if (sel instanceof AllSelection) return new AllSelection(doc);
  return TextSelection.create(doc, sel.anchor + delta, sel.head + delta);
}

/** 上移 / 下移：与相邻的兄弟换位置，选区跟着走，并断开此前的输入历史。 */
export function moveBlocks(dir: -1 | 1): Command {
  return (state, dispatch) => {
    const span = blockSpan(state);
    if (!span || !canChangeBlocks(state, span.from, span.to, "move")) return false;
    const lastIndex = span.index + span.count - 1;
    if (dir < 0 ? span.index === 0 : lastIndex >= span.parent.childCount - 1) return false;
    const sibling = span.parent.child(dir < 0 ? span.index - 1 : lastIndex + 1);
    const content = state.doc.slice(span.from, span.to).content;
    const adjacent = Fragment.from(sibling);
    const swapped = dir < 0 ? content.append(adjacent) : adjacent.append(content);
    const startIndex = dir < 0 ? span.index - 1 : span.index;
    if (!span.parent.canReplace(startIndex, startIndex + span.count + 1, swapped)) return false;
    if (dispatch) {
      // 分开记录移除和插入，使锁与稳定 ID 插件能区分被搬动的区块和原地保留的兄弟。
      const insertAt = span.from + dir * sibling.nodeSize;
      const tr = closeHistory(state.tr).delete(span.from, span.to).insert(insertAt, content);
      tr.setSelection(shiftSelection(state.selection, tr.doc, dir * sibling.nodeSize));
      dispatch(tr.scrollIntoView());
    }
    return true;
  };
}

/** 重复一份：副本紧跟在后面，id 由补 id 插件重发，选区移到副本上。 */
export const duplicateBlocks: Command = (state, dispatch) => {
  const span = blockSpan(state);
  if (!span) return false;
  const $from = state.doc.resolve(span.from);
  const content = state.doc.slice(span.from, span.to).content;
  const children: Node[] = [];
  content.forEach((node) => children.push(node));
  if (!canInsertChildren(state, $from.depth > 0 ? $from.before() : null, children.map(node => node.type))) return false;
  if (!allowsBlockNodes(span.parent, children)) return false;
  const after = span.index + span.count;
  if (!span.parent.canReplace(after, after, content)) return false;
  if (!permitsMultipleBlocks(state.tr.insert(span.to, content), state)) return false;
  if (dispatch) {
    const tr = state.tr.insert(span.to, content);
    tr.setSelection(shiftSelection(state.selection, tr.doc, span.to - span.from));
    dispatch(tr.scrollIntoView());
  }
  return true;
};

/** 删除选中的区块；删光了容器会补一个空段落（schema 要求至少一个区块），光标落在前一块末尾。 */
export const removeBlocks: Command = (state, dispatch) => {
  const span = blockSpan(state);
  if (!span || !canChangeBlocks(state, span.from, span.to, "remove")) return false;
  if (dispatch) {
    const tr = state.tr.delete(span.from, span.to);
    const pos = Math.min(span.from, tr.doc.content.size);
    tr.setSelection(Selection.near(tr.doc.resolve(pos), -1));
    dispatch(tr.scrollIntoView());
  }
  return true;
};

/** 在前面 / 后面插一个空段落并把光标放进去；父级放不下段落（多列里）就不做。 */
export function insertParagraph(where: "before" | "after"): Command {
  return (state, dispatch) => {
    const span = blockSpan(state);
    const paragraph = state.schema.nodes[nodeName("core/paragraph")];
    if (!span || !paragraph) return false;
    if (!allowsBlockTypes(span.parent, [paragraph])) return false;
    const $from = state.doc.resolve(span.from);
    if (!canInsertChildren(state, $from.depth > 0 ? $from.before() : null, [paragraph])) return false;
    const index = where === "before" ? span.index : span.index + span.count;
    if (!span.parent.canReplaceWith(index, index, paragraph)) return false;
    if (dispatch) {
      const pos = where === "before" ? span.from : span.to;
      const tr = state.tr.insert(pos, paragraph.create());
      tr.setSelection(TextSelection.create(tr.doc, pos + 1));
      dispatch(tr.scrollIntoView());
    }
    return true;
  };
}

/** 原生容器在同级插入时使用自己的默认子块，其余位置使用段落。 */
const adjacentTypes: Readonly<Record<string, string>> = {
  "core/accordion": "core/accordion-item",
  "core/columns": "core/column",
  "core/gallery": "core/image",
  "core/list": "core/list-item",
  "core/navigation": "core/navigation-link",
  "core/navigation-submenu": "core/navigation-link",
};

/** 在选区边界插入，不把无法放入父容器的区块退回上一层。 */
export function insertAdjacentBlock(
  codec: Codec, where: "before" | "after", inserted?: (title: string) => void,
): Command {
  return (state, dispatch, view) => {
    if (view?.editable === false) return false;
    const span = blockSpan(state);
    if (!span) return false;
    const parent = definitionOf(codec, span.parent.type)?.name ?? "";
    const definition = codec.definitions.get(adjacentTypes[parent] ?? "core/paragraph");
    const type = definition && codec.schema.nodes[nodeName(definition.name)];
    const pos = where === "before" ? span.from : span.to;
    if (!definition || !type || !canInsertAt(state, pos, type)) return false;
    if (!dispatch) return true;

    const attrs = definition.name === "core/navigation-link"
      ? { kind: "post-type", entityType: "page" } : undefined;
    const node = createBlockNode(codec, definition, attrs, true);
    if (!node) return false;
    const tr = closeHistory(state.tr.insert(pos, node));
    if (!node.isTextblock && node.childCount === 0 && NodeSelection.isSelectable(node))
      tr.setSelection(NodeSelection.create(tr.doc, pos));
    else selectInserted(tr, node, pos);
    dispatch(tr.scrollIntoView());
    if (!view || view.state.doc !== state.doc) inserted?.(definition.title);
    return true;
  };
}

const CONTAINER_TRANSFORMS = ["core/columns", "core/details"] as const;

function canReplaceContainer(state: EditorState, span: BlockSpan, type: NodeType, checkContentRole = true): boolean {
  const $from = state.doc.resolve(span.from);
  return canChangeBlocks(state, span.from, span.to, "remove") &&
    canInsertChildren(state, $from.depth > 0 ? $from.before() : null, checkContentRole ? [type] : undefined) &&
    allowsAncestor(state.doc, span.from, type) &&
    allowsBlockTypes(span.parent, [type]) &&
    span.parent.canReplaceWith(span.index, span.index + span.count, type);
}

/** 将同级区块包进容器，保留原子树和区块 ID。 */
export function wrapBlocks(
  codec: Codec,
  name: "core/group" | "core/quote" | (typeof CONTAINER_TRANSFORMS)[number],
  layout?: Readonly<Record<string, unknown>>,
): Command {
  return (state, dispatch, view) => {
    const span = blockSpan(state);
    const type = codec.schema.nodes[nodeName(name)];
    if (!span || !type || (view && (view.isDestroyed || !view.editable))) return false;
    const structuralTransform = name !== "core/group";
    const source = span.count === 1 ? span.parent.child(span.index) : null;
    if (
      (structuralTransform && source?.type === type) ||
      (name === "core/columns" && span.count > 6) ||
      !canReplaceContainer(state, span, type, structuralTransform)
    )
      return false;
    const content = state.doc.slice(span.from, span.to).content;
    if (name === "core/quote") {
      for (let index = 0; index < content.childCount; index++) {
        if (content.child(index).type === type) return false;
      }
    }
    // 变换事务先分配新 ID，避免补号事务重映射容器的节点选区。
    const allocateId = dispatch ? newId : () => null;
    let wrapper: Node;
    try {
      if (name === "core/columns") {
        const specialized = source ? columnsFromLayout(codec, source, type, allocateId) : undefined;
        if (specialized === null) return false;
        if (specialized) {
          wrapper = specialized;
        } else {
          const column = codec.schema.nodes[nodeName("core/column")];
          if (!column) return false;
          const width = `${Number((100 / span.count).toFixed(2))}%`;
          const columns: Node[] = [];
          content.forEach((child) => columns.push(column.createChecked({ id: allocateId(), width }, child)));
          wrapper = type.createChecked({ id: allocateId() }, columns);
        }
      } else if (name === "core/details") {
        const summary = codec.schema.nodes[DETAILS_SUMMARY];
        if (!summary) return false;
        wrapper = type.createChecked({ id: allocateId() }, Fragment.from(summary.create()).append(content));
      } else if (name === "core/quote") {
        wrapper = type.createChecked({ id: allocateId() }, content);
      } else {
        wrapper = type.createChecked(layout ? { id: newId(), layout } : null, content);
      }
    } catch {
      return false;
    }
    if (dispatch) {
      const tr = state.tr;
      if (structuralTransform) closeHistory(tr);
      tr.replaceWith(span.from, span.to, wrapper);
      // 包进新容器是变换；已按移除锁检查，不把它当作跨容器拖动。
      tr.setMeta("npe.block-wrap", { from: span.from, to: span.to });
      tr.setSelection(
        structuralTransform || layout
          ? NodeSelection.create(tr.doc, span.from)
          : Selection.near(tr.doc.resolve(span.from + 1), 1),
      );
      dispatch(tr.scrollIntoView());
    }
    return true;
  };
}

/** 仅 Columns 可转换成 Grid 变体。 */
export function columnsGridVariation(codec: Codec, target: BlockTarget) {
  return target.node.type.name === "core_columns"
    ? codec.definitions.get("core/group")?.variations?.find((item) => item.name === "group-grid")
    : undefined;
}

export function transformColumnsToGrid(codec: Codec): Command {
  return (state, dispatch, view) => {
    if (view && (view.isDestroyed || !view.editable)) return false;
    const span = blockSpan(state);
    const type = codec.schema.nodes[nodeName("core/group")];
    if (!span || span.count !== 1 || !type || !canReplaceContainer(state, span, type)) return false;
    const source = span.parent.child(span.index);
    if (source.type.name !== "core_columns") return false;
    let grid: Node;
    try {
      grid = gridFromColumns(source, type, dispatch ? newId : () => null);
    } catch {
      return false;
    }
    if (dispatch) {
      const tr = closeHistory(state.tr).replaceWith(span.from, span.to, grid);
      tr.setMeta("npe.block-wrap", { from: span.from, to: span.to });
      dispatch(tr.setSelection(NodeSelection.create(tr.doc, span.from)).scrollIntoView());
    }
    return true;
  };
}

const definitionCache = new WeakMap<Codec, Map<string, BlockDefinition>>();

/** 解除当前分组或引用，原位保留子区块与出处，并遵守父容器和子块的限制。 */
export const ungroupBlocks: Command = (state, dispatch) => {
  const target = blockTarget(state);
  const span = blockSpan(state);
  if (
    !target ||
    !span ||
    span.count !== 1 ||
    span.from !== target.pos ||
    !["core_group", "core_quote"].includes(target.node.type.name)
  )
    return false;
  const { node, pos } = target;
  const $pos = state.doc.resolve(pos);
  const paragraph = state.schema.nodes.core_paragraph;
  const quote = node.type.name === "core_quote";
  if (quote && (!paragraph || Object.keys(bindingsOf(node)).length > 0 || finiteBlocked(state, pos, true))) return false;
  const content = quote && paragraph ? Fragment.from(quoteChildrenWithCitation(node, paragraph, dispatch ? newId : () => null)) : node.content;
  const children: Node[] = [];
  content.forEach((child) => children.push(child));
  if (
    children.length === 0 ||
    !canRemoveBlock(state, pos) ||
    !canInsertChildren(state, $pos.depth > 0 ? $pos.before() : null) ||
    !canInsertChildren(state, pos) ||
    !canChangeBlocks(state, pos + 1, pos + node.nodeSize - 1, "move") ||
    !canChangeBlocks(state, pos + 1, pos + node.nodeSize - 1, "remove") ||
    !allowsBlockNodes($pos.parent, children) ||
    !$pos.parent.canReplace($pos.index(), $pos.index() + 1, content)
  )
    return false;
  if (dispatch) {
    const tr = closeHistory(state.tr).replaceWith(pos, pos + node.nodeSize, content);
    tr.setSelection(
      children.length > 1
        ? SiblingSelection.betweenBlocks(
            tr.doc,
            pos,
            pos + content.size - children.at(-1)!.nodeSize,
          )
        : NodeSelection.create(tr.doc, pos),
    );
    dispatch(tr.scrollIntoView());
  }
  return true;
};

/** 节点类型对应的区块定义（未知节点与 text 给 undefined）。 */
export function definitionOf(codec: Codec, type: NodeType): BlockDefinition | undefined {
  let map = definitionCache.get(codec);
  if (!map) {
    map = new Map();
    for (const definition of codec.definitions.values())
      map.set(nodeName(definition.name), definition);
    definitionCache.set(codec, map);
  }
  return map.get(type.name);
}

/** 区块里的文字段：文本区块是它自己的行内内容；引用 / 列表是每一段；原子没有。 */
export function inlineContents(codec: Codec, node: Node): Fragment[] {
  if (node.type.name === UNKNOWN) return [];
  const definition = definitionOf(codec, node.type);
  if (!definition) return [];
  switch (definition.content.kind) {
    case "inline":
      if (hasPlainInlineContent(definition)) {
        const inline: Node[] = [];
        node.content.forEach((child) => {
          if (!child.isText) {
            inline.push(child);
            return;
          }
          child.text!.split("\n").forEach((line, index) => {
            if (index) inline.push(codec.schema.nodes.hard_break!.create());
            if (line) inline.push(codec.schema.text(line, child.marks));
          });
        });
        return [Fragment.from(inline)];
      }
      return [node.content];
    case "none":
      return [];
    default: {
      const out: Fragment[] = [];
      node.forEach((child) => out.push(...inlineContents(codec, child)));
      return out;
    }
  }
}

function quoteAttribution(node: Node, paragraph: NodeType): Fragment {
  const citation = String(node.attrs.citation ?? "");
  if (!citation) return Fragment.empty;
  return node.type.name === "core_quote" && node.attrs.citationFormat !== "html"
    ? Fragment.from(paragraph.schema.text(citation))
    : parseInline(paragraph.schema, citation, paragraph.create(), true);
}

function quoteChildrenWithCitation(node: Node, paragraph: NodeType, id: () => string | null): Node[] {
  const children: Node[] = [];
  node.forEach((child) => children.push(child.attrs.quoteLead
    ? child.type.create({ ...child.attrs, quoteLead: false }, child.content) : child));
  const citation = quoteAttribution(node, paragraph);
  if (citation.size) children.push(paragraph.create({ id: id() }, citation));
  return children;
}

function quoteTargets(from: string): readonly string[] {
  if (from === "core/quote") return ["core/pullquote", "core/paragraph", "core/verse", "core/group"];
  if (from === "core/pullquote" || from === "core/verse") return ["core/quote"];
  return [];
}

/** 引用正文的分行在诗歌中是换行符，在普通富文本中是可见换行。 */
function quoteBreaks(content: Fragment, paragraph: NodeType, literal: boolean): Fragment {
  const schema = paragraph.schema;
  const inline: Node[] = [];
  content.forEach((child) => {
    if (literal && child.type === schema.nodes.hard_break) {
      inline.push(schema.text("\n", child.marks));
    } else if (!literal && child.isText && child.text?.includes("\n")) {
      child.text.split("\n").forEach((line, index) => {
        if (index) inline.push(schema.nodes.hard_break!.create());
        if (line) inline.push(schema.text(line, child.marks));
      });
    } else inline.push(child);
  });
  return Fragment.from(inline);
}

function joinQuoteLines(parts: readonly Fragment[], separator: Node): Fragment {
  const split = Fragment.from(separator);
  return parts.reduce((result, part, index) => (index ? result.append(split) : result).append(part), Fragment.empty);
}

function quoteParagraphs(codec: Codec, node: Node, paragraph: NodeType, id: () => string | null): Node[] | null {
  const children: Node[] = [];
  for (const child of quoteChildrenWithCitation(node, paragraph, id)) {
    if (child.type === paragraph) {
      children.push(child);
    } else if (child.type.name === "core_quote") {
      const nested = quoteParagraphs(codec, child, paragraph, id);
      if (!nested) return null;
      children.push(...nested);
    } else if (child.type.name === "core_pullquote") {
      const citation = quoteAttribution(child, paragraph);
      if (child.content.size || !citation.size) children.push(paragraph.create({ id: child.attrs.id }, child.content));
      if (citation.size) children.push(paragraph.create({ id: id() }, citation));
    } else if (["core_heading", "core_list", "core_verse", "core_preformatted", "core_code"].includes(child.type.name)) {
      const inline = inlineContents(codec, child);
      for (const [index, content] of inline.entries()) {
        children.push(paragraph.create({ ...child.attrs, id: index === 0 ? child.attrs.id : id() }, quoteBreaks(content, paragraph, false)));
      }
    } else return null;
  }
  return children;
}

function quoteReplacement(
  codec: Codec,
  node: Node,
  type: NodeType,
  attrs: Readonly<Record<string, unknown>>,
  id: () => string | null,
): Node[] | null {
  const paragraph = codec.schema.nodes.core_paragraph;
  if (!paragraph) return null;
  const common = { id: node.attrs.id, lock: node.attrs.lock, [NAME_ATTR]: node.attrs[NAME_ATTR],
    [VISIBILITY_ATTR]: node.attrs[VISIBILITY_ATTR], [EXTRA_ATTRS]: node.attrs[EXTRA_ATTRS], ...attrs };
  if (type.name === "core_quote") {
    const rich = node.type.name === "core_pullquote";
    const wrapper = rich ? { ...node.attrs, ...common, className: null, citationFormat: "html" } : common;
    return [type.createChecked(wrapper, paragraph.create({ id: id() }, quoteBreaks(node.content, paragraph, false)))];
  }
  if (type.name === "core_pullquote") {
    const parts: Fragment[] = [];
    for (let index = 0; index < node.childCount; index++) {
      const child = node.child(index);
      if (child.type !== paragraph) return null;
      parts.push(child.content);
    }
    const citation = serializeInline(codec.schema, quoteAttribution(node, paragraph));
    return [type.createChecked({ ...node.attrs, ...common, className: null, citation },
      joinQuoteLines(parts, codec.schema.nodes.hard_break!.create()))];
  }
  if (type.name === "core_group") {
    return [type.createChecked({ anchor: node.attrs.anchor, ...common }, quoteChildrenWithCitation(node, paragraph, id))];
  }
  const paragraphs = quoteParagraphs(codec, node, paragraph, id);
  if (!paragraphs?.length) return null;
  if (type.name === "core_verse") {
    // 诗歌没有出处字段，保留为末行，避免转换时丢失作者已写内容。
    const lines = paragraphs.filter((child) => child.content.size).map((child) => quoteBreaks(child.content, paragraph, true));
    return [type.createChecked(common, joinQuoteLines(lines, codec.schema.text("\n")))];
  }
  const first = paragraphs[0]!;
  paragraphs[0] = paragraph.createChecked({ ...first.attrs, ...common }, first.content);
  return paragraphs;
}

function transformQuote(
  codec: Codec,
  state: EditorState,
  dispatch: Parameters<Command>[1],
  target: BlockTarget,
  type: NodeType,
  attrs: Readonly<Record<string, unknown>>,
): boolean {
  const span = blockSpan(state);
  const { node, pos } = target;
  if (!span || span.count !== 1 || span.from !== pos || !canReplaceContainer(state, span, type) ||
      finiteBlocked(state, pos, true) || Object.keys(bindingsOf(node)).length > 0) return false;
  if (node.type.name === "core_quote" && type.name !== "core_group") {
    let removable = true;
    node.descendants((child, offset) => {
      if (child.isBlock && (!canRemoveBlock(state, pos + 1 + offset) || Object.keys(bindingsOf(child)).length > 0)) removable = false;
      return removable;
    });
    if (!removable) return false;
  }
  let replacement: Fragment;
  try {
    const nodes = quoteReplacement(codec, node, type, attrs, dispatch ? newId : () => null);
    if (!nodes || !allowsBlockNodes(span.parent, nodes)) return false;
    replacement = Fragment.from(nodes);
  } catch {
    return false;
  }
  if (!span.parent.canReplace(span.index, span.index + 1, replacement)) return false;
  if (dispatch) {
    const tr = closeHistory(state.tr).replaceWith(span.from, span.to, replacement);
    tr.setSelection(NodeSelection.create(tr.doc, span.from));
    dispatch(tr.scrollIntoView());
  }
  return true;
}

/** 能互相变换的文本区块（定义里有的才列）。 */
export const TRANSFORM_TARGETS: readonly string[] = [
  "core/paragraph",
  "core/heading",
  "core/list",
  "core/quote",
  "core/pullquote",
  "core/preformatted",
  "core/verse",
  "core/code",
];

function supportsTextTransform(from: string, to: string): boolean {
  if (from === to) return true;
  if (from === "core/pullquote") return ["core/paragraph", "core/heading"].includes(to);
  if (to === "core/pullquote") return ["core/paragraph", "core/heading"].includes(from);
  if (from === "core/preformatted") return ["core/paragraph", "core/code", "core/verse"].includes(to);
  if (to === "core/preformatted") return ["core/paragraph", "core/code", "core/verse"].includes(from);
  if (from === "core/verse" || to === "core/verse") return from === "core/paragraph" || to === "core/paragraph";
  return true;
}

/** 不能表达成文本的子块及引文不能在类型转换中被悄悄丢弃。 */
function canFlatten(codec: Codec, node: Node): boolean {
  const definition = definitionOf(codec, node.type);
  if (!definition || definition.content.kind === "none" || isMediaLayout(node)) return false;
  if (definition.name === "core/quote" && node.attrs.citation) return false;
  if (definition.content.kind === "inline") return true;
  let valid = true;
  node.forEach((child) => {
    if (!canFlatten(codec, child)) valid = false;
  });
  return valid;
}

/** 当前区块能直接变成哪些类型；原子区块仅开放已实现的原生变换。 */
export function transformOptions(codec: Codec, target: BlockTarget): BlockDefinition[] {
  const from = definitionOf(codec, target.node.type);
  const mediaOptions = directMediaTransformNames(target.node).flatMap((name) => {
    const definition = codec.definitions.get(name);
    const type = codec.schema.nodes[nodeName(name)];
    return definition && type && allowsBlockTypes(target.parent, [type]) &&
      target.parent.canReplaceWith(target.index, target.index + 1, type) ? [definition] : [];
  });
  if (isMediaLayout(target.node) || from?.name === "core/group") return mediaOptions;
  if (from?.name === "core/shortcode") {
    const gallery = codec.definitions.get("core/gallery");
    return gallery ? [gallery] : [];
  }
  if (from?.name === "core/post-author")
    return ["core/post-author-name", "core/post-author-biography"].map(name => codec.definitions.get(name))
      .filter((item): item is BlockDefinition => !!item && !!codec.schema.nodes[nodeName(item.name)]
        && allowsBlockTypes(target.parent, [codec.schema.nodes[nodeName(item.name)]!]));
  if (from?.name === "core/file") {
    const service = fileMediaScopes.get(codec);
    const info = service ? fileMedia.get(service)?.get(target.node.attrs.media) : undefined;
    const kind = info && info.url === target.node.attrs.href ? info.mimeType.split("/")[0] : "";
    const name = ["audio", "video", "image"].includes(kind!) ? `core/${kind}` : "";
    const definition = codec.definitions.get(name); const type = codec.schema.nodes[nodeName(name)];
    return definition && type && allowsBlockTypes(target.parent, [type]) ? [definition] : [];
  }
  if (["core/audio", "core/video", "core/image"].includes(from?.name ?? "")) {
    const file = codec.definitions.get("core/file"); const type = codec.schema.nodes.core_file;
    const option = file && type && allowsBlockTypes(target.parent, [type]) ? [file] : [];
    if (from?.name !== "core/audio") return [...option, ...mediaOptions];
    const playlist = codec.definitions.get("core/playlist"); const playlistType = codec.schema.nodes.core_playlist;
    return [...option, ...(playlist && playlistType && allowsBlockTypes(target.parent, [playlistType]) ? [playlist] : [])];
  }
  if (from?.name === "core/audio" || from?.name === "core/playlist") {
    const to = from.name === "core/audio" ? "core/playlist" : "core/audio";
    const type = codec.schema.nodes[nodeName(to)];
    const definition = codec.definitions.get(to);
    const tracks: Node[] = [];
    target.node.forEach(child => { if (child.type.name === nodeName("core/playlist-track")) tracks.push(child); });
    return definition && type && (from.name === "core/audio" || tracks.length === 1) && allowsBlockTypes(target.parent, [type]) ? [definition] : [];
  }
  if (from?.name === "core/archives") {
    const calendar = codec.definitions.get("core/calendar");
    const type = codec.schema.nodes[nodeName("core/calendar")];
    return calendar && type && allowsBlockTypes(target.parent, [type]) ? [calendar] : [];
  }
  if (!from || from.content.kind === "none") return [];
  const quoteOptions = quoteTargets(from.name).flatMap((name) => {
    const definition = codec.definitions.get(name);
    const type = codec.schema.nodes[nodeName(name)];
    return definition && type && allowsBlockTypes(target.parent, [type]) ? [definition] : [];
  });
  if (!canFlatten(codec, target.node)) return quoteOptions;
  // 父级限定了孩子类型的（按钮组里的按钮）不能变成别的
  if (!isFreeContainer(target.parent.type)) return quoteOptions;
  if (inlineContents(codec, target.node).length === 0 && from.content.kind !== "inline") return quoteOptions;
  const textOptions = TRANSFORM_TARGETS.map((name) => codec.definitions.get(name)).filter(
    (d): d is BlockDefinition =>
      d !== undefined &&
      supportsTextTransform(from.name, d.name) &&
      codec.schema.nodes[nodeName(d.name)] !== undefined &&
      (d.name === from.name ||
        allowsBlockTypes(target.parent, [codec.schema.nodes[nodeName(d.name)]!])),
  );
  return [...new Set([...textOptions, ...quoteOptions])];
}

/** 通用容器变换保留原区块，独立于直接类型变换。 */
export function containerTransformOptions(codec: Codec, target: BlockTarget): BlockDefinition[] {
  const options: BlockDefinition[] = [];
  for (const name of CONTAINER_TRANSFORMS) {
    const definition = codec.definitions.get(name);
    const type = codec.schema.nodes[nodeName(name)];
    if (definition && type && target.node.type !== type && allowsBlockTypes(target.parent, [type]) &&
        target.parent.canReplaceWith(target.index, target.index + 1, type)) options.push(definition);
  }
  return options;
}

/** 仅当前媒体附件已有伴生视频的 GIF 图片可以转换。 */
export function transformGifImage(codec: Codec, media: MediaInfo): Command {
  return (state, dispatch, view) => {
    const target = blockTarget(state);
    const span = blockSpan(state);
    const type = codec.schema.nodes.core_video;
    const src = gifVideoSource(media);
    if (!target || target.node.type.name !== "core_image" || gifImageId(target.node.attrs) !== media.id || !src ||
        !type || !span || span.count !== 1 || span.from !== target.pos || !canReplaceContainer(state, span, type) ||
        finiteBlocked(state, target.pos, true) || Object.keys(bindingsOf(target.node)).length ||
        (view && (!view.editable || view.isDestroyed))) return false;
    if (!dispatch) return true;

    const { id, align, anchor, className, margin, customMargin, lock } = target.node.attrs;
    const poster = media.animatedVideoPosterUrl;
    const video = type.createChecked({
      id, align, anchor, className, margin, customMargin, lock,
      [NAME_ATTR]: target.node.attrs[NAME_ATTR], [VISIBILITY_ATTR]: target.node.attrs[VISIBILITY_ATTR],
      media: media.id, src, poster: poster && safeAddress(poster) ? poster : "", width: media.width, height: media.height,
      controls: false, loop: true, autoplay: true, muted: true, playsInline: true,
    }, target.node.content);
    const tr = closeHistory(state.tr).replaceWith(span.from, span.to, video);
    dispatch(tr.setSelection(NodeSelection.create(tr.doc, span.from)).scrollIntoView());
    return true;
  };
}

/**
 * 变换当前区块：段落 / 标题 / 代码之间换类型保留文字；变成列表时每段一项；变成引用时每段一段；
 * 列表 / 引用变回文本区块时每段一个。同类型只改属性（有序 ↔ 无序、标题级别）。第一个产出的区块沿用原 id。
 */
export function transformBlock(
  codec: Codec,
  toName: string,
  attrs: Readonly<Record<string, unknown>> = {},
): Command {
  return (state, dispatch, view) => {
    if (toName === "core/gallery" && blockTarget(state)?.node.type.name === "core_shortcode") return convertShortcodeGallery(codec)(state, dispatch, view);
    if (view && (view.isDestroyed || !view.editable)) return false;
    if (toName === "core/columns" || toName === "core/details") return wrapBlocks(codec, toName)(state, dispatch, view);
    const toType = codec.schema.nodes[nodeName(toName)];
    const toDefinition = codec.definitions.get(toName);
    const fileTarget = blockTarget(state);
    if (fileTarget && toType && directMediaTransformNames(fileTarget.node).includes(toName)) {
      const span = blockSpan(state);
      if (!span || span.count !== 1 || span.from !== fileTarget.pos ||
          !canReplaceContainer(state, span, toType) || finiteBlocked(state, fileTarget.pos, true) ||
          Object.keys(bindingsOf(fileTarget.node)).length) return false;
      let replacement: Node | null;
      try {
        replacement = directMediaReplacement(fileTarget.node, toType, !!dispatch);
      } catch {
        return false;
      }
      if (!replacement) return false;
      if (dispatch) {
        const tr = closeHistory(state.tr).replaceWith(span.from, span.to, replacement);
        if (toName === "core/group" || fileTarget.node.type.name === "core_group")
          tr.setMeta("npe.block-wrap", { from: span.from, to: span.to });
        dispatch(tr.setSelection(NodeSelection.create(tr.doc, span.from)).scrollIntoView());
      }
      return true;
    }
    if (fileTarget && toType && ((toName === "core/file" && ["core_audio", "core_video", "core_image"].includes(fileTarget.node.type.name)) || (fileTarget.node.type.name === "core_file" && ["core/audio", "core/video", "core/image"].includes(toName)))) {
      if (!canRemoveBlock(state, fileTarget.pos) || finiteBlocked(state, fileTarget.pos, true) || Object.keys(bindingsOf(fileTarget.node)).length || !transformOptions(codec, fileTarget).some(option => option.name === toName)) return false;
      const source = fileTarget.node;
      const values = { ...source.attrs, ...attrs };
      let replacement: Node | null;
      if (toName === "core/file") {
        values.href = source.attrs.src; values.textLinkHref = source.attrs.src;
        values.fileId = `wp-block-file--media-${source.attrs.id}`;
        const label = source.content.size ? serializeInline(state.schema, source.content) : String(source.attrs.src ?? "").split(/[?#]/)[0]!.split("/").pop() ?? "";
        const created = createBlockNode(codec, toDefinition!, { ...values, fileName: label });
        // 转换沿用原块身份及不透明元数据；插入工厂会刻意丢弃旧 ID。
        replacement = created ? toType.create(values, created.content) : null;
      } else replacement = toType.createAndFill({ ...values, src: source.attrs.href }, source.firstChild?.content);
      if (!replacement || !fileTarget.parent.canReplace(fileTarget.index, fileTarget.index + 1, Fragment.from(replacement))) return false;
      if (dispatch) { const tr = closeHistory(state.tr).replaceWith(fileTarget.pos, fileTarget.end, replacement); dispatch(tr.setSelection(NodeSelection.create(tr.doc, fileTarget.pos)).scrollIntoView()); }
      return true;
    }
    const range = blockRange(state);
    if (toName === "core/quote" && ((range?.count ?? 0) > 1 ||
        fileTarget && ["core_paragraph", "core_heading", "core_list"].includes(fileTarget.node.type.name))) {
      return wrapBlocks(codec, "core/quote")(state, dispatch, view);
    }
    const audioSpan = blockSpan(state);
    if (toType && toName === "core/playlist" && audioSpan) {
      const source: Node[] = [];
      let allowed = allowsBlockTypes(audioSpan.parent, [toType]);
      forEachSelectedBlock(audioSpan, (node, pos) => {
        if (node.type.name !== nodeName("core/audio") || Object.keys(bindingsOf(node)).length || !canRemoveBlock(state, pos)) allowed = false;
        source.push(node);
      });
      const trackType = codec.schema.nodes[nodeName("core/playlist-track")];
      const captionType = codec.schema.nodes[PLAYLIST_CAPTION];
      if (!allowed || !source.length || !trackType || !captionType) return false;
      const tracks = source.map(node => {
        const src = typeof node.attrs.src === "string" ? node.attrs.src : "";
        let title = src.split(/[?#]/u)[0]?.split("/").pop() ?? "";
        try { title = decodeURIComponent(title); } catch { /* 保留无法解码的原始文件名。 */ }
        return trackType.create({ id: newId(), media: node.attrs.media, src, title, type: "audio" });
      });
      tracks.push(captionType.create(null, source[0]!.content));
      const replacement = toType.createAndFill({ ...source[0]!.attrs, ...attrs, type: "audio" }, tracks);
      if (!replacement || !audioSpan.parent.canReplace(audioSpan.index, audioSpan.index + audioSpan.count, Fragment.from(replacement))) return false;
      if (dispatch) {
        const tr = closeHistory(state.tr).replaceWith(audioSpan.from, audioSpan.to, replacement);
        dispatch(tr.setSelection(NodeSelection.create(tr.doc, audioSpan.from)).scrollIntoView());
      }
      return true;
    }
    if (toType && toName === "core/audio") {
      const target = blockTarget(state);
      if (target?.node.type.name === nodeName("core/playlist")) {
        const tracks: Node[] = [];
        target.node.forEach(child => { if (child.type.name === nodeName("core/playlist-track")) tracks.push(child); });
        const track = tracks[0];
        if (tracks.length !== 1 || !track || !canRemoveBlock(state, target.pos) || Object.keys(bindingsOf(target.node)).length || Object.keys(bindingsOf(track)).length) return false;
        const common = ["id", "anchor", "align", "className", "lock", NAME_ATTR, VISIBILITY_ATTR, ...SPACING_ATTRIBUTES];
        const inherited = Object.fromEntries(common.filter(name => name in target.node.attrs).map(name => [name, target.node.attrs[name]]));
        const replacement = toType.create({ ...inherited, media: track.attrs.media, src: track.attrs.src, ...attrs }, target.node.lastChild?.content);
        if (!target.parent.canReplace(target.index, target.index + 1, Fragment.from(replacement))) return false;
        if (dispatch) {
          const tr = closeHistory(state.tr).replaceWith(target.pos, target.end, replacement);
          dispatch(tr.setSelection(NodeSelection.create(tr.doc, target.pos)).scrollIntoView());
        }
        return true;
      }
    }
    if (range && range.count > 1) {
      if (!toType || toName !== "core/pullquote" || !allowsBlockTypes(range.parent, [toType])) return false;
      const parts: Node[] = [];
      let first: Node | null = null;
      let allowed = true;
      forEachSelectedBlock(range, (node, pos) => {
        if (node.type.name !== nodeName("core/paragraph") || Object.keys(bindingsOf(node)).length || !canRemoveBlock(state, pos)) allowed = false;
        if (!first) first = node;
        else parts.push(codec.schema.nodes.hard_break!.create());
        node.content.forEach((child) => parts.push(child));
      });
      if (!allowed) return false;
      const replacement = toType.createChecked({ id: range.parent.child(range.index).attrs.id, ...attrs }, Fragment.from(parts));
      if (!range.parent.canReplace(range.index, range.index + range.count, Fragment.from(replacement))) return false;
      if (dispatch) {
        const tr = closeHistory(state.tr).replaceWith(range.from, range.to, replacement);
        dispatch(tr.setSelection(TextSelection.create(tr.doc, range.from + 1)).scrollIntoView());
      }
      return true;
    }
    const target = blockTarget(state);
    if (!target || !toType || !toDefinition) return false;
    const fromDefinition = definitionOf(codec, target.node.type);
    if (fromDefinition && quoteTargets(fromDefinition.name).includes(toName)) {
      return transformQuote(codec, state, dispatch, target, toType, attrs);
    }
    if (fromDefinition?.name === "core/post-author" && ["core/post-author-name", "core/post-author-biography"].includes(toName)) {
      if (!canRemoveBlock(state, target.pos) || Object.keys(bindingsOf(target.node)).length || !allowsBlockTypes(target.parent, [toType])) return false;
      const replacement = toType.createChecked({
        id: target.node.attrs.id, textAlign: target.node.attrs.textAlign,
        lock: target.node.attrs.lock, [NAME_ATTR]: target.node.attrs[NAME_ATTR],
        [VISIBILITY_ATTR]: target.node.attrs[VISIBILITY_ATTR],
      });
      if (!target.parent.canReplace(target.index, target.index + 1, Fragment.from(replacement))) return false;
      if (dispatch) {
        const tr = closeHistory(state.tr).replaceWith(target.pos, target.end, replacement);
        dispatch(tr.setSelection(NodeSelection.create(tr.doc, target.pos)).scrollIntoView());
      }
      return true;
    }
    if (fromDefinition?.name === "core/archives" && toName === "core/calendar") {
      if (!canRemoveBlock(state, target.pos) || !allowsBlockTypes(target.parent, [toType])) return false;
      const replacement = toType.createChecked({
        id: target.node.attrs.id,
        lock: target.node.attrs.lock,
        [NAME_ATTR]: target.node.attrs[NAME_ATTR],
        [VISIBILITY_ATTR]: target.node.attrs[VISIBILITY_ATTR],
      });
      if (!target.parent.canReplace(target.index, target.index + 1, Fragment.from(replacement))) return false;
      if (dispatch) {
        const tr = closeHistory(state.tr).replaceWith(target.pos, target.pos + target.node.nodeSize, replacement);
        dispatch(tr.setSelection(NodeSelection.create(tr.doc, target.pos)).scrollIntoView());
      }
      return true;
    }
    if (!fromDefinition || fromDefinition.content.kind === "none") return false;
    if (!supportsTextTransform(fromDefinition.name, toName)) return false;
    if (toDefinition.content.kind === "none") return false;

    if (fromDefinition.name === toDefinition.name) {
      if (dispatch)
        dispatch(state.tr.setNodeMarkup(target.pos, undefined, { ...target.node.attrs, ...attrs }));
      return true;
    }

    if (!canRemoveBlock(state, target.pos)) return false;
    if (!canFlatten(codec, target.node) || !allowsBlockTypes(target.parent, [toType])) return false;

    // 只允许把绑定带到同类属性，避免转换成列表后留下不再生效的动态文字。
    if (
      Object.keys(bindingsOf(target.node)).some(
        (name) =>
          !toDefinition.attributes[name]?.bindable ||
          toDefinition.attributes[name]?.type !== fromDefinition.attributes[name]?.type,
      )
    )
      return false;

    const paragraph = codec.schema.nodes[nodeName("core/paragraph")];
    if (!paragraph) return false;
    let contents = inlineContents(codec, target.node);
    if (fromDefinition.name === "core/pullquote") {
      contents = target.node.content.size ? [target.node.content] : [];
      const citation = parseInline(codec.schema, String(target.node.attrs.citation ?? ""), paragraph.create(), true);
      if (citation.size) contents.push(citation);
      if (!contents.length) contents.push(Fragment.empty);
    }
    if (contents.length === 0) return false;
    const prepare = (fragment: Fragment) => {
      if (["core/preformatted", "core/verse"].includes(toName)) {
        const nodes: Node[] = [];
        fragment.forEach((child) => nodes.push(child.type.name === "hard_break" ? codec.schema.text("\n", child.marks) : child));
        return Fragment.from(nodes);
      }
      if (!hasPlainInlineContent(toDefinition)) return fragment;
      const text = fragment.textBetween(0, fragment.size, "", (node) =>
        node.type.name === "hard_break"
          ? "\n"
          : node.type.name === FOOTNOTE
            ? String(node.attrs.number)
            : node.type.name === INLINE_MATH
              ? String(node.attrs.latex ?? "")
              : "",
      );
      if (toName === "core/code" && fromDefinition.name === "core/preformatted")
        return codeInlineFragment(codec.schema, toType.create(), text, serializeInline(codec.schema, fragment).replace(/<br\s*\/?>/gi, "\n"));
      return text ? Fragment.from(codec.schema.text(text)) : Fragment.empty;
    };
    const id = target.node.attrs.id as string | null;
    const lock = target.node.attrs.lock;
    const retained = {
      [NAME_ATTR]: target.node.attrs[NAME_ATTR],
      [VISIBILITY_ATTR]: target.node.attrs[VISIBILITY_ATTR],
      [BINDINGS_ATTR]: target.node.attrs[BINDINGS_ATTR],
      [EXTRA_ATTRS]: target.node.attrs[EXTRA_ATTRS],
    };
    // WordPress 在段落和标题间转换时携带锚点和文字对齐；新类型从默认宽度开始。
    const textAttrs =
      ["core/pullquote", "core/preformatted"].includes(toName) ? { anchor: target.node.attrs.anchor } : fromDefinition.attributes.blockWidth && toDefinition.attributes.blockWidth
        ? { anchor: target.node.attrs.anchor, align: target.node.attrs.align }
        : {};
    const preserveAuthorAttrs = fromDefinition.name === "core/preformatted" ||
      fromDefinition.name === "core/verse" && toName === "core/paragraph" ||
      fromDefinition.name === "core/paragraph" && toName === "core/verse";
    const authorAttrs = preserveAuthorAttrs
      ? Object.fromEntries(Object.entries(target.node.attrs).filter(([name]) => name in (toType.spec.attrs ?? {})))
      : {};
    if (fromDefinition.name === "core/paragraph" && toName === "core/verse") authorAttrs.textAlign = target.node.attrs.align;
    if (fromDefinition.name === "core/verse" && toName === "core/paragraph") authorAttrs.align = target.node.attrs.textAlign;
    let replacement: Node[];
    try {
      switch (toDefinition.content.kind) {
        case "inline":
          replacement = contents.map((content, i) =>
            toType.createChecked(
              {
                ...authorAttrs,
                ...textAttrs,
                ...attrs,
                ...(toName === "core/code" && fromDefinition.name === "core/preformatted" && serializeInline(codec.schema, content).includes("<")
                  ? { formattedText: serializeInline(codec.schema, content).replace(/<br\s*\/?>/gi, "\n") }
                  : {}),
                ...(i === 0 ? retained : {}),
                lock,
                id: i === 0 ? id : null,
              },
              prepare(content),
            ),
          );
          break;
        case "textblocks":
          replacement = [
            toType.createChecked(
              { ...attrs, ...retained, lock, id },
              contents.map((content, index) =>
                paragraph.create(
                  toName === "core/quote" && index === 0 ? { quoteLead: true } : null,
                  content,
                ),
              ),
            ),
          ];
          break;
        case "blocks": {
          const itemName = toDefinition.content.allowed?.[0];
          const itemType = itemName ? codec.schema.nodes[nodeName(itemName)] : undefined;
          if (!itemType) return false;
          replacement = [
            toType.createChecked(
              { ...attrs, ...retained, lock, id },
              contents.map((content) =>
                itemType.createChecked(null, [paragraph.create(null, content)]),
              ),
            ),
          ];
          break;
        }
        default:
          return false;
      }
    } catch {
      return false;
    }
    if (!target.parent.canReplace(target.index, target.index + 1, Fragment.from(replacement)))
      return false;
    if (dispatch) {
      const separateHistory = [fromDefinition.name, toName].some((name) => ["core/pullquote", "core/preformatted", "core/verse"].includes(name));
      const tr = (separateHistory ? closeHistory(state.tr) : state.tr).replaceWith(target.pos, target.end, replacement);
      tr.setSelection(Selection.near(tr.doc.resolve(target.pos + 1), 1));
      dispatch(tr.scrollIntoView());
    }
    return true;
  };
}

/** 更新指定区块的属性时保留整块选区，异步媒体操作也不会把光标移入说明。 */
export function setBlockMarkup(
  tr: Transaction,
  pos: number,
  attrs: Record<string, unknown>,
): Transaction {
  const node = tr.doc.nodeAt(pos);
  if (node?.type.name === nodeName("core/navigation")) {
    // 导航父属性属于引用本身，共享菜单同步子项时要保留父节点的历史位置。
    for (const [name, value] of Object.entries(node.type.create(attrs).attrs))
      if (node.attrs[name] !== value) tr.setNodeAttribute(pos, name, value);
    return tr;
  }
  const selected = tr.selection instanceof NodeSelection && tr.selection.from === pos;
  tr.setNodeMarkup(pos, undefined, attrs);
  if (selected) tr.setSelection(NodeSelection.create(tr.doc, pos));
  return tr;
}

/**
 * 改当前区块的几个属性（检查器、工具栏的对齐 / 宽度）。setNodeMarkup 换掉节点后节点选区会被映射到节点里面，
 * 这里把整块选中的状态留住，检查器才不会因为改了一个值就跳到别的区块。
 */
export function setBlockAttrs(patch: Readonly<Record<string, unknown>>): Command {
  return (state, dispatch, view) => {
    const target = blockTarget(state);
    if (!target || view?.editable === false || finiteBlocked(state, target.pos)) return false;
    const bindings = bindingsOf(target.node);
    const editablePatch = Object.fromEntries(
      Object.entries(patch).filter(([name]) => {
        const counterpart = colorCounterpart(name);
        return (
          !(
            target.node.type.name === "core_image" &&
            target.node.attrs.isDecorative === true &&
            ["alt", "link"].includes(name)
          ) &&
          !bindings[name] &&
          !(counterpart && bindings[counterpart]) &&
          !spacingBindingBlocked(name, bindings) &&
          !layoutBindingBlocked(name, bindings)
        );
      }),
    );
    const names = Object.keys(editablePatch);
    if (names.length === 0 || !names.every((name) => name in target.node.attrs)) return false;
    if (dispatch) {
      dispatch(setBlockMarkup(state.tr, target.pos, { ...target.node.attrs, ...editablePatch }));
    }
    return true;
  };
}

/** 改当前区块的一个属性（对齐、宽度、标题级别）。 */
export function setBlockAttr(name: string, value: unknown): Command {
  return setBlockAttrs({ [name]: value });
}

/** 空段落（插入新区块时直接替换它）。 */
export function isEmptyParagraph(node: Node): boolean {
  return node.type.name === nodeName("core/paragraph") && node.content.size === 0;
}

/** 值的类型对不对得上属性声明（变体给的属性要过这一关）。 */
function matchesType(type: AttributeType, value: unknown): boolean {
  switch (type) {
    case "integer":
      return typeof value === "number" && Number.isInteger(value);
    case "number":
      return typeof value === "number" && Number.isFinite(value);
    case "boolean":
      return typeof value === "boolean";
    case "array":
      return Array.isArray(value);
    case "object":
      return typeof value === "object" && value !== null && !Array.isArray(value);
    case "media":
    case "ref":
      // 媒体与引用的形状由各自的属性编辑器定（id、对象都有），只要有值
      return value !== null && value !== undefined;
    default:
      // string / enum / richtext / color / url
      return typeof value === "string";
  }
}

/**
 * 变体属性里能用的那些：节点上有这个属性名（定义的属性 + supports 的隐含属性）、类型也对得上；
 * 别的（拼错的、内容属性、id）忽略掉，坏变体不至于把区块造废。
 */
function pickAttrs(
  definition: BlockDefinition,
  type: NodeType,
  attrs: Readonly<Record<string, unknown>>,
): Record<string, unknown> | null {
  const known = type.spec.attrs ?? {};
  const out: Record<string, unknown> = {};
  let any = false;
  for (const [name, value] of Object.entries(attrs)) {
    if (name === "id" || name === "v" || !(name in known)) continue;
    if (
      !(
        definition.name === "core/image" &&
        (name === "width" || name === "height") &&
        imageDimension(value) !== null
      ) &&
      !matchesType(
        name === "layout" && definition.supports?.layout
          ? "object"
          : (definition.attributes[name]?.type ?? "string"),
        value,
      )
    )
      continue;
    out[name] = value;
    any = true;
  }
  return any ? out : null;
}

/** 按定义造一个新区块：容器填满必需的子节点；多列给两栏。`attrs` 是变体的预设属性。 */
export function createBlockNode(
  codec: Codec,
  definition: BlockDefinition,
  attrs?: Readonly<Record<string, unknown>>,
  setup = false,
): Node | null {
  const type = codec.schema.nodes[nodeName(definition.name)];
  if (!type) return null;
  let preset = attrs ? pickAttrs(definition, type, attrs) : null;
  const finite = finiteTemplate(codec.schema, definition.name, preset);
  if (finite) return finite;
  if (definition.name === "core/post-date" && attrs?.datetime === undefined) {
    const field = attrs?.displayType;
    preset =
      field === "date" || field === "modified"
        ? {
            ...preset,
            [BINDINGS_ATTR]: { datetime: { source: "core/content", args: { key: field } } },
          }
        : { ...preset, datetime: new Date().toISOString() };
  }
  // 新视频按 WP 默认关闭内联播放；已有文章缺少字段时仍使用历史播放设置。
  if (definition.name.startsWith("core/navigation")) preset = { ...preset, id: newId() };
  if (definition.name === "core/video") preset = { playsInline: false, ...preset };
  if (setup && definition.name === "core/search") preset = { ...preset, id: newId() };
  if (definition.name === "core/group")
    preset = { id: newId(), layout: { type: "constrained" }, ...preset };
  // 仅插入新区块时建立 WP 原生模板；读取已有空容器不走此分支。
  if (["core/comments", "core/comment-template", "core/comments-pagination"].includes(definition.name)) {
    const make = (name: string, values?: Record<string, unknown>, children?: readonly Node[]): Node => {
      const child = codec.schema.nodes[nodeName(`core/${name}`)]!;
      return child.createAndFill({ id: newId(), ...values }, children) !;
    };
    const pagination = () => make("comments-pagination", undefined, [make("comments-pagination-previous"), make("comments-pagination-numbers"), make("comments-pagination-next")]);
    const simple = () => ["avatar", "comment-author-name", "comment-date", "comment-content", "comment-reply-link", "comment-edit-link"].map(name => make(name));
    if (definition.name === "core/comment-template") return type.createAndFill(preset, simple());
    if (definition.name === "core/comments-pagination") return type.createAndFill(preset, pagination().content);
    if (preset?.legacy === true) return type.createAndFill(preset);
    return type.createAndFill(preset, [make("comments-title"), make("comment-template", undefined, [
      make("columns", undefined, [
        make("column", { width: "40px" }, [make("avatar", { size: 40, border: { radius: "20px" } })]),
        make("column", undefined, [make("comment-author-name", { fontSize: "small" }), make("group", { layout: { type: "flex" }, margin: { top: "0px", bottom: "0px" } }, [make("comment-date", { fontSize: "small" }), make("comment-edit-link", { fontSize: "small" })]), make("comment-content"), make("comment-reply-link", { fontSize: "small" })]),
      ]),
    ]), pagination(), make("post-comments-form")]);
  }
  const model = canvasModel(definition);
  if (model.kind === "file") {
    const helpers = ["np_file_name", "np_file_download"].map((name, index) => { const helper = codec.schema.nodes[name]!; return helper.create(null, parseInline(codec.schema, String(attrs?.[index ? "downloadButtonText" : "fileName"] ?? (index ? __("FileBlock.Download") : "")), helper.create())); });
    return type.createAndFill(preset, helpers);
  }
  if (model.kind === "caption") {
    const caption = attrs?.[model.attribute];
    return captionedNode(type, preset, typeof caption === "string" ? caption : "");
  }
  if (definition.name === "core/columns") {
    if (setup) return type.createAndFill({ ...preset, id: newId() });
    const column = codec.schema.nodes[nodeName("core/column")];
    const paragraph = codec.schema.nodes[nodeName("core/paragraph")]?.createAndFill() ?? undefined;
    const first = column?.createAndFill(null, paragraph);
    const second = column?.createAndFill(null, paragraph);
    if (first && second) return type.createAndFill(preset, [first, second]);
  }
  if (model.kind === "table")
    return setup
      ? createTableNode(codec, definition, 1, 1, { ...preset, id: newId(), [TABLE_SETUP]: true })
      : createTableNode(codec, definition, 2, 2, preset);
  return type.createAndFill(preset);
}

/** 建一个空表格节点（rows 行 × cols 格）。 */
export function createTableNode(
  codec: Codec,
  definition: BlockDefinition,
  rows: number,
  cols: number,
  attrs?: Readonly<Record<string, unknown>> | null,
): Node | null {
  const type = codec.schema.nodes[nodeName(definition.name)];
  if (!type) return null;
  const grid = Array.from({ length: Math.max(1, rows) }, () =>
    Array<string>(Math.max(1, cols)).fill(""),
  );
  return type.create({ hasFixedLayout: true, ...attrs }, tableRows(codec, grid));
}

/** 某个位置能不能放这种节点（位置在父节点的两个孩子之间）。 */
export function canInsertAt(context: EditingContext, pos: number, type: NodeType): boolean {
  const doc = editingDocument(context);
  if (!canAddBlockType(doc, type)) return false;
  if (!allowsAncestor(doc, pos, type)) return false;
  const $pos = doc.resolve(pos);
  const index = $pos.index();
  return (
    canInsertChildren(context, $pos.depth > 0 ? $pos.before() : null, [type]) &&
    allowsBlockTypes($pos.parent, [type]) &&
    $pos.parent.canReplaceWith(index, index, type)
  );
}

/** 表格或分栏已插入正文，尚未选择画布上的起始结构。 */
export function requiresStructureSetup(node: Node): boolean {
  return node.attrs[TABLE_SETUP] === true ||
    (node.type.name === nodeName("core/columns") && node.childCount === 0);
}

/** 新区块进文档后把选区放进去：原子与带说明的媒体选中整块（空态先选图），别的把光标放在第一个文字位置。 */
function selectInserted(tr: Transaction, node: Node, pos: number): void {
  if (
    node.isAtom ||
    (!node.isTextblock && node.type.spec.content === undefined) ||
    canvasKind(node.type) === "caption" ||
    node.type.name === nodeName("core/cover") ||
    requiresStructureSetup(node) ||
    ([nodeName("core/group"), nodeName("core/navigation")].includes(node.type.name) &&
      node.childCount === 0)
  )
    tr.setSelection(NodeSelection.create(tr.doc, pos));
  else tr.setSelection(Selection.near(tr.doc.resolve(pos + 1), 1));
}

/** 新区块放哪：位置、要不要替换掉那里的空段落、所在的父节点。 */
export interface InsertionPoint {
  readonly doc?: Node;
  readonly editing?: EditingContext;
  readonly from: number;
  readonly to: number;
  readonly parent: Node;
  readonly index: number;
  readonly allowed: boolean;
}

/**
 * 插入点：给了 `at` 就是那个位置（区块之间的「+」）；否则是当前区块后面，
 * 当前区块是空段落时替换它（斜杠菜单与插入器都是这个行为）。
 */
export function insertionPoint(state: DocState, at?: number, editing: EditingContext = state): InsertionPoint {
  let target = at === undefined ? blockTarget(state) : null;
  const $cursor = state.selection.$from;
  // 旧 attrs.text 的专用首段在工具栏归父引用，插入时仍使用它真实的局部槽位。
  if (
    at === undefined &&
    state.selection.empty &&
    $cursor.depth > 1 &&
    $cursor.parent.attrs.quoteLead === true &&
    $cursor.node(-1).type.name === nodeName("core/quote")
  )
    target = {
      node: $cursor.parent,
      pos: $cursor.before(),
      end: $cursor.after(),
      depth: $cursor.depth,
      parent: $cursor.node(-1),
      index: $cursor.index(-1),
    };
  let from: number;
  let to: number;
  if (at !== undefined) {
    from = to = at;
  } else if (!target) {
    from = to = state.doc.content.size;
  } else if (isEmptyParagraph(target.node) && canRemoveBlock(editing, target.pos)) {
    from = target.pos;
    to = target.end;
  } else {
    from = to = target.end;
  }
  const $from = state.doc.resolve(from);
  return {
    from,
    doc: state.doc,
    editing,
    to,
    parent: $from.parent,
    index: $from.index(),
    allowed: canInsertChildren(editing, $from.depth > 0 ? $from.before() : null),
  };
}

/** 这个插入点能不能放这种节点。 */
export function canInsert(point: InsertionPoint, type: NodeType): boolean {
  if (!canAddBlockType(point.doc ?? point.parent, type)) return false;
  if (point.doc && !allowsAncestor(point.doc, point.from, type)) return false;
  const end = point.from === point.to ? point.index : point.index + 1;
  if (point.editing) {
    const from = editingDocument(point.editing).resolve(point.from);
    if (!canInsertChildren(point.editing, from.depth > 0 ? from.before() : null, [type])) return false;
  }
  return (
    point.allowed &&
    allowsBlockTypes(point.parent, [type]) &&
    point.parent.canReplaceWith(point.index, end, type)
  );
}

/** 顶栏插入器可在动态限制拒绝时退出最近的引用；精确落点入口不使用此回退。 */
export function globalInsertionPoint(
  state: DocState,
  content: readonly (NodeType | Node)[],
  at?: number,
): InsertionPoint | null {
  let point = insertionPoint(state, at);
  while (true) {
    const allowed = content.every((entry) =>
      "type" in entry
        ? allowsBlockNodes(point.parent, [entry])
        : allowsBlockTypes(point.parent, [entry]),
    );
    const ancestry = content.every((entry) => allowsAncestor(state.doc, point.from, "type" in entry ? entry.type : entry));
    const end = point.from === point.to ? point.index : point.index + 1;
    if (
      point.allowed &&
      allowed &&
      ancestry &&
      content.every((entry) =>
        point.parent.canReplaceWith(point.index, end, "type" in entry ? entry.type : entry),
      )
    )
      return point;
    if (point.parent.type.name !== nodeName("core/quote") || allowed) return null;
    const $pos = state.doc.resolve(point.from);
    if ($pos.depth === 0) return null;
    point = insertionPoint(state, $pos.after());
  }
}

export function insertGlobalBlockWith(
  codec: Codec,
  definition: BlockDefinition,
  attrs?: Readonly<Record<string, unknown>>,
  at?: number,
): Command {
  return (state, dispatch) => {
    const type = codec.schema.nodes[nodeName(definition.name)];
    if (!type) return false;
    const point = globalInsertionPoint(state, [type], at);
    if (!point) return false;
    const local = insertionPoint(state, at);
    return insertBlockWith(
      codec,
      definition,
      attrs,
      point.from === local.from && point.to === local.to ? at : point.from,
    )(state, dispatch);
  };
}

/** 在事务上插入新区块（见 insertionPoint）；`attrs` 是变体的预设属性。返回 false 表示那里放不下。 */
export function insertBlockIn(
  tr: Transaction,
  editingState: EditorState,
  codec: Codec,
  definition: BlockDefinition,
  at?: number,
  attrs?: Readonly<Record<string, unknown>>,
): boolean {
  const node = createBlockNode(codec, definition, attrs, true);
  if (!node) return false;
  // 位置按事务新文档计算，设计范围沿用事务开始时的编辑状态。
  const point = insertionPoint(tr, at, { doc: tr.doc, editingState });
  if (!canInsert(point, node.type)) return false;
  tr.replaceWith(point.from, point.to, node);
  if (definition.name === "core/group" && attrs?.layout == null)
    tr.setMeta("npe.group-new", node.attrs.id);
  selectInserted(tr, node, point.from);
  tr.scrollIntoView();
  return true;
}

/** 插入新区块的命令（见 insertBlockIn）。 */
export function insertBlock(codec: Codec, definition: BlockDefinition, at?: number): Command {
  return insertBlockWith(codec, definition, undefined, at);
}

/** 按变体插入新区块：`attrs` 里节点上有、类型也对的属性合进新区块。 */
export function insertBlockWith(
  codec: Codec,
  definition: BlockDefinition,
  attrs: Readonly<Record<string, unknown>> | undefined,
  at?: number,
): Command {
  return (state, dispatch) => {
    const tr = state.tr;
    if (!insertBlockIn(tr, state, codec, definition, at, attrs)) return false;
    dispatch?.(tr);
    return true;
  };
}

/** 选中某个位置上的节点（列表视图点一行）；不能整块选中的（文本区块）把光标放到开头。 */
export function selectBlockAt(pos: number): Command {
  return (state, dispatch) => {
    const node = state.doc.nodeAt(pos);
    if (!node) return false;
    if (dispatch) {
      const tr = state.tr;
      if (NodeSelection.isSelectable(node)) tr.setSelection(NodeSelection.create(state.doc, pos));
      else tr.setSelection(Selection.near(state.doc.resolve(pos + 1), 1));
      dispatch(tr.scrollIntoView());
    }
    return true;
  };
}

/** 从整块选区的活动端移到相邻兄弟，再按反方向可收缩到锚点。 */
export function extendBlockSelection(dir: -1 | 1): Command {
  return (state, dispatch) => {
    const sel = state.selection;
    const doc = state.doc;
    if (sel instanceof NodeSelection || sel instanceof SiblingSelection) {
      if (sel.$from.parent.inlineContent) return false;
      const forward = sel.anchor <= sel.head;
      const first = sel.from;
      const last = sel.to - sel.$to.nodeBefore!.nodeSize;
      const anchor = forward ? first : last;
      const head = forward ? last : first;
      const $head = doc.resolve(head);
      const next =
        dir > 0 ? head + $head.nodeAfter!.nodeSize : head - ($head.nodeBefore?.nodeSize ?? 0);
      if (next === head || next >= $head.end() || doc.resolve(next).parent !== $head.parent)
        return false;
      dispatch?.(
        state.tr.setSelection(SiblingSelection.betweenBlocks(doc, anchor, next)).scrollIntoView(),
      );
      return true;
    }
    let first: number;
    let last: number;
    const range = blockRange(state);
    if (!range) return false;
    first = range.index;
    last = range.index + range.count - 1;
    if (dir < 0 ? first === 0 : last >= doc.childCount - 1) return false;
    if (dispatch) {
      if (dir < 0) first--;
      else last++;
      const from = childPos(doc, first);
      const to = childPos(doc, last) + doc.child(last).nodeSize;
      dispatch(
        state.tr
          .setSelection(TextSelection.between(doc.resolve(from), doc.resolve(to)))
          .scrollIntoView(),
      );
    }
    return true;
  };
}

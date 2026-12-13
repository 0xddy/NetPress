// 经典编辑器工具条的命令（照 WordPress TinyMCE 的那一套）：段落格式、粗斜删、列表、引用、对齐、链接、更多、水平线、缩进、清除格式。

import { __ } from "@netpress/editor-sdk";
import { setBlockType, toggleMark, wrapIn } from "prosemirror-commands";
import type { Mark, MarkType, NodeType, ResolvedPos } from "prosemirror-model";
import { liftListItem, sinkListItem, wrapInList } from "prosemirror-schema-list";
import { NodeSelection, type Command, type EditorState, type Transaction } from "prosemirror-state";
import { liftTarget } from "prosemirror-transform";
import { linkAt } from "../canvas/marks";
import { classicIndentMax, isAlignable, schema } from "./schema";

const nodes = schema.nodes as Record<string, NodeType>;
const marks = schema.marks as Record<string, MarkType>;

function isShortcodeNodeSelection(state: EditorState): boolean {
  if (!(state.selection instanceof NodeSelection)) {
    return false;
  }

  const name = state.selection.node.type.name;
  return name === "shortcode_atom" || name === "shortcode_container";
}

function containerOf($pos: ResolvedPos): number {
  const containerType = nodes["shortcode_container"];
  for (let d = $pos.depth; d >= 1; d--) {
    if ($pos.node(d).type === containerType) {
      return d;
    }
  }
  return 0;
}

function sameContainerBoundary(state: EditorState): boolean {
  const { $from, $to } = state.selection;
  const fromDepth = containerOf($from);
  const toDepth = containerOf($to);
  if (fromDepth !== toDepth) {
    return false;
  }

  return fromDepth === 0 || $from.before(fromDepth) === $to.before(toDepth);
}

/** 段落格式下拉的选项（WordPress：段落、一级至六级标题、预格式化）。 */
export const FORMATS: ReadonlyArray<{ value: string; label: string }> = [
  {
    value: "p",
    get label() {
      return __("Commands.Paragraph");
    },
  },
  {
    value: "h1",
    get label() {
      return __("Editor.HeadingLevel1");
    },
  },
  {
    value: "h2",
    get label() {
      return __("Editor.HeadingLevel2");
    },
  },
  {
    value: "h3",
    get label() {
      return __("Editor.HeadingLevel3");
    },
  },
  {
    value: "h4",
    get label() {
      return __("Editor.HeadingLevel4");
    },
  },
  {
    value: "h5",
    get label() {
      return __("Editor.HeadingLevel5");
    },
  },
  {
    value: "h6",
    get label() {
      return __("Editor.HeadingLevel6");
    },
  },
  {
    value: "pre",
    get label() {
      return __("Commands.Preformatted");
    },
  },
];

/** 选区所在文本块的格式值。 */
export function currentFormat(state: EditorState): string {
  const parent = state.selection.$from.parent;
  if (parent.type === nodes["heading"]) {
    return `h${parent.attrs["level"]}`;
  }

  return parent.type === nodes["code_block"] ? "pre" : "p";
}

/** 把选区里的文本块改成某种格式。 */
export function setFormat(value: string): Command {
  const inner =
    value === "pre"
      ? setBlockType(nodes["code_block"]!)
      : /^h[1-6]$/.test(value)
        ? setBlockType(nodes["heading"]!, { level: Number(value.slice(1)) })
        : setBlockType(nodes["paragraph"]!);
  return (state, dispatch, view) =>
    isShortcodeNodeSelection(state) ? false : inner(state, dispatch, view);
}

/** 行内格式开关。 */
export function mark(name: "strong" | "em" | "del"): Command {
  const inner = toggleMark(marks[name]!);
  return (state, dispatch, view) =>
    isShortcodeNodeSelection(state) ? false : inner(state, dispatch, view);
}

/** 指定主题颜色或清除颜色；光标处的操作作用于随后输入的文字。 */
export function setTextColor(color: string | null): Command {
  return (state, dispatch) => {
    if (isShortcodeNodeSelection(state)) {
      return false;
    }
    const type = marks["textColor"]!;
    const { empty, $from } = state.selection;
    if (
      (color !== null && !/^[a-z0-9-]+$/.test(color)) ||
      (empty && !$from.parent.type.allowsMarkType(type))
    ) {
      return false;
    }
    if (dispatch) {
      const tr = state.tr;
      updateColor(state, tr, color);
      dispatch(tr);
    }
    return true;
  };
}

function updateColor(state: EditorState, tr: Transaction, color: string | null): void {
  const { from, to, empty, $from } = state.selection;
  const type = marks["textColor"]!;
  if (empty) {
    const current = type.isInSet(state.storedMarks ?? $from.marks());
    const next = recolor(type, current, color);
    if (next) tr.addStoredMark(next);
    else tr.removeStoredMark(type);
    return;
  }
  state.doc.nodesBetween(from, to, (node, pos) => {
    if (!node.isInline) return;
    const start = Math.max(pos, from);
    const end = Math.min(pos + node.nodeSize, to);
    const next = recolor(type, type.isInSet(node.marks), color);
    if (next) tr.addMark(start, end, next);
    else tr.removeMark(start, end, type);
  });
}

/** 换色只替换主题色的类，原有说明属性和其它类随文字保留。 */
function recolor(type: MarkType, current: Mark | undefined, color: string | null): Mark | null {
  const attributes = { ...(current?.attrs["attributes"] as Record<string, string> | null) };
  const old = current?.attrs["color"];
  const classes = (attributes["class"] ?? "")
    .split(/\s+/)
    .filter((name) => name && name !== "has-text-color" && name !== `has-${old}-color`);
  if (color !== null) classes.push(`has-${color}-color`);
  if (classes.length) attributes["class"] = classes.join(" ");
  else delete attributes["class"];
  return Object.keys(attributes).length ? type.create({ color, attributes }) : null;
}

/** 这个行内格式在选区里是不是开着。 */
export function markActive(state: EditorState, name: string): boolean {
  const type = marks[name]!;
  const { from, $from, to, empty } = state.selection;
  if (empty) {
    return type.isInSet(state.storedMarks ?? $from.marks()) !== undefined;
  }

  return state.doc.rangeHasMark(from, to, type);
}

/** 选区在哪种列表里（最近的一层；非空跨段选区要求共享同一列表）。 */
export function listType(state: EditorState): "bullet_list" | "ordered_list" | null {
  const { $from, $to, empty } = state.selection;
  for (let depth = $from.depth; depth > 0; depth--) {
    const node = $from.node(depth);
    const name = node.type.name;
    if (name === "bullet_list" || name === "ordered_list") {
      if (empty) {
        return name;
      }

      if ($to.depth >= depth && $to.node(depth) === node) {
        return name;
      }
      return null;
    }
  }

  return null;
}

/** 列表开关：同类就退出，别的列表就换类型，不在列表里就包起来。 */
export function toggleList(name: "bullet_list" | "ordered_list"): Command {
  return (state, dispatch, view) => {
    if (isShortcodeNodeSelection(state) || !sameContainerBoundary(state)) {
      return false;
    }

    const current = listType(state);
    if (current === name) {
      return liftListItem(nodes["list_item"]!)(state, dispatch, view);
    }

    if (current !== null) {
      const { $from } = state.selection;
      for (let depth = $from.depth; depth > 0; depth--) {
        const node = $from.node(depth);
        if (node.type.name === current) {
          if (dispatch) {
            dispatch(state.tr.setNodeMarkup($from.before(depth), nodes[name]!));
          }

          return true;
        }
      }
    }

    return wrapInList(nodes[name]!)(state, dispatch, view);
  };
}

function sharedQuoteDepth(state: EditorState): number {
  const quoteType = nodes["blockquote"]!;
  const { $from, $to } = state.selection;
  const maxDepth = Math.min($from.depth, $to.depth);
  for (let depth = maxDepth; depth > 0; depth--) {
    const node = $from.node(depth);
    if (node.type === quoteType && $to.node(depth) === node) {
      return depth;
    }
  }
  return 0;
}

/** 选区是不是在引用里。 */
export function inQuote(state: EditorState): boolean {
  return sharedQuoteDepth(state) > 0;
}

/** 引用开关（容器内取消引用时仅剥除 blockquote 层，不将正文 lift 出容器）。 */
export const toggleQuote: Command = (state, dispatch, view) => {
  if (isShortcodeNodeSelection(state) || !sameContainerBoundary(state)) {
    return false;
  }

  const quoteDepth = sharedQuoteDepth(state);
  if (quoteDepth > 0) {
    const { $from, $to } = state.selection;
    const range = $from.blockRange($to, (node) => node.type === nodes["blockquote"]);
    if (!range) {
      return false;
    }

    const target = liftTarget(range);
    if (target === null || target < containerOf($from)) {
      return false;
    }

    dispatch?.(state.tr.lift(range, target).scrollIntoView());
    return true;
  }

  return wrapIn(nodes["blockquote"]!)(state, dispatch, view);
};

/** 选区里文本块的对齐（第一个块为准）：没设是空串，不在文本块里是 null。 */
export function currentAlign(state: EditorState): string | null {
  let align: string | null = null;
  state.doc.nodesBetween(state.selection.from, state.selection.to, (node) => {
    if (align === null && isAlignable(node)) {
      align = (node.attrs["align"] as string | null) ?? "";
      return false;
    }

    return true;
  });
  return align;
}

/** 设对齐；再点一次同一个就取消（回到默认的左对齐）。 */
export function setAlign(value: "left" | "center" | "right"): Command {
  return (state, dispatch) => {
    if (isShortcodeNodeSelection(state)) {
      return false;
    }
    const next = currentAlign(state) === value || value === "left" ? null : value;
    const tr = state.tr;
    let changed = false;
    state.doc.nodesBetween(state.selection.from, state.selection.to, (node, pos) => {
      if (isAlignable(node)) {
        tr.setNodeMarkup(pos, undefined, { ...node.attrs, align: next });
        changed = true;
        return false;
      }

      return true;
    });
    if (changed && dispatch) {
      dispatch(tr);
    }

    return changed;
  };
}

/** 选区里的链接地址（光标在链接上也算）。 */
export function currentLink(state: EditorState): string | null {
  return selectedLink(state)?.href ?? null;
}

/** 共用区块编辑器的链接范围计算；有选字时排除刚好挨在选区外的链接。 */
function selectedLink(state: EditorState) {
  const found = linkAt(state);
  const { from, to, empty } = state.selection;
  return found && (empty || (from < found.to && to > found.from)) ? found : null;
}

function linkFields(state: EditorState) {
  const selected = selectedLink(state);
  const selection = state.selection;
  const range = selection.empty && selected ? selected : selection;
  const mark = selected
    ? marks["link"]!.isInSet(state.doc.resolve(selected.from).nodeAfter?.marks ?? [])
    : undefined;
  return {
    from: range.from,
    to: range.to,
    mark,
    text: state.doc.textBetween(range.from, range.to, "\n"),
  };
}

/** 打开经典链接框时读取地址、可见文字与新窗口状态。 */
export function classicLinkValue(state: EditorState): {
  href: string;
  text: string;
  newTab: boolean;
} {
  const { mark, text } = linkFields(state);
  return {
    href: String(mark?.attrs["href"] ?? ""),
    text,
    newTab: mark?.attrs["target"] === "_blank",
  };
}

/** 修改链接时只动选区；光标在已有链接内时，编辑整个连续的链接。 */
export function applyClassicLink(href: string, newTab: boolean, text?: string): Command {
  return (state, dispatch) => {
    if (isShortcodeNodeSelection(state)) {
      return false;
    }
    const type = marks["link"]!;
    const { from, to, mark, text: original } = linkFields(state);
    const address = href.trim();
    if (!address && !state.doc.rangeHasMark(from, to, type)) return false;
    const $from = state.doc.resolve(from);
    if (from === to && !$from.parent.type.allowsMarkType(type)) return false;
    if (!dispatch) return true;

    const tr = state.tr;
    if (!address) {
      tr.removeMark(from, to, type);
    } else {
      const link = type.create({
        href: address,
        target: newTab ? "_blank" : null,
        title: mark?.attrs["title"] ?? null,
      });
      // 多段选区或包含图片等原子节点时，链接只包住现有内容，不拿输入框的纯文本替换。
      const singleBlock = $from.sameParent(state.doc.resolve(to));
      const onlyText =
        singleBlock &&
        $from.parent.content
          .cut($from.parentOffset, $from.parentOffset + to - from)
          .content.every((node) => node.isText);
      const replace =
        from === to || (onlyText && text !== undefined && text !== "" && text !== original);
      if (replace) {
        const originalMarks =
          from === to ? (state.storedMarks ?? $from.marks()) : ($from.nodeAfter?.marks ?? []);
        tr.replaceWith(from, to, schema.text(text || address, link.addToSet(originalMarks)));
      } else {
        tr.addMark(from, to, link);
      }
    }
    dispatch(tr.scrollIntoView());
    return true;
  };
}

/** 兼容只提交地址和打开方式的经典工具条调用。 */
export function setLink(href: string, newTab: boolean): Command {
  return applyClassicLink(href, newTab);
}

/** 在光标处插入一个块（更多、水平线）。 */
export function insertBlock(name: "more" | "horizontal_rule"): Command {
  return (state, dispatch) => {
    if (dispatch) {
      dispatch(state.tr.replaceSelectionWith(nodes[name]!.create()).scrollIntoView());
    }

    return true;
  };
}

/** Tab / Shift-Tab 仅在列表项内下沉或上提，普通段落保持原生焦点导航。 */
export const indentList: Command = sinkListItem(nodes["list_item"]!);
export const outdentList: Command = liftListItem(nodes["list_item"]!);

function changeIndent(delta: 1 | -1): Command {
  return (state, dispatch, view) => {
    if (isShortcodeNodeSelection(state)) {
      return false;
    }
    if (listType(state)) {
      return (delta === 1 ? indentList : outdentList)(state, dispatch, view);
    }
    const tr = state.tr;
    const { from, to } = state.selection;
    state.doc.nodesBetween(from, to, (node, pos) => {
      if (node.type === nodes["list_item"]) return false;
      if (!isAlignable(node)) return;
      const current = Number(node.attrs["indent"]);
      const indent = Math.max(0, Math.min(classicIndentMax, current + delta));
      if (indent !== current) tr.setNodeMarkup(pos, undefined, { ...node.attrs, indent });
      return false;
    });
    if (tr.docChanged) dispatch?.(tr);
    return tr.docChanged;
  };
}

export const indent = changeIndent(1);
export const outdent = changeIndent(-1);

/** 清除选区内的文字装饰；光标处只改变随后输入的文字，保留标题、代码及链接等语义。 */
export const clearFormatting: Command = (state, dispatch) => {
  if (isShortcodeNodeSelection(state)) {
    return false;
  }
  const { from, to, empty } = state.selection;
  const tr = state.tr;
  updateColor(state, tr, null);
  for (const name of ["strong", "em", "del", "u", "sub", "sup"]) {
    const type = marks[name]!;
    if (empty) tr.removeStoredMark(type);
    else tr.removeMark(from, to, type);
  }
  dispatch?.(tr);
  return true;
};

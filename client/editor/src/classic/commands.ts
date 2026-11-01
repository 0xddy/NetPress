// 经典编辑器工具条的命令（照 WordPress TinyMCE 的那一套）：段落格式、粗斜删、列表、引用、对齐、链接、更多、水平线、缩进、清除格式。

import { __ } from "@netpress/editor-sdk";
import { lift, setBlockType, toggleMark, wrapIn } from "prosemirror-commands";
import type { MarkType, NodeType } from "prosemirror-model";
import { liftListItem, sinkListItem, wrapInList } from "prosemirror-schema-list";
import type { Command, EditorState } from "prosemirror-state";
import { isAlignable, schema } from "./schema";

const nodes = schema.nodes as Record<string, NodeType>;
const marks = schema.marks as Record<string, MarkType>;

/** 段落格式下拉的选项（WordPress：段落、一级至六级标题、预格式化）。 */
export const FORMATS: ReadonlyArray<{ value: string; label: string }> = [
  {
    value: "p",
    get label() {
      return __("段落");
    },
  },
  {
    value: "h1",
    get label() {
      return __("一级标题");
    },
  },
  {
    value: "h2",
    get label() {
      return __("二级标题");
    },
  },
  {
    value: "h3",
    get label() {
      return __("三级标题");
    },
  },
  {
    value: "h4",
    get label() {
      return __("四级标题");
    },
  },
  {
    value: "h5",
    get label() {
      return __("五级标题");
    },
  },
  {
    value: "h6",
    get label() {
      return __("六级标题");
    },
  },
  {
    value: "pre",
    get label() {
      return __("预格式化");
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
  if (value === "pre") {
    return setBlockType(nodes["code_block"]!);
  }

  if (/^h[1-6]$/.test(value)) {
    return setBlockType(nodes["heading"]!, { level: Number(value.slice(1)) });
  }

  return setBlockType(nodes["paragraph"]!);
}

/** 行内格式开关。 */
export function mark(name: "strong" | "em" | "del"): Command {
  return toggleMark(marks[name]!);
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

/** 选区在哪种列表里（最近的一层）。 */
export function listType(state: EditorState): "bullet_list" | "ordered_list" | null {
  const { $from } = state.selection;
  for (let depth = $from.depth; depth > 0; depth--) {
    const name = $from.node(depth).type.name;
    if (name === "bullet_list" || name === "ordered_list") {
      return name;
    }
  }

  return null;
}

/** 列表开关：同类就退出，别的列表就换类型，不在列表里就包起来。 */
export function toggleList(name: "bullet_list" | "ordered_list"): Command {
  return (state, dispatch, view) => {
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

/** 选区是不是在引用里。 */
export function inQuote(state: EditorState): boolean {
  const { $from } = state.selection;
  for (let depth = $from.depth; depth > 0; depth--) {
    if ($from.node(depth).type === nodes["blockquote"]) {
      return true;
    }
  }

  return false;
}

/** 引用开关。 */
export const toggleQuote: Command = (state, dispatch, view) =>
  inQuote(state)
    ? lift(state, dispatch, view)
    : wrapIn(nodes["blockquote"]!)(state, dispatch, view);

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
  const type = marks["link"]!;
  const { $from, from, to } = state.selection;
  const found =
    type.isInSet($from.marks()) ?? (from !== to ? findMark(state, from, to, type) : undefined);
  return found ? String(found.attrs["href"]) : null;
}

function findMark(state: EditorState, from: number, to: number, type: MarkType) {
  let found: ReturnType<MarkType["isInSet"]>;
  state.doc.nodesBetween(from, to, (node) => {
    found ??= type.isInSet(node.marks);
  });
  return found;
}

/** 设链接（空地址就去掉）；光标没选字时把地址本身插进去当链接文字。 */
export function setLink(href: string, newTab: boolean): Command {
  return (state, dispatch) => {
    const type = marks["link"]!;
    const { from, to, empty, $from } = state.selection;
    let tr = state.tr;
    if (href.trim().length === 0) {
      if (empty) {
        const range = markRange($from.pos, state, type);
        if (range === null) {
          return false;
        }

        tr = tr.removeMark(range.from, range.to, type);
      } else {
        tr = tr.removeMark(from, to, type);
      }
    } else {
      const linkMark = type.create({ href: href.trim(), target: newTab ? "_blank" : null });
      if (empty) {
        const range = markRange($from.pos, state, type);
        if (range !== null) {
          tr = tr.removeMark(range.from, range.to, type).addMark(range.from, range.to, linkMark);
        } else {
          tr = tr.insert(from, schema.text(href.trim(), [linkMark]));
        }
      } else {
        tr = tr.removeMark(from, to, type).addMark(from, to, linkMark);
      }
    }

    if (dispatch) {
      dispatch(tr.scrollIntoView());
    }

    return true;
  };
}

/** 光标所在的那一段同一个链接的范围。 */
function markRange(
  pos: number,
  state: EditorState,
  type: MarkType,
): { from: number; to: number } | null {
  const $pos = state.doc.resolve(pos);
  const parent = $pos.parent;
  const start = $pos.parentOffset;
  let found: { from: number; to: number } | null = null;
  let offset = 0;
  parent.forEach((child) => {
    const childStart = offset;
    offset += child.nodeSize;
    if (found === null && childStart <= start && start <= offset && type.isInSet(child.marks)) {
      found = { from: $pos.start() + childStart, to: $pos.start() + offset };
    }
  });
  return found;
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

/** 增加缩进：只对列表项（下沉一级）。 */
export const indent: Command = sinkListItem(nodes["list_item"]!);

/** 减少缩进：列表项上提一级。 */
export const outdent: Command = liftListItem(nodes["list_item"]!);

/** 清除格式：去掉全部行内格式，文本块回到段落。 */
export const clearFormatting: Command = (state, dispatch) => {
  const { from, to } = state.selection;
  let tr = state.tr;
  for (const type of Object.values(marks)) {
    if (type.name !== "link") {
      tr = tr.removeMark(from, to, type);
    }
  }

  tr = tr.setBlockType(from, to, nodes["paragraph"]!);
  if (dispatch) {
    dispatch(tr);
  }

  return true;
};

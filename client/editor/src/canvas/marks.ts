/**
 * 行内标记的命令与查询（行内工具栏与链接浮层用的那一层，纯状态计算，不碰 DOM）。
 * 标记本身在 schema 里：link / strong / em / underline / strike / code / mark / sub / sup；
 * 代码区块允许显式格式，其他声明 spec.marks="" 的纯文本块仍不允许格式（canFormat）。
 */
import type { Mark, MarkType, ResolvedPos } from "prosemirror-model";
import { TextSelection, type Command, type EditorState } from "prosemirror-state";
import { linkRel } from "../schema/link-rel";
import { inlineLinkEntity, type InlineLinkEntity } from "../schema/link-entity";
import { safeAddress } from "./figure-html";

/** 光标 / 选区上这个标记生效没有。 */
export function markActive(state: EditorState, type: MarkType): boolean {
  const { empty, from, to, $from } = state.selection;
  // 空选区看「下一个字会带什么标记」：storedMarks 是刚按过按钮还没打字的状态
  if (empty) return type.isInSet(state.storedMarks ?? $from.marks()) !== undefined;
  return state.doc.rangeHasMark(from, to, type);
}

/** 清除格式（Ctrl \）：选区里所有标记一起去掉；空选区只去掉 storedMarks。 */
export const clearFormats: Command = (state, dispatch) => {
  const { empty, from, to, $from } = state.selection;
  if (empty) {
    if ((state.storedMarks ?? $from.marks()).length === 0) return false;
    dispatch?.(state.tr.setStoredMarks([]));
    return true;
  }
  const types = Object.values(state.schema.marks);
  if (!types.some((type) => state.doc.rangeHasMark(from, to, type))) return false;
  dispatch?.(state.tr.removeMark(from, to, null));
  return true;
};

/** 链接：地址、标题与整段链接在文档里的范围。 */
export interface LinkInfo {
  readonly href: string;
  readonly title: string | null;
  readonly newTab: boolean;
  readonly rel: string | null;
  readonly className: string | null;
  readonly entity?: InlineLinkEntity | undefined;
  readonly from: number;
  readonly to: number;
}

/** 某个位置上的标记及其整段范围（相邻的、同一个标记的文本节点算一段）。 */
function markRangeAt(
  $pos: ResolvedPos,
  type: MarkType,
): { mark: Mark; from: number; to: number } | null {
  const parent = $pos.parent;
  if (!parent.inlineContent) return null;
  let index = $pos.index();
  let child = parent.maybeChild(index);
  let mark = child ? type.isInSet(child.marks) : undefined;
  // 光标正好在两个节点之间时 index 指向后一个：后一个不带标记就看前一个
  if (!mark && $pos.textOffset === 0 && index > 0) {
    index -= 1;
    child = parent.maybeChild(index);
    mark = child ? type.isInSet(child.marks) : undefined;
  }
  if (!mark || !child) return null;
  let from = $pos.start();
  for (let i = 0; i < index; i++) from += parent.child(i).nodeSize;
  let to = from + child.nodeSize;
  for (let i = index - 1; i >= 0; i--) {
    const node = parent.child(i);
    if (!mark.isInSet(node.marks)) break;
    from -= node.nodeSize;
  }
  for (let i = index + 1; i < parent.childCount; i++) {
    const node = parent.child(i);
    if (!mark.isInSet(node.marks)) break;
    to += node.nodeSize;
  }
  return { mark, from, to };
}

/** 选区里 / 光标处的链接（选区起点不在链接里时，取选区里第一个链接）。 */
export function linkAt(state: EditorState): LinkInfo | null {
  const type = state.schema.marks.link;
  if (!type) return null;
  const { empty, from, to, $from } = state.selection;
  let found = markRangeAt($from, type);
  if (!found && !empty) {
    let inside: number | null = null;
    state.doc.nodesBetween(from, to, (node, pos) => {
      if (inside === null && node.isText && type.isInSet(node.marks)) inside = pos + 1;
      return inside === null;
    });
    if (inside !== null) found = markRangeAt(state.doc.resolve(inside), type);
  }
  if (!found) return null;
  const href = found.mark.attrs.href;
  const title = found.mark.attrs.title;
  return {
    href: typeof href === "string" ? href : "",
    title: typeof title === "string" ? title : null,
    newTab: found.mark.attrs.target === "_blank",
    rel: typeof found.mark.attrs.rel === "string" ? found.mark.attrs.rel : null,
    className: typeof found.mark.attrs.class === "string" ? found.mark.attrs.class : null,
    entity: inlineLinkEntity(found.mark.attrs.entityId, found.mark.attrs.entityType),
    from: found.from,
    to: found.to,
  };
}

/** 要加链接的范围：有选区就是选区，空选区落在链接里就是整段链接。 */
function linkTarget(state: EditorState): { from: number; to: number } | null {
  if (!state.selection.empty) return { from: state.selection.from, to: state.selection.to };
  const link = linkAt(state);
  return link ? { from: link.from, to: link.to } : null;
}

/**
 * 设链接：先去掉范围里的旧链接再加新的。
 * 允许空光标插入时，使用站内建议标题或地址本身作为文字。
 */
export function setLink(
  href: string,
  newTab: boolean,
  insertAtCaret = false,
  options: {
    readonly text?: string | undefined;
    readonly nofollow?: boolean | undefined;
    readonly className?: string | undefined;
    readonly entity?: InlineLinkEntity | undefined;
  } = {},
): Command {
  return (state, dispatch) => {
    const type = state.schema.marks.link;
    const target = type ? linkTarget(state) : null;
    if (
      !type ||
      !safeAddress(href, true) ||
      !state.selection.$from.parent.type.allowsMarkType(type)
    )
      return false;
    if (
      !target &&
      !(
        insertAtCaret &&
        state.selection instanceof TextSelection &&
        state.selection.empty &&
        state.selection.$from.parent.inlineContent
      )
    )
      return false;
    if (dispatch) {
      const previous = linkAt(state);
      const existing =
        target && previous?.from === target.from && previous.to === target.to ? previous : null;
      const rel = new Set(existing?.rel?.split(/\s+/));
      if (!newTab) rel.delete("noopener");
      if (options.nofollow === true) rel.add("nofollow");
      if (options.nofollow === false) rel.delete("nofollow");
      const entity = options.entity ?? (existing?.href === href ? existing.entity : undefined);
      const mark = type.create({
        href,
        title: existing?.title ?? null,
        target: newTab ? "_blank" : null,
        rel: linkRel([...rel].join(" "), newTab),
        class: options.className === undefined ? existing?.className ?? null : options.className || null,
        entityId: entity?.id ?? null,
        entityType: entity?.type ?? null,
      });
      const tr = state.tr;
      if (target) {
        if (existing && options.text !== undefined && options.text !== state.doc.textBetween(target.from, target.to))
          tr.replaceWith(target.from, target.to, state.schema.text(options.text || href, [mark]));
        else tr.removeMark(target.from, target.to, type).addMark(target.from, target.to, mark);
      }
      else
        tr.replaceSelectionWith(
          state.schema.text(
            options.text || href,
            mark.addToSet(state.storedMarks ?? state.selection.$from.marks()),
          ),
          false,
        );
      dispatch(tr.scrollIntoView());
    }
    return true;
  };
}

/** 去掉链接。 */
export const removeLink: Command = (state, dispatch) => {
  const type = state.schema.marks.link;
  const target = type ? linkTarget(state) : null;
  if (!type || !target) return false;
  if (!state.doc.rangeHasMark(target.from, target.to, type)) return false;
  dispatch?.(state.tr.removeMark(target.from, target.to, type));
  return true;
};

/** 这个选区能不能加格式：有选中的文字、在同一个文本块里、而且这种块允许标记。 */
export function canFormat(state: EditorState): boolean {
  const { empty, $from, $to } = state.selection;
  if (empty || !$from.sameParent($to)) return false;
  if (!$from.parent.inlineContent) return false;
  return $from.parent.type.spec.marks !== "";
}

/** 普通文字光标也能创建链接；节点选区和禁止链接标记的纯文本块不提供入口。 */
export function canLink(state: EditorState): boolean {
  const { selection } = state;
  const type = state.schema.marks.link;
  return Boolean(
    type &&
    selection instanceof TextSelection &&
    selection.$from.sameParent(selection.$to) &&
    selection.$from.parent.inlineContent &&
    selection.$from.parent.type.allowsMarkType(type),
  );
}

const SCHEME = /^([A-Za-z][A-Za-z0-9+.-]*):/;
const ALLOWED = new Set(["http", "https", "mailto", "tel"]);

/** 整一下用户填的地址：去空格、没写协议的补 https://；只放过 http / https / mailto / tel 与站内路径。 */
export function normalizeHref(input: string): string | null {
  const value = input.trim();
  if (value === "" || /[\s\\\p{Cc}]/u.test(value)) return null;
  if (value.startsWith("/") || value.startsWith("#") || value.startsWith(".")) return value;
  const scheme = SCHEME.exec(value);
  if (!scheme) return `https://${value}`;
  return ALLOWED.has(scheme[1]!.toLowerCase()) ? value : null;
}

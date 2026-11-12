import { apiFetch, type BlockEditContext, type BlockTree } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import { Fragment, Slice, type Node } from "prosemirror-model";
import { NodeSelection, Selection, TextSelection, type EditorState, type Transaction } from "prosemirror-state";
import { allowsBlockNodes, permitsAllowedBlocks } from "../canvas/allowed-blocks";
import { canChangeBlocks, canInsertChildren } from "../canvas/locks";
import { nodeName } from "../schema/schema";
import { newId } from "../serialize/ids";

export type WordPressClipboardContext = Pick<BlockEditContext, "apiBase" | "csrf">;

const paragraph = nodeName("core/paragraph");
const heading = nodeName("core/heading");
const list = nodeName("core/list");
const listItem = nodeName("core/list-item");

/** HTML 优先。只有完整的起始注释才作为区块源码，普通文字仍走原有粘贴。 */
export function wordpressClipboardMarkup(data: DataTransfer): string | null {
  const markup = data.getData("text/html") || data.getData("text/plain");
  return /<!-- wp:[a-z][\w-]*(?:\/[a-z][\w-]*)?(?=\s|\/?-->)[\s\S]*?-->/.test(markup)
    ? markup
    : null;
}

export function readWordPressClipboard(context: WordPressClipboardContext, markup: string, signal: AbortSignal) {
  return apiFetch<BlockTree>(context, context.apiBase + "/blocks/clipboard", { body: { markup }, signal });
}

/** 无法拆分的单块文字区继续走本身的富文本粘贴。 */
export function canPasteWordPressBlocks(selection: Selection): boolean {
  if (!(selection instanceof TextSelection) || !selection.$from.sameParent(selection.$to)) return true;
  const name = selection.$from.parent.type.name;
  return name === paragraph || name === heading;
}

export function pasteWordPressNodes(state: EditorState, nodes: readonly Node[]): Transaction | null {
  const { selection } = state;
  if (nodes.length === 0 || !canPasteWordPressBlocks(selection)) return null;
  if (!(selection instanceof TextSelection)) {
    return replaceBlocks(state, selection.from, selection.to, nodes);
  }
  const { $from, $to } = selection;
  if (!$from.sameParent($to)) {
    const tr = pasteTransaction(state).replaceSelection(new Slice(Fragment.fromArray(nodes), 0, 0));
    return permitsAllowedBlocks(tr, state) ? tr.scrollIntoView() : null;
  }
  const target = $from.parent;
  if ($from.depth > 1 && $from.node(-1).type.name === listItem)
    return pasteListItems(state, selection, nodes);
  if ($from.parentOffset === 0 && $to.parentOffset === target.content.size)
    return replaceBlocks(state, $from.before(), $from.after(), nodes);

  const prefix = target.content.cut(0, $from.parentOffset);
  const suffix = target.content.cut($to.parentOffset);
  const first = nodes[0]!;
  const joined = prefix.append(first.content);
  const merges = first.type.name === paragraph && target.type.validContent(joined);
  const leading = merges ? joined : prefix;
  const from = $from.before();
  const retain = merges || leading.size > 0 || !canChangeBlocks(state, from, $from.after(), "remove");
  const inserted = merges ? nodes.slice(1) : nodes;
  const result = retain ? [target.copy(leading), ...inserted] : [...inserted];
  const focus = result.length - 1;
  if (suffix.size) {
    const type = state.schema.nodes[paragraph]!;
    const attrs = target.type === type ? target.attrs : {};
    result.push(type.create({ ...attrs, id: newId() }, suffix));
  }
  return replaceBlocks(state, from, $from.after(), result, focus, retain);
}

/** 在列表项正文粘贴时，原列表继续管理项目符号和起始序号。 */
function pasteListItems(state: EditorState, selection: TextSelection, nodes: readonly Node[]): Transaction | null {
  const { $from, $to } = selection;
  const item = $from.node(-1);
  const target = $from.parent;
  if (item.firstChild !== target) return null;
  const items: Node[] = [];
  for (const node of nodes) {
    if (node.type.name === list) items.push(...node.content.content);
    else if (node.type.name === paragraph) items.push(item.type.create({ id: newId() }, node));
    else return null;
  }
  const first = items.shift();
  const firstParagraph = first?.firstChild;
  if (!firstParagraph || firstParagraph.type !== target.type) return null;
  const leading = target.copy(target.content.cut(0, $from.parentOffset).append(firstParagraph.content));
  const trailing = target.content.cut($to.parentOffset);
  const retained = item.copy(Fragment.fromArray([
    leading, ...item.content.content.slice(1), ...first.content.content.slice(1),
  ]));
  const result = [retained, ...items];
  const focus = result.length - 1;
  if (trailing.size)
    result.push(item.type.create({ id: newId() }, target.type.create({ id: newId() }, trailing)));
  return replaceBlocks(state, $from.before(-1), $from.after(-1), result, focus, true);
}

function pasteTransaction(state: EditorState): Transaction {
  return closeHistory(state.tr).setMeta("uiEvent", "paste");
}

function replaceBlocks(
  state: EditorState, from: number, to: number, nodes: readonly Node[],
  focus = nodes.length - 1, retainsFirst = false,
): Transaction | null {
  const $from = state.doc.resolve(from);
  const $to = state.doc.resolve(to);
  if (!$from.sameParent($to)) return null;
  if (!retainsFirst && !canChangeBlocks(state, from, to, "remove")) return null;
  const added = retainsFirst ? nodes.slice(1) : nodes;
  if (added.length && !canInsertChildren(state, $from.depth > 0 ? $from.before() : null, added.map(node => node.type)))
    return null;
  const content = Fragment.fromArray(nodes);
  if (!allowsBlockNodes($from.parent, added) || !$from.parent.canReplace($from.index(), $to.index(), content))
    return null;
  const tr = pasteTransaction(state).replaceWith(from, to, content);
  if (!permitsAllowedBlocks(tr, state)) return null;
  const focused = nodes[focus]!;
  const start = from + nodes.slice(0, focus).reduce((pos, node) => pos + node.nodeSize, 0);
  const end = start + focused.nodeSize;
  const selection = focused.isTextblock
    ? TextSelection.create(tr.doc, end - 1)
    : focused.type.name !== listItem && NodeSelection.isSelectable(focused)
      ? NodeSelection.create(tr.doc, start)
      : Selection.near(tr.doc.resolve(end - 1), -1);
  return tr.setSelection(selection).scrollIntoView();
}

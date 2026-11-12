import { apiFetch, type Block, type BlockEditContext, type BlockTree } from "@netpress/editor-sdk";
import { Fragment } from "prosemirror-model";
import { NodeSelection, Selection, type EditorState } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { allowsBlockNodes, permitsAllowedBlocks } from "../canvas/allowed-blocks";
import { type BlockSpan } from "../canvas/blocks";
import { canChangeBlocks, canInsertChildren } from "../canvas/locks";
import { navigationSubmenuWithChildren } from "../canvas/navigation-menu";
import { copyBlocks } from "../patterns/commands";
import { blocksToNodes, type Codec } from "../serialize/json";

/** 普通外部文字和图片无法转换成导航区块；序列化正文优先读 HTML。 */
export function wordpressClipboardMarkup(data: DataTransfer): string | null {
  const markup = data.getData("text/html") || data.getData("text/plain");
  return !data.files?.length && markup.includes("<!-- wp:") ? markup : null;
}

export function readWordPressClipboard(context: Pick<BlockEditContext, "apiBase" | "csrf">, markup: string, signal: AbortSignal) {
  return apiFetch<BlockTree>(context, `${context.apiBase}/blocks/clipboard`, { body: { markup }, signal });
}

/** 粘贴完整区块。单选容器优先收为子块，否则替换所选的同级区块。 */
export function pasteListBlocks(codec: Codec, state: EditorState, span: BlockSpan, blocks: readonly Block[]) {
  const nodes = blocksToNodes(codec, copyBlocks(blocks));
  if (nodes.length === 0) return null;
  const content = Fragment.fromArray(nodes);
  const types = nodes.map(node => node.type);
  const $from = state.doc.resolve(span.from);
  const target = span.count === 1 ? $from.nodeAfter : null;
  const tr = closeHistory(state.tr).setMeta("uiEvent", "paste");
  let first = span.from;
  if (target && canInsertChildren(state, span.from, types) &&
      (target.attrs.npSharedNavigationEditable === true || allowsBlockNodes(target, nodes)) &&
      target.canReplace(target.childCount, target.childCount, content)) {
    first = span.to - 1;
    tr.insert(first, content);
  } else {
    const submenu = navigationSubmenuWithChildren(state, span, content);
    if (submenu) {
      first += 1 + submenu.firstChild!.nodeSize;
      tr.replaceWith(span.from, span.to, submenu);
    } else {
      if (!canChangeBlocks(state, span.from, span.to, "remove") ||
          !canInsertChildren(state, $from.depth > 0 ? $from.before() : null, types) ||
          !(span.parent.attrs.npSharedNavigationEditable === true || allowsBlockNodes(span.parent, nodes)) ||
          !span.parent.canReplace(span.index, span.index + span.count, content)) return null;
      tr.replaceWith(span.from, span.to, content);
    }
  }
  if (!permitsAllowedBlocks(tr, state)) return null;
  tr.setSelection(NodeSelection.isSelectable(nodes[0]!)
    ? NodeSelection.create(tr.doc, first)
    : Selection.near(tr.doc.resolve(first + 1), 1));
  return { tr, first, count: nodes.length };
}

/**
 * 「正在打字」的判断：区块工具栏在打字时收起，鼠标动一下或移光标再出来（WordPress 的做法）。
 * 打字 = 事务只在一个文本块里增删了行内内容：每一步都是不打开节点边界的替换（插入一段行内内容，或删掉几个字符）。
 * 回车拆块、退格并块、移动 / 插入 / 变换区块、粘贴都不算，工具栏照常显示。
 */
import { ReplaceStep } from "prosemirror-transform";
import type { Transaction } from "prosemirror-state";

/** 这个事务是不是打字。 */
export function isTypingTransaction(transaction: Transaction): boolean {
  if (!transaction.docChanged || !transaction.selection.empty) return false;
  if (transaction.getMeta("paste") !== undefined || transaction.getMeta("uiEvent") !== undefined)
    return false;
  return transaction.steps.every((step) => {
    if (!(step instanceof ReplaceStep)) return false;
    const { slice } = step;
    if (slice.openStart !== 0 || slice.openEnd !== 0) return false;
    if (slice.content.size === 0) return step.to - step.from <= 2;
    return slice.content.childCount === 1 && slice.content.firstChild!.isInline;
  });
}

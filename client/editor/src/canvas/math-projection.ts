/** 初次生成公式只补派生字段；不能借此跳过作者源码、结构或其他区块的脏状态。 */
import type { Block, BlockTree } from "@netpress/editor-sdk";
import type { Transaction } from "prosemirror-state";
import { AttrStep } from "prosemirror-transform";
import { nodeName } from "../schema/schema";

export function isInitialMathProjection(transaction: Transaction): boolean {
  return transaction.getMeta("mathInitialProjection") === true &&
    transaction.getMeta("addToHistory") === false && transaction.steps.length > 0 &&
    transaction.steps.every((step, index) => step instanceof AttrStep && step.attr === "mathML" &&
      typeof step.value === "string" && step.value.length <= 65536 &&
      transaction.docs[index]?.nodeAt(step.pos)?.type.name === nodeName("core/math"));
}

/** 保存基线只吸收相同身份、相同源码的首次投影，保留全部作者改动的比较基线。 */
export function applyInitialMathProjection(baseline: BlockTree, current: BlockTree): BlockTree {
  const live = new Map<string, Block>();
  const collect = (blocks: readonly Block[]) => {
    for (const block of blocks) {
      if (block.type === "core/math" && block.id) live.set(block.id, block);
      collect(block.children ?? []);
    }
  };
  collect(current.blocks);
  const project = (block: Block): Block => {
    const match = block.id ? live.get(block.id) : undefined;
    const mathML = match?.attrs?.mathML;
    const attrs = block.type === "core/math" && typeof block.attrs?.latex === "string" && block.attrs.latex.length > 0 && !block.attrs.mathML &&
      match?.attrs?.latex === block.attrs?.latex && typeof mathML === "string" && mathML.length > 0
      // 按画布序列化的字段顺序复制基线旧值，避免属性键顺序造成撤销后的假脏状态。
      ? Object.fromEntries([...new Set([...Object.keys(match?.attrs ?? {}), ...Object.keys(block.attrs ?? {})])]
        .filter(key => key === "mathML" || Object.prototype.hasOwnProperty.call(block.attrs, key))
        .map(key => [key, key === "mathML" ? mathML : block.attrs![key]])) : block.attrs;
    return { ...block, ...(attrs ? { attrs } : {}), ...(block.children ? { children: block.children.map(project) } : {}) };
  };
  return { ...baseline, blocks: baseline.blocks.map(project) };
}

/**
 * 修订对比页照 WordPress revision.php 的「已删除 | 已添加」两栏对比：把一个字段拆成行，按行对齐（LCS），
 * 连着的删除行与添加行两两配对再做字级 diff（diffText），多出来的单独成行；没变的行两边原样（WordPress 的上下文行全显示）。
 *
 * 正文是区块树：经典区块（core/freeform）按它的 HTML 分行，别的区块一块一行——有内容属性的取内容（带行内标签，同 WordPress 显示源码），
 * 没有的用区块摘要（「图片 · 替代文本」）；嵌套的子区块跟在父区块后面。
 */
import type { Block, BlockTree } from "@netpress/editor-sdk";
import type { BlockDefinition } from "../schema/definitions";
import { contentAttribute } from "../schema/definitions";
import { blockSummary, diffText, type TextSegment } from "./diff";

/** 对比表的一行：左边旧、右边新；某一边为 null 表示那边是空格子。 */
export interface DiffLine {
  readonly kind: "context" | "changed" | "deleted" | "added";
  readonly left: readonly TextSegment[] | null;
  readonly right: readonly TextSegment[] | null;
}

/** 区块树拆成对比用的行。 */
export function blockLines(
  tree: BlockTree,
  definitions: ReadonlyMap<string, BlockDefinition>,
): string[] {
  const lines: string[] = [];
  const walk = (blocks: readonly Block[]): void => {
    for (const block of blocks) {
      const attrs = (block.attrs ?? {}) as Readonly<Record<string, unknown>>;
      if (block.type === "core/freeform" && typeof attrs.html === "string") {
        for (const line of attrs.html.split("\n")) {
          if (line.trim() !== "") lines.push(line);
        }
      } else {
        const definition = definitions.get(block.type);
        const name = definition ? contentAttribute(definition.content) : "text";
        const content = name ? attrs[name] : undefined;
        lines.push(
          typeof content === "string" && content.trim() !== ""
            ? content
            : blockSummary(block, definitions),
        );
      }

      if (block.children && block.children.length > 0) walk(block.children);
    }
  };
  walk(tree.blocks);
  return lines;
}

/** 普通文字字段（标题、摘要）拆成行。 */
export function textLines(text: string): string[] {
  return text === "" ? [] : text.split("\n");
}

/** 行上限：两边加起来超过就不做 LCS 了，整段删 + 整段加。 */
const LINE_LIMIT = 3000;

/** 按行对齐，输出两栏对比表的行。两边一样给全是上下文行；两边都空给空数组。 */
export function diffLines(before: readonly string[], after: readonly string[]): DiffLine[] {
  const ops: Array<{ kind: "same" | "del" | "add"; text: string }> = [];
  if (before.length + after.length > LINE_LIMIT) {
    for (const text of before) ops.push({ kind: "del", text });
    for (const text of after) ops.push({ kind: "add", text });
  } else {
    // 公共头尾先摘掉，中间做 LCS
    let head = 0;
    while (head < before.length && head < after.length && before[head] === after[head]) head++;
    let tail = 0;
    while (
      tail < before.length - head &&
      tail < after.length - head &&
      before[before.length - 1 - tail] === after[after.length - 1 - tail]
    )
      tail++;
    const a = before.slice(head, before.length - tail);
    const b = after.slice(head, after.length - tail);
    for (let i = 0; i < head; i++) ops.push({ kind: "same", text: before[i]! });
    const n = a.length;
    const m = b.length;
    const table: number[][] = Array.from({ length: n + 1 }, () => new Array<number>(m + 1).fill(0));
    for (let i = n - 1; i >= 0; i--) {
      for (let j = m - 1; j >= 0; j--) {
        table[i]![j] =
          a[i] === b[j]
            ? table[i + 1]![j + 1]! + 1
            : Math.max(table[i + 1]![j]!, table[i]![j + 1]!);
      }
    }
    let i = 0;
    let j = 0;
    while (i < n && j < m) {
      if (a[i] === b[j]) {
        ops.push({ kind: "same", text: a[i]! });
        i++;
        j++;
      } else if (table[i + 1]![j]! >= table[i]![j + 1]!) {
        ops.push({ kind: "del", text: a[i++]! });
      } else {
        ops.push({ kind: "add", text: b[j++]! });
      }
    }
    while (i < n) ops.push({ kind: "del", text: a[i++]! });
    while (j < m) ops.push({ kind: "add", text: b[j++]! });
    for (let k = before.length - tail; k < before.length; k++)
      ops.push({ kind: "same", text: before[k]! });
  }

  // 连着的删除与添加两两配对（WordPress 表格渲染器的 _changed），配上的做字级 diff
  const rows: DiffLine[] = [];
  let k = 0;
  while (k < ops.length) {
    const op = ops[k]!;
    if (op.kind === "same") {
      const same: readonly TextSegment[] = [{ kind: "same", text: op.text }];
      rows.push({ kind: "context", left: same, right: same });
      k++;
      continue;
    }

    const dels: string[] = [];
    const adds: string[] = [];
    while (k < ops.length && ops[k]!.kind !== "same") {
      const each = ops[k]!;
      (each.kind === "del" ? dels : adds).push(each.text);
      k++;
    }

    const pairs = Math.min(dels.length, adds.length);
    for (let p = 0; p < pairs; p++) {
      const segments = diffText(dels[p]!, adds[p]!);
      rows.push({
        kind: "changed",
        left: segments.filter((s) => s.kind !== "ins"),
        right: segments.filter((s) => s.kind !== "del"),
      });
    }

    for (const text of dels.slice(pairs))
      rows.push({ kind: "deleted", left: [{ kind: "del", text }], right: null });
    for (const text of adds.slice(pairs))
      rows.push({ kind: "added", left: null, right: [{ kind: "ins", text }] });
  }

  return rows;
}

/** 有没有改动（全是上下文行就是没改）。 */
export function hasChanges(rows: readonly DiffLine[]): boolean {
  return rows.some((row) => row.kind !== "context");
}

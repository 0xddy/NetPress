/** 剪贴板沿用正文的区块树格式；完整区块保留数据，行内选区仍为普通文字。 */
import type { Block, BlockTree } from "@netpress/editor-sdk";
import type { Slice } from "prosemirror-model";
import { UNKNOWN, nodeName } from "../schema/schema";
import { blockOf, type Codec } from "./json";

/** HTML 解析会吞掉 pre 起始的一个 LF；仅在输出新建的 HTML 容器前补一次，不修改画布。 */
export function preservePreHtmlNewlines(root: ParentNode): void {
  for (const pre of root.querySelectorAll("pre:is(.np-block-preformatted,.wp-block-preformatted,.np-block-verse,.wp-block-verse)")) {
    const first = pre.firstChild;
    if (first?.nodeType === 3 && first.textContent?.startsWith("\n"))
      pre.insertBefore(pre.ownerDocument.createTextNode("\n"), first);
  }
}

function record(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function block(value: unknown): value is Block {
  return (
    record(value) &&
    typeof value.type === "string" &&
    (value.attrs === undefined || record(value.attrs)) &&
    (value.children === undefined || (Array.isArray(value.children) && value.children.every(block)))
  );
}

/** 只识别 NetPress 区块树；普通文本和其他应用的 JSON 继续走原粘贴流程。 */
export function parseBlockClipboard(text: string): BlockTree | null {
  try {
    const tree: unknown = JSON.parse(text);
    return record(tree) && tree.v === 1 && Array.isArray(tree.blocks) && tree.blocks.every(block)
      ? (tree as unknown as BlockTree)
      : null;
  } catch {
    return null;
  }
}

/** ProseMirror 的菜单复制、原生复制和剪切共用这一份纯文本序列化。 */
export function blockClipboardText(codec: Codec, slice: Slice): string {
  const nodes = [...Array(slice.content.childCount)].map((_, index) => slice.content.child(index));
  if (
    slice.openStart === 0 &&
    slice.openEnd === 0 &&
    nodes.length > 0 &&
    nodes.every(
      (node) =>
        node.type.name === UNKNOWN ||
        [...codec.definitions.keys()].some((name) => nodeName(name) === node.type.name),
    )
  )
    return JSON.stringify({ v: 1, blocks: nodes.map((node) => blockOf(codec, node)) });
  return slice.content.textBetween(0, slice.content.size, "\n\n");
}

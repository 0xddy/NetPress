import { EditorState, TextSelection } from "prosemirror-state";
import { describe, expect, it } from "vitest";
import { insertBlock, moveBlocks } from "../canvas/blocks";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { createCodec, treeToDoc } from "../serialize/json";
import { isTypingTransaction } from "./typing";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));
const definitions = indexDefinitions(CORE_BLOCKS);

function state(): EditorState {
  const doc = treeToDoc(
    codec,
    JSON.parse(
      `{"v":1,"blocks":[{"id":"a","type":"core/paragraph","attrs":{"text":"一二"}},{"id":"b","type":"core/paragraph","attrs":{"text":"三"}}]}`,
    ),
  );
  return EditorState.create({ doc, selection: TextSelection.create(doc, 3) });
}

describe("打字判断", () => {
  it("插字、删字算打字", () => {
    const s = state();
    expect(isTypingTransaction(s.tr.insertText("x"))).toBe(true);
    expect(isTypingTransaction(s.tr.delete(2, 3))).toBe(true);
  });

  it("回车拆块、移动区块、插入区块、粘贴不算", () => {
    const s = state();
    expect(isTypingTransaction(s.tr.split(3))).toBe(false);
    let moved = s.tr;
    moveBlocks(1)(s, (tr) => (moved = tr));
    expect(isTypingTransaction(moved)).toBe(false);
    let inserted = s.tr;
    insertBlock(codec, definitions.get("core/separator")!)(s, (tr) => (inserted = tr));
    expect(isTypingTransaction(inserted)).toBe(false);
    expect(isTypingTransaction(s.tr.insertText("x").setMeta("paste", true))).toBe(false);
    expect(isTypingTransaction(s.tr.setSelection(TextSelection.create(s.doc, 1)))).toBe(false);
  });
});

import type { Node } from "prosemirror-model";
import {
  EditorState,
  NodeSelection,
  TextSelection,
  type Command,
  type Selection,
  type Transaction,
} from "prosemirror-state";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema, nodeName } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import { idsPlugin } from "./create";
import {
  blockRange,
  blockTarget,
  duplicateBlocks,
  extendBlockSelection,
  insertBlock,
  insertBlockWith,
  insertParagraph,
  insertionPoint,
  moveBlocks,
  removeBlocks,
  setBlockAttr,
  transformBlock,
  transformOptions,
  wrapBlocks,
} from "./blocks";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));
const definitions = indexDefinitions(CORE_BLOCKS);

/** 一 | 二（标题）| 三：位置 0..3、3..6、6..9。 */
const THREE = `{"v":1,"blocks":[
  {"id":"a","type":"core/paragraph","attrs":{"text":"一"}},
  {"id":"b","type":"core/heading","attrs":{"text":"二","level":2}},
  {"id":"c","type":"core/paragraph","attrs":{"text":"三"}}]}`;

function stateOf(json: string, select?: (doc: Node) => Selection): EditorState {
  const doc = treeToDoc(codec, JSON.parse(json));
  const plugins = [idsPlugin()];
  return select
    ? EditorState.create({ doc, selection: select(doc), plugins })
    : EditorState.create({ doc, plugins });
}

function run(command: Command, state: EditorState): EditorState | null {
  let next: EditorState | null = null;
  const handled = command(state, (tr: Transaction) => {
    next = state.apply(tr);
  });
  return handled ? next : null;
}

function types(state: EditorState): string[] {
  return docToTree(codec, state.doc).blocks.map((b) => b.type);
}

function texts(state: EditorState): unknown[] {
  return docToTree(codec, state.doc).blocks.map((b) => b.attrs?.text);
}

const inHeading = (doc: Node) => TextSelection.create(doc, 4);
/** 从「一」里到「三」里：三块全选。 */
const acrossAll = (doc: Node) => TextSelection.create(doc, 1, 8);

describe("当前区块", () => {
  it("光标在哪个顶层块里就是哪个", () => {
    const target = blockTarget(stateOf(THREE, inHeading))!;
    expect(target.node.type.name).toBe(nodeName("core/heading"));
    expect([target.pos, target.end, target.index, target.depth]).toEqual([3, 6, 1, 1]);
  });

  it("列表里的光标算整个列表，栏里的段落算那个段落", () => {
    const list = stateOf(
      `{"v":1,"blocks":[{"id":"l","type":"core/list","children":[{"id":"i","type":"core/list-item","attrs":{"text":"项"}}]}]}`,
      (doc) => TextSelection.create(doc, 3),
    );
    expect(blockTarget(list)!.node.type.name).toBe(nodeName("core/list"));
    const columns = stateOf(
      `{"v":1,"blocks":[{"id":"cs","type":"core/columns","children":[{"id":"c1","type":"core/column","children":[{"id":"p","type":"core/paragraph","attrs":{"text":"栏里"}}]}]}]}`,
      (doc) => TextSelection.create(doc, 3),
    );
    const target = blockTarget(columns)!;
    expect(target.node.type.name).toBe(nodeName("core/paragraph"));
    expect(target.depth).toBe(3);
  });

  it("节点选区就是选中的那个", () => {
    const state = stateOf(THREE, (doc) => NodeSelection.create(doc, 6));
    expect(blockTarget(state)!.index).toBe(2);
  });
});

describe("多选范围", () => {
  it("跨过三块", () => {
    const range = blockRange(stateOf(THREE, acrossAll))!;
    expect([range.from, range.to, range.count, range.index]).toEqual([0, 9, 3, 0]);
  });

  it("尾巴刚落在下一块开头不算那一块", () => {
    expect(blockRange(stateOf(THREE, (doc) => TextSelection.create(doc, 1, 4)))).toBeNull();
    // 7 是「三」的开头：只到那里不算第三块
    expect(blockRange(stateOf(THREE, (doc) => TextSelection.create(doc, 1, 7)))?.count).toBe(2);
    expect(blockRange(stateOf(THREE, acrossAll))?.count).toBe(3);
  });

  it("一个块里的选区不是多选", () => {
    expect(blockRange(stateOf(THREE, (doc) => TextSelection.create(doc, 4, 5)))).toBeNull();
  });
});

describe("移动", () => {
  it("下移换位置，选区跟着走", () => {
    const next = run(moveBlocks(1), stateOf(THREE, inHeading))!;
    expect(texts(next)).toEqual(["一", "三", "二"]);
    expect(next.selection.$from.parent.textContent).toBe("二");
  });

  it("第一块不能上移", () => {
    expect(
      run(
        moveBlocks(-1),
        stateOf(THREE, (doc) => TextSelection.create(doc, 1)),
      ),
    ).toBeNull();
  });

  it("多选一起移", () => {
    const next = run(
      moveBlocks(1),
      stateOf(THREE, (doc) => TextSelection.create(doc, 1, 5)),
    )!;
    expect(texts(next)).toEqual(["三", "一", "二"]);
  });
});

describe("重复与删除", () => {
  it("重复一份，副本在后面、id 不同、选区移到副本", () => {
    const next = run(duplicateBlocks, stateOf(THREE, inHeading))!;
    const blocks = docToTree(codec, next.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual([
      "core/paragraph",
      "core/heading",
      "core/heading",
      "core/paragraph",
    ]);
    expect(blocks[2]!.id).not.toBe(blocks[1]!.id);
    expect(next.selection.$from.index(0)).toBe(2);
  });

  it("删除当前块，光标落在前一块末尾", () => {
    const next = run(removeBlocks, stateOf(THREE, inHeading))!;
    expect(texts(next)).toEqual(["一", "三"]);
    expect(next.selection.$from.parent.textContent).toBe("一");
  });

  it("删光了补一个空段落", () => {
    const next = run(
      removeBlocks,
      stateOf(
        `{"v":1,"blocks":[{"id":"a","type":"core/paragraph","attrs":{"text":"唯一"}}]}`,
        (doc) => TextSelection.create(doc, 1),
      ),
    )!;
    expect(types(next)).toEqual(["core/paragraph"]);
    expect(next.doc.textContent).toBe("");
  });
});

describe("前后插入与包进", () => {
  it("后面插一个空段落并把光标放进去", () => {
    const next = run(insertParagraph("after"), stateOf(THREE, inHeading))!;
    expect(types(next)).toEqual([
      "core/paragraph",
      "core/heading",
      "core/paragraph",
      "core/paragraph",
    ]);
    expect(next.selection.$from.index(0)).toBe(2);
    expect(next.selection.$from.parent.content.size).toBe(0);
  });

  it("多列里不能插段落", () => {
    const state = stateOf(
      `{"v":1,"blocks":[{"id":"cs","type":"core/columns","children":[{"id":"c1","type":"core/column","children":[{"id":"p","type":"core/paragraph","attrs":{"text":"栏"}}]}]}]}`,
      (doc) => NodeSelection.create(doc, 1),
    );
    expect(run(insertParagraph("after"), state)).toBeNull();
  });

  it("多选包进分组", () => {
    const next = run(wrapBlocks(codec, "core/group"), stateOf(THREE, acrossAll))!;
    const blocks = docToTree(codec, next.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual(["core/group"]);
    expect(blocks[0]!.children!.map((b) => b.type)).toEqual([
      "core/paragraph",
      "core/heading",
      "core/paragraph",
    ]);
  });

  it("包进多列：第一栏放选中的，再给一个空栏", () => {
    const next = run(wrapBlocks(codec, "core/columns"), stateOf(THREE, inHeading))!;
    const blocks = docToTree(codec, next.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual(["core/paragraph", "core/columns", "core/paragraph"]);
    const columns = blocks[1]!.children!;
    expect(columns).toHaveLength(2);
    expect(columns[0]!.children!.map((b) => b.type)).toEqual(["core/heading"]);
    expect(columns[1]!.children!.map((b) => b.type)).toEqual(["core/paragraph"]);
  });
});

describe("变换", () => {
  it("标题变段落保留文字与 id", () => {
    const next = run(transformBlock(codec, "core/paragraph"), stateOf(THREE, inHeading))!;
    const blocks = docToTree(codec, next.doc).blocks;
    expect(blocks[1]).toMatchObject({ id: "b", type: "core/paragraph", attrs: { text: "二" } });
  });

  it("段落变列表，每段一项；列表变段落，每项一段", () => {
    const list = run(transformBlock(codec, "core/list"), stateOf(THREE, inHeading))!;
    const listBlock = docToTree(codec, list.doc).blocks[1]!;
    expect(listBlock.type).toBe("core/list");
    expect(listBlock.children!.map((c) => c.attrs?.text)).toEqual(["二"]);

    const two = stateOf(
      `{"v":1,"blocks":[{"id":"l","type":"core/list","children":[{"id":"i1","type":"core/list-item","attrs":{"text":"甲"}},{"id":"i2","type":"core/list-item","attrs":{"text":"乙"}}]}]}`,
      (doc) => TextSelection.create(doc, 3),
    );
    const paragraphs = run(transformBlock(codec, "core/paragraph"), two)!;
    expect(texts(paragraphs)).toEqual(["甲", "乙"]);
    expect(docToTree(codec, paragraphs.doc).blocks[0]!.id).toBe("l");
  });

  it("段落变引用、引用变段落", () => {
    const quote = run(transformBlock(codec, "core/quote"), stateOf(THREE, inHeading))!;
    expect(types(quote)).toEqual(["core/paragraph", "core/quote", "core/paragraph"]);
    expect(docToTree(codec, quote.doc).blocks[1]!.attrs?.text).toBe("二");
    const back = run(transformBlock(codec, "core/paragraph"), quote)!;
    expect(texts(back)).toEqual(["一", "二", "三"]);
  });

  it("变成代码去掉标记；同类型只改属性", () => {
    const bold = stateOf(
      `{"v":1,"blocks":[{"id":"p","type":"core/paragraph","attrs":{"text":"<strong>粗</strong>体"}}]}`,
      (doc) => TextSelection.create(doc, 1),
    );
    const code = run(transformBlock(codec, "core/code"), bold)!;
    expect(docToTree(codec, code.doc).blocks[0]).toMatchObject({
      type: "core/code",
      attrs: { text: "粗体" },
    });
    const ordered = run(
      transformBlock(codec, "core/list", { ordered: true }),
      run(transformBlock(codec, "core/list"), stateOf(THREE, inHeading))!,
    )!;
    expect(docToTree(codec, ordered.doc).blocks[1]!.attrs?.ordered).toBe(true);
  });

  it("原子不能变；文本区块能变的就那五种", () => {
    const image = stateOf(
      `{"v":1,"blocks":[{"id":"i","type":"core/image","attrs":{"src":"/a.png"}}]}`,
      (doc) => NodeSelection.create(doc, 0),
    );
    expect(transformOptions(codec, blockTarget(image)!)).toEqual([]);
    expect(
      transformOptions(codec, blockTarget(stateOf(THREE, inHeading))!).map((d) => d.name),
    ).toEqual(["core/paragraph", "core/heading", "core/list", "core/quote", "core/code"]);
  });

  it("改属性", () => {
    const next = run(setBlockAttr("align", "center"), stateOf(THREE, inHeading))!;
    expect(docToTree(codec, next.doc).blocks[1]!.attrs?.align).toBe("center");
  });
});

describe("插入新区块", () => {
  const separator = definitions.get("core/separator")!;
  const paragraph = definitions.get("core/paragraph")!;

  it("空段落被替换，原子选中整块", () => {
    const next = run(insertBlock(codec, separator), stateOf(`{"v":1,"blocks":[]}`))!;
    expect(types(next)).toEqual(["core/separator"]);
    expect(next.selection).toBeInstanceOf(NodeSelection);
  });

  it("有字的块后面插入，光标进新块", () => {
    const next = run(insertBlock(codec, paragraph), stateOf(THREE, inHeading))!;
    expect(types(next)).toEqual([
      "core/paragraph",
      "core/heading",
      "core/paragraph",
      "core/paragraph",
    ]);
    expect(next.selection.$from.index(0)).toBe(2);
  });

  it("指定位置插入；多列里放不下段落", () => {
    const at = run(insertBlock(codec, separator, 3), stateOf(THREE, inHeading))!;
    expect(types(at)).toEqual([
      "core/paragraph",
      "core/separator",
      "core/heading",
      "core/paragraph",
    ]);
    const columns = stateOf(
      `{"v":1,"blocks":[{"id":"cs","type":"core/columns","children":[{"id":"c1","type":"core/column","children":[{"id":"p","type":"core/paragraph","attrs":{"text":"栏"}}]}]}]}`,
    );
    // 位置 1：多列里、第一栏前面
    expect(insertionPoint(columns, 1).parent.type.name).toBe(nodeName("core/columns"));
    expect(run(insertBlock(codec, paragraph, 1), columns)).toBeNull();
    expect(run(insertBlock(codec, definitions.get("core/column")!, 1), columns)).not.toBeNull();
  });

  it("多列新建时有两栏", () => {
    const next = run(
      insertBlock(codec, definitions.get("core/columns")!),
      stateOf(`{"v":1,"blocks":[]}`),
    )!;
    expect(docToTree(codec, next.doc).blocks[0]!.children).toHaveLength(2);
  });

  it("按变体插入：只合定义与 supports 里有的属性名，类型不对的忽略", () => {
    const group = definitions.get("core/group")!;
    const next = run(
      insertBlockWith(codec, group, {
        tagName: "section",
        // supports 的隐含属性，节点上有
        backgroundColor: "primary",
        // 定义里没有这个属性名
        bogus: "x",
        // 类型不对（enum 要字符串）
        align: 3,
        // 不许变体改 id
        id: "fake",
      }),
      stateOf(`{"v":1,"blocks":[]}`),
    )!;
    const node = next.doc.child(0);
    expect(node.attrs.tagName).toBe("section");
    expect(node.attrs.backgroundColor).toBe("primary");
    expect(node.attrs.align).toBeNull();
    expect(node.attrs.id).not.toBe("fake");
    expect("bogus" in node.attrs).toBe(false);
  });

  it("按变体插入：容器与表格也合属性，没变体时跟缺省一样", () => {
    const columns = definitions.get("core/columns")!;
    const wide = run(
      insertBlockWith(codec, columns, { align: "wide" }),
      stateOf(`{"v":1,"blocks":[]}`),
    )!;
    expect(wide.doc.child(0).attrs.align).toBe("wide");
    expect(wide.doc.child(0).childCount).toBe(2);
    const table = definitions.get("core/table")!;
    const head = run(
      insertBlockWith(codec, table, { hasHeader: true }),
      stateOf(`{"v":1,"blocks":[]}`),
    )!;
    expect(head.doc.child(0).attrs.hasHeader).toBe(true);
    expect(head.doc.child(0).childCount).toBe(2);
    const plain = run(insertBlockWith(codec, table, undefined), stateOf(`{"v":1,"blocks":[]}`))!;
    expect(plain.doc.child(0).attrs.hasHeader).toBe(false);
  });
});

describe("整块多选的扩展", () => {
  it("从节点选区向下扩一块", () => {
    const state = stateOf(THREE, (doc) => NodeSelection.create(doc, 0));
    const next = run(extendBlockSelection(1), state)!;
    expect(blockRange(next)?.count).toBe(2);
    const more = run(extendBlockSelection(1), next)!;
    expect(blockRange(more)?.count).toBe(3);
    expect(run(extendBlockSelection(1), more)).toBeNull();
  });
});

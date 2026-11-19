import { EditorState, TextSelection, type Command, type Transaction } from "prosemirror-state";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import {
  canFormat,
  clearFormats,
  linkAt,
  markActive,
  normalizeHref,
  removeLink,
  setLink,
} from "./marks";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));

/** 一个段落（内容是行内 HTML）。 */
function paragraph(text: string): EditorState {
  return stateOf("core/paragraph", text);
}

function stateOf(type: string, text: string): EditorState {
  const tree = { v: 1 as const, blocks: [{ id: "a", type, attrs: { text } }] };
  return EditorState.create({ doc: treeToDoc(codec, tree) });
}

/** 选一段（文档位置，段落内容从 1 开始）。 */
function select(state: EditorState, from: number, to = from): EditorState {
  return state.apply(state.tr.setSelection(TextSelection.create(state.doc, from, to)));
}

/** 跑一条命令，返回新状态（命令说不处理就是 null）。 */
function run(command: Command, state: EditorState): EditorState | null {
  let next: EditorState | null = null;
  const handled = command(state, (tr: Transaction) => {
    next = state.apply(tr);
  });
  return handled ? next : null;
}

/** 第一个区块的行内 HTML。 */
function html(state: EditorState): string {
  return String(docToTree(codec, state.doc).blocks[0]?.attrs?.text ?? "");
}

describe("markActive", () => {
  const strong = schema.marks.strong!;

  it("选区整段带标记时为真", () => {
    const state = select(paragraph("<strong>加粗</strong>普通"), 1, 3);
    expect(markActive(state, strong)).toBe(true);
  });

  it("选区没有这个标记时为假", () => {
    const state = select(paragraph("<strong>加粗</strong>普通"), 3, 5);
    expect(markActive(state, strong)).toBe(false);
  });

  it("空选区看光标处的标记", () => {
    const inside = select(paragraph("<strong>加粗</strong>普通"), 2);
    expect(markActive(inside, strong)).toBe(true);
    const outside = select(paragraph("<strong>加粗</strong>普通"), 5);
    expect(markActive(outside, strong)).toBe(false);
  });

  it("空选区优先看 storedMarks", () => {
    const state = select(paragraph("普通"), 2);
    const stored = state.apply(state.tr.setStoredMarks([strong.create()]));
    expect(markActive(stored, strong)).toBe(true);
  });
});

describe("清除格式", () => {
  it("去掉选区里的所有标记", () => {
    const state = select(
      paragraph('<strong>粗</strong><em>斜</em><a href="https://a.test">链</a>'),
      1,
      4,
    );
    const next = run(clearFormats, state);
    expect(next).not.toBeNull();
    expect(html(next!)).toBe("粗斜链");
  });

  it("空选区去掉 storedMarks", () => {
    const state = select(paragraph("普通"), 2);
    const stored = state.apply(state.tr.setStoredMarks([schema.marks.em!.create()]));
    const next = run(clearFormats, stored);
    expect(next).not.toBeNull();
    expect(next!.storedMarks).toEqual([]);
  });

  it("没有标记可去时不处理", () => {
    expect(run(clearFormats, select(paragraph("普通"), 1, 3))).toBeNull();
    expect(run(clearFormats, select(paragraph("普通"), 2))).toBeNull();
  });
});

describe("linkAt", () => {
  const doc = '前<a href="https://a.test" title="站">链接</a>后';

  it("光标在链接里给出地址与整段范围", () => {
    const state = select(paragraph(doc), 3);
    const link = linkAt(state);
    expect(link).not.toBeNull();
    expect(link!.href).toBe("https://a.test");
    expect(link!.title).toBe("站");
    expect(state.doc.textBetween(link!.from, link!.to)).toBe("链接");
  });

  it("光标在链接外面是 null", () => {
    expect(linkAt(select(paragraph(doc), 1))).toBeNull();
  });

  it("选区里有链接就算", () => {
    const state = select(paragraph(doc), 1, 6);
    expect(linkAt(state)?.href).toBe("https://a.test");
  });
});

describe("setLink / removeLink", () => {
  it("给选区加链接", () => {
    const next = run(setLink("https://a.test", false), select(paragraph("一二三"), 1, 3));
    expect(next).not.toBeNull();
    expect(html(next!)).toBe('<a href="https://a.test">一二</a>三');
  });

  it("换掉旧链接的地址（不留两层）", () => {
    const state = select(paragraph('<a href="https://old.test">链接</a>'), 1, 3);
    const next = run(setLink("https://new.test", false), state);
    expect(html(next!)).toBe('<a href="https://new.test">链接</a>');
  });

  it("空选区落在链接里时作用于整段链接", () => {
    const state = select(paragraph('前<a href="https://old.test">链接</a>'), 3);
    const next = run(setLink("https://new.test", true), state);
    expect(html(next!)).toBe(
      '前<a href="https://new.test" target="_blank" rel="noopener">链接</a>',
    );
    expect(linkAt(next!)?.newTab).toBe(true);
    const sameTab = run(setLink("https://new.test", false), next!);
    expect(html(sameTab!)).toBe('前<a href="https://new.test">链接</a>');
  });

  it("空选区又不在链接里时不处理", () => {
    expect(run(setLink("https://a.test", false), select(paragraph("一二三"), 2))).toBeNull();
  });

  it("去掉链接：选区与整段都行", () => {
    const selected = run(removeLink, select(paragraph('<a href="https://a.test">链接</a>'), 1, 3));
    expect(html(selected!)).toBe("链接");
    const cursor = run(removeLink, select(paragraph('前<a href="https://a.test">链接</a>'), 3));
    expect(html(cursor!)).toBe("前链接");
    expect(run(removeLink, select(paragraph("一二三"), 1, 3))).toBeNull();
  });
});

describe("canFormat", () => {
  it("段落里选了文字", () => {
    expect(canFormat(select(paragraph("一二三"), 1, 3))).toBe(true);
  });

  it("空选区不算", () => {
    expect(canFormat(select(paragraph("一二三"), 2))).toBe(false);
  });

  it("代码区块允许显式标记", () => {
    expect(canFormat(select(stateOf("core/code", "let a = 1"), 1, 4))).toBe(true);
  });

  it("跨区块的选区不算", () => {
    const tree = {
      v: 1 as const,
      blocks: [
        { id: "a", type: "core/paragraph", attrs: { text: "一二三" } },
        { id: "b", type: "core/paragraph", attrs: { text: "四五六" } },
      ],
    };
    const state = EditorState.create({ doc: treeToDoc(codec, tree) });
    expect(canFormat(select(state, 2, 7))).toBe(false);
  });
});

describe("normalizeHref", () => {
  it("去首尾空格", () => {
    expect(normalizeHref("  https://a.test  ")).toBe("https://a.test");
  });

  it("没写协议的补 https", () => {
    expect(normalizeHref("a.test/x")).toBe("https://a.test/x");
  });

  it("放过 mailto 与 tel", () => {
    expect(normalizeHref("mailto:a@a.test")).toBe("mailto:a@a.test");
    expect(normalizeHref("tel:+8610000")).toBe("tel:+8610000");
  });

  it("放过站内路径", () => {
    expect(normalizeHref("/posts/1")).toBe("/posts/1");
    expect(normalizeHref("#top")).toBe("#top");
    expect(normalizeHref("./a")).toBe("./a");
  });

  it("别的协议与空的给 null", () => {
    expect(normalizeHref("javascript:alert(1)")).toBeNull();
    expect(normalizeHref("data:text/html,x")).toBeNull();
    expect(normalizeHref("   ")).toBeNull();
    expect(normalizeHref("两 个 词")).toBeNull();
  });
});

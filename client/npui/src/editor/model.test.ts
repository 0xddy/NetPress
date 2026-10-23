// 数据层的测试：JSON ↔ 内部模型的往返、未知区块原样保留、toText。
import { describe, expect, it } from "vitest";

import { createBlock, docToText, parse, serialize, stripInline, toText } from "./model";

/** 六种能编辑的区块 + 两种不认识的，一份正文里全凑齐。 */
const sample = {
  v: 1,
  blocks: [
    { type: "core/paragraph", attrs: { text: '第一段 <strong>粗</strong> 与 <a href="/a">链接</a>' } },
    { id: "h-1", type: "core/heading", attrs: { level: 3, text: "小标题" } },
    { type: "core/list", attrs: { ordered: true, items: ["一", "二"] } },
    { type: "core/quote", attrs: { text: "引文", citation: "某人" } },
    {
      type: "core/image",
      attrs: { url: "/media/a.jpg", alt: "一张图", width: 1600, height: 900, caption: "图说", mediaId: 7 },
    },
    { type: "core/separator" },
    {
      id: "x-1",
      type: "acme/event-card",
      attrs: { eventId: 12, nested: { a: [1, 2], b: null } },
      children: [{ type: "core/paragraph", attrs: { text: "插件区块里面的段落" } }],
    },
    { type: "core/columns", children: [{ type: "core/column", children: [] }] },
  ],
};

describe("往返", () => {
  it("一份齐全的正文原样回来", () => {
    const out = serialize(parse(JSON.stringify(sample)));
    expect(JSON.parse(out)).toEqual(sample);
  });

  it("空输入给空正文", () => {
    for (const input of ["", "   ", null, undefined]) {
      expect(parse(input)).toEqual({ version: 1, blocks: [] });
    }
  });

  it("坏 JSON、结构不对都不抛", () => {
    expect(parse("{ 不是 JSON").blocks).toHaveLength(0);
    expect(parse("[]").blocks).toHaveLength(0);
    expect(parse('{"v":1}').blocks).toHaveLength(0);
    expect(parse('{"v":1,"blocks":"x"}').blocks).toHaveLength(0);
  });

  it("版本号原样带回去", () => {
    expect(JSON.parse(serialize(parse('{"v":2,"blocks":[]}')))).toEqual({ v: 2, blocks: [] });
  });

  it("认识的区块保留 id 和编辑器不管的属性", () => {
    const input = '{"v":1,"blocks":[{"id":"p-1","type":"core/paragraph","attrs":{"text":"文","align":"center"}}]}';
    const doc = parse(input);
    const block = doc.blocks[0];
    expect(block?.kind).toBe("paragraph");
    expect(JSON.parse(serialize(doc))).toEqual({
      v: 1,
      blocks: [{ id: "p-1", type: "core/paragraph", attrs: { text: "文", align: "center" } }],
    });
  });

  it("属性缺了或类型不对给缺省值", () => {
    const doc = parse('{"v":1,"blocks":[{"type":"core/heading"},{"type":"core/list","attrs":{"items":["一",3,null]}}]}');
    expect(doc.blocks[0]).toMatchObject({ kind: "heading", level: 2, text: "" });
    expect(doc.blocks[1]).toMatchObject({ kind: "list", ordered: false, items: ["一"] });
  });

  it("标题级别夹到 1–6", () => {
    const doc = parse('{"v":1,"blocks":[{"type":"core/heading","attrs":{"level":9}},{"type":"core/heading","attrs":{"level":0}}]}');
    expect(doc.blocks[0]).toMatchObject({ level: 6 });
    expect(doc.blocks[1]).toMatchObject({ level: 1 });
  });

  it("空的可选属性不写进 JSON", () => {
    const doc = { version: 1, blocks: [createBlock("quote"), createBlock("image"), createBlock("separator")] };
    expect(JSON.parse(serialize(doc))).toEqual({
      v: 1,
      blocks: [
        { type: "core/quote", attrs: { text: "" } },
        { type: "core/image", attrs: { url: "", alt: "" } },
        { type: "core/separator" },
      ],
    });
  });
});

describe("未知区块", () => {
  it("插件区块一字不改", () => {
    const doc = parse(JSON.stringify(sample));
    const unknown = doc.blocks[6];
    expect(unknown?.kind).toBe("unknown");
    expect(unknown).toMatchObject({ type: "acme/event-card", id: "x-1" });
    // 连 key 的顺序都一样
    expect(JSON.stringify(unknown?.kind === "unknown" ? unknown.raw : null)).toBe(JSON.stringify(sample.blocks[6]));
  });

  it("core/code、core/html、带子区块的容器都当未知", () => {
    const doc = parse(
      '{"v":1,"blocks":[{"type":"core/code","attrs":{"text":"x"}},{"type":"core/html","attrs":{"html":"<b>x</b>"}},{"type":"core/group","children":[{"type":"core/paragraph"}]}]}',
    );
    expect(doc.blocks.map((block) => block.kind)).toEqual(["unknown", "unknown", "unknown"]);
  });

  it("核心区块带了子区块也不动它", () => {
    const input = '{"v":1,"blocks":[{"type":"core/paragraph","attrs":{"text":"文"},"children":[{"type":"core/paragraph"}]}]}';
    expect(JSON.parse(serialize(parse(input)))).toEqual(JSON.parse(input));
  });

  it("删掉别的区块之后它还在原位", () => {
    const doc = parse(JSON.stringify(sample));
    doc.blocks.splice(0, 1);
    const out = JSON.parse(serialize(doc)) as { blocks: unknown[] };
    expect(out.blocks[5]).toEqual(sample.blocks[6]);
    expect(out.blocks[6]).toEqual(sample.blocks[7]);
  });

  it("连 type 都没有的东西也留着", () => {
    const input = '{"v":1,"blocks":[{"foo":1},"字符串",null]}';
    expect(JSON.parse(serialize(parse(input)))).toEqual(JSON.parse(input));
  });
});

describe("toText", () => {
  it("按规则压成纯文本", () => {
    expect(toText(JSON.stringify(sample))).toBe("第一段 粗 与 链接\n小标题\n- 一\n- 二\n引文\n一张图");
  });

  it("分隔线是一个空行，未知区块跳过", () => {
    const doc = parse(
      '{"v":1,"blocks":[{"type":"core/paragraph","attrs":{"text":"上"}},{"type":"core/separator"},{"type":"core/code","attrs":{"text":"x"}},{"type":"core/paragraph","attrs":{"text":"下"}}]}',
    );
    expect(docToText(doc)).toBe("上\n\n下");
  });

  it("没有 alt 的图片是一个空行；首尾的空行去掉", () => {
    expect(toText('{"v":1,"blocks":[{"type":"core/paragraph","attrs":{"text":"上"}},{"type":"core/image","attrs":{"url":"/a.jpg"}},{"type":"core/paragraph","attrs":{"text":"下"}}]}')).toBe("上\n\n下");
    expect(toText('{"v":1,"blocks":[{"type":"core/image","attrs":{"url":"/a.jpg"}},{"type":"core/paragraph","attrs":{"text":"文"}}]}')).toBe("文");
  });

  it("空正文给空串", () => {
    expect(toText("")).toBe("");
    expect(toText('{"v":1,"blocks":[{"type":"core/separator"}]}')).toBe("");
  });
});

describe("stripInline", () => {
  it("标签去掉、实体还原、br 当空格", () => {
    expect(stripInline("<strong>粗</strong>体")).toBe("粗体");
    expect(stripInline("一<br>二<BR/>三")).toBe("一 二 三");
    expect(stripInline("a &amp; b &lt;c&gt; &#65; &#x42; &quot;d&quot;")).toBe('a & b <c> A B "d"');
    expect(stripInline("  多   个\n空白  ")).toBe("多 个 空白");
    expect(stripInline("&unknown; 留着")).toBe("&unknown; 留着");
  });
});

describe("createBlock", () => {
  it("新区块是空的，列表先给一项", () => {
    expect(createBlock("paragraph")).toMatchObject({ kind: "paragraph", text: "", id: null });
    expect(createBlock("heading")).toMatchObject({ kind: "heading", level: 2 });
    expect(createBlock("list")).toMatchObject({ kind: "list", ordered: false, items: [""] });
    expect(createBlock("image")).toMatchObject({ kind: "image", url: "", mediaId: null });
  });
});

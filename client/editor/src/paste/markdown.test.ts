import type { Block } from "@netpress/editor-sdk";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import { looksLikeMarkdown, markdownToBlocks } from "./markdown";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));

/** 去掉 id（每次转换都是新 id），只看结构。 */
function shape(blocks: readonly Block[]): unknown[] {
  return blocks.map((block) => {
    const result: Record<string, unknown> = { type: block.type };
    if (block.attrs) result.attrs = block.attrs;
    if (block.children) result.children = shape(block.children);
    return result;
  });
}

function first(text: string): Block {
  return markdownToBlocks(text)[0]!;
}

/** 段落里的行内 HTML。 */
function inline(text: string): unknown {
  return first(text).attrs!.text;
}

const SAMPLE = [
  "# 标题",
  "",
  "正文第一行",
  "正文第二行",
  "",
  "- 一项",
  "- 二项",
  "  - 嵌套",
  "- 三项",
  "",
  "1. 甲",
  "2. 乙",
  "",
  "> 引用第一行",
  "> 引用第二行",
  "",
  "```ts",
  "const x = 1 < 2 && 3;",
  "",
  "```",
  "",
  "---",
  "",
  "![图](/u/a.png)",
].join("\n");

describe("看起来像 Markdown", () => {
  it("块级写法与行内写法都算", () => {
    expect(looksLikeMarkdown("# 标题")).toBe(true);
    expect(looksLikeMarkdown("- 一项")).toBe(true);
    expect(looksLikeMarkdown("* 一项")).toBe(true);
    expect(looksLikeMarkdown("1. 甲")).toBe(true);
    expect(looksLikeMarkdown("> 引用")).toBe(true);
    expect(looksLikeMarkdown("```js\nx\n```")).toBe(true);
    expect(looksLikeMarkdown("---")).toBe(true);
    expect(looksLikeMarkdown("有 **粗** 字")).toBe(true);
    expect(looksLikeMarkdown("看 [这里](https://x.test)")).toBe(true);
  });

  it("普通文字不算", () => {
    expect(looksLikeMarkdown("")).toBe(false);
    expect(looksLikeMarkdown("一句普通的话。")).toBe(false);
    expect(looksLikeMarkdown("第一行\n第二行")).toBe(false);
    expect(looksLikeMarkdown("3 - 2 = 1")).toBe(false);
    expect(looksLikeMarkdown("a_b_c 与 x*y")).toBe(false);
  });
});

describe("Markdown → 区块", () => {
  it("样例的整棵树", () => {
    expect(shape(markdownToBlocks(SAMPLE))).toEqual([
      { type: "core/heading", attrs: { text: "标题", level: 1 } },
      { type: "core/paragraph", attrs: { text: "正文第一行 正文第二行" } },
      {
        type: "core/list",
        children: [
          { type: "core/list-item", attrs: { text: "一项" } },
          {
            type: "core/list-item",
            attrs: { text: "二项" },
            children: [
              {
                type: "core/list",
                children: [{ type: "core/list-item", attrs: { text: "嵌套" } }],
              },
            ],
          },
          { type: "core/list-item", attrs: { text: "三项" } },
        ],
      },
      {
        type: "core/list",
        attrs: { ordered: true },
        children: [
          { type: "core/list-item", attrs: { text: "甲" } },
          { type: "core/list-item", attrs: { text: "乙" } },
        ],
      },
      { type: "core/quote", attrs: { text: "引用第一行 引用第二行" } },
      {
        type: "core/code",
        attrs: { text: "const x = 1 &lt; 2 &amp;&amp; 3;\n", language: "ts" },
      },
      { type: "core/separator" },
      { type: "core/image", attrs: { src: "/u/a.png", alt: "图" } },
    ]);
  });

  it("标题取 # 的个数当级别，结尾的 # 不算文字", () => {
    expect(shape(markdownToBlocks("###### 六级 ###"))).toEqual([
      { type: "core/heading", attrs: { text: "六级", level: 6 } },
    ]);
  });

  it("有序列表的起始号码进 start", () => {
    expect(shape(markdownToBlocks("3. 丙\n4. 丁"))).toEqual([
      {
        type: "core/list",
        attrs: { ordered: true, start: 3 },
        children: [
          { type: "core/list-item", attrs: { text: "丙" } },
          { type: "core/list-item", attrs: { text: "丁" } },
        ],
      },
    ]);
  });

  it("多层嵌套与松散列表", () => {
    const blocks = markdownToBlocks("- 一\n    - 一一\n        1. 一一甲\n\n- 二");
    expect(shape(blocks)).toEqual([
      {
        type: "core/list",
        children: [
          {
            type: "core/list-item",
            attrs: { text: "一" },
            children: [
              {
                type: "core/list",
                children: [
                  {
                    type: "core/list-item",
                    attrs: { text: "一一" },
                    children: [
                      {
                        type: "core/list",
                        attrs: { ordered: true },
                        children: [{ type: "core/list-item", attrs: { text: "一一甲" } }],
                      },
                    ],
                  },
                ],
              },
            ],
          },
          { type: "core/list-item", attrs: { text: "二" } },
        ],
      },
    ]);
  });

  it("同一层换了有序 / 无序就另起一个列表", () => {
    const blocks = markdownToBlocks("- 一\n1. 甲");
    expect(blocks).toHaveLength(2);
    expect(blocks[0]!.attrs).toBeUndefined();
    expect(blocks[1]!.attrs).toEqual({ ordered: true });
  });

  it("空行分段，列表 / 标题 / 分隔线不被前一段吞掉", () => {
    expect(shape(markdownToBlocks("一段\n\n二段\n# 标题"))).toEqual([
      { type: "core/paragraph", attrs: { text: "一段" } },
      { type: "core/paragraph", attrs: { text: "二段" } },
      { type: "core/heading", attrs: { text: "标题", level: 1 } },
    ]);
  });

  it("没有收尾围栏的代码块也收得住，语言为空就不写 language", () => {
    expect(shape(markdownToBlocks("```\nx = 1\ny = 2"))).toEqual([
      { type: "core/code", attrs: { text: "x = 1\ny = 2" } },
    ]);
  });

  it("行内：粗、斜、代码、删除线、链接", () => {
    expect(inline("**粗** __也粗__ *斜* _也斜_ `码` ~~删~~")).toBe(
      "<strong>粗</strong> <strong>也粗</strong> <em>斜</em> <em>也斜</em> <code>码</code> <s>删</s>",
    );
    expect(inline("***粗斜***")).toBe("<strong><em>粗斜</em></strong>");
    expect(inline("[看这里](https://x.test/a_b)")).toBe('<a href="https://x.test/a_b">看这里</a>');
    expect(inline("[邮件](mailto:a@x.test) [相对](/a/b#c)")).toBe(
      '<a href="mailto:a@x.test">邮件</a> <a href="/a/b#c">相对</a>',
    );
    expect(inline("[**粗链**](/a)")).toBe('<a href="/a"><strong>粗链</strong></a>');
  });

  it("行内：代码里的星号不当标记，危险协议的链接原样留着当文字", () => {
    expect(inline("`a * b * c` 与 `x_y_z`")).toBe("<code>a * b * c</code> 与 <code>x_y_z</code>");
    expect(inline("[坏](javascript:alert(1))")).toBe("[坏](javascript:alert(1))");
    expect(inline("snake_case_name 不是斜体")).toBe("snake_case_name 不是斜体");
  });

  it("行内：尖括号与和号先转义", () => {
    expect(inline("a < b && c > d")).toBe("a &lt; b &amp;&amp; c &gt; d");
    expect(inline("`<div>`")).toBe("<code>&lt;div&gt;</code>");
  });

  it("独占一行才算图片，否则是段落", () => {
    expect(first("![图](/a.png)").type).toBe("core/image");
    expect(first("看图 ![图](/a.png)").type).toBe("core/paragraph");
  });
});

describe("转出来的区块对 schema 有效", () => {
  it("样例往返 treeToDoc / docToTree 后结构不变", () => {
    const blocks = markdownToBlocks(SAMPLE);
    const back = docToTree(codec, treeToDoc(codec, { v: 1, blocks }));
    expect(JSON.stringify(back)).toBe(JSON.stringify({ v: 1, blocks }));
  });

  it("文档里的节点类型与文字对得上", () => {
    const doc = treeToDoc(codec, { v: 1, blocks: markdownToBlocks(SAMPLE) });
    expect(doc.child(0).type.name).toBe("core_heading");
    expect(doc.child(0).attrs.level).toBe(1);
    expect(doc.child(2).type.name).toBe("core_list");
    expect(doc.child(2).child(1).child(1).type.name).toBe("core_list");
    expect(doc.child(5).type.name).toBe("core_code");
    expect(doc.child(5).textContent).toBe("const x = 1 < 2 && 3;\n");
    expect(doc.child(7).type.name).toBe("core_image");
    expect(doc.child(7).attrs.src).toBe("/u/a.png");
  });

  it("行内标记进得了文档", () => {
    const blocks = markdownToBlocks("带 **粗** 与 [链](https://x.test) 与 `码`");
    const paragraph = treeToDoc(codec, { v: 1, blocks }).child(0);
    const marks = new Set<string>();
    paragraph.descendants((node) => {
      for (const mark of node.marks) marks.add(mark.type.name);
      return true;
    });
    expect([...marks].sort()).toEqual(["code", "link", "strong"]);
  });
});

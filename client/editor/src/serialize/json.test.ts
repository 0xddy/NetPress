import { DOMParser, DOMSerializer } from "prosemirror-model";
import type { BlockTree } from "@netpress/editor-sdk";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema, nodeName } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "./json";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));

const sample: BlockTree = {
  v: 1,
  blocks: [
    { id: "h1x", type: "core/heading", attrs: { text: "报名须知", level: 3 } },
    { id: "p7k", type: "core/paragraph", attrs: { text: "请提前 <strong>15 分钟</strong>到场。" } },
    {
      id: "c2m",
      type: "core/columns",
      children: [
        {
          id: "c2a",
          type: "core/column",
          children: [
            { id: "i9q", type: "core/image", attrs: { media: 42, src: "/u/a.jpg", alt: "会场" } },
          ],
        },
        {
          id: "c2b",
          type: "core/column",
          children: [{ id: "e3d", type: "acme/event-card", attrs: { event: 1024, showMap: true } }],
        },
      ],
    },
    {
      id: "l1",
      type: "core/list",
      attrs: { ordered: true },
      children: [
        { id: "l1a", type: "core/list-item", attrs: { text: "第一" } },
        {
          id: "l1b",
          type: "core/list-item",
          attrs: { text: "第二" },
          children: [
            {
              id: "l1c",
              type: "core/list",
              children: [{ id: "l1d", type: "core/list-item", attrs: { text: "嵌套" } }],
            },
          ],
        },
      ],
    },
    {
      id: "q1",
      type: "core/quote",
      attrs: { text: "山不在高", citation: "刘禹锡" },
      children: [{ id: "q1p", type: "core/paragraph", attrs: { text: "有仙则名" } }],
    },
    { id: "s1", type: "core/separator" },
  ],
};

describe("区块树 ↔ 文档", () => {
  it("往返后字节相同", () => {
    const doc = treeToDoc(codec, sample);
    const back = docToTree(codec, doc);
    expect(JSON.stringify(back)).toBe(JSON.stringify(sample));
    expect(JSON.stringify(docToTree(codec, treeToDoc(codec, back)))).toBe(JSON.stringify(sample));
  });

  it("已知区块保留暂未注册的扩展属性，重新识别后仍遵循缺省值与编辑值", () => {
    const tree: BlockTree = {
      v: 1,
      blocks: [
        {
          id: "extended",
          type: "core/paragraph",
          attrs: {
            text: "原文",
            align: "center",
            extension: { enabled: false, ids: [3, 7], absent: null },
            placeholder: "空态提示",
          },
        },
      ],
    };
    const doc = treeToDoc(codec, tree);
    const paragraph = doc.child(0);
    const changed = doc.type.create(
      doc.attrs,
      paragraph.type.create({ ...paragraph.attrs, align: "right" }, schema.text("改写")),
    );
    const saved = docToTree(codec, changed);
    expect(saved.blocks[0]!.attrs).toEqual({
      ...tree.blocks[0]!.attrs,
      text: "改写",
      align: "right",
    });
    expect(docToTree(codec, treeToDoc(codec, saved))).toEqual(saved);
    const definitions = CORE_BLOCKS.map((definition) =>
      definition.name === "core/paragraph"
        ? {
            ...definition,
            attributes: {
              ...definition.attributes,
              placeholder: { type: "string" as const, default: "空态提示" },
            },
          }
        : definition,
    );
    const upgraded = createCodec(buildSchema(definitions), indexDefinitions(definitions));
    const reloaded = docToTree(upgraded, treeToDoc(upgraded, saved));
    expect(reloaded.blocks[0]!.attrs?.placeholder).toBeUndefined();
    expect(reloaded.blocks[0]!.attrs?.extension).toEqual(tree.blocks[0]!.attrs?.extension);
  });

  it("接口形状的定义（parent 是空数组、attribute 是 null）也能生成 schema 并填出段落", () => {
    const apiShaped = CORE_BLOCKS.map((d) => ({
      ...d,
      parent: d.parent ?? [],
      content: {
        kind: d.content.kind,
        attribute: d.content.attribute ?? null,
        allowed: d.content.allowed ?? [],
      },
    }));
    const apiSchema = buildSchema(apiShaped);
    const apiCodec = createCodec(apiSchema, indexDefinitions(apiShaped));
    const doc = treeToDoc(apiCodec, null);
    expect(doc.child(0).type.name).toBe("core_paragraph");
    expect(apiSchema.nodes.core_column!.spec.group).toBeUndefined();
    expect(apiSchema.nodes.core_paragraph!.spec.group).toBe("block");
  });

  it("节点名：斜杠与连字符变下划线，命名空间里的点变双下划线", () => {
    expect(nodeName("core/list-item")).toBe("core_list_item");
    expect(nodeName("netpress.samples.events/event-card")).toBe(
      "netpress__samples__events_event_card",
    );
  });

  it("类型映射到节点，嵌套保留", () => {
    const doc = treeToDoc(codec, sample);
    expect(doc.child(0).type.name).toBe(nodeName("core/heading"));
    expect(doc.child(2).child(0).type.name).toBe("core_column");
    expect(doc.child(3).child(1).child(1).type.name).toBe("core_list");
    expect(doc.child(4).type.name).toBe("core_quote");
    expect(doc.child(4).childCount).toBe(2);
  });

  it("未知区块原样保留", () => {
    const doc = treeToDoc(codec, sample);
    const unknown = doc.child(2).child(1).child(0);
    expect(unknown.type.name).toBe("np_unknown");
    expect(unknown.attrs.type).toBe("acme/event-card");
    expect(docToTree(codec, doc).blocks[2]!.children![1]!.children![0]).toEqual({
      id: "e3d",
      type: "acme/event-card",
      attrs: { event: 1024, showMap: true },
    });
  });

  it("等于缺省值的属性省略，缺 id 的补 id", () => {
    const tree: BlockTree = {
      v: 1,
      blocks: [
        { id: "a", type: "core/heading", attrs: { level: 2, align: "left", text: "x" } },
        { id: "", type: "core/paragraph" },
      ],
    };
    const back = docToTree(codec, treeToDoc(codec, tree));
    expect(back.blocks[0]).toEqual({
      id: "a",
      type: "core/heading",
      attrs: { text: "x", align: "left" },
    });
    expect(back.blocks[1]!.id).toMatch(/^[0-9a-z]{8}$/);
    expect(back.blocks[1]!.attrs).toBeUndefined();
  });

  it("行内标记按固定顺序嵌套，链接在最外层", () => {
    const tree: BlockTree = {
      v: 1,
      blocks: [
        {
          id: "p",
          type: "core/paragraph",
          attrs: { text: '<em><a href="/x"><strong>粗斜链</strong></a></em> 与 <code>code</code>' },
        },
      ],
    };
    const back = docToTree(codec, treeToDoc(codec, tree));
    expect(back.blocks[0]!.attrs!.text).toBe(
      '<a href="/x"><strong><em>粗斜链</em></strong></a> 与 <code>code</code>',
    );
  });

  it("空树给一个空段落，空文档的树是空的", () => {
    const doc = treeToDoc(codec, { v: 1, blocks: [] });
    expect(doc.childCount).toBe(1);
    expect(doc.child(0).type.name).toBe("core_paragraph");
    const back = docToTree(codec, doc);
    expect(back.blocks).toHaveLength(1);
    expect(back.blocks[0]!.type).toBe("core/paragraph");
  });

  it("旧数据里 core/list 的 items 数组变成列表项子区块", () => {
    const tree: BlockTree = {
      v: 1,
      blocks: [
        {
          id: "l",
          type: "core/list",
          attrs: { ordered: true, items: ["一", "<strong>二</strong>"] },
        },
      ],
    };
    const back = docToTree(codec, treeToDoc(codec, tree));
    const list = back.blocks[0]!;
    expect(list.attrs).toEqual({ ordered: true });
    expect(list.children!.map((c) => c.type)).toEqual(["core/list-item", "core/list-item"]);
    expect(list.children![1]!.attrs!.text).toBe("<strong>二</strong>");
  });

  it("区块的 v 原样带着走", () => {
    const tree: BlockTree = {
      v: 1,
      blocks: [
        { id: "p", type: "core/paragraph", v: 2, attrs: { text: "x" } },
        { id: "q", type: "core/paragraph", attrs: { text: "y" } },
      ],
    };
    const back = docToTree(codec, treeToDoc(codec, tree));
    expect(back.blocks[0]!.v).toBe(2);
    expect("v" in back.blocks[1]!).toBe(false);
    expect(JSON.stringify(back)).toBe(JSON.stringify(tree));
  });

  it("属性绑定原样带着走（编辑器不改它）", () => {
    const tree: BlockTree = {
      v: 1,
      blocks: [
        {
          id: "p",
          type: "core/paragraph",
          attrs: { text: "地点待定" },
          bindings: { text: { source: "core/field", args: { key: "venue" } } },
        },
      ],
    };
    expect(JSON.stringify(docToTree(codec, treeToDoc(codec, tree)))).toBe(JSON.stringify(tree));
  });

  it("文本里的尖括号与和号按实体输出", () => {
    const tree: BlockTree = {
      v: 1,
      blocks: [{ id: "p", type: "core/paragraph", attrs: { text: "a &lt; b &amp;&amp; c" } }],
    };
    const back = docToTree(codec, treeToDoc(codec, tree));
    expect(back.blocks[0]!.attrs!.text).toBe("a &lt; b &amp;&amp; c");
    expect(treeToDoc(codec, tree).child(0).textContent).toBe("a < b && c");
  });
});

describe("纯文本区块源码", () => {
  it("源码、实体、标签与空白在保存和重开之间保持原样，空源码遵循缺省值", () => {
    const source = "\n# 标题\n\n&amp; <tag> **粗体**\n  缩进\t\n\n";
    const tree: BlockTree = {
      v: 1,
      blocks: [
        { id: "md", type: "core/markdown", attrs: { source } },
        { id: "code", type: "core/code", attrs: { text: source, language: "html" } },
      ],
    };
    const doc = treeToDoc(codec, tree);
    expect(doc.firstChild!.textContent).toBe(source);
    expect(doc.child(1).textContent).toBe(source);
    expect(doc.firstChild!.type.spec).toMatchObject({ content: "text*", marks: "", code: true });
    expect(doc.firstChild!.type.allowsMarkType(schema.marks.strong!)).toBe(false);
    expect(doc.firstChild!.canReplaceWith(0, 0, schema.nodes.hard_break!)).toBe(false);
    expect(docToTree(codec, doc)).toEqual(tree);
    expect(docToTree(codec, treeToDoc(codec, docToTree(codec, doc)))).toEqual(tree);
    const empty: BlockTree = { v: 1, blocks: [{ id: "empty", type: "core/markdown" }] };
    expect(docToTree(codec, treeToDoc(codec, empty))).toEqual(empty);
    const definition = CORE_BLOCKS.find((block) => block.name === "core/markdown")!;
    expect(definition.attributes.source).toMatchObject({
      type: "richtext",
      plain: true,
      default: "",
    });
    expect(CORE_BLOCKS[CORE_BLOCKS.indexOf(definition) - 1]!.name).toBe("core/code");
  });

  it("源码 pre 的 DOM 往返保留文本，普通 pre 仍属于代码区块", () => {
    const source = "\n&amp; <tag>\n\n  text\t\n";
    const doc = treeToDoc(codec, {
      v: 1,
      blocks: [{ id: "md", type: "core/markdown", attrs: { source } }],
    });
    const container = document.createElement("div");
    container.appendChild(DOMSerializer.fromSchema(schema).serializeFragment(doc.content));
    expect(container.querySelector("pre[data-np-markdown] > code")!.textContent).toBe(source);
    const parsed = DOMParser.fromSchema(schema).parse(container);
    expect(parsed.firstChild!.type.name).toBe("core_markdown");
    expect(parsed.firstChild!.textContent).toBe(source);
    container.innerHTML = "<pre><code>plain\n  code</code></pre>";
    expect(DOMParser.fromSchema(schema).parse(container).firstChild!.type.name).toBe("core_code");
  });
});

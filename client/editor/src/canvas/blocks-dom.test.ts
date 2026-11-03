/**
 * 画布 DOM 快照：核心区块各一份，锁住 toDOM 的类名与结构（与前台同一套 np-* 类名，主题样式表才认得）。
 * 改了 toDOM 要同步前台 / 主题样式再更新快照（`npx vitest run -u`）。
 */
import { DOMSerializer } from "prosemirror-model";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { createCodec, treeToDoc } from "../serialize/json";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));
const serializer = DOMSerializer.fromSchema(schema);

function html(block: object): string {
  const doc = treeToDoc(codec, { v: 1, blocks: [block as never] });
  const container = document.createElement("div");
  container.appendChild(serializer.serializeFragment(doc.content));
  return container.innerHTML;
}

const SAMPLES: Record<string, object> = {
  "core/footnotes": {
    id: "notes",
    type: "core/footnotes",
    attrs: {
      notes: [{ id: "11111111-1111-4111-8111-111111111111", content: "脚注<strong>正文</strong>" }],
    },
  },
  "core/paragraph": {
    id: "a",
    type: "core/paragraph",
    attrs: { text: "段 <em>落</em>", align: "center", dropCap: true },
  },
  "core/heading": {
    id: "a",
    type: "core/heading",
    attrs: { text: "标题", level: 3, anchor: "top" },
  },
  "core/list": {
    id: "a",
    type: "core/list",
    attrs: { ordered: true, start: 3 },
    children: [
      { id: "b", type: "core/list-item", attrs: { text: "一" } },
      {
        id: "c",
        type: "core/list-item",
        attrs: { text: "二" },
        children: [
          {
            id: "d",
            type: "core/list",
            children: [{ id: "e", type: "core/list-item", attrs: { text: "二一" } }],
          },
        ],
      },
    ],
  },
  "core/quote": {
    id: "a",
    type: "core/quote",
    attrs: { text: "引", citation: "出处", align: "wide" },
    children: [{ id: "b", type: "core/paragraph", attrs: { text: "第二段" } }],
  },
  "core/code": {
    id: "a",
    type: "core/code",
    attrs: { text: "let x = 1;\nx++;", language: "javascript" },
  },
  "core/markdown": {
    id: "a",
    type: "core/markdown",
    attrs: { source: "# 标题\n\n&amp; <tag>\n  源码" },
  },
  "core/image": {
    id: "a",
    type: "core/image",
    attrs: {
      media: 7,
      src: "/a.png",
      alt: "山",
      caption: "说明",
      width: 800,
      height: 600,
      align: "center",
      link: "https://x",
      className: "hero",
    },
  },
  "core/gallery": {
    id: "a",
    type: "core/gallery",
    attrs: { items: [1, 2, 3], columns: 3, caption: "三张" },
  },
  "core/video": {
    id: "a",
    type: "core/video",
    attrs: { media: 9, src: "/v.mp4", poster: "/p.jpg", controls: true },
  },
  "core/embed": {
    id: "a",
    type: "core/embed",
    attrs: { url: "https://www.bilibili.com/video/BV1xx411c7mD", provider: "bilibili" },
  },
  "core/separator": { id: "a", type: "core/separator", attrs: { style: "wide" } },
  "core/buttons": {
    id: "a",
    type: "core/buttons",
    children: [
      {
        id: "b",
        type: "core/button",
        attrs: { text: "去看看", url: "https://x", target: "_blank", style: "outline" },
      },
      { id: "c", type: "core/button", attrs: { text: "了解更多", url: "https://y" } },
    ],
  },
  "core/cover": {
    id: "a",
    type: "core/cover",
    attrs: { src: "/cover.png", alt: "封面", dimRatio: 50, contentPosition: "bottom right" },
    children: [{ id: "b", type: "core/paragraph", attrs: { text: "盖字" } }],
  },
  "core/columns": {
    id: "a",
    type: "core/columns",
    attrs: { verticalAlign: "bottom", align: "wide" },
    children: [
      {
        id: "b",
        type: "core/column",
        attrs: { width: "33.33%" },
        children: [{ id: "d", type: "core/paragraph", attrs: { text: "左" } }],
      },
      {
        id: "c",
        type: "core/column",
        attrs: { width: "66.67%" },
        children: [{ id: "e", type: "core/paragraph", attrs: { text: "右" } }],
      },
    ],
  },
  "core/group": {
    id: "a",
    type: "core/group",
    attrs: {
      tagName: "section",
      backgroundColor: "primary",
      textColor: "base",
      padding: "40",
      anchor: "hero",
      align: "full",
    },
    children: [{ id: "b", type: "core/paragraph", attrs: { text: "组" } }],
  },
  "core/table": {
    id: "a",
    type: "core/table",
    attrs: {
      rows: [{ cells: ["名", "值"] }, { cells: ["甲", "<strong>1</strong>"] }],
      hasHeader: true,
      caption: "表",
    },
  },
  "core/navigation": {
    id: "navigation",
    type: "core/navigation",
    children: [
      { id: "nav-link", type: "core/navigation-link", attrs: { label: "栏目", url: "/column" } },
    ],
  },
  "core/navigation-overlay-close": {
    id: "nav-close",
    type: "core/navigation-overlay-close",
    attrs: { displayMode: "both", text: "<strong>关闭</strong>" },
  },
  "core/navigation-link": {
    id: "nav-link",
    type: "core/navigation-link",
    attrs: { label: "链接", url: "/link" },
  },
  "core/navigation-submenu": {
    id: "nav-submenu",
    type: "core/navigation-submenu",
    attrs: { label: "子菜单" },
    children: [{ id: "nav-child", type: "core/navigation-link", attrs: { label: "子链接" } }],
  },
  "core/freeform": { id: "f", type: "core/freeform", attrs: { html: "<p>经典</p>" } },
  "core/html": { id: "a", type: "core/html", attrs: { html: "<b>raw</b>" } },
};

describe("核心区块的画布 DOM", () => {
  for (const [name, block] of Object.entries(SAMPLES)) {
    it(name, () => {
      expect(html(block)).toMatchSnapshot();
    });
  }

  it("核心区块都在镜像里", () => {
    const names = CORE_BLOCKS.map((d) => d.name).filter(
      (n) => n !== "core/list-item" && n !== "core/column" && n !== "core/button",
    );
    expect(names.sort()).toEqual(Object.keys(SAMPLES).sort());
  });
});

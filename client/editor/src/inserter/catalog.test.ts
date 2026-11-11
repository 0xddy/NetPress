import { describe, expect, it } from "vitest";
import { createCanvas } from "../canvas/create";
import { PATTERN_REF_DEFINITION } from "../patterns/testing";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import {
  buildCatalog,
  groupCatalog,
  loadRecent,
  mostUsedItems,
  pushRecent,
  recentItems,
  searchCatalog,
} from "./catalog";

const card: BlockDefinition = {
  name: "acme.events/event-card",
  title: "活动卡片",
  category: "events",
  icon: "calendar",
  attributes: {},
  content: { kind: "none" },
  keywords: ["活动", "日程"],
  pluginId: "acme.events",
};

/** 带变体的定义：变体各成一条。 */
const group: BlockDefinition = {
  name: "acme.layout/box",
  title: "盒子",
  category: "design",
  icon: "package",
  attributes: { tagName: { type: "enum", values: ["div", "section"], default: "div" } },
  content: { kind: "blocks" },
  pluginId: "acme.layout",
  variations: [
    {
      name: "card",
      title: "卡片",
      attributes: { tagName: "section" },
      icon: "layout",
      description: "带边框和留白的一块",
    },
    { name: "banner", title: "横幅", attributes: { tagName: "section" } },
  ],
};

const items = buildCatalog([...CORE_BLOCKS, card, group]);

function fakeStorage(): Storage {
  const map = new Map<string, string>();
  return {
    get length() {
      return map.size;
    },
    clear: () => map.clear(),
    getItem: (key) => map.get(key) ?? null,
    key: (index) => [...map.keys()][index] ?? null,
    removeItem: (key) => void map.delete(key),
    setItem: (key, value) => void map.set(key, value),
  };
}

describe("目录", () => {
  it("只能在特定父级里的不列；插件区块带标", () => {
    const names = items.map((i) => i.definition.name);
    expect(names).not.toContain("core/list-item");
    expect(names).not.toContain("core/column");
    expect(names).toContain("core/paragraph");
    expect(items.find((i) => i.definition.name === card.name)!.plugin).toBe(true);
    expect(items.find((i) => i.definition.name === "core/paragraph")!.plugin).toBe(false);
  });

  it("supports.inserter: false 的（同步样板的引用块）不进插入器目录，斜杠菜单也搜不到", () => {
    const definitions = [...CORE_BLOCKS, PATTERN_REF_DEFINITION];
    expect(buildCatalog(definitions).map((i) => i.definition.name)).not.toContain(
      "core/pattern-ref",
    );
    const canvas = createCanvas(document.createElement("div"), { definitions });
    expect(canvas.slash.search("同步样板")).toEqual([]);
    expect(canvas.slash.search("pattern")).toEqual([]);
    // 节点类型还在：样板页签与「创建样板」插得进去
    expect(canvas.schema.nodes.core_pattern_ref).toBeDefined();
    canvas.destroy();
  });

  it("按标题、关键词、名字搜", () => {
    expect(searchCatalog(items, "标题").map((i) => i.key)).toEqual([
      "core/comments-title",
      "core/heading", "core/heading#h1", "core/heading#h2", "core/heading#h3",
      "core/heading#h4", "core/heading#h5", "core/heading#h6",
      "core/site-title", "core/site-tagline",
      "core/query-title#archive-title", "core/query-title#search-title", "core/query-title#post-type-label",
      "core/post-title",
    ]);
    expect(searchCatalog(items, "日程").map((i) => i.definition.name)).toEqual([card.name]);
    expect(searchCatalog(items, "SEPAR").map((i) => i.definition.name)).toEqual(["core/separator"]);
    expect(searchCatalog(items, "轮播")).toEqual([]);
  });

  it("默认目录只列基础标题，搜索 Heading 展开六个级别，H4 单独命中", () => {
    const browse = searchCatalog(items, "  ");
    expect(browse.filter((item) => item.definition.name === "core/heading")).toMatchObject([
      { key: "core/heading", title: "标题", icon: "heading" },
    ]);
    expect(browse).toHaveLength(items.length - 6);
    const [base, ...levels] = searchCatalog(items, "Heading");
    expect(base?.key).toBe("core/heading");
    expect(levels).toMatchObject([1, 2, 3, 4, 5, 6].map((level) => ({
      key: `core/heading#h${level}`,
      icon: `heading-level-${level}`,
      variation: { attributes: { level } },
    })));
    expect(searchCatalog(items, "H4")).toEqual([levels[3]]);
  });

  it("分组按固定顺序，插件分类排后面", () => {
    const groups = groupCatalog(items);
    expect(groups.map((g) => g.key)).toEqual(["text", "media", "design", "widgets", "theme", "embed", "events"]);
    expect(groups.map((group) => group.label)).toEqual(["文字", "媒体", "设计", "小工具", "主题", "嵌入", "events"]);
  });

  it("变体各成一条，排在定义后面，图标与说明回落到定义", () => {
    const mine = items.filter((i) => i.definition.name === group.name);
    expect(mine.map((i) => i.key)).toEqual([
      "acme.layout/box",
      "acme.layout/box#card",
      "acme.layout/box#banner",
    ]);
    expect(mine.map((i) => i.title)).toEqual(["盒子", "卡片", "横幅"]);
    expect(mine[1]!.icon).toBe("layout");
    expect(mine[1]!.description).toBe("带边框和留白的一块");
    expect(mine[1]!.variation?.attributes).toEqual({ tagName: "section" });
    // 没给图标 / 说明的变体用定义的
    expect(mine[2]!.icon).toBe("package");
    expect(mine[2]!.description).toBeUndefined();
    expect(mine.every((i) => i.plugin)).toBe(true);
    expect(mine[0]!.variation).toBeUndefined();
    // 变体跟定义同分类
    const design = groupCatalog(items).find((g) => g.key === "design")!;
    expect(design.items.map((i) => i.key)).toContain("acme.layout/box#card");
  });

  it("搜索也命中变体的标题与说明", () => {
    expect(searchCatalog(items, "卡片").map((i) => i.key)).toEqual([
      card.name,
      "acme.layout/box#card",
    ]);
    expect(searchCatalog(items, "留白").map((i) => i.key)).toEqual(["acme.layout/box#card"]);
    // 搜定义的标题时变体跟着出来
    expect(searchCatalog(items, "盒子").map((i) => i.key)).toEqual([
      "acme.layout/box",
      "acme.layout/box#card",
      "acme.layout/box#banner",
    ]);
  });

  it("最近使用：最近的在前、去重、最多五个、坏数据当没有", () => {
    const storage = fakeStorage();
    expect(loadRecent(storage)).toEqual([]);
    for (const name of ["a", "b", "c", "d", "e", "f", "b"]) pushRecent(name, storage);
    expect(loadRecent(storage)).toEqual(["b", "f", "e", "d", "c"]);
    storage.setItem("npe.inserter.recent", "{bad");
    expect(loadRecent(storage)).toEqual([]);
    expect(
      recentItems(items, ["core/heading", "gone/block", "core/paragraph"]).map(
        (i) => i.definition.name,
      ),
    ).toEqual(["core/heading", "core/paragraph"]);
    // 按键找回：变体是独立的一项，没了的变体跳过
    expect(
      recentItems(items, ["acme.layout/box#card", "acme.layout/box#gone", "acme.layout/box"]).map(
        (i) => i.key,
      ),
    ).toEqual(["acme.layout/box#card", "acme.layout/box"]);
    for (const name of ["core/paragraph", "core/paragraph", "core/heading"]) pushRecent(name, storage, "site/user-a");
    expect(loadRecent(storage, "site/user-a")).toEqual(["core/heading", "core/paragraph"]);
    expect(mostUsedItems(items, storage, "site/user-a").map((item) => item.key)).toEqual(["core/paragraph", "core/heading"]);
    expect(mostUsedItems(items, storage, "site/user-b")).toEqual([]);
    expect(buildCatalog(CORE_BLOCKS, ["core/paragraph"]).some((item) => item.definition.name === "core/paragraph")).toBe(false);
    storage.setItem("npe.inserter.usage:site/user-a", "{bad");
    expect(mostUsedItems(items, storage, "site/user-a")).toEqual([]);
  });
});

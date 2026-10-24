import { EditorState, TextSelection } from "prosemirror-state";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions, type BlockDefinition } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { createCodec, treeToDoc } from "../serialize/json";
import { buildTree, currentRowIndex, filterRows, type TreeRow } from "./tree";

const EVENT_CARD: BlockDefinition = {
  name: "netpress.samples.events/event-card",
  title: "活动卡片",
  category: "widgets",
  icon: "calendar",
  attributes: { title: { type: "string", title: "标题", default: "" } },
  content: { kind: "none" },
  pluginId: "netpress.samples.events",
};

const definitions = [...CORE_BLOCKS, EVENT_CARD];
const schema = buildSchema(definitions);
const codec = createCodec(schema, indexDefinitions(definitions));

const none = new Set<string>();

function docOf(json: string) {
  return treeToDoc(codec, JSON.parse(json));
}

function rowsOf(json: string, collapsed: ReadonlySet<string> = none): readonly TreeRow[] {
  return buildTree(codec, docOf(json), collapsed);
}

const SAMPLE = `{ "v": 1, "blocks": [
  { "id": "h", "type": "core/heading", "attrs": { "text": "先把照片按路线分组", "level": 2 } },
  { "id": "p", "type": "core/paragraph", "attrs": { "text": "去年秋天从秦岭回来，相机里攒了四百多张照片" } },
  { "id": "l", "type": "core/list", "children": [
    { "id": "l1", "type": "core/list-item", "attrs": { "text": "每条路线建一个媒体文件夹" } },
    { "id": "l2", "type": "core/list-item", "attrs": { "text": "挑出能用的再写替代文本" } },
    { "id": "l3", "type": "core/list-item", "attrs": { "text": "封面图单独标出来" } } ] },
  { "id": "q", "type": "core/quote", "attrs": { "text": "整理照片不是为了收藏" } },
  { "id": "i", "type": "core/image", "attrs": { "src": "/media/2025/10/qinling-autumn.jpg?w=800" } },
  { "id": "c", "type": "core/columns", "children": [
    { "id": "c1", "type": "core/column", "children": [
      { "id": "cp", "type": "core/paragraph", "attrs": { "text": "这次活动的报名已经开放" } } ] },
    { "id": "c2", "type": "core/column", "children": [
      { "id": "ev", "type": "netpress.samples.events/event-card", "attrs": { "title": "秦岭秋季徒步" } } ] } ] },
  { "id": "g", "type": "core/group", "children": [
    { "id": "g1", "type": "core/paragraph", "attrs": { "text": "一" } },
    { "id": "g2", "type": "core/paragraph", "attrs": { "text": "二" } } ] },
  { "id": "x", "type": "acme/signup-form", "attrs": { "mode": "inline" } },
  { "id": "s", "type": "core/separator" } ] }`;

describe("建树", () => {
  const rows = rowsOf(SAMPLE);
  const byId = (id: string) => rows.find((row) => row.id === id)!;

  it("类型与摘要照设计板", () => {
    expect(byId("h").kind).toBe("标题 2");
    expect(byId("h").snippet).toBe("先把照片按路线分组");
    expect(byId("p").kind).toBe("段落");
    expect(byId("p").snippet).toBe("去年秋天从秦岭回来，相机里攒了四百多张照…");
    expect(byId("l")).toMatchObject({ kind: "列表", snippet: "3 项", icon: "list" });
    expect(byId("q")).toMatchObject({ kind: "引用", snippet: "整理照片不是为了收藏" });
    expect(byId("i")).toMatchObject({ kind: "图片", snippet: "qinling-autumn.jpg" });
    expect(byId("c")).toMatchObject({ kind: "多列", snippet: "2 栏" });
    expect(byId("c1").kind).toBe("栏");
    expect(byId("c1").snippet).toBe("");
    expect(byId("g")).toMatchObject({ kind: "分组", snippet: "2 个区块" });
    expect(byId("s")).toMatchObject({ kind: "分隔线", snippet: "" });
  });

  it("列表项只显示文字", () => {
    expect(byId("l1").kind).toBe("");
    expect(byId("l1").snippet).toBe("每条路线建一个媒体文件夹");
    expect(byId("l1").depth).toBe(1);
  });

  it("插件区块与未知区块", () => {
    expect(byId("ev")).toMatchObject({ kind: "活动卡片", snippet: "秦岭秋季徒步", plugin: true });
    expect(byId("x")).toMatchObject({
      kind: "signup-form",
      snippet: "插件没有启用",
      unknown: true,
      plugin: false,
    });
  });

  it("深度与容器标记", () => {
    expect(byId("c").depth).toBe(0);
    expect(byId("c2").depth).toBe(1);
    expect(byId("ev").depth).toBe(2);
    expect(byId("c").expandable).toBe(true);
    expect(byId("c").expanded).toBe(true);
    expect(byId("p").expandable).toBe(false);
    // 引用的第一段是它自己的文字，不单列一行
    expect(byId("q").expandable).toBe(false);
    expect(rows.filter((row) => row.pos === byId("q").pos + 1)).toHaveLength(0);
  });

  it("位置能在文档里找回节点", () => {
    const doc = docOf(SAMPLE);
    for (const row of buildTree(codec, doc, none)) expect(doc.nodeAt(row.pos)).toBe(row.node);
  });

  it("折叠的容器不列孩子", () => {
    const folded = rowsOf(SAMPLE, new Set(["c"]));
    expect(folded.some((row) => row.id === "c1")).toBe(false);
    expect(folded.some((row) => row.id === "ev")).toBe(false);
    expect(folded.find((row) => row.id === "c")!.expanded).toBe(false);
    expect(folded.length).toBe(rows.length - 4);
  });
});

describe("当前行", () => {
  const doc = docOf(SAMPLE);
  const state = EditorState.create({ doc });
  const rows = buildTree(codec, doc, none);

  function at(pos: number, collapsed: ReadonlySet<string> = none): number {
    const next = state.apply(state.tr.setSelection(TextSelection.create(doc, pos)));
    return currentRowIndex(buildTree(codec, doc, collapsed), next);
  }

  it("光标所在的区块那一行", () => {
    const paragraph = rows.findIndex((row) => row.id === "cp");
    expect(at(rows[paragraph]!.pos + 2)).toBe(paragraph);
  });

  it("列表里的光标算整个列表（与 blockTarget 一致）", () => {
    const item = rows.find((row) => row.id === "l2")!;
    expect(at(item.pos + 2)).toBe(rows.findIndex((row) => row.id === "l"));
  });

  it("折叠时落到最近的祖先行", () => {
    const folded = buildTree(codec, doc, new Set(["c"]));
    const inner = rows.find((row) => row.id === "cp")!;
    const outer = folded.findIndex((row) => row.id === "c");
    expect(at(inner.pos + 2, new Set(["c"]))).toBe(outer);
  });

  it("空表给 -1", () => {
    expect(currentRowIndex([], state)).toBe(-1);
  });
});

describe("筛选", () => {
  const rows = rowsOf(SAMPLE);

  it("按类型或文字，忽略大小写", () => {
    expect(filterRows(rows, "标题").map((row) => row.id)).toEqual(["h"]);
    expect(filterRows(rows, "QINLING").map((row) => row.id)).toEqual(["i"]);
    expect(filterRows(rows, "没有启用").map((row) => row.id)).toEqual(["x"]);
    expect(filterRows(rows, "   ")).toBe(rows);
    expect(filterRows(rows, "没有这种东西")).toHaveLength(0);
  });
});

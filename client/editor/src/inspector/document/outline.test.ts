import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../../schema/definitions";
import { buildSchema } from "../../schema/schema";
import { createCodec, treeToDoc } from "../../serialize/json";
import { buildOutline, documentStats, outlineProblems, type OutlineItem } from "./outline";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));

function docOf(json: string) {
  return treeToDoc(codec, JSON.parse(json));
}

/** 标题嵌在分组与栏里，顺序故意打乱级别。 */
const NESTED = `{ "v": 1, "blocks": [
  { "id": "h1", "type": "core/heading", "attrs": { "text": "按路线分组", "level": 2 } },
  { "id": "p1", "type": "core/paragraph", "attrs": { "text": "相机里攒了四百多张照片" } },
  { "id": "g", "type": "core/group", "children": [
    { "id": "h2", "type": "core/heading", "attrs": { "text": "先挑能用的", "level": 3 } },
    { "id": "p2", "type": "core/paragraph", "attrs": { "text": "糊的直接删" } } ] },
  { "id": "c", "type": "core/columns", "children": [
    { "id": "c1", "type": "core/column", "children": [
      { "id": "h3", "type": "core/heading", "attrs": { "text": "封面", "level": 3 } } ] },
    { "id": "c2", "type": "core/column", "children": [
      { "id": "h4", "type": "core/heading", "attrs": { "text": "", "level": 4 } } ] } ] }
] }`;

function levels(items: readonly OutlineItem[]): number[] {
  return items.map((item) => item.level);
}

describe("大纲", () => {
  it("列出所有标题，含嵌套在分组 / 栏里的", () => {
    const items = buildOutline(docOf(NESTED));
    expect(items.map((item) => item.id)).toEqual(["h1", "h2", "h3", "h4"]);
    expect(items.map((item) => item.text)).toEqual(["按路线分组", "先挑能用的", "封面", ""]);
    expect(levels(items)).toEqual([2, 3, 3, 4]);
    // 位置按文档顺序递增，且 pos 指到标题节点本身
    const doc = docOf(NESTED);
    for (const item of items) {
      expect(doc.nodeAt(item.pos)?.textContent).toBe(item.text);
    }
    expect(items.map((item) => item.pos)).toEqual(
      [...items.map((item) => item.pos)].sort((a, b) => a - b),
    );
  });

  it("没有标题时是空数组", () => {
    expect(
      buildOutline(
        docOf(`{ "v": 1, "blocks": [
      { "id": "p", "type": "core/paragraph", "attrs": { "text": "只有一段" } } ] }`),
      ),
    ).toEqual([]);
  });
});

describe("文档统计", () => {
  it("字数、区块数、字符数、阅读时间", () => {
    const stats = documentStats(docOf(NESTED), codec);
    // 字数按中文逐字数，字符数是 textContent 长度
    expect(stats.characters).toBe(
      "按路线分组相机里攒了四百多张照片先挑能用的糊的直接删封面".length,
    );
    expect(stats.words).toBe(stats.characters);
    // 顶层四块：标题、段落、分组、多列
    expect(stats.blocks).toBe(4);
    expect(stats.readingMinutes).toBe(1);
  });

  it("每分钟 400 字，向上取整", () => {
    const long = `{ "v": 1, "blocks": [
      { "id": "p", "type": "core/paragraph", "attrs": { "text": "${"字".repeat(401)}" } } ] }`;
    const stats = documentStats(docOf(long), codec);
    expect(stats.words).toBe(401);
    expect(stats.readingMinutes).toBe(2);
  });

  it("空文档不给阅读时间", () => {
    const stats = documentStats(treeToDoc(codec, null), codec);
    expect(stats).toEqual({ words: 0, blocks: 1, characters: 0, readingMinutes: 0 });
  });
});

describe("大纲提示", () => {
  const item = (level: number, pos: number): OutlineItem => ({ pos, level, text: "题", id: null });

  it("没有标题", () => {
    expect(outlineProblems([])).toEqual(["还没有标题，加标题方便跳读"]);
  });

  it("第一个标题不是 H2", () => {
    expect(outlineProblems([item(1, 0), item(2, 10)])).toEqual([
      "第一个标题宜用 H2，H1 是文章标题",
    ]);
  });

  it("级别跳跃", () => {
    expect(outlineProblems([item(2, 0), item(4, 10)])).toEqual(["级别跳了：H2 后面是 H4"]);
  });

  it("从 H2 顺着往下就没有提示", () => {
    expect(outlineProblems([item(2, 0), item(3, 10), item(3, 20), item(2, 30)])).toEqual([]);
  });
});

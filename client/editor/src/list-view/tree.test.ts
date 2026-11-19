import { history, redo, undo } from "prosemirror-history";
import { EditorState, NodeSelection, TextSelection, type Transaction } from "prosemirror-state";
import { describe, expect, it } from "vitest";
import { navigationPlugin } from "../canvas/navigation";
import { CORE_BLOCKS, indexDefinitions, type BlockDefinition } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { findById } from "../serialize/ids";
import { createCodec, treeToDoc } from "../serialize/json";
import { canDrop, dragSource, dropTarget, displacement, INDENT, moveTransaction, ROW_HEIGHT } from "./drag";
import { outlineEntries, outlineStats, readingTimeText } from "./outline";
import { ancestorKeys, buildTree, selectedRows, type TreeRow } from "./tree";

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
const ALL = new Set(["l", "c", "c1", "c2", "g"]);

function docOf(json: string) {
  return treeToDoc(codec, JSON.parse(json));
}

function rowsOf(json: string, expanded: ReadonlySet<string> = ALL): readonly TreeRow[] {
  return buildTree(codec, docOf(json), expanded);
}

const SAMPLE = `{ "v": 1, "blocks": [
  { "id": "h", "type": "core/heading", "attrs": { "text": "先把照片按路线分组", "level": 3 } },
  { "id": "p", "type": "core/paragraph", "attrs": { "text": "去年秋天从秦岭回来" } },
  { "id": "l", "type": "core/list", "children": [
    { "id": "l1", "type": "core/list-item", "attrs": { "text": "每条路线建一个媒体文件夹" } },
    { "id": "l2", "type": "core/list-item", "attrs": { "text": "挑出能用的再写替代文本" } } ] },
  { "id": "q", "type": "core/quote", "attrs": { "text": "整理照片不是为了收藏" } },
  { "id": "i", "type": "core/image", "attrs": { "src": "/media/2025/10/qinling.jpg", "anchor": "cover" } },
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
  it("父列表作用域沿用全局位置和相对层级，失根或类型不符时保持空树", () => {
    const doc =
      docOf(`{"v":1,"blocks":[{"id":"outside","type":"core/paragraph","attrs":{"text":"外部"}},
      {"id":"g","type":"core/group","children":[{"id":"l","type":"core/list","children":[
        {"id":"li","type":"core/list-item","attrs":{"text":"一"},"children":[{"id":"inner","type":"core/list","children":[{"id":"nested","type":"core/list-item","attrs":{"text":"内"}}]}]},
        {"id":"second","type":"core/list-item","attrs":{"text":"二"}}]}]}]}`);
    const all = buildTree(codec, doc, new Set(["g", "l", "li", "inner"]));
    const root = all.find((row) => row.id === "l")!;
    const rows = buildTree(codec, doc, new Set(["li", "inner"]), "l");
    expect(rows.map((row) => [row.id, row.depth, row.parent])).toEqual([
      ["li", 0, -1],
      ["inner", 1, 0],
      ["nested", 2, 1],
      ["second", 0, -1],
    ]);
    for (const row of rows) expect(doc.nodeAt(row.pos)).toBe(row.node);
    expect(rows[0]!.parentPos).toBe(root.pos);
    const state = EditorState.create({ doc });
    const selected = state.apply(
      state.tr.setSelection(TextSelection.create(doc, rows[2]!.pos + 2)),
    );
    expect(selectedRows(rows, selected, "l")?.rows).toEqual([2]);
    const source = dragSource(rows, 3, []);
    const target = dropTarget(doc, rows, source, { x: -100, y: ROW_HEIGHT * 3 - 1 }, null);
    expect(target?.parentPos).toBe(root.pos);
    expect(buildTree(codec, doc, none, "outside")).toEqual([]);
    expect(buildTree(codec, doc, none, "missing")).toEqual([]);
  });

  it("图库的局部和全局列表只列真实图片区块", () => {
    const doc = docOf(`{"v":1,"blocks":[{"id":"gallery","type":"core/gallery","attrs":{"caption":"总说明"},"children":[
      {"id":"one","type":"core/image","attrs":{"src":"/one.webp"}},
      {"id":"two","type":"core/image","attrs":{"src":"/two.webp"}}]}]}`);
    const rows = buildTree(codec, doc, none, "gallery");
    expect(rows.map(({ id, setSize }) => [id, setSize])).toEqual([["one", 2], ["two", 2]]);
    expect(buildTree(codec, doc, new Set(["gallery"])).map(({ id }) => id)).toEqual(["gallery", "one", "two"]);
  });

  const rows = rowsOf(SAMPLE);
  const byId = (id: string) => rows.find((row) => row.id === id)!;

  it("名字与图标照 WordPress：有文字的显示文字，其余显示区块名", () => {
    expect(byId("h")).toMatchObject({ label: "先把照片按路线分组", icon: "heading-level-3" });
    expect(byId("p")).toMatchObject({ label: "段落", icon: "paragraph" });
    expect(byId("l")).toMatchObject({ label: "列表", icon: "list" });
    expect(byId("l1")).toMatchObject({ label: "每条路线建一个媒体文件夹", icon: "list-item" });
    expect(byId("q")).toMatchObject({ label: "引用", icon: "quote" });
    expect(byId("i")).toMatchObject({ label: "图片", anchor: "cover" });
    expect(byId("i").image).toContain("qinling.jpg");
    expect(byId("ev")).toMatchObject({ label: "活动卡片", plugin: true });
    expect(byId("x")).toMatchObject({ label: "signup-form", unknown: true, icon: "block-default" });
  });

  it("层级、序号与容器标记", () => {
    expect(byId("c")).toMatchObject({ depth: 0, expandable: true, expanded: true });
    expect(byId("c1")).toMatchObject({ depth: 1, posInSet: 1, setSize: 2 });
    expect(byId("ev").depth).toBe(2);
    expect(byId("p").expandable).toBe(false);
    // 引用的第一段是它自己的文字，不单列一行
    expect(byId("q").expandable).toBe(false);
    expect(rows.filter((row) => row.pos === byId("q").pos + 1)).toHaveLength(0);
  });

  it("缺省收起：没展开的容器不列孩子", () => {
    const folded = rowsOf(SAMPLE, none);
    expect(folded.some((row) => row.id === "c1")).toBe(false);
    expect(folded.find((row) => row.id === "c")!.expanded).toBe(false);
    expect(folded).toHaveLength(9);
  });

  it("位置能在文档里找回节点", () => {
    const doc = docOf(SAMPLE);
    for (const row of buildTree(codec, doc, ALL)) expect(doc.nodeAt(row.pos)).toBe(row.node);
  });

  it("祖先的键：藏在收起的容器里的区块靠它自动展开", () => {
    const doc = docOf(SAMPLE);
    const inner = rows.find((row) => row.id === "ev")!;
    expect(ancestorKeys(doc, inner.pos)).toEqual(["c", "c2"]);
  });
});

describe("选中的行", () => {
  const doc = docOf(SAMPLE);
  const state = EditorState.create({ doc });
  const rows = buildTree(codec, doc, ALL);

  function at(pos: number) {
    const next = state.apply(state.tr.setSelection(TextSelection.create(doc, pos)));
    return selectedRows(rows, next);
  }

  it("光标所在的区块那一行", () => {
    const paragraph = rows.findIndex((row) => row.id === "cp");
    expect(at(rows[paragraph]!.pos + 2)!.rows).toEqual([paragraph]);
  });

  it("列表里的光标选中实际项，显式父选区才选中列表（与 blockTarget 一致）", () => {
    const item = rows.find((row) => row.id === "l2")!;
    expect(at(item.pos + 2)!.rows).toEqual([rows.findIndex((row) => row.id === "l2")]);
    const parent = rows.find((row) => row.id === "l")!;
    const selected = state.apply(state.tr.setSelection(NodeSelection.create(doc, parent.pos)));
    expect(selectedRows(rows, selected)!.rows).toEqual([rows.findIndex((row) => row.id === "l")]);
  });

  it("跨顶层的选区选中那一段顶层行", () => {
    const from = rows.find((row) => row.id === "h")!;
    const to = rows.find((row) => row.id === "p")!;
    const next = state.apply(
      state.tr.setSelection(
        TextSelection.between(doc.resolve(from.pos + 1), doc.resolve(to.pos + 2)),
      ),
    );
    const picked = selectedRows(rows, next)!;
    expect(picked.rows.map((index) => rows[index]!.id)).toEqual(["h", "p"]);
  });
});

describe("拖放", () => {
  const doc = docOf(SAMPLE);
  const state = EditorState.create({ doc });
  const rows = buildTree(codec, doc, ALL);
  const indexOf = (id: string) => rows.findIndex((row) => row.id === id);

  function drag(id: string) {
    return dragSource(rows, indexOf(id), []);
  }

  it("拖一个容器连同展开着的子孙一起", () => {
    const source = drag("c");
    expect([...source.rows].map((index) => rows[index]!.id)).toEqual(["c", "c1", "cp", "c2", "ev"]);
  });

  it("指针在一行的下半截：插到它后面", () => {
    const source = drag("s");
    const target = dropTarget(
      doc,
      rows,
      source,
      { y: ROW_HEIGHT * 0 + ROW_HEIGHT - 4, x: 40 },
      null,
    )!;
    expect(target.parentPos).toBe(null);
    expect(target.index).toBe(1);
    expect(target.depth).toBe(0);
  });

  it("往右越过缩进：放进收起的容器", () => {
    const folded = buildTree(codec, doc, none);
    const group = folded.findIndex((row) => row.id === "g");
    const source = dragSource(
      folded,
      folded.findIndex((row) => row.id === "s"),
      [],
    );
    const target = dropTarget(
      doc,
      folded,
      source,
      { y: group * ROW_HEIGHT + ROW_HEIGHT - 4, x: 80 },
      null,
    )!;
    expect(target.parentPos).toBe(folded[group]!.pos);
    expect(target.nestIn).toBe(group);
    expect(target.depth).toBe(1);
  });

  it("放不进去的地方不换目标（段落不能进列表）", () => {
    const source = drag("p");
    const item = indexOf("l1");
    const target = dropTarget(
      doc,
      rows,
      source,
      { y: item * ROW_HEIGHT + ROW_HEIGHT - 4, x: 80 },
      null,
    );
    expect(target?.parentPos).not.toBe(rows[indexOf("l")]!.pos);
  });

  it("让位：被拖的行不动，落点后面的行往下挪一行", () => {
    const source = drag("s");
    const target = dropTarget(doc, rows, source, { y: 4, x: 40 }, null)!;
    expect(target.index).toBe(0);
    // 被拖的那一行藏起来，前面的行整体让出一行
    expect(displacement(source, target, indexOf("s"))).toBe(0);
    expect(displacement(source, target, indexOf("h"))).toBe(1);
    expect(displacement(source, target, indexOf("p"))).toBe(1);
  });

  it("放下：区块搬到新位置", () => {
    const source = drag("s");
    const target = dropTarget(doc, rows, source, { y: ROW_HEIGHT - 4, x: 40 }, null)!;
    const tr = moveTransaction(state, source, target)!;
    const ids = [...Array(tr.doc.childCount).keys()].map((i) => tr.doc.child(i).attrs.id);
    expect(ids.slice(0, 3)).toEqual(["h", "s", "p"]);
  });

  it("拖动已编辑的行后，首次撤销只恢复原位置", () => {
    let editing = EditorState.create({ doc, plugins: [history()] });
    const paragraph = findById(editing.doc, "p")!;
    editing = editing.apply(editing.tr.insertText("刚输入", paragraph.pos + 1).setTime(1000));
    const expected = editing.doc;
    const currentRows = buildTree(codec, expected, ALL);
    const source = dragSource(currentRows, currentRows.findIndex((row) => row.id === "p"), []);
    const target = dropTarget(editing, currentRows, source, { y: 1, x: 40 }, null)!;
    const moved = moveTransaction(editing, source, target)!.setTime(1001);
    editing = editing.apply(moved);
    expect(editing.doc.firstChild?.attrs.id).toBe("p");
    expect(undo(editing, (transaction) => { editing = editing.apply(transaction); })).toBe(true);
    expect(editing.doc.eq(expected)).toBe(true);
  });

  it("共享菜单链接可向右拖入另一个链接，再移回当前菜单根", () => {
    const menus = docOf(`{"v":1,"blocks":[
      {"id":"main","type":"core/navigation","attrs":{"ref":7},"children":[
        {"id":"source","type":"core/navigation-link","attrs":{"label":"指南","url":"/guide","rel":"help"}},
        {"id":"target","type":"core/navigation-link","attrs":{"label":"<strong>帮助</strong>","url":"/help","opensInNewTab":true}},
        {"id":"tail","type":"core/navigation-link","attrs":{"label":"联系","url":"/contact"}}
      ]},
      {"id":"other","type":"core/navigation","attrs":{"ref":7},"children":[
        {"id":"other-source","type":"core/navigation-link","attrs":{"label":"指南","url":"/guide","rel":"help"}}
      ]}
    ]}`);
    let editing = EditorState.create({ doc: menus, plugins: [history(), navigationPlugin(codec)] });
    const dispatch = (transaction: Transaction) => { editing = editing.apply(transaction); };
    const other = findById(menus, "other")!;
    dispatch(editing.tr.setNodeAttribute(0, "npSharedNavigationEditable", true)
      .setNodeAttribute(other.pos, "npSharedNavigationEditable", true)
      .setNodeAttribute(findById(menus, "source")!.pos, "npMenuSourceId", "canonical-source")
      .setNodeAttribute(findById(menus, "other-source")!.pos, "npMenuSourceId", "canonical-source")
      .setNodeAttribute(findById(menus, "target")!.pos, "npMenuSourceId", "canonical-target")
      .setMeta("navigationMenuSync", true).setMeta("addToHistory", false));
    const original = editing.doc;
    const [sourceLink, targetLink] = [original.firstChild!.child(0), original.firstChild!.child(1)];
    const scoped = buildTree(codec, editing.doc, none, "main");
    const source = dragSource(scoped, 0, []);
    const nest = dropTarget(editing, scoped, source, { x: 3 * INDENT, y: ROW_HEIGHT - 4 }, null)!;
    expect(nest).toMatchObject({ parentPos: scoped[1]!.pos, depth: 1, nestIn: 1 });
    dispatch(moveTransaction(editing, source, nest)!);
    const nested = editing.doc;
    const submenu = nested.firstChild!.firstChild!;
    expect(nested.firstChild!.childCount).toBe(2);
    expect(submenu.type.name).toBe("core_navigation_submenu");
    expect(submenu.attrs).toEqual(targetLink.attrs);
    expect(submenu.firstChild!.content.eq(targetLink.content)).toBe(true);
    expect(submenu.childCount).toBe(2);
    expect(submenu.child(1).eq(sourceLink)).toBe(true);
    expect((editing.selection as NodeSelection).node.attrs.id).toBe("source");
    expect(undo(editing, dispatch)).toBe(true);
    expect(editing.doc.eq(original)).toBe(true);
    expect(redo(editing, dispatch)).toBe(true);
    expect(editing.doc.eq(nested)).toBe(true);

    const current = buildTree(codec, editing.doc, new Set(["target"]), "main");
    const child = dragSource(current, current.findIndex((row) => row.id === "source"), []);
    const otherPos = findById(editing.doc, "other")!.pos;
    expect(canDrop(editing, child, otherPos, 0)).toBe(false);
    const lift = dropTarget(editing, current, child, { x: INDENT, y: ROW_HEIGHT * 2 - 4 }, null)!;
    expect(lift).toMatchObject({ parentPos: 0, index: 2 });
    dispatch(moveTransaction(editing, child, lift)!);
    expect(editing.doc.firstChild!.firstChild!.eq(targetLink)).toBe(true);
    expect(editing.doc.firstChild!.lastChild!.eq(sourceLink)).toBe(true);
    expect(undo(editing, dispatch)).toBe(true);
    expect(editing.doc.eq(nested)).toBe(true);
  });
});

describe("大纲", () => {
  const doc = docOf(SAMPLE);

  it("字符数 / 字数 / 阅读时间", () => {
    const stats = outlineStats(doc);
    expect(stats.characters).toBe(doc.textContent.length);
    expect(stats.words).toBeGreaterThan(0);
    expect(readingTimeText(stats.minutes)).toBe("< 1 分钟");
    expect(readingTimeText(3)).toBe("3 分钟");
  });

  it("级别跳了就标出来", () => {
    const tree = `{ "v": 1, "blocks": [
      { "id": "a", "type": "core/heading", "attrs": { "text": "一级", "level": 1 } },
      { "id": "b", "type": "core/heading", "attrs": { "text": "跳到四级", "level": 4 } },
      { "id": "c", "type": "core/heading", "attrs": { "text": "", "level": 5 } },
      { "id": "d", "type": "core/heading", "attrs": { "text": "又一个一级", "level": 1 } } ] }`;
    const entries = outlineEntries(docOf(tree));
    expect(entries.map((entry) => entry.level)).toEqual([1, 4, 5, 1]);
    expect(entries[1]!.incorrectLevel).toBe(true);
    expect(entries[2]!.empty).toBe(true);
    expect(entries[0]!.multipleH1).toBe(true);
    expect(entries.map((entry) => entry.valid)).toEqual([false, false, false, false]);
  });
});

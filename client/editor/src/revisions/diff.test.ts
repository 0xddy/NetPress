import type { Block, BlockTree } from "@netpress/editor-sdk";
import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import {
  blockSummary,
  diffText,
  diffTrees,
  plainText,
  type BlockRow,
  type TextSegment,
} from "./diff";

const definitions = indexDefinitions(CORE_BLOCKS);

const tree = (...blocks: Block[]): BlockTree => ({ v: 1, blocks });

const para = (id: string, text: string): Block => ({
  id,
  type: "core/paragraph",
  attrs: { text },
});

const item = (id: string, text: string): Block => ({ id, type: "core/list-item", attrs: { text } });

/** 段压成一行好读：`同:…|删:…|增:…`。 */
function show(segments: readonly TextSegment[] | undefined): string {
  return (segments ?? [])
    .map((s) => `${s.kind === "same" ? "同" : s.kind === "del" ? "删" : "增"}:${s.text}`)
    .join("|");
}

/** 行压成一行好读：`种类 id 深度`。 */
function lines(rows: readonly BlockRow[]): readonly string[] {
  return rows.map((row) => `${row.kind} ${row.id} ${row.depth}`);
}

function row(rows: readonly BlockRow[], id: string): BlockRow {
  const found = rows.find((r) => r.id === id);
  if (!found) throw new Error(`没有 ${id} 这一行：${lines(rows).join("，")}`);
  return found;
}

describe("字级 diff", () => {
  it("中文按单字，只圈出改掉的那几个字", () => {
    expect(show(diffText("一千多", "一千二百多"))).toBe("同:一千|增:二百|同:多");
    expect(show(diffText("攒了一千多张照片", "攒了一千二百张照片"))).toBe(
      "同:攒了一千|删:多|增:二百|同:张照片",
    );
    expect(show(diffText("按日期塞进文件夹", "按路线塞进文件夹"))).toBe(
      "同:按|删:日期|增:路线|同:塞进文件夹",
    );
  });

  it("拉丁字母与数字按词，词里改一个字母就整词换", () => {
    expect(show(diffText("the quick brown fox", "the slow brown fox"))).toBe(
      "同:the |删:quick|增:slow|同: brown fox",
    );
    expect(show(diffText("hello", "hallo"))).toBe("删:hello|增:hallo");
    expect(show(diffText("第 15 分钟", "第 20 分钟"))).toBe("同:第 |删:15|增:20|同: 分钟");
  });

  it("空白与标点各算一个单位，same 段保留原样", () => {
    expect(show(diffText("甲, 乙", "甲,  乙"))).toBe("同:甲, |增: |同:乙");
    expect(show(diffText("一行\n两行", "一行\n三行"))).toBe("同:一行\n|删:两|增:三|同:行");
  });

  it("整段删、整段加、空对空、一字没动", () => {
    expect(diffText("", "")).toEqual([]);
    expect(show(diffText("报名链接稍后补上。", ""))).toBe("删:报名链接稍后补上。");
    expect(show(diffText("", "秦岭秋季徒步"))).toBe("增:秦岭秋季徒步");
    expect(diffText("没动", "没动")).toEqual([{ kind: "same", text: "没动" }]);
  });

  it("标签先去掉再比", () => {
    expect(show(diffText(plainText("<strong>一千多</strong>张"), plainText("一千二百多张")))).toBe(
      "同:一千|增:二百|同:多张",
    );
    expect(plainText("<p>一<br>二</p>")).toBe("一\n二");
  });

  it("整句重写：撞上的零星同字不算，整段删 + 整段增", () => {
    expect(show(diffText("秦岭秋色", "秋天的秦岭，山坡上是黄色和红色的树"))).toBe(
      "删:秦岭秋色|增:秋天的秦岭，山坡上是黄色和红色的树",
    );
    // 大半没动的照旧逐字标
    expect(show(diffText("按日期一股脑儿塞进文件夹", "按路线一股脑儿塞进文件夹"))).toBe(
      "同:按|删:日期|增:路线|同:一股脑儿塞进文件夹",
    );
  });

  it("两边都长、改得又多就退化成整段替换", () => {
    const before = "甲".repeat(2500);
    const after = "乙".repeat(2500);
    expect(diffText(before, after)).toEqual([
      { kind: "del", text: before },
      { kind: "ins", text: after },
    ]);
  });

  it("长文只改一个字仍逐字对齐（公共头尾先摘掉）", () => {
    const head = "甲".repeat(5000);
    expect(show(diffText(`${head}尾`, `${head}巴`))).toBe(`同:${head}|删:尾|增:巴`);
  });
});

describe("区块级对比", () => {
  const heading: Block = {
    id: "h1",
    type: "core/heading",
    attrs: { text: "在 NetPress 里整理旅行照片", level: 2 },
  };
  const first = para("p1", "去年秋天从秦岭回来，相机里攒了一千多张照片。");
  const base = tree(heading, first, { id: "s1", type: "core/separator" });

  it("一字没动：全是 same，计数都是 0", () => {
    const diff = diffTrees(base, base, definitions);
    expect(lines(diff.rows)).toEqual(["same h1 0", "same p1 0", "same s1 0"]);
    expect(diff).toMatchObject({ changed: 0, added: 0, removed: 0, moved: 0 });
    expect(diff.rows[0]).toMatchObject({
      type: "core/heading",
      title: "标题",
      indexBefore: 1,
      indexAfter: 1,
      summary: "在 NetPress 里整理旅行照片",
      attrs: [],
    });
    expect(diff.rows[0]?.text).toBeUndefined();
    expect(diff.rows[2]?.summary).toBe("分隔符");
  });

  it("段落改了文字：一行 changed，文字给字级 diff，属性不列", () => {
    const after = tree(heading, para("p1", "去年秋天从秦岭回来，相机里攒了一千二百多张照片。"), {
      id: "s1",
      type: "core/separator",
    });
    const diff = diffTrees(base, after, definitions);
    expect(diff).toMatchObject({ changed: 1, added: 0, removed: 0, moved: 0 });
    const changed = row(diff.rows, "p1");
    expect(changed.kind).toBe("changed");
    expect(show(changed.text)).toBe("同:去年秋天从秦岭回来，相机里攒了一千|增:二百|同:多张照片。");
    expect(changed.attrs).toEqual([]);
    expect(changed.summary).toBe("去年秋天从秦岭回来，相机里攒了一千二百多张照片。");
  });

  it("标题改了级别：属性行给 label 与前后值，没有文字 diff", () => {
    const after = tree(
      { ...heading, attrs: { text: "在 NetPress 里整理旅行照片", level: 3 } },
      first,
      { id: "s1", type: "core/separator" },
    );
    const diff = diffTrees(base, after, definitions);
    expect(diff.changed).toBe(1);
    const changed = row(diff.rows, "h1");
    expect(changed.kind).toBe("changed");
    expect(changed.text).toBeUndefined();
    expect(changed.attrs).toEqual([
      { name: "level", label: "级别", before: 2, after: 3, text: undefined },
    ]);
  });

  it("富文本标记改了也算 changed（标签去掉后文字没变就只有 same 段）", () => {
    const after = tree(
      heading,
      para("p1", "去年秋天从秦岭回来，相机里攒了<strong>一千多</strong>张照片。"),
      { id: "s1", type: "core/separator" },
    );
    const diff = diffTrees(base, after, definitions);
    expect(row(diff.rows, "p1").kind).toBe("changed");
    expect(show(row(diff.rows, "p1").text)).toBe("同:去年秋天从秦岭回来，相机里攒了一千多张照片。");
  });

  it("只有 v 变了也是 changed；v 缺省当 1", () => {
    const one = tree({ id: "p1", type: "core/paragraph", v: 1, attrs: { text: "甲" } });
    const two = tree({ id: "p1", type: "core/paragraph", v: 2, attrs: { text: "甲" } });
    const none = tree({ id: "p1", type: "core/paragraph", attrs: { text: "甲" } });
    expect(diffTrees(one, two, definitions).rows[0]?.kind).toBe("changed");
    expect(diffTrees(none, one, definitions).rows[0]?.kind).toBe("same");
  });

  it("新增与删除：删除行挨在它原来的前一个块后面", () => {
    const before = tree(para("a", "甲"), para("b", "乙"), para("c", "丙"));
    const after = tree(para("a", "甲"), para("x", "新的"), para("c", "丙"));
    const diff = diffTrees(before, after, definitions);
    expect(lines(diff.rows)).toEqual(["same a 0", "removed b 0", "added x 0", "same c 0"]);
    expect(diff).toMatchObject({ changed: 0, added: 1, removed: 1, moved: 0 });
    expect(row(diff.rows, "x")).toMatchObject({ indexBefore: null, indexAfter: 2, attrs: [] });
    expect(show(row(diff.rows, "x").text)).toBe("增:新的");
    expect(row(diff.rows, "b")).toMatchObject({ indexBefore: 2, indexAfter: null });
    expect(show(row(diff.rows, "b").text)).toBe("删:乙");
  });

  it("删掉的是第一个：删除行提到最前", () => {
    const before = tree(para("a", "甲"), para("b", "乙"));
    const after = tree(para("b", "乙"));
    expect(lines(diffTrees(before, after, definitions).rows)).toEqual(["removed a 0", "same b 0"]);
  });

  it("删一个块不让后面的算移动", () => {
    const before = tree(para("a", "甲"), para("b", "乙"), para("c", "丙"), para("d", "丁"));
    const after = tree(para("a", "甲"), para("c", "丙"), para("d", "丁"));
    const diff = diffTrees(before, after, definitions);
    expect(lines(diff.rows)).toEqual(["same a 0", "removed b 0", "same c 0", "same d 0"]);
    expect(diff.moved).toBe(0);
  });

  it("真挪了位置：moved 给从第几个到第几个", () => {
    const before = tree(para("a", "甲"), para("b", "乙"), para("c", "丙"), para("d", "丁"));
    const after = tree(para("d", "丁"), para("a", "甲"), para("b", "乙"), para("c", "丙"));
    const diff = diffTrees(before, after, definitions);
    expect(lines(diff.rows)).toEqual(["moved d 0", "same a 0", "same b 0", "same c 0"]);
    expect(diff).toMatchObject({ changed: 0, added: 0, removed: 0, moved: 1 });
    expect(row(diff.rows, "d")).toMatchObject({
      moved: { from: 4, to: 1 },
      indexBefore: 4,
      indexAfter: 1,
    });
  });

  it("E8 的图片：从第 9 个区块移到第 6 个", () => {
    const blocks = Array.from({ length: 11 }, (_, i) => para(`p${i + 1}`, `第 ${i + 1} 段`));
    const image: Block = { id: "img", type: "core/image", attrs: { src: "/u/qinling.jpg" } };
    const before = tree(...blocks.slice(0, 8), image, ...blocks.slice(8));
    const after = tree(...blocks.slice(0, 5), image, ...blocks.slice(5));
    const diff = diffTrees(before, after, definitions);
    expect(diff).toMatchObject({ changed: 0, added: 0, removed: 0, moved: 1 });
    expect(row(diff.rows, "img")).toMatchObject({ kind: "moved", moved: { from: 9, to: 6 } });
  });

  it("挪了位置又改了文字：算 changed，不标移动", () => {
    const before = tree(para("a", "甲"), para("b", "乙"));
    const after = tree(para("b", "乙改"), para("a", "甲"));
    const diff = diffTrees(before, after, definitions);
    expect(diff).toMatchObject({ changed: 1, moved: 0 });
    expect(row(diff.rows, "b").kind).toBe("changed");
    expect(row(diff.rows, "b").moved).toBeUndefined();
  });

  it("列表：子项的增删改都在子行上，父行还是 same", () => {
    const before = tree({
      id: "l1",
      type: "core/list",
      attrs: { ordered: true },
      children: [item("i1", "按路线分组"), item("i2", "写替代文本"), item("i3", "标出封面")],
    });
    const after = tree({
      id: "l1",
      type: "core/list",
      attrs: { ordered: true },
      children: [item("i1", "按路线分组"), item("i2", "及时写替代文本"), item("i4", "删掉废片")],
    });
    const diff = diffTrees(before, after, definitions);
    expect(lines(diff.rows)).toEqual([
      "same l1 0",
      "same i1 1",
      "changed i2 1",
      "removed i3 1",
      "added i4 1",
    ]);
    expect(diff).toMatchObject({ changed: 1, added: 1, removed: 1, moved: 0 });
    expect(show(row(diff.rows, "i2").text)).toBe("增:及时|同:写替代文本");
    // 子行没有顶层序号
    expect(row(diff.rows, "i2")).toMatchObject({ indexBefore: null, indexAfter: null });
    expect(row(diff.rows, "l1").attrs).toEqual([]);
  });

  it("列表改了属性：父行 changed，子行不受影响", () => {
    const children = [item("i1", "甲"), item("i2", "乙")];
    const before = tree({ id: "l1", type: "core/list", attrs: { ordered: true }, children });
    const after = tree({ id: "l1", type: "core/list", attrs: { ordered: false }, children });
    const diff = diffTrees(before, after, definitions);
    expect(lines(diff.rows)).toEqual(["changed l1 0", "same i1 1", "same i2 1"]);
    expect(row(diff.rows, "l1").attrs).toEqual([
      { name: "ordered", label: "有序", before: true, after: false, text: undefined },
    ]);
  });

  it("栏里的段落改了：祖先都是 same，深度一层层加", () => {
    const columns = (text: string): Block => ({
      id: "c1",
      type: "core/columns",
      children: [
        { id: "c1a", type: "core/column", children: [para("cp1", text)] },
        { id: "c1b", type: "core/column", children: [para("cp2", "右边")] },
      ],
    });
    const diff = diffTrees(tree(columns("左边")), tree(columns("左边改了")), definitions);
    expect(lines(diff.rows)).toEqual([
      "same c1 0",
      "same c1a 1",
      "changed cp1 2",
      "same c1b 1",
      "same cp2 2",
    ]);
    expect(diff.changed).toBe(1);
    expect(show(row(diff.rows, "cp1").text)).toBe("同:左边|增:改了");
  });

  it("整块新增 / 删除时，子区块跟着出行", () => {
    const group: Block = {
      id: "g1",
      type: "core/group",
      children: [para("g1p", "组里的一段")],
    };
    const diff = diffTrees(tree(), tree(group), definitions);
    expect(lines(diff.rows)).toEqual(["added g1 0", "added g1p 1"]);
    expect(diff.added).toBe(2);
    expect(row(diff.rows, "g1").text).toBeUndefined();
    expect(show(row(diff.rows, "g1p").text)).toBe("增:组里的一段");
  });

  it("没有 id 的旧数据按序号 + 类型对齐；一边有一边没有算删 + 增", () => {
    const old = tree(
      { id: "", type: "core/paragraph", attrs: { text: "旧一" } },
      { id: "", type: "core/paragraph", attrs: { text: "旧二" } },
    );
    const now = tree(
      { id: "", type: "core/paragraph", attrs: { text: "旧一" } },
      { id: "", type: "core/paragraph", attrs: { text: "新二" } },
    );
    const diff = diffTrees(old, now, definitions);
    expect(lines(diff.rows)).toEqual(["same @1 0", "changed @2 0"]);
    expect(show(row(diff.rows, "@2").text)).toBe("删:旧|增:新|同:二");

    const titled = tree({ id: "p9", type: "core/paragraph", attrs: { text: "旧一" } });
    const one = tree({ id: "", type: "core/paragraph", attrs: { text: "旧一" } });
    expect(lines(diffTrees(one, titled, definitions).rows)).toEqual(["removed @1 0", "added p9 0"]);
  });

  it("图片：alt 改了给属性行，摘要用 alt，没有 alt 用文件名", () => {
    const before = tree({
      id: "img",
      type: "core/image",
      attrs: { media: 42, src: "/u/2025/10/qinling.jpg?w=1200", alt: "秦岭秋色" },
    });
    const after = tree({
      id: "img",
      type: "core/image",
      attrs: {
        media: 42,
        src: "/u/2025/10/qinling.jpg?w=1200",
        alt: "秋天的秦岭，山坡上是黄色和红色的树",
      },
    });
    const diff = diffTrees(before, after, definitions);
    const changed = row(diff.rows, "img");
    expect(changed.kind).toBe("changed");
    expect(changed.text).toBeUndefined();
    expect(changed.attrs).toHaveLength(1);
    expect(changed.attrs[0]).toMatchObject({
      name: "alt",
      label: "替代文本",
      before: "秦岭秋色",
      after: "秋天的秦岭，山坡上是黄色和红色的树",
    });
    // 改得面目全非：不逐字标了，整段删 + 整段增
    expect(show(changed.attrs[0]?.text)).toBe("删:秦岭秋色|增:秋天的秦岭，山坡上是黄色和红色的树");
    expect(changed.summary).toBe("图片 · 秋天的秦岭，山坡上是黄色和红色的树");
    expect(blockSummary(before.blocks[0]!, definitions)).toBe("图片 · 秦岭秋色");
    expect(
      blockSummary({ id: "i2", type: "core/image", attrs: { src: "/u/a.jpg" } }, definitions),
    ).toBe("图片 · a.jpg");
  });

  it("图片的说明是属性不是内容：改了进属性行", () => {
    const before = tree({ id: "img", type: "core/image", attrs: { src: "/u/a.jpg" } });
    const after = tree({
      id: "img",
      type: "core/image",
      attrs: { src: "/u/a.jpg", caption: "太白山的早上" },
    });
    const changed = row(diffTrees(before, after, definitions).rows, "img");
    expect(changed.attrs).toHaveLength(1);
    expect(changed.attrs[0]).toMatchObject({ name: "caption", label: "说明", before: undefined });
    expect(blockSummary(after.blocks[0]!, definitions)).toBe("图片 · 太白山的早上");
  });

  it("supports 的隐含属性也比：对齐、锚点、自定义类", () => {
    const before = tree({ id: "h1", type: "core/heading", attrs: { text: "甲", anchor: "one" } });
    const after = tree({
      id: "h1",
      type: "core/heading",
      attrs: { text: "甲", anchor: "two", className: "lead" },
    });
    const changed = row(diffTrees(before, after, definitions).rows, "h1");
    expect(changed.attrs.map((a) => `${a.name} ${a.label}`)).toEqual([
      "anchor 锚点",
      "className 自定义类",
    ]);
  });

  it("插件 / 未知类型：标题与摘要退回类型名，属性名当 label", () => {
    const card = (map: boolean): Block => ({
      id: "e1",
      type: "acme/event-card",
      attrs: { event: 1024, showMap: map },
    });
    const added = diffTrees(tree(), tree(card(true)), definitions);
    expect(added.rows[0]).toMatchObject({
      kind: "added",
      title: "acme/event-card",
      summary: "acme/event-card",
      attrs: [],
    });
    expect(added.rows[0]?.text).toBeUndefined();
    const changed = row(diffTrees(tree(card(true)), tree(card(false)), definitions).rows, "e1");
    expect(changed.kind).toBe("changed");
    expect(changed.attrs).toEqual([
      { name: "showMap", label: "showMap", before: true, after: false, text: undefined },
    ]);
  });

  it("计数只数真变了的行（same 不算，嵌套的也算一行）", () => {
    const before = tree(
      para("a", "甲"),
      para("b", "乙"),
      {
        id: "l1",
        type: "core/list",
        children: [item("i1", "一"), item("i2", "二")],
      },
      para("z", "末"),
    );
    const after = tree(
      para("z", "末"),
      para("a", "甲改"),
      {
        id: "l1",
        type: "core/list",
        children: [item("i1", "一改"), item("i3", "三")],
      },
      para("n", "新"),
    );
    const diff = diffTrees(before, after, definitions);
    expect(lines(diff.rows)).toEqual([
      "moved z 0",
      "changed a 0",
      "removed b 0",
      "same l1 0",
      "changed i1 1",
      "removed i2 1",
      "added i3 1",
      "added n 0",
    ]);
    expect(diff).toMatchObject({ changed: 2, added: 2, removed: 2, moved: 1 });
  });
});

describe("区块摘要", () => {
  it("Markdown 源码的标签与实体在摘要、整块新增和字级修改中保留", () => {
    const markdown = (source: string): Block => ({
      id: "m",
      type: "core/markdown",
      attrs: { source },
    });
    const before = markdown("<old> &amp;");
    const after = markdown("<new> &amp;");
    expect(blockSummary(before, definitions)).toBe("<old> &amp;");
    expect(diffTrees(tree(), tree(before), definitions).rows[0]?.text).toEqual([
      { kind: "ins", text: "<old> &amp;" },
    ]);
    expect(diffTrees(tree(before), tree(after), definitions).rows[0]?.text).toEqual(
      diffText("<old> &amp;", "<new> &amp;"),
    );
  });
  it("有文字的区块用文字，截到 120 字", () => {
    expect(blockSummary(para("p", "<strong>报名</strong>须知"), definitions)).toBe("报名须知");
    const long = "字".repeat(130);
    const summary = blockSummary(para("p", long), definitions);
    expect(Array.from(summary)).toHaveLength(121);
    expect(summary.endsWith("…")).toBe(true);
    expect(blockSummary(para("p", " 两行\n 文字 "), definitions)).toBe("两行 文字");
  });

  it("没有文字的区块用「定义标题 · 关键属性」", () => {
    expect(
      blockSummary(
        {
          id: "t",
          type: "core/table",
          attrs: { rows: [{ cells: ["甲", "乙", "丙"] }, { cells: ["1", "2", "3"] }] },
        },
        definitions,
      ),
    ).toBe("表格 · 2 行 × 3 列");
    expect(
      blockSummary(
        { id: "e", type: "core/embed", attrs: { url: "https://example.com/v/1" } },
        definitions,
      ),
    ).toBe("嵌入 · https://example.com/v/1");
    expect(
      blockSummary({ id: "g", type: "core/gallery", attrs: { items: [1, 2, 3] } }, definitions),
    ).toBe("图库 · 3 张");
    expect(blockSummary({ id: "s", type: "core/separator" }, definitions)).toBe("分隔符");
    expect(blockSummary({ id: "l", type: "core/list" }, definitions)).toBe("列表");
    expect(
      blockSummary({ id: "p", type: "core/paragraph", attrs: { text: "" } }, definitions),
    ).toBe("段落");
  });
});

import type { BlockTree } from "@netpress/editor-sdk";
import { render } from "preact";
import { afterEach, describe, expect, it } from "vitest";
import { createCanvas, type Canvas } from "../canvas/create";
import type { PatternService } from "../patterns/service";
import { PATTERN_REF_DEFINITION, fakePatternService, patternInfo } from "../patterns/testing";
import { CORE_BLOCKS, indexDefinitions, type BlockDefinition } from "../schema/definitions";
import { docToTree } from "../serialize/json";
import { createStore } from "../ui/store";
import { Inserter } from "./Inserter";

/** 分组加一个「卡片」变体（本地镜像里没有变体）。 */
const group: BlockDefinition = {
  ...indexDefinitions(CORE_BLOCKS).get("core/group")!,
  variations: [
    {
      name: "card",
      title: "卡片",
      attributes: { tagName: "section", backgroundColor: "primary" },
      description: "带底色的一块",
    },
  ],
};
const DEFINITIONS: readonly BlockDefinition[] = [
  ...CORE_BLOCKS.map((d) => (d.name === "core/group" ? group : d)),
  PATTERN_REF_DEFINITION,
];

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let mounts: HTMLElement[] = [];

function setup(tree: BlockTree = { v: 1, blocks: [] }, at?: number, patterns?: PatternService) {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  mounts.push(host, ui);
  const canvas: Canvas = createCanvas(host, { definitions: DEFINITIONS, tree, patterns });
  const store = createStore(canvas, null);
  let closed = 0;
  const said: string[] = [];
  render(
    <Inserter
      store={store}
      at={at}
      anchor={{ top: 4, left: 0 }}
      container={host}
      onClose={() => closed++}
      announce={(t) => said.push(t)}
    />,
    ui,
  );
  return { canvas, ui, said, closed: () => closed };
}

afterEach(() => {
  for (const el of mounts) el.remove();
  mounts = [];
  localStorage.clear();
});

function tiles(ui: HTMLElement): HTMLButtonElement[] {
  return [...ui.querySelectorAll<HTMLButtonElement>(".npe-tile")];
}

describe("插入器", () => {
  it("搜索框自动聚焦，按分类分组", () => {
    const { ui } = setup();
    const search = ui.querySelector<HTMLInputElement>('[aria-label="搜索区块"]')!;
    expect(document.activeElement).toBe(search);
    const groups = [...ui.querySelectorAll(".npe-ins__gt")].map((g) => g.textContent);
    expect(groups).toEqual(["文本", "媒体", "设计", "嵌入"]);
    expect(ui.textContent).toContain("也可以在空段落里输入 /");
  });

  it("搜到就插、记最近使用、关掉面板；搜不到给找插件", async () => {
    const { ui, canvas, said, closed } = setup();
    const search = ui.querySelector<HTMLInputElement>('[aria-label="搜索区块"]')!;
    search.value = "分隔";
    search.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    expect(tiles(ui).map((t) => t.textContent)).toEqual(["分隔线"]);
    tiles(ui)[0]!.dispatchEvent(new MouseEvent("click", { bubbles: true }));
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((b) => b.type)).toEqual([
      "core/separator",
    ]);
    expect(said).toEqual(["已插入分隔线"]);
    expect(closed()).toBe(1);
    expect(JSON.parse(localStorage.getItem("npe.inserter.recent")!)).toEqual(["core/separator"]);

    const again = setup();
    expect([...again.ui.querySelectorAll(".npe-ins__gt")][0]!.textContent).toBe("最近使用");
    const input = again.ui.querySelector<HTMLInputElement>('[aria-label="搜索区块"]')!;
    input.value = "轮播";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    expect(again.ui.textContent).toContain("没有叫「轮播」的区块");
    expect(again.ui.querySelector('a[href="/admin/plugins/add"]')!.textContent).toBe("找插件");
  });

  it("变体单独一条，点了插出来带变体属性", async () => {
    const { ui, canvas, said } = setup();
    const search = ui.querySelector<HTMLInputElement>('[aria-label="搜索区块"]')!;
    search.value = "卡片";
    search.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    const found = tiles(ui);
    expect(found.map((t) => t.textContent)).toEqual(["卡片"]);
    expect(found[0]!.title).toBe("带底色的一块");
    found[0]!.dispatchEvent(new MouseEvent("click", { bubbles: true }));
    await flush();
    const blocks = docToTree(canvas.codec, canvas.view.state.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual(["core/group"]);
    expect(blocks[0]!.attrs).toMatchObject({ tagName: "section", backgroundColor: "primary" });
    expect(said).toEqual(["已插入卡片"]);
    expect(JSON.parse(localStorage.getItem("npe.inserter.recent")!)).toEqual(["core/group#card"]);
  });

  it("多列里只能放栏", () => {
    const { ui } = setup(
      {
        v: 1 as const,
        blocks: [
          {
            id: "cs",
            type: "core/columns",
            children: [
              { id: "c1", type: "core/column", children: [{ id: "p", type: "core/paragraph" }] },
            ],
          },
        ],
      },
      1,
    );
    expect(ui.querySelector(".npe-ins__gt")!.textContent).toBe("在多列里");
    const all = tiles(ui);
    expect(all[0]!.textContent).toBe("栏");
    expect(all[0]!.disabled).toBe(false);
    expect(all.slice(1).every((t) => t.disabled)).toBe(true);
    expect(ui.textContent).toContain("多列里只能放栏。");
  });

  it("样板页签：分类筛选与搜索；不同步的插区块副本，同步的插引用块", async () => {
    const patterns = fakePatternService({
      items: [
        patternInfo({
          name: "aurora/hero",
          title: "首屏",
          categories: ["featured"],
          keywords: ["hero"],
          content: {
            v: 1,
            blocks: [
              {
                id: "g",
                type: "core/group",
                children: [{ id: "h", type: "core/heading", attrs: { text: "欢迎" } }],
              },
              { id: "x", type: "acme/slider", attrs: { speed: 3 } },
            ],
          },
        }),
        patternInfo({
          name: "aurora/contact",
          title: "联系方式",
          categories: ["contact"],
          description: "电话与地址",
          content: { v: 1, blocks: [{ id: "p", type: "core/paragraph", attrs: { text: "电话" } }] },
        }),
        patternInfo({ name: "user/12", title: "页脚", source: "user", synced: true, id: 12 }),
      ],
      categories: [
        { name: "featured", label: "精选", termId: null },
        { name: "contact", label: "联系", termId: 5 },
        { name: "unused", label: "没用上的", termId: null },
      ],
    });
    const { ui, canvas, said, closed } = setup(undefined, undefined, patterns);
    // ARIA 页签：→ 换到「样板」，第一次打开才取列表
    const tabs = [...ui.querySelectorAll<HTMLElement>('[role="tab"]')];
    expect(tabs.map((t) => t.textContent)).toEqual(["区块", "样板"]);
    tabs[0]!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }));
    await flush();
    expect(tabs[1]!.getAttribute("aria-selected")).toBe("true");
    expect(document.activeElement).toBe(tabs[1]);
    expect(patterns.calls).toEqual(["list"]);

    const titles = () => [...ui.querySelectorAll(".npe-pattern__title")].map((t) => t.textContent);
    const select = ui.querySelector<HTMLSelectElement>('[aria-label="样板分类"]')!;
    expect([...select.options].map((o) => o.textContent)).toEqual(["全部", "精选", "联系"]);
    expect(titles()).toEqual(["首屏", "联系方式", "页脚"]);
    const items = [...ui.querySelectorAll<HTMLButtonElement>(".npe-pattern")];
    expect(items[2]!.textContent).toContain("我的样板");
    expect(items[2]!.textContent).toContain("同步");
    expect(items[0]!.textContent).not.toContain("我的样板");
    // jsdom 没有 IntersectionObserver：不发预览，列顶层区块名
    expect(items[0]!.querySelector(".npe-pattern__outline")!.textContent).toBe(
      "分组 · acme/slider",
    );

    select.value = "contact";
    select.dispatchEvent(new Event("change", { bubbles: true }));
    await flush();
    expect(titles()).toEqual(["联系方式"]);
    select.value = "";
    select.dispatchEvent(new Event("change", { bubbles: true }));
    const search = ui.querySelector<HTMLInputElement>('[aria-label="搜索样板"]')!;
    for (const [q, expected] of [
      ["hero", ["首屏"]],
      ["地址", ["联系方式"]],
      ["轮播", []],
    ] as const) {
      search.value = q;
      search.dispatchEvent(new Event("input", { bubbles: true }));
      await flush();
      expect(titles()).toEqual(expected);
    }
    expect(ui.textContent).toContain("没有叫「轮播」的样板");

    // 不同步的：插内容的副本（id 重发，不认识的类型照样保留）
    search.value = "";
    search.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    ui.querySelector<HTMLButtonElement>(".npe-pattern")!.click();
    await flush();
    const blocks = docToTree(canvas.codec, canvas.view.state.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual(["core/group", "acme/slider"]);
    expect(blocks[0]!.id).not.toBe("g");
    expect(blocks[0]!.children![0]!.attrs).toEqual({ text: "欢迎" });
    expect(blocks[1]!.attrs).toEqual({ speed: 3 });
    expect(said).toEqual(["已插入样板「首屏」"]);
    expect(closed()).toBe(1);

    // 同步的：一个引用块；列表已经取过，不再取
    const again = setup(undefined, undefined, patterns);
    again.ui.querySelectorAll<HTMLElement>('[role="tab"]')[1]!.click();
    await flush();
    const synced = [...again.ui.querySelectorAll<HTMLButtonElement>(".npe-pattern")].find((b) =>
      b.textContent?.includes("页脚"),
    )!;
    synced.click();
    await flush();
    expect(docToTree(again.canvas.codec, again.canvas.view.state.doc).blocks).toMatchObject([
      { type: "core/pattern-ref", attrs: { ref: 12 } },
    ]);
    expect(again.said).toEqual(["已插入同步样板「页脚」"]);
    expect(patterns.calls).toEqual(["list"]);
    // 画布里整块是一个区块，小标带样板名
    expect(again.canvas.view.dom.querySelector(".npe-plugin__tag")!.textContent).toBe(
      "同步样板 · 页脚",
    );
  });

  it("Esc 关掉；↓ 从搜索框进第一块", () => {
    const { ui, closed } = setup();
    const search = ui.querySelector<HTMLInputElement>('[aria-label="搜索区块"]')!;
    search.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
    expect(document.activeElement).toBe(tiles(ui)[0]);
    search.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    expect(closed()).toBe(1);
  });
});

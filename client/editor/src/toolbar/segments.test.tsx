import { render } from "preact";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { CellSelection } from "prosemirror-tables";
import { afterEach, describe, expect, it, vi } from "vitest";
import { createCanvas, type Canvas } from "../canvas/create";
import { fakeMediaService, mediaInfo } from "../media/testing";
import { CORE_BLOCKS } from "../schema/definitions";
import { createStore } from "../ui/store";
import { BlockToolbar } from "./BlockToolbar";
import { BlockTools } from "./BlockTools";

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let mounts: HTMLElement[] = [];

const DOC = {
  v: 1 as const,
  blocks: [
    { id: "img", type: "core/image", attrs: { src: "/a.png" } },
    {
      id: "l",
      type: "core/list",
      children: [
        { id: "i1", type: "core/list-item", attrs: { text: "一" } },
        { id: "i2", type: "core/list-item", attrs: { text: "二" } },
      ],
    },
    {
      id: "c",
      type: "core/columns",
      children: [
        { id: "c1", type: "core/column", children: [{ id: "p1", type: "core/paragraph" }] },
        { id: "c2", type: "core/column", children: [{ id: "p2", type: "core/paragraph" }] },
      ],
    },
    { id: "code", type: "core/code", attrs: { text: "x", language: "csharp" } },
    {
      id: "bs",
      type: "core/buttons",
      children: [{ id: "b1", type: "core/button", attrs: { text: "去", url: "https://x" } }],
    },
    { id: "g", type: "core/gallery", attrs: { items: [1], columns: 2 } },
    { id: "t", type: "core/table", attrs: { rows: [{ cells: ["a"] }] } },
  ],
};

/** 顶层各块的位置。 */
function posOf(canvas: Canvas, id: string): number {
  let found = -1;
  canvas.view.state.doc.forEach((node, offset) => {
    if (node.attrs.id === id) found = offset;
  });
  return found;
}

async function setupToolbar(Toolbar: typeof BlockTools, media = fakeMediaService()) {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  mounts.push(host, ui);
  const said: string[] = [];
  const canvas = createCanvas(host, { definitions: CORE_BLOCKS, tree: DOC, media });
  const store = createStore(canvas, null, media);
  canvas.view.setProps({
    dispatchTransaction(tr) {
      canvas.view.updateState(canvas.view.state.apply(tr));
      store.notify(tr);
    },
  });
  const select = async (id: string, inside = false) => {
    const pos = posOf(canvas, id);
    const sel = inside
      ? TextSelection.create(canvas.view.state.doc, pos + 2)
      : NodeSelection.create(canvas.view.state.doc, pos);
    canvas.view.dispatch(canvas.view.state.tr.setSelection(sel));
    await flush();
  };
  render(<Toolbar store={store} container={host} announce={(t) => said.push(t)} />, ui);
  await flush();
  return { canvas, store, ui, said, select };
}

afterEach(() => {
  for (const el of mounts) {
    render(null, el);
    el.remove();
  }
  mounts = [];
});

function labels(ui: ParentNode): string[] {
  return [...ui.querySelectorAll<HTMLElement>('[role="toolbar"] button')].map(
    (b) => b.getAttribute("aria-label") ?? b.textContent?.trim() ?? "",
  );
}

function clickText(root: ParentNode, text: string) {
  const button = [...root.querySelectorAll("button")].find((b) => b.textContent?.trim() === text);
  if (!button) throw new Error(`没有「${text}」`);
  button.dispatchEvent(new MouseEvent("click", { bubbles: true }));
}

describe.each([
  ["WP", BlockTools],
  ["spike", BlockToolbar],
] as const)("%s 工具栏按区块换的那一段", (mode, Toolbar) => {
  const setup = (media = fakeMediaService()) => setupToolbar(Toolbar, media);

  it("图片：更换、链接；链接浮层写进 link 属性", async () => {
    const { ui, canvas, select } = await setup();
    await select("img");
    expect(labels(ui)).toEqual(expect.arrayContaining(["更换", "链接"]));
    ui.querySelector<HTMLElement>('[aria-label="链接"]')!.click();
    await flush();
    const dialog = document.body.querySelector<HTMLElement>('[role="dialog"]')!;
    expect(dialog.getAttribute("aria-label")).toBe("图片链接");
    const input = dialog.querySelector("input")!;
    input.value = "https://example.com/go";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    const apply = dialog.querySelector<HTMLElement>('[aria-label="应用"]');
    if (apply) apply.click();
    else clickText(dialog, "应用");
    await flush();
    expect(canvas.view.state.doc.child(0).attrs.link).toBe("https://example.com/go");
    expect(ui.querySelector('[role="dialog"]')).toBeNull();
  });

  it("图片：「更换」走选择器并换图", async () => {
    const media = fakeMediaService({ picks: [[mediaInfo(42, { alt: "新" })]] });
    const { ui, canvas, select } = await setup(media);
    await select("img");
    clickText(ui, "更换");
    await flush();
    expect(canvas.view.state.doc.child(0).attrs.media).toBe(42);
    expect(canvas.view.state.doc.child(0).attrs.src).toBe("/media/42.png");
  });

  it("列表：有序 / 无序与缩进", async () => {
    const { ui, canvas, select, said } = await setup();
    await select("l", true);
    expect(labels(ui)).toEqual(
      expect.arrayContaining(["无序列表", "有序列表", "减少缩进", "缩进"]),
    );
    expect(ui.querySelector('[aria-label="无序列表"]')!.getAttribute("aria-pressed")).toBe("true");
    ui.querySelector<HTMLElement>('[aria-label="有序列表"]')!.click();
    await flush();
    expect(canvas.view.state.doc.child(1).attrs.ordered).toBe(true);
    expect(said).toContain("已变成有序列表");
  });

  it("多列：布局菜单显示当前预设并能换", async () => {
    const { ui, canvas, select } = await setup();
    await select("c");
    const button = [...ui.querySelectorAll("button")].find((b) =>
      b.textContent?.includes("两栏均分"),
    )!;
    expect(button).toBeDefined();
    button.click();
    await flush();
    expect(document.body.querySelector(".npe-c-menu")).not.toBeNull();
    expect(document.body.querySelector(".npe-menu")).toBeNull();
    clickText(document.body, "三栏均分");
    await flush();
    expect(canvas.view.state.doc.child(2).childCount).toBe(3);
  });

  it("代码：语言菜单显示当前语言", async () => {
    const { ui, canvas, select } = await setup();
    await select("code", true);
    expect(labels(ui)).toContain("语言：C#");
    const button = ui.querySelector<HTMLElement>('[aria-label="语言：C#"]')!;
    expect(button.textContent).toContain("C#");
    button.click();
    await flush();
    expect(
      document.body.querySelector('[role="menuitemradio"][aria-checked="true"]')!.textContent,
    ).toBe("C#");
    clickText(document.body.querySelector(".npe-c-menu")!, "TypeScript");
    await flush();
    expect(canvas.view.state.doc.child(3).attrs.language).toBe("typescript");
  });

  it("按钮：链接（已设置）与加一个按钮", async () => {
    const { ui, canvas, select } = await setup();
    await select("bs", true);
    expect(labels(ui)).toEqual(expect.arrayContaining(["链接（已设置）", "加一个按钮"]));
    ui.querySelector<HTMLElement>('[aria-label="加一个按钮"]')!.click();
    await flush();
    expect(canvas.view.state.doc.child(4).childCount).toBe(2);
  });

  it("图集：添加与列数；表格：表格菜单", async () => {
    const media = fakeMediaService({ picks: [[mediaInfo(2), mediaInfo(3)]] });
    const { ui, canvas, select } = await setup(media);
    await select("g");
    expect(labels(ui)).toContain("添加");
    expect(ui.querySelector<HTMLElement>('[aria-label="列数：2 列"]')!.textContent).toContain(
      "2 列",
    );
    clickText(ui, "添加");
    await flush();
    expect(canvas.view.state.doc.child(5).attrs.items).toEqual([1, 2, 3]);

    await select("t");
    expect(labels(ui)).toContain("表格");
    ui.querySelector<HTMLElement>('button[aria-label="表格"]')!.click();
    await flush();
    const menu = document.body.querySelector(".npe-c-menu")!;
    expect(menu.querySelectorAll(".npe-c-menu__group")).toHaveLength(4);
    expect(menu.querySelector('[role="menuitemcheckbox"]')!.getAttribute("aria-checked")).toBe(
      "false",
    );
    clickText(menu, "第一行是表头");
    await flush();
    expect(canvas.view.state.doc.child(6).attrs.hasHeader).toBe(true);
    ui.querySelector<HTMLElement>('button[aria-label="表格"]')!.click();
    await flush();
    clickText(document.body.querySelector(".npe-c-menu")!, "在下方插入行");
    await flush();
    expect(canvas.view.state.doc.child(6).childCount).toBe(2);
  });

  it("表格列对齐：无格选中时禁用，在格内可以选取方向并再次清除", async () => {
    const { ui, canvas, select } = await setup();
    await select("t");
    const alignmentButton = () =>
      ui.querySelector<HTMLButtonElement>('[aria-label="更改列对齐方式"]')!;
    expect(alignmentButton().disabled).toBe(true);
    const pos = posOf(canvas, "t");
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, pos + 3)),
    );
    await flush();
    expect(alignmentButton().disabled).toBe(false);
    alignmentButton().click();
    await flush();
    clickText(document.body.querySelector('[role="menu"]')!, "列右对齐");
    await flush();
    expect(canvas.view.state.doc.child(6).child(0).child(0).attrs.align).toBe("right");
    alignmentButton().click();
    await flush();
    const option = [...document.body.querySelectorAll('[role="menuitemradio"]')].find(
      (item) => item.textContent?.trim() === "列右对齐",
    )!;
    expect(option.getAttribute("aria-checked")).toBe("true");
    clickText(document.body.querySelector('[role="menu"]')!, "列右对齐");
    await flush();
    expect(canvas.view.state.doc.child(6).child(0).child(0).attrs.align).toBeNull();
  });

  it("表格矩形选区：菜单合并后保留文字，只能拆分合并格且不修改另一张表", async () => {
    const { ui, canvas, store, select } = await setup();
    canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "t",
          type: "core/table",
          attrs: { rows: [{ cells: ["甲", "乙"] }, { cells: ["丙", "丁"] }] },
        },
        { id: "other", type: "core/table", attrs: { rows: [{ cells: ["旁表"] }] } },
      ],
    });
    store.notify();
    await select("t");
    const openMenu = async () => {
      ui.querySelector<HTMLElement>('button[aria-label="表格"]')!.click();
      await flush();
      return document.body.querySelector('[role="menu"]')!;
    };
    const action = (menu: Element, name: string) =>
      [...menu.querySelectorAll<HTMLButtonElement>("button")].find(
        (button) => button.textContent?.trim() === name,
      )!;
    let menu = await openMenu();
    expect(action(menu, "合并单元格").disabled).toBe(true);
    expect(action(menu, "拆分单元格").disabled).toBe(true);
    menu.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await flush();
    const cells: number[] = [];
    canvas.view.state.doc.child(0).descendants((node, pos) => {
      if (node.type.spec.tableRole === "cell") cells.push(pos + 1);
    });
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, cells[0]! + 2)),
    );
    const boundary = vi.spyOn(canvas.view, "endOfTextblock").mockReturnValue(true);
    canvas.view.dom.dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowRight", shiftKey: true, bubbles: true }),
    );
    canvas.view.dom.dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowDown", shiftKey: true, bubbles: true }),
    );
    boundary.mockRestore();
    expect(canvas.view.state.selection).toBeInstanceOf(CellSelection);
    await flush();
    expect(canvas.view.dom.querySelectorAll("td.selectedCell")).toHaveLength(4);
    menu = await openMenu();
    expect(action(menu, "合并单元格").disabled).toBe(false);
    action(menu, "合并单元格").click();
    await flush();
    const merged = canvas.view.state.doc.child(0).child(0).child(0);
    expect(merged.attrs.colspan).toBe(2);
    expect(merged.attrs.rowspan).toBe(2);
    for (const text of ["甲", "乙", "丙", "丁"]) expect(merged.textContent).toContain(text);
    menu = await openMenu();
    expect(action(menu, "合并单元格").disabled).toBe(true);
    expect(action(menu, "拆分单元格").disabled).toBe(false);
    action(menu, "拆分单元格").click();
    await flush();
    expect(canvas.view.state.doc.child(0).child(0).childCount).toBe(2);
    expect(canvas.view.state.doc.child(0).child(1).childCount).toBe(2);
    expect(canvas.view.state.doc.child(1).textContent).toBe("旁表");
    expect(canvas.view.state.doc.child(1).child(0).childCount).toBe(1);
  });

  it("图片的版式宽度沿用 align，专属按钮使用统一零件", async () => {
    const { ui, canvas, select } = await setup();
    await select("img");
    expect(ui.querySelector('[aria-label="对齐文本"]')).toBeNull();
    const label = mode === "WP" ? "更改对齐方式" : "宽度：正文宽";
    ui.querySelector<HTMLElement>(`[aria-label="${label}"]`)!.click();
    await flush();
    clickText(document.body.querySelector('[role="menu"]')!, mode === "WP" ? "宽幅" : "宽");
    await flush();
    expect(canvas.view.state.doc.child(0).attrs.align).toBe("wide");
    expect(ui.querySelector('[aria-label="链接"]')!.classList.contains("npe-wbt__btn")).toBe(true);
    if (mode === "WP") {
      expect(ui.querySelector(".np-btn, .np-icon-btn, .npe-menu-host")).toBeNull();
      const items = [...ui.querySelectorAll<HTMLElement>("[data-npe-tb-item]")];
      expect(items.filter((item) => item.tabIndex === 0)).toHaveLength(1);
    }
  });

  it("写着当前值的按钮，名字里含看得见的那几个字", async () => {
    const { ui, select } = await setup();
    for (const [id, name] of [
      ["c", "布局"],
      ["g", "列数"],
      ["code", "语言"],
    ] as const) {
      await select(id);
      const button = [...ui.querySelectorAll<HTMLElement>('[role="toolbar"] button')].find((b) =>
        (b.getAttribute("aria-label") ?? "").startsWith(name),
      );
      expect(button, name).toBeDefined();
      const text = button!.textContent!.trim();
      expect(text).not.toBe("");
      // axe 的 label-content-name-mismatch：无障碍名必须含按钮上的可见文字
      expect(button!.getAttribute("aria-label")).toContain(text);
    }
  });
});

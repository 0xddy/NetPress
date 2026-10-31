import { render } from "preact";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it } from "vitest";
import { createCanvas, type Canvas } from "../canvas/create";
import type { PatternService } from "../patterns/service";
import { PATTERN_REF_DEFINITION, fakePatternService } from "../patterns/testing";
import { CORE_BLOCKS } from "../schema/definitions";
import { docToTree } from "../serialize/json";
import { createStore } from "../ui/store";
import { BlockToolbar } from "./BlockToolbar";

const THREE = {
  v: 1 as const,
  blocks: [
    { id: "a", type: "core/paragraph", attrs: { text: "一" } },
    { id: "b", type: "core/heading", attrs: { text: "二", level: 2 } },
    { id: "c", type: "core/paragraph", attrs: { text: "三" } },
  ],
};

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let mounts: HTMLElement[] = [];

async function setup(select: (canvas: Canvas) => void, patterns?: PatternService) {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  mounts.push(host, ui);
  const said: string[] = [];
  const canvas = createCanvas(host, {
    definitions: [...CORE_BLOCKS, PATTERN_REF_DEFINITION],
    tree: THREE,
    patterns,
  });
  const store = createStore(canvas, null);
  canvas.view.setProps({
    dispatchTransaction(tr) {
      canvas.view.updateState(canvas.view.state.apply(tr));
      store.notify(tr);
    },
  });
  select(canvas);
  store.notify();
  render(<BlockToolbar store={store} container={host} announce={(t) => said.push(t)} />, ui);
  await flush();
  return { canvas, store, ui, said };
}

afterEach(() => {
  for (const el of mounts) el.remove();
  mounts = [];
});

function click(root: ParentNode, label: string): void {
  const button = root.querySelector<HTMLElement>(`[aria-label="${label}"]`);
  if (!button) throw new Error(`没有「${label}」`);
  button.dispatchEvent(new MouseEvent("click", { bubbles: true }));
}

describe("区块工具栏", () => {
  it("锚在当前块上：类型、上移下移、选项", async () => {
    const { ui, canvas, said } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 4))),
    );
    const toolbar = ui.querySelector('[role="toolbar"]')!;
    expect(toolbar.getAttribute("aria-label")).toBe("标题");
    expect(ui.querySelector('[aria-label="标题，变换为"]')).not.toBeNull();
    click(ui, "下移");
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((b) => b.id)).toEqual([
      "a",
      "c",
      "b",
    ]);
    expect(said).toContain("已下移");
    // 现在是最后一块：下移禁用
    expect(ui.querySelector<HTMLButtonElement>('[aria-label="下移"]')!.disabled).toBe(true);
  });

  it("变换菜单：标题变段落", async () => {
    const { ui, canvas } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 4))),
    );
    click(ui, "标题，变换为");
    await flush();
    const menu = ui.querySelector('[role="menu"]')!;
    const items = [...menu.querySelectorAll('[role="menuitemradio"]')].map((i) => i.textContent);
    expect(items).toEqual(["段落", "标题", "列表", "引用", "代码"]);
    expect(menu.querySelector('[aria-checked="true"]')!.textContent).toBe("标题");
    expect(menu.textContent).toContain("包进");
    (menu.querySelector('[role="menuitemradio"]') as HTMLElement).dispatchEvent(
      new MouseEvent("click", { bubbles: true }),
    );
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[1]!.type).toBe("core/paragraph");
    expect(ui.querySelector('[role="menu"]')).toBeNull();
  });

  it("多选条：数量、组合、删除", async () => {
    const { ui, canvas } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 1, 8))),
    );
    const toolbar = ui.querySelector('[role="toolbar"]')!;
    expect(toolbar.getAttribute("aria-label")).toBe("已选 3 个区块");
    expect(toolbar.textContent).toContain("3 个区块");
    click(ui, "组合");
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((b) => b.type)).toEqual([
      "core/group",
    ]);
  });

  it("创建同步样板：选中的区块换成引用块；脱离同步：换回原样板区块的副本", async () => {
    const patterns = fakePatternService({
      categories: [{ name: "contact", label: "联系", termId: 5 }],
      nextId: 12,
      bodies: { 12: { v: 1, blocks: THREE.blocks.slice(0, 2) } },
    });
    const { ui, canvas, said } = await setup(
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 1, 5))),
      patterns,
    );
    const types = () => docToTree(canvas.codec, canvas.view.state.doc).blocks.map((b) => b.type);
    expect(ui.querySelector('[role="toolbar"]')!.getAttribute("aria-label")).toBe("已选 2 个区块");
    click(ui, "创建新样板");
    await flush();
    const dialog = document.querySelector('.npe-pdlg[role="dialog"]')!;
    expect(dialog.getAttribute("aria-label")).toBe("添加样板");
    expect(dialog.textContent).toContain("在多个位置同步此图案。");
    const sync = dialog.querySelector<HTMLInputElement>('input[role="switch"]')!;
    expect(sync.checked).toBe(true);
    expect(
      [...dialog.querySelectorAll(".npe-pdlg__actions button")].map((b) => b.textContent),
    ).toEqual(["取消", "添加"]);
    const submit = dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!;
    // 名称必填
    submit.click();
    await flush();
    expect(submit.disabled).toBe(true);
    expect(patterns.created).toEqual([]);
    const name = [...dialog.querySelectorAll<HTMLInputElement>("input")].find(
      (input) => input.labels?.[0]?.textContent === "显示名称",
    )!;
    name.value = "页脚";
    name.dispatchEvent(new Event("input", { bubbles: true }));
    const category = dialog.querySelector<HTMLInputElement>('input[role="combobox"]')!;
    category.value = "联系";
    category.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    const contact = [...dialog.querySelectorAll<HTMLButtonElement>('[role="option"]')].find(
      (option) => option.textContent === "联系",
    )!;
    contact.click();
    await flush();
    expect(submit.disabled).toBe(false);
    submit.click();
    await flush();
    expect(patterns.created).toMatchObject([
      { title: "页脚", synced: true, categories: ["contact"], blocks: [{ id: "a" }, { id: "b" }] },
    ]);
    expect(types()).toEqual(["core/pattern-ref", "core/paragraph"]);
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[0]!.attrs).toEqual({ ref: 12 });
    expect(said).toContain("已创建同步样板「页脚」");
    expect(document.querySelector('.npe-pdlg[role="dialog"]')).toBeNull();

    // 选中的是引用块：编辑原样板（新标签页）、脱离同步
    expect(ui.querySelector('[role="toolbar"]')!.getAttribute("aria-label")).toBe("同步样板");
    const edit = [...ui.querySelectorAll<HTMLAnchorElement>("a")].find(
      (a) => a.textContent === "编辑原样板",
    )!;
    expect(edit.getAttribute("href")).toBe("/admin/content/pattern/12");
    expect(edit.target).toBe("_blank");
    const detach = [...ui.querySelectorAll<HTMLButtonElement>("button")].find(
      (b) => b.textContent === "脱离同步",
    )!;
    detach.click();
    await flush();
    expect(patterns.calls).toContain("read:12");
    const blocks = docToTree(canvas.codec, canvas.view.state.doc).blocks;
    expect(blocks.map((b) => b.type)).toEqual(["core/paragraph", "core/heading", "core/paragraph"]);
    expect(blocks.map((b) => b.attrs?.text)).toEqual(["一", "二", "三"]);
    expect(said).toContain("已脱离同步，换成了 2 个区块");
  });

  it("原子只有静态类型标，没有变换菜单；选项里能删除", async () => {
    const { ui, canvas } = await setup((c) => {
      const separator = c.codec.definitions.get("core/separator")!;
      const node = c.schema.nodes.core_separator!.create();
      c.view.dispatch(c.view.state.tr.insert(3, node));
      c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 3)));
      void separator;
    });
    expect(ui.querySelector('[role="toolbar"]')!.getAttribute("aria-label")).toBe("分隔符");
    expect(ui.querySelector('[aria-label="分隔符，变换为"]')).toBeNull();
    expect(ui.querySelector('[aria-label="分隔符，包进"]')).not.toBeNull();
    click(ui, "选项");
    await flush();
    const labels = [...ui.querySelectorAll('[role="menuitem"]')].map((item) => item.textContent);
    expect(labels.some((label) => label?.includes("创建副本"))).toBe(true);
    expect(labels.some((label) => label?.includes("在之前添加"))).toBe(true);
    expect(labels.some((label) => label?.includes("在之后添加"))).toBe(true);
    const remove = [...ui.querySelectorAll('[role="menuitem"]')].find((i) =>
      i.textContent?.includes("删除"),
    ) as HTMLElement;
    remove.dispatchEvent(new MouseEvent("click", { bubbles: true }));
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((b) => b.type)).toEqual([
      "core/paragraph",
      "core/heading",
      "core/paragraph",
    ]);
  });
});

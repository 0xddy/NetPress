import { render } from "preact";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it } from "vitest";
import { createCanvas, type Canvas } from "../canvas/create";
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

async function setup(select: (canvas: Canvas) => void) {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  mounts.push(host, ui);
  const said: string[] = [];
  const canvas = createCanvas(host, { definitions: CORE_BLOCKS, tree: THREE });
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
  it("锚在当前块上：类型、上移下移、更多", async () => {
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

  it("多选条：数量、包进分组、删除", async () => {
    const { ui, canvas } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 1, 8))),
    );
    const toolbar = ui.querySelector('[role="toolbar"]')!;
    expect(toolbar.getAttribute("aria-label")).toBe("已选 3 个区块");
    expect(toolbar.textContent).toContain("3 个区块");
    click(ui, "包进分组");
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((b) => b.type)).toEqual([
      "core/group",
    ]);
  });

  it("原子只有静态类型标，没有变换菜单；更多里能删除", async () => {
    const { ui, canvas } = await setup((c) => {
      const separator = c.codec.definitions.get("core/separator")!;
      const node = c.schema.nodes.core_separator!.create();
      c.view.dispatch(c.view.state.tr.insert(3, node));
      c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 3)));
      void separator;
    });
    expect(ui.querySelector('[role="toolbar"]')!.getAttribute("aria-label")).toBe("分隔线");
    expect(ui.querySelector('[aria-label="分隔线，变换为"]')).toBeNull();
    expect(ui.querySelector('[aria-label="分隔线，包进"]')).not.toBeNull();
    click(ui, "更多");
    await flush();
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

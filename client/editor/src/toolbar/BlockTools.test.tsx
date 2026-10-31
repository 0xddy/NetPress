import { render } from "preact";
import { TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it } from "vitest";
import { createCanvas, type Canvas } from "../canvas/create";
import { CORE_BLOCKS } from "../schema/definitions";
import { docToTree } from "../serialize/json";
import { createStore } from "../ui/store";
import { BlockTools } from "./BlockTools";

const THREE = {
  v: 1 as const,
  blocks: [
    { id: "a", type: "core/paragraph", attrs: { text: "一" } },
    { id: "b", type: "core/heading", attrs: { text: "二", level: 2 } },
    {
      id: "g",
      type: "core/group",
      children: [{ id: "p", type: "core/paragraph", attrs: { text: "里面" } }],
    },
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
  render(<BlockTools store={store} container={host} announce={(text) => said.push(text)} />, ui);
  await flush();
  return { canvas, store, ui, said };
}

afterEach(() => {
  for (const element of mounts) element.remove();
  mounts = [];
  document.body.querySelectorAll(".npe-c-popover").forEach((node) => node.remove());
});

function button(root: ParentNode, label: string): HTMLButtonElement {
  const found = root.querySelector<HTMLButtonElement>(`button[aria-label="${label}"]`);
  if (!found) throw new Error(`没有「${label}」`);
  return found;
}

function click(root: ParentNode, label: string): void {
  button(root, label).dispatchEvent(new MouseEvent("click", { bubbles: true }));
}

describe("区块工具栏（WordPress 式）", () => {
  it("分组：切换器、拖动把手、上移下移、文字格式、选项", async () => {
    const { ui, canvas, said } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 4))),
    );
    const toolbar = ui.querySelector('[role="toolbar"]')!;
    expect(toolbar.getAttribute("aria-label")).toBe("区块工具");
    // 切换器（点开「变换为 / 包进」）、把手、两个 36×20 的移动按钮
    expect(ui.querySelector('[aria-label="标题：更改区块类型或样式"]')).not.toBeNull();
    expect(button(ui, "拖动").draggable).toBe(true);
    expect(ui.querySelectorAll(".npe-wbt__mover-btn")).toHaveLength(2);
    // 文字格式并进了工具栏，不再是单独浮着的一条
    expect(ui.querySelector('[aria-label="加粗"]')).not.toBeNull();
    expect(ui.querySelector('[aria-label="斜体"]')).not.toBeNull();
    expect(ui.querySelector('[aria-label="链接"]')).not.toBeNull();
    expect(ui.querySelector('[aria-label="选项"]')).not.toBeNull();
    // 工具栏只有一个按钮能用 Tab 停进来（其余 -1），← → 在里面走
    const items = [...ui.querySelectorAll<HTMLElement>("[data-npe-tb-item]")];
    expect(items.filter((item) => item.tabIndex === 0)).toHaveLength(1);

    click(ui, "下移");
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((b) => b.id)).toEqual([
      "a",
      "g",
      "b",
    ]);
    expect(said).toContain("已下移");
  });

  it("选项菜单按 WP 的分组列出，带快捷键", async () => {
    const { ui } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 1))),
    );
    click(ui, "选项");
    await flush();
    const menu = document.body.querySelector('[role="menu"]')!;
    const labels = [...menu.querySelectorAll(".npe-c-menu__text")].map((node) =>
      node.textContent?.trim(),
    );
    expect(labels).toContain("创建副本");
    expect(labels).toContain("在之前添加");
    expect(labels).toContain("在之后添加");
    expect(labels).toContain("删除");
    const shortcuts = [...menu.querySelectorAll(".npe-c-menu__shortcut")].map(
      (node) => node.textContent,
    );
    expect(shortcuts).toContain("Ctrl+Shift+D");
    expect(shortcuts).toContain("Shift+Alt+Z");
  });

  it("嵌套区块：左边挂父级选择器，点它选中父区块", async () => {
    const { ui, canvas, said } = await setup((c) => {
      // 分组里的段落（group 在最后一块）
      const pos = c.view.state.doc.content.size - 3;
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, pos)));
    });
    expect(ui.querySelector(".npe-wbt__parent")).not.toBeNull();
    click(ui, "选择分组");
    await flush();
    expect(said).toContain("已选中分组");
    expect(canvas.view.state.selection.from).toBe(
      canvas.view.state.doc.content.size - canvas.view.state.doc.lastChild!.nodeSize,
    );
  });

  it("多选：数量 + 把手 + 移动 ｜ 组合 ｜ 选项", async () => {
    const { ui } = await setup((c) =>
      c.view.dispatch(
        c.view.state.tr.setSelection(
          TextSelection.create(c.view.state.doc, 1, c.view.state.doc.content.size - 4),
        ),
      ),
    );
    const toolbar = ui.querySelector('[role="toolbar"]')!;
    expect(toolbar.getAttribute("aria-label")).toBe("已选 2 个区块");
    expect(ui.querySelector(".npe-wbt__count")!.textContent).toBe("2 个区块");
    expect(ui.querySelector('[aria-label="组合"]')).not.toBeNull();
    expect(ui.querySelector('[aria-label="加粗"]')).toBeNull();
  });
});

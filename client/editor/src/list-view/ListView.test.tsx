import { options, render } from "preact";
import { NodeSelection } from "prosemirror-state";
import { afterEach, beforeAll, describe, expect, it } from "vitest";
import { createCanvas, type Canvas } from "../canvas/create";
import { CORE_BLOCKS } from "../schema/definitions";
import { createStore, type EditorStore } from "../ui/store";
import { ListView } from "./ListView";

// 测试里让渲染与副作用同步跑，省得到处 await
beforeAll(() => {
  options.debounceRendering = (cb) => cb();
  options.requestAnimationFrame = (cb) => cb();
});

const SAMPLE = {
  v: 1,
  blocks: [
    { id: "aaaaaaaaaaaaaaaaaaaaaa", type: "core/heading", attrs: { text: "题目", level: 2 } },
    { id: "bbbbbbbbbbbbbbbbbbbbbb", type: "core/paragraph", attrs: { text: "第一段" } },
    { id: "cccccccccccccccccccccc", type: "core/paragraph", attrs: { text: "第二段" } },
    {
      id: "dddddddddddddddddddddd",
      type: "core/list",
      children: [
        { id: "eeeeeeeeeeeeeeeeeeeeee", type: "core/list-item", attrs: { text: "一项" } },
        { id: "ffffffffffffffffffffff", type: "core/list-item", attrs: { text: "两项" } },
      ],
    },
  ],
};

interface Harness {
  readonly host: HTMLElement;
  readonly panel: HTMLElement;
  readonly canvas: Canvas;
  readonly store: EditorStore;
  readonly closed: string[];
  readonly said: string[];
}

let open: Harness | null = null;

function mount(tree: unknown = SAMPLE): Harness {
  const host = document.createElement("div");
  const panel = document.createElement("div");
  document.body.append(host, panel);
  let notify = (): void => {};
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: tree as never,
    onTransaction: () => notify(),
  });
  const store = createStore(canvas, null);
  notify = store.notify;
  const closed: string[] = [];
  const said: string[] = [];
  render(
    <ListView
      store={store}
      onClose={() => closed.push("close")}
      announce={(text) => said.push(text)}
    />,
    panel,
  );
  open = { host, panel, canvas, store, closed, said };
  return open;
}

afterEach(() => {
  if (!open) return;
  render(null, open.panel);
  open.canvas.destroy();
  open.host.remove();
  open.panel.remove();
  open = null;
});

function rows(h: Harness): HTMLElement[] {
  return [...h.panel.querySelectorAll<HTMLElement>('[role="treeitem"]')];
}

function tree(h: Harness): HTMLElement {
  return h.panel.querySelector<HTMLElement>('[role="tree"]')!;
}

function currentRow(h: Harness): string | null {
  return h.panel.querySelector<HTMLElement>('[aria-selected="true"]')?.dataset.row ?? null;
}

/** 画布里选中的区块的文字。 */
function selectedText(h: Harness): string {
  const selection = h.canvas.view.state.selection;
  return selection instanceof NodeSelection
    ? selection.node.textContent
    : selection.$from.parent.textContent;
}

function click(element: Element): void {
  element.dispatchEvent(new MouseEvent("click", { bubbles: true }));
}

function press(element: Element, key: string): void {
  element.dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true }));
}

describe("列表视图", () => {
  it("每个区块一行，列表项在下一层", () => {
    const h = mount();
    const items = rows(h);
    expect(items).toHaveLength(6);
    expect(items.map((row) => row.getAttribute("aria-level"))).toEqual([
      "1",
      "1",
      "1",
      "1",
      "2",
      "2",
    ]);
    expect(items[0]!.textContent).toContain("标题 2");
    expect(items[0]!.textContent).toContain("题目");
    expect(items[3]!.getAttribute("aria-expanded")).toBe("true");
    expect(h.panel.querySelector(".npe-lv__foot")!.textContent).toContain("6 个区块");
  });

  it("点一行选中画布里的区块", () => {
    const h = mount();
    click(rows(h)[2]!);
    expect(selectedText(h)).toBe("第二段");
    expect(currentRow(h)).toBe("2");
    expect(h.said.at(-1)).toBe("已选中 段落");
  });

  it("↓ 换当前行，回车选中它", () => {
    const h = mount();
    expect(currentRow(h)).toBe("0");
    press(tree(h), "ArrowDown");
    expect(currentRow(h)).toBe("1");
    press(tree(h), "ArrowDown");
    expect(currentRow(h)).toBe("2");
    press(tree(h), "Enter");
    expect(selectedText(h)).toBe("第二段");
  });

  it("← 折叠、→ 展开", () => {
    const h = mount();
    press(tree(h), "ArrowDown");
    press(tree(h), "ArrowDown");
    press(tree(h), "ArrowDown");
    expect(currentRow(h)).toBe("3");
    press(tree(h), "ArrowLeft");
    expect(rows(h)).toHaveLength(4);
    expect(rows(h)[3]!.getAttribute("aria-expanded")).toBe("false");
    press(tree(h), "ArrowRight");
    expect(rows(h)).toHaveLength(6);
  });

  it("空格拿起，↓ 移动区块", () => {
    const h = mount();
    press(tree(h), "ArrowDown");
    press(tree(h), " ");
    expect(h.said.at(-1)).toBe("拿起 段落");
    press(tree(h), "ArrowDown");
    expect(h.said.at(-1)).toBe("已下移");
    expect(h.canvas.getTree().blocks.map((block) => block.attrs?.text)).toEqual([
      "题目",
      "第二段",
      "第一段",
      undefined,
    ]);
  });

  it("全部折叠，再全部展开", () => {
    const h = mount();
    const button = () => h.panel.querySelector<HTMLElement>('[aria-label="全部折叠"]');
    click(button()!);
    expect(rows(h)).toHaveLength(4);
    click(h.panel.querySelector<HTMLElement>('[aria-label="全部展开"]')!);
    expect(rows(h)).toHaveLength(6);
  });

  it("行上的更多菜单删掉那一块", () => {
    const h = mount();
    click(rows(h)[1]!.querySelector('[aria-label="更多"]')!);
    const remove = [...h.panel.querySelectorAll<HTMLElement>('[role="menuitem"]')].find((item) =>
      item.textContent?.includes("删除"),
    )!;
    click(remove);
    expect(h.canvas.getTree().blocks.map((block) => block.attrs?.text)).toEqual([
      "题目",
      "第二段",
      undefined,
    ]);
    expect(h.said.at(-1)).toBe("已删除");
  });

  it("Esc 关掉", () => {
    const h = mount();
    press(tree(h), "Escape");
    expect(h.closed).toEqual(["close"]);
    click(h.panel.querySelector<HTMLElement>('[aria-label="关闭"]')!);
    expect(h.closed).toHaveLength(2);
  });

  it("长文：有筛选框、只渲染可见的行、页脚带两个数", () => {
    const blocks = Array.from({ length: 320 }, (_unused, i) => ({
      id: `${i}`.padStart(22, "0"),
      type: i % 10 === 0 ? "core/heading" : "core/paragraph",
      attrs: i % 10 === 0 ? { text: `第 ${i} 节`, level: 2 } : { text: `第 ${i} 段` },
    }));
    const h = mount({ v: 1, blocks });
    const input = h.panel.querySelector<HTMLInputElement>('[aria-label="筛选区块"]')!;
    expect(input).not.toBeNull();
    expect(rows(h).length).toBeLessThan(80);
    expect(h.panel.querySelector(".npe-lv__pad")).not.toBeNull();
    expect(h.panel.querySelector(".npe-lv__foot")!.textContent).toContain("320 个区块");

    input.value = "标题";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    expect(rows(h)).toHaveLength(32);
    expect(h.panel.querySelector(".npe-lv__foot")!.textContent).toBe("32 / 320 个区块");
  });
});

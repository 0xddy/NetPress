import { options, render } from "preact";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { afterEach, beforeAll, describe, expect, it } from "vitest";
import { createCanvas, type Canvas } from "../../canvas/create";
import { CORE_BLOCKS } from "../../schema/definitions";
import { createStore, type EditorStore } from "../../ui/store";
import { DocumentPanel } from "./DocumentPanel";

// 测试里让渲染与副作用同步跑，省得到处 await
beforeAll(() => {
  options.debounceRendering = (cb) => cb();
  options.requestAnimationFrame = (cb) => cb();
});

const SAMPLE = {
  v: 1,
  blocks: [
    { id: "h1", type: "core/heading", attrs: { text: "按路线分组", level: 2 } },
    { id: "p1", type: "core/paragraph", attrs: { text: "相机里攒了四百多张照片" } },
    {
      id: "g",
      type: "core/group",
      children: [
        { id: "h2", type: "core/heading", attrs: { text: "先挑能用的", level: 3 } },
        { id: "p2", type: "core/paragraph", attrs: { text: "糊的直接删" } },
      ],
    },
    { id: "h3", type: "core/heading", attrs: { text: "", level: 5 } },
  ],
};

interface Harness {
  readonly host: HTMLElement;
  readonly panel: HTMLElement;
  readonly canvas: Canvas;
  readonly store: EditorStore;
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
  render(<DocumentPanel store={store} />, panel);
  open = { host, panel, canvas, store };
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

/** 统计那一组的「名: 值」。 */
function stats(h: Harness): Record<string, string> {
  const list = h.panel.querySelector(".np-dl")!;
  const terms = [...list.querySelectorAll("dt")].map((dt) => dt.textContent ?? "");
  const values = [...list.querySelectorAll("dd")].map((dd) => dd.textContent ?? "");
  return Object.fromEntries(terms.map((term, i) => [term, values[i] ?? ""]));
}

function rows(h: Harness): HTMLElement[] {
  return [...h.panel.querySelectorAll<HTMLElement>(".npe-doc-outline__row")];
}

/** 某段文字所在的文本区块的位置。 */
function posOf(h: Harness, text: string): number {
  let found = -1;
  h.canvas.view.state.doc.descendants((node, pos) => {
    if (found < 0 && node.isTextblock && node.textContent === text) found = pos;
    return found < 0;
  });
  return found;
}

function hints(h: Harness): string[] {
  return [...h.panel.querySelectorAll(".np-help")].map((p) => p.textContent ?? "");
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

describe("文档面板", () => {
  it("统计字数、区块数、字符数与阅读时间", () => {
    const h = mount();
    expect(stats(h)).toEqual({
      字数: "26",
      区块数: "4",
      字符数: "26",
      阅读时间: "约 1 分钟",
    });
  });

  it("大纲一行一个标题，按级别缩进", () => {
    const h = mount();
    const items = rows(h);
    expect(items).toHaveLength(3);
    expect(items.map((row) => row.textContent)).toEqual([
      "H2按路线分组",
      "H3先挑能用的",
      "H5（空标题）",
    ]);
    expect(items.map((row) => row.style.getPropertyValue("--d"))).toEqual(["0", "1", "3"]);
    expect(
      [...h.panel.querySelectorAll(".npe-doc-outline__item")].map((li) =>
        li.getAttribute("aria-level"),
      ),
    ).toEqual(["2", "3", "5"]);
  });

  it("点一行选中画布里那个标题", () => {
    const h = mount();
    click(rows(h)[1]!);
    expect(selectedText(h)).toBe("先挑能用的");
    expect(rows(h)[1]!.classList.contains("is-current")).toBe(true);
    expect(rows(h)[0]!.classList.contains("is-current")).toBe(false);
  });

  it("光标落在哪一节，那一行就是当前行", () => {
    const h = mount();
    const view = h.canvas.view;
    // 光标放到分组里的段落：它在第二个标题下面
    const pos = posOf(h, "糊的直接删");
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, pos + 1)));
    expect(rows(h).map((row) => row.classList.contains("is-current"))).toEqual([
      false,
      true,
      false,
    ]);
  });

  it("级别跳跃给提示", () => {
    const h = mount();
    expect(hints(h)).toEqual(["级别跳了：H3 后面是 H5"]);
  });

  it("空文档：大纲是空态，提示让人加标题", () => {
    const h = mount(null);
    expect(rows(h)).toHaveLength(0);
    expect(h.panel.querySelector(".np-empty--compact")!.textContent).toBe("还没有标题");
    expect(hints(h)).toEqual(["还没有标题，加标题方便跳读"]);
    expect(stats(h).字数).toBe("0");
    expect(stats(h).阅读时间).toBe("—");
  });
});

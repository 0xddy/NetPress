import { render } from "preact";
import { act } from "preact/test-utils";
import { TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it } from "vitest";
import { createCanvas, type Canvas } from "../canvas/create";
import { CORE_BLOCKS } from "../schema/definitions";
import { createStore, type EditorStore } from "../ui/store";
import { InlineToolbar } from "./InlineToolbar";

interface Mounted {
  readonly canvas: Canvas;
  readonly store: EditorStore;
  /** 界面挂在这里（不和画布抢同一个元素）。 */
  readonly ui: HTMLElement;
  readonly host: HTMLElement;
}

const mounted: Mounted[] = [];

/** 起画布 + 界面；text 是第一段的行内 HTML。 */
function open(text: string): Mounted {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  const holder: { store?: EditorStore } = {};
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [{ id: "a", type: "core/paragraph", attrs: { text } }] },
    onTransaction: () => holder.store?.notify(),
  });
  holder.store = createStore(canvas, null);
  const item: Mounted = { canvas, store: holder.store, ui, host };
  mounted.push(item);
  return item;
}

/** 选中第一段里的一段文字（段落内容从 1 开始）。 */
function select({ canvas }: Mounted, from: number, to: number): void {
  const { view } = canvas;
  act(() => {
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, from, to)));
  });
}

function draw(item: Mounted, linkRequest: number): void {
  act(() => {
    render(
      <InlineToolbar store={item.store} container={item.host} linkRequest={linkRequest} />,
      item.ui,
    );
  });
}

function find(item: Mounted, selector: string): HTMLElement {
  const element = item.ui.querySelector<HTMLElement>(selector);
  if (!element) throw new Error(`界面上没有 ${selector}`);
  return element;
}

function click(element: HTMLElement): void {
  act(() => {
    element.dispatchEvent(new MouseEvent("click", { bubbles: true }));
  });
}

/** 第一段的行内 HTML。 */
function html({ canvas }: Mounted): string {
  return String(canvas.getTree().blocks[0]?.attrs?.text ?? "");
}

afterEach(() => {
  while (mounted.length > 0) {
    const item = mounted.pop()!;
    render(null, item.ui);
    item.canvas.destroy();
  }
  document.body.innerHTML = "";
});

describe("行内格式工具栏", () => {
  it("没选中文字时不画", () => {
    const item = open("一二三四");
    draw(item, 0);
    expect(item.ui.querySelector("[role=toolbar]")).toBeNull();
  });

  it("选中文字后出现，点加粗就加粗", () => {
    const item = open("一二三四");
    select(item, 1, 3);
    draw(item, 0);
    const toolbar = find(item, "[role=toolbar]");
    expect(toolbar.getAttribute("aria-label")).toBe("格式");
    const bold = find(item, '[aria-label="粗体"]');
    expect(bold.getAttribute("aria-pressed")).toBe("false");
    click(bold);
    expect(html(item)).toBe("<strong>一二</strong>三四");
    expect(find(item, '[aria-label="粗体"]').getAttribute("aria-pressed")).toBe("true");
  });

  it("Ctrl K（linkRequest 加一）开链接浮层，应用后加上链接", () => {
    const item = open("一二三四");
    select(item, 1, 3);
    draw(item, 0);
    expect(item.ui.querySelector('[role=dialog][aria-label="链接"]')).toBeNull();
    draw(item, 1);
    expect(item.ui.querySelector('[role=dialog][aria-label="链接"]')).not.toBeNull();
    const input = find(item, "input.np-input") as HTMLInputElement;
    act(() => {
      input.value = "a.test/x";
      input.dispatchEvent(new Event("input", { bubbles: true }));
    });
    click(find(item, ".np-btn--primary"));
    expect(html(item)).toBe('<a href="https://a.test/x">一二</a>三四');
    expect(item.ui.querySelector('[role=dialog][aria-label="链接"]')).toBeNull();
  });

  it("地址不对时留着浮层、挂一条错误", () => {
    const item = open("一二三四");
    select(item, 1, 3);
    draw(item, 0);
    draw(item, 1);
    const input = find(item, "input.np-input") as HTMLInputElement;
    act(() => {
      input.value = "javascript:alert(1)";
      input.dispatchEvent(new Event("input", { bubbles: true }));
    });
    click(find(item, ".np-btn--primary"));
    expect(find(item, ".np-field-error").textContent).toBe("地址不对");
    expect(item.ui.querySelector('[role=dialog][aria-label="链接"]')).not.toBeNull();
    expect(html(item)).toBe("一二三四");
  });

  it("光标在链接里：按钮按下态，浮层预填地址、可以去掉链接", () => {
    const item = open('前<a href="https://a.test">链接</a>后');
    select(item, 3, 3);
    draw(item, 0);
    draw(item, 1);
    expect(find(item, '[aria-label="链接"]').getAttribute("aria-pressed")).toBe("true");
    const input = find(item, "input.np-input") as HTMLInputElement;
    expect(input.value).toBe("https://a.test");
    click(find(item, ".np-btn--link-danger"));
    expect(html(item)).toBe("前链接后");
  });

  it("代码区块里选字显示格式工具栏", () => {
    const host = document.createElement("div");
    const ui = document.createElement("div");
    document.body.append(host, ui);
    const holder: { store?: EditorStore } = {};
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: { v: 1, blocks: [{ id: "a", type: "core/code", attrs: { text: "let a = 1" } }] },
      onTransaction: () => holder.store?.notify(),
    });
    holder.store = createStore(canvas, null);
    const item: Mounted = { canvas, store: holder.store, ui, host };
    mounted.push(item);
    select(item, 1, 4);
    draw(item, 0);
    expect(item.ui.querySelector("[role=toolbar]")).not.toBeNull();
  });
});

import { render } from "preact";
import { act } from "preact/test-utils";
import { TextSelection } from "prosemirror-state";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createCanvas } from "../canvas/create";
import type { MountContext } from "../context";
import { CORE_BLOCKS } from "../schema/definitions";
import { createStore } from "../ui/store";
import { WpLinkPopover, type WpLinkPopoverProps } from "./WpLinkPopover";

const CONTEXT: MountContext = {
  apiBase: "/site/api/v1",
  csrf: { header: "X-Test-CSRF", token: "test" },
  user: { id: 1, name: "测试", capabilities: [] },
  locale: "zh-CN",
  page: { url: "/edit", title: "编辑", pluginId: "netpress" },
};
const HITS = [
  { title: "研究文章", url: "/posts/study", type: "post" },
  { title: "研究页面", url: "/pages/study", type: "page" },
  { title: "无永久链接", url: null, type: "page" },
];
const disposers: (() => void)[] = [];

function response(items = HITS): Response {
  return new Response(JSON.stringify({ items }));
}

function find<T extends HTMLElement>(selector: string): T {
  const element = document.querySelector<T>(selector);
  if (!element) throw new Error(`未找到 ${selector}`);
  return element;
}

function input(): HTMLInputElement {
  return find('[role="combobox"]');
}

function type(value: string): void {
  act(() => {
    input().value = value;
    input().dispatchEvent(new Event("input", { bubbles: true }));
  });
}

function key(value: string, isComposing = false): void {
  act(() => {
    input().dispatchEvent(new KeyboardEvent("keydown", { key: value, isComposing, bubbles: true }));
  });
}

function click(element: HTMLElement): void {
  act(() => {
    element.dispatchEvent(new MouseEvent("click", { bubbles: true }));
  });
}

async function search(): Promise<void> {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(250);
  });
}

function open(
  props: Partial<WpLinkPopoverProps> = {},
  context: MountContext | null = CONTEXT,
  text = "一二三四",
) {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  const anchor = document.createElement("button");
  document.body.append(host, ui, anchor);
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [{ id: "a", type: "core/paragraph", attrs: { text } }] },
  });
  const store = createStore(canvas, context);
  const { view } = canvas;
  view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1, 3)));
  const onClose = vi.fn(() => render(null, ui));
  act(() => {
    render(<WpLinkPopover store={store} anchor={anchor} onClose={onClose} {...props} />, ui);
  });
  disposers.push(() => {
    render(null, ui);
    canvas.destroy();
  });
  return { canvas, onClose, view, anchor };
}

beforeEach(() => {
  vi.useFakeTimers();
  // jsdom 没有布局滚动，记录建议项的滚动调用即可。
  Object.defineProperty(HTMLElement.prototype, "scrollIntoView", {
    configurable: true,
    value: vi.fn(),
  });
});

afterEach(() => {
  act(() => disposers.splice(0).forEach((dispose) => dispose()));
  document.body.innerHTML = "";
  Reflect.deleteProperty(HTMLElement.prototype, "scrollIntoView");
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

describe("链接浮层的站内建议", () => {
  it("按宿主基址搜索，方向键选择标题和类型，回车写回原行内选区", async () => {
    const fetcher = vi.fn<typeof fetch>().mockResolvedValue(response());
    vi.stubGlobal("fetch", fetcher);
    const { canvas, view, onClose } = open();
    expect(document.activeElement).toBe(input());
    expect(fetcher).not.toHaveBeenCalled();
    type("研");
    type("研究 & 页面");
    await search();
    expect(fetcher).toHaveBeenCalledTimes(1);
    expect(fetcher).toHaveBeenCalledWith(
      "/site/api/v1/search?q=%E7%A0%94%E7%A9%B6%20%26%20%E9%A1%B5%E9%9D%A2",
      expect.objectContaining({
        method: "GET",
        credentials: "same-origin",
        headers: { Accept: "application/json", "X-Test-CSRF": "test" },
        signal: expect.any(AbortSignal),
      }),
    );
    const options = document.querySelectorAll<HTMLElement>('[role="option"]');
    expect(options).toHaveLength(2);
    expect(options[0]?.textContent).toBe("研究文章/posts/study文章");
    expect(options[1]?.textContent).toBe("研究页面/pages/study页面");
    expect(input().getAttribute("aria-controls")).toBe(find('[role="listbox"]').id);
    key("ArrowUp");
    expect(input().getAttribute("aria-activedescendant")).toBe(options[1]?.id);
    key("ArrowDown");
    expect(input().getAttribute("aria-activedescendant")).toBe(options[0]?.id);
    key("ArrowDown");
    expect(options[1]?.getAttribute("aria-selected")).toBe("true");
    expect(document.activeElement).toBe(input());
    expect(view.state.selection.from).toBe(1);
    expect(view.state.selection.to).toBe(3);
    key("Enter", true);
    expect(onClose).not.toHaveBeenCalled();
    key("Enter");
    expect(canvas.getTree().blocks[0]?.attrs?.text).toBe('<a href="/pages/study">一二</a>三四');
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it("鼠标点建议保持选区，属性模式携带新标签页值交给 onApply", async () => {
    vi.stubGlobal("fetch", vi.fn<typeof fetch>().mockResolvedValue(response()));
    const onApply = vi.fn();
    const { view, canvas } = open({ onApply });
    expect(document.querySelectorAll('input[type="checkbox"]')).toHaveLength(1);
    type("研究");
    await search();
    click(find('input[type="checkbox"]'));
    const option = find('[role="option"]');
    const down = new MouseEvent("mousedown", { bubbles: true, cancelable: true });
    act(() => {
      option.dispatchEvent(down);
    });
    expect(down.defaultPrevented).toBe(true);
    expect(document.activeElement).toBe(input());
    expect(view.state.selection.from).toBe(1);
    expect(view.state.selection.to).toBe(3);
    click(option);
    expect(onApply).toHaveBeenCalledExactlyOnceWith("/posts/study", true);
    expect(canvas.getTree().blocks[0]?.attrs?.text).toBe("一二三四");
  });

  it("换词、清空和 Escape 取消请求，过期响应不重新显示建议", async () => {
    const pending: ((value: Response) => void)[] = [];
    const signals: AbortSignal[] = [];
    vi.stubGlobal(
      "fetch",
      vi.fn<typeof fetch>((_url, init) => {
        signals.push(init!.signal!);
        return new Promise((resolve) => pending.push(resolve));
      }),
    );
    const { onClose } = open();
    type("旧词");
    await search();
    type("新词");
    expect(signals[0]?.aborted).toBe(true);
    await search();
    await act(async () => pending[1]!(response()));
    key("ArrowDown");
    type("清空前");
    expect(document.querySelector('[role="listbox"]')).toBeNull();
    expect(input().hasAttribute("aria-activedescendant")).toBe(false);
    await act(async () => pending[0]!(response([{ title: "旧结果", url: "/old", type: "post" }])));
    expect(document.querySelector('[role="listbox"]')).toBeNull();
    await search();
    type("");
    expect(signals[2]?.aborted).toBe(true);
    type("退出前");
    await search();
    key("Escape");
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(signals[3]?.aborted).toBe(true);
    await act(async () => pending[3]!(response()));
    expect(document.querySelector('[role="dialog"]')).toBeNull();
  });

  it("直接应用网址兼容建议、无结果和请求失败，非法协议继续留在输入态", async () => {
    const fetcher = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(response([]))
      .mockRejectedValueOnce(new TypeError("离线"))
      .mockResolvedValueOnce(response());
    vi.stubGlobal("fetch", fetcher);
    const first = open();
    type("example.test/path");
    await search();
    expect(input().getAttribute("aria-expanded")).toBe("false");
    key("Enter");
    expect(first.canvas.getTree().blocks[0]?.attrs?.text).toBe(
      '<a href="https://example.test/path">一二</a>三四',
    );

    const second = open();
    type("javascript:alert(1)");
    key("Enter");
    expect(find('[role="alert"]').textContent).toBe("这不是一个能用的网址");
    expect(second.onClose).not.toHaveBeenCalled();
    type("/direct");
    await search();
    expect(document.querySelector('[role="alert"]')).toBeNull();
    click(find('[aria-label="应用"]'));
    expect(second.canvas.getTree().blocks[0]?.attrs?.text).toBe('<a href="/direct">一二</a>三四');

    const third = open();
    type("/with-suggestions");
    await search();
    expect(document.querySelectorAll('[role="option"]')).toHaveLength(2);
    key("Enter");
    expect(third.canvas.getTree().blocks[0]?.attrs?.text).toBe(
      '<a href="/with-suggestions">一二</a>三四',
    );
  });

  it("已有链接仍可预览、编辑及取消，没有宿主时直接输入也可应用", async () => {
    const fetcher = vi.fn<typeof fetch>();
    vi.stubGlobal("fetch", fetcher);
    const onApply = vi.fn();
    open({ value: "/before", newTab: true, onApply }, null);
    expect(find<HTMLAnchorElement>(".npe-wlink__url").getAttribute("href")).toBe("/before");
    expect(document.querySelector('[role="combobox"]')).toBeNull();
    click(find('[aria-label="编辑"]'));
    expect(input().value).toBe("/before");
    type("/after");
    await search();
    key("Enter");
    expect(onApply).toHaveBeenCalledExactlyOnceWith("/after", true);
    expect(fetcher).not.toHaveBeenCalled();

    const linked = open({}, null, '<a href="/before">一二</a>三四');
    click(find('[aria-label="取消链接"]'));
    expect(linked.canvas.getTree().blocks[0]?.attrs?.text).toBe("一二三四");
    expect(linked.onClose).toHaveBeenCalledTimes(1);
  });
});

import { render } from "preact";
import { act } from "preact/test-utils";
import { TextSelection } from "prosemirror-state";
import { redo, undo } from "prosemirror-history";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createCanvas } from "../canvas/create";
import type { MountContext } from "../context";
import { CORE_BLOCKS } from "../schema/definitions";
import { createStore } from "../ui/store";
import { WpLinkPopover, type WpLinkPopoverProps } from "./WpLinkPopover";
import { PostLinkAutocomplete } from "./PostLinkAutocomplete";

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
  const update = (next: Partial<WpLinkPopoverProps>) => {
    act(() => {
      render(<WpLinkPopover store={store} anchor={anchor} onClose={onClose} {...props} {...next} />, ui);
    });
  };
  return { canvas, onClose, view, anchor, update, ui, store };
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
  it("折叠光标选择站内建议插入标题，保留前后正文和格式，一次历史恢复原文", async () => {
    vi.stubGlobal("fetch", vi.fn<typeof fetch>().mockImplementation(async () => response()));
    const { canvas, view, onClose, ui, store } = open({ insertAtCaret: true });
    act(() => view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3))));
    type("研究");
    await search();
    key("ArrowDown");
    key("Enter");
    expect(canvas.getTree().blocks[0]?.attrs?.text).toBe(
      '一二<a href="/posts/study">研究文章</a>三四',
    );
    expect(view.state.selection.empty).toBe(true);
    expect(view.state.selection.from).toBe(7);
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree().blocks[0]?.attrs?.text).toBe("一二三四");
    expect(redo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree().blocks[0]?.attrs?.text).toContain("研究文章</a>");

    canvas.setTree({ v: 1, blocks: [{ id: "typed", type: "core/paragraph", attrs: { text: "一二三四" } }] });
    act(() => render(<PostLinkAutocomplete store={store} />, ui));
    act(() => {
      view.focus();
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3)).setStoredMarks([view.state.schema.marks.strong!.create()]));
      view.dispatch(view.state.tr.insertText("[["));
    });
    await search();
    expect(fetch).toHaveBeenLastCalledWith(expect.stringContaining("/search?q=&suggestions=true"), expect.anything());
    expect(document.querySelectorAll('[role="option"]')).toHaveLength(2);
    act(() => view.dispatch(view.state.tr.insertText("研究")));
    await search();
    expect(document.activeElement).toBe(view.dom);
    const inlineKey = (name: string) => act(() => { view.dom.dispatchEvent(new KeyboardEvent("keydown", { key: name, bubbles: true, cancelable: true })); });
    inlineKey("ArrowDown");
    inlineKey("Enter");
    expect(view.state.doc.textContent).toBe("一二研究页面三四");
    expect(canvas.getTree().blocks[0]?.attrs?.text).toContain('href="/pages/study"');
    expect(view.state.doc.firstChild!.child(1).marks.some(mark => mark.type.name === "strong")).toBe(true);
    act(() => { expect(undo(view.state, view.dispatch)).toBe(true); });
    expect(view.state.doc.textContent).toBe("一二[[研究三四");
    await search();
    inlineKey("Escape");
    expect(view.state.doc.textContent).toBe("一二[[研究三四");
    expect(document.querySelector('[role="option"]')).toBeNull();
  });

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
    const { onClose, canvas, view, ui, store } = open();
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

    canvas.setTree({ v: 1, blocks: [{ id: "pending", type: "core/paragraph", attrs: { text: "" } }] });
    act(() => {
      render(<PostLinkAutocomplete store={store} />, ui);
      view.focus();
      view.dispatch(view.state.tr.insertText("[["));
    });
    await search();
    expect(signals).toHaveLength(5);
    act(() => view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1))));
    expect(signals[4]?.aborted).toBe(true);
    await act(async () => pending[4]!(response()));
    expect(document.querySelector('[role="option"]')).toBeNull();
    expect(view.state.doc.textContent).toBe("[[");
    act(() => {
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3)));
      view.dispatch(view.state.tr.insertText("研究"));
    });
    await search();
    act(() => view.setProps({ editable: () => false }));
    await act(async () => pending[5]!(response()));
    expect(document.querySelector('[role="option"]')).toBeNull();
    expect(view.state.doc.textContent).toBe("[[研究");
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

  it("按钮高级区暂存真实复选框，取消恢复预览，仅有更改时允许应用", () => {
    const onApply = vi.fn().mockReturnValueOnce(false);
    const onRemove = vi.fn();
    const { onClose, update } = open(
      { value: "/before", newTab: true, nofollow: false, advancedOptions: true, onApply, onRemove },
      null,
    );
    // 有效且未改的网址按 Enter 也结束编辑，不触发写回。
    click(find('[aria-label="编辑"]'));
    key("Enter");
    expect(onApply).not.toHaveBeenCalled();
    expect(onClose).not.toHaveBeenCalled();
    expect(document.querySelector('[role="combobox"]')).toBeNull();
    click(find('[aria-label="编辑"]'));
    const advanced = find<HTMLButtonElement>(".npe-wlink__advanced-button");
    const options = find<HTMLDivElement>(".npe-wlink__advanced-options");
    const apply = find<HTMLButtonElement>(".npe-wlink__actions .is-primary");
    const cancel = find<HTMLButtonElement>(".npe-wlink__actions .is-tertiary");
    const [newTab, nofollow] = options.querySelectorAll<HTMLInputElement>('input[type="checkbox"]');
    expect(advanced.tagName).toBe("BUTTON");
    expect(advanced.type).toBe("button");
    expect(advanced.getAttribute("aria-expanded")).toBe("false");
    expect(advanced.getAttribute("aria-controls")).toBe(options.id);
    expect(options.hidden).toBe(true);
    expect(options.querySelector(".npe-wlink__track")).toBeNull();
    expect(newTab?.checked).toBe(true);
    expect(nofollow?.checked).toBe(false);
    expect(apply.disabled).toBe(true);
    click(advanced);
    expect(options.hidden).toBe(false);
    expect(advanced.getAttribute("aria-expanded")).toBe("true");
    click(nofollow!);
    expect(apply.disabled).toBe(false);
    click(advanced);
    click(advanced);
    expect(nofollow?.checked).toBe(true);
    click(nofollow!);
    expect(apply.disabled).toBe(true);
    type("/discarded");
    expect(apply.disabled).toBe(false);
    click(newTab!);
    click(cancel);
    expect(onApply).not.toHaveBeenCalled();
    expect(onClose).not.toHaveBeenCalled();
    expect(document.querySelector('[role="combobox"]')).toBeNull();
    expect(find<HTMLAnchorElement>(".npe-wlink__url").getAttribute("href")).toBe("/before");
    click(find('[aria-label="编辑"]'));
    expect(input().value).toBe("/before");
    expect(find<HTMLDivElement>(".npe-wlink__advanced-options").hidden).toBe(true);
    expect(find<HTMLButtonElement>(".npe-wlink__actions .is-primary").disabled).toBe(true);
    click(find(".npe-wlink__advanced-button"));
    const restored = document.querySelectorAll<HTMLInputElement>(".npe-wlink__checkbox input");
    expect(restored[0]?.checked).toBe(true);
    expect(restored[1]?.checked).toBe(false);
    click(restored[1]!);
    click(find(".npe-wlink__actions .is-primary"));
    expect(onApply).toHaveBeenLastCalledWith("/before", true, true);
    expect(onClose).not.toHaveBeenCalled();
    // 写回被拒绝时保留本次暂存，用户可再次应用。
    expect(restored[1]?.checked).toBe(true);
    expect(document.querySelector('[role="combobox"]')).not.toBeNull();
    // 模拟父级重算后的来源：实际选项与刚提交的暂存可能不同。
    onApply.mockImplementationOnce(() => {
      update({ value: "/resolved", newTab: false, nofollow: false });
    });
    click(find(".npe-wlink__actions .is-primary"));
    expect(onClose).not.toHaveBeenCalled();
    expect(document.querySelector('[role="combobox"]')).toBeNull();
    expect(find<HTMLAnchorElement>(".npe-wlink__url").getAttribute("href")).toBe("/resolved");
    expect(document.activeElement).toBe(find(".npe-wlink__url"));
    click(find('[aria-label="编辑"]'));
    expect(input().value).toBe("/resolved");
    click(find(".npe-wlink__advanced-button"));
    const resolved = document.querySelectorAll<HTMLInputElement>(".npe-wlink__checkbox input");
    expect(resolved[0]?.checked).toBe(false);
    expect(resolved[1]?.checked).toBe(false);
    expect(find<HTMLButtonElement>(".npe-wlink__actions .is-primary").disabled).toBe(true);
    click(find(".npe-wlink__actions .is-tertiary"));
    click(find('[aria-label="取消链接"]'));
    expect(onRemove).toHaveBeenCalledTimes(1);
    expect(onClose).toHaveBeenCalledTimes(1);

    const fresh = open(
      { advancedOptions: true, newTab: true, newTabDisabled: true, nofollow: false, nofollowDisabled: true, onApply, onRemove },
      null,
    );
    click(find(".npe-wlink__advanced-button"));
    const disabled = document.querySelectorAll<HTMLInputElement>(".npe-wlink__checkbox input");
    expect(disabled).toHaveLength(2);
    expect(disabled[0]?.disabled).toBe(true);
    expect(disabled[0]?.checked).toBe(true);
    expect(disabled[1]?.disabled).toBe(true);
    type("/new");
    expect(find<HTMLButtonElement>(".npe-wlink__actions .is-primary").disabled).toBe(false);
    click(find(".npe-wlink__actions .is-tertiary"));
    expect(onRemove).toHaveBeenCalledTimes(2);
    expect(fresh.onClose).toHaveBeenCalledTimes(1);
    expect(onApply).toHaveBeenCalledTimes(2);

    const keyboard = open({ value: "/escape", advancedOptions: true, onApply }, null);
    click(find('[aria-label="编辑"]'));
    key("Enter");
    act(() => {
      document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
    expect(keyboard.onClose).not.toHaveBeenCalled();
    expect(keyboard.view.hasFocus()).toBe(true);
    expect(find<HTMLAnchorElement>(".npe-wlink__url").getAttribute("href")).toBe("/escape");
    click(find('[aria-label="编辑"]'));
    type("/unsaved-draft");
    key("Escape");
    expect(keyboard.onClose).not.toHaveBeenCalled();
    expect(keyboard.view.hasFocus()).toBe(true);
    expect(input().value).toBe("/unsaved-draft");
    expect(onApply).toHaveBeenCalledTimes(2);
  });
});

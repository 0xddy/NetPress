import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// 媒体库页：批量选择就地切换、搜索停 500ms 才取、拖文件进来的蒙层、复制后就地「已复制！」。
const library = await import("./media-library");
const picker = await import("./media-picker");
const copy = await import("./copy");

copy.init();

function grid(tiles = 3): string {
  const items = Array.from({ length: tiles }, (_, i) => `<li><a class="np-media-tile" href="/admin/media?media=${String(i + 1)}" aria-label="图${String(i + 1)}" data-np-media-id="${String(i + 1)}">图</a></li>`).join("");
  return `
    <form id="np-filters" method="get" action="/admin/media">
      <div class="pg-media__toolbar">
        <div class="pg-media__filters">
          <select id="np-filter-mime" name="mime" data-np-autosubmit><option value="">所有多媒体项目</option><option value="image">图片</option></select>
          <button type="button" hidden disabled data-np-media-delete-selected>永久删除</button>
          <a href="/admin/media?select=1" data-np-media-bulk>批量选择</a>
          <span class="np-spinner" hidden data-np-media-spinner></span>
        </div>
        <div class="pg-media__search"><input id="np-filter-q" name="q"></div>
      </div>
      <div data-np-media-grid data-np-media-page="1" data-np-media-pages="1" data-np-media-total="${String(tiles)}">
        <p hidden data-np-media-none>未找到媒体项目。</p>
        <ul data-np-media-tiles>${items}</ul>
      </div>
    </form>
    <div class="np-drop-overlay" hidden data-np-media-drop></div>`;
}

function click(element: Element): MouseEvent {
  const event = new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 });
  element.dispatchEvent(event);
  return event;
}

describe("媒体网格", () => {
  beforeEach(() => {
    document.body.innerHTML = grid();
    library.init();
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it("类型下拉不再整页提交（去掉 data-np-autosubmit）", () => {
    expect(document.getElementById("np-filter-mime")!.hasAttribute("data-np-autosubmit")).toBe(false);
  });

  it("批量选择就地切换：格子变成复选框，选了才能删，Esc 退出", () => {
    const bulk = document.querySelector("[data-np-media-bulk]")!;
    expect(click(bulk).defaultPrevented).toBe(true);
    expect(bulk.textContent).toBe("取消");
    const remove = document.querySelector<HTMLButtonElement>("[data-np-media-delete-selected]")!;
    expect(remove.hidden).toBe(false);
    expect(remove.disabled).toBe(true);
    const tile = document.querySelector<HTMLElement>("[data-np-media-id='2']")!;
    expect(tile.getAttribute("role")).toBe("checkbox");
    expect(click(tile).defaultPrevented).toBe(true);
    expect(tile.getAttribute("aria-checked")).toBe("true");
    expect(remove.disabled).toBe(false);
    document.body.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }));
    expect(bulk.textContent).toBe("批量选择");
    expect(tile.hasAttribute("aria-checked")).toBe(false);
    expect(remove.hidden).toBe(true);
  });

  it("搜索停 500ms、2 个字起才去取", () => {
    vi.useFakeTimers();
    const fetchMock = vi.fn(() => Promise.resolve(new Response("<html><body></body></html>", { status: 200 })));
    vi.stubGlobal("fetch", fetchMock);
    const input = document.getElementById("np-filter-q") as HTMLInputElement;
    input.value = "a";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    vi.advanceTimersByTime(600);
    expect(fetchMock).not.toHaveBeenCalled();
    input.value = "ab";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    vi.advanceTimersByTime(499);
    expect(fetchMock).not.toHaveBeenCalled();
    vi.advanceTimersByTime(1);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(String((fetchMock.mock.calls[0] as unknown[])[0])).toContain("q=ab");
  });
});

describe("拖文件进来的蒙层", () => {
  it("showDrop 显示后加 is-shown，hideDrop 去掉后藏起来", () => {
    vi.useFakeTimers();
    document.body.innerHTML = `<div class="np-drop-overlay" hidden></div>`;
    const drop = document.querySelector<HTMLElement>(".np-drop-overlay")!;
    picker.showDrop(drop);
    expect(drop.hidden).toBe(false);
    expect(drop.classList.contains("is-shown")).toBe(true);
    picker.hideDrop(drop);
    expect(drop.classList.contains("is-shown")).toBe(false);
    vi.advanceTimersByTime(picker.DROP_FADE_MS * 2);
    expect(drop.hidden).toBe(true);
    vi.useRealTimers();
  });
});

describe("复制后就地「已复制！」", () => {
  it("显示 3 秒并播报", async () => {
    vi.useFakeTimers();
    Object.defineProperty(navigator, "clipboard", { value: { writeText: () => Promise.resolve() }, configurable: true });
    document.body.innerHTML = `<span class="np-copy"><button type="button" data-np-copy="/media/a.png" data-np-copy-speak="文件 URL 已复制至剪贴板">复制 URL</button><span class="np-copy__success" hidden>已复制！</span></span>`;
    click(document.querySelector("[data-np-copy]")!);
    await Promise.resolve();
    await Promise.resolve();
    const success = document.querySelector<HTMLElement>(".np-copy__success")!;
    expect(success.hidden).toBe(false);
    expect(document.getElementById("np-a11y-speak-polite")?.textContent).toBe("文件 URL 已复制至剪贴板");
    vi.advanceTimersByTime(3000);
    expect(success.hidden).toBe(true);
    vi.useRealTimers();
  });
});

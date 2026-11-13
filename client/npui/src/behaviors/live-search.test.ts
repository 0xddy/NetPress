import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const { init, searchUrl, swap } = await import("./live-search");

const page = (rows: string, count: number): string => `
  <span class="sub">${count > 0 ? "搜索结果：x" : ""}</span>
  <div class="list" data-np-live-count="${count}">${rows}</div>`;

beforeEach(() => {
  vi.useFakeTimers();
  document.body.innerHTML = `
    <form method="get" action="/admin/plugins">
      <input type="hidden" name="filter" value="enabled" />
      <p data-np-live-search data-np-live-delay="500" data-np-live-min="2" data-np-live-target=".sub|.list"
         data-np-live-found="找到的插件数：%d" data-np-live-none="未找到插件。">
        <input type="search" name="q" value="" />
      </p>
    </form>
    <span class="sub"></span>
    <div class="list" data-np-live-count="3"><b>全部</b></div>`;
  init();
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

function type(value: string): void {
  const input = document.querySelector<HTMLInputElement>("input[type='search']")!;
  input.value = value;
  input.dispatchEvent(new Event("input", { bubbles: true }));
}

describe("即时搜索", () => {
  it("拼地址：带上表单里其余字段，空词去掉 q", () => {
    const input = document.querySelector<HTMLInputElement>("input[type='search']")!;
    input.value = "hel";
    expect(searchUrl(input).search).toBe("?filter=enabled&q=hel");
    input.value = "";
    expect(searchUrl(input).search).toBe("?filter=enabled");
  });

  it("加上只给读屏的说明", () => {
    expect(document.querySelector("input[type='search']")!.getAttribute("aria-describedby")).toBe("np-live-search-desc");
    expect(document.getElementById("np-live-search-desc")!.textContent).toBe("搜索结果会随着您的输入而不断更新。");
  });

  it("停顿 500ms 后取新页面换掉目标块，播报结果数", async () => {
    const fetch = vi.fn(async () => new Response(page("<i>甲</i><i>乙</i>", 2)));
    vi.stubGlobal("fetch", fetch);
    type("he");
    await vi.advanceTimersByTimeAsync(400);
    expect(fetch).not.toHaveBeenCalled();
    type("hel");
    await vi.advanceTimersByTimeAsync(500);
    expect(fetch).toHaveBeenCalledTimes(1);
    await vi.runAllTimersAsync();
    expect(document.querySelector(".list")!.innerHTML).toBe("<i>甲</i><i>乙</i>");
    expect(document.querySelector(".sub")!.textContent).toBe("搜索结果：x");
    expect(location.search).toBe("?filter=enabled&q=hel");
    expect(document.getElementById("np-a11y-speak-polite")!.textContent).toBe("找到的插件数：2");
  });

  it("不到两个字不搜", async () => {
    const fetch = vi.fn(async () => new Response(page("", 0)));
    vi.stubGlobal("fetch", fetch);
    type("h");
    await vi.advanceTimersByTimeAsync(600);
    expect(fetch).not.toHaveBeenCalled();
  });

  it("布局导航改变查询词后，可以再次搜索此前的词", async () => {
    const fetch = vi.fn(async () => new Response(page("<i>甲</i>", 1)));
    vi.stubGlobal("fetch", fetch);
    type("hel");
    await vi.advanceTimersByTimeAsync(500);
    history.replaceState(null, "", "/admin/plugins?view=table&q=other");
    document.querySelector<HTMLInputElement>("input[type='search']")!.value = "other";
    init();
    type("hel");
    await vi.advanceTimersByTimeAsync(500);
    expect(fetch).toHaveBeenCalledTimes(2);
    expect(location.search).toBe("?filter=enabled&q=hel");
  });

  it("回车立刻搜，不整页提交", async () => {
    const fetch = vi.fn(async () => new Response(page("", 0)));
    vi.stubGlobal("fetch", fetch);
    const input = document.querySelector<HTMLInputElement>("input[type='search']")!;
    input.value = "zz";
    const event = new SubmitEvent("submit", { bubbles: true, cancelable: true });
    input.form!.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    await vi.runAllTimersAsync();
    expect(fetch).toHaveBeenCalledTimes(1);
    expect(document.getElementById("np-a11y-speak-polite")!.textContent).toBe("未找到插件。");
  });

  it("swap：新页面里没有的块藏起来", () => {
    const doc = new DOMParser().parseFromString(`<div class="list" data-np-live-count="0"></div>`, "text/html");
    swap(doc, [".sub", ".list"]);
    expect(document.querySelector<HTMLElement>(".sub")!.hidden).toBe(true);
  });
});

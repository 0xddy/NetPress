import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const nativePlayers = vi.hoisted(() => ({ create: vi.fn(() => ({ pause: vi.fn(), remove: vi.fn() })) }));
vi.mock("../media/native-player", () => ({ createNativeMediaPlayer: nativePlayers.create }));

// 媒体库页：批量选择就地切换、搜索停 500ms 才取、按月下拉就地刷新、查找浮层（附加）、拖文件进来的蒙层、复制后就地「已复制！」。
const library = await import("./media-library");
const picker = await import("./media-picker");
const copy = await import("./copy");

copy.init();

function grid(tiles = 3): string {
  const items = Array.from({ length: tiles }, (_, i) => `<li><a class="np-media-tile" href="/admin/media?media=${String(i + 1)}" aria-label="图${String(i + 1)}" data-np-media-id="${String(i + 1)}">图<span class="np-media-tile__check" aria-hidden="true"></span></a></li>`).join("");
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

/** 列表模式：行里的「现在附加到文章或页面」+ 批量表单 + 藏着的查找浮层。 */
function listWithFind(): string {
  return `
    <form method="post" id="np-media-bulk">
      <input type="hidden" name="returnUrl" value="/admin/media?mode=list">
    </form>
    <form id="np-filters" method="get" action="/admin/media">
      <select id="np-bulk-action" name="action" form="np-media-bulk"><option value="">批量操作</option><option value="delete">永久删除</option><option value="attach">现在附加到文章或页面</option></select>
      <button type="submit" form="np-media-bulk" data-np-bulk-apply>应用</button>
      <table><tbody>
        <tr><th><input type="checkbox" name="ids" value="7" form="np-media-bulk"></th>
          <td>（尚未附加）<a href="/admin/media?attach=7&amp;mode=list" data-np-media-attach="7">现在附加到文章或页面</a></td></tr>
        <tr><th><input type="checkbox" name="ids" value="8" form="np-media-bulk"></th>
          <td>（尚未附加）<a href="/admin/media?attach=8&amp;mode=list" data-np-media-attach="8">现在附加到文章或页面</a></td></tr>
      </tbody></table>
    </form>
    <div class="pg-media__find" hidden data-np-media-find>
      <a class="pg-media__find-overlay" href="/admin/media?mode=list" data-np-media-find-close></a>
      <div class="pg-media__find-box">
        <div class="pg-media__find-search">
          <input id="np-media-find-input" type="search" name="ps" form="np-media-find-form">
          <button type="submit" form="np-media-find-form" data-np-media-find-search>搜索</button>
          <span class="np-spinner" hidden data-np-media-find-spinner></span>
        </div>
        <div class="pg-media__find-results" data-np-media-find-results><table><tbody></tbody></table></div>
        <button type="submit" form="np-media-attach" data-np-media-find-submit>选择</button>
      </div>
    </div>
    <form method="get" action="/admin/media" id="np-media-find-form"></form>
    <form method="post" id="np-media-attach"><input type="hidden" name="ids" value="" data-np-media-affected></form>`;
}

/** 查找端点的回答。 */
function foundResponse(): Response {
  const rows = [{ id: 31, title: "云海记", typeLabel: "文章", date: "2026-10-25", status: "已发布" }];
  return new Response(JSON.stringify(rows), { status: 200, headers: { "Content-Type": "application/json" } });
}

function click(element: Element, options: MouseEventInit = {}): MouseEvent {
  const event = new MouseEvent("click", { bubbles: true, cancelable: true, ...options });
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

  it("批量选择支持双向范围、组合键和勾选操作，重查后从新网格开始选择", async () => {
    document.body.innerHTML = grid(7);
    library.init();
    const tile = (id: number) => document.querySelector<HTMLElement>(`[data-np-media-id='${String(id)}']`)!;
    const selected = () => [...document.querySelectorAll<HTMLElement>("[data-np-media-id][aria-checked='true']")]
      .map((item) => Number(item.dataset["npMediaId"]));
    const current = () => document.querySelector("[data-np-media-id][aria-current='true']");
    const key = (id: number, key: string, options: KeyboardEventInit = {}) => {
      const item = tile(id);
      item.focus();
      const event = new KeyboardEvent("keydown", { key, bubbles: true, cancelable: true, ...options });
      item.dispatchEvent(event);
      return event;
    };
    const bulk = document.querySelector("[data-np-media-bulk]")!;
    expect(click(bulk).defaultPrevented).toBe(true);
    expect(bulk.textContent).toBe("取消");
    const remove = document.querySelector<HTMLButtonElement>("[data-np-media-delete-selected]")!;
    expect(remove.hidden).toBe(false);
    expect(remove.disabled).toBe(true);
    expect(tile(7).getAttribute("role")).toBe("checkbox");
    expect(click(tile(7)).defaultPrevented).toBe(true);
    expect(click(tile(2), { metaKey: true }).defaultPrevented).toBe(true);
    expect(remove.disabled).toBe(false);

    click(tile(4), { shiftKey: true });
    expect(selected()).toEqual([2, 3, 4, 7]);
    expect(current()).toBe(tile(4));
    click(tile(1), { shiftKey: true });
    expect(selected()).toEqual([1, 2, 3, 4, 7]);
    expect(current()).toBe(tile(1));
    click(tile(1), { ctrlKey: true });
    expect(selected()).toEqual([2, 3, 4, 7]);
    expect(current()).toBe(tile(4));

    expect(key(6, " ", { shiftKey: true }).defaultPrevented).toBe(true);
    expect(selected()).toEqual([2, 3, 4, 5, 6, 7]);
    expect(current()).toBe(tile(6));
    expect(key(1, "Enter", { shiftKey: true }).defaultPrevented).toBe(true);
    expect(current()).toBe(tile(1));
    expect(key(1, "Enter", { ctrlKey: true }).defaultPrevented).toBe(true);
    expect(key(1, "Enter", { metaKey: true }).defaultPrevented).toBe(true);
    expect(selected()).toEqual([1, 2, 3, 4, 5, 6, 7]);
    expect(current()).toBe(tile(1));
    click(tile(1).querySelector(".np-media-tile__check")!);
    expect(selected()).toEqual([2, 3, 4, 5, 6, 7]);

    const oldTile = tile(2);
    vi.stubGlobal("fetch", vi.fn(() => Promise.resolve(new Response(grid(6)))));
    const filter = document.querySelector<HTMLSelectElement>("#np-filter-mime")!;
    filter.value = "image";
    filter.dispatchEvent(new Event("change", { bubbles: true }));
    await vi.waitFor(() => expect(oldTile.isConnected).toBe(false));
    expect(current()).toBeNull();
    expect(remove.disabled).toBe(true);
    click(tile(2), { shiftKey: true });
    expect(selected()).toEqual([2]);
    expect(current()).toBe(tile(2));

    key(2, "Escape");
    expect(bulk.textContent).toBe("批量选择");
    expect(tile(2).hasAttribute("aria-checked")).toBe(false);
    expect(current()).toBeNull();
    expect(remove.hidden).toBe(true);
  });

  it("按网格内容宽度响应侧栏和窗口变化，重新挂载时断开旧观察器", () => {
    const observers: GridObserver[] = [];
    class GridObserver {
      readonly observe = vi.fn();
      readonly disconnect = vi.fn();

      constructor(readonly resize: () => void) {
        observers.push(this);
      }
    }
    vi.stubGlobal("ResizeObserver", GridObserver);
    vi.stubGlobal("innerWidth", 1801);
    const tiles = document.querySelector<HTMLElement>("[data-np-media-tiles]")!;
    tiles.style.padding = "2px";
    let width = 1599;
    tiles.getBoundingClientRect = () => new DOMRect(0, 0, width, 0);
    const columns = () => tiles.style.getPropertyValue("grid-template-columns");
    library.init();
    expect(columns()).toBe("repeat(11, minmax(0, 1fr))");
    expect(observers[0]!.observe).toHaveBeenCalledWith(tiles);

    width = 0;
    tiles.style.removeProperty("grid-template-columns");
    observers[0]!.resize();
    expect(columns()).toBe("");
    width = 2050;
    observers[0]!.resize();
    expect(columns()).toBe("repeat(12, minmax(0, 1fr))");
    width = 227;
    vi.stubGlobal("innerWidth", 640);
    window.dispatchEvent(new Event("resize"));
    expect(columns()).toBe("repeat(1, minmax(0, 1fr))");
    vi.stubGlobal("innerWidth", 639);
    window.dispatchEvent(new Event("resize"));
    expect(columns()).toBe("repeat(2, minmax(0, 1fr))");

    library.init();
    expect(observers[0]!.disconnect).toHaveBeenCalledTimes(1);
    expect(observers[1]!.observe).toHaveBeenCalledWith(tiles);
    document.body.innerHTML = `<ul class="np-media-grid" data-np-media-tiles></ul>`;
    library.init();
    expect(observers[1]!.disconnect).toHaveBeenCalledTimes(1);
    expect(observers).toHaveLength(2);
    expect(document.querySelector<HTMLElement>("[data-np-media-tiles]")!.style.gridTemplateColumns).toBe("");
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

  it("「全部日期」下拉改了就地刷新，m 进地址", async () => {
    document.body.innerHTML = grid().replace(
      `<select id="np-filter-mime"`,
      `<select id="np-filter-date" name="m" data-np-autosubmit><option value="0">全部日期</option><option value="202610">2026 年 10 月</option></select><select id="np-filter-mime"`,
    );
    library.init();
    const date = document.getElementById("np-filter-date") as HTMLSelectElement;
    // 和类型下拉一样：不再整页提交
    expect(date.hasAttribute("data-np-autosubmit")).toBe(false);
    const fetchMock = vi.fn(() => Promise.resolve(new Response("<html><body></body></html>", { status: 200 })));
    vi.stubGlobal("fetch", fetchMock);
    date.value = "202610";
    date.dispatchEvent(new Event("change", { bubbles: true }));
    await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
    expect(String((fetchMock.mock.calls[0] as unknown[])[0])).toContain("m=202610");
  });
});

describe("查找浮层（附加到已有内容）", () => {
  beforeEach(() => {
    document.body.innerHTML = listWithFind();
    library.init();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it("行里的「现在附加到文章或页面」就地开浮层、记下这一项、取回候选", async () => {
    const fetchMock = vi.fn(() => Promise.resolve(foundResponse()));
    vi.stubGlobal("fetch", fetchMock);
    const link = document.querySelector("[data-np-media-attach='7']")!;
    expect(click(link).defaultPrevented).toBe(true);
    const box = document.querySelector<HTMLElement>("[data-np-media-find]")!;
    expect(box.hidden).toBe(false);
    expect(document.querySelector<HTMLInputElement>("[data-np-media-affected]")!.value).toBe("7");
    await vi.waitFor(() => expect(document.querySelectorAll("[data-np-media-found]").length).toBe(1));
    expect(String((fetchMock.mock.calls[0] as unknown[])[0])).toContain("/admin/_actions/media/find-posts?ps=");

    // 点整行就选中那一行；选了才让「选择」提交
    const row = document.querySelector<HTMLElement>("[data-np-media-found]")!;
    const submit = document.querySelector("[data-np-media-find-submit]")!;
    expect(click(submit).defaultPrevented).toBe(true);
    click(row);
    expect(document.querySelector<HTMLInputElement>("input[name='found_post_id']")!.checked).toBe(true);
    expect(click(submit).defaultPrevented).toBe(false);

    // Esc 关掉，结果清空
    document.body.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }));
    expect(box.hidden).toBe(true);
    expect(document.querySelectorAll("[data-np-media-found]").length).toBe(0);
  });

  it("批量「附加」点「应用」时开浮层，带上勾中的几项", async () => {
    const fetchMock = vi.fn(() => Promise.resolve(foundResponse()));
    vi.stubGlobal("fetch", fetchMock);
    (document.getElementById("np-bulk-action") as HTMLSelectElement).value = "attach";
    for (const box of document.querySelectorAll<HTMLInputElement>("input[name='ids']")) {
      box.checked = true;
    }

    expect(click(document.querySelector("[data-np-bulk-apply]")!).defaultPrevented).toBe(true);
    expect(document.querySelector<HTMLInputElement>("[data-np-media-affected]")!.value).toBe("7,8");
    expect(document.querySelector<HTMLElement>("[data-np-media-find]")!.hidden).toBe(false);
    await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
  });
});

it("音频艺术家与专辑改动只发送对应 PATCH，详情移除后忽略迟到错误", async () => {
  document.head.innerHTML = '<meta name="np-csrf" content="token">';
  document.body.innerHTML = `${grid()}<div data-np-media-detail><div data-np-media-modal data-np-media-id="7"><input data-np-media-field="artist" value="歌手"><input data-np-media-field="album" value="专辑"><span data-np-media-status><span class="np-spinner" hidden></span><span class="pg-media__saved" hidden></span></span></div></div>`;
  library.init();
  const fetchMock = vi.fn(() => Promise.resolve(new Response(null, { status: 204 })));
  vi.stubGlobal("fetch", fetchMock);
  const artist = document.querySelector<HTMLInputElement>('[data-np-media-field="artist"]')!;
  const album = document.querySelector<HTMLInputElement>('[data-np-media-field="album"]')!;
  let completeFirst!: (response: Response) => void;
  let serverArtist = "歌手";
  fetchMock.mockImplementationOnce(() => new Promise<Response>((done) => { completeFirst = done; }).then((response) => { serverArtist = "中间歌手"; return response; }));
  fetchMock.mockImplementationOnce((...args: unknown[]) => {
    const options = args[1] as RequestInit;
    serverArtist = (JSON.parse(String(options.body)) as { artist: string }).artist;
    return Promise.resolve(new Response(null, { status: 204 }));
  });
  artist.value = "中间歌手";
  artist.dispatchEvent(new Event("change", { bubbles: true }));
  artist.value = "新歌手";
  artist.dispatchEvent(new Event("change", { bubbles: true }));
  expect(fetchMock).toHaveBeenCalledTimes(1);
  completeFirst(new Response(null, { status: 204 }));
  await vi.waitFor(() => expect(serverArtist).toBe("新歌手"));
  expect(artist.value).toBe(serverArtist);
  expect(artist.dataset["npSaved"]).toBe(serverArtist);
  album.value = "";
  album.dispatchEvent(new Event("change", { bubbles: true }));
  await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(3));
  expect(fetchMock.mock.calls.map((call) => {
    const [url, options] = call as unknown as [string, RequestInit];
    expect(url).toBe("/api/v1/media/7");
    expect(options.method).toBe("PATCH");
    return JSON.parse(String(options.body));
  })).toEqual([{ artist: "中间歌手" }, { artist: "新歌手" }, { album: "" }]);
  let reject!: (error: Error) => void;
  fetchMock.mockImplementationOnce(() => new Promise<Response>((_resolve, fail) => { reject = fail; }));
  artist.value = "迟到";
  artist.dispatchEvent(new Event("change", { bubbles: true }));
  await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(4));
  album.value = "不应发送";
  album.dispatchEvent(new Event("change", { bubbles: true }));
  document.querySelector("[data-np-media-detail]")!.remove();
  reject(new Error("迟到失败"));
  await Promise.resolve();
  await Promise.resolve();
  expect(document.body.textContent).not.toContain("迟到失败");
  await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(4));
  vi.unstubAllGlobals();
});

it("附件评论开关仅在勾选状态改变时排队发送布尔值", async () => {
  document.head.innerHTML = '<meta name="np-csrf" content="token">';
  document.body.innerHTML = `${grid()}
    <div data-np-media-detail><div data-np-media-modal data-np-media-id="7">
      <label><input type="checkbox" data-np-media-field="commentsOpen" value="open" checked>允许评论</label>
      <span data-np-media-status><span class="np-spinner" hidden></span><span class="pg-media__saved" hidden></span></span>
    </div></div>`;
  library.init();
  const checkbox = document.querySelector<HTMLInputElement>('[data-np-media-field="commentsOpen"]')!;
  const saved = document.querySelector<HTMLElement>(".pg-media__saved")!;
  let completeFirst!: (response: Response) => void;
  const fetchMock = vi.fn<(url: string, options: RequestInit) => Promise<Response>>()
    .mockImplementationOnce(() => new Promise<Response>((done) => { completeFirst = done; }))
    .mockResolvedValue(new Response(null, { status: 204 }));
  vi.stubGlobal("fetch", fetchMock);

  try {
    checkbox.focus();
    checkbox.dispatchEvent(new Event("change", { bubbles: true }));
    expect(fetchMock).not.toHaveBeenCalled();
    checkbox.click();
    checkbox.click();
    checkbox.dispatchEvent(new Event("change", { bubbles: true }));
    expect(fetchMock).toHaveBeenCalledTimes(1);
    completeFirst(new Response(null, { status: 204 }));

    await vi.waitFor(() => expect(saved.hidden).toBe(false));
    expect(fetchMock.mock.calls.map(([url, options]) => {
      expect(url).toBe("/api/v1/media/7");
      expect(options.method).toBe("PATCH");
      return JSON.parse(String(options.body));
    })).toEqual([{ commentsOpen: false }, { commentsOpen: true }]);
    expect(checkbox.checked).toBe(true);
    expect(document.activeElement).toBe(checkbox);
  } finally {
    vi.unstubAllGlobals();
  }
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


it("库详情原始播放器在替换、关闭、删除前释放，迟到详情响应不能重开窗口", async () => {
  vi.spyOn(HTMLMediaElement.prototype, "pause").mockImplementation(() => {});
  vi.spyOn(HTMLMediaElement.prototype, "load").mockImplementation(() => {});
  const detail = (id: number, kind: "audio" | "video"): string => `<div data-np-media-detail><div data-np-media-modal data-np-media-id="${String(id)}"><div class="pg-media__frame"><button data-np-media-close>关闭</button><button data-np-media-delete>删除</button><a href="?media=2" data-np-media-nav="next">下一项</a><div class="wp-media-wrapper"><${kind} controls preload="${kind === "audio" ? "none" : "metadata"}" data-np-media-player><source src="/file.${kind === "audio" ? "mp3" : "mp4"}" type="${kind === "audio" ? "audio/mpeg" : "video/mp4"}"></${kind}></div></div></div></div>`;
  document.body.innerHTML = grid() + detail(1, "audio");
  history.replaceState(null, "", "/admin/media?media=1");
  library.init();
  const first = document.querySelector("audio")!;
  await vi.waitFor(() => expect(nativePlayers.create).toHaveBeenCalledWith(first));
  const firstPlayer = nativePlayers.create.mock.results.at(-1)!.value;
  vi.stubGlobal("fetch", vi.fn(() => Promise.resolve(new Response(detail(2, "video")))));
  click(document.querySelector("a[data-np-media-nav='next']")!);
  await vi.waitFor(() => expect(document.querySelector("video")).not.toBeNull());
  expect(firstPlayer.pause).toHaveBeenCalledTimes(1);
  expect(firstPlayer.remove).toHaveBeenCalledTimes(1);
  expect(first.querySelector("source")!.hasAttribute("src")).toBe(false);
  const movie = document.querySelector("video")!;
  await vi.waitFor(() => expect(nativePlayers.create).toHaveBeenCalledWith(movie));
  let complete!: (response: Response) => void;
  vi.mocked(fetch).mockImplementationOnce(() => new Promise<Response>((done) => { complete = done; }));
  click(document.querySelector("[data-np-media-grid] [data-np-media-id='3']")!);
  click(document.querySelector("[data-np-media-close]")!);
  expect(movie.querySelector("source")!.hasAttribute("src")).toBe(false);
  complete(new Response(detail(3, "audio")));
  await new Promise((done) => setTimeout(done, 0));
  expect(document.querySelector("[data-np-media-modal]")).toBeNull();
  expect(location.search).not.toContain("media=");
  vi.mocked(fetch).mockResolvedValueOnce(new Response(detail(3, "audio")));
  click(document.querySelector("[data-np-media-grid] [data-np-media-id='3']")!);
  await vi.waitFor(() => expect(document.querySelector("audio")).not.toBeNull());
  const deleted = document.querySelector("audio")!;
  vi.mocked(fetch).mockResolvedValueOnce(new Response(null, { status: 204 }));
  click(document.querySelector("[data-np-media-delete]")!);
  await vi.waitFor(() => expect(document.querySelector("[data-np-media-modal]")).toBeNull());
  expect(deleted.querySelector("source")!.hasAttribute("src")).toBe(false);
  expect(document.querySelector("[data-np-media-grid] [data-np-media-id='3']")).toBeNull();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

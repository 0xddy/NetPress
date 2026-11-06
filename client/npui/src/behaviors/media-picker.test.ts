// 媒体窗口的「附件显示设置」（照 WordPress 的 AttachmentDisplay）：缺省从 /media/defaults 与 localStorage 来、
// 改了就记住、链接到 custom 才出网址框、交回去的选择带上面板的四项、窗口里上传带「上传至」。
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { init, pickMedia, sizeChoices, toItem, type Item, type MediaChoice } from "./media-picker";

const nativePlayers = vi.hoisted(() => ({ create: vi.fn(() => ({ pause: vi.fn(), remove: vi.fn() })) }));
vi.mock("../media/native-player", () => ({ createNativeMediaPlayer: nativePlayers.create }));

const DEFAULTS = {
  align: "none",
  link: "none",
  size: "medium",
  sizes: [
    { name: "thumbnail", label: "缩略图", width: 150, height: 150, crop: true },
    { name: "medium", label: "中等", width: 300, height: 300, crop: false },
    { name: "large", label: "大", width: 1024, height: 1024, crop: false },
  ],
};

const IMAGE = {
  id: 7,
  url: "/media/2026/10/cover.webp",
  title: "云海",
  alt: "云海",
  caption: "山顶的云海",
  description: "拍摄于山顶的附件描述",
  fileName: "cover.webp",
  mimeType: "image/webp",
  size: 40960,
  width: 1600,
  height: 900,
  createdAt: "2026-10-26T08:00:00+08:00",
  link: "/attachment/cover",
  variants: {
    thumbnail: { url: "/media/2026/10/cover-150x150.webp", width: 150, height: 150 },
    medium: { url: "/media/2026/10/cover-300x169.webp", width: 300, height: 169 },
  },
};

const DOC = { ...IMAGE, id: 9, url: "/media/2026/10/note.pdf", fileName: "note.pdf", mimeType: "application/pdf", width: null, height: null, variants: {} };

/** 列表与 defaults 的假响应。 */
function respond(body: unknown, headers: Record<string, string> = {}): Response {
  return {
    ok: true,
    status: 200,
    headers: { get: (name: string) => headers[name] ?? null },
    json: () => Promise.resolve(body),
  } as unknown as Response;
}

let listed: unknown[] = [IMAGE];

function stubFetch(totalPages = 1): void {
  globalThis.fetch = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    if (url === "/api/v1/media/7/description" && init?.method === "PUT") {
      const body = JSON.parse(String(init.body)) as { description: string };
      listed = listed.map((item) => ({ ...(item as typeof IMAGE), description: body.description }));
      return Promise.resolve({ ...respond(null), status: 204 });
    }
    if (url.startsWith("/api/v1/media/defaults")) {
      return Promise.resolve(respond(DEFAULTS));
    }

    if (url === "/api/v1/media/months") {
      return Promise.resolve(respond([{ year: 2026, month: 10, count: 2 }, { year: 2026, month: 3, count: 1 }]));
    }

    if (url.startsWith("/api/v1/media?")) {
      return Promise.resolve(respond({ items: listed }, { "X-Total-Count": String(listed.length), "X-Total-Pages": String(totalPages) }));
    }

    return Promise.resolve(respond(null));
  }) as unknown as typeof fetch;
}

/** 让挂着的 Promise 都跑完（取列表、取 defaults 各一轮）。 */
async function settle(): Promise<void> {
  for (let round = 0; round < 16; round += 1) {
    await Promise.resolve();
  }
}

function dialog(): HTMLDialogElement {
  return document.querySelector<HTMLDialogElement>("dialog.np-picker")!;
}

function panel(): HTMLElement {
  return dialog().querySelector<HTMLElement>(".np-picker__display")!;
}

function select(id: string): HTMLSelectElement {
  return dialog().querySelector<HTMLSelectElement>(`#${id}`)!;
}

function linkUrl(): HTMLInputElement {
  return dialog().querySelector<HTMLInputElement>("#np-picker-link-url")!;
}

function urlRow(): HTMLElement {
  return linkUrl().closest<HTMLElement>(".np-picker__setting")!;
}

function change(control: HTMLSelectElement, value: string): void {
  control.value = value;
  control.dispatchEvent(new Event("change", { bubbles: true }));
}

/** 打开窗口并选中第一格；包一层是因为 await 会把 Promise<Promise<…>> 拍平。 */
async function open(options: Parameters<typeof pickMedia>[0] = {}): Promise<{ pending: Promise<MediaChoice[] | null> }> {
  const pending = pickMedia({ mime: "image/", ...options });
  await settle();
  dialog().querySelector<HTMLElement>(".np-media-tile")!.click();
  return { pending };
}

beforeEach(() => {
  vi.spyOn(HTMLMediaElement.prototype, "pause").mockImplementation(() => {});
  vi.spyOn(HTMLMediaElement.prototype, "load").mockImplementation(() => {});
  document.head.innerHTML = `<meta name="np-csrf" content="t0ken">`;
  document.body.innerHTML = "";
  // 换掉 body 后缓存的弹窗已经不在页面上：init 把它丢掉，下一次 pickMedia 重新建
  init();
  window.localStorage.clear();
  listed = [IMAGE];
  stubFetch();
  // jsdom 不认 showModal / close
  HTMLDialogElement.prototype.showModal = function showModal(this: HTMLDialogElement): void {
    this.open = true;
  };
  HTMLDialogElement.prototype.close = function close(this: HTMLDialogElement): void {
    this.open = false;
  };
});

afterEach(() => {
  vi.restoreAllMocks();
  vi.useRealTimers();
});

it("音频详情按标题、艺术家、专辑排序，自动保存并携带时长和独立封面，关闭后忽略迟到响应", async () => {
  const artwork = { id: 18, url: "/cover.jpg", alt: "唱片封面", width: 500, height: 500 };
  listed = [{ ...IMAGE, mimeType: "audio/mpeg", artist: "原艺术家", album: "原专辑", durationSeconds: 125.5, artwork: { ...artwork, mimeType: "audio/mpeg" } }];
  const { pending } = await open({ mime: "audio/" });
  const artist = dialog().querySelector<HTMLInputElement>("#np-picker-artist")!;
  const album = dialog().querySelector<HTMLInputElement>("#np-picker-album")!;
  expect(artist.closest<HTMLElement>(".np-picker__setting")!.hidden).toBe(false);
  const controls = [...dialog().querySelectorAll(".np-picker__settings input, .np-picker__settings textarea")].map((input) => input.id);
  expect(controls.indexOf(artist.id)).toBe(controls.indexOf("np-picker-name") + 1);
  expect(controls.indexOf(album.id)).toBe(controls.indexOf(artist.id) + 1);
  expect(dialog().querySelector(".np-picker__facts")!.textContent).toContain("2:06");
  let completeFirst!: (response: Response) => void;
  let serverArtist = "原艺术家";
  vi.mocked(fetch).mockImplementationOnce(() => new Promise<Response>((done) => { completeFirst = done; }).then((response) => { serverArtist = "中间艺术家"; return response; }));
  vi.mocked(fetch).mockImplementationOnce((_url, options) => {
    serverArtist = (JSON.parse(String(options?.body)) as { artist: string }).artist;
    return Promise.resolve(respond(null));
  });
  artist.value = "中间艺术家";
  artist.dispatchEvent(new Event("change", { bubbles: true }));
  artist.value = "新艺术家";
  artist.dispatchEvent(new Event("change", { bubbles: true }));
  expect(vi.mocked(fetch).mock.calls.filter(([, init]) => init?.method === "PATCH")).toHaveLength(1);
  completeFirst(respond(null));
  await settle();
  await settle();
  expect(serverArtist).toBe("新艺术家");
  expect(artist.value).toBe(serverArtist);
  await settle();
  let failAlbum!: (error: Error) => void;
  vi.mocked(fetch).mockImplementationOnce(() => new Promise<Response>((_done, fail) => { failAlbum = fail; }));
  album.value = "失败专辑";
  album.dispatchEvent(new Event("change", { bubbles: true }));
  album.value = "";
  album.dispatchEvent(new Event("change", { bubbles: true }));
  expect(vi.mocked(fetch).mock.calls.filter(([, init]) => init?.method === "PATCH")).toHaveLength(3);
  failAlbum(new Error("首个专辑保存失败"));
  await settle();
  const patches = vi.mocked(fetch).mock.calls.filter(([, init]) => init?.method === "PATCH");
  expect(patches.map(([, init]) => JSON.parse(String(init!.body)))).toEqual([{ artist: "中间艺术家" }, { artist: "新艺术家" }, { album: "失败专辑" }, { album: "" }]);
  dialog().querySelector<HTMLButtonElement>(".np-picker__confirm, .np-btn--primary")!.click();
  expect((await pending)?.[0]).toMatchObject({ artist: "新艺术家", album: "", durationSeconds: 125.5, artwork });
  expect((await Promise.resolve(toItem(listed[0])))?.artwork).not.toHaveProperty("mimeType");
  for (const durationSeconds of [0, -1, NaN, Infinity, "30"]) {
    expect(toItem({ ...IMAGE, durationSeconds, artwork: { id: "18", url: "/bad" } })).toMatchObject({ durationSeconds: undefined, artwork: undefined });
  }
  const next = await open({ mime: "audio/" });
  let resolve!: (response: Response) => void;
  vi.mocked(fetch).mockImplementationOnce(() => new Promise<Response>((done) => { resolve = done; }));
  artist.value = "迟到艺术家";
  artist.dispatchEvent(new Event("change", { bubbles: true }));
  album.value = "不应发送";
  album.dispatchEvent(new Event("change", { bubbles: true }));
  dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
  expect(await next.pending).toBeNull();
  listed = [IMAGE];
  const image = await open();
  resolve(respond(null));
  await settle();
  expect(artist.closest<HTMLElement>(".np-picker__setting")!.hidden).toBe(true);
  expect(dialog().querySelector<HTMLElement>(".np-picker__saved")!.hidden).toBe(true);
  dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
  await image.pending;
  for (const [durationSeconds, formatted] of [[59.6, "1:00"], [3600.2, "1:00:00"]] as const) {
    listed = [{ ...IMAGE, mimeType: "audio/mpeg", durationSeconds }];
    const duration = await open({ mime: "audio/" });
    expect(dialog().querySelector(".np-picker__facts")!.textContent).toContain(formatted);
    dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
    await duration.pending;
  }
  expect(vi.mocked(fetch).mock.calls.filter(([, options]) => String(options?.body).includes("不应发送"))).toHaveLength(0);
});

describe("媒体库日期筛选", () => {
  it("分页后选月份保留搜索和锁定类型，从第一页开始；重新打开回到全部日期", async () => {
    vi.useFakeTimers();
    stubFetch(2);
    const urls = () => vi.mocked(fetch).mock.calls.map(([url]) => String(url));
    const queries = () => urls()
      .filter((url) => url.startsWith("/api/v1/media?"))
      .map((url) => Object.fromEntries(new URL(url, window.location.href).searchParams));
    const first = pickMedia({ mime: "image/" });
    await settle();
    const [uploadTab, libraryTab] = dialog().querySelectorAll<HTMLButtonElement>('[role="tab"]');
    libraryTab!.focus();
    libraryTab!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowLeft", bubbles: true }));
    expect(document.activeElement).toBe(uploadTab);
    expect(libraryTab!.getAttribute("aria-selected")).toBe("true");
    uploadTab!.dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true }));
    expect(document.activeElement).toBe(libraryTab);
    expect(urls()).toContain("/api/v1/media/months");
    const month = select("np-mp-date");
    expect([...month.options].map((option) => option.value)).toEqual(["", "202610", "202603"]);
    expect(month.selectedOptions[0]?.textContent).toBe("全部日期");

    const search = dialog().querySelector<HTMLInputElement>("#np-picker-q")!;
    search.value = "云海";
    search.dispatchEvent(new Event("input", { bubbles: true }));
    await vi.runAllTimersAsync();
    const grid = dialog().querySelector<HTMLElement>(".np-picker__grid")!;
    Object.defineProperty(grid, "clientHeight", { value: 500 });
    Object.defineProperty(grid, "scrollHeight", { value: 2000 });
    grid.scrollTop = 1500;
    grid.dispatchEvent(new Event("scroll"));
    await vi.runAllTimersAsync();
    grid.scrollTop = 0;
    change(month, "202603");
    await settle();
    const filters = { search: "云海", mime: "image/" };
    expect(queries()).toEqual([
      { mime: "image/", page: "1", pageSize: expect.any(String) },
      { ...filters, page: "1", pageSize: expect.any(String) },
      { ...filters, page: "2", pageSize: expect.any(String) },
      { ...filters, month: "202603", page: "1", pageSize: expect.any(String) },
    ]);
    dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
    await first;

    const second = pickMedia({ mime: "image/" });
    await settle();
    expect(select("np-mp-date").value).toBe("");
    expect(queries().at(-1)).toEqual(queries()[0]);
    dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
    await second;
  });
});

describe("封面图片与视频选择", () => {
  it("锁定允许类型贯穿查询、分页、选择与两种上传入口，空浏览器 MIME 按服务端类型判断", async () => {
    vi.useFakeTimers();
    const video = { ...DOC, id: 11, fileName: "cover.mp4", mimeType: "video/mp4" };
    listed = [IMAGE, video, DOC];
    stubFetch(2);
    const queries = () => vi.mocked(fetch).mock.calls
      .map(([url]) => String(url))
      .filter((url) => url.startsWith("/api/v1/media?"))
      .map((url) => new URL(url, window.location.href).searchParams);
    const pending = pickMedia({ mimePrefixes: ["image/", "video/"], multiple: true, attachedTo: 42 });
    await settle();
    expect(select("np-picker-kind").options[0]?.textContent).toBe("所有多媒体项目");
    expect([...select("np-picker-kind").options].map((option) => option.value))
      .toEqual(["", "uploaded", "unattached", "mine"]);
    const file = dialog().querySelector<HTMLInputElement>("input[type='file']")!;
    expect(file.accept).toBe("image/*,video/*");
    expect(dialog().querySelectorAll(".np-media-tile")).toHaveLength(2);

    const search = dialog().querySelector<HTMLInputElement>("#np-picker-q")!;
    search.value = "封面";
    search.dispatchEvent(new Event("input", { bubbles: true }));
    await vi.runAllTimersAsync();
    const grid = dialog().querySelector<HTMLElement>(".np-picker__grid")!;
    Object.defineProperty(grid, "clientHeight", { value: 500 });
    Object.defineProperty(grid, "scrollHeight", { value: 2000 });
    grid.scrollTop = 1500;
    grid.dispatchEvent(new Event("scroll"));
    await vi.runAllTimersAsync();
    expect(queries().map((query) => query.getAll("mime")))
      .toEqual([["image/", "video/"], ["image/", "video/"], ["image/", "video/"]]);
    expect(queries().at(-1)?.get("page")).toBe("2");
    expect(queries().at(-1)?.get("search")).toBe("封面");
    grid.scrollTop = 0;
    change(select("np-picker-kind"), "uploaded");
    await settle();
    expect(queries().at(-1)?.get("attachedTo")).toBe("42");
    change(select("np-mp-date"), "202603");
    await settle();
    change(select("np-picker-kind"), "unattached");
    await settle();
    expect(queries().at(-1)?.get("unattached")).toBe("1");
    expect(queries().at(-1)?.has("attachedTo")).toBe(false);
    change(select("np-picker-kind"), "mine");
    await settle();
    expect(queries().at(-1)?.get("mine")).toBe("1");
    expect(queries().at(-1)?.getAll("mime")).toEqual(["image/", "video/"]);
    expect(queries().at(-1)?.get("search")).toBe("封面");
    expect(queries().at(-1)?.get("month")).toBe("202603");
    expect(queries().at(-1)?.get("page")).toBe("1");
    dialog().querySelector<HTMLElement>('[data-np-picker-id="11"]')!.click();

    const sent: string[] = [];
    class FakeXhr {
      status = 201;
      responseText = "";
      readonly upload = { addEventListener: (): void => {} };
      private readonly handlers = new Map<string, () => void>();
      open(): void {}
      setRequestHeader(): void {}
      addEventListener(type: string, handler: () => void): void { this.handlers.set(type, handler); }
      send(body: FormData): void {
        const name = (body.get("file") as File).name;
        sent.push(name);
        this.responseText = JSON.stringify(name === "unknown.webp" ? { ...IMAGE, id: 17 }
          : name === "upload.mp4" ? { ...video, id: 18 } : DOC);
        this.handlers.get("load")?.();
      }
    }
    vi.stubGlobal("XMLHttpRequest", FakeXhr);
    Object.defineProperty(file, "files", {
      value: [new File(["x"], "blocked.pdf", { type: "application/pdf" }),
        new File(["x"], "unknown.webp"), new File(["x"], "upload.mp4", { type: "video/mp4" }),
        new File(["x"], "unknown.pdf"),
        new File(["x"], "disguised.webp", { type: "image/webp" })], configurable: true,
    });
    file.dispatchEvent(new Event("change", { bubbles: true }));
    await settle();
    const drop = new Event("drop", { bubbles: true, cancelable: true });
    Object.defineProperty(drop, "dataTransfer", {
      value: { types: ["Files"], files: [new File(["x"], "dropped.pdf", { type: "application/pdf" })] },
    });
    dialog().dispatchEvent(drop);
    await settle();
    expect(sent).toEqual(["unknown.webp", "upload.mp4", "unknown.pdf", "disguised.webp"]);
    expect(dialog().querySelector('[data-np-picker-id="9"]')).toBeNull();
    dialog().querySelector<HTMLButtonElement>(".np-btn--primary")!.click();
    expect((await pending)?.map((choice) => choice.id)).toEqual([11, 17, 18]);

    const imageOnly = pickMedia({ mime: "image/" });
    await settle();
    expect(file.accept).toBe("image/*");
    expect([...select("np-picker-kind").options].map((option) => option.value))
      .toEqual(["image/", "unattached", "mine"]);
    expect(queries().at(-1)?.getAll("mime")).toEqual(["image/"]);
    expect(dialog().querySelectorAll(".np-media-tile")).toHaveLength(1);
    dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
    await imageOnly;
    vi.unstubAllGlobals();
  });
});

describe("附件显示设置", () => {
  it("缺省来自站点设置，没选中时整块不出", async () => {
    const pending = pickMedia({ mime: "image/" });
    await settle();
    expect(panel().hidden).toBe(true);

    dialog().querySelector<HTMLElement>(".np-media-tile")!.click();
    expect(panel().hidden).toBe(false);
    expect(panel().querySelector("h2")?.textContent).toBe("附件显示设置");
    expect(select("np-picker-align").value).toBe("none");
    expect(select("np-picker-link").value).toBe("none");
    expect(select("np-picker-size").value).toBe("medium");
    // 链接到「无」：网址框藏着
    expect(urlRow().hidden).toBe(true);

    const description = dialog().querySelector<HTMLTextAreaElement>("#np-picker-description")!;
    const caption = dialog().querySelector<HTMLTextAreaElement>("#np-picker-cap")!;
    const title = dialog().querySelector<HTMLInputElement>("#np-picker-name")!;
    title.value = "更新后的图片标题";
    title.dispatchEvent(new Event("change", { bubbles: true }));
    await settle();
    expect(fetch).toHaveBeenCalledWith("/api/v1/media/7", expect.objectContaining({ method: "PATCH", body: JSON.stringify({ title: title.value }) }));
    expect(dialog().querySelector(".np-media-tile")!.getAttribute("aria-label")).toBe(title.value);
    expect(description.value).toBe(IMAGE.description);
    expect(caption.value).toBe(IMAGE.caption);
    const savedDescription = '<p>独立的附件描述 & "引号"</p>';
    description.value = savedDescription;
    description.dispatchEvent(new Event("change", { bubbles: true }));
    await settle();
    expect(fetch).toHaveBeenCalledWith(
      "/api/v1/media/7/description",
      expect.objectContaining({
        method: "PUT",
        body: JSON.stringify({ description: savedDescription }),
      }),
    );
    expect(caption.value).toBe(IMAGE.caption);
    // 切换选择保留本地模型，重新打开则从服务端准确回显。
    dialog().querySelector<HTMLElement>(".np-media-tile")!.click();
    dialog().querySelector<HTMLElement>(".np-media-tile")!.click();
    expect(description.value).toBe(savedDescription);
    dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
    await expect(pending).resolves.toBeNull();

    const { pending: reopened } = await open();
    expect(description.value).toBe(savedDescription);
    description.value = "";
    description.dispatchEvent(new Event("change", { bubbles: true }));
    await settle();
    expect(fetch).toHaveBeenCalledWith(
      "/api/v1/media/7/description",
      expect.objectContaining({
        method: "PUT",
        body: JSON.stringify({ description: "" }),
      }),
    );
    expect(caption.value).toBe(IMAGE.caption);
    dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
    await reopened;
    const { pending: cleared } = await open();
    expect(description.value).toBe("");
    dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
    await cleared;
  });

  it("只列这张图真有的派生档，最后是全尺寸", async () => {
    const { pending } = await open();
    const labels = [...select("np-picker-size").options].map((option) => `${option.value}|${option.textContent ?? ""}`);
    expect(labels).toEqual([
      "thumbnail|缩略图 – 150 × 150",
      "medium|中等 – 300 × 169",
      "full|全尺寸 – 1600 × 900",
    ]);

    dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
    await pending;
  });

  it("改了就记住，下次打开按记住的来", async () => {
    const { pending: first } = await open();
    change(select("np-picker-align"), "left");
    change(select("np-picker-size"), "thumbnail");
    change(select("np-picker-link"), "file");
    dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
    await first;

    expect(window.localStorage.getItem("np-media-align")).toBe("left");
    expect(window.localStorage.getItem("np-media-imgsize")).toBe("thumbnail");
    expect(window.localStorage.getItem("np-media-urlbutton")).toBe("file");

    const { pending: second } = await open();
    expect(select("np-picker-align").value).toBe("left");
    expect(select("np-picker-size").value).toBe("thumbnail");
    expect(select("np-picker-link").value).toBe("file");
    // 链接到「媒体文件」：只读显示文件地址
    expect(urlRow().hidden).toBe(false);
    expect(linkUrl().readOnly).toBe(true);
    expect(linkUrl().value).toBe(IMAGE.url);

    dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
    await second;
  });

  it("自定义 URL 才出可填的网址框，交回去的 linkUrl 是填的那个", async () => {
    const { pending } = await open();
    change(select("np-picker-link"), "custom");
    expect(urlRow().hidden).toBe(false);
    expect(linkUrl().readOnly).toBe(false);
    linkUrl().value = "https://example.com/a";
    linkUrl().dispatchEvent(new Event("input", { bubbles: true }));

    dialog().querySelector<HTMLButtonElement>(".np-picker__confirm, .np-btn--primary")!.click();
    const chosen = await pending;
    expect(chosen).toHaveLength(1);
    expect(chosen?.[0]).toMatchObject({
      id: 7,
      caption: "山顶的云海",
      align: "none",
      link: "custom",
      linkUrl: "https://example.com/a",
      size: "medium",
    });
    expect(chosen?.[0]?.variants["thumbnail"]?.url).toBe("/media/2026/10/cover-150x150.webp");
  });

  it("附件页面：只读显示附件页地址，交回去的 linkUrl 就是它", async () => {
    const { pending } = await open();
    change(select("np-picker-link"), "post");
    expect(urlRow().hidden).toBe(false);
    expect(linkUrl().readOnly).toBe(true);
    expect(linkUrl().value).toBe("/attachment/cover");

    dialog().querySelector<HTMLButtonElement>(".np-picker__confirm, .np-btn--primary")!.click();
    const chosen = await pending;
    expect(chosen?.[0]).toMatchObject({ link: "post", linkUrl: "/attachment/cover" });
  });

  it("记住的那一档这张图没有时退回全尺寸", async () => {
    window.localStorage.setItem("np-media-imgsize", "large");
    const { pending } = await open();
    expect(select("np-picker-size").value).toBe("full");

    dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
    await pending;
  });

  it("非图片不出这一块", async () => {
    listed = [DOC];
    const pending = pickMedia({});
    await settle();
    dialog().querySelector<HTMLElement>(".np-media-tile")!.click();
    expect(panel().hidden).toBe(true);

    dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
    await pending;
  });

  it("窗口里上传带上「上传至」", async () => {
    const sent: FormData[] = [];
    class FakeXhr {
      status = 201;
      responseText = JSON.stringify(IMAGE);
      readonly upload = { addEventListener: (): void => {} };
      private readonly handlers = new Map<string, () => void>();
      open(): void {}
      setRequestHeader(): void {}
      addEventListener(type: string, handler: () => void): void {
        this.handlers.set(type, handler);
      }
      send(body: FormData): void {
        sent.push(body);
        this.handlers.get("load")?.();
      }
    }

    vi.stubGlobal("XMLHttpRequest", FakeXhr);
    const pending = pickMedia({ mime: "image/", attachedTo: 42 });
    await settle();
    const file = dialog().querySelector<HTMLInputElement>("input[type='file']")!;
    Object.defineProperty(file, "files", { value: [new File(["x"], "cover.webp", { type: "image/webp" })], configurable: true });
    file.dispatchEvent(new Event("change", { bubbles: true }));
    await settle();

    expect(sent).toHaveLength(1);
    expect(sent[0]?.get("attachedTo")).toBe("42");

    dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
    await pending;
  });
});

describe("sizeChoices", () => {
  it("没有宽高的图只给「全尺寸」", () => {
    const item: Item = { ...DOC, mimeType: "image/webp" } as Item;
    expect(sizeChoices(item, DEFAULTS.sizes)).toEqual([{ value: "full", label: "全尺寸" }]);
  });
});


it("媒体预览随音频、视频、图片与空选切换，重复选择保留播放，确认和取消都释放资源", async () => {
  const audio = { ...IMAGE, id: 20, url: "/song.mp3", mimeType: "audio/mpeg", title: "歌曲" };
  const video = { ...IMAGE, id: 21, url: "/clip.mp4", mimeType: "video/mp4", title: "短片" };
  listed = [audio, video, IMAGE];
  const pending = pickMedia({ multiple: true });
  await settle();
  const tile = (id: number): HTMLElement => dialog().querySelector(`[data-np-picker-id="${String(id)}"]`)!;
  tile(20).click();
  const first = dialog().querySelector<HTMLAudioElement>("audio")!;
  expect(first.controls).toBe(true);
  expect(first.preload).toBe("none");
  expect(first.querySelector("source")!.getAttribute("src")).toBe(audio.url);
  await vi.waitFor(() => expect(nativePlayers.create).toHaveBeenCalledWith(first));
  const handle = nativePlayers.create.mock.results.at(-1)!.value;
  tile(20).click();
  expect(dialog().querySelector("audio")).toBe(first);
  expect(handle.remove).not.toHaveBeenCalled();
  tile(21).click();
  expect(handle.pause).toHaveBeenCalledTimes(1);
  expect(handle.remove).toHaveBeenCalledTimes(1);
  expect(first.querySelector("source")!.hasAttribute("src")).toBe(false);
  const movie = dialog().querySelector<HTMLVideoElement>("video")!;
  expect(movie.preload).toBe("metadata");
  expect(movie.querySelector("source")!.type).toBe("video/mp4");
  tile(7).click();
  expect(movie.querySelector("source")!.hasAttribute("src")).toBe(false);
  expect(dialog().querySelector(".np-picker__thumb img")).not.toBeNull();
  tile(20).click();
  const cleared = dialog().querySelector("audio")!;
  dialog().querySelector<HTMLButtonElement>(".np-picker__clear")!.click();
  expect(cleared.querySelector("source")!.hasAttribute("src")).toBe(false);
  expect(dialog().querySelector("audio,video")).toBeNull();
  tile(21).click();
  const confirmed = dialog().querySelector("video")!;
  dialog().querySelector<HTMLButtonElement>(".np-picker__foot > .np-btn")!.click();
  expect((await pending)?.map((choice) => choice.id)).toEqual([21]);
  expect(confirmed.querySelector("source")!.hasAttribute("src")).toBe(false);
  const cancelled = pickMedia();
  await settle();
  tile(20).click();
  const closing = dialog().querySelector("audio")!;
  dialog().querySelector<HTMLButtonElement>(".np-picker__close")!.click();
  expect(await cancelled).toBeNull();
  expect(closing.querySelector("source")!.hasAttribute("src")).toBe(false);
});

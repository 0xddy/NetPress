import { afterEach, beforeEach, expect, it, vi } from "vitest";

import { init, open } from "./saved-list-views";

vi.mock("@netpress/i18n", () => ({ __: (key: string) => key }));

function mount(user = "7", list = "content.post", form = true): HTMLDialogElement {
  document.body.innerHTML = `${
    form
      ? `<form class="np-screen-meta__form" action="/admin/_actions/screen-options">
    <input name="list" value="${list}"><input name="__RequestVerificationToken" value="fresh-token">
    <input name="returnUrl" value="/unsafe"><input name="perPage" type="number" value="20" min="1" max="200">
    <input name="columns" value="title"><input name="columns" value="date">
    <input name="show" type="checkbox" value="title" checked><input name="show" type="checkbox" value="date">
    <input name="mode" type="radio" value="list"><input name="mode" type="radio" value="excerpt" checked>
  </form>`
      : ""
  }
  <dialog data-np-saved-list-views data-site="https://site.example/" data-user="${user}" data-list="${list}" data-keys="q status order term.* mode">
    <select data-view-choice></select><button data-view-apply></button><button data-view-delete></button>
    <input data-view-name><button data-view-save></button><p data-view-status></p>
  </dialog>`;
  return document.querySelector("dialog")!;
}

function click(action: string): void {
  document.querySelector<HTMLButtonElement>(`[data-view-${action}]`)!.click();
}

function save(name: string): void {
  document.querySelector<HTMLInputElement>("[data-view-name]")!.value = name;
  click("save");
}

function stored(): {
  name: string;
  query: [string, string][];
  preferences: { perPage: number; hidden: string[]; mode: string };
}[] {
  return JSON.parse(localStorage.getItem(localStorage.key(0)!)!);
}

beforeEach(() => {
  localStorage.clear();
  history.replaceState(
    null,
    "",
    "/admin/content/post?q=hello&status=draft&term.tag=1&term.tag=2&page=3&action=delete&returnUrl=https://evil.example",
  );
  HTMLDialogElement.prototype.showModal = function () {
    this.open = true;
  };
  window.Blazor = { navigateTo: vi.fn() };
  init();
  init();
});

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  delete window.Blazor;
  document.body.replaceChildren();
});

it("本机内容列表视图保留已应用查询和偏好，同名更新并按当前表单安全恢复", async () => {
  const dialog = mount();
  open(dialog);
  document.querySelector<HTMLInputElement>("[name='perPage']")!.value = "99";
  save("  Ｍy   view  ");
  expect(stored()).toEqual([
    {
      name: "My view",
      query: [
        ["q", "hello"],
        ["status", "draft"],
        ["term.tag", "1"],
        ["term.tag", "2"],
      ],
      preferences: { perPage: 20, hidden: ["date"], mode: "excerpt" },
    },
  ]);
  expect(localStorage.getItem(localStorage.key(0)!)!).not.toContain("token");
  history.replaceState(null, "", "/admin/content/post?status=published");
  save("My view");
  expect(stored()).toHaveLength(1);
  expect(stored()[0]!.query).toEqual([["status", "published"]]);
  // 旧列不会提交，当前新增列默认显示，防伪令牌从当前页面取。
  document.querySelector<HTMLInputElement>("[name='columns'][value='date']")!.value = "author";
  const fetcher = vi.fn().mockResolvedValue(new Response(null, { status: 204 }));
  vi.stubGlobal("fetch", fetcher);
  click("apply");
  await vi.waitFor(() => expect(window.Blazor!.navigateTo).toHaveBeenCalledOnce());
  const data = fetcher.mock.calls[0]![1].body as FormData;
  expect(data.getAll("columns")).toEqual(["title", "author"]);
  expect(data.getAll("show")).toEqual(["title", "author"]);
  expect(data.get("__RequestVerificationToken")).toBe("fresh-token");
  expect(data.get("returnUrl")).toBeNull();
  expect(data.get("ajax")).toBe("1");
  expect(data.get("mode")).toBe("excerpt");
  expect(window.Blazor!.navigateTo).toHaveBeenCalledWith(
    `${location.origin}/admin/content/post?status=published`,
  );
  click("delete");
  expect(stored()).toEqual([]);
});

it("增强导航后账号、站点、资源及路径各自隔离，原生选择更新名字", () => {
  open(mount());
  save("first");
  save("second");
  const choice = document.querySelector<HTMLSelectElement>("[data-view-choice]")!;
  choice.value = "first";
  choice.dispatchEvent(new Event("change", { bubbles: true }));
  expect(document.querySelector<HTMLInputElement>("[data-view-name]")!.value).toBe("first");
  for (const [user, list, path, site] of [
    ["8", "content.post", "/admin/content/post", "https://site.example/"],
    ["7", "users", "/admin/content/post", "https://site.example/"],
    ["7", "content.post", "/admin/content/page", "https://site.example/"],
    ["7", "content.post", "/admin/content/post", "https://other.example/"],
  ]) {
    history.replaceState(null, "", path!);
    const dialog = mount(user, list);
    dialog.dataset["site"] = site;
    init();
    open(dialog);
    expect(dialog.querySelector("select")!.options).toHaveLength(0);
  }
});

it("媒体无屏幕选项表单时直接恢复布局和白名单 GET，不发 POST", () => {
  history.replaceState(null, "", "/admin/media?mode=grid&q=image&page=4");
  open(mount("7", "media", false));
  save("grid");
  const fetcher = vi.fn();
  vi.stubGlobal("fetch", fetcher);
  click("apply");
  expect(fetcher).not.toHaveBeenCalled();
  expect(window.Blazor!.navigateTo).toHaveBeenCalledWith(
    `${location.origin}/admin/media?mode=grid&q=image`,
  );
});

it("审计动作是允许的筛选；坏条目隔离且可用新保存恢复坏 JSON，写入失败仍保留原记录", () => {
  history.replaceState(null, "", "/admin/audit?action=login&page=4");
  const dialog = mount("7", "audit", false);
  dialog.dataset["keys"] = "q action";
  open(dialog);
  save("audit");
  expect(stored()[0]!.query).toEqual([["action", "login"]]);
  const storageKey = localStorage.key(0)!;
  localStorage.setItem(storageKey, JSON.stringify([...stored(), { name: "broken" }]));
  open(dialog);
  expect(dialog.querySelector("select")!.options).toHaveLength(1);
  expect(dialog.querySelector("[data-view-status]")!.textContent).toBe("SavedViews.InvalidData");
  save("another");
  expect(stored().map((view) => view.name)).toEqual(["audit", "another"]);
  localStorage.setItem(storageKey, "{broken");
  open(dialog);
  save("recovered");
  expect(stored().map((view) => view.name)).toEqual(["recovered"]);
  vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
    throw new Error("quota");
  });
  save("new");
  expect(dialog.querySelector("[data-view-status]")!.textContent).toBe(
    "SavedViews.StorageUnavailable",
  );
  expect(stored().map((view) => view.name)).toEqual(["recovered"]);
});

it("坏记录和禁用存储显示状态，失败请求不导航，过期页面也不导航", async () => {
  let dialog = mount();
  open(dialog);
  save(" ");
  expect(dialog.querySelector("[data-view-status]")!.textContent).toBe("SavedViews.InvalidName");
  save("safe");
  const storageKey = localStorage.key(0)!;
  const raw = localStorage.getItem(storageKey)!;
  localStorage.setItem(storageKey, "{broken");
  open(dialog);
  expect(dialog.querySelector("[data-view-status]")!.textContent).toBe("SavedViews.InvalidData");
  localStorage.setItem(storageKey, raw);
  open(dialog);
  vi.stubGlobal("fetch", vi.fn().mockResolvedValue(new Response(null, { status: 500 })));
  click("apply");
  await vi.waitFor(() =>
    expect(dialog.querySelector("[data-view-status]")!.textContent).toBe("SavedViews.ApplyFailed"),
  );
  expect(window.Blazor!.navigateTo).not.toHaveBeenCalled();
  let resolve!: (response: Response) => void;
  vi.stubGlobal(
    "fetch",
    vi.fn().mockReturnValue(
      new Promise<Response>((done) => {
        resolve = done;
      }),
    ),
  );
  click("apply");
  dialog = mount("8");
  open(dialog);
  resolve(new Response(null, { status: 204 }));
  await Promise.resolve();
  expect(window.Blazor!.navigateTo).not.toHaveBeenCalled();
  vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => {
    throw new Error("disabled");
  });
  open(dialog);
  expect(dialog.querySelector("[data-view-status]")!.textContent).toBe(
    "SavedViews.StorageUnavailable",
  );
});

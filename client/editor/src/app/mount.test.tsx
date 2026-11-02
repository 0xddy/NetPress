import { act } from "preact/test-utils";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { toggleBlockHtml } from "../canvas/inline-html";
import type { MountContext } from "../context";
import { CORE_BLOCKS } from "../schema/definitions";
import { openPreview, publish, saveDraft, switchEditorMode } from "./actions";
import type { EditorPageData } from "./data";
import { startApp, type MountedApp } from "./mount";
import { emptyPost } from "./post";
import { separatorGlobals } from "./separator-global";

const context: MountContext = {
  apiBase: "/api/v1",
  csrf: { header: "X-Csrf", token: "token" },
  user: { id: 1, name: "作者", capabilities: [] },
  locale: "zh-CN",
  page: { url: "/admin/content/posts/7", title: "编辑", pluginId: "netpress" },
};
const data: EditorPageData = {
  type: { name: "posts", label: "文章", icon: "posts", supports: ["body"] },
  contentId: 7,
  can: { publish: true, delete: true, editOthers: true, unfilteredHtml: true },
  taxonomies: [],
  templates: [],
  authors: [],
  site: {
    name: "测试站",
    url: "http://np.test",
    dateFormat: "yyyy-MM-dd",
    timeFormat: "HH:mm",
    timeZone: "Asia/Shanghai",
    weekStart: 1,
  },
  urls: {
    list: "/admin/content/posts",
    new: "/admin/content/posts/new",
    edit: "/admin/content/posts/{id}",
    classic: null,
    revisions: null,
    patterns: null,
  },
  newerAutosave: null,
  metaBoxes: null,
};
let mounted: MountedApp;
let host: HTMLElement;
let input: HTMLTextAreaElement;
let requests: { url: string; body: Record<string, unknown> }[];

beforeEach(async () => {
  vi.useFakeTimers();
  vi.stubGlobal("matchMedia", (query: string) => ({
    matches: query.includes("prefers-reduced-motion"),
    addEventListener() {},
    removeEventListener() {},
  }));
  requests = [];
  vi.stubGlobal(
    "fetch",
    vi.fn<typeof fetch>(async (url, init) => {
      if (!init?.method || init.method === "GET")
        return new Response("{}", { headers: { "Content-Type": "application/json" } });
      const body = JSON.parse(String(init.body)) as Record<string, unknown>;
      requests.push({ url: String(url), body });
      return new Response(JSON.stringify({ ...emptyPost("posts"), id: 7, ...body }), {
        headers: { "Content-Type": "application/json" },
      });
    }),
  );
  host = document.createElement("div");
  document.body.append(host);
  await act(async () => {
    mounted = startApp(host, context, data, CORE_BLOCKS, {
      ...emptyPost("posts"),
      id: 7,
      body: { v: 1, blocks: [{ id: "a", type: "core/paragraph", attrs: { text: "原文" } }] },
    });
  });
  await act(async () => {
    const { view, codec } = mounted.services.store.canvas;
    toggleBlockHtml(view, codec, "a");
    await vi.advanceTimersByTimeAsync(0);
  });
  input = host.querySelector<HTMLTextAreaElement>("[data-np-html-for] textarea")!;
});

afterEach(() => {
  act(() => mounted?.destroy());
  host?.remove();
  window.localStorage.clear();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

function enter(source: string) {
  act(() => {
    input.value = source;
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
}

it("全局样式按实体待保存：取消不写入、分开勾选、失败阻止文章写入并可重试撤销", async () => {
  const app = mounted.services;
  const globals = separatorGlobals(app.store);
  const originalFetch = vi.mocked(fetch).getMockImplementation()!;
  let failStyles = true;
  vi.mocked(fetch).mockImplementation(async (url, init) => {
    if (String(url).endsWith("/separator-styles")) {
      if (init?.method === "PATCH") {
        requests.push({ url: String(url), body: JSON.parse(String(init.body)) });
        if (failStyles) return new Response("{}", { status: 409 });
      }
      return new Response(JSON.stringify({ theme: "test", version: 1, values: {} }));
    }
    return originalFetch(url, init);
  });
  await act(async () => {
    app.store.canvas.setTree({
      v: 1,
      blocks: [{ id: "sep", type: "core/separator", attrs: { customBackgroundColor: "#ff0000" } }],
    });
    app.post.markBodyChanged();
    const rows = await globals.review(app.store.state.doc.firstChild!);
    expect(globals.apply("sep", rows)).toBe(true);
  });
  expect(host.querySelector(".npe-header__publish")?.textContent).toBe("保存");
  expect(requests).toHaveLength(0);
  const open = async () => {
    await act(async () => {
      document.dispatchEvent(
        new KeyboardEvent("keydown", { key: "s", ctrlKey: true, bubbles: true }),
      );
    });
    expect(app.ui.get().publishPanel).toBe("save");
  };
  const saveButton = () =>
    host.querySelector<HTMLButtonElement>(
      ".npe-site-changes .npe-publish-panel__header-publish button",
    )!;
  const checkboxes = () =>
    Array.from(host.querySelectorAll<HTMLInputElement>(".npe-site-changes input[type=checkbox]"));
  await open();
  act(() =>
    host
      .querySelector<HTMLButtonElement>(
        ".npe-site-changes .npe-publish-panel__header-cancel button",
      )!
      .click(),
  );
  expect(requests).toHaveLength(0);
  expect(globals.pending).toBe(true);
  await open();
  act(() => {
    checkboxes()[0]!.click();
    checkboxes()[1]!.click();
  });
  expect(saveButton().disabled).toBe(true);
  act(() => checkboxes()[1]!.click());
  await act(async () => {
    saveButton().click();
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(requests).toHaveLength(1);
  expect(requests[0]!.url).not.toContain("separator-styles");
  expect(globals.pending).toBe(true);
  expect(app.post.isDirty()).toBe(false);
  const leave = new Event("beforeunload", { cancelable: true });
  window.dispatchEvent(leave);
  expect(leave.defaultPrevented).toBe(true);
  act(() => app.post.edit({ title: "待保存文章" }));
  await open();
  await act(async () => {
    saveButton().click();
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(requests).toHaveLength(2);
  expect(requests[1]!.url).toContain("separator-styles");
  expect(host.querySelector(".npe-site-changes [role=alert]")).not.toBeNull();
  expect(checkboxes()).toHaveLength(2);
  expect(app.post.isDirty()).toBe(true);
  failStyles = false;
  await act(async () => {
    saveButton().click();
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(requests.slice(2).map((request) => request.url)).toEqual([
    "/api/v1/admin/themes/active/separator-styles",
    "/api/v1/content/posts/7",
  ]);
  expect(globals.pending).toBe(false);
  expect(app.post.isDirty()).toBe(false);
  expect(app.ui.get().publishPanel).toBeNull();
  await act(async () => {
    app.store.canvas.view.dispatch(
      app.store.state.tr.setNodeAttribute(0, "customBackgroundColor", "#00ff00"),
    );
    const rows = await globals.review(app.store.state.doc.firstChild!);
    expect(globals.apply("sep", rows)).toBe(true);
  });
  expect(globals.pending).toBe(true);
  const count = requests.length;
  act(() => host.querySelector<HTMLButtonElement>("button.npe-c-snackbar__action")!.click());
  expect(globals.pending).toBe(false);
  expect(app.store.state.doc.firstChild!.attrs.customBackgroundColor).toBe("#00ff00");
  expect(requests).toHaveLength(count);
  await act(async () => {
    const rows = await globals.review(app.store.state.doc.firstChild!);
    expect(globals.apply("sep", rows)).toBe(true);
  });
  await open();
  act(() => checkboxes()[1]!.click());
  await act(async () => {
    saveButton().click();
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(requests).toHaveLength(count + 1);
  expect(requests.at(-1)!.url).toContain("separator-styles");
  expect(globals.pending).toBe(false);
  expect(app.post.isDirty()).toBe(true);
});

it("源码草稿纳入保存状态、快捷键、离开确认和各显式动作的共同门禁", async () => {
  const app = mounted.services;
  await act(async () => {
    await saveDraft(app);
  });
  expect(host.querySelector(".npe-saved-state.is-saved")).not.toBeNull();
  enter("<p>修改后</p>");
  expect(app.post.isDirty()).toBe(true);
  expect(host.querySelector(".npe-saved-state.is-saved")).toBeNull();
  await act(async () => {
    input.dispatchEvent(new KeyboardEvent("keydown", { key: "s", ctrlKey: true, bubbles: true }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(requests.at(-1)?.body.body).toMatchObject({ blocks: [{ attrs: { text: "修改后" } }] });
  expect(app.post.isDirty()).toBe(false);

  enter("<script>不可表示</script>");
  const count = requests.length;
  const popup = vi.spyOn(window, "open").mockReturnValue(null);
  await act(async () => {
    expect(await app.post.save("draft")).toEqual({ ok: false });
    expect(await publish(app)).toBe(false);
    openPreview(app);
    switchEditorMode(app, "code");
  });
  expect(requests).toHaveLength(count);
  expect(popup).not.toHaveBeenCalled();
  expect(app.ui.get().mode).toBe("visual");
  expect(document.activeElement).toBe(input);
  const leave = new Event("beforeunload", { cancelable: true });
  window.dispatchEvent(leave);
  expect(leave.defaultPrevented).toBe(true);

  enter("<p>合成内容</p>");
  act(() => {
    input.dispatchEvent(new CompositionEvent("compositionstart", { bubbles: true }));
  });
  expect((await app.post.save("draft")).ok).toBe(false);
  expect(requests).toHaveLength(count);
  act(() => {
    input.dispatchEvent(new CompositionEvent("compositionend", { bubbles: true }));
  });
  await act(async () => {
    switchEditorMode(app, "code");
  });
  expect(app.ui.get().mode).toBe("code");
  expect(app.store.canvas.getTree().blocks[0]?.attrs).toMatchObject({ text: "合成内容" });
});

it("后台自动保存延后未提交源码，保留焦点；失焦提交后恢复排程", async () => {
  const app = mounted.services;
  act(() => {
    app.post.edit({ title: "新标题" });
    app.autosave.current!.markChanged();
  });
  enter("<p>正在输入</p>");
  await act(async () => {
    await vi.advanceTimersByTimeAsync(10_000);
  });
  expect(requests).toHaveLength(0);
  expect(document.activeElement).toBe(input);
  expect(app.autosave.current!.pending).toBe(true);
  act(() => input.blur());
  await act(async () => {
    await vi.advanceTimersByTimeAsync(10_000);
  });
  expect(requests).toHaveLength(1);
  expect(requests[0]?.url).toContain("/autosave");
  expect(requests[0]?.body).toMatchObject({
    title: "新标题",
    body: { blocks: [{ attrs: { text: "正在输入" } }] },
  });
});

import { act } from "preact/test-utils";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { toggleBlockHtml } from "../canvas/inline-html";
import type { MountContext } from "../context";
import { CORE_BLOCKS } from "../schema/definitions";
import { openPreview, publish, saveDraft, switchEditorMode } from "./actions";
import type { EditorPageData } from "./data";
import { startApp, type MountedApp } from "./mount";
import { emptyPost } from "./post";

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

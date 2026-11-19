import { NodeSelection, TextSelection } from "prosemirror-state";
import { __, type Block, type MediaChoice, type PreviewContext } from "@netpress/editor-sdk";
import { undo, redo, undoDepth } from "prosemirror-history";
import { act } from "preact/test-utils";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { editPostText, closePostTextHistory } from "../canvas/post-text";
import { toggleBlockHtml } from "../canvas/inline-html";
import { setImageDimensions } from "../canvas/image-dimensions";
import { removeBlocks } from "../canvas/blocks";
import { findById } from "../serialize/ids";
import type { MountContext } from "../context";
import { BINDINGS_ATTR } from "../schema/schema";
import { CORE_BLOCKS } from "../schema/definitions";
import { openPreview, publish, saveDraft, switchEditorMode } from "./actions";
import type { EditorPageData } from "./data";
import { startApp, type MountedApp } from "./mount";
import { emptyPost } from "./post";
import { blockGlobals, hasGlobalStyleChanges } from "./block-global";
import { setElementTextColor, elementTextColor } from "../schema/elements";
import { canvasPalette } from "../canvas/views/image-duotone";
import { loadPalette } from "../inspector/palette";
import type { EditorNote } from "./notes/service";
import { pendingWorkspaceChanges } from "../../../site-workspace";
import { navigationMenus } from "../navigation-menus";
import { navigationOverlays } from "./navigation-overlays";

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

it("模板内与独立画布的部件和导航只保留一份草稿及保存版本", async () => {
  const user = { ...context.user, id: 118, capabilities: ["site:themes"] };
  const workspaceContext = { ...context, user };
  const partPath = "/admin/template-workbench/parts/w118-header";
  const partBody = { v: 1 as const, blocks: [{ id: "w118-text", type: "core/paragraph", attrs: { text: "页眉" } }] };
  const part = { body: partBody, title: "共享页眉", entityVersion: { id: 77, version: 7 }, version: 7, updatedAt: null };
  const submenu = {
    id: "w118-submenu",
    type: "core/navigation-submenu",
    attrs: { label: "<strong>资源</strong>", url: "/resources" },
    children: [
      {
        id: "w118-nested-menu",
        type: "core/navigation-submenu",
        attrs: { label: "文档", url: "/docs" },
        children: [
          { id: "w118-nested-link", type: "core/navigation-link", attrs: { label: "指南", url: "/guide" } },
        ],
      },
    ],
  };
  const menuBody = { v: 1 as const, blocks: [
    { id: "w118-nav", type: "core/navigation-link", attrs: { kind: "custom", label: "菜单", url: "/first" }, children: [] },
    submenu,
  ] };
  const fetchBefore = vi.mocked(fetch).getMockImplementation()!;
  vi.mocked(fetch).mockImplementation(async (url, init) => {
    const path = String(url);
    if (!path.endsWith(partPath) && !path.endsWith("/content/navigation/78")) return fetchBefore(url, init);
    if (init?.method !== "PUT") return Response.json(part);
    const body = JSON.parse(String(init.body));
    requests.push({ url: path, body });
    return Response.json(path.endsWith(partPath)
      ? { ...part, body: body.body, entityVersion: { id: 77, version: 8 }, version: 8 }
      : { ...body, id: 78, version: Number(body.version) + 1 });
  });
  const region = { theme: "test", themeName: "test", name: "template", label: "模板", apiPath: "/template",
    saved: true, defaultBody: null, versioned: true,
    parts: [{ name: "w118-header", label: part.title, apiPath: partPath }] };
  const owners: MountedApp[] = [];
  const open = (page: EditorPageData, record: Parameters<typeof startApp>[4]) => {
    const app = startApp(host, workspaceContext, page, CORE_BLOCKS, record, undefined, true);
    owners.push(app);
    return app;
  };
  try {
    let template!: MountedApp;
    await act(async () => {
      mounted.destroy();
      template = open({ ...data, region }, { ...emptyPost("region"), status: "published" });
    });
    const overlays = navigationOverlays(template.services);
    const inline = await overlays.preparePart("w118-header");
    expect(inline).not.toBeNull();
    const edit = inline!.store.canvas.view;
    await act(async () => {
      edit.dispatch(edit.state.tr.insertText("内联", 1));
      template.detach();
    });
    let standalone!: MountedApp;
    await act(async () => {
      standalone = open({ ...data, region: { ...region, name: "w118-header", label: part.title,
        apiPath: partPath, partHistory: true, parts: [] } },
      { ...emptyPost("region"), ...part, status: "published" });
    });
    expect(standalone.services.store.canvas.view).toBe(edit);
    await act(async () => {
      edit.dispatch(edit.state.tr.insertText("独立", 1));
      expect(undo(edit.state, edit.dispatch)).toBe(true);
      expect(edit.state.doc.textContent).toBe("内联页眉");
      expect(redo(edit.state, edit.dispatch)).toBe(true);
      const pending = pendingWorkspaceChanges().filter(change => change.title() === part.title);
      expect(pending).toHaveLength(1);
      expect(await pending[0]!.save()).toBe(true);
    });
    expect(requests.at(-1)?.body).toMatchObject({ entityVersion: { id: 77, version: 7 },
      body: { blocks: [{ attrs: { text: "独立内联页眉" } }] } });
    expect(overlays.dirty(inline!)).toBe(false);
    await act(async () => standalone.destroy());
    owners.pop();

    const menus = navigationMenus(workspaceContext);
    const draft = menus.openDocument({ id: 78, title: "共享导航", status: "published", version: 3, body: menuBody });
    menus.editDocument(draft, { ...menuBody, blocks: [{ ...menuBody.blocks[0]!, attrs: { ...menuBody.blocks[0]!.attrs, url: "/inline" } }] });
    let navigation!: MountedApp;
    await act(async () => {
      navigation = open({ ...data, contentId: 78, type: { ...data.type, name: "navigation" } },
        { ...emptyPost("navigation"), ...draft.record });
    });
    const canvas = navigation.services.store.canvas;
    const nav = canvas.view;
    expect(nav.state.doc.firstChild?.attrs.url).toBe("/inline");
    const dispatch = vi.spyOn(nav, "dispatch");
    await act(() => {
      menus.editDocument(draft, menuBody);
      menus.notify();
    });
    expect(dispatch.mock.calls.filter(([tr]) => tr.getMeta("workspaceNavigationSync"))).toHaveLength(1);
    expect(canvas.getTree().blocks[1]).toMatchObject(submenu);
    dispatch.mockClear();

    const savedTree = canvas.getTree();
    expect(draft.saved.blocks[0]!.children).toEqual([]);
    expect(savedTree.blocks[0]!.children).toBeUndefined();
    await act(() => {
      const { pos } = findById(nav.state.doc, "w118-nested-link")!;
      nav.dispatch(nav.state.tr.setSelection(NodeSelection.create(nav.state.doc, pos)));
      expect(removeBlocks(nav.state, nav.dispatch)).toBe(true);
      const editedTree = canvas.getTree();
      expect(editedTree.blocks[1]!.children![0]!.children).toBeUndefined();
      expect(draft.body).toEqual(editedTree);
      expect(undo(nav.state, nav.dispatch)).toBe(true);
      expect(draft.body).toBe(draft.saved);
      expect(canvas.getTree()).toEqual(savedTree);
      expect(redo(nav.state, nav.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(editedTree);
      expect(draft.body).toEqual(editedTree);
    });
    expect(dispatch.mock.calls.some(([tr]) => tr.getMeta("workspaceNavigationSync"))).toBe(false);
    dispatch.mockRestore();

    await act(async () => {
      expect(undo(nav.state, nav.dispatch)).toBe(true);
      nav.dispatch(nav.state.tr.setNodeAttribute(0, "url", "/standalone"));
      expect(draft.body.blocks[0]?.attrs?.url).toBe("/standalone");
      await menus.save(draft);
      nav.dispatch(nav.state.tr.setNodeAttribute(0, "url", "/again"));
      await menus.save(draft);
    });
    expect(requests.slice(-2).map(request => request.body.version)).toEqual([3, 4]);
    expect(requests.at(-1)?.body.body).toMatchObject({ blocks: [{ attrs: { url: "/again" } }, submenu] });
    expect(navigation.services.post.get().record.version).toBe(5);
    expect(navigation.services.post.isDirty()).toBe(false);
  } finally {
    await act(async () => { for (const app of owners.reverse()) app.destroy(); });
    delete window.netpressSiteWorkspace;
  }
});

it("当前文章未保存的正文图变化只刷新启用回退的特色图预览", async () => {
  const previews: { block: Block; context: PreviewContext }[] = [];
  const originalFetch = vi.mocked(fetch).getMockImplementation()!;
  vi.mocked(fetch).mockImplementation(async (url, init) => {
    if (!String(url).endsWith("/blocks/render")) return originalFetch(url, init);
    const request = JSON.parse(String(init?.body)) as (typeof previews)[number];
    if (request.block.type !== "core/post-featured-image") return Response.json({ html: "" });
    previews.push(request);
    const source = request.block.attrs?.useFirstImageFromPost === true
      ? request.context.draft?.body?.blocks.find((block) => block.type === "core/image")?.attrs?.src
      : undefined;
    return Response.json({ html: `<figure class="np-post-featured-image">${source ? `<img src="${source}">` : ""}</figure>` });
  });
  const settlePreview = () => vi.advanceTimersByTimeAsync(600);
  await act(async () => {
    mounted.destroy();
    mounted = startApp(host, context, data, CORE_BLOCKS, {
      ...emptyPost("posts"), id: 7,
      body: { v: 1, blocks: [
        { id: "fallback", type: "core/post-featured-image", attrs: { useFirstImageFromPost: true } },
        { id: "default", type: "core/post-featured-image" },
        { id: "body-image", type: "core/image", attrs: { src: "/body-original.png" } },
      ] },
    });
    await settlePreview();
  });

  const { canvas } = mounted.services.store;
  const { view } = canvas;
  const node = (id: string) => findById(view.state.doc, id)!;
  const source = (id: string) => (view.nodeDOM(node(id).pos) as Element).querySelector("img")?.getAttribute("src");
  expect(source("fallback")).toBe("/body-original.png");
  expect(source("default")).toBeUndefined();
  expect(node("default").node.attrs.useFirstImageFromPost).toBe(false);
  previews.length = 0;

  await act(async () => {
    view.dispatch(view.state.tr.setNodeAttribute(node("body-image").pos, "src", "/body-draft.png"));
    await settlePreview();
  });

  expect(source("fallback")).toBe("/body-draft.png");
  expect(source("default")).toBeUndefined();
  expect(previews).toHaveLength(1);
  expect(previews[0]).toMatchObject({
    block: { id: "fallback", attrs: { useFirstImageFromPost: true } },
    context: { contentId: 7, contentType: "posts", draft: { body: canvas.getTree() } },
  });
});

it("旧数学公式自动投影不标脏，正文撤销回到干净状态且标题保存带出公式", async () => {
  await import("temml");
  await act(async () => {
    mounted.destroy();
    mounted = startApp(host, context, data, CORE_BLOCKS, {
      ...emptyPost("posts"), id: 7,
      body: { v: 1, blocks: [
        { id: "formula", type: "core/math", attrs: { latex: "\\frac{a}{b}", anchor: "equation", className: "author-math" } },
        { id: "formula-two", type: "core/math", attrs: { latex: "x^2" } },
        { id: "paragraph", type: "core/paragraph", attrs: { text: "原文" } },
      ] },
    });
    await vi.advanceTimersByTimeAsync(0);
  });
  const app = mounted.services, canvas = app.store.canvas, view = canvas.view;
  await vi.waitFor(() => expect(canvas.getTree().blocks[0]?.attrs?.mathML).toContain("mfrac"));
  await vi.waitFor(() => expect(canvas.getTree().blocks[1]?.attrs?.mathML).toContain("msup"));
  expect(app.post.isDirty()).toBe(false);
  expect(requests).toHaveLength(0);
  act(() => view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3)).insertText("改")));
  expect(app.post.isDirty()).toBe(true);
  act(() => { expect(undo(view.state, view.dispatch)).toBe(true); });
  expect(app.post.isDirty()).toBe(false);
  expect(canvas.getTree().blocks[0]?.attrs?.mathML).toContain("mfrac");
  act(() => app.post.edit({ title: "修改标题" }));
  await act(async () => { expect(await saveDraft(app)).toBe(true); });
  const saved = requests.find(request => request.body.body)?.body.body;
  expect(saved).toMatchObject({ blocks: [
    { type: "core/math", attrs: { latex: "\\frac{a}{b}", mathML: expect.stringContaining("mfrac") } },
    { type: "core/math", attrs: { latex: "x^2", mathML: expect.stringContaining("msup") } },
    { type: "core/paragraph" },
  ] });
  expect(app.post.isDirty()).toBe(false);
  await verifyPostTextHost();
  await verifySharedBodyViews();
  // 两个尾部子场景自行重建宿主；一次收集全部失败，避免偏好失败遮住批注检查。
  const failures: Error[] = [];
  for (const scenario of [verifyEditorPreferences, verifyEditorNotes]) {
    try { await scenario(); }
    catch (error) { failures.push(new Error(`${scenario.name}: ${String(error)}`, { cause: error })); }
  }
  if (failures.length) throw new AggregateError(failures, failures.map(error => error.message).join("\n"));
});

/** 真实文章宿主中的批注双侧栏、受限编辑器与版本化请求共用一个场景。 */
async function verifyEditorNotes() {
  expect(vi.mocked(fetch).mock.calls.some(([url]) => String(url).includes("/notes"))).toBe(false);
  const originalFetch = vi.mocked(fetch).getMockImplementation()!;
  const base = "/api/v1/content/posts/7/notes";
  const calls: { url: string; method: string; body: unknown }[] = [];
  const created: EditorNote = { id: 41, contentId: 7, parentId: null, userId: 1, authorName: "作者", body: '<span class="wp-note-mention user-23">@审阅人</span> ',
    status: "pending", version: 8, statusChange: null, createdAt: "2026-11-01T00:00:00Z", updatedAt: "2026-11-01T00:00:00Z", avatarUrl: "/avatars/author.png" };
  let stage = 0, failCreate = true;
  const records = [created, { ...created, status: "approved" as const, version: 9 }, { ...created, version: 10 }];
  const json = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status, headers: { "Content-Type": "application/json" } });
  vi.mocked(fetch).mockImplementation(async (url, init) => {
    const path = String(url), method = init?.method ?? "GET";
    if (!path.startsWith(base)) return originalFetch(url, init);
    const body: unknown = init?.body ? JSON.parse(String(init.body)) : null;
    calls.push({ url: path, method, body });
    if (path === `${base}/mentions?search=${encodeURIComponent("审")}`) return json({ items: [{ id: 23, name: "审阅人", slug: "reviewer", avatarUrl: "/avatars/reviewer.png" }], page: 1, pageSize: 20, total: 1 });
    if (method === "GET") return json({ items: stage ? [records[stage - 1]] : [], page: 1, pageSize: 100, total: stage ? 1 : 0 });
    if (method === "POST") {
      if (failCreate) { failCreate = false; return json({ title: "批注暂不可用", status: 503 }, 503); }
      stage = 1; return json(created, 201);
    }
    if (method === "PUT") { stage++; return json(records[stage - 1]); }
    if (method === "DELETE") { stage = 0; return new Response(null, { status: 204 }); }
    throw new Error(`意外批注请求：${method} ${path}`);
  });
  const featureData = { ...data, type: { ...data.type, supports: ["body", "title", "editorNotes"] } };
  const restart = async (mobile: boolean) => {
    vi.stubGlobal("matchMedia", (query: string) => ({ matches: query.includes("prefers-reduced-motion") || query.includes(mobile ? "max-width" : "min-width"), addEventListener() {}, removeEventListener() {} }));
    await act(async () => {
      mounted.destroy();
      mounted = startApp(host, context, featureData, CORE_BLOCKS, { ...emptyPost("posts"), id: 7,
        body: { v: 1, blocks: [{ id: "annotated", type: "core/paragraph", attrs: { text: "批注正文" } }] } });
      mounted.services.ui.set({ sidebarOpen: false });
      await vi.advanceTimersByTimeAsync(0);
    });
  };
  const click = async (root: ParentNode, label: string) => act(async () => {
    const button = [...root.querySelectorAll<HTMLButtonElement>("button")].find(item => item.getAttribute("aria-label") === label || item.textContent?.trim() === label);
    expect(button).toBeTruthy(); button!.click(); await vi.advanceTimersByTimeAsync(0);
  });
  const key = async (target: HTMLElement, init: KeyboardEventInit) => act(async () => {
    target.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, cancelable: true, ...init }));
    await vi.advanceTimersByTimeAsync(0);
  });
  const newNote = async () => {
    const { view } = mounted.services.store.canvas;
    await act(async () => { view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1, 3))); view.focus(); });
    await key(view.dom, { key: "m", code: "KeyM", ctrlKey: true, altKey: true });
    return host.querySelector<HTMLElement>('[data-note-thread="new"] [role="textbox"]')!;
  };
  await restart(false);
  const app = mounted.services, { view } = app.store.canvas;
  const articleSaves = requests.length;
  expect(calls).toEqual([{ url: `${base}?page=1&pageSize=100`, method: "GET", body: null }]);
  expect(app.post.isDirty()).toBe(false);
  const editor = await newNote();
  expect(editor).toBeTruthy();
  expect(app.ui.get().notesArea).toBe("floating");
  expect(host.querySelector(".npe-notes--floating > header")).toBeNull();
  await act(async () => {
    editor.textContent = "@审";
    const range = document.createRange(); range.setStart(editor.firstChild!, 2); range.collapse(true);
    const selection = document.getSelection()!; selection.removeAllRanges(); selection.addRange(range);
    editor.dispatchEvent(new Event("input", { bubbles: true })); await vi.advanceTimersByTimeAsync(0);
  });
  expect(calls.at(-1)).toEqual({ url: `${base}/mentions?search=${encodeURIComponent("审")}`, method: "GET", body: null });
  await vi.waitFor(() => expect(host.querySelector('.npe-notes__mentions [role="option"]')).not.toBeNull());
  const candidate = host.querySelector<HTMLButtonElement>('.npe-notes__mentions [role="option"]')!;
  expect(candidate.textContent).toBe("审阅人@reviewer");
  await act(async () => { candidate.click(); await vi.advanceTimersByTimeAsync(0); });
  expect(editor.querySelector(".wp-note-mention.user-23")?.textContent).toBe("@审阅人");
  await act(async () => {
    const range = document.createRange(); range.selectNodeContents(editor.querySelector(".wp-note-mention")!);
    const selection = document.getSelection()!; selection.removeAllRanges(); selection.addRange(range);
    document.dispatchEvent(new Event("selectionchange")); await vi.advanceTimersByTimeAsync(0);
  });
  expect([...host.querySelectorAll('.npe-notes__formats button')].map(button => button.getAttribute("aria-label"))).toEqual([
    __("Notes.Bold"), __("Notes.Italic"), __("Notes.Link"), __("Notes.Code"),
  ]);
  await key(editor, { key: "k", ctrlKey: true });
  expect(app.ui.get().modal).toBeNull();
  expect(host.querySelector('.npe-notes__link input[type="url"]')).not.toBeNull();
  await click(host.querySelector(".npe-notes__link")!, __("Common.Cancel"));
  const submitted = editor.innerHTML;
  expect(submitted).toBe(created.body);
  // 网络失败保留真实 DOM 输入；重试快捷键只发批注，不触文章保存。
  await click(editor.closest("form")!, __("Notes.Add"));
  expect(editor.innerHTML).toBe(submitted);
  expect(host.querySelector('.npe-notes [role="alert"]')).not.toBeNull();
  expect(app.post.isDirty()).toBe(false);
  await key(editor, { key: "Enter", ctrlKey: true });
  expect(calls.filter(call => call.method === "POST")).toEqual([
    { url: base, method: "POST", body: { body: submitted } }, { url: base, method: "POST", body: { body: submitted } },
  ]);
  expect(app.post.get().bodyDirty).toBe(true);
  expect(view.dom.querySelector('mark.wp-note[data-id="41"]')?.textContent).toBe("批注");
  expect(app.store.canvas.getTree().blocks[0]?.attrs?.metadata).toMatchObject({ noteId: [41] });
  expect(host.querySelector('[data-npe-note-indicator] .npe-notes__avatar img')?.getAttribute("src")).toBe("/avatars/author.png");
  expect(host.querySelector('.npe-notes--floating [data-note-thread="41"]')).not.toBeNull();
  expect(requests).toHaveLength(articleSaves);
  await act(async () => { expect(await saveDraft(app)).toBe(true); await vi.advanceTimersByTimeAsync(0); });
  expect(requests).toHaveLength(articleSaves + 1);
  expect(requests.at(-1)?.body.body).toEqual(app.store.canvas.getTree());
  expect(JSON.stringify(requests.at(-1)?.body.body)).toContain('wp-note');
  expect(app.post.isDirty()).toBe(false);
  await click(host.querySelector(".npe-header__settings")!, __("Notes.AllNotes"));
  expect(app.ui.get().notesArea).toBe("all");
  expect(host.querySelector(".npe-notes > header h2")?.textContent).toBe(__("Notes.AllNotes"));
  await click(host.querySelector(".npe-notes > header")!, __("Notes.Unpin"));
  expect(app.ui.get().notesPinned).toBe(false);
  expect(host.querySelector(`.npe-header__settings button[aria-label="${__("Notes.AllNotes")}"]`)).toBeNull();
  await click(host, __("CommandPalette.Settings"));
  expect(app.ui.get().notesArea).toBeNull();
  expect(host.querySelector(".npe-app__sidebar.is-open")).not.toBeNull();
  await act(async () => { host.querySelector<HTMLButtonElement>(".npe-more-menu > button")!.click(); await vi.advanceTimersByTimeAsync(0); });
  await click(document.querySelector('[role="menu"]')!, __("Notes.AllNotes"));
  expect(app.ui.get().notesArea).toBe("all");
  expect(host.querySelector(".npe-app__sidebar.is-open")).toBeNull();
  await click(host.querySelector(".npe-notes > header")!, __("Notes.Pin"));
  expect(app.ui.get().notesPinned).toBe(true);
  const thread = () => host.querySelector<HTMLElement>('[data-note-thread="41"]')!;
  await act(async () => { thread().click(); await vi.advanceTimersByTimeAsync(0); });
  await click(thread(), __("Notes.Resolve"));
  expect(calls.find(call => call.method === "PUT")).toEqual({ url: `${base}/41`, method: "PUT", body: { status: "approved", version: 8 } });
  expect(view.dom.querySelector("mark.wp-note")).toBeNull();
  expect(app.store.canvas.getTree().blocks[0]?.attrs?.metadata).toMatchObject({ noteId: [41] });
  expect(app.post.isDirty()).toBe(true);
  await act(async () => { thread().click(); await vi.advanceTimersByTimeAsync(0); });
  await click(thread(), __("Notes.Actions"));
  await click(document.querySelector('[role="menu"]')!, __("Notes.Reopen"));
  expect(calls.filter(call => call.method === "PUT").at(-1)).toEqual({ url: `${base}/41`, method: "PUT", body: { status: "pending", version: 9 } });
  expect(view.dom.querySelector("mark.wp-note")).toBeNull();
  expect(app.store.canvas.getTree().blocks[0]?.attrs?.metadata).toMatchObject({ noteId: [41] });
  await act(async () => { thread().click(); await vi.advanceTimersByTimeAsync(0); });
  await click(thread(), __("Notes.Actions"));
  await click(document.querySelector('[role="menu"]')!, __("Common.Delete"));
  await click(document.querySelector('[role="dialog"]')!, __("Common.Delete"));
  expect(calls.find(call => call.method === "DELETE")).toEqual({ url: `${base}/41?version=10`, method: "DELETE", body: null });
  expect(host.querySelector('[data-note-thread="41"]')).toBeNull();
  expect(app.store.canvas.getTree().blocks[0]?.attrs?.metadata ?? {}).not.toHaveProperty("noteId");
  expect(requests).toHaveLength(articleSaves + 1);
  // 手机同一创建入口转全量侧栏，取消回画布；关闭后解除文章区域 inert。
  await restart(true);
  const mobileEditor = await newNote();
  expect(mounted.services.ui.get().notesArea).toBe("all");
  expect(host.querySelector(".npe-app__content")?.hasAttribute("inert")).toBe(true);
  await key(mobileEditor, { key: "Escape" });
  expect(host.querySelector('[data-note-thread="new"]')).toBeNull();
  expect(mounted.services.ui.get().notesArea).toBeNull();
  expect(host.querySelector(".npe-app__content")?.hasAttribute("inert")).toBe(false);
  expect(mounted.services.store.canvas.view.hasFocus()).toBe(true);
  await click(host.querySelector(".npe-header__settings")!, __("Notes.AllNotes"));
  expect(host.querySelector(".npe-app__content")?.hasAttribute("inert")).toBe(true);
  await click(host.querySelector(".npe-notes > header")!, __("Notes.Close"));
  expect(mounted.services.ui.get().notesArea).toBeNull();
  expect(host.querySelector(".npe-app__content")?.hasAttribute("inert")).toBe(false);
  expect(requests).toHaveLength(articleSaves + 1);
  vi.mocked(fetch).mockImplementation(originalFetch);
}

/** 模板正文槽使用同一实体的视图：两个位置输入、标题、历史与保存均由原宿主拥有。 */
async function verifySharedBodyViews() {
  await act(async () => {
    mounted.destroy();
    mounted = startApp(host, context, { ...data, type: { ...data.type, supports: ["body", "title", "excerpt"] } }, CORE_BLOCKS,
      { ...emptyPost("posts"), id: 7, version: 12, title: "原始标题", body: { v: 1, blocks: [
        { id: "body", type: "core/paragraph", attrs: { text: "正文基线" } },
      ] } });
  });
  const app = mounted.services, canvas = app.store.canvas, owner = canvas.view;
  const firstHost = document.body.appendChild(document.createElement("div"));
  const secondHost = document.body.appendChild(document.createElement("div"));
  const first = canvas.createMirror(firstHost), second = canvas.createMirror(secondHost);
  try {
    expect(first.view.state).toBe(owner.state);
    expect(second.events).not.toBe(first.events);
    app.store.setPalette({ ...app.store.palette, supportsStickyPosition: true,
      shadows: [{ slug: "shared", name: "共同阴影", value: "2px 3px 4px #000" }] });
    expect(first.view.dom.classList.contains("supports-sticky-position")).toBe(true);
    expect(second.view.dom.style.getPropertyValue("--np-shadow-shared")).toBe("2px 3px 4px #000");
    expect(canvasPalette(first.events)).toBe(app.store.palette);
    // 镜像不维护自己的撤销栈，真实事务进入原文章并同步所有位置。
    await act(async () => first.view.dispatch(first.view.state.tr.setSelection(TextSelection.create(first.view.state.doc, 1)).insertText("模板内")));
    expect(canvas.getTree().blocks[0]?.attrs?.text).toBe("模板内正文基线");
    expect(second.view.state).toBe(owner.state);
    expect(app.post.get().bodyDirty).toBe(true);
    const stale = second.view.state.tr.insertText("陈旧");
    await act(async () => { expect(editPostText(second.view, canvas.postText, "title", "镜像标题")).toBe(true); });
    await act(async () => { expect(undo(first.view.state, first.view.dispatch)).toBe(true); });
    expect(app.post.current().title).toBe("原始标题");
    expect(canvas.getTree().blocks[0]?.attrs?.text).toBe("模板内正文基线");
    await act(async () => { expect(undo(second.view.state, second.view.dispatch)).toBe(true); });
    expect(app.post.isDirty()).toBe(false);
    await act(async () => { expect(redo(owner.state, owner.dispatch)).toBe(true); });
    await act(async () => second.view.dispatch(stale));
    expect(canvas.getTree().blocks[0]?.attrs?.text).toBe("模板内正文基线");
    await act(async () => { expect((await app.post.save("save")).ok).toBe(true); });
    expect(requests.at(-1)?.body).toMatchObject({ version: 12, body: canvas.getTree() });
    expect(app.post.isDirty()).toBe(false);
    expect(first.view.state).toBe(owner.state);
    await act(async () => first.view.dispatch(first.view.state.tr.insertText("保存后")));
    await act(async () => { expect(undo(second.view.state, second.view.dispatch)).toBe(true); });
    expect(app.post.isDirty()).toBe(false);
    // 原宿主的权限与文档替换同样适用于镜像，销毁后不能继续派发。
    owner.setProps({ editable: () => false });
    const saved = canvas.getTree();
    await act(async () => first.view.dispatch(first.view.state.tr.insertText("只读拒绝")));
    expect(canvas.getTree()).toEqual(saved);
    owner.setProps({ editable: () => true });
    canvas.setTree({ v: 1, blocks: [{ id: "next", type: "core/paragraph", attrs: { text: "替换正文" } }] });
    expect(first.view.state).toBe(owner.state);
    expect(second.view.dom.textContent).toBe("替换正文");
    const oldTransaction = first.view.state.tr.insertText("已卸载");
    first.destroy(); first.destroy();
    first.view.dispatch(oldTransaction);
    expect(canvas.getTree().blocks[0]?.attrs?.text).toBe("替换正文");
    mounted.destroy();
    expect(second.view.isDestroyed).toBe(true);
    expect(() => canvas.createMirror(firstHost)).toThrow("destroyed canvas");
  } finally {
    first.destroy(); second.destroy(); firstHost.remove(); secondHost.remove();
  }
}

/** 同一宿主贯通文章文字、正文、版本保存与首次创建的历史。 */
async function verifyPostTextHost() {
  const initialBody = { v: 1 as const, blocks: [{ id: "text", type: "core/paragraph", attrs: { text: "正文基线" } }] };
  const restart = async (id: number | null = 7, region = false) => {
    await act(async () => {
      mounted.destroy();
      mounted = startApp(host, context, {
        ...data, contentId: id, type: { ...data.type, supports: ["body", "title", "excerpt"] },
        ...(region ? { region: { theme: "aurora", themeName: "Aurora", name: "header", label: "页头", apiPath: "/regions/header", saved: true, defaultBody: null } } : {}),
      }, CORE_BLOCKS, { ...emptyPost("posts"), id, title: "标题基线", excerpt: null, version: 12, body: initialBody });
    });
    const app = mounted.services, canvas = app.store.canvas, view = canvas.view;
    const port = canvas.postText!;
    const edit = async (field: "title" | "excerpt", value: string) => act(async () => {
      expect(editPostText(view, port, field, value)).toBe(true);
    });
    const history = async (command: typeof undo) => act(async () => { expect(command(view.state, view.dispatch)).toBe(true); });
    return { app, canvas, view, port, edit, history };
  };
  let scene = await restart();
  const baseline = scene.view.state.doc;
  const title = () => host.querySelector<HTMLElement>(".npe-post-title")!;
  const typeTitle = async (value: string) => act(async () => {
    title().textContent = value;
    title().dispatchEvent(new Event("input", { bubbles: true }));
  });
  const titleKey = async (key: string) => act(async () => {
    title().dispatchEvent(new KeyboardEvent("keydown", { key, ctrlKey: true, bubbles: true, cancelable: true }));
  });
  await act(async () => title().focus());
  for (const value of ["标", "标题", "标题改动"]) await typeTitle(value);
  expect(scene.app.post.current().title).toBe("标题改动");
  expect(scene.view.state.doc).toBe(baseline);
  expect(scene.app.post.get().bodyDirty).toBe(false);
  await titleKey("z");
  expect(scene.app.post.current().title).toBe("标题基线");
  expect(scene.app.post.isDirty()).toBe(false);
  await titleKey("y");
  expect(scene.app.post.current().title).toBe("标题改动");
  expect(scene.app.post.isDirty()).toBe(true);
  await titleKey("z");
  // 候选文字在合成结束前不能写入草稿。
  await act(async () => { title().dispatchEvent(new CompositionEvent("compositionstart", { bubbles: true })); });
  await typeTitle("合成标题");
  expect(scene.app.post.current().title).toBe("标题基线");
  await act(async () => { title().dispatchEvent(new CompositionEvent("compositionend", { bubbles: true })); });
  expect(scene.app.post.current().title).toBe("合成标题");
  await titleKey("z");
  expect(scene.app.post.isDirty()).toBe(false);
  // 侧栏摘要使用真实输入入口及共同键盘历史，null 基线归一为空串。
  await act(async () => { scene.app.ui.set({ sidebarOpen: true, sidebarTab: "post" }); });
  await act(async () => host.querySelector<HTMLButtonElement>(".npe-post-excerpt button")!.click());
  const excerpt = document.querySelector<HTMLTextAreaElement>(".npe-sb-popover-body textarea")!;
  expect(excerpt).not.toBeNull();
  await act(async () => { excerpt.focus(); excerpt.value = "手写摘要"; excerpt.dispatchEvent(new Event("input", { bubbles: true })); });
  expect(scene.port.get()?.excerpt).toBe("手写摘要");
  await act(async () => { excerpt.dispatchEvent(new KeyboardEvent("keydown", { key: "z", ctrlKey: true, bubbles: true })); });
  expect(scene.port.get()?.excerpt).toBe("");
  expect(scene.app.post.isDirty()).toBe(false);
  await act(async () => { excerpt.dispatchEvent(new KeyboardEvent("keydown", { key: "y", ctrlKey: true, bubbles: true })); });
  expect(scene.app.post.current().excerpt).toBe("手写摘要");
  await scene.history(undo);
  // 字段切换、正文事务、选区与显式焦点边界各自隔离历史。
  await scene.edit("title", "第一标题");
  await scene.edit("excerpt", "第一摘要");
  await act(async () => scene.view.dispatch(scene.view.state.tr.setSelection(TextSelection.create(scene.view.state.doc, 1)).insertText("新增")));
  await scene.edit("title", "第二标题");
  await scene.history(undo);
  expect(scene.app.post.current().title).toBe("第一标题");
  expect(scene.canvas.getTree().blocks[0]!.attrs!.text).toBe("新增正文基线");
  await scene.history(undo);
  expect(scene.canvas.getTree()).toEqual(initialBody);
  expect(scene.app.post.current().excerpt).toBe("第一摘要");
  await scene.history(undo);
  expect(scene.port.get()?.excerpt).toBe("");
  await scene.history(undo);
  expect(scene.app.post.isDirty()).toBe(false);
  await scene.edit("title", "焦点前");
  closePostTextHistory(scene.view);
  await scene.edit("title", "焦点后");
  await scene.history(undo);
  expect(scene.app.post.current().title).toBe("焦点前");
  await scene.history(undo);
  await scene.edit("title", "选区前");
  await act(async () => scene.view.dispatch(scene.view.state.tr.setSelection(TextSelection.create(scene.view.state.doc, 2))));
  await scene.edit("title", "选区后");
  await scene.history(undo);
  expect(scene.app.post.current().title).toBe("选区前");
  await scene.history(undo);
  expect(scene.app.post.isDirty()).toBe(false);
  await scene.edit("title", "超时前");
  await act(async () => { await vi.advanceTimersByTimeAsync(501); });
  await scene.edit("title", "超时后");
  await scene.history(undo);
  expect(scene.app.post.current().title).toBe("超时前");
  await scene.history(undo);
  expect(scene.app.post.isDirty()).toBe(false);
  const key = scene.port.key;
  expect(scene.port.write("title", "陈旧写入", "错误原值", key)).toBe(false);
  expect(scene.port.write("title", "其他会话", "标题基线", key + "old")).toBe(false);
  expect(scene.app.post.isDirty()).toBe(false);
  await scene.edit("title", "保存标题");
  await scene.edit("excerpt", "保存摘要");
  await act(async () => scene.view.dispatch(scene.view.state.tr.setSelection(TextSelection.create(scene.view.state.doc, 1)).insertText("一起保存")));
  const savedBody = scene.canvas.getTree();
  expect(savedBody.blocks[0]!.attrs!.text).toBe("一起保存正文基线");
  await act(async () => { expect((await scene.app.post.save("save")).ok).toBe(true); });
  expect(requests.at(-1)?.body).toMatchObject({ title: "保存标题", excerpt: "保存摘要", version: 12, body: savedBody });
  expect(scene.canvas.getTree()).toEqual(savedBody);
  expect(scene.app.post.isDirty()).toBe(false);
  // 冲突保留草稿与版本，不得报告成功。
  await scene.edit("title", "冲突标题");
  const originalFetch = vi.mocked(fetch).getMockImplementation()!;
  vi.mocked(fetch).mockImplementationOnce(async () => new Response("{}", { status: 412 }));
  await act(async () => { expect((await scene.app.post.save("save")).ok).toBe(false); });
  expect(scene.app.post.get().conflict).toBe(true);
  expect(scene.app.post.current().title).toBe("冲突标题");
  expect(scene.app.post.isDirty()).toBe(true);
  // 在途改回基线也必须保留为相对新记录的待存改动。
  scene = await restart();
  await scene.edit("title", "发送标题");
  await scene.edit("excerpt", "发送摘要");
  let finish!: () => void;
  vi.mocked(fetch).mockImplementation((url, init) => init?.method === "PUT" ? new Promise<Response>(resolve => {
    const sent = JSON.parse(String(init.body));
    finish = () => resolve(new Response(JSON.stringify({ ...emptyPost("posts"), id: 7, ...sent, version: 13 })));
  }) : originalFetch(url, init));
  let saving!: ReturnType<typeof scene.app.post.save>;
  await act(async () => { saving = scene.app.post.save("save"); });
  await scene.edit("title", "标题基线");
  await scene.edit("excerpt", "");
  await act(async () => { finish(); expect((await saving).ok).toBe(true); });
  expect(scene.app.post.get().record).toMatchObject({ title: "发送标题", excerpt: "发送摘要", version: 13 });
  expect(scene.app.post.current()).toMatchObject({ title: "标题基线", excerpt: null });
  expect(scene.port.get()?.excerpt).toBe("");
  expect(scene.app.post.isDirty()).toBe(true);
  expect(scene.app.post.get().bodyDirty).toBe(false);
  vi.mocked(fetch).mockImplementation(originalFetch);
  // 首次保存取得 ID 后，端口身份与历史仍指向同一个草稿，自动保存包含字段及正文。
  scene = await restart(null);
  const newKey = scene.port.key;
  await scene.edit("title", "新文章标题");
  await scene.edit("excerpt", "新文章摘要");
  expect(scene.app.autosave.current).toBeNull();
  await act(async () => { expect((await scene.app.post.save("draft")).ok).toBe(true); });
  expect(scene.port.get()?.contentId).toBe(7);
  expect(scene.port.key).toBe(newKey);
  await scene.edit("excerpt", "创建后摘要");
  await act(async () => { await vi.advanceTimersByTimeAsync(10_000); });
  expect(requests.at(-1)?.url).toContain("/autosave");
  expect(requests.at(-1)?.body).toMatchObject({ title: "新文章标题", excerpt: "创建后摘要", body: initialBody });
  await scene.history(undo);
  expect(scene.app.post.current().excerpt).toBe("新文章摘要");
  const closedPort = scene.port;
  await restart();
  expect(closedPort.get()).toBeNull();
  expect(closedPort.write("title", "卸载后", "新文章标题", newKey)).toBe(false);
  expect(mounted.services.post.isDirty()).toBe(false);
  scene = await restart(7, true);
  expect(scene.canvas.postText).toBeUndefined();
  expect(editPostText(scene.view, scene.canvas.postText, "title", "区域不可写")).toBe(false);
  expect(scene.app.post.current().title).toBe("标题基线");
}

/** 发送真实 change 事件，让各组件独立订阅同一个视口宽度。 */
function viewport(initialWidth: number) {
  let width = initialWidth;
  const queries: EventTarget[] = [];
  vi.stubGlobal("matchMedia", (query: string) => {
    const media = new EventTarget();
    Object.defineProperty(media, "matches", {
      get: () => {
        const bound = /\((max|min)-width: (\d+)px\)/.exec(query);
        return bound
          ? bound[1] === "max"
            ? width <= Number(bound[2])
            : width >= Number(bound[2])
          : query.includes("prefers-reduced-motion");
      },
    });
    queries.push(media);
    return media;
  });
  return (nextWidth: number) => {
    width = nextWidth;
    for (const media of queries) media.dispatchEvent(new Event("change"));
  };
}

it("窄屏从概览选择区块并关闭设置后能继续编辑，概览收起时焦点回到入口", async () => {
  act(() => mounted.destroy());
  const resize = viewport(390);
  const fetchDefault = vi.mocked(fetch).getMockImplementation()!;
  vi.mocked(fetch).mockImplementation(async (url, init) =>
    String(url).endsWith("/blocks/bindings")
      ? Response.json({ items: [] })
      : fetchDefault(url, init),
  );
  await act(async () => {
    mounted = startApp(host, context, data, CORE_BLOCKS, {
      ...emptyPost("posts"),
      id: 7,
      body: { v: 1, blocks: [
        { id: "a", type: "core/paragraph", attrs: { text: "第一段" } },
        { id: "b", type: "core/paragraph", attrs: { text: "第二段" } },
      ] },
    });
  });
  const { view } = mounted.services.store.canvas;
  const document = view.state.doc;
  const button = (selector: string) => host.querySelector<HTMLButtonElement>(selector)!;
  const overview = button(".npe-header__overview-toggle");
  const settings = button(".npe-header__sidebar-toggle");
  const closeSettings = () => button('.npe-app__sidebar button[aria-label="' + __("Sidebar.CloseSettings") + '"]');
  const overviewKey = () => act(async () => {
    host.ownerDocument.activeElement?.dispatchEvent(new KeyboardEvent("keydown", {
      key: "O", code: "KeyO", altKey: true, shiftKey: true, bubbles: true, cancelable: true,
    }));
  });
  const settingsKey = () => act(async () => {
    host.ownerDocument.activeElement?.dispatchEvent(new KeyboardEvent("keydown", {
      key: "<", code: "Comma", ctrlKey: true, shiftKey: true, bubbles: true, cancelable: true,
    }));
  });
  await act(async () => overview.focus());
  await overviewKey();
  await act(async () => {
    const second = button('[data-block-id="b"] .npe-lv__button');
    second.focus();
    second.click();
  });
  expect(mounted.services.ui.get().sidebarTab).toBe("block");
  const selection = view.state.selection.toJSON();

  await act(async () => settings.click());
  expect(host.querySelector(".npe-app__secondary")?.getAttribute("inert")).not.toBeNull();
  await act(async () => closeSettings().focus());
  await overviewKey();
  expect(mounted.services.ui.get().secondary).toBe("listView");
  expect(host.ownerDocument.activeElement).toBe(closeSettings());
  await act(async () => closeSettings().click());
  expect(host.querySelector(".npe-app__sidebar")).toBeNull();
  expect(host.ownerDocument.activeElement?.closest(".npe-list-view-panel")).not.toBeNull();

  await settingsKey();
  expect(host.ownerDocument.activeElement?.closest(".npe-app__sidebar")).not.toBeNull();
  expect(mounted.services.ui.get().sidebarTab).toBe("block");
  await settingsKey();
  expect(host.querySelector(".npe-app__sidebar")).toBeNull();
  expect(host.ownerDocument.activeElement?.closest(".npe-list-view-panel")).not.toBeNull();

  await act(async () => {
    host.ownerDocument.activeElement?.dispatchEvent(new KeyboardEvent("keydown", {
      key: "Escape", bubbles: true, cancelable: true,
    }));
  });
  expect(mounted.services.ui.get().secondary).toBeNull();
  expect(host.ownerDocument.activeElement).toBe(overview);
  await overviewKey();
  await act(async () => overview.focus());
  await overviewKey();
  expect(host.ownerDocument.activeElement?.closest(".npe-list-view-panel")).not.toBeNull();
  await overviewKey();
  expect(mounted.services.ui.get().secondary).toBeNull();
  expect(host.ownerDocument.activeElement).toBe(overview);
  await act(async () => settings.click());
  await act(async () => closeSettings().click());
  expect(host.ownerDocument.activeElement).toBe(view.dom);
  expect(host.querySelector(".npe-phone-tools .npe-wbt")).not.toBeNull();
  await act(async () => resize(1440));
  await act(async () => settings.click());
  expect(mounted.services.ui.get().sidebarOpen).toBe(true);
  await act(async () => resize(390));
  expect(mounted.services.ui.get().sidebarOpen).toBe(false);
  await act(async () => resize(1440));
  expect(mounted.services.ui.get().sidebarOpen).toBe(true);
  expect(view.state.doc).toBe(document);
  expect(view.state.selection.toJSON()).toEqual(selection);
  expect(mounted.services.post.isDirty()).toBe(false);
});

it("顶栏插入跟随活动段落，标题与初次打开时追加到正文末尾，空正文替换占位段落", async () => {
  viewport(390);
  const fetchDefault = vi.mocked(fetch).getMockImplementation()!;
  vi.mocked(fetch).mockImplementation(async (url, init) =>
    String(url).endsWith("/blocks/bindings")
      ? Response.json({ items: [] })
      : fetchDefault(url, init),
  );
  const first: Block = { id: "first", type: "core/paragraph", attrs: { text: "第一段" } };
  const nested: Block = { id: "nested", type: "core/paragraph", attrs: { text: "嵌套首段" } };
  const sibling: Block = { id: "sibling", type: "core/paragraph", attrs: { text: "嵌套次段" } };
  const group: Block = { id: "group", type: "core/group", children: [nested, sibling] };
  const last: Block = { id: "last", type: "core/paragraph", attrs: { text: "末段" } };
  const restart = (blocks: Block[]) => act(async () => {
    mounted.destroy();
    mounted = startApp(host, context, { ...data, type: { ...data.type, supports: ["body", "title"] } },
      CORE_BLOCKS, { ...emptyPost("posts"), id: 7, body: { v: 1, blocks } });
  });
  const canvas = () => mounted.services.store.canvas;
  const blocks = () => canvas().getTree().blocks;
  const button = (selector: string) => host.querySelector<HTMLButtonElement>(selector)!;
  const insertHeading = async () => {
    const toggle = button(".npe-header__inserter-toggle");
    await act(async () => toggle.click());
    await act(async () => button('.npe-inserter-panel [data-key="core/heading"]').click());
    await act(async () => {
      await vi.waitFor(() => expect(document.activeElement).toBe(canvas().view.dom));
    });
    expect(mounted.services.ui.get().secondary).toBeNull();
  };
  const selectParagraph = (id: string) => act(async () => {
    const { view } = canvas();
    const { doc, tr } = view.state;
    const { pos } = findById(doc, id)!;
    view.focus();
    view.dispatch(tr.setSelection(TextSelection.create(doc, pos + 1)));
  });
  const heading = { id: expect.any(String), type: "core/heading" };

  await restart([first, group, last]);
  await insertHeading();
  expect(blocks()).toMatchObject([first, group, last, heading]);
  const appended = blocks().at(-1)!;

  await selectParagraph(first.id);
  await act(async () => button(".npe-header__sidebar-toggle").click());
  await act(async () => button(`.npe-app__sidebar [aria-label="${__("Sidebar.CloseSettings")}"]`).click());
  expect(document.activeElement).toBe(canvas().view.dom);
  await insertHeading();
  expect(blocks()).toMatchObject([first, heading, group, last, appended]);
  const afterFirst = blocks()[1]!;

  await selectParagraph(nested.id);
  await insertHeading();
  expect(blocks()).toMatchObject([first, afterFirst, {
    id: group.id, children: [nested, heading, sibling],
  }, last, appended]);
  const updatedGroup = blocks()[2]!;

  await selectParagraph(nested.id);
  await act(async () => host.querySelector<HTMLElement>(".npe-post-title")!.focus());
  await insertHeading();
  expect(blocks()).toMatchObject([first, afterFirst, updatedGroup, last, appended, heading]);

  await restart([]);
  expect(canvas().view.state.doc.firstChild?.type.name).toBe("core_paragraph");
  await insertHeading();
  expect(canvas().view.state.doc.childCount).toBe(1);
  expect(blocks()).toMatchObject([heading]);
});

it("正文与按钮输入按浮动、顶部和手机模式切换工具栏，导航、选区与标题焦点同步", async ({
  onTestFinished,
}) => {
  const scrollDescriptor = Object.getOwnPropertyDescriptor(HTMLElement.prototype, "scrollIntoView");
  Object.defineProperty(HTMLElement.prototype, "scrollIntoView", {
    configurable: true,
    value: vi.fn(),
  });
  onTestFinished(() => {
    if (scrollDescriptor)
      Object.defineProperty(HTMLElement.prototype, "scrollIntoView", scrollDescriptor);
    else Reflect.deleteProperty(HTMLElement.prototype, "scrollIntoView");
  });
  act(() => mounted.destroy());
  const originalFetch = vi.mocked(fetch).getMockImplementation()!;
  vi.mocked(fetch).mockImplementation(async (url, init) =>
    String(url).endsWith("/blocks/bindings")
      ? new Response(JSON.stringify({ items: [] }), {
          headers: { "Content-Type": "application/json" },
        })
      : originalFetch(url, init),
  );
  const resize = viewport(1024);
  await act(async () => {
    mounted = startApp(
      host,
      context,
      { ...data, type: { ...data.type, supports: ["body", "title"] } },
      CORE_BLOCKS,
      {
        ...emptyPost("posts"),
        id: 7,
        body: { v: 1, blocks: [{ id: "a", type: "core/paragraph", attrs: { text: "原文" } }] },
      },
    );
  });
  const app = mounted.services;
  const { view } = app.store.canvas;
  const toolbar = () => host.querySelector(".npe-wbt-wrap");
  const type = async () =>
    act(async () => {
      view.focus();
      view.dispatch(view.state.tr.insertText("输入"));
    });
  const focusTitle = async () => {
    await act(async () => host.querySelector<HTMLElement>(".npe-post-title")!.focus());
    expect(toolbar()).toBeNull();
  };
  await act(async () => view.focus());
  expect(toolbar()).not.toBeNull();
  await type();
  expect(view.state.doc.textContent).toContain("输入");
  expect(toolbar()).toBeNull();
  const key = async (key: string) =>
    act(async () => {
      view.dom.dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true }));
    });
  // 折叠导航不恢复工具栏；真实选区事务也不能意外退出输入态。
  for (const arrow of ["ArrowLeft", "ArrowRight"]) {
    await key(arrow);
    await act(async () =>
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 2))),
    );
    expect(toolbar()).toBeNull();
  }
  const move = async (x: number, y: number) =>
    act(async () => {
      view.dom.dispatchEvent(
        new MouseEvent("mousemove", { bubbles: true, clientX: x, clientY: y }),
      );
    });
  await move(30, 40);
  expect(toolbar()).toBeNull();
  await move(30, 40);
  expect(toolbar()).toBeNull();
  await move(31, 40);
  expect(toolbar()).not.toBeNull();
  await type();
  expect(toolbar()).toBeNull();
  const caret = view.state.selection.toJSON();
  const toolbarKey = () => act(async () => {
    document.activeElement?.dispatchEvent(new KeyboardEvent("keydown", {
      key: "F10", altKey: true, bubbles: true, cancelable: true,
    }));
  });
  await toolbarKey();
  expect(toolbar()?.contains(document.activeElement)).toBe(true);
  await act(async () => {
    document.activeElement?.dispatchEvent(new KeyboardEvent("keydown", {
      key: "Escape", bubbles: true, cancelable: true,
    }));
  });
  expect(document.activeElement).toBe(view.dom);
  expect(view.state.selection.toJSON()).toEqual(caret);
  await focusTitle();
  await toolbarKey();
  expect(document.activeElement).toBe(host.querySelector(".npe-header__inserter-toggle"));
  await act(async () => view.focus());
  // 普通点击后的光标导航也进入输入态；Escape 和 Tab 分别退出。
  for (const exit of ["Escape", "Tab"]) {
    await act(async () => view.dom.click());
    await key("ArrowRight");
    expect(toolbar()).toBeNull();
    await key(exit);
    expect(toolbar()).not.toBeNull();
  }
  await type();
  await act(async () =>
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1, 3))),
  );
  expect(toolbar()).not.toBeNull();
  await focusTitle();

  // 从文档栏执行命令时焦点位于正文之外，顶部工具栏也应立即出现。
  await act(async () => {
    const command = host.querySelector<HTMLButtonElement>(".npe-document-bar__command")!;
    command.focus();
    command.click();
  });
  const commandSearch = document.querySelector<HTMLInputElement>(".npe-commands input")!;
  act(() => {
    commandSearch.value = __("CommandPalette.TopToolbar");
    commandSearch.dispatchEvent(new Event("input", { bubbles: true }));
  });
  expect(document.querySelector(".npe-commands__item")?.textContent).toContain(
    __("CommandPalette.TopToolbar"),
  );
  expect(commandSearch.isConnected).toBe(true);
  await act(async () => {
    commandSearch.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(app.ui.get().fixedToolbar).toBe(true);
  expect(document.querySelector(".npe-commands")).toBeNull();
  expect(host.querySelector("#npe-toolbar-dock .npe-wbt-wrap.is-fixed")).not.toBeNull();
  await focusTitle();
  await type();
  expect(host.querySelector("#npe-toolbar-dock .npe-wbt-wrap.is-fixed")).not.toBeNull();
  await focusTitle();
  await act(async () => resize(781));
  for (const fixedToolbar of [true, false]) {
    await act(async () => app.ui.set({ fixedToolbar }));
    await type();
    const phoneTools = host.querySelector(".npe-phone-tools")!;
    expect(phoneTools.querySelector(".npe-wbt-wrap.is-mobile")).not.toBeNull();
    expect(phoneTools.nextElementSibling?.classList.contains("npe-app__canvas")).toBe(true);
    expect(host.querySelector("#npe-toolbar-dock")).toBeNull();
    await focusTitle();
  }
  // 按钮文本与段落遵守同一输入态规则，只有停靠模式保留工具栏。
  await act(async () => {
    resize(782);
    app.store.canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "buttons",
          type: "core/buttons",
          children: [{ id: "button", type: "core/button", attrs: { text: "按钮" } }],
        },
      ],
    });
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 2)));
    view.focus();
  });
  await type();
  expect(toolbar()).toBeNull();
  await key("ArrowLeft");
  expect(toolbar()).toBeNull();
  await key("Escape");
  expect(toolbar()!.closest(".npe-app__frame")).not.toBeNull();
  expect(toolbar()!.querySelector('[aria-label="链接"]')).not.toBeNull();
  await act(async () => app.ui.set({ fixedToolbar: true }));
  await type();
  expect(host.querySelector("#npe-toolbar-dock .npe-wbt-wrap.is-fixed")).not.toBeNull();
  await act(async () => {
    app.ui.set({ fixedToolbar: false });
    resize(781);
  });
  await type();
  expect(host.querySelector(".npe-phone-tools .npe-wbt-wrap.is-mobile")).not.toBeNull();
  await focusTitle();
});

it("桌面和手机的文字光标可创建链接，取消保持原文，插入器一次Escape回到入口", async () => {
  const resize = viewport(1440);
  for (const width of [1440, 390]) {
    act(() => mounted.destroy());
    await act(async () => {
      resize(width);
      mounted = startApp(host, context, data, CORE_BLOCKS, {
        ...emptyPost("posts"),
        id: 7,
        body: { v: 1, blocks: [{ id: "a", type: "core/paragraph", attrs: { text: "原文" } }] },
      });
    });
    const app = mounted.services;
    const { view } = app.store.canvas;
    await act(async () => {
      app.ui.set({ secondary: null, inserterTab: "blocks" });
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
      view.focus();
      await vi.advanceTimersByTimeAsync(0);
    });
    const linkButton = host.querySelector<HTMLButtonElement>('.npe-wbt [aria-label="链接"]')!;
    expect(linkButton).not.toBeNull();
    expect(linkButton.disabled).toBe(false);
    await act(async () => linkButton.click());
    const field = () => document.querySelector<HTMLInputElement>('.npe-wlink [role="combobox"]')!;
    expect(document.activeElement).toBe(field());
    await act(async () => {
      field().value = "/取消";
      field().dispatchEvent(new Event("input", { bubbles: true }));
      field().dispatchEvent(
        new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }),
      );
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(document.querySelector(".npe-wlink")).toBeNull();
    expect(app.store.canvas.getTree().blocks[0]!.attrs!.text).toBe("原文");
    expect(document.activeElement).toBe(linkButton);
    await act(async () => {
      view.focus();
      view.dom.dispatchEvent(
        new KeyboardEvent("keydown", { key: "k", ctrlKey: true, bubbles: true, cancelable: true }),
      );
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(document.activeElement).toBe(field());
    await act(async () => {
      field().value = "/新增";
      field().dispatchEvent(new Event("input", { bubbles: true }));
    });
    await act(async () => {
      field().dispatchEvent(
        new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true }),
      );
    });
    expect(app.store.canvas.getTree().blocks[0]!.attrs!.text).toBe('<a href="/新增">/新增</a>原文');
    await act(async () => {
      expect(undo(view.state, view.dispatch)).toBe(true);
    });
    expect(app.store.canvas.getTree().blocks[0]!.attrs!.text).toBe("原文");
    await act(async () => {
      expect(redo(view.state, view.dispatch)).toBe(true);
    });
    expect(app.store.canvas.getTree().blocks[0]!.attrs!.text).toContain("/新增</a>原文");
    const before = app.store.canvas.getTree();
    const inserter = host.querySelector<HTMLButtonElement>(".npe-header__inserter-toggle")!;
    act(() => {
      inserter.click();
    });
    expect(app.ui.get().secondary).toBe("inserter");
    const search = host.querySelector<HTMLInputElement>(
      ".npe-inserter-panel .npe-ins-search input",
    )!;
    expect(search).not.toBeNull();
    await act(async () => {
      search.focus();
      search.value = "没有这个区块-escape";
      search.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await act(async () => {
      search.dispatchEvent(
        new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }),
      );
      await vi.advanceTimersByTimeAsync(300);
    });
    expect(app.ui.get().secondary).toBeNull();
    expect(document.activeElement).toBe(inserter);
    expect(app.store.canvas.getTree()).toEqual(before);
  }
});

it("宿主媒体窗口接管焦点时保留视频工具栏，取消不改正文，确认替换可一次撤销", async ({
  onTestFinished,
}) => {
  act(() => mounted.destroy());
  const originalPicker = window.npui;
  const dialog = document.createElement("dialog");
  dialog.className = "np-picker";
  const field = document.createElement("input");
  dialog.append(field);
  let finish!: (choice: readonly MediaChoice[] | null) => void;
  window.npui = {
    pickMedia: vi.fn(() => {
      document.body.append(dialog);
      dialog.setAttribute("open", "");
      field.focus();
      return new Promise<readonly MediaChoice[] | null>((resolve) => {
        finish = resolve;
      });
    }),
  };
  onTestFinished(() => {
    window.npui = originalPicker;
    dialog.remove();
  });
  await act(async () => {
    mounted = startApp(host, context, data, CORE_BLOCKS, {
      ...emptyPost("posts"),
      id: 7,
      body: {
        v: 1,
        blocks: [
          {
            id: "video",
            type: "core/video",
            attrs: { media: 4, src: "/original.mp4", caption: "保留说明", poster: "/poster.png" },
          },
        ],
      },
    });
  });
  const { canvas } = mounted.services.store;
  const { view } = canvas;
  await act(async () => {
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    view.focus();
  });
  const before = canvas.getTree();
  for (const choice of [
    null,
    [{ id: 5, url: "/replacement.mp4", mimeType: "video/mp4", title: "新视频" }],
  ]) {
    const tools = host.querySelector(".npe-wbt-wrap")!;
    expect(tools).not.toBeNull();
    act(() =>
      host
        .querySelector<HTMLButtonElement>(`[aria-label="${__("VideoControls.Replace")}"]`)!
        .click(),
    );
    act(() => {
      [...document.querySelectorAll<HTMLButtonElement>(".npe-video-replace button")]
        .find((button) => button.textContent?.includes(__("InserterLibrary.OpenMediaLibrary")))!
        .click();
    });
    expect(document.activeElement).toBe(field);
    expect(host.querySelector(".npe-wbt-wrap")).toBe(tools);
    await act(async () => {
      dialog.remove();
      view.focus();
      finish(choice);
      await Promise.resolve();
    });
    expect(canvas.getTree().blocks[0]!.attrs!.media).toBe(choice ? 5 : 4);
    expect(canvas.getTree().blocks[0]!.attrs!.src).toBe(
      choice ? "/replacement.mp4" : "/original.mp4",
    );
    expect(canvas.getTree().blocks[0]!.attrs!.caption).toBe("保留说明");
    expect(canvas.getTree().blocks[0]!.attrs!.poster).toBe("/poster.png");
  }
  await act(async () => {
    expect(undo(view.state, view.dispatch)).toBe(true);
  });
  expect(canvas.getTree()).toEqual(before);
  await act(async () => {
    expect(redo(view.state, view.dispatch)).toBe(true);
  });
  expect(canvas.getTree().blocks[0]!.attrs!.media).toBe(5);
});

it("按钮链接草稿随同一工具栏跨手机断点和顶部偏好移动，提交后写回原按钮", async () => {
  act(() => mounted.destroy());
  const resize = viewport(782);
  await act(async () => {
    mounted = startApp(host, context, data, CORE_BLOCKS, {
      ...emptyPost("posts"),
      id: 7,
      body: {
        v: 1,
        blocks: [
          {
            id: "buttons",
            type: "core/buttons",
            children: [{ id: "button", type: "core/button", attrs: { text: "按钮" } }],
          },
        ],
      },
    });
  });
  const app = mounted.services;
  const { view } = app.store.canvas;
  await act(async () => {
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 2)));
    view.focus();
    view.dom.dispatchEvent(
      new KeyboardEvent("keydown", { key: "k", ctrlKey: true, bubbles: true, cancelable: true }),
    );
    await vi.advanceTimersByTimeAsync(0);
  });
  const wrap = host.querySelector<HTMLElement>(".npe-wbt-wrap")!;
  const toolbarHost = wrap.parentElement!;
  const draft = document.querySelector<HTMLInputElement>('.npe-wlink [role="combobox"]')!;
  expect(draft).not.toBeNull();
  await act(async () => {
    draft.value = "/跨断点草稿";
    draft.dispatchEvent(new Event("input", { bubbles: true }));
    await vi.advanceTimersByTimeAsync(0);
  });
  for (const step of [
    { width: 781, fixedToolbar: false, destination: ".npe-phone-tools" },
    { width: 781, fixedToolbar: true, destination: ".npe-phone-tools" },
    { width: 782, fixedToolbar: true, destination: "#npe-toolbar-dock" },
    { width: 782, fixedToolbar: false, destination: ".npe-app__frame" },
  ]) {
    await act(async () => {
      app.ui.set({ fixedToolbar: step.fixedToolbar });
      resize(step.width);
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(host.querySelector(".npe-wbt-wrap")).toBe(wrap);
    expect(wrap.parentElement).toBe(toolbarHost);
    expect(toolbarHost.parentElement).toBe(host.querySelector(step.destination));
    expect(document.querySelector('.npe-wlink [role="combobox"]')).toBe(draft);
    expect(draft.value).toBe("/跨断点草稿");
    expect(document.activeElement).toBe(draft);
    expect(app.store.canvas.getTree().blocks[0]!.children![0]!.attrs!.url).toBeFalsy();
  }
  await act(async () => {
    document.querySelector<HTMLButtonElement>(".npe-wlink__actions .is-primary")!.click();
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(app.store.canvas.getTree().blocks[0]!.children![0]!.attrs!.url).toBe("/跨断点草稿");
});

it("全局样式按实体待保存：取消不写入、分开勾选、失败阻止文章写入并可重试撤销", async () => {
  const app = mounted.services;
  const globals = blockGlobals(app.store);
  const originalFetch = vi.mocked(fetch).getMockImplementation()!;
  let failStyles = true;
  vi.mocked(fetch).mockImplementation(async (url, init) => {
    if (String(url).endsWith("/block-styles")) {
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
  expect(requests[0]!.url).not.toContain("block-styles");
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
  expect(requests[1]!.url).toContain("block-styles");
  expect(host.querySelector(".npe-site-changes [role=alert]")).not.toBeNull();
  expect(checkboxes()).toHaveLength(2);
  expect(app.post.isDirty()).toBe(true);
  failStyles = false;
  await act(async () => {
    saveButton().click();
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(requests.slice(2).map((request) => request.url)).toEqual([
    "/api/v1/admin/themes/active/block-styles",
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
  expect(requests.at(-1)!.url).toContain("block-styles");
  expect(globals.pending).toBe(false);
  expect(app.post.isDirty()).toBe(true);
});

it("同一文章混合暂存文字和分隔符样式，撤销只恢复对应块，统一幂等保存且保留未选属性", async () => {
  const { store } = mounted.services;
  const globals = blockGlobals(store);
  const originalFetch = vi.mocked(fetch).getMockImplementation()!;
  vi.mocked(fetch).mockImplementation(async (url, init) => {
    if (!String(url).endsWith("/block-styles")) return originalFetch(url, init);
    if (init?.method === "PATCH") {
      const body = JSON.parse(String(init.body));
      requests.push({ url: String(url), body });
      return new Response(JSON.stringify({ theme: "test", version: 3, values: body.changes }));
    }
    return new Response(
      JSON.stringify({
        theme: "test",
        version: 2,
        values: { "core/paragraph": { color: "#111111", marginRight: "6px" } },
        inherited: { "core/paragraph": { marginRight: "4px" } },
      }),
    );
  });
  await act(async () => {
    store.canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "p",
          type: "core/paragraph",
          attrs: {
            text: "段落",
            customGradient: "linear-gradient(#123,#fff)",
            customBackgroundColor: "#ffcc00",
            customTextColor: "#234567",
            customFontSize: "21px",
            lineHeight: "1.6",
            customMarginTop: "12px",
            customCss: "text-decoration: underline;",
            anchor: "local",
            className: "my-class",
            pluginHint: { keep: true },
          },
        },
        {
          id: "h",
          type: "core/heading",
          attrs: {
            text: "标题",
            gradient: "sunset",
            customGradient: "linear-gradient(#000,#fff)",
            level: 3,
            textColor: "primary",
            fontSize: "large",
            lineHeight: "1.8",
            customMarginRight: "10px",
            customMarginLeft: "5px",
          },
        },
        {
          id: "sep",
          type: "core/separator",
          attrs: { customBackgroundColor: "#abcdef", opacity: "css" },
        },
        {
          id: "sibling",
          type: "core/paragraph",
          attrs: { text: "邻块", customTextColor: "#123456", customFontSize: "20px" },
        },
      ],
    });
    const p = store.state.doc.child(0);
    const rows = await globals.review(p);
    expect(rows.map((row) => row.id)).toEqual([
      "gradient",
      "background",
      "color",
      "fontSize",
      "lineHeight",
      "margin",
    ]);
    expect(rows[0]?.next).toBe("linear-gradient(#123,#fff)");
    expect(rows.find((row) => row.id === "color")?.current).toBe("#111111");
    expect(rows.at(-1)?.next).toBe("12px — — —");
    expect(
      globals.apply(
        "p",
        rows.filter((row) => !["color", "lineHeight"].includes(row.id)),
      ),
    ).toBe(true);
    expect(store.state.doc.child(0).attrs.customFontSize).toBeNull();
    expect(store.state.doc.child(0).attrs.customTextColor).toBe("#234567");
    store.setPalette({
      ...store.palette,
      colors: [{ slug: "primary", name: "主色", value: "#00f" }],
      fontSizes: [{ slug: "large", name: "大", value: "2rem" }],
    });
    const headingRows = await globals.review(store.state.doc.child(1));
    expect(headingRows.find((row) => row.id === "color")?.next).toBe("主色");
    expect(headingRows.find((row) => row.id === "fontSize")?.next).toBe("大");
    expect(headingRows.at(-1)?.next).toBe("— 10px — 5px");
    expect(globals.apply("h", headingRows)).toBe(true);
    expect(globals.undo()).toBe(true);
    expect(store.state.doc.child(1).attrs.fontSize).toBe("large");
    expect(store.state.doc.child(0).attrs.customFontSize).toBeNull();
    expect(globals.apply("h", await globals.review(store.state.doc.child(1)))).toBe(true);
    expect(globals.apply("sep", await globals.review(store.state.doc.child(2)))).toBe(true);
  });
  const preview = Array.from(document.head.querySelectorAll("style"))
    .map((style) => style.textContent)
    .join("\n");
  expect(preview).toContain(".np-block-paragraph");
  expect(preview).toContain(".np-block-heading");
  expect(preview).toContain(".np-block-separator");
  expect(preview).toContain("margin-right:4px");
  await act(async () => {
    await globals.save();
    await globals.save();
  });
  expect(requests).toHaveLength(1);
  expect(requests[0]!.body).toEqual({
    theme: "test",
    version: 2,
    changes: {
      "core/paragraph": {
        gradient: "linear-gradient(#123,#fff)",
        backgroundColor: "#ffcc00",
        fontSize: "21px",
        marginTop: "12px",
        marginRight: "",
        marginBottom: "",
        marginLeft: "",
      },
      "core/heading": {
        gradient: "var(--wp--preset--gradient--sunset)",
        color: "var(--np-color-primary)",
        fontSize: "var(--np-font-size-large)",
        lineHeight: "1.8",
        marginTop: "",
        marginRight: "10px",
        marginBottom: "",
        marginLeft: "5px",
      },
      "core/separator": { backgroundColor: "#abcdef" },
    },
  });
  expect(globals.pending).toBe(false);
  expect(store.canvas.getTree().blocks[0]!.attrs).toMatchObject({
    text: "段落",
    customTextColor: "#234567",
    lineHeight: "1.6",
    customCss: "text-decoration: underline;",
    anchor: "local",
    className: "my-class",
    pluginHint: { keep: true },
  });
  expect(store.canvas.getTree().blocks[1]!.attrs).toMatchObject({ text: "标题", level: 3 });
  expect(store.canvas.getTree().blocks[3]!.attrs).toMatchObject({
    text: "邻块",
    customTextColor: "#123456",
    customFontSize: "20px",
  });
  await act(async () => {
    store.canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "changed-type",
          type: "core/paragraph",
          attrs: {
            text: "原段落",
            customBackgroundColor: "#abcdef",
            customTextColor: "#123456",
            customFontSize: "bad",
          },
        },
      ],
    });
    store.canvas.view.dispatch(
      store.state.tr.setNodeAttribute(0, BINDINGS_ATTR, { customTextColor: { source: "test" } }),
    );
    const rows = await globals.review(store.state.doc.firstChild!);
    expect(rows.map((row) => row.id)).toEqual(["background"]);
    const changeType = () =>
      store.canvas.setTree({
        v: 1,
        blocks: [
          { id: "changed-type", type: "core/heading", attrs: { text: "同 ID 的新标题", level: 2 } },
        ],
      });
    changeType();
    expect(globals.apply("changed-type", rows)).toBe(false);
    store.canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "changed-type",
          type: "core/paragraph",
          attrs: { text: "原段落", customBackgroundColor: "#abcdef" },
        },
      ],
    });
    expect(globals.apply("changed-type", await globals.review(store.state.doc.firstChild!))).toBe(
      true,
    );
    changeType();
    expect(globals.undo()).toBe(true);
    expect(store.state.doc.firstChild!.attrs.customBackgroundColor).toBeNull();
    expect(globals.pending).toBe(false);
  });
});

it("元素全局审阅只移除所选默认文字叶子，撤销保留pending期间的hover和单独标题修改", async () => {
  const { store } = mounted.services;
  const globals = blockGlobals(store);
  const elements = {
    link: { color: { text: "#123456" }, ":hover": { color: { text: "#654321" } } },
    heading: { color: { text: "#abcdef", background: "#fff" } },
    h2: { color: { text: "#112233" } },
    future: { keep: true },
  };
  vi.mocked(fetch).mockImplementation(
    async () =>
      new Response(
        JSON.stringify({
          theme: "elements",
          version: 1,
          values: { "core/quote": { linkColor: "#000000", headingColor: "#333333" } },
        }),
      ),
  );
  await act(async () => {
    store.canvas.setTree({
      v: 1,
      blocks: [
        { id: "elements", type: "core/quote", attrs: { text: '<a href="/a">链接</a>', elements } },
      ],
    });
    const node = () => store.state.doc.firstChild!;
    const rows = await globals.review(node());
    expect(rows.map((row) => [row.id, row.current, row.next])).toEqual([
      ["linkColor", "#000000", "#123456"],
      ["headingColor", "#333333", "#abcdef"],
    ]);
    expect(globals.pending).toBe(false);
    expect(
      globals.apply(
        "elements",
        rows.filter((row) => row.id === "linkColor"),
      ),
    ).toBe(true);
    expect(node().attrs.elements).toMatchObject({
      link: { ":hover": elements.link[":hover"] },
      heading: elements.heading,
      h2: elements.h2,
      future: elements.future,
    });
    expect(elementTextColor(node().attrs.elements, "link")).toBeNull();
    const preview = [...document.head.querySelectorAll("style")]
      .map((style) => style.textContent)
      .join("\n");
    expect(preview).toContain("a:where(:not(.np-button,.wp-element-button,.wp-block-button__link)){color:#123456}");
    const updated = setElementTextColor(node().attrs.elements, "h2", "#eeeeee");
    store.canvas.view.dispatch(
      store.state.tr.setNodeAttribute(
        0,
        "elements",
        setElementTextColor(updated, "link", "#999999", true),
      ),
    );
    expect(globals.undo()).toBe(true);
    expect(elementTextColor(node().attrs.elements, "link")).toBe("#123456");
    expect(elementTextColor(node().attrs.elements, "h2")).toBe("#eeeeee");
    expect(node().attrs.elements.link[":hover"].color.text).toBe("#999999");
    const both = await globals.review(node());
    expect(globals.apply("elements", both)).toBe(true);
    expect(elementTextColor(node().attrs.elements, "heading")).toBeNull();
    store.canvas.view.dispatch(
      store.state.tr.setNodeAttribute(
        0,
        "elements",
        setElementTextColor(node().attrs.elements, "link", "#777777"),
      ),
    );
    expect(globals.undo()).toBe(true);
    expect(elementTextColor(node().attrs.elements, "link")).toBe("#777777");
    expect(elementTextColor(node().attrs.elements, "heading")).toBe("#abcdef");
    store.canvas.view.dispatch(
      store.state.tr.setNodeAttribute(0, BINDINGS_ATTR, { elements: { source: "test/elements" } }),
    );
    expect(await globals.review(node())).toEqual([]);
  });
});

it("引用背景图片与尺寸分别审阅，预览安全继承，失败可重试且保留未选字段与绑定", async () => {
  const { store } = mounted.services;
  const globals = blockGlobals(store);
  const image = { url: "/uploads/quote.png", id: 7, source: "core-media", title: "风景" };
  const inherited = JSON.stringify({ url: "/uploads/inherited.png" });
  let fail = true;
  const writes: Record<string, unknown>[] = [];
  vi.mocked(fetch).mockImplementation(async (_url, init) => {
    if (init?.method === "PATCH") {
      writes.push(JSON.parse(String(init.body)));
      if (fail) return new Response("{}", { status: 409 });
      return new Response(
        JSON.stringify({
          theme: "theme",
          version: 3,
          values: { "core/quote": { backgroundImage: JSON.stringify(image) } },
        }),
      );
    }
    return new Response(
      JSON.stringify({
        theme: "theme",
        version: 2,
        values: { "core/quote": { backgroundImage: inherited } },
        inherited: { "core/quote": { backgroundImage: inherited } },
      }),
    );
  });
  await act(async () => {
    store.canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "quote-bg",
          type: "core/quote",
          attrs: {
            text: "引用",
            backgroundImage: image,
            backgroundSize: "180px",
            backgroundPosition: "25% 50%",
            backgroundRepeat: "no-repeat",
            backgroundAttachment: "fixed",
            customGradient: "linear-gradient(90deg, #000 0%, #fff 100%)",
          },
        },
      ],
    });
    const node = () => store.state.doc.firstChild!;
    const rows = await globals.review(node());
    expect(rows.map((row) => row.id)).toEqual(["gradient", "backgroundImage", "backgroundSize"]);
    expect(rows.find((row) => row.id === "backgroundImage")).toMatchObject({
      current: inherited,
      next: JSON.stringify(image),
    });
    expect(rows.find((row) => row.id === "backgroundSize")).toMatchObject({
      current: "cover",
      next: "180px",
    });
    expect(writes).toEqual([]);
    expect(globals.pending).toBe(false);
    const imageRows = rows.filter((row) => row.id === "backgroundImage");
    expect(globals.apply("quote-bg", imageRows)).toBe(true);
    expect(node().attrs).toMatchObject({
      backgroundImage: null,
      backgroundSize: "180px",
      backgroundPosition: "25% 50%",
      backgroundRepeat: "no-repeat",
      backgroundAttachment: "fixed",
    });
    const preview = () =>
      [...document.head.querySelectorAll("style")].map((style) => style.textContent).join("\n");
    expect(preview()).toContain('background-image:url("/uploads/quote.png")');
    expect(preview()).not.toContain("core-media");
    expect(globals.undo()).toBe(true);
    expect(node().attrs.backgroundImage).toEqual(image);
    expect(globals.pending).toBe(false);
    let again = await globals.review(node());
    expect(
      globals.apply(
        "quote-bg",
        again.filter((row) => row.id === "backgroundSize"),
      ),
    ).toBe(true);
    expect(preview()).toContain("background-size:180px auto");
    expect(node().attrs.backgroundImage).toEqual(image);
    expect(globals.undo()).toBe(true);
    store.canvas.view.dispatch(
      store.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
        backgroundSize: { source: "theme/size" },
      }),
    );
    again = await globals.review(node());
    expect(again.map((row) => row.id)).not.toContain("backgroundSize");
    expect(
      globals.apply(
        "quote-bg",
        again.filter((row) => row.id === "backgroundImage"),
      ),
    ).toBe(true);
    await expect(globals.save()).rejects.toThrow();
    expect(globals.pending).toBe(true);
    fail = false;
    await globals.save();
    expect(writes).toEqual(
      [1, 2].map(() => ({
        theme: "theme",
        version: 2,
        changes: { "core/quote": { backgroundImage: JSON.stringify(image) } },
      })),
    );
    expect(globals.pending).toBe(false);
    expect(node().attrs).toMatchObject({ backgroundImage: null, backgroundSize: "180px" });
  });
});

it("引用全局审阅遵循 WP 四行顺序，读主题默认并保护独立对齐、绑定及未选局部值", async () => {
  const { store } = mounted.services;
  const globals = blockGlobals(store);
  const defaults = document.createElement("style");
  defaults.textContent =
    ".npe-canvas .npe-doc .np-block-quote{--np-child-block-gap:20px;padding:20px 30px;font-size:27px;min-height:0px}";
  document.head.append(defaults);
  let version = 2;
  const writes: unknown[] = [];
  vi.mocked(fetch).mockImplementation(async (_url, init) => {
    if (init?.method === "PATCH") {
      writes.push(JSON.parse(String(init.body)));
      return new Response("{}", { status: 409 });
    }
    return new Response(
      JSON.stringify({ theme: "quote-theme", version, values: {}, inherited: {} }),
    );
  });
  const attrs = {
    text: "正文",
    citation: "<作者> & ",
    align: "left",
    textAlign: "center",
    customBlockGap: "18px",
    minHeight: "240px",
    customFontSize: "23px",
    customPaddingTop: "12px",
    customPaddingRight: "16px",
    customPaddingBottom: "20px",
    customPaddingLeft: "24px",
    anchor: "quote",
    future: { keep: true },
  };
  try {
    await act(async () => {
      store.canvas.setTree({ v: 1, blocks: [{ id: "quote", type: "core/quote", attrs }] });
      const node = () => store.state.doc.firstChild!;
      let rows = await globals.review(node());
      expect(rows.map((row) => [row.id, row.current, row.next])).toEqual([
        ["blockGap", "20px", "18px"],
        ["fontSize", "27px", "23px"],
        ["minHeight", "—", "240px"],
        ["padding", "20px 30px", "12px 16px 20px 24px"],
      ]);
      expect(globals.pending).toBe(false);
      expect(writes).toEqual([]);
      expect(
        globals.apply(
          "quote",
          rows.filter((row) => ["blockGap", "minHeight"].includes(row.id)),
        ),
      ).toBe(true);
      expect(node().attrs).toMatchObject({
        customBlockGap: null,
        blockGap: null,
        minHeight: null,
        align: "left",
        textAlign: "center",
        citation: attrs.citation,
        customFontSize: "23px",
        customPaddingTop: "12px",
      });
      const preview = () =>
        [...document.head.querySelectorAll("style")].map((style) => style.textContent).join("\n");
      expect(preview()).toContain("--np-child-block-gap:18px");
      expect(preview()).toContain("min-height:240px");
      expect(preview()).not.toContain("text-align:center");
      expect(globals.undo()).toBe(true);
      expect(node().attrs).toMatchObject({ customBlockGap: "18px", minHeight: "240px" });
      expect(globals.pending).toBe(false);
      const change = (patch: Record<string, unknown>) =>
        store.canvas.view.dispatch(
          store.state.tr.setNodeMarkup(0, undefined, { ...node().attrs, ...patch }),
        );
      // 不对称四边不能被错误缩成两项或三项。
      change({
        customPaddingTop: "12px",
        customPaddingRight: "12px",
        customPaddingBottom: "20px",
        customPaddingLeft: "24px",
      });
      expect((await globals.review(node())).find((row) => row.id === "padding")?.next).toBe(
        "12px 12px 20px 24px",
      );
      change({ customPaddingBottom: "12px" });
      expect((await globals.review(node())).find((row) => row.id === "padding")?.next).toBe(
        "12px 12px 12px 24px",
      );
      change({ minHeight: "-1px", customBlockGap: "-2px" });
      rows = await globals.review(node());
      expect(rows.map((row) => row.id)).not.toContain("minHeight");
      expect(rows.map((row) => row.id)).not.toContain("blockGap");
      change({
        blockGap: "40",
        customBlockGap: "18px",
        minHeight: "240px",
        [BINDINGS_ATTR]: { minHeight: { source: "theme/minimum" } },
      });
      store.setPalette({
        ...store.palette,
        spacing: [{ slug: "40", name: "主题间距", value: "2rem" }],
      });
      rows = await globals.review(node());
      expect(rows.find((row) => row.id === "blockGap")?.next).toBe("2rem");
      expect(rows.map((row) => row.id)).not.toContain("minHeight");
      expect(
        globals.apply(
          "quote",
          rows.filter((row) => row.id === "blockGap"),
        ),
      ).toBe(true);
      expect(node().attrs.minHeight).toBe("240px");
      expect(preview()).toContain("--np-child-block-gap:var(--np-spacing-40)");
      await expect(globals.save()).rejects.toThrow();
      expect(writes).toEqual([
        {
          theme: "quote-theme",
          version: 2,
          changes: { "core/quote": { blockGap: "var(--np-spacing-40)" } },
        },
      ]);
      expect(globals.pending).toBe(true);
      version = 3;
      await expect(globals.review(node())).rejects.toThrow();
      expect(globals.undo()).toBe(true);
      expect(node().attrs).toMatchObject({
        blockGap: "40",
        customBlockGap: "18px",
        minHeight: "240px",
      });
      store.canvas.setTree({
        v: 1,
        blocks: [
          {
            id: "align-only",
            type: "core/quote",
            attrs: { text: "对齐", align: "left", textAlign: "right" },
          },
        ],
      });
      expect(hasGlobalStyleChanges(store.state.doc.firstChild!)).toBe(false);
    });
  } finally {
    defaults.remove();
  }
});

it("按钮组两轴共用一行审阅，保留继承间距与未知数据，撤销不覆盖后来的局部编辑", async () => {
  const { store } = mounted.services;
  const globals = blockGlobals(store);
  const buttonGap = { left: "var:preset|spacing|40", future: "keep" };
  vi.mocked(fetch).mockResolvedValue(
    new Response(
      JSON.stringify({
        theme: "theme",
        version: 1,
        values: { "core/buttons": { rowGap: "16px", columnGap: "16px" } },
      }),
    ),
  );
  await act(async () => {
    store.setPalette({ ...store.palette, spacing: [{ slug: "40", name: "普通", value: "2rem" }] });
    store.canvas.setTree({
      v: 1,
      blocks: [{ type: "core/buttons", id: "buttons", attrs: { buttonGap } }],
    });
    const node = () => store.state.doc.firstChild!;
    const rows = await globals.review(node());
    expect(rows).toEqual([{ id: "blockGap", current: "16px", next: "16px - 2rem" }]);
    expect(globals.apply("buttons", rows)).toBe(true);
    expect(node().attrs.buttonGap).toEqual({ future: "keep" });
    const preview = [...document.head.querySelectorAll("style")]
      .map((style) => style.textContent)
      .join("");
    expect(preview).toContain("column-gap:var(--np-spacing-40)");
    store.canvas.view.dispatch(
      store.state.tr.setNodeAttribute(0, "buttonGap", { future: "keep", top: "6px" }),
    );
    expect(globals.undo()).toBe(true);
    expect(node().attrs.buttonGap).toEqual({ ...buttonGap, top: "6px" });
  });
});

it("只提升所选单边框，保护绑定、扩展记录和局部圆角", async () => {
  const { store } = mounted.services;
  const globals = blockGlobals(store);
  const attrs = {
    text: "单边框",
    borderTop: { color: "#778899", width: "1px" },
    borderRight: { width: "3px" },
    borderBottom: { width: "4px", pluginHint: true },
    borderRadius: { topLeft: "1px", topRight: "2px", bottomLeft: "3px", bottomRight: "4px" },
  };
  await act(async () => {
    store.canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "edge",
          type: "core/paragraph",
          attrs,
          bindings: { borderRight: { source: "test" } },
        },
      ],
    });
    vi.mocked(fetch).mockResolvedValueOnce(
      new Response(JSON.stringify({ theme: "test", version: 1, values: {} })),
    );
    const rows = await globals.review(store.state.doc.child(0));
    expect(rows.map((row) => [row.id, row.next])).toEqual([
      ["borderTop", "1px solid #778899"],
      ["borderRadius", "1px 2px 4px 3px"],
    ]);
    expect(
      globals.apply(
        "edge",
        rows.filter((row) => row.id === "borderTop"),
      ),
    ).toBe(true);
    expect(store.state.doc.child(0).attrs.borderTop).toBeNull();
    expect(store.state.doc.child(0).attrs.borderBottom).toEqual(attrs.borderBottom);
    expect(store.state.doc.child(0).attrs.borderRadius).toEqual(attrs.borderRadius);
    expect(globals.undo()).toBe(true);
    expect(store.state.doc.child(0).attrs.borderTop).toEqual(attrs.borderTop);
  });
});

it("十三行文字样式按预设和四边解析，绑定整组保护，撤销及混合保存保留未选行", async () => {
  const { store } = mounted.services;
  const globals = blockGlobals(store);
  const fetchOther = vi.mocked(fetch).getMockImplementation()!;
  vi.mocked(fetch).mockImplementation(async (url, init) => {
    if (!String(url).endsWith("/block-styles")) return fetchOther(url, init);
    if (init?.method === "PATCH") {
      const body = JSON.parse(String(init.body));
      requests.push({ url: String(url), body });
    }
    return new Response(
      JSON.stringify({
        theme: "test",
        version: 2,
        values: {
          "core/paragraph": {
            fontFamily: "var(--np-font-family-body)",
            textAlign: "right",
            paddingTop: "2px",
          },
        },
        inherited: {},
      }),
    );
  });
  const attrs = {
    text: "完整样式",
    customBackgroundColor: "#ffcc00",
    customTextColor: "#234567",
    fontFamily: "body",
    customFontSize: "21px",
    fontStyle: "italic",
    fontWeight: "700",
    lineHeight: "1.6",
    customMarginTop: "12px",
    padding: "20",
    customPaddingLeft: "5px",
    paddingRight: "40",
    align: "left",
    blockWidth: "wide",
    textDecoration: "underline",
    textTransform: "uppercase",
    letterSpacing: "1.2px",
    customCss: "opacity: 0.8;",
    className: "keep-local",
  };
  await act(async () => {
    store.setPalette({
      ...store.palette,
      fontFamilies: [{ slug: "body", name: "正文", value: "Manrope" }],
      spacing: [
        { slug: "20", name: "小", value: "8px" },
        { slug: "40", name: "大", value: "16px" },
      ],
    });
    store.canvas.setTree({
      v: 1,
      blocks: [
        { id: "p13", type: "core/paragraph", attrs },
        {
          id: "h13",
          type: "core/heading",
          attrs: {
            text: "标题",
            fontStyle: "italic",
            fontWeight: "400",
            align: "right",
            blockWidth: "full",
          },
        },
        {
          id: "sep13",
          type: "core/separator",
          attrs: {
            customBackgroundColor: "#abcdef",
            customGradient: "linear-gradient(90deg, #000000 0%, #ffffff 100%)",
            customMarginTop: "1px",
          },
        },
        {
          id: "sibling13",
          type: "core/paragraph",
          attrs: {
            text: "邻块",
            padding: "20",
            paddingRight: "40",
            fontFamily: "body",
            align: "center",
          },
        },
      ],
    });
    let rows = await globals.review(store.state.doc.child(0));
    const ids = [
      "background",
      "color",
      "fontFamily",
      "fontSize",
      "fontStyle",
      "fontWeight",
      "lineHeight",
      "margin",
      "padding",
      "textAlign",
      "textDecoration",
      "textTransform",
      "letterSpacing",
    ];
    expect(rows.map((row) => row.id)).toEqual(ids);
    expect(rows.find((row) => row.id === "fontFamily")).toMatchObject({
      current: "正文",
      next: "正文",
    });
    expect(rows.find((row) => row.id === "padding")?.next).toBe("8px 16px 8px 5px");
    expect(rows.find((row) => row.id === "textAlign")).toMatchObject({
      current: "right",
      next: "left",
    });
    expect(globals.pending).toBe(false);
    expect(store.canvas.getTree().blocks[0]!.attrs).toMatchObject(attrs);
    expect(requests).toHaveLength(0);
    // 审阅期间新增绑定使原来的整组 padding 确认失效，其他排版行仍独立可选。
    store.canvas.view.dispatch(
      store.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
        customPaddingTop: { source: "test" },
        fontStyle: { source: "test" },
      }),
    );
    expect(
      globals.apply(
        "p13",
        rows.filter((row) => row.id === "padding"),
      ),
    ).toBe(false);
    const boundRows = await globals.review(store.state.doc.child(0));
    expect(boundRows.map((row) => row.id)).toEqual(
      ids.filter((id) => !["padding", "fontStyle"].includes(id)),
    );
    expect(store.state.doc.child(0).attrs.padding).toBe("20");
    expect(store.state.doc.child(0).attrs.customPaddingLeft).toBe("5px");
    store.canvas.view.dispatch(store.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {}));
    rows = await globals.review(store.state.doc.child(0));
    expect(globals.apply("p13", rows)).toBe(true);
    expect(store.state.doc.child(0).attrs.padding).toBeNull();
    expect(store.state.doc.child(0).attrs.customPaddingLeft).toBeNull();
    expect(store.state.doc.child(0).attrs.align).toBeNull();
    expect(store.state.doc.child(0).attrs.blockWidth).toBe("wide");
    expect(globals.undo()).toBe(true);
    expect(store.canvas.getTree().blocks[0]!.attrs).toMatchObject(attrs);
    expect(globals.pending).toBe(false);
    expect(
      globals.apply(
        "p13",
        (await globals.review(store.state.doc.child(0))).filter(
          (row) => row.id !== "letterSpacing",
        ),
      ),
    ).toBe(true);
    const headingRows = await globals.review(store.state.doc.child(1));
    expect(headingRows.map((row) => row.id)).toEqual(["fontStyle", "fontWeight", "textAlign"]);
    expect(
      globals.apply(
        "h13",
        headingRows.filter((row) => row.id === "fontWeight"),
      ),
    ).toBe(true);
    const separatorRows = await globals.review(store.state.doc.child(2));
    expect(separatorRows.map((row) => row.id)).toEqual(["gradient", "background", "margin"]);
    expect(globals.apply("sep13", separatorRows)).toBe(true);
  });
  const css = Array.from(document.head.querySelectorAll("style"))
    .map((style) => style.textContent)
    .join("\n");
  for (const declaration of [
    "font-family:var(--np-font-family-body)",
    "font-style:italic",
    "font-weight:700",
    "padding-left:5px",
    "text-align:left",
    "text-decoration:underline",
    "text-transform:uppercase",
  ])
    expect(css).toContain(declaration);
  expect(css).toContain('[class~="has-padding-20"]');
  expect(css).toContain('[class*="has-padding-right-"]');
  expect(css).not.toContain("letter-spacing:1.2px");
  await act(async () => {
    await globals.save();
    await globals.save();
  });
  const styleRequests = requests.filter((request) => request.url.endsWith("/block-styles"));
  expect(styleRequests).toHaveLength(1);
  expect(styleRequests[0]!.body).toMatchObject({
    changes: {
      "core/paragraph": {
        fontFamily: "var(--np-font-family-body)",
        fontStyle: "italic",
        fontWeight: "700",
        paddingTop: "var(--np-spacing-20)",
        paddingRight: "var(--np-spacing-40)",
        paddingBottom: "var(--np-spacing-20)",
        paddingLeft: "5px",
        textAlign: "left",
        textDecoration: "underline",
        textTransform: "uppercase",
      },
      "core/heading": { fontWeight: "400" },
      "core/separator": { backgroundColor: "#abcdef", marginTop: "1px", marginBottom: "" },
    },
  });
  const changes = styleRequests[0]!.body.changes as Record<string, Record<string, string>>;
  expect(changes["core/paragraph"]).not.toHaveProperty("letterSpacing");
  expect(changes["core/heading"]).not.toHaveProperty("fontStyle");
  expect(store.canvas.getTree().blocks[0]!.attrs).toMatchObject({
    letterSpacing: "1.2px",
    blockWidth: "wide",
    customCss: "opacity: 0.8;",
    className: "keep-local",
  });
  expect(store.canvas.getTree().blocks[1]!.attrs).toMatchObject({
    fontStyle: "italic",
    align: "right",
    blockWidth: "full",
  });
  expect(store.canvas.getTree().blocks[3]!.attrs).toMatchObject({
    padding: "20",
    paddingRight: "40",
    fontFamily: "body",
    align: "center",
  });
  await act(async () => {
    store.canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "invalid13",
          type: "core/paragraph",
          attrs: {
            text: "无效值",
            fontFamily: "'Arbitrary font'",
            fontWeight: "1001",
            fontStyle: "oblique",
            customPaddingLeft: "-3px",
            letterSpacing: "2px; color:red",
            textDecoration: "blink",
            textTransform: "invalid",
          },
        },
      ],
    });
    expect(await globals.review(store.state.doc.firstChild!)).toEqual([]);
    expect(globals.pending).toBe(false);
  });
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

it("整页代码的无效区块保留输入，挡住保存与预览，未改正文往返保留撤销", async () => {
  const app = mounted.services;
  const view = app.store.canvas.view;
  await act(() => view.dispatch(view.state.tr.insertText("已有输入", 1)));
  const previousDepth = undoDepth(view.state);
  expect(previousDepth).toBeGreaterThan(0);
  await act(() => switchEditorMode(app, "code"));
  await act(() => switchEditorMode(app, "visual"));
  expect(undoDepth(view.state)).toBe(previousDepth);

  await act(() => switchEditorMode(app, "code"));
  const code = host.querySelector<HTMLTextAreaElement>("#npe-code-editor-body")!;
  const setSource = (value: string) => act(() => {
    code.value = value;
    code.dispatchEvent(new Event("input", { bubbles: true }));
  });
  const broken = '{"v":1,"blocks":[null]}';
  const popup = vi.spyOn(window, "open").mockReturnValue(null);
  try {
    await setSource(broken);
    const count = requests.length;
    await act(async () => {
      switchEditorMode(app, "visual");
      expect(await app.post.save("draft")).toEqual({ ok: false });
      openPreview(app);
    });
    expect(app.ui.get().mode).toBe("code");
    expect(code.value).toBe(broken);
    expect(code.getAttribute("aria-invalid")).toBe("true");
    expect(code.getAttribute("aria-describedby")).toBe(host.querySelector(".npe-code-editor__error")!.id);
    expect(document.activeElement).toBe(code);
    expect(requests).toHaveLength(count);
    expect(popup).not.toHaveBeenCalled();
    expect(app.post.isDirty()).toBe(true);
    expect(app.store.canvas.getTree().blocks[0]?.attrs?.["text"]).toContain("已有输入");

    // 旧草稿仅含 blocks 时仍可提交，并且同一个缓冲区只应用一次。
    await setSource('{"blocks":[{"type":"core/paragraph","attrs":{"text":"已修复"}}]}');
    await act(() => switchEditorMode(app, "visual"));
    expect(app.ui.get().mode).toBe("visual");
    expect(app.store.canvas.getTree().blocks[0]?.attrs?.["text"]).toBe("已修复");
  } finally {
    popup.mockRestore();
  }
});

it("图片尺寸在正式保存处分开撤销，失败与自动保存仍合组，在途编辑和卸载不丢失状态", async () => {
  const initialBody = {
    v: 1 as const,
    blocks: [
      { id: "image", type: "core/image", attrs: {
        src: "/saved.jpg", width: "240px", height: "150px", caption: "保留说明",
        alt: "保留替代文本", link: "/preserved", customMarginTop: "12px",
      } },
      { id: "sibling", type: "core/paragraph", attrs: { text: "保留兄弟段落" } },
    ],
  };
  const restart = async () => {
    await act(async () => {
      mounted.destroy();
      mounted = startApp(host, context, data, CORE_BLOCKS, {
        ...emptyPost("posts"), id: 7, body: initialBody,
      });
    });
    const app = mounted.services;
    const { canvas } = app.store;
    const { view } = canvas;
    const snapshot = () => ({ tree: canvas.getTree(), pm: view.state.doc.toJSON() });
    const expectSnapshot = (expected: ReturnType<typeof snapshot>) => {
      expect(snapshot()).toEqual(expected);
    };
    const dimension = async (width: string) => {
      await act(async () => {
        expect(setImageDimensions(view.state.doc.firstChild!, {
          width, height: "150px", aspectRatio: null, scale: "cover",
        })(view.state, view.dispatch, view)).toBe(true);
      });
    };
    const history = async (command: typeof undo) => {
      let changed = false;
      await act(async () => { changed = command(view.state, view.dispatch); });
      return changed;
    };
    return { app, canvas, view, snapshot, expectSnapshot, dimension, history };
  };
  // 全树与 PM 文档共同验证：说明、旁侧属性及兄弟块不能被保存边界覆盖。
  for (const nextWidth of ["160px", "auto"]) {
    const scene = await restart();
    const baseline = scene.snapshot();
    await scene.dimension("180px");
    const saved = scene.snapshot();
    await act(async () => { expect((await scene.app.post.save("save")).ok).toBe(true); });
    expect(requests.at(-1)?.body.body).toEqual(saved.tree);
    expect(scene.app.post.isDirty()).toBe(false);
    await scene.dimension(nextWidth);
    const edited = scene.snapshot();
    expect(scene.app.post.isDirty()).toBe(true);
    expect(await scene.history(undo)).toBe(true);
    scene.expectSnapshot(saved);
    expect(scene.app.post.isDirty()).toBe(false);
    expect(await scene.history(undo)).toBe(true);
    scene.expectSnapshot(baseline);
    expect(scene.app.post.isDirty()).toBe(true);
    expect(await scene.history(undo)).toBe(false);
    expect(await scene.history(redo)).toBe(true);
    scene.expectSnapshot(saved);
    expect(scene.app.post.isDirty()).toBe(false);
    expect(await scene.history(redo)).toBe(true);
    scene.expectSnapshot(edited);
  }
  const originalFetch = vi.mocked(fetch).getMockImplementation()!;
  for (const kind of ["failed", "autosave"] as const) {
    const scene = await restart();
    const baseline = scene.snapshot();
    await scene.dimension("180px");
    await act(async () => {
      if (kind === "failed") {
        vi.mocked(fetch).mockImplementationOnce(async () => new Response("{}", { status: 500 }));
        expect((await scene.app.post.save("save")).ok).toBe(false);
      } else {
        expect(await scene.app.autosave.current!.flush()).toBe(true);
        expect(requests.at(-1)?.url).toContain("/autosave");
      }
    });
    await scene.dimension("160px");
    const edited = scene.snapshot();
    expect(await scene.history(undo)).toBe(true);
    scene.expectSnapshot(baseline);
    expect(await scene.history(undo)).toBe(false);
    expect(await scene.history(redo)).toBe(true);
    scene.expectSnapshot(edited);
    expect(scene.app.post.isDirty()).toBe(true);
  }
  // 控制响应到达时间，正文在请求发出后仍可编辑；成功不得用旧正文清除脏状态。
  for (const destroy of [false, true]) {
    const scene = await restart();
    await scene.dimension("180px");
    const sent = scene.snapshot();
    let finish!: () => void;
    vi.mocked(fetch).mockImplementation((url, init) =>
      init?.method === "PUT"
        ? new Promise<Response>((resolve) => {
            finish = () => resolve(new Response(JSON.stringify({
              ...emptyPost("posts"), id: 7, ...JSON.parse(String(init.body)),
            }), { headers: { "Content-Type": "application/json" } }));
          })
        : originalFetch(url, init),
    );
    let saving!: ReturnType<typeof scene.app.post.save>;
    await act(async () => { saving = scene.app.post.save("save"); });
    expect(finish).toBeTypeOf("function");
    await scene.dimension("160px");
    const edited = scene.snapshot();
    expect(edited.tree).not.toEqual(sent.tree);
    if (destroy) act(() => mounted.destroy());
    const dispatch = vi.spyOn(scene.view, "dispatch");
    await act(async () => {
      finish();
      expect((await saving).ok).toBe(true);
    });
    scene.expectSnapshot(edited);
    expect(scene.app.post.get().record.body).toEqual(sent.tree);
    expect(scene.app.post.isDirty()).toBe(true);
    if (destroy) expect(dispatch).not.toHaveBeenCalled();
    dispatch.mockRestore();
    vi.mocked(fetch).mockImplementation(originalFetch);
  }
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

it("查看菜单开启设备排版，平板与手机分别撤销和重置，保留基础字号", async () => {
  const app = mounted.services;
  const { view, codec } = app.store.canvas;
  const fetcher = vi.mocked(fetch);
  const fallbackFetch = fetcher.getMockImplementation()!;
  fetcher.mockImplementation((url, init) => String(url).endsWith("/blocks/bindings")
    ? Promise.resolve(new Response('{"items":[]}', { headers: { "Content-Type": "application/json" } }))
    : fallbackFetch(url, init));
  const toggleMenu = () => act(() => host.querySelector<HTMLButtonElement>(".npe-preview-dropdown button")!.click());
  const menuChoice = (role: string, key: string) =>
    [...document.querySelectorAll<HTMLButtonElement>(`[role="${role}"]`)].find(
      (item) => item.textContent?.includes(__(key)),
    );
  const choose = async (role: string, key: string) => {
    toggleMenu();
    const choice = menuChoice(role, key);
    expect(choice).toBeDefined();
    await act(async () => {
      choice!.click();
      await vi.advanceTimersByTimeAsync(0);
    });
  };
  const block = () => view.state.doc.firstChild!;
  const fontSize = () => host.querySelector<HTMLInputElement>('input[type="number"][id$="-fontSize"]');
  const enterSize = async (size: string) => {
    const custom = host.querySelector<HTMLButtonElement>(
      `button[aria-label="${__("TypographyPanel.SetCustomSize")}"]`,
    );
    if (!fontSize()) act(() => custom!.click());
    await act(async () => {
      const input = fontSize()!;
      input.value = size;
      input.dispatchEvent(new Event("input", { bubbles: true }));
      await vi.advanceTimersByTimeAsync(0);
    });
  };
  await act(async () => {
    toggleBlockHtml(view, codec, "a");
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)).setNodeAttribute(0, "customFontSize", "22px"));
    app.ui.set({ sidebarOpen: false });
    await vi.advanceTimersByTimeAsync(0);
  });
  await choose("menuitemcheckbox", "PreviewDropdown.ResponsiveStyles");
  expect(app.ui.get()).toMatchObject({ responsiveStyles: true, sidebarOpen: true, sidebarTab: "block" });
  const canvasWidth = () => host.querySelector<HTMLElement>(".npe-app__canvas")!.style.getPropertyValue("--npe-device-preview-width");
  await choose("menuitemradio", "PreviewDropdown.Mobile");
  expect(canvasWidth()).toBe("479px");
  expect(fontSize()).toBeNull();
  expect(host.querySelector('[id$="-textColor"]')).not.toBeNull();
  await enterSize("34");
  await choose("menuitemradio", "PreviewDropdown.Tablet");
  expect(canvasWidth()).toBe("781px");
  await enterSize("28");
  const mobile = { typography: { fontSize: "34px" } };
  const tablet = { typography: { fontSize: "28px" } };
  expect(block().attrs).toMatchObject({ customFontSize: "22px", viewportStyles: { "@mobile": mobile, "@tablet": tablet } });
  act(() => { expect(undo(view.state, view.dispatch)).toBe(true); });
  expect(block().attrs.viewportStyles).toEqual({ "@mobile": mobile });
  act(() => { expect(redo(view.state, view.dispatch)).toBe(true); });
  expect(block().attrs.viewportStyles).toEqual({ "@mobile": mobile, "@tablet": tablet });
  act(() => host.querySelector<HTMLButtonElement>(`button[aria-label="${__("TypographyPanel.TypographyOptions")}"]`)!.click());
  const reset = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(
    (item) => item.textContent?.includes(__("BindingsPanel.ResetAll")),
  );
  act(() => reset!.click());
  expect(block().attrs).toMatchObject({ customFontSize: "22px", viewportStyles: { "@mobile": mobile } });
  await choose("menuitemradio", "PreviewDropdown.Desktop");
  expect(fontSize()?.value).toBe("22");

  const setBreakpoints = async (viewportBreakpoints: object) => {
    const palette = await loadPalette(context.apiBase, async () => Response.json({ viewportBreakpoints }));
    act(() => app.store.setPalette(palette));
  };
  await setBreakpoints({ mobile: "30rem", tablet: "480.5px" });
  await choose("menuitemradio", "PreviewDropdown.Tablet");
  expect(canvasWidth()).toBe("480.25px");
  act(() => app.ui.set({ canvasPreviewWidth: 620 }));
  await setBreakpoints({ mobile: "31rem", tablet: "calc(50em + 2px)" });
  expect(app.ui.get()).toMatchObject({ device: "desktop", canvasPreviewWidth: null });
  expect(canvasWidth()).toBe("");
  toggleMenu();
  expect(menuChoice("menuitemradio", "PreviewDropdown.Tablet")).toBeUndefined();
  expect(menuChoice("menuitemradio", "PreviewDropdown.Desktop")?.getAttribute("aria-checked")).toBe("true");
  act(() => menuChoice("menuitemradio", "PreviewDropdown.Mobile")!.click());
  expect(canvasWidth()).toBe("495px");
});

it("预览复用已自动保存的正文，保存失败保留改动并允许重试", async () => {
  const app = mounted.services;
  await act(async () => {
    expect(await saveDraft(app)).toBe(true);
  });
  const popup = { location: { href: "about:blank" }, closed: false, close: vi.fn() };
  const opened = vi.spyOn(window, "open").mockReturnValue(popup as unknown as Window);
  const preview = async () => {
    act(() => host.querySelector<HTMLButtonElement>(".npe-preview-dropdown button")!.click());
    const item = Array.from(document.querySelectorAll<HTMLButtonElement>("[role=menuitem]")).find(
      (button) => button.textContent?.includes("在新标签页中预览"),
    )!;
    await act(async () => {
      item.click();
      await vi.advanceTimersByTimeAsync(0);
    });
  };
  for (let attempt = 0; attempt < 3; attempt++) {
    await preview();
    expect(opened).toHaveBeenLastCalledWith("/_np/preview/7", "np-preview");
    expect(popup.location.href).toBe("about:blank");
  }
  expect(requests.filter((request) => request.url.endsWith("/autosave"))).toHaveLength(0);

  let finish!: (response: Response) => void;
  vi.mocked(fetch).mockImplementation(() => new Promise<Response>((resolve) => (finish = resolve)));
  const reply = (status: number) => act(async () => {
    finish(new Response("{}", { status }));
    await vi.advanceTimersByTimeAsync(0);
  });
  act(() => {
    app.post.edit({ title: "预览前的改动" });
    app.autosave.current!.markChanged();
  });
  await preview();
  expect(opened).toHaveBeenLastCalledWith("", "np-preview");
  expect(popup.location.href).toBe("about:blank");
  act(() => {
    app.post.edit({ title: "自动保存期间继续输入" });
    app.autosave.current!.markChanged();
  });
  await reply(200);
  expect(popup.location.href).toBe("about:blank");
  const autosaveCalls = () => vi.mocked(fetch).mock.calls.filter(([url]) => String(url).endsWith("/autosave"));
  expect(JSON.parse(String(autosaveCalls().at(-1)?.[1]?.body)).title).toBe("自动保存期间继续输入");
  await reply(200);
  expect(popup.location.href).toBe("/_np/preview/7?autosave=1");

  popup.location.href = "about:blank";
  await preview();
  expect(popup.location.href).toBe("/_np/preview/7?autosave=1");
  expect(autosaveCalls()).toHaveLength(2);

  popup.location.href = "about:blank";
  act(() => {
    app.post.edit({ title: "重试时仍要保留的标题" });
    app.autosave.current!.markChanged();
  });
  const warn = vi.spyOn(console, "warn").mockImplementation(() => undefined);
  await preview();
  await reply(503);
  expect(popup.close).toHaveBeenCalledOnce();
  expect(popup.location.href).toBe("about:blank");
  expect(host.querySelector(".npe-c-snackbar-list")?.textContent).toContain("保存失败");
  expect(app.post.current().title).toBe("重试时仍要保留的标题");
  expect(app.autosave.current!.pending).toBe(true);
  await preview();
  await reply(200);
  expect(popup.location.href).toBe("/_np/preview/7?autosave=1");
  expect(host.querySelector(".npe-c-snackbar-list")?.textContent ?? "").not.toContain("保存失败");
  warn.mockRestore();

  vi.spyOn(app.autosave.current!, "flush").mockRejectedValue(new Error("预览保存中断"));
  await preview();
  expect(popup.close).toHaveBeenCalledTimes(2);
  expect(host.querySelector(".npe-c-snackbar-list")?.textContent).toContain("保存失败");
});

it("手机预览链接先存新草稿，失败关闭空白页，键盘重试后取得真实地址并遵守源码门禁", async () => {
  act(() => mounted.destroy());
  vi.stubGlobal("matchMedia", (query: string) => ({
    matches: query.includes("prefers-reduced-motion") || query.includes("max-width"),
    addEventListener() {},
    removeEventListener() {},
  }));
  await act(async () => {
    mounted = startApp(host, context, data, CORE_BLOCKS, {
      ...emptyPost("posts"),
      body: { v: 1, blocks: [{ id: "a", type: "core/paragraph", attrs: { text: "原文" } }] },
    });
  });
  const link = host.querySelector<HTMLAnchorElement>(".npe-preview-link")!;
  expect(link.hasAttribute("href")).toBe(false);
  expect(link.getAttribute("role")).toBe("link");
  expect(link.tabIndex).toBe(0);
  expect(host.querySelector(".npe-preview-dropdown")).toBeNull();
  expect(host.querySelector(".npe-header__save-draft")?.getAttribute("aria-label")).toBeTruthy();
  const originalFetch = vi.mocked(fetch).getMockImplementation()!;
  vi.mocked(fetch).mockImplementation(async () => new Response("{}", { status: 500 }));
  const popup = { location: { href: "about:blank" }, close: vi.fn() };
  const opened = vi.spyOn(window, "open").mockReturnValue(popup as unknown as Window);
  await act(async () => {
    link.click();
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(popup.close).toHaveBeenCalledOnce();
  expect(link.hasAttribute("href")).toBe(false);
  vi.mocked(fetch).mockImplementation(originalFetch);
  await act(async () => {
    link.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(popup.location.href).toBe("/_np/preview/7");
  expect(link.getAttribute("href")).toBe("/_np/preview/7");
  expect(link.getAttribute("target")).toBe("np-preview");
  const app = mounted.services;
  await act(async () => {
    toggleBlockHtml(app.store.canvas.view, app.store.canvas.codec, "a");
  });
  input = host.querySelector<HTMLTextAreaElement>("[data-np-html-for] textarea")!;
  enter("<script>不可表示</script>");
  opened.mockClear();
  const count = requests.length;
  await act(async () => {
    link.click();
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(opened).not.toHaveBeenCalled();
  expect(requests).toHaveLength(count);
  expect(document.activeElement).toBe(input);
});

it("模板画布的宽屏站点链接支持键盘聚焦，独立部件保留设备查看", async () => {
  const resize = viewport(782);
  const restart = async (region: NonNullable<EditorPageData["region"]>) => {
    await act(async () => {
      mounted.destroy();
      mounted = startApp(host, context, { ...data, contentId: null, region }, CORE_BLOCKS, {
        ...emptyPost("region"), status: "published",
        body: { v: 1, blocks: [{ id: "a", type: "core/paragraph", attrs: { text: "原文" } }] },
      });
    });
  };
  const toggle = () => host.querySelector<HTMLButtonElement>(".npe-preview-dropdown button");
  const siteLink = () => document.querySelector<HTMLAnchorElement>('a[role="menuitem"][target="_blank"]');
  const device = () => document.querySelector<HTMLButtonElement>('[role="menuitemradio"]');
  const region = { theme: "test", themeName: "test", name: "home", label: "模板", apiPath: "/template",
    saved: true, defaultBody: null, versioned: true };
  await restart({ ...region, templateSlug: "home" });
  act(() => toggle()!.click());
  expect(siteLink()?.getAttribute("href")).toBe("/");
  expect(siteLink()?.relList.contains("noopener")).toBe(true);
  expect(siteLink()?.getAttribute("aria-label")).toBe(__("PreviewDropdown.ViewSiteOpensNewWindow"));
  expect(siteLink()?.textContent).toBe(__("PreviewDropdown.ViewSite"));
  device()!.focus();
  act(() => {
    device()!.dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true }));
  });
  expect(document.activeElement).toBe(siteLink());

  const app = mounted.services;
  const { view } = app.store.canvas;
  act(() => view.dispatch(view.state.tr.insertText("修改", 1)));
  expect(app.post.isDirty()).toBe(true);
  expect(siteLink()?.getAttribute("href")).toBe("/");
  const opened = vi.spyOn(window, "open").mockReturnValue(null);
  const save = vi.spyOn(app.post, "save");
  openPreview(app);
  expect(opened).not.toHaveBeenCalled();
  expect(save).not.toHaveBeenCalled();

  act(() => resize(781));
  expect(document.querySelector('[role="menuitem"]')).toBeNull();
  act(() => resize(599));
  expect(toggle()).toBeNull();
  expect(host.querySelector(".npe-preview-link")).toBeNull();

  act(() => resize(782));
  await restart({ ...region, name: "header", label: "页眉", apiPath: "/part", partHistory: true });
  act(() => toggle()!.click());
  expect(device()).not.toBeNull();
  expect(document.querySelector('[role="menuitem"]')).toBeNull();
  openPreview(mounted.services);
  expect(opened).not.toHaveBeenCalled();
});

it("内容画布的覆盖层不触发外层文章的预览或保存", async () => {
  const app = mounted.services;
  const overlays = navigationOverlays(app);
  const fetcher = vi.mocked(fetch);
  const fallbackFetch = fetcher.getMockImplementation()!;
  fetcher.mockImplementation((url, init) => String(url).endsWith("/blocks/bindings")
    ? Promise.resolve(Response.json({ items: [] }))
    : fallbackFetch(url, init));
  await act(async () => {
    app.post.edit({ title: "待保存文章" });
    await overlays.open({ theme: "test", slug: "header", title: "覆盖层", version: 1, body: { v: 1, blocks: [] } });
  });
  const overlay = overlays.active!.app;
  expect(overlay.data.region).toBeUndefined();
  expect(overlay.post.isDirty()).toBe(true);
  const opened = vi.spyOn(window, "open").mockReturnValue(null);
  const save = vi.spyOn(app.post, "save");
  const autosave = vi.spyOn(app.autosave.current!, "flush");
  openPreview(overlay);
  expect(opened).not.toHaveBeenCalled();
  expect(save).not.toHaveBeenCalled();
  expect(autosave).not.toHaveBeenCalled();
});


it("导航管理入口按扁平索引定位，追加临时链接沿用真实编辑保存与撤销，普通文章忽略菜单参数", async () => {
  const menuBody = { v: 1 as const, blocks: [
    { id: "first", type: "core/navigation-link", attrs: { label: "First", url: "/first" } },
    { id: "submenu", type: "core/navigation-submenu", attrs: { label: "Parent", url: "/parent" }, children: [
      { id: "nested", type: "core/navigation-link", attrs: { label: "Nested", url: "/nested" } },
    ] },
  ] };
  const menuContext = { ...context, user: { ...context.user, id: 991, capabilities: ["site:themes"] }, page: { ...context.page, url: "/admin/content/navigation/7?editor=block&navigationItem=2" } };
  const menuData = { ...data, type: { ...data.type, name: "navigation" }, urls: { ...data.urls, edit: "/admin/content/navigation/{id}" } };
  await act(() => { mounted.destroy(); mounted = startApp(host, menuContext, menuData, CORE_BLOCKS, { ...emptyPost("navigation"), id: 7, body: menuBody }); });
  let app = mounted.services;
  expect(app.store.state.selection).toBeInstanceOf(NodeSelection);
  expect((app.store.state.selection as NodeSelection).node.attrs.id).toBe("nested");
  expect(app.post.isDirty()).toBe(false);
  expect(app.store.canvas.getTree()).toEqual(menuBody);
  await act(() => { mounted.destroy(); mounted = startApp(host, { ...menuContext, page: { ...menuContext.page, url: "/admin/content/navigation/7?editor=block&addNavigationLink=1" } }, menuData, CORE_BLOCKS, { ...emptyPost("navigation"), id: 7, body: menuBody }); });
  app = mounted.services;
  expect(app.store.canvas.getTree().blocks).toHaveLength(3);
  expect(app.store.state.selection.$from.parent.type.name).toBe("core_navigation_link");
  expect(app.post.isDirty()).toBe(true);
  expect(app.autosave.current).toBeNull();
  expect(requests.filter((request) => request.url.includes("/content/navigation"))).toHaveLength(0);
  await act(() => { expect(undo(app.store.state, app.store.canvas.view.dispatch)).toBe(true); });
  expect(app.store.canvas.getTree()).toEqual(menuBody);
  expect(app.post.isDirty()).toBe(false);
  await act(() => { expect(redo(app.store.state, app.store.canvas.view.dispatch)).toBe(true); app.store.canvas.view.dispatch(app.store.state.tr.insertText("Temporary Link")); });
  await act(async () => { expect((await app.post.save("save")).ok).toBe(true); });
  const saved = requests.find((request) => request.url.includes("/content/navigation/7"))!;
  expect(saved).toBeDefined();
  expect((saved.body.body as typeof menuBody).blocks.at(-1)!.attrs!.label).toBe("Temporary Link");
  expect((saved.body.body as typeof menuBody).blocks[0]!.type).toBe("core/navigation-link");
  await act(() => { mounted.destroy(); mounted = startApp(host, { ...menuContext, page: { ...menuContext.page, url: "/admin/content/posts/7?editor=block&addNavigationLink=1" } }, data, CORE_BLOCKS, { ...emptyPost("posts"), id: 7, body: { v: 1, blocks: [{ id: "ordinary", type: "core/paragraph", attrs: { text: "Original article" } }] } }); });
  expect(mounted.services.store.canvas.getTree().blocks).toHaveLength(1);
  expect(mounted.services.store.state.doc.firstChild!.type.name).toBe("core_paragraph");
  expect(mounted.services.post.isDirty()).toBe(false);
});

it("按钮URL绑定的实际CtrlK读取来源，只读无入口且新文章首次保存后继续写回", async () => {
  const form = document.createElement("form"); form.id = "qa-button-fields";
  form.innerHTML = '<input name="field.url" data-np-binding-text="true" value="/current-source">';
  document.body.append(form);
  const field = form.elements.namedItem("field.url") as HTMLInputElement;
  vi.mocked(fetch).mockImplementation(async (url, init) => {
    if (String(url).includes("/blocks/bindings")) return new Response(JSON.stringify({ items: [] }));
    if (String(url).includes("/blocks/render")) return new Response(JSON.stringify({ html: '<div><a class="npe-button" href="/current-source">Button label</a></div>', cacheTags: [] }));
    if (String(url) === "/qa/parse") return new Response(JSON.stringify({ fields: { url: field.value } }));
    if (init?.method === "POST" || init?.method === "PUT") return new Response(JSON.stringify({ ...emptyPost("posts"), id: 37, version: 1, ...JSON.parse(String(init.body)) }));
    return new Response("{}");
  });
  await act(async () => {
    mounted.destroy();
    mounted = startApp(host, context, { ...data, contentId: null, metaBoxes: { title: "Fields", selector: "#qa-button-fields", parseUrl: "/qa/parse" } }, CORE_BLOCKS, {
      ...emptyPost("posts"), title: "Bound button", fields: { url: "/current-source" },
      body: { v: 1, blocks: [{ id: "buttons", type: "core/buttons", children: [{ id: "button", type: "core/button", attrs: { text: "Button label", url: "/fallback" }, bindings: { url: { source: "core/field", args: { key: "url" } } } }] }] },
    });
    await vi.advanceTimersByTimeAsync(0);
  });
  const { store } = mounted.services;
  const shortcut = async () => act(async () => {
    const { view } = store.canvas;
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 1))); view.focus();
    const event = new KeyboardEvent("keydown", { key: "k", ctrlKey: true, bubbles: true, cancelable: true });
    view.dom.dispatchEvent(event); expect(event.defaultPrevented).toBe(true);
    await vi.advanceTimersByTimeAsync(0);
  });
  const close = async () => act(async () => { document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })); await vi.advanceTimersByTimeAsync(0); });
  const apply = async (value: string) => {
    await shortcut();
    const popup = document.querySelector<HTMLElement>(".npe-wlink")!;
    expect(popup.querySelector('a')?.getAttribute("href")).toBe(field.value);
    await act(async () => { popup.querySelector<HTMLButtonElement>('button[aria-label="编辑"]')!.click(); await vi.advanceTimersByTimeAsync(0); });
    await act(async () => { const control = popup.querySelector<HTMLInputElement>('[role="combobox"]')!; control.value = value; control.dispatchEvent(new Event("input", { bubbles: true })); await vi.advanceTimersByTimeAsync(0); });
    await act(async () => { popup.querySelector<HTMLButtonElement>(".npe-wlink__actions .is-primary")!.click(); await vi.advanceTimersByTimeAsync(0); });
    expect(field.value).toBe(value);
    expect(store.canvas.getTree().blocks[0]!.children![0]!.attrs!.url).toBe("/fallback");
    expect(popup.querySelector('a')?.getAttribute("href")).toBe(value);
    await close();
  };
  try {
    await shortcut(); expect(document.querySelector('.npe-wlink a[href="/current-source"]')).not.toBeNull(); await close();
    field.readOnly = true; store.notify(); await shortcut(); expect(document.querySelector(".npe-wlink")).toBeNull();
    field.readOnly = false; store.notify(); await apply("/before-create");
    await act(async () => { expect(await saveDraft(mounted.services)).toBe(true); await vi.advanceTimersByTimeAsync(0); });
    expect(mounted.services.post.current().id).toBe(37);
    expect(store.canvas.plugins!.host.contentId).toBe(37);
    await apply("/after-create");
    expect(new FormData(form).get("field.url")).toBe("/after-create");
  } finally { form.remove(); }
});

/** 同一编辑宿主的偏好导航、面板可见性、文字按钮及欢迎指南。 */
async function verifyEditorPreferences() {
  await act(async () => {
    mounted.destroy();
    mounted = startApp(host, context, { ...data, type: { ...data.type, supports: ["body", "title", "excerpt", "featuredImage", "comments", "customFields"] }, taxonomies: [{ name: "categories", label: "分类测试", itemLabel: "分类", hierarchical: true, canCreate: false, terms: [] }] }, CORE_BLOCKS, {
      ...emptyPost("posts"), id: 7, title: "偏好场景", body: { v: 1, blocks: [{ id: "prefs", type: "core/paragraph", attrs: { text: "正文" } }] },
    });
    mounted.services.ui.set({ sidebarOpen: true, sidebarTab: "post" });
    await vi.advanceTimersByTimeAsync(0);
  });
  const dialog = () => document.querySelector<HTMLElement>(".npe-preferences")!;
  const click = async (root: ParentNode, text: string) => act(async () => {
    const button = [...root.querySelectorAll<HTMLButtonElement>("button")].find(item => item.textContent?.trim() === text);
    expect(button).toBeTruthy(); button!.click(); await vi.advanceTimersByTimeAsync(0);
  });
  const toggle = async (text: string) => act(async () => {
    const label = [...dialog().querySelectorAll<HTMLLabelElement>("label")].find(item => item.textContent === text)!;
    expect(label).toBeTruthy(); (document.getElementById(label.htmlFor) as HTMLInputElement).click(); await vi.advanceTimersByTimeAsync(0);
  });
  const menuTrigger = host.querySelector<HTMLButtonElement>(".npe-more-menu > button")!;
  await act(async () => { menuTrigger.focus(); menuTrigger.click(); await vi.advanceTimersByTimeAsync(0); });
  const preferenceItem = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(item => item.textContent?.trim() === __("Preferences.Title"))!;
  await act(async () => { preferenceItem.focus(); preferenceItem.click(); await vi.advanceTimersByTimeAsync(0); });
  const tabs = [...dialog().querySelectorAll<HTMLButtonElement>('[role="tab"]')];
  expect(tabs).toHaveLength(4);
  await act(async () => {
    tabs[0]!.focus();
    tabs[0]!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true, cancelable: true }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(tabs[1]!.getAttribute("aria-selected")).toBe("true");
  expect(document.activeElement).toBe(tabs[1]);
  expect(menuTrigger.getAttribute("aria-expanded")).toBe("true");
  await click(dialog(), __("Preferences.General"));
  expect(host.querySelector(".npe-post-featured")).not.toBeNull();
  await toggle(__("PostSummary.FeaturedImage"));
  await toggle(__("PostSummary.Excerpt"));
  await toggle("分类测试");
  expect(host.querySelector(".npe-post-featured")).toBeNull();
  expect(host.querySelector(".npe-post-excerpt")).toBeNull();
  expect(mounted.services.ui.get().inactivePanels).toEqual(expect.arrayContaining(["featured-image", "post-excerpt", "taxonomy-panel-categories"]));
  await click(dialog(), __("Preferences.Accessibility"));
  await toggle(__("Preferences.IconLabels"));
  const options = host.querySelector<HTMLButtonElement>(".npe-more-menu > button")!;
  expect(options.textContent).toContain(__("MoreMenu.Options"));
  expect(options.querySelector("svg")).toBeNull();
  await click(dialog(), __("Preferences.Blocks"));
  await toggle(__("Preferences.MostUsed"));
  expect(mounted.services.ui.get().mostUsedBlocks).toBe(true);
  await click(dialog(), __("Preferences.Appearance"));
  await toggle(__("CommandPalette.TopToolbar"));
  expect(mounted.services.ui.get().fixedToolbar).toBe(true);
  expect(mounted.services.post.isDirty()).toBe(false);
  expect(host.querySelector(".npe-more-menu > button")).toBe(menuTrigger);
  await act(async () => {
    dialog().dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }));
    await vi.advanceTimersByTimeAsync(200);
  });
  expect(mounted.services.ui.get().modal).toBeNull();
  expect(document.activeElement).toBe(preferenceItem);
  await act(async () => { mounted.services.ui.set({ modal: "welcome-guide" }); await vi.advanceTimersByTimeAsync(0); });
  expect(document.querySelector(".npe-welcome h2")?.textContent).toBe(__("Welcome.Editor"));
  for (const title of ["Welcome.Customize", "Welcome.Explore", "Welcome.Learn"]) {
    await click(document.querySelector(".npe-welcome")!, __("Welcome.Next"));
    expect(document.querySelector(".npe-welcome h2")?.textContent).toBe(__(title));
  }
  expect(document.querySelector(".npe-welcome a")?.getAttribute("rel")).toBe("noopener");
  await click(document.querySelector(".npe-welcome")!, __("Welcome.Previous"));
  expect(document.querySelector(".npe-welcome h2")?.textContent).toBe(__("Welcome.Explore"));
  await click(document.querySelector(".npe-welcome")!, __("Welcome.Next"));
  await click(document.querySelector(".npe-welcome")!, __("Welcome.Start"));
  expect(mounted.services.ui.get().modal).toBeNull();
}

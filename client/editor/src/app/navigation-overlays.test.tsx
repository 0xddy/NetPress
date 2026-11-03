import { render } from "preact";
import { act } from "preact/test-utils";
import { undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { createCanvas } from "../canvas/create";
import { CORE_BLOCKS } from "../schema/definitions";
import { createStore } from "../ui/store";
import { createNotices } from "./components/Snackbars";
import { createPostStore, emptyPost } from "./post";
import { AppContext, createAutosaveHub, type AppServices } from "./services";
import { SiteChangesPanel } from "./sidebar/SiteChangesPanel";
import { createUiStore } from "./ui";
import { navigationOverlays, overlaySlug, type OverlayRecord } from "./navigation-overlays";
import { App } from "./App";
import { NavigationOverlayEditor } from "./NavigationOverlayEditor";
import { __ } from "@netpress/editor-sdk";
import { SiteIdentityStore } from "../site-identity";
import { FieldEdit } from "../bindings/field-edits";
import { PublishButton } from "./header/PublishButton";
import { useShortcuts } from "./useShortcuts";

const cleanup: (() => void)[] = [];
afterEach(() => { for (const dispose of cleanup.splice(0)) dispose(); vi.unstubAllGlobals(); });
function setup() {
  const host = document.createElement("div");
  const canvas = createCanvas(host, { definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [{ id: "root", type: "core/paragraph", attrs: { text: "文章正文" } }] } });
  const context = { apiBase: "/tenant/api/v1", csrf: { header: "X-CSRF", token: "test" }, user: { id: 1, name: "A", capabilities: ["site:themes"] }, locale: "zh-CN", page: { url: "/edit", title: "", pluginId: "netpress" } };
  const data: AppServices["data"] = {
    type: { name: "post", label: "文章", icon: "post", supports: ["title", "body"] },
    contentId: 7, can: { publish: true, delete: true, editOthers: true, unfilteredHtml: true },
    taxonomies: [], templates: [], authors: [],
    site: { name: "test", url: "/", dateFormat: "", timeFormat: "", timeZone: "UTC", weekStart: 0 },
    urls: { list: "/posts", new: "/new", edit: "/edit/{id}", classic: null, revisions: null, patterns: null },
    newerAutosave: null, metaBoxes: null,
  };
  const post = createPostStore({ context, data, initial: { ...emptyPost("post"), id: 7, title: "原文章", body: canvas.getTree() }, getBody: () => canvas.getTree() });
  const app: AppServices = { context, data, post, store: createStore(canvas, context),
    ui: createUiStore(), notices: createNotices(), announce: () => {}, autosave: createAutosaveHub() };
  const manager = navigationOverlays(app);
  cleanup.push(() => { manager.destroy(); canvas.destroy(); });
  return { app, manager, canvas };
}
const record: OverlayRecord = { theme: "theme-a", slug: "dialog", title: "导航覆盖层", version: 0,
  body: { v: 1, blocks: [{ id: "overlay", type: "core/paragraph", attrs: { text: "模板正文" } }] } };

it("Logo与图标共享模板和文章草稿，撤销不改正文，按钮与快捷键打开独立复核保存", async () => {
  const { app: original, canvas } = setup();
  const context = { ...original.context, user: { ...original.context.user, capabilities: ["site:settings"] } };
  const siteIdentity = new SiteIdentityStore(context);
  const app = { ...original, context, siteIdentity };
  const row = { name: "站点", description: "", url: "/", logoId: 0, iconId: 0 };
  const fetcher = vi.fn(async (_url: string, init?: RequestInit) => Response.json(init?.method === "PATCH"
    ? { ...row, logoId: 8 } : row));
  vi.stubGlobal("fetch", fetcher);
  await siteIdentity.load();
  const manager = navigationOverlays(app);
  cleanup.push(() => manager.destroy());
  await manager.open(record);
  const session = manager.active!;
  expect(session.app.siteIdentity).toBe(siteIdentity);
  const before = session.store.canvas.getTree();
  session.store.canvas.view.dispatch(session.store.state.tr.step(new FieldEdit("logoId", "0", "8", "site")));
  expect(siteIdentity.get().logoId).toBe(8);
  expect(session.store.canvas.getTree()).toEqual(before);
  expect(manager.pending).toHaveLength(0);
  expect(app.post.isDirty()).toBe(false);
  expect(undo(session.store.state, session.store.canvas.view.dispatch)).toBe(true);
  expect(siteIdentity.get().logoId).toBe(0);
  siteIdentity.edit("logoId", 8); siteIdentity.edit("iconId", 8);
  // 外部已修改同一字段时，陈旧历史步骤不能覆盖共享草稿。
  new FieldEdit("logoId", "0", "12", "site").writeSite(siteIdentity);
  expect(siteIdentity.get().logoId).toBe(8);
  function Shell() { useShortcuts(app, true); return <><PublishButton /><SiteChangesPanel /></>; }
  const host = document.createElement("div"); document.body.append(host);
  cleanup.push(() => { render(null, host); host.remove(); });
  await act(() => render(<AppContext.Provider value={app}><Shell /></AppContext.Provider>, host));
  await act(() => host.querySelector<HTMLButtonElement>(".npe-header__publish")!.click());
  expect(app.ui.get().publishPanel).toBe("save");
  app.ui.set({ publishPanel: null });
  await act(() => { document.dispatchEvent(new KeyboardEvent("keydown", { key: "s", ctrlKey: true, bubbles: true })); });
  expect(app.ui.get().publishPanel).toBe("save");
  const checks = host.querySelectorAll<HTMLInputElement>('input[type="checkbox"]');
  expect(checks).toHaveLength(2);
  expect(host.textContent).toContain(__("SiteIdentity.Logo"));
  expect(host.textContent).toContain(__("SiteIdentity.Icon"));
  await act(() => checks[1]!.click());
  await act(async () => { host.querySelector<HTMLButtonElement>(".npe-publish-panel__header-publish button")!.click(); await new Promise((resolve) => setTimeout(resolve, 30)); });
  expect(fetcher).toHaveBeenCalledTimes(2);
  expect(JSON.parse(String(fetcher.mock.calls[1]![1]!.body))).toEqual({ logoId: 8, previousLogoId: 0 });
  expect(siteIdentity.pending).toEqual(["iconId"]);
  expect(app.post.isDirty()).toBe(false);
  expect(canvas.getTree().blocks[0]!.attrs?.text).toBe("文章正文");
});

it("主题模板与原文章各自保留草稿、撤销历史和版本；冲突不会覆盖模板", async () => {
  const { app, manager, canvas } = setup();
  app.post.edit({ title: "未保存文章标题" });
  canvas.view.dispatch(canvas.view.state.tr.insertText("草稿", 1));
  const rootState = canvas.view.state;
  await manager.open(record);
  const session = manager.active!;
  session.store.canvas.view.dispatch(session.store.state.tr.insertText("模板修改", 1));
  const templateState = session.store.state;
  manager.close();
  expect(canvas.view.state).toBe(rootState);
  expect(app.post.current().title).toBe("未保存文章标题");
  await manager.open(record);
  expect(manager.active!.store.state).toBe(templateState);
  expect(manager.pending).toEqual([session]);
  const previewFetch = vi.fn(async (_url: string, init: RequestInit) => {
    const payload = JSON.parse(String(init.body));
    expect(payload.context).toMatchObject({ contentId: null, contentType: "navigation-overlay",
      draft: { title: record.title, body: session.store.canvas.getTree(), fields: { overlay_theme: record.theme } } });
    return Response.json({ html: "<nav>菜单预览</nav>" });
  });
  vi.stubGlobal("fetch", previewFetch);
  await session.store.canvas.plugins!.preview.render({ id: "preview-nav", type: "core/navigation", attrs: { ref: 9 } });
  expect(previewFetch).toHaveBeenCalledTimes(1);
  expect(app.post.current().title).toBe("未保存文章标题");
  vi.stubGlobal("fetch", vi.fn(async () => new Response(null, { status: 409 })));
  await expect(manager.save(session)).rejects.toThrow();
  expect(session.store.state).toBe(templateState);
  expect(manager.pending).toEqual([session]);
  const fetcher = vi.fn(async (_url: string, init: RequestInit) => {
    const payload = JSON.parse(String(init.body));
    expect(payload.version).toBe(0);
    return Response.json({ ...record, body: payload.body, version: 1 });
  });
  vi.stubGlobal("fetch", fetcher);
  await manager.save(session);
  expect(fetcher.mock.calls[0]![0]).toBe("/tenant/api/v1/admin/themes/theme-a/navigation-overlays/dialog");
  expect(manager.pending).toHaveLength(0);
  expect(undo(session.store.state, session.store.canvas.view.dispatch)).toBe(true);
  expect(manager.pending).toEqual([session]);
  expect(canvas.view.state).toBe(rootState);
  expect(overlaySlug("theme-b//dialog", "theme-a")).toBeNull();
  expect(overlaySlug("theme-a//dialog", "theme-a")).toBe("dialog");
});

it("保存面板同时列模板和文章；模板成功、文章失败后只重试剩余文章", async () => {
  const { app, manager } = setup();
  app.post.edit({ title: "待保存文章" });
  await manager.open(record);
  const session = manager.active!;
  session.store.canvas.view.dispatch(session.store.state.tr.insertText("改动", 1));
  let puts = 0;
  vi.stubGlobal("fetch", vi.fn(async (url: string, init: RequestInit) => {
    if (url.includes("navigation-overlays")) {
      puts++;
      return Response.json({ ...record, body: JSON.parse(String(init.body)).body, version: 1 });
    }
    return new Response(null, { status: 500 });
  }));
  const host = document.createElement("div");
  document.body.append(host);
  cleanup.push(() => { render(null, host); host.remove(); });
  await act(() => render(<AppContext.Provider value={session.app}><SiteChangesPanel /></AppContext.Provider>, host));
  expect(host.textContent).toContain("导航覆盖层");
  expect(host.textContent).toContain("待保存文章");
  await act(async () => { host.querySelector<HTMLButtonElement>(".npe-publish-panel__header-publish button")!.click(); await new Promise((resolve) => setTimeout(resolve, 30)); });
  expect(puts).toBe(1);
  expect(manager.pending).toHaveLength(0);
  expect(app.post.isDirty()).toBe(true);
  expect(host.querySelector('[role="alert"]')).toBeTruthy();
  await act(async () => { host.querySelector<HTMLButtonElement>(".npe-publish-panel__header-publish button")!.click(); await new Promise((resolve) => setTimeout(resolve, 30)); });
  expect(puts).toBe(1);
});

it("导航侧栏创建后在同路由进入真正的模板区块画布，返回原文章草稿", async () => {
  const { app, manager, canvas } = setup();
  canvas.setTree({ v: 1, blocks: [{ id: "nav", type: "core/navigation" }] });
  app.post.edit({ title: "保留草稿标题" });
  canvas.view.dispatch(canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)));
  app.ui.set({ sidebarOpen: true, sidebarTab: "block" });
  const initialURL = window.location.href;
  vi.stubGlobal("fetch", vi.fn(async (url: string, init: RequestInit) => {
    if (url.endsWith("active/navigation-overlays")) return Response.json({ theme: record.theme, items: [] });
    expect(init.method).toBe("POST");
    expect(init.body).toBeUndefined();
    return Response.json({ ...record, version: 1 });
  }));
  const host = document.createElement("div");
  document.body.append(host);
  cleanup.push(() => { render(null, host); host.remove(); });
  await act(async () => {
    render(<App services={app} canvasHost={canvas.view.dom.parentElement!} />, host);
    await new Promise((resolve) => setTimeout(resolve, 30));
  });
  const create = host.querySelector<HTMLButtonElement>(".npe-navigation-template button")!;
  expect(create).toBeTruthy();
  await act(async () => { create.click(); await new Promise((resolve) => setTimeout(resolve, 30)); });
  expect(manager.active).toBeTruthy();
  expect(window.location.href).toBe(initialURL);
  expect(canvas.getTree().blocks[0]!.attrs?.overlay).toBe(record.slug);
  const templateCanvas = manager.active!.store.canvas;
  expect(host.contains(templateCanvas.view.dom)).toBe(true);
  expect(templateCanvas.view.dom.getAttribute("contenteditable")).toBe("true");
  await act(() => templateCanvas.view.dispatch(templateCanvas.view.state.tr.insertText("模板草稿", 1)));
  await act(() => host.querySelector<HTMLButtonElement>(".npe-header__back button")!.click());
  expect(manager.active).toBeNull();
  expect(app.post.current().title).toBe("保留草稿标题");
  expect(manager.pending).toHaveLength(1);
  expect(canvas.getTree().blocks[0]!.type).toBe("core/navigation");
});

it("模板文档页、命令和代码编辑只操作模板；设计按blockTypes匹配并保留导航与撤销", async () => {
  const { app, manager, canvas } = setup();
  vi.stubGlobal("fetch", vi.fn(async (url: string) => Response.json(url.endsWith("/blocks/bindings") ? { items: [] } : { html: "<nav>预览</nav>" })));
  const original = canvas.getTree();
  const scrollDescriptor = Object.getOwnPropertyDescriptor(HTMLElement.prototype, "scrollIntoView");
  Object.defineProperty(HTMLElement.prototype, "scrollIntoView", { configurable: true, value: vi.fn() });
  cleanup.push(() => { if (scrollDescriptor) Object.defineProperty(HTMLElement.prototype, "scrollIntoView", scrollDescriptor); else delete (HTMLElement.prototype as Partial<HTMLElement>).scrollIntoView; });
  await manager.open({ ...record, version: 1, updatedAt: "2026-11-03T08:00:00Z", body: {
    v: 1, blocks: [{ id: "template-nav", type: "core/navigation", attrs: { ref: 9 } }],
  } });
  const session = manager.active!;
  const design = { name: "vendor/different-name", title: "适配设计", description: null, categories: [], keywords: [], source: "theme" as const, synced: false, id: null,
    blockTypes: ["core/template-part/navigation-overlay"], content: { v: 1 as const, blocks: [{ id: "pattern-nav", type: "core/navigation" }] } };
  vi.spyOn(session.store.canvas.patterns, "list").mockResolvedValue({ items: [design, { ...design, name: "core/navigation-overlay", title: "不适配设计", blockTypes: [] }], categories: [] });
  vi.spyOn(session.store.canvas.patterns, "preview").mockResolvedValue("<nav>Design</nav>");
  session.app.ui.set({ sidebarOpen: true, sidebarTab: "post" });
  const host = document.createElement("div"); document.body.append(host);
  cleanup.push(() => { render(null, host); host.remove(); });
  await act(async () => { render(<NavigationOverlayEditor session={session} />, host); await new Promise((resolve) => setTimeout(resolve, 30)); });
  expect(host.querySelector(".npe-post-card__title")?.textContent).toBe(record.title);
  expect(host.querySelector(".npe-post-info__line")).toBeTruthy();
  expect(host.querySelectorAll(".npe-template-design")).toHaveLength(1);
  const beforeDesign = session.store.state;
  await act(() => host.querySelector<HTMLButtonElement>(".npe-template-design")!.click());
  expect(session.store.canvas.getTree().blocks[0]!.attrs?.ref).toBe(9);
  expect(undo(session.store.state, session.store.canvas.view.dispatch)).toBe(true);
  expect(session.store.state.doc.eq(beforeDesign.doc)).toBe(true);
  await act(() => host.querySelector<HTMLButtonElement>(".npe-document-bar__command")!.click());
  expect(session.app.ui.get().modal).toBe("commands");
  expect(app.ui.get().modal).toBeNull();
  const search = document.querySelector<HTMLInputElement>(".npe-commands input")!;
  await act(() => { search.value = __("CommandPalette.CodeEditor"); search.dispatchEvent(new Event("input", { bubbles: true })); });
  await act(() => document.querySelector<HTMLButtonElement>(".npe-commands__item")!.click());
  expect(session.app.ui.get().mode).toBe("code");
  expect(app.ui.get().mode).toBe("visual");
  const code = host.querySelector<HTMLTextAreaElement>(".npe-code-editor__body")!;
  await act(() => { code.value = JSON.stringify(record.body); code.dispatchEvent(new Event("input", { bubbles: true })); });
  await act(() => { code.dispatchEvent(new FocusEvent("blur", { bubbles: true })); });
  expect(session.store.canvas.getTree().blocks[0]!.type).toBe("core/paragraph");
  expect(app.post.isDirty()).toBe(false);
  expect(canvas.getTree()).toEqual(original);
  await act(() => { document.dispatchEvent(new KeyboardEvent("keydown", { key: "k", ctrlKey: true, bubbles: true })); });
  expect(session.app.ui.get().modal).toBe("commands");
  expect(app.ui.get().modal).toBeNull();
});

it("模板重命名版本失败保留草稿；复制携带未保存正文且不改原稿；删除只销毁模板会话", async () => {
  const { app, manager, canvas } = setup();
  await manager.open({ ...record, version: 2 });
  const session = manager.active!;
  session.store.canvas.view.dispatch(session.store.state.tr.insertText("未保存", 1));
  manager.rename(session, "模板新标题");
  const snapshot = session.store.state;
  vi.stubGlobal("fetch", vi.fn(async () => new Response(null, { status: 409 })));
  await expect(manager.save(session)).rejects.toThrow();
  expect(session.record.title).toBe("模板新标题");
  expect(manager.pending).toEqual([session]);
  const fetcher = vi.fn(async (url: string, init: RequestInit) => {
    if (init.method === "DELETE") {
      expect(url).toContain("?version=2");
      return new Response(null, { status: 204 });
    }
    const body = JSON.parse(String(init.body));
    expect(body).toEqual({ version: 2, title: "模板副本", body: session.store.canvas.getTree() });
    return Response.json({ ...record, slug: "copy", title: "模板副本", body: body.body, version: 1 });
  });
  vi.stubGlobal("fetch", fetcher);
  expect((await manager.duplicate(session, "模板副本")).slug).toBe("copy");
  expect(manager.active).toBe(session);
  expect(session.store.state).toBe(snapshot);
  expect(manager.pending).toEqual([session]);
  expect(app.post.isDirty()).toBe(false);
  const rootState = canvas.view.state;
  await manager.remove(session);
  expect(manager.active).toBeNull();
  expect(manager.sessions.size).toBe(0);
  expect(canvas.view.state).toBe(rootState);
  await manager.open({ ...record, body: { v: 1, blocks: [{ id: "file", type: "core/paragraph", attrs: { text: "主题文件回退" } }] } });
  expect(manager.active!.store.state.doc.textContent).toBe("主题文件回退");
});


it("共享菜单与文章在保存面板独立选择，未选菜单和文章保留草稿，分项放弃只清当前菜单", async () => {
  const { navigationMenus } = await import("../navigation-menus");
  const { app } = setup();
  const manager = navigationMenus(app.context);
  const base = { v: 1 as const, blocks: [] };
  for (const id of [81, 82]) manager.drafts.set(id, { record: { id, title: `Menu ${id}`, body: base, status: "published", version: 1 }, saved: JSON.stringify(base), publishPending: false,
    body: { v: 1, blocks: [{ id: `link-${id}`, type: "core/navigation-link", attrs: { label: `Changed ${id}`, url: "/changed" } }] } });
  app.post.edit({ title: "Unsaved article" });
  const fetcher = vi.fn(async (url: string, init?: RequestInit) => Response.json({ ...manager.drafts.get(Number(url.split("/").at(-1)))!.record, version: 2, body: JSON.parse(String(init?.body)).body }));
  vi.stubGlobal("fetch", fetcher);
  const host = document.createElement("div"); document.body.append(host);
  cleanup.push(() => { render(null, host); host.remove(); manager.drafts.clear(); });
  await act(() => render(<AppContext.Provider value={app}><SiteChangesPanel /></AppContext.Provider>, host));
  const section = (title: string) => [...host.querySelectorAll<HTMLElement>('.npe-site-changes__entity')].find((row) => row.textContent?.includes(title))!;
  await act(() => section("Unsaved article").querySelector<HTMLInputElement>('input[type="checkbox"]')!.click());
  await act(() => section("Menu 82").querySelector<HTMLInputElement>('input[type="checkbox"]')!.click());
  await act(async () => { host.querySelector<HTMLButtonElement>('.npe-publish-panel__header-publish button')!.click(); await new Promise((resolve) => setTimeout(resolve, 20)); });
  expect(fetcher).toHaveBeenCalledTimes(1); expect(String(fetcher.mock.calls[0]![0])).toContain('/content/navigation/81');
  expect(manager.pending.map((item) => item.record.id)).toEqual([82]); expect(app.post.isDirty()).toBe(true);
  await act(() => section("Menu 82").querySelector<HTMLButtonElement>('button')!.click());
  expect(manager.pending).toHaveLength(0); expect(app.post.current().title).toBe("Unsaved article");
});

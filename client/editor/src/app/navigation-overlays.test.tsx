import { render } from "preact";
import { act } from "preact/test-utils";
import { redo, undo } from "prosemirror-history";
import { NodeSelection, type Transaction } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { createCanvas } from "../canvas/create";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { createStore } from "../ui/store";
import { createNotices } from "./components/Snackbars";
import { createPostStore, emptyPost } from "./post";
import { AppContext, createAutosaveHub, type AppServices } from "./services";
import { SiteChangesPanel } from "./sidebar/SiteChangesPanel";
import { createUiStore } from "./ui";
import { navigationOverlays, overlaySlug, type OverlayRecord } from "./navigation-overlays";
import { App } from "./App";
import { NavigationOverlayEditor } from "./NavigationOverlayEditor";
import { __, setTranslations, sprintf } from "@netpress/editor-sdk";
import { NavigationOverlayControl } from "../inspector/NavigationOverlayControl";
import { SiteIdentityStore } from "../site-identity";
import { FieldEdit } from "../bindings/field-edits";
import { PublishButton } from "./header/PublishButton";
import { useShortcuts } from "./useShortcuts";
import { setImageDimensions } from "../canvas/image-dimensions";
import { saveNavigationOverlay } from "./actions";
import { navigationMenus } from "../navigation-menus";
import { blockGlobals } from "./block-global";
import { createRegionStore } from "./region";
import { treeToDoc } from "../serialize/json";

const cleanup: (() => void)[] = [];
afterEach(() => { for (const dispose of cleanup.splice(0)) dispose(); vi.unstubAllGlobals(); });
function setup(extraDefinitions: readonly BlockDefinition[] = [], onTransaction?: (transaction: Transaction) => void) {
  const host = document.createElement("div");
  const canvas = createCanvas(host, { definitions: [...CORE_BLOCKS, ...extraDefinitions],
    ...(onTransaction ? { onTransaction } : {}),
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

it("整页模板从选中引用或列表打开共享组件，保留独立草稿并按复核选项保存", async () => {
  const { app: original, canvas } = setup([{
    name: "core/template-part", title: "模板组件", category: "theme", icon: "layout",
    content: { kind: "none" }, attributes: { slug: { type: "string" } }, supports: { inserter: false },
  }]);
  const parts = [
    { name: "header", label: "页眉", apiPath: "/admin/template-workbench/parts/header" },
    { name: "footer", label: "页脚", apiPath: "/admin/template-workbench/parts/footer" },
  ];
  const region = {
    theme: "theme-a", themeName: "测试主题", name: "template", label: "模板",
    apiPath: "/admin/template-workbench?path=single", saved: true, defaultBody: null,
    versioned: true, parts,
  };
  const rootDoc = treeToDoc(canvas.codec, {
    v: 1, blocks: [{ id: "header-ref", type: "core/template-part", attrs: { slug: "header" } }, ...canvas.getTree().blocks],
  });
  const change = canvas.view.state.tr.replaceWith(0, canvas.view.state.doc.content.size, rootDoc.content);
  canvas.view.dispatch(change.setSelection(NodeSelection.create(change.doc, 0)));
  const rootPost = createRegionStore({ context: original.context, region, getBody: () => canvas.getTree(),
    initial: { ...emptyPost("region"), title: region.label, status: "published", body: canvas.getTree() } });
  const app: AppServices = { ...original, post: rootPost, ui: createUiStore({ fixedToolbar: true, sidebarOpen: false }, "part-toolbar-test"), data: {
    ...original.data, region, type: { name: "template", label: region.label, icon: "layout", supports: [] },
  } };
  const manager = navigationOverlays(app);
  cleanup.push(() => manager.destroy());
  const reads: string[] = [];
  const writes: { url: string; payload: { body: typeof record.body; entityVersion: { id: number; version: number } | null } }[] = [];
  vi.stubGlobal("fetch", vi.fn(async (url: string, init?: RequestInit) => {
    if (!url.includes("/admin/template-workbench")) return Response.json({ items: [], html: "" });
    if (init?.method !== "PUT") {
      reads.push(url);
      const entityVersion = url.endsWith("header") ? null : { id: 42, version: 7 };
      return Response.json({ body: record.body, entityVersion, version: entityVersion?.version ?? 0, updatedAt: null });
    }
    const payload = JSON.parse(String(init.body)) as (typeof writes)[number]["payload"];
    writes.push({ url, payload });
    if (url.endsWith("footer")) return new Response(null, { status: 409 });
    return Response.json({ body: payload.body, entityVersion: { id: 41, version: 1 }, version: 1, updatedAt: null });
  }));
  const host = document.createElement("div");
  document.body.append(host);
  cleanup.push(() => { render(null, host); host.remove(); });
  const settle = () => new Promise((resolve) => setTimeout(resolve, 30));
  const click = (selector: string) => act(async () => {
    host.querySelector<HTMLButtonElement>(selector)!.click();
    await settle();
  });
  await act(() => render(<App services={app} canvasHost={canvas.view.dom.parentElement!} />, host));
  await act(async () => { canvas.view.focus(); await settle(); });
  const originalPart = [...host.querySelectorAll<HTMLButtonElement>(".npe-wbt button")]
    .find(button => button.textContent === __("TemplatePart.EditOriginal"));
  expect(originalPart).toBeDefined();
  await act(async () => { originalPart!.click(); await settle(); });
  const header = manager.active!;
  expect(host.querySelector('[data-template-part="header"]')).not.toBeNull();
  await act(() => header.app.ui.set({ sidebarOpen: true, sidebarTab: "post" }));
  expect(host.querySelector('[data-template-part="header"] .npe-post-card__title')?.textContent).toBe("页眉");
  expect(host.querySelector('[data-template-part="header"] .npe-post-card button')).toBeNull();
  await act(() => header.store.canvas.view.dispatch(header.store.state.tr.insertText("页眉草稿", 1)));
  await click("[data-template-part] .npe-header__back button");
  expect(canvas.view.state.selection).toBeInstanceOf(NodeSelection);
  expect(canvas.view.state.selection.from).toBe(0);
  await click(".npe-header__template-parts > button");
  await act(async () => {
    [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')]
      .find((item) => item.textContent === "页脚")!.click();
    await settle();
  });
  const footer = manager.active!;
  expect(host.querySelector('[data-template-part="footer"]')).not.toBeNull();
  await act(() => footer.store.canvas.view.dispatch(footer.store.state.tr.insertText("页脚草稿", 1)));
  const footerDraft = footer.store.canvas.getTree();
  await click("[data-template-part] .npe-header__back button");
  await click(".npe-header__edit-template-part");
  expect(manager.active).toBe(header);
  expect(header.store.state.doc.textContent).toContain("页眉草稿");
  expect(reads).toEqual(parts.map((part) => app.context.apiBase + part.apiPath));
  await act(() => rootPost.markBodyChanged());
  await click("[data-template-part] .npe-header__publish");
  const checks = () => [...host.querySelectorAll<HTMLInputElement>('.npe-site-changes input[type="checkbox"]')];
  expect(checks()).toHaveLength(3);
  await act(() => { checks()[0]!.click(); checks()[2]!.click(); });
  await click(".npe-publish-panel__header-publish button");
  expect(writes).toEqual([{ url: app.context.apiBase + parts[0]!.apiPath,
    payload: { body: header.store.canvas.getTree(), entityVersion: null } }]);
  expect(manager.pending).toEqual([footer]);
  expect(rootPost.isDirty()).toBe(true);
  await click("[data-template-part] .npe-header__publish");
  await act(() => checks()[0]!.click());
  await click(".npe-publish-panel__header-publish button");
  expect(writes.at(-1)).toEqual({ url: app.context.apiBase + parts[1]!.apiPath,
    payload: { body: footerDraft, entityVersion: { id: 42, version: 7 } } });
  expect(host.querySelector(".npe-site-changes__error")?.textContent).toBe(__("TemplateWorkbench.PartConflict"));
  expect(manager.pending).toEqual([footer]);
  expect(footer.store.canvas.getTree()).toEqual(footerDraft);
  expect(canvas.getTree().blocks[0]!.attrs?.slug).toBe("header");
  expect(rootPost.isDirty()).toBe(true);
});

it("父模板概览按引用展开共享部件，切换选区时保留独立草稿", async () => {
  const { app: original, canvas } = setup([{
    name: "core/template-part", title: "模板组件", category: "theme", icon: "layout",
    content: { kind: "none" }, attributes: { slug: { type: "string" } },
  }]);
  const region = {
    theme: record.theme, themeName: "测试主题", name: "template", label: "模板",
    apiPath: "/admin/template-workbench?path=single", saved: true, defaultBody: null,
    versioned: true, parts: [{ name: "header", label: "页眉", apiPath: "/admin/template-workbench/parts/header" }],
  };
  const refs = ["first-header", "second-header"].map(id => ({
    id, type: "core/template-part", attrs: { slug: "header" },
  }));
  canvas.setTree({ v: 1, blocks: [refs[0]!, ...canvas.getTree().blocks, refs[1]!] });
  const app = {
    ...original, data: { ...original.data, region, type: { ...original.data.type, name: "template" } },
    ui: createUiStore({ secondary: "listView", sidebarOpen: false }, "part-overview-test"),
  };
  const manager = navigationOverlays(app);
  cleanup.push(() => manager.destroy());
  const fetcher = vi.fn(async (url: string) => Response.json(url.endsWith("/parts/header")
    ? { body: record.body, entityVersion: null, version: 0, updatedAt: null } : { html: "", items: [] }));
  vi.stubGlobal("fetch", fetcher);
  const host = document.createElement("div");
  document.body.append(host);
  cleanup.push(() => { render(null, host); host.remove(); });
  await act(() => render(<App services={app} canvasHost={canvas.view.dom.parentElement!} />, host));
  const list = () => [...host.querySelectorAll<HTMLElement>(".npe-lv__leaf")];
  const expand = (id: string) => host.querySelector<HTMLButtonElement>(`[data-block-id="${id}"] .npe-lv__expander`)!;
  const choose = (row: HTMLElement, shiftKey = false) => {
    row.querySelector(".npe-lv__button")!.dispatchEvent(new MouseEvent("click", { bubbles: true, shiftKey }));
  };
  await act(async () => {
    expand("first-header").click();
    expand("second-header").click();
    await manager.preparePart("header");
  });
  expect(manager.active).toBeNull();
  expect(list().map(row => [row.dataset.blockId, row.getAttribute("aria-level")]))
    .toEqual([["first-header", "1"], ["overlay", "2"], ["root", "1"], ["second-header", "1"], ["overlay", "2"]]);
  expect(fetcher.mock.calls.filter(([url]) => url.endsWith("/parts/header"))).toHaveLength(1);
  await act(() => choose(list()[1]!));
  const session = manager.active!;
  const firstAnchor = manager.inlineAnchor;
  await act(() => choose(list()[4]!, true));
  expect(manager.inlineAnchor).toBe(firstAnchor);
  await act(() => choose(list()[2]!));
  await act(() => choose(list()[1]!, true));
  expect(manager.active).toBeNull();
  expect(manager.inlineAnchor).toBeNull();
  expect(list().filter(row => row.getAttribute("aria-selected") === "true").map(row => row.dataset.blockId))
    .toEqual(["first-header", "root"]);
  await act(() => session.store.canvas.view.dispatch(session.store.state.tr.insertText("共享草稿", 1)));
  await act(() => choose(list()[4]!));
  expect(manager.active).toBe(session);
  expect(manager.inlineAnchor).not.toBe(firstAnchor);
  expect(list().filter(row => row.getAttribute("aria-selected") === "true")).toEqual([list()[4]]);
  await act(() => choose(list()[2]!));
  expect(manager.active).toBeNull();
  expect(manager.pending).toEqual([session]);
  expect(canvas.view.state.doc.textContent).toBe("文章正文");
  expect(session.store.state.doc.textContent).toContain("共享草稿");
});

it("模板插入器和区块选项选择已存部件，替换保持引用 ID 和属性并可撤销", async () => {
  let onTransaction: ((transaction: Transaction) => void) | null = null;
  const { app: original, canvas } = setup([{
    name: "core/template-part", title: "模板组件", category: "theme", icon: "layout",
    content: { kind: "none" },
    attributes: { slug: { type: "string" }, tagName: { type: "string" } },
    supports: { inserter: false },
  }], (transaction) => onTransaction?.(transaction));
  const parts = [
    { name: "header", label: "默认页眉", apiPath: "/parts/header" },
    { name: "custom", label: "自定义页眉", apiPath: "/parts/custom", area: "header", previewUrl: "/parts/custom/preview" },
    { name: "footer", label: "自定义页脚", apiPath: "/parts/footer", area: "footer" },
  ] as const;
  const region = {
    theme: "theme-a", themeName: "测试主题", name: "template", label: "模板",
    apiPath: "/admin/template-workbench?path=single", saved: true, defaultBody: null,
    versioned: true, parts,
  };
  const header = { id: "header-ref", type: "core/template-part", attrs: { slug: "header", tagName: "header" } };
  const initial = treeToDoc(canvas.codec, { v: 1, blocks: [header, ...canvas.getTree().blocks] });
  const { view } = canvas;
  const replace = view.state.tr.replaceWith(0, view.state.doc.content.size, initial.content);
  view.dispatch(replace.setMeta("addToHistory", false));
  const post = createRegionStore({ context: original.context, region, getBody: () => canvas.getTree(),
    initial: { ...emptyPost("region"), title: region.label, status: "published", body: canvas.getTree() } });
  const app: AppServices = {
    ...original, post, data: { ...original.data, region },
    ui: createUiStore({ secondary: "inserter", fixedToolbar: true }),
  };
  onTransaction = (transaction) => {
    app.store.notify(transaction);
    if (transaction.docChanged) post.markBodyChanged();
  };
  view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
  const fetcher = vi.fn(async (_url: string, _init?: RequestInit) => Response.json({ items: [], html: "" }));
  vi.stubGlobal("fetch", fetcher);
  const host = document.createElement("div");
  document.body.append(host);
  cleanup.push(() => { render(null, host); host.remove(); });
  await act(() => render(<App services={app} canvasHost={view.dom.parentElement!} />, host));

  const dialog = () => document.querySelector<HTMLElement>(".npe-template-part-picker")!;
  const options = () => [...dialog().querySelectorAll<HTMLButtonElement>('[role="option"]')];
  const inserter = host.querySelector<HTMLButtonElement>('[data-key="core/template-part"]')!;
  expect(inserter.draggable).toBe(false);
  await act(() => { inserter.focus(); inserter.click(); });
  expect(document.activeElement).toBe(dialog().querySelector('input[type="search"]'));
  expect(post.isDirty()).toBe(false);
  await act(async () => {
    document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await new Promise((resolve) => setTimeout(resolve, 220));
  });
  expect(dialog()).toBeNull();
  expect(document.activeElement).toBe(inserter);
  expect(view.state.doc.eq(initial)).toBe(true);
  await act(() => inserter.click());
  await act(() => options().find((option) => option.textContent === "自定义页脚")!.click());
  expect(canvas.getTree().blocks[1]).toMatchObject({ type: "core/template-part", attrs: { slug: "footer" } });
  expect(post.isDirty()).toBe(true);

  await act(() => app.ui.set({ secondary: null }));
  await act(() => view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0))));
  const more = host.querySelector<HTMLButtonElement>(`.npe-wbt button[aria-label="${__("MoreMenu.Options")}"]`)!;
  await act(() => more.click());
  await act(() => {
    [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')]
      .find((item) => item.textContent === __("MediaControl.Replace"))!.click();
  });
  expect(dialog().getAttribute("aria-label")).toBe(__("TemplatePartPicker.ChooseHeader"));
  expect(options().map((option) => option.textContent)).toEqual(["自定义页眉"]);
  expect(dialog().querySelector("iframe")?.getAttribute("sandbox")).toBe("allow-same-origin");
  const search = dialog().querySelector<HTMLInputElement>('input[type="search"]')!;
  await act(() => { search.value = "页脚"; search.dispatchEvent(new Event("input", { bubbles: true })); });
  expect(options()).toHaveLength(0);
  await act(() => { search.value = "custom"; search.dispatchEvent(new Event("input", { bubbles: true })); });
  await act(() => { search.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true })); });
  expect(document.activeElement).toBe(options()[0]);
  await act(() => options()[0]!.click());
  expect(canvas.getTree().blocks[0]).toEqual({ ...header, attrs: { ...header.attrs, slug: "custom" } });
  expect(view.state.selection).toBeInstanceOf(NodeSelection);

  await act(() => { expect(undo(view.state, view.dispatch)).toBe(true); });
  expect(canvas.getTree().blocks[0]).toEqual(header);
  await act(() => { expect(undo(view.state, view.dispatch)).toBe(true); });
  expect(view.state.doc.eq(initial)).toBe(true);
  await act(() => { expect(redo(view.state, view.dispatch)).toBe(true); });
  await act(() => { expect(redo(view.state, view.dispatch)).toBe(true); });
  expect(canvas.getTree().blocks[0]!.attrs?.slug).toBe("custom");
  expect(fetcher.mock.calls.some(([, init]) => init?.method === "PUT" || init?.method === "POST")).toBe(false);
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

it("覆盖层侧栏空列表保留陈旧引用；缺失警告可重置或创建，合法选择可编辑且禁用和失败安全恢复", async () => {
  const { app, manager } = setup();
  const preview = vi.spyOn(app.store.canvas.patterns, "preview").mockResolvedValue("<p>已选覆盖层预览</p>");
  cleanup.push(() => preview.mockRestore());
  app.post.edit({ title: "原文章草稿" });
  // 用带重排占位符和 HTML 字面量的完整译文验证安全插值。
  setTranslations({ locale: "zh-CN", domains: { netpress: { messages: {
    "Navigation.MissingOverlayTitle": "{0}（缺失）",
    "Navigation.EditOverlayTitle": "编辑覆盖层：{0}",
    "Navigation.MissingOverlayWarning": "<b>所选的覆盖层模板组件缺失或已被删除。</b>{1}或{0}。",
    "Navigation.ResetDefaultOverlay": "重置为默认覆盖层",
    "Navigation.CreateNewOverlay": "创建新的覆盖层",
    "Navigation.CreateNewOverlayTemplate": "创建新的覆盖层模板",
  } } } });
  cleanup.push(() => setTranslations(undefined));
  let items: { slug: string; title: string }[] = [];
  let failCreate = false;
  let failIndex = false;
  const fetcher = vi.fn(async (url: string, init?: RequestInit) => {
    if (url.endsWith("active/navigation-overlays")) return failIndex ? new Response(null, { status: 500 }) : Response.json({ theme: record.theme, items });
    if (init?.method === "POST") return failCreate ? new Response(null, { status: 500 }) : Response.json(record);
    expect(url).toBe("/tenant/api/v1/admin/themes/theme-a/navigation-overlays/dialog");
    return Response.json(record);
  });
  vi.stubGlobal("fetch", fetcher);
  const host = document.createElement("div"); document.body.append(host);
  cleanup.push(() => { render(null, host); host.remove(); });
  let value: string | null = "missing";
  let disabled = false;
  const changed = vi.fn((next: string | null) => { value = next; show(); });
  const show = () => render(<AppContext.Provider value={app}><NavigationOverlayControl value={value} disabled={disabled} onChange={changed} /></AppContext.Provider>, host);
  const settle = () => new Promise((resolve) => setTimeout(resolve, 30));
  const reload = async () => { await act(() => { manager.indexRevision++; manager.notify(); }); await act(async () => { await settle(); }); };
  const select = async (next: string) => { await act(() => {
    const input = host.querySelector<HTMLSelectElement>("select")!;
    input.value = next; input.dispatchEvent(new Event("change", { bubbles: true }));
  }); };
  const button = (key: string) => [...host.querySelectorAll<HTMLButtonElement>("button")].find((item) => item.textContent === __(key))!;
  await act(async () => { show(); await settle(); });
  expect(host.querySelectorAll("button")).toHaveLength(1);
  expect(button("Navigation.CreateOverlay")).toBeTruthy();
  expect(host.querySelector("select")).toBeNull();
  expect(host.querySelector('[role="status"]')).toBeNull();
  expect(changed).not.toHaveBeenCalled();
  expect(value).toBe("missing");

  items = [{ slug: record.slug, title: record.title }];
  await reload();
  const missingOption = host.querySelector<HTMLOptionElement>('option[value="missing"]')!;
  expect(missingOption.textContent).toBe("missing（缺失）");
  expect(host.querySelector(".npe-navigation-template__edit")).toBeNull();
  expect(host.querySelector('option[value=""]')?.textContent).toBe(__("Common.Default"));
  expect(host.querySelector('[role="status"] b')).toBeNull();
  expect(host.querySelector('[role="status"]')?.textContent).toContain("<b>");
  expect(host.querySelectorAll('[role="status"] button')).toHaveLength(2);
  expect(host.querySelectorAll("button")).toHaveLength(3);
  expect(fetcher.mock.calls.every(([url]) => url.endsWith("active/navigation-overlays"))).toBe(true);
  disabled = true;
  await act(() => show());
  await act(() => { for (const item of host.querySelectorAll<HTMLButtonElement>("button")) item.click(); });
  await select(record.slug);
  expect(changed).not.toHaveBeenCalled();
  expect(fetcher).toHaveBeenCalledTimes(2);
  disabled = false;
  await act(() => show());
  await act(() => button("Navigation.ResetDefaultOverlay").click());
  expect(value).toBeNull();
  expect(host.querySelector('[role="status"]')).toBeNull();
  await select(record.slug);
  await act(async () => { await settle(); });
  expect(preview).toHaveBeenCalledWith(record.body, true);
  expect(host.querySelector(".npe-navigation-template__preview [inert] p")?.textContent).toBe("已选覆盖层预览");
  expect(host.querySelector(".npe-navigation-template__edit")?.getAttribute("aria-label")).toBe(sprintf(__("Navigation.EditOverlayTitle"), record.title));
  await act(async () => { button("Navigation.EditOverlay").click(); await settle(); });
  expect(manager.active?.record.slug).toBe(record.slug);
  await act(() => manager.close());
  await select("");
  expect(value).toBeNull();
  expect(host.querySelector(".npe-navigation-template__preview")).toBeNull();
  expect(host.querySelector(".npe-navigation-template__edit")).toBeNull();
  // 其它主题引用只显示当前主题默认项，不能请求跨主题模板。
  value = "theme-b//dialog";
  await act(() => show());
  expect(host.querySelector<HTMLSelectElement>("select")!.value).toBe("");
  expect(host.querySelector('[role="status"]')).toBeNull();
  expect(host.querySelector(".npe-navigation-template__edit")).toBeNull();

  value = "missing";
  failCreate = true;
  await act(() => show());
  await act(async () => { button("Navigation.CreateNewOverlay").click(); await settle(); });
  expect(host.querySelector('[role="alert"]')).toBeTruthy();
  expect(value).toBe("missing");
  expect(button("Navigation.CreateNewOverlay").disabled).toBe(false);
  expect(manager.active).toBeNull();
  failCreate = false;
  await act(async () => { button("Navigation.CreateNewOverlay").click(); await settle(); });
  expect(value).toBe(record.slug);
  expect(host.querySelector('[role="alert"]')).toBeNull();
  expect(manager.active?.record.slug).toBe(record.slug);
  await act(() => manager.close());
  expect(app.post.current().title).toBe("原文章草稿");
  expect(app.post.isDirty()).toBe(true);

  failIndex = true;
  await reload();
  expect(host.querySelector('[role="alert"]')).toBeTruthy();
  expect([...host.querySelectorAll<HTMLButtonElement>("button")].every((item) => item.disabled)).toBe(true);
  expect(host.querySelector<HTMLSelectElement>("select")!.disabled).toBe(true);
  failIndex = false;
  await reload();
  expect(host.querySelector('[role="alert"]')).toBeNull();
  expect(host.querySelector<HTMLSelectElement>("select")!.disabled).toBe(false);
  const calls = fetcher.mock.calls.length;
  await act(() => render(<AppContext.Provider value={{ ...app, context: { ...app.context, user: { ...app.context.user, capabilities: [] } } }}><NavigationOverlayControl value={value} disabled={false} onChange={changed} /></AppContext.Provider>, host));
  expect(host.childElementCount).toBe(0);
  expect(fetcher).toHaveBeenCalledTimes(calls);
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
  for (const id of [81, 82]) manager.drafts.set(id, { record: { id, title: `Menu ${id}`, body: base, status: "published", version: 1 }, saved: base, publishPending: false,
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


it("模板正式保存分开图片尺寸历史，失败仍合组，在途编辑与销毁不丢正文", async () => {
  const { app, manager, canvas } = setup();
  const root = { tree: canvas.getTree(), pm: canvas.view.state.doc.toJSON() };
  const body = { v: 1 as const, blocks: [
    { id: "image", type: "core/image", attrs: { src: "/saved.jpg", width: "240px", height: "150px",
      caption: "保留说明", alt: "保留替代文本", link: "/preserved", customMarginTop: "12px" } },
    { id: "sibling", type: "core/paragraph", attrs: { text: "保留兄弟段落" } },
  ] };
  const scene = async (slug: string) => {
    await manager.open({ ...record, slug, body });
    const session = manager.active!;
    const { view } = session.store.canvas;
    const snapshot = () => ({ tree: session.store.canvas.getTree(), pm: view.state.doc.toJSON() });
    const dimension = (width: string) => {
      expect(setImageDimensions(view.state.doc.firstChild!, {
        width, height: "150px", aspectRatio: null, scale: "cover",
      })(view.state, view.dispatch, view)).toBe(true);
    };
    return { session, view, snapshot, dimension };
  };
  for (const width of ["160px", "auto"]) {
    const current = await scene(`success-${width}`);
    const baseline = current.snapshot();
    current.dimension("180px");
    const saved = current.snapshot();
    const fetcher = vi.fn(async (_url: string, init: RequestInit) => {
      const sent = JSON.parse(String(init.body));
      expect(sent).toEqual({ version: 0, title: record.title, body: saved.tree });
      return Response.json({ ...current.session.record, ...sent, version: 1 });
    });
    vi.stubGlobal("fetch", fetcher);
    await manager.save(current.session);
    expect(fetcher).toHaveBeenCalledOnce();
    expect(manager.dirty(current.session)).toBe(false);
    current.dimension(width);
    const edited = current.snapshot();
    expect(manager.dirty(current.session)).toBe(true);
    // 全树和 PM 文档共同验证保存边界不会覆盖说明、旁侧属性和兄弟块。
    for (const [command, expected, dirty] of [
      [undo, saved, false], [undo, baseline, true], [redo, saved, false], [redo, edited, true],
    ] as const) {
      expect(command(current.view.state, current.view.dispatch)).toBe(true);
      expect(current.snapshot()).toEqual(expected);
      expect(manager.dirty(current.session)).toBe(dirty);
      if (expected === baseline) expect(undo(current.view.state, current.view.dispatch)).toBe(false);
    }
    expect(redo(current.view.state, current.view.dispatch)).toBe(false);
  }
  const failure = await scene("failed");
  const baseline = failure.snapshot();
  failure.dimension("180px");
  vi.stubGlobal("fetch", vi.fn(async () => new Response(null, { status: 500 })));
  await expect(manager.save(failure.session)).rejects.toThrow();
  failure.dimension("160px");
  const edited = failure.snapshot();
  expect(undo(failure.view.state, failure.view.dispatch)).toBe(true);
  expect(failure.snapshot()).toEqual(baseline);
  expect(undo(failure.view.state, failure.view.dispatch)).toBe(false);
  expect(redo(failure.view.state, failure.view.dispatch)).toBe(true);
  expect(failure.snapshot()).toEqual(edited);
  expect(manager.dirty(failure.session)).toBe(true);

  for (const destroy of [false, true]) {
    const current = await scene(`inflight-${destroy}`);
    current.dimension("180px");
    const sent = current.snapshot();
    let finish!: () => void;
    vi.stubGlobal("fetch", vi.fn((_url: string, init: RequestInit) => new Promise<Response>((resolve) => {
      const payload = JSON.parse(String(init.body));
      expect(payload.body).toEqual(sent.tree);
      finish = () => resolve(Response.json({ ...current.session.record, ...payload, version: 1 }));
    })));
    const saving = manager.save(current.session);
    current.dimension("160px");
    const latest = current.snapshot();
    manager.rename(current.session, "响应前改名");
    if (destroy) current.session.store.canvas.destroy();
    const dispatch = vi.spyOn(current.view, "dispatch");
    finish();
    await saving;
    expect(current.snapshot()).toEqual(latest);
    expect(current.session.savedBody).toBe(JSON.stringify(sent.tree));
    expect(current.session.record.title).toBe("响应前改名");
    expect(current.session.savedTitle).toBe(record.title);
    expect(manager.dirty(current.session)).toBe(true);
    if (destroy) expect(dispatch).not.toHaveBeenCalled();
    else {
      expect(undo(current.view.state, current.view.dispatch)).toBe(true);
      expect(current.snapshot().tree).toEqual(body);
      expect(redo(current.view.state, current.view.dispatch)).toBe(true);
      expect(current.snapshot()).toEqual(latest);
    }
    dispatch.mockRestore();
  }
  expect({ tree: canvas.getTree(), pm: canvas.view.state.doc.toJSON() }).toEqual(root);
  expect(app.post.isDirty()).toBe(false);
});

it("模板按钮与输入内快捷键直接保存、失败可重试，并发与混合站点更改进入复核", async () => {
  const { app: original, canvas } = setup();
  const context = { ...original.context, user: { ...original.context.user, capabilities: ["site:themes", "site:settings"] } };
  const siteIdentity = new SiteIdentityStore(context);
  const app = { ...original, context, siteIdentity };
  const manager = navigationOverlays(app);
  const menus = navigationMenus(context);
  const globals = blockGlobals(app.store);
  cleanup.push(() => { manager.destroy(); menus.drafts.clear(); globals.destroy(); });
  let finish!: (ok: boolean) => void;
  const fetcher = vi.fn((url: string, init?: RequestInit): Promise<Response> => {
    if (url.endsWith("/settings/site")) return Promise.resolve(Response.json({ name: "站点", description: "", url: "/", logoId: 0, iconId: 0 }));
    if (url.endsWith("/block-styles")) return Promise.resolve(Response.json({ theme: "theme-a", version: 1, values: {} }));
    expect(init?.method).toBe("PUT");
    expect(url).toBe("/tenant/api/v1/admin/themes/theme-a/navigation-overlays/dialog");
    const sent = JSON.parse(String(init?.body));
    return new Promise<Response>((resolve) => { finish = (ok) => resolve(ok
      ? Response.json({ ...record, ...sent, version: sent.version + 1 }) : new Response(null, { status: 500 })); });
  });
  vi.stubGlobal("fetch", fetcher);
  await siteIdentity.load();
  await manager.open(record);
  const session = manager.active!;
  const root = { tree: canvas.getTree(), pm: canvas.view.state.doc.toJSON() };
  const notify = vi.spyOn(app.notices, "notify");
  function Shell() { useShortcuts(session.app, true); return <div class="npe-app">
    <div role="region" aria-label="模板顶栏" tabIndex={-1}><PublishButton /></div>
    <div role="region" aria-label="模板内容" tabIndex={-1}><input aria-label="模板输入" /></div>
    <div role="region" hidden tabIndex={-1} /><div role="region" inert tabIndex={-1} />
  </div>; }
  const host = document.createElement("div"); document.body.append(host);
  cleanup.push(() => { render(null, host); host.remove(); });
  await act(() => render(<AppContext.Provider value={session.app}><Shell /></AppContext.Provider>, host));
  const regions = host.querySelectorAll<HTMLElement>('[role="region"]');
  const regionKey = (target: Element, init: KeyboardEventInit) => {
    const event = new KeyboardEvent("keydown", { bubbles: true, cancelable: true, ...init });
    target.dispatchEvent(event);
    return event.defaultPrevented;
  };
  host.querySelector("input")!.focus();
  expect(regionKey(host.querySelector("input")!, { key: "`", code: "Backquote", ctrlKey: true })).toBe(true);
  expect(document.activeElement).toBe(regions[0]);
  expect(regionKey(regions[0]!, { key: "N", code: "KeyN", shiftKey: true, altKey: true })).toBe(true);
  expect(document.activeElement).toBe(regions[1]);
  expect(regionKey(regions[1]!, { key: "~", code: "Backquote", ctrlKey: true, shiftKey: true })).toBe(true);
  expect(document.activeElement).toBe(regions[0]);
  expect(regionKey(regions[0]!, { key: "N", code: "KeyN", shiftKey: true, altKey: true, isComposing: true })).toBe(false);
  session.app.ui.set({ modal: "keyboard-shortcuts" });
  expect(regionKey(regions[0]!, { key: "`", code: "Backquote", ctrlKey: true })).toBe(false);
  session.app.ui.set({ modal: null });
  const button = () => host.querySelector<HTMLButtonElement>(".npe-header__publish")!;
  const requests = () => fetcher.mock.calls.filter(([, init]) => init?.method === "PUT");
  const shortcut = async (input = false) => {
    const event = new KeyboardEvent("keydown", { key: "s", ctrlKey: true, bubbles: true, cancelable: true });
    await act(() => {
      const target = input ? host.querySelector("input")! : document;
      if (target instanceof HTMLInputElement) target.focus();
      target.dispatchEvent(event);
    });
    expect(event.defaultPrevented).toBe(true);
  };
  const edit = async () => { await act(() => session.store.canvas.view.dispatch(session.store.state.tr.insertText("改动", 1))); };
  expect(button().getAttribute("aria-disabled")).toBe("true");
  await act(() => button().click());
  await shortcut(true);
  expect(requests()).toHaveLength(0);
  await edit();
  await act(() => button().click());
  expect(manager.busy).toBe(true);
  expect(requests()).toHaveLength(1);
  await shortcut(); await shortcut(true);
  await act(() => button().click());
  expect(requests()).toHaveLength(1);
  await act(async () => { finish(true); await new Promise((resolve) => setTimeout(resolve, 0)); });
  expect(manager.busy).toBe(false);
  expect(manager.dirty(session)).toBe(false);
  expect(session.app.ui.get().publishPanel).toBeNull();
  expect(notify).toHaveBeenLastCalledWith(sprintf(__("Notices.ItemUpdated"), __("Navigation.TemplatePart")), undefined, "editor-save");
  expect(button().getAttribute("aria-disabled")).toBe("true");
  await edit();
  await shortcut(true);
  expect(requests()).toHaveLength(2);
  await act(async () => { finish(false); await new Promise((resolve) => setTimeout(resolve, 0)); });
  expect(manager.dirty(session)).toBe(true);
  expect(manager.busy).toBe(false);
  expect(button().getAttribute("aria-disabled")).not.toBe("true");
  expect(notify.mock.calls.at(-1)?.[0]).toContain(__("Actions.SavingFailed").replace(/[。.]$/, ""));
  await shortcut();
  expect(requests()).toHaveLength(3);
  await act(async () => { finish(true); await new Promise((resolve) => setTimeout(resolve, 0)); });
  expect(manager.dirty(session)).toBe(false);
  expect(JSON.parse(String(requests()[2]![1]!.body)).version).toBe(1);
  await edit();
  expect(await saveNavigationOverlay(app)).toBe(false);
  const expectReview = async (keyboard: boolean) => {
    const count = requests().length;
    await act(() => session.app.ui.set({ publishPanel: null }));
    if (keyboard) await shortcut(true); else await act(() => button().click());
    expect(session.app.ui.get().publishPanel).toBe("save");
    expect(requests()).toHaveLength(count);
    expect(manager.dirty(session)).toBe(true);
    await act(() => session.app.ui.set({ publishPanel: null }));
  };
  await act(() => app.post.edit({ format: "gallery" }));
  await expectReview(false);
  await act(() => app.post.edit({ format: "standard" }));
  expect(app.post.isDirty()).toBe(false);
  await act(async () => manager.open({ ...record, slug: "other" }));
  const other = manager.active!;
  await act(() => other.store.canvas.view.dispatch(other.store.state.tr.insertText("其它模板草稿", 1)));
  expect(await saveNavigationOverlay(session.app)).toBe(false);
  await act(async () => manager.open(record));
  await expectReview(true);
  await act(() => { expect(undo(other.store.state, other.store.canvas.view.dispatch)).toBe(true); });
  const empty = { v: 1 as const, blocks: [] };
  await act(() => { menus.drafts.set(81, { record: { id: 81, title: "菜单", body: empty, status: "published", version: 1 },
    saved: empty, publishPending: false, body: record.body }); manager.notify(); });
  await expectReview(false);
  await act(() => { menus.drafts.clear(); manager.notify(); siteIdentity.edit("logoId", 8); });
  await expectReview(true);
  await act(() => siteIdentity.edit("logoId", 0));
  expect({ tree: canvas.getTree(), pm: canvas.view.state.doc.toJSON() }).toEqual(root);
  // 根画布推广样式后恢复原文，单独验证根全局样式也会触发复核。
  await act(async () => {
    canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(0, "customFontSize", "22px"));
    const rows = await globals.review(app.store.state.doc.firstChild!);
    expect(globals.apply("root", rows)).toBe(true);
  });
  expect(globals.pending).toBe(true);
  expect({ tree: canvas.getTree(), pm: canvas.view.state.doc.toJSON() }).toEqual(root);
  expect(app.post.isDirty()).toBe(false);
  await expectReview(false);
  expect(requests()).toHaveLength(3);
  expect(session.record.version).toBe(2);
});

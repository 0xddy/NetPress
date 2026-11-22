import { findById } from "../../serialize/ids";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { afterEach, describe, expect, it, vi } from "vitest";
import { setTranslations } from "@netpress/editor-sdk";
import { createCanvas } from "../../canvas/create";
import type { MountContext } from "../../context";
import { CORE_BLOCKS } from "../../schema/definitions";
import { createStore } from "../../ui/store";
import { createNotices } from "../components/Snackbars";
import { ReviewNotice } from "../components/ReviewNotice";
import { CodeEditor } from "../canvas/CodeEditor";
import type { EditorPageData } from "../data";
import { Header } from "../header/Header";
import { createPostStore, emptyPost, loadPost, readPost, type PostRecord } from "../post";
import { createRegionStore } from "../region";
import { RelatedEditorContext } from "../related-editor";
import { AppContext, createAutosaveHub, useApp, type AppServices } from "../services";
import { createUiStore, useUi } from "../ui";
import { PublishPanel } from "./PublishPanel";
import { Sidebar } from "./Sidebar";
import { openPublish, prePublishEnabled, setPrePublishEnabled } from "./publish";

const flush = (ms = 60) => new Promise((resolve) => setTimeout(resolve, ms));
let mounts: HTMLElement[] = [];

afterEach(() => {
  for (const el of mounts) {
    render(null, el);
    el.remove();
  }
  mounts = [];
  window.localStorage.clear();
  document.getElementById("np-i18n")?.remove();
  setTranslations(undefined);
  vi.unstubAllGlobals();
});

const context: MountContext = {
  apiBase: "/api/v1",
  csrf: { header: "X-Csrf", token: "t" },
  user: { id: 1, name: "阿草", capabilities: [] },
  locale: "zh-CN",
  page: { url: "/admin/content/posts/7", title: "编辑", pluginId: "netpress" },
};

const data: EditorPageData = {
  type: {
    name: "posts",
    label: "文章",
    icon: "posts",
    supports: ["title", "body", "excerpt", "featuredImage", "comments", "author", "sticky"],
  },
  contentId: 7,
  can: { publish: true, delete: true, editOthers: true, unfilteredHtml: true },
  taxonomies: [
    {
      name: "category",
      label: "分类目录",
      itemLabel: "分类",
      hierarchical: true,
      canCreate: true,
      terms: [
        { id: 1, name: "未分类", parentId: null },
        { id: 2, name: "随笔", parentId: 1 },
      ],
      defaultTermId: 1,
    },
  ],
  templates: [
    { value: "default", label: "默认模板" },
    { value: "wide", label: "通栏" },
  ],
  authors: [
    { id: 1, name: "阿草" },
    { id: 2, name: "小明" },
  ],
  parents: [],
  permalink: { prefix: "http://np.test/", suffix: "/" },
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

/** 发布面板在外壳里是盖在右边的覆盖层（App.tsx 的 .npe-app__actions），这里照样挂一个。 */
function Actions() {
  const app = useApp();
  const ui = useUi(app.ui);
  return ui.publishPanel !== null ? <PublishPanel /> : null;
}

function FixtureHeader({ compact }: { readonly compact: boolean }) {
  const ui = useUi(useApp().ui);
  return <Header covered={compact && ui.publishPanel !== null} />;
}

/** 与外壳相同，仅在代码模式挂载本地 JSON 编辑状态。 */
function CodeMode() {
  const app = useApp();
  const ui = useUi(app.ui);
  return ui.mode === "code" ? <CodeEditor /> : null;
}

async function setup(record: Partial<PostRecord> = {}, pageData: EditorPageData = data,
  openRelatedEditor: ((url: string, trigger: HTMLElement) => void) | null = null,
  compact = false) {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  ui.className = "npe-app";
  document.body.append(host, ui);
  mounts.push(host, ui);
  const canvas = createCanvas(host, {
    definitions: [...CORE_BLOCKS],
    tree: record.body ?? {
      v: 1,
      blocks: [{ id: "a", type: "core/paragraph", attrs: { text: "一段文字。" } }],
    },
  });
  const store = createStore(canvas, context);
  const postOptions = {
    context,
    data: pageData,
    initial: { ...emptyPost("posts"), id: 7, title: "研究用文章", ...record },
    getBody: () => canvas.getTree(),
  };
  const post = pageData.region
    ? createRegionStore({ ...postOptions, region: pageData.region })
    : createPostStore({ ...postOptions, replaceUrl: () => {} });
  const app: AppServices = {
    store,
    ui: createUiStore({ sidebarOpen: true, sidebarTab: "post" }),
    post,
    data: pageData,
    context,
    notices: createNotices(),
    announce: () => {},
    autosave: createAutosaveHub(),
  };
  await act(() => {
    render(
      <AppContext.Provider value={app}>
        <RelatedEditorContext.Provider value={openRelatedEditor}>
          <FixtureHeader compact={compact} />
          <ReviewNotice />
          <CodeMode />
          <Sidebar />
          <Actions />
        </RelatedEditorContext.Provider>
      </AppContext.Provider>,
      ui,
    );
  });
  return { app, ui };
}

const texts = (root: HTMLElement, selector: string) =>
  [...root.querySelectorAll(selector)].map((el) => el.textContent?.trim());

it("同步样板原件可为区块命名、取消停用及单独撤销，其他绑定仍保留", async () => {
  const overrideName = "  配方名称  ";
  const explicit = { text: { source: "core/post-meta", args: { key: "excerpt" } } };
  const original = { id: "p", type: "core/paragraph", attrs: { text: "样板正文" }, bindings: explicit };
  const other = { id: "duplicate", type: "core/paragraph", name: overrideName };
  const { app, ui } = await setup({ type: "pattern", body: { v: 1, blocks: [original, other] } }, {
    ...data, type: { ...data.type, name: "pattern", label: "样板" },
  });
  const { canvas } = app.store;
  const { view } = canvas;
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({ dispatchTransaction(tr) { dispatch.call(view, tr); app.store.notify(tr); } });
  await act(() => app.ui.set({ sidebarTab: "block" }));
  const trigger = ui.querySelector<HTMLButtonElement>(".npe-pattern-overrides__trigger")!;
  trigger.closest("details")!.open = true;
  const dialog = () => document.querySelector<HTMLElement>(".npe-pattern-overrides-dialog");
  const confirm = () => dialog()!.querySelector<HTMLButtonElement>("button[type=submit]")!;
  await act(() => trigger.click());
  const input = dialog()!.querySelector("input")!;
  expect(document.activeElement).toBe(input);
  expect(confirm().getAttribute("aria-disabled")).toBe("true");
  await act(() => {
    input.value = overrideName;
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
  expect(confirm().getAttribute("aria-disabled")).toBe("false");
  await act(() => confirm().click());
  const enabled = { ...explicit, __default: { source: "core/pattern-overrides" } };
  expect(canvas.getTree().blocks[0]).toMatchObject({ name: overrideName, bindings: enabled });
  expect(document.activeElement).toBe(trigger);

  await act(() => trigger.click());
  expect(dialog()!.querySelector("input")).toBeNull();
  await act(() => dialog()!.querySelector<HTMLButtonElement>(".is-tertiary")!.click());
  expect(canvas.getTree().blocks[0]!.bindings).toEqual(enabled);
  expect(document.activeElement).toBe(trigger);
  await act(() => trigger.click());
  await act(() => confirm().click());
  expect(canvas.getTree().blocks[0]!.name).toBe(overrideName);
  expect(canvas.getTree().blocks[0]!.bindings).toEqual(explicit);
  expect(document.activeElement).toBe(trigger);

  await act(() => { expect(undo(view.state, view.dispatch)).toBe(true); });
  expect(canvas.getTree().blocks[0]!.bindings).toEqual(enabled);
  await act(() => { expect(undo(view.state, view.dispatch)).toBe(true); });
  expect(canvas.getTree().blocks[0]).toMatchObject(original);
  expect(canvas.getTree().blocks[0]!.name).toBeUndefined();
  await act(() => {
    app.post.edit({ fields: { sync_status: "unsynced" } });
    app.store.notify();
  });
  expect(ui.querySelector(".npe-pattern-overrides__trigger")).toBeNull();
});

describe("设置栏的「文章」标签", () => {
  it("定时文章取消密码、选择现在后按常规保存，重开仍保留高版本区块的复核标记", async () => {
    const future = new Date(Date.now() + 45 * 86400000).toISOString();
    const body: PostRecord["body"] = { v: 1, blocks: [
      { id: "review", type: "core/paragraph", v: 99, needsReview: true, attrs: { text: "待复核", extra: "保留" } },
    ] };
    const { app, ui } = await setup({ status: "scheduled", password: "旧密码", publishedAt: future, body });
    const existing = app.post.current();
    let stored = existing;
    const request = vi.fn(async (_url: string, init: RequestInit) => {
      if (init.method === "PUT") {
        const patch = JSON.parse(String(init.body)) as Partial<PostRecord>;
        stored = { ...stored, ...patch, publishedAt: patch.publishedAt ?? stored.publishedAt,
          password: patch.password === "" ? null : patch.password ?? stored.password, version: existing.version + 1 };
      }
      return Response.json(stored);
    });
    vi.stubGlobal("fetch", request);
    const status = ui.querySelector<HTMLButtonElement>('[aria-label^="更改状态："]')!;
    status.click();
    await flush();
    document.querySelector<HTMLInputElement>(".npe-c-popover .npe-sb-checkbox__input")!.click();
    status.click();
    await flush();
    ui.querySelector<HTMLButtonElement>('[aria-label^="更改日期："]')!.click();
    await flush();
    const now = [...document.querySelectorAll<HTMLButtonElement>(".npe-c-popover button")]
      .find(button => button.textContent === "现在")!;
    now.click();
    expect(app.post.current()).toMatchObject({ publishedAt: null, status: "published", password: null });
    // 改回未来日期仍能继续原来的计划。
    app.post.edit({ publishedAt: future });
    expect(app.post.current().status).toBe("scheduled");
    app.post.edit({ publishedAt: null, title: "更新标题" });
    const start = Date.now();
    expect((await app.post.save("save")).ok).toBe(true);
    const sent = request.mock.calls.find(([, init]) => init.method === "PUT");
    const payload = JSON.parse(String(sent?.[1].body)) as PostRecord;
    expect(payload).toMatchObject({ title: "更新标题", status: "published", password: "", body });
    expect(Date.parse(payload.publishedAt!)).toBeGreaterThanOrEqual(start);
    expect(Date.parse(payload.publishedAt!)).toBeLessThanOrEqual(Date.now());
    const reopened = await loadPost(context, "posts", 7);
    expect(reopened).toMatchObject({ status: "published", password: null, publishedAt: payload.publishedAt, body });
  });
  it("正式修订随读取与保存更新，至少两版时按 WP 顺序显示真实对比链接", async () => {
    const revisionData = {
      ...data,
      type: { ...data.type, supports: [...data.type.supports, "revisions"] },
      urls: { ...data.urls, revisions: "/admin/content/posts/{id}/revisions" },
    };
    let count = 1;
    const fetcher = vi.fn<typeof fetch>(
      async () =>
        new Response(JSON.stringify({ ...emptyPost("posts"), id: 7, revisionCount: count }), {
          headers: { "Content-Type": "application/json" },
        }),
    );
    vi.stubGlobal("fetch", fetcher);
    const initial = await loadPost(context, "posts", 7, revisionData);
    expect(fetcher.mock.calls[0]).toEqual([
      "/api/v1/content/posts/7?revisionCount=1",
      expect.any(Object),
    ]);
    const { app, ui } = await setup(initial, revisionData);
    expect(ui.querySelector(".npe-post-revisions")).toBeNull();
    count = 2;
    await act(async () => {
      app.post.edit({ title: "第二稿" });
      expect((await app.post.save("draft")).ok).toBe(true);
    });
    const button = ui.querySelector<HTMLButtonElement>(".npe-post-revisions button")!;
    expect(button.textContent).toBe("2");
    expect(button.getAttribute("aria-label")).toBe("打开修订版本界面：2 个修订版本");
    const labels = texts(ui, ".npe-post-row__label");
    expect(labels.indexOf("修订版本")).toBe(labels.indexOf("讨论") + 1);
    expect(fetcher.mock.calls).toHaveLength(2);
    expect(fetcher.mock.calls[1]?.[0]).toBe("/api/v1/content/posts/7?revisionCount=1");
    await act(async () => {
      await app.post.trash();
    });
    expect(fetcher.mock.calls[2]?.[0]).toBe("/api/v1/content/posts/7");
    expect(JSON.parse((fetcher.mock.calls[2]?.[1] as RequestInit).body as string)).toEqual({
      status: "trashed",
      version: 0,
    });

    // 不支持修订、缺少入口、新内容或计数不足时不显示行；缺少字段按零处理。
    expect(readPost({}, "posts").revisionCount).toBe(0);
    for (const [record, pageData] of [
      [{ revisionCount: 2 }, { ...data, urls: revisionData.urls }],
      [{ revisionCount: 2 }, { ...revisionData, urls: data.urls }],
      [{ revisionCount: 2, id: null }, revisionData],
      [{ revisionCount: 0 }, revisionData],
    ] as const) {
      const hidden = await setup(record, pageData);
      expect(hidden.ui.querySelector(".npe-post-revisions")).toBeNull();
    }
    for (const pageData of [
      { ...data, urls: revisionData.urls },
      { ...revisionData, urls: data.urls },
    ]) {
      await loadPost(context, "posts", 7, pageData);
      expect(fetcher.mock.lastCall?.[0]).toBe("/api/v1/content/posts/7");
    }
    const fresh = await setup({ id: null }, revisionData);
    await act(async () => {
      await fresh.app.post.save("draft");
    });
    expect(fetcher.mock.lastCall?.[0]).toBe("/api/v1/content/posts?revisionCount=1");
  });

  it("文章卡重命名与两处回收站确认仅在确认后写入，失败保留正文并恢复正确焦点", async () => {
    const { app, ui } = await setup(
      { title: "<研究> & 文章" },
      {
        ...data,
        urls: { ...data.urls, revisions: "/revisions/{id}" },
      },
    );
    const trashPost = vi.spyOn(app.post, "trash").mockResolvedValue({ ok: false });
    const savePost = vi
      .spyOn(app.post, "save")
      .mockResolvedValue({ ok: false, message: "保存失败" });
    const body = app.store.canvas.view.state.doc;
    app.post.markBodyChanged();
    const bottom = ui.querySelector<HTMLButtonElement>(".npe-post-trash")!;
    bottom.click();
    await flush();
    let dialog = document.querySelector<HTMLElement>(".npe-post-action")!;
    expect(document.activeElement).toBe(dialog);
    expect(dialog.querySelector("h1")).toBeNull();
    expect(dialog.textContent).toContain("<研究> & 文章");
    expect(dialog.querySelector("研究")).toBeNull();
    dialog.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await flush(260);
    expect(document.querySelector(".npe-post-action")).toBeNull();
    expect(document.activeElement).toBe(bottom);
    expect(trashPost).not.toHaveBeenCalled();
    expect(savePost).not.toHaveBeenCalled();

    const toggle = ui.querySelector<HTMLButtonElement>(".npe-post-card .npe-c-dropdown > button")!;
    const menuAction = async (id: "rename" | "trash") => {
      toggle.click();
      await flush();
      const items = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')];
      expect(items.map((item) => item.textContent)).not.toContain("修订版本");
      items
        .find((item) => item.textContent === (id === "rename" ? "重命名" : "移至回收站"))!
        .click();
      await flush();
    };
    await menuAction("trash");
    dialog = document.querySelector<HTMLElement>(".npe-post-action")!;
    expect(document.activeElement).toBe(dialog.querySelector(".npe-post-action__cancel"));
    dialog.querySelector<HTMLButtonElement>(".npe-post-action__cancel")!.click();
    await flush();
    expect(document.activeElement).toBe(toggle);
    expect(trashPost).not.toHaveBeenCalled();
    await menuAction("trash");
    dialog = document.querySelector<HTMLElement>(".npe-post-action")!;
    const form = dialog.querySelector("form")!;
    form.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    form.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    await flush();
    expect(trashPost).toHaveBeenCalledTimes(1);
    expect(dialog.querySelector('[role="alert"]')).not.toBeNull();
    expect(app.store.canvas.view.state.doc).toBe(body);
    expect(app.post.isDirty()).toBe(true);
    dialog.querySelector<HTMLButtonElement>(".npe-post-action__cancel")!.click();
    await flush();

    await menuAction("rename");
    let input = document.querySelector<HTMLInputElement>(".npe-post-action input")!;
    expect(document.activeElement).toBe(input);
    expect(input.required).toBe(true);
    input.value = "本地新标题";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    expect(app.post.current().title).toBe("<研究> & 文章");
    document.querySelector<HTMLButtonElement>(".npe-post-action__cancel")!.click();
    await flush();
    expect(app.post.current().title).toBe("<研究> & 文章");
    expect(savePost).not.toHaveBeenCalled();
    await menuAction("rename");
    input = document.querySelector<HTMLInputElement>(".npe-post-action input")!;
    input.value = "确认的新标题";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    document
      .querySelector(".npe-post-action form")!
      .dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    await flush();
    expect(savePost).toHaveBeenCalledWith("save");
    expect(document.querySelector('.npe-post-action [role="alert"]')?.textContent).toBe("保存失败");
    expect(app.post.current().title).toBe("确认的新标题");
    expect(app.store.canvas.view.state.doc).toBe(body);
    savePost.mockResolvedValue({ ok: true });
    document
      .querySelector(".npe-post-action form")!
      .dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    await flush();
    expect(document.querySelector(".npe-post-action")).toBeNull();
    expect(document.activeElement).toBe(toggle);
  });

  it("新建页面卡重命名仅修改本地标题，首次保存前没有回收站动作或网络写入", async () => {
    const { app, ui } = await setup(
      { ...emptyPost("pages") },
      {
        ...data,
        contentId: null,
        type: { ...data.type, name: "pages", label: "页面", icon: "pages" },
      },
    );
    const savePost = vi.spyOn(app.post, "save");
    expect(ui.querySelector(".npe-post-trash")).toBeNull();
    ui.querySelector<HTMLButtonElement>(".npe-post-card .npe-c-dropdown > button")!.click();
    await flush();
    const items = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')];
    expect(items.some((item) => item.textContent === "移至回收站")).toBe(false);
    items.find((item) => item.textContent === "重命名")!.click();
    await flush();
    const input = document.querySelector<HTMLInputElement>(".npe-post-action input")!;
    input.value = "页面标题";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    document
      .querySelector(".npe-post-action form")!
      .dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    await flush();
    expect(app.post.current().title).toBe("页面标题");
    expect(app.post.current().id).toBeNull();
    expect(app.post.isDirty()).toBe(true);
    expect(savePost).not.toHaveBeenCalled();
    expect(document.querySelector(".npe-post-action")).toBeNull();
  });

  it("新文章以撰写默认形式为基线，首次保存保留默认值并尊重标准选择和在途修改", async () => {
    const pageData: EditorPageData = {
      ...data,
      contentId: null,
      type: { ...data.type, name: "post", postFormats: ["quote"], defaultPostFormat: "image" },
    };
    const { app, ui } = await setup({ ...emptyPost("post") }, pageData);
    expect(app.post.current().format).toBe("image");
    expect(app.post.isDirty()).toBe(false);
    const trigger = () =>
      [...ui.querySelectorAll<HTMLButtonElement>(".npe-post-row button")].find((button) =>
        button.getAttribute("aria-label")?.startsWith("更改格式："),
      )!;
    expect(trigger().textContent).toBe("图片");
    trigger().click();
    await flush();
    const radios = () => [
      ...document.querySelectorAll<HTMLInputElement>('[aria-label="格式"] input[type="radio"]'),
    ];
    expect(radios().find((input) => input.checked)?.value).toBe("image");
    radios()
      .find((input) => input.value === "standard")!
      .click();
    await flush();
    expect(app.post.current().format).toBe("standard");
    expect(app.post.isDirty()).toBe(true);
    radios()
      .find((input) => input.value === "image")!
      .click();
    await flush();
    expect(app.post.isDirty()).toBe(false);
    let respond!: (response: Response) => void;
    const fetcher = vi.fn<typeof fetch>(
      () =>
        new Promise<Response>((resolve) => {
          respond = resolve;
        }),
    );
    vi.stubGlobal("fetch", fetcher);
    const saving = app.post.save("draft");
    const payload = JSON.parse(String(fetcher.mock.calls[0]![1]?.body));
    expect(fetcher.mock.calls[0]![1]?.method).toBe("POST");
    expect(payload.format).toBe("image");
    radios()
      .find((input) => input.value === "standard")!
      .click();
    respond(Response.json({ ...app.post.get().record, ...payload, id: 8, version: 1 }));
    expect((await saving).ok).toBe(true);
    expect(app.post.get().record.format).toBe("image");
    expect(app.post.current().format).toBe("standard");
    expect(app.post.isDirty()).toBe(true);
    fetcher.mockImplementation(async (_url, init) =>
      Response.json({ ...app.post.get().record, ...JSON.parse(String(init?.body)), version: 2 }),
    );
    expect((await app.post.save("save")).ok).toBe(true);
    expect(JSON.parse(String(fetcher.mock.calls[1]![1]?.body)).format).toBe("standard");
    expect(app.post.isDirty()).toBe(false);
    // 下一篇在首次创建前明确选标准，也必须覆盖站点的非标准默认值。
    const next = createPostStore({
      context,
      data: pageData,
      initial: emptyPost("post"),
      getBody: () => ({ v: 1, blocks: [] }),
      replaceUrl: () => {},
    });
    next.edit({ format: "standard" });
    expect((await next.save("draft")).ok).toBe(true);
    expect(fetcher.mock.calls[2]![1]?.method).toBe("POST");
    expect(JSON.parse(String(fetcher.mock.calls[2]![1]?.body)).format).toBe("standard");
    // 旧站点不提供默认值、显式空值和标准默认值都沿用空记录的标准形式。
    for (const defaultPostFormat of [undefined, null, "standard"]) {
      const type = { ...data.type, name: "post", postFormats: ["quote"] };
      const legacy = createPostStore({
        context,
        data: {
          ...pageData,
          type: defaultPostFormat === undefined ? type : { ...type, defaultPostFormat },
        },
        initial: emptyPost("post"),
        getBody: () => ({ v: 1, blocks: [] }),
      });
      expect(legacy.current().format).toBe("standard");
      expect(legacy.isDirty()).toBe(false);
    }
  });

  it("文章格式保留主题未提供的当前形式，选择仅标脏，正式保存后重读并可恢复标准", async () => {
    const pageData = {
      ...data,
      type: {
        ...data.type,
        name: "post",
        postFormats: ["audio", "quote", "gallery"],
        defaultPostFormat: "quote",
      },
    };
    const { app, ui } = await setup({ type: "post", format: "image" }, pageData);
    const fetcher = vi.fn<typeof fetch>(async (_url, init) => {
      const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
      return Response.json({ ...app.post.get().record, ...body, version: 2 });
    });
    vi.stubGlobal("fetch", fetcher);
    expect(app.post.isDirty()).toBe(false);
    const trigger = () =>
      [...ui.querySelectorAll<HTMLButtonElement>(".npe-post-row button")].find((button) =>
        button.getAttribute("aria-label")?.startsWith("更改格式："),
      )!;
    expect(trigger().textContent).toBe("图片");
    trigger().click();
    await flush();
    const popover = () =>
      document.querySelector<HTMLElement>('[role="dialog"][aria-label="格式"]')!;
    const radios = () => [...popover().querySelectorAll<HTMLInputElement>('input[type="radio"]')];
    expect(radios().map((input) => input.value)).toEqual([
      "gallery",
      "image",
      "quote",
      "standard",
      "audio",
    ]);
    expect(radios().find((input) => input.checked)?.value).toBe("image");
    expect(fetcher).not.toHaveBeenCalled();
    // 未修改形式时保存不携带 format，也不会重置主题已不再提供的图片形式。
    expect((await app.post.save("save")).ok).toBe(true);
    expect(JSON.parse(String(fetcher.mock.calls[0]![1]?.body))).not.toHaveProperty("format");
    expect(app.post.current().format).toBe("image");
    radios()
      .find((input) => input.value === "quote")!
      .click();
    await flush();
    expect(app.post.isDirty()).toBe(true);
    expect(app.post.current().format).toBe("quote");
    expect(trigger().textContent).toBe("引语");
    expect(popover()).not.toBeNull();
    radios()
      .find((input) => input.value === "image")!
      .click();
    await flush();
    expect(app.post.isDirty()).toBe(false);
    radios()
      .find((input) => input.value === "quote")!
      .click();
    await flush();
    expect(fetcher).toHaveBeenCalledTimes(1);
    let respond!: (response: Response) => void;
    fetcher.mockImplementationOnce(
      () =>
        new Promise<Response>((resolve) => {
          respond = resolve;
        }),
    );
    const saving = app.post.save("save");
    const payload = JSON.parse(String(fetcher.mock.calls[1]![1]?.body));
    expect(payload.format).toBe("quote");
    radios()
      .find((input) => input.value === "image")!
      .click();
    respond(Response.json({ ...app.post.get().record, ...payload, version: 3 }));
    expect((await saving).ok).toBe(true);
    expect(app.post.get().record.format).toBe("quote");
    expect(app.post.current().format).toBe("image");
    expect(app.post.isDirty()).toBe(true);
    await flush();
    radios()
      .find((input) => input.value === "quote")!
      .click();
    expect(readPost({ ...app.post.current(), ...payload }, "post").format).toBe("quote");
    expect(app.post.isDirty()).toBe(false);
    await flush();
    radios()
      .find((input) => input.value === "standard")!
      .click();
    await flush();
    expect(app.post.current().format).toBe("standard");
    expect((await app.post.save("save")).ok).toBe(true);
    expect(JSON.parse(String(fetcher.mock.calls[2]![1]?.body)).format).toBe("standard");
    popover().dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await flush();
    expect(popover()).toBeNull();
    expect(document.activeElement).toBe(trigger());
    trigger().click();
    await flush();
    document.body.dispatchEvent(new MouseEvent("mousedown", { bubbles: true }));
    await flush();
    expect(popover()).toBeNull();
    app.store.canvas.view.setProps({ editable: () => false });
    app.store.notify();
    await flush();
    expect(trigger().disabled).toBe(true);
  });

  it("没有主题格式或非文章类型时不显示格式入口", async () => {
    for (const type of [
      { ...data.type, name: "post", defaultPostFormat: "quote" },
      { ...data.type, name: "post", postFormats: [], defaultPostFormat: "quote" },
      { ...data.type, name: "page", postFormats: ["quote"], defaultPostFormat: "quote" },
    ]) {
      const { app, ui } = await setup(emptyPost(type.name), { ...data, contentId: null, type });
      expect(texts(ui, ".npe-post-row__label")).not.toContain("格式");
      expect(app.post.current().format).toBe("standard");
    }
  });

  it("区域也使用正式保存响应的诊断，失败保持提示，再次通过后清除且不覆盖画布", async () => {
    const { app, ui } = await setup(
      {
        body: {
          v: 1,
          blocks: [
            {
              id: "region",
              type: "core/paragraph",
              needsReview: true,
              attrs: { text: "区域正文" },
            },
          ],
        },
      },
      {
        ...data,
        region: {
          theme: "test",
          themeName: "测试主题",
          name: "footer",
          label: "页脚",
          apiPath: "/admin/themes/test/regions/footer",
          saved: true,
          defaultBody: null,
        },
      },
    );
    const { view } = app.store.canvas;
    view.dispatch(view.state.tr.insertText("未保存", 1));
    app.post.markBodyChanged();
    const doc = view.state.doc;
    const fetcher = vi
      .fn()
      .mockResolvedValueOnce(Response.json({ message: "失败" }, { status: 500 }))
      .mockResolvedValueOnce(Response.json({ body: { v: 1, blocks: [] }, version: 2 }));
    vi.stubGlobal("fetch", fetcher);
    expect((await app.post.save("save")).ok).toBe(false);
    await flush();
    expect(ui.querySelector(".npe-review-notice")).not.toBeNull();
    expect(app.post.isDirty()).toBe(true);
    expect((await app.post.save("save")).ok).toBe(true);
    await flush();
    expect(ui.querySelector(".npe-review-notice")).toBeNull();
    expect(view.state.doc).toBe(doc);
    expect(JSON.parse(String(fetcher.mock.calls[1]![1].body)).body.blocks[0].attrs.text).toContain(
      "未保存",
    );
  });

  it("正式保存的多层诊断只定位唯一同类型区块，保留未保存编辑，修正保存后清除", async () => {
    const { app, ui } = await setup({
      body: {
        v: 1,
        blocks: [
          {
            id: "group",
            type: "core/group",
            children: [
              {
                id: "target",
                type: "core/paragraph",
                name: "自定义段落",
                attrs: { text: "原文" },
                needsReview: true,
              },
              { id: "", type: "core/paragraph", needsReview: true },
            ],
          },
          { id: "unknown", type: "sample/missing", needsReview: true },
          { id: "duplicate", type: "core/paragraph", needsReview: true },
          { id: "duplicate", type: "core/heading" },
          { id: "title", type: "core/heading", needsReview: true },
        ],
      },
    });
    const notice = () => ui.querySelector<HTMLElement>(".npe-review-notice");
    expect(notice()?.textContent).toContain("1.1 · 自定义段落");
    expect(notice()?.textContent).toContain("1.2 · 段落");
    expect(notice()?.textContent).toContain("2 · sample/missing");
    expect(notice()?.textContent).toContain("5 · 标题");
    expect(notice()?.querySelectorAll("button")).toHaveLength(3);
    app.ui.set({ mode: "code" });
    await flush();
    const json = ui.querySelector<HTMLTextAreaElement>(".npe-code-editor__body")!;
    json.focus();
    json.value = '{ "blocks": [未完成';
    json.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    json.blur();
    await flush();
    expect(json.getAttribute("aria-invalid")).toBe("true");
    expect(notice()?.querySelector("button")).toBeNull();
    expect(notice()?.textContent).toContain("1.1 · 自定义段落");
    notice()!.querySelector<HTMLElement>("li span")!.click();
    await flush();
    expect(app.ui.get().mode).toBe("code");
    expect(ui.querySelector(".npe-code-editor__body")).toBe(json);
    expect(json.value).toBe('{ "blocks": [未完成');
    // 显式返回视觉模式后才恢复导航；诊断本身不切换编辑模式。
    app.ui.set({ mode: "visual" });
    await flush();
    expect(notice()?.querySelectorAll("button")).toHaveLength(3);
    const { view } = app.store.canvas;
    // 在前面插入未保存区块，原层级索引不再指向同一节点。
    view.dispatch(
      view.state.tr.insert(
        0,
        app.store.canvas.codec.schema.nodes.core_paragraph!.create({ id: "new" }),
      ),
    );
    app.store.notify();
    app.post.markBodyChanged();
    await flush();
    const before = view.state.doc;
    [...notice()!.querySelectorAll<HTMLButtonElement>("button")]
      .find((button) => button.textContent?.includes("自定义段落"))!
      .click();
    expect(
      view.state.selection.$from.parent.attrs.id === "target" ||
        view.state.selection.$from.nodeAfter?.attrs.id === "target",
    ).toBe(true);
    expect(view.state.doc).toBe(before);
    expect(app.post.isDirty()).toBe(true);

    // 当前同 ID 的区块被改成其他类型，诊断仍保留但不能误选。
    let targetPos = 0;
    view.state.doc.descendants((node, pos) => {
      if (node.attrs.id === "target") targetPos = pos;
    });
    view.dispatch(
      view.state.tr.setNodeMarkup(targetPos, app.store.canvas.codec.schema.nodes.core_heading, {
        id: "target",
      }),
    );
    app.store.notify();
    await flush();
    expect(
      [...notice()!.querySelectorAll("button")].some((button) =>
        button.textContent?.includes("自定义段落"),
      ),
    ).toBe(false);
    const edited = app.store.canvas.getTree();
    const fetcher = vi.fn(async () =>
      Response.json({ ...app.post.current(), body: edited, version: 2 }),
    );
    vi.stubGlobal("fetch", fetcher);
    const liveDoc = view.state.doc;
    expect((await app.post.save("draft")).ok).toBe(true);
    await flush();
    // 未知区块会保留原始标记；服务端响应才是诊断消失的依据。
    expect(notice()?.textContent).toContain("sample/missing");
    expect(view.state.doc).toBe(liveDoc);
    fetcher.mockImplementation(async () =>
      Response.json({ ...app.post.current(), body: { v: 1, blocks: [] }, version: 3 }),
    );
    expect((await app.post.save("draft")).ok).toBe(true);
    await flush();
    expect(notice()).toBeNull();
    expect(view.state.doc).toBe(liveDoc);
    const normal = await setup();
    expect(normal.ui.querySelector(".npe-review-notice")).toBeNull();
  });

  it("页面语言表切换后，顶栏、发布按钮、状态与日历使用英文并恢复中文", async () => {
    // 组件已导入后才提供页面译文，覆盖模块级标签过早求值的回归。
    const catalog = document.createElement("script");
    catalog.id = "np-i18n";
    catalog.type = "application/json";
    catalog.textContent = JSON.stringify({
      locale: "en-US",
      domains: {
        netpress: {
          messages: {
            "SavedState.SaveDraft": "Save draft",
            "Content.Publish": "Publish",
            "Common.Cancel": "Cancel",
            "Sidebar.CloseSettings": "Close settings",
            "单个区块\u0004Sidebar.Block": "Block",
            "Format.Draft": "Draft",
            "Format.PendingReview": "Pending review",
            "Format.Private": "Private",
            "PublishPanel.Scheduled": "Scheduled",
            "PublishPanel.Published": "Published",
            "Rows.ChangeStatus": "Change status: {0}",
            "Rows.ChangeDate": "Change date: {0}",
            "Format.NotReadyToPublish": "Not ready to publish.",
            "Format.October": "October",
            "Format.Mon": "Mon",
            "PublishPanel.AreYouReadyToPublish": "Ready to publish?",
            "Format.At": "{0}/{1}/{2} {3}",
            "Format.Label": "{0}/{1} {2}",
          },
        },
      },
    });
    document.head.append(catalog);
    setTranslations(undefined);
    const { app, ui } = await setup({ publishedAt: "2026-10-27T09:56:00Z" });
    expect(ui.querySelector(".npe-header__save-draft")?.textContent).toBe("Save draft");
    expect(ui.querySelector(".npe-header__publish")?.textContent).toBe("Publish");
    expect(ui.querySelector('[aria-label="Close settings"]')).not.toBeNull();
    expect(texts(ui, '[role="tab"]')).toContain("Block");

    ui.querySelector<HTMLButtonElement>('[aria-label="Change status: Draft"]')!.click();
    await flush();
    const status = document.querySelector<HTMLElement>(".npe-c-popover")!;
    expect(texts(status, ".npe-sb-radio__label")).toEqual([
      "Draft",
      "Pending review",
      "Private",
      "Scheduled",
      "Published",
    ]);
    expect(status.textContent).toContain("Not ready to publish.");
    status.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await flush();

    ui.querySelector<HTMLButtonElement>('[aria-label^="Change date:"]')!.click();
    await flush();
    const calendar = document.querySelector<HTMLElement>(".npe-c-popover")!;
    expect(calendar.querySelector(".npe-sb-calendar__month")?.textContent).toBe("October 2026");
    expect(texts(calendar, '[role="columnheader"]')[0]).toBe("Mon");
    calendar.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await flush();

    ui.querySelector<HTMLButtonElement>(".npe-header__publish")!.click();
    await flush();
    expect(texts(ui, ".npe-publish-panel__header button")).toEqual(["Cancel", "Publish"]);
    expect(ui.querySelector(".npe-publish-panel__prepublish strong")?.textContent).toBe(
      "Ready to publish?",
    );

    // 增强导航替换页面表，下一次正常重绘恢复中文，无须重新导入组件。
    catalog.textContent = JSON.stringify({
      locale: "zh-CN",
      domains: { netpress: { messages: {} } },
    });
    app.ui.set({ publishPanel: null });
    await flush();
    expect(ui.querySelector(".npe-header__save-draft")?.textContent).toBe("保存草稿");
    expect(ui.querySelector(".npe-header__publish")?.textContent).toBe("发布");
    expect(ui.querySelector('[aria-label="关闭设置"]')).not.toBeNull();
    expect(texts(ui, '[role="tab"]')).toContain("区块");
    expect(ui.querySelector('[aria-label="更改状态：草稿"]')).not.toBeNull();
    ui.querySelector<HTMLButtonElement>('[aria-label^="更改日期："]')!.click();
    await flush();
    expect(document.querySelector(".npe-sb-calendar__month")?.textContent).toBe("10 月 2026");
    expect(document.querySelector('[role="columnheader"]')?.textContent).toBe("周一");
  });

  it("新文章默认署名登录用户，手动换作者后保存、重开仍保留署名", async () => {
    const { app, ui } = await setup({ id: null }, { ...data, contentId: null });
    const author = ui.querySelector<HTMLButtonElement>('[aria-label="更改作者：阿草"]')!;
    expect(app.post.current().authorId).toBe(context.user.id);
    expect(app.post.isDirty()).toBe(false);
    const save = vi.fn(async (_url: string, init: RequestInit) => {
      return Response.json({ ...JSON.parse(String(init.body)), id: 7, version: 1 });
    });
    vi.stubGlobal("fetch", save);
    expect((await app.post.save("draft")).ok).toBe(true);
    expect(JSON.parse(String(save.mock.calls[0]![1].body)).authorId).toBe(context.user.id);
    author.click();
    await flush();
    const select = document.querySelector<HTMLSelectElement>(".npe-c-popover select")!;
    expect(select.value).toBe(String(context.user.id));
    select.value = "2";
    select.dispatchEvent(new Event("change", { bubbles: true }));
    expect((await app.post.save("publish", "published")).ok).toBe(true);
    expect(JSON.parse(String(save.mock.calls[1]![1].body)).authorId).toBe(2);

    const reopened = await setup(app.post.current(), {
      ...data,
      can: { ...data.can, editOthers: false },
    });
    expect(texts(reopened.ui, ".npe-post-row__control")).toContain("小明");
    expect(reopened.ui.querySelector('[aria-label^="更改作者"]')).toBeNull();
  });

  it("编辑已有模板关闭菜单并把返回焦点交给模板选项按钮", async () => {
    const openRelatedEditor = vi.fn();
    const { app, ui } = await setup({}, data, openRelatedEditor);
    const editUrl = "/admin/site-editor/templates/edit?path=templates%2Fsingle.json";
    await act(() => app.ui.set({ contentTemplate: {
      body: { v: 1, blocks: [] }, title: "单篇", editUrl, canAssign: true, canChange: true,
    } }));
    const trigger = ui.querySelector<HTMLButtonElement>('button[aria-label="模板选项：单篇"]')!;
    await act(() => trigger.click());
    const command = document.querySelector<HTMLButtonElement>(".npe-c-menu button[role=menuitem]")!;
    await act(() => command.click());
    expect(openRelatedEditor).toHaveBeenCalledWith(editUrl, trigger);
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(document.activeElement).toBe(trigger);
  });

  it("卡片、特色图片、摘要与各行按类型支持的来，状态弹出层能改状态与密码", async () => {
    const { app, ui } = await setup();
    expect(readPost({ template: "" }, "post").template).toBeNull();
    expect(ui.querySelector(".npe-post-card__title")?.textContent).toBe("研究用文章");
    expect(ui.querySelector(".npe-post-featured__toggle")?.textContent).toBe("设置特色图片");
    expect(ui.querySelector(".npe-post-excerpt .npe-c-button")?.textContent).toBe("添加摘要…");
    expect(texts(ui, ".npe-post-row__label")).toEqual([
      "状态",
      "发布",
      "别名",
      "作者",
      "模板",
      "讨论",
    ]);
    expect(texts(ui, ".npe-post-row__control .npe-c-button")).toEqual([
      "草稿",
      "立即",
      "研究用文章",
      "（未指定）",
      "默认模板",
      "开放",
    ]);
    expect(
      [...ui.querySelectorAll(".npe-post-row__control .npe-c-button")].map((button) =>
        button.getAttribute("aria-label"),
      ),
    ).toEqual([
      "更改状态：草稿",
      "更改日期：立即",
      "更改链接：研究用文章",
      "更改作者：（未指定）",
      "模板选项：默认模板",
      "更改讨论选项：开放",
    ]);
    // 分类目录面板：树形勾选 + 「添加分类」
    expect(texts(ui, ".npe-c-panel__toggle")).toContain("分类目录");
    expect(texts(ui, ".npe-terms__item .npe-sb-checkbox__label")).toEqual(["未分类", "随笔"]);

    // 点开状态弹出层
    const status = ui.querySelector<HTMLButtonElement>(".npe-post-row__control .npe-c-button")!;
    status.click();
    await flush();
    const popover = document.querySelector<HTMLElement>(".npe-c-popover")!;
    expect(popover.querySelector(".npe-sb-popover-header__title")?.textContent).toBe(
      "状态与可见性",
    );
    expect(texts(popover, ".npe-sb-radio__label")).toEqual([
      "草稿",
      "待审",
      "私密",
      "已计划",
      "已发布",
    ]);
    const published = [...popover.querySelectorAll<HTMLInputElement>(".npe-sb-radio__input")][4]!;
    published.click();
    await flush();
    expect(app.post.current().status).toBe("published");
    expect(status.getAttribute("aria-label")).toBe("更改状态：已发布");

    // 密码保护：勾上出密码框，选私密时清掉密码
    const guard = popover.querySelector<HTMLInputElement>(".npe-sb-checkbox__input")!;
    guard.click();
    await flush();
    expect(app.post.current().password).toBe("");
    expect(document.querySelector(".npe-post-status__password")).not.toBeNull();
    const privateOption = [
      ...document.querySelectorAll<HTMLInputElement>(".npe-sb-radio__input"),
    ][2]!;
    privateOption.click();
    await flush();
    expect(app.post.current().status).toBe("private");
    expect(app.post.current().password).toBeNull();
    popover.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await flush();
    expect(document.querySelector(".npe-c-popover")).toBeNull();
    expect(document.activeElement).toBe(status);
  });

  it("勾上分类就记进 terms；「区块」标签是区块卡加属性面板", async () => {
    vi.stubGlobal("fetch", vi.fn().mockResolvedValue(new Response(JSON.stringify({ items: [] }))));
    const { app, ui } = await setup(
      {},
      {
        ...data,
        taxonomies: [
          ...data.taxonomies,
          { name: "tag", label: "标签", itemLabel: "标签", hierarchical: false, canCreate: true },
        ],
      },
    );
    const tagLabel = ui.querySelector<HTMLLabelElement>(".npe-tokens > label")!;
    const tagInput = ui.querySelector<HTMLInputElement>(".npe-tokens__input")!;
    expect(tagLabel.textContent).toBe("添加标签");
    expect(tagLabel.htmlFor).toBe(tagInput.id);
    expect(tagInput.labels?.[0]).toBe(tagLabel);
    expect(ui.querySelector(".npe-tokens .npe-sb-help")?.textContent).toBe("用逗号或回车分隔。");
    const box = ui.querySelectorAll<HTMLInputElement>(
      ".npe-terms__item .npe-sb-checkbox__input",
    )[1]!;
    box.click();
    await flush();
    expect(app.post.current().terms.category).toEqual([2]);

    app.ui.set({ sidebarTab: "block" });
    await flush();
    expect(ui.querySelector(".npe-block-card__title")?.textContent).toBe("段落");
    expect(ui.querySelector(".npe-block-card__where")).toBeNull();
    // 仅验证侧栏订阅：缩小开关的可用性由顶栏场景单独覆盖。
    render(
      <AppContext.Provider value={app}>
        <Sidebar />
      </AppContext.Provider>,
      ui,
    );
    const { canvas } = app.store;
    canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "overview-group",
          type: "core/group",
          attrs: { tagName: "main" },
          children: [{ id: "child", type: "core/paragraph", attrs: { text: "保留正文" } }],
        },
      ],
    });
    const select = (pos: number) => {
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, pos)),
      );
      app.store.notify();
    };
    select(0);
    app.ui.set({ zoomedOut: true });
    await flush();
    expect(ui.querySelector(".npe-block-card__title")?.textContent).toBe("组");
    expect(texts(ui, "details > summary")).toEqual(["高级"]);
    expect(ui.querySelector(".npe-styles")).toBeNull();
    expect(ui.querySelector(".npe-typography")).toBeNull();
    expect(ui.querySelector("select[id$='-tag']")).not.toBeNull();
    const before = canvas.getTree();
    // 同在缩小模式下，其他区块保留原检查器。
    select(1);
    await flush();
    expect(ui.querySelector(".npe-block-card__title")?.textContent).toBe("段落");
    expect(ui.querySelector(".npe-typography")).not.toBeNull();
    select(0);
    app.ui.set({ zoomedOut: false });
    await flush();
    expect(ui.querySelector(".npe-typography")).not.toBeNull();
    expect(canvas.getTree()).toEqual(before);
    canvas.setTree({ v: 1, blocks: [{ id: "section", type: "core/group", attrs: { templateLock: "contentOnly" }, children: [
      { id: "content", type: "core/paragraph", attrs: { text: "只改正文" } },
      { id: "disabled", type: "core/group", children: [] },
    ] }] });
    select(1);
    await flush();
    expect(ui.querySelector(".npe-typography")).toBeNull();
    expect(ui.querySelector(".npe-styles")).toBeNull();
    select(findById(canvas.view.state.doc, "disabled")!.pos);
    await flush();
    expect(ui.querySelector(".npe-block-card__title")?.textContent).toBe("组");
    expect(ui.querySelector("input, select, textarea")).toBeNull();

  });

  it("「发布前检查」的偏好决定顶栏按钮是开面板还是直接发", async () => {
    const { app } = await setup();
    expect(prePublishEnabled(app.ui)).toBe(true);
    openPublish(app);
    expect(app.ui.get().publishPanel).toBe("pre");
    app.ui.set({ publishPanel: null });
    setPrePublishEnabled(false, app.ui);
    expect(prePublishEnabled(app.ui)).toBe(false);
    openPublish(app);
    await flush();
    // 关了偏好就不开面板，直接走发布（这里没有服务端，面板保持关着）
    expect(app.ui.get().publishPanel).toBeNull();
  });

  it("「发布前检查」面板：取消在左、发布在右，底下是「总是显示发布前检查。」", async () => {
    vi.stubGlobal(
      "fetch",
      vi
        .fn<typeof fetch>()
        .mockImplementation(
          async (url, init) =>
            new Response(
              JSON.stringify(
                init?.method === "POST" || String(url).endsWith("/3")
                  ? { id: 3, name: "研究", parentId: null }
                  : { items: [] },
              ),
            ),
        ),
    );
    const { app, ui } = await setup(
      {},
      {
        ...data,
        taxonomies: [
          ...data.taxonomies,
          { name: "tag", label: "标签", itemLabel: "标签", hierarchical: false, canCreate: true },
        ],
      },
    );
    app.ui.set({ publishPanel: "pre" });
    await flush();
    expect(ui.querySelector(".npe-publish-panel__header-cancel .npe-c-button")?.textContent).toBe(
      "取消",
    );
    expect(ui.querySelector(".npe-publish-panel__header-publish .npe-c-button")?.textContent).toBe(
      "发布",
    );
    expect(ui.querySelector(".npe-publish-panel__prepublish strong")?.textContent).toBe(
      "您准备好发布了吗？",
    );
    expect(ui.querySelector(".npe-site-card__name")?.textContent).toBe("测试站");
    expect(texts(ui, ".npe-publish-panel .npe-c-panel__toggle")).toEqual([
      "可见性：公开",
      "发布：立即",
      "推荐：添加标签",
    ]);
    app.post.edit({ publishedAt: new Date(Date.now() + 45 * 86_400_000).toISOString() });
    await flush();
    ui.querySelectorAll<HTMLButtonElement>(".npe-publish-panel .npe-c-panel__toggle")[1]!.click();
    await flush();
    const schedule = ui.querySelector(".npe-publish-panel__schedule")!;
    expect(schedule.querySelector("h2")?.textContent).toBe("发布");
    expect(schedule.querySelector("button")?.textContent).toBe("现在");
    schedule.querySelector("button")!.click();
    await flush();
    expect(app.post.current().publishedAt).toBeNull();
    expect(texts(ui, ".npe-publish-panel .npe-c-panel__toggle")[1]).toBe("发布：立即");
    expect(
      ui.querySelector(".npe-publish-panel__footer .npe-sb-checkbox__label")?.textContent,
    ).toBe("总是显示发布前检查。");
    expect(ui.querySelector(".npe-publish-panel__prepublish p")?.textContent).toBe(
      "请在发布前再次检查您的设置。",
    );
    expect(ui.querySelectorAll(".npe-publish-panel__header .npe-c-button.is-compact")).toHaveLength(
      2,
    );
    const recommendation = ui.querySelectorAll<HTMLButtonElement>(
      ".npe-publish-panel .npe-c-panel__toggle",
    )[2]!;
    recommendation.click();
    await flush();
    expect(ui.querySelector(".npe-publish-panel__recommendation")?.textContent).toBe(
      "标签可以帮助用户和搜索引擎导航您的站点并找到内容。请添加几个关键词来描述您的文章。",
    );
    const tag = ui.querySelector<HTMLInputElement>(".npe-publish-panel .npe-tokens__input")!;
    tag.value = "研究";
    tag.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    tag.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true }));
    await vi.waitFor(() => expect(app.post.current().terms.tag).toEqual([3]));
    await vi.waitFor(() =>
      expect(ui.querySelector(".npe-tokens__token")?.textContent).toContain("研究"),
    );
    expect(texts(ui, ".npe-publish-panel .npe-c-panel__toggle")).toEqual([
      "可见性：公开",
      "发布：立即",
    ]);
  });

  it("窄屏发布前后保留面板和焦点，内部已处理的 Escape 不关闭面板", async () => {
    const { app, ui } = await setup({ url: "/article/" }, data, null, true);
    const opener = ui.querySelector<HTMLButtonElement>(".npe-header__publish")!;
    const header = ui.querySelector(".npe-app__header")!;
    const rects = vi
      .spyOn(HTMLElement.prototype, "getClientRects")
      .mockReturnValue({ length: 1 } as DOMRectList);
    const press = (target: Element, key: string, shiftKey = false) => {
      target.dispatchEvent(new KeyboardEvent("keydown", { key, shiftKey, bubbles: true, cancelable: true }));
    };
    try {
      opener.focus();
      await act(() => opener.click());
      const panel = ui.querySelector(".npe-publish-panel")!;
      const cancel = panel.querySelector<HTMLButtonElement>(".npe-publish-panel__header-cancel button")!;
      const last = panel.querySelector<HTMLInputElement>(".npe-publish-panel__footer input")!;
      expect(header.hasAttribute("inert")).toBe(true);
      expect(document.activeElement).toBe(cancel);

      press(cancel, "Tab", true);
      expect(document.activeElement).toBe(last);
      press(last, "Tab");
      expect(document.activeElement).toBe(cancel);

      cancel.addEventListener("keydown", (event) => event.preventDefault(), { once: true });
      press(cancel, "Escape");
      expect(app.ui.get().publishPanel).toBe("pre");

      await act(() => app.ui.set({ publishPanel: "post" }));
      expect(ui.querySelector(".npe-publish-panel")).toBe(panel);
      const close = panel.querySelector<HTMLButtonElement>(".npe-publish-panel__header button")!;
      expect(document.activeElement).toBe(close);
      await act(() => press(close, "Escape"));
      expect(app.ui.get().publishPanel).toBeNull();
      expect(header.hasAttribute("inert")).toBe(false);
      expect(document.activeElement).toBe(opener);
    } finally {
      rects.mockRestore();
    }
  });

  it("「发布之后」面板：标题是链接，给出地址、复制与「添加新文章」", async () => {
    // REST 给的是路径、而且是编码过的：面板上要补成完整地址并解回中文
    const { app, ui } = await setup({
      status: "published",
      url: "/%E7%A0%94%E7%A9%B6%E7%94%A8%E6%96%87%E7%AB%A0/",
    });
    app.ui.set({ publishPanel: "post" });
    await flush();
    expect(ui.querySelector(".npe-publish-panel__header-title")?.textContent).toBe("已发布");
    expect(ui.querySelector(".npe-publish-panel__published")?.textContent).toContain("现已上线。");
    const address = ui.querySelector<HTMLInputElement>(".npe-publish-panel__address input")!;
    expect(address.value).toBe("http://np.test/研究用文章/");
    expect(texts(ui, ".npe-publish-panel__buttons .npe-c-button")).toEqual([
      "查看文章",
      "添加新文章",
    ]);

    const copy = ui.querySelector<HTMLButtonElement>(".npe-publish-panel__address button")!;
    const copyLabel = copy.textContent;
    const clipboard = Object.getOwnPropertyDescriptor(navigator, "clipboard");
    let finishFirstWrite!: () => void;
    const firstWrite = new Promise<void>((resolve) => {
      finishFirstWrite = resolve;
    });
    const writeText = vi
      .fn<(link: string) => Promise<void>>()
      .mockReturnValueOnce(firstWrite)
      .mockRejectedValueOnce(new Error("Clipboard permission denied"))
      .mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText } });
    const clickCopy = () => act(async () => {
      copy.click();
      await Promise.resolve();
    });
    try {
      await clickCopy();
      expect(copy.textContent).toBe(copyLabel);

      await clickCopy();
      expect(copy.textContent).toBe(copyLabel);
      expect(document.activeElement).toBe(address);
      expect(address.selectionStart).toBe(0);
      expect(address.selectionEnd).toBe(address.value.length);

      await act(() => finishFirstWrite());
      expect(copy.textContent).toBe(copyLabel);

      await clickCopy();
      expect(writeText).toHaveBeenLastCalledWith(address.value);
      expect(copy.textContent).not.toBe(copyLabel);

      Object.defineProperty(navigator, "clipboard", { configurable: true, value: undefined });
      copy.focus();
      await clickCopy();
      expect(copy.textContent).toBe(copyLabel);
      expect(document.activeElement).toBe(address);
    } finally {
      if (clipboard) Object.defineProperty(navigator, "clipboard", clipboard);
      else Reflect.deleteProperty(navigator, "clipboard");
    }
  });
});

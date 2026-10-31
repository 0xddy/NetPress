import { render } from "preact";
import { afterEach, describe, expect, it } from "vitest";
import { createCanvas } from "../../canvas/create";
import type { MountContext } from "../../context";
import { CORE_BLOCKS } from "../../schema/definitions";
import { createStore } from "../../ui/store";
import { createNotices } from "../components/Snackbars";
import type { EditorPageData } from "../data";
import { createPostStore, emptyPost, type PostRecord } from "../post";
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

async function setup(record: Partial<PostRecord> = {}) {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  mounts.push(host, ui);
  const canvas = createCanvas(host, {
    definitions: [...CORE_BLOCKS],
    tree: { v: 1, blocks: [{ id: "a", type: "core/paragraph", attrs: { text: "一段文字。" } }] },
  });
  const store = createStore(canvas, context);
  const post = createPostStore({
    context,
    data,
    initial: { ...emptyPost("posts"), id: 7, title: "研究用文章", ...record },
    getBody: () => ({ v: 1, blocks: [] }),
    replaceUrl: () => {},
  });
  const app: AppServices = {
    store,
    ui: createUiStore({ sidebarOpen: true, sidebarTab: "post" }),
    post,
    data,
    context,
    notices: createNotices(),
    announce: () => {},
    autosave: createAutosaveHub(),
  };
  render(
    <AppContext.Provider value={app}>
      <Sidebar />
      <Actions />
    </AppContext.Provider>,
    ui,
  );
  // 等 preact 把挂载时的 effect（各处的订阅）跑完
  await flush();
  return { app, ui };
}

const texts = (root: HTMLElement, selector: string) =>
  [...root.querySelectorAll(selector)].map((el) => el.textContent?.trim());

describe("设置栏的「文章」标签", () => {
  it("卡片、特色图片、摘要与各行按类型支持的来，状态弹出层能改状态与密码", async () => {
    const { app, ui } = await setup();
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
      "/研究用文章",
      "（未指定）",
      "默认模板",
      "开放",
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
  });

  it("勾上分类就记进 terms；「区块」标签是区块卡加属性面板", async () => {
    const { app, ui } = await setup();
    const box = ui.querySelectorAll<HTMLInputElement>(
      ".npe-terms__item .npe-sb-checkbox__input",
    )[1]!;
    box.click();
    await flush();
    expect(app.post.current().terms.category).toEqual([2]);

    app.ui.set({ sidebarTab: "block" });
    await flush();
    expect(ui.querySelector(".npe-block-card__title")?.textContent).toBe("段落");
    expect(ui.querySelector(".npe-block-card__where")?.textContent).toBe("第 1 个区块");
  });

  it("「发布前检查」的偏好决定顶栏按钮是开面板还是直接发", async () => {
    const { app } = await setup();
    expect(prePublishEnabled()).toBe(true);
    openPublish(app);
    expect(app.ui.get().publishPanel).toBe("pre");
    app.ui.set({ publishPanel: null });
    setPrePublishEnabled(false);
    expect(prePublishEnabled()).toBe(false);
    openPublish(app);
    await flush();
    // 关了偏好就不开面板，直接走发布（这里没有服务端，面板保持关着）
    expect(app.ui.get().publishPanel).toBeNull();
  });

  it("「发布前检查」面板：取消在左、发布在右，底下是「总是显示发布前检查。」", async () => {
    const { app, ui } = await setup();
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
      "建议：指派一个分类",
    ]);
    expect(
      ui.querySelector(".npe-publish-panel__footer .npe-sb-checkbox__label")?.textContent,
    ).toBe("总是显示发布前检查。");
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
    expect(ui.querySelector<HTMLInputElement>(".npe-publish-panel__address input")?.value).toBe(
      "http://np.test/研究用文章/",
    );
    expect(texts(ui, ".npe-publish-panel__buttons .npe-c-button")).toEqual([
      "查看文章",
      "添加新文章",
    ]);
  });
});

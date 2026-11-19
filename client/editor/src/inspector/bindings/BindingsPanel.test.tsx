import { createPreviewClient, type Block, type PreviewContext } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { redo, undo, undoDepth } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { bindingMatches, type BindingSource } from "../../bindings/service";
import { setBlockAttrs } from "../../canvas/blocks";
import { createCanvas, type Canvas } from "../../canvas/create";
import type { MountContext } from "../../context";
import { createModuleRegistry } from "../../plugins/modules";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { createStore } from "../../ui/store";
import { BlockPanel } from "../BlockPanel";

const paragraph = CORE_BLOCKS.find((definition) => definition.name === "core/paragraph")!;
const definition: BlockDefinition = {
  ...paragraph,
  attributes: {
    ...paragraph.attributes,
    text: { type: "richtext", bindable: true },
    subtitle: { type: "string", bindable: true },
    count: { type: "integer", bindable: true },
    readonly: { type: "string" },
    unavailable: { type: "object", bindable: true },
  },
};
const context: MountContext = {
  apiBase: "/api/v1",
  csrf: { header: "X-CSRF", token: "token" },
  user: { id: 1, name: "作者", capabilities: [] },
  locale: "zh-CN",
  page: { url: "/admin/content/post/1", title: "编辑", pluginId: "netpress" },
};
const args = { selector: { path: ["draft", "excerpt"], locale: "zh-CN" }, fallback: false };
const sources: readonly BindingSource[] = [
  {
    name: "core/field",
    label: "文章元数据",
    fields: [
      {
        name: "excerpt",
        label: "文章摘要",
        type: "richtext",
        args,
        value: "<strong>摘要 &amp; 预览</strong><img src=x onerror=alert(1)>",
      },
      { name: "visits", label: "阅读量", type: "number", args: { path: "visits" }, value: 0 },
      { name: "media", label: "媒体编号", type: "integer", args, value: 42 },
    ],
  },
  {
    name: "core/content",
    label: "文章数据",
    fields: [
      { name: "title", label: "文章标题", type: "string", args, value: "<b>纯文本标题</b>" },
      { name: "default", label: "默认内容", type: "string", value: "默认文章" },
    ],
  },
  { name: "empty", label: "空来源", fields: [] },
  {
    name: "boolean",
    label: "布尔来源",
    fields: [{ name: "flag", label: "标记", type: "boolean", value: false }],
  },
];

let canvas: Canvas | undefined;
let ui: HTMLElement | undefined;
afterEach(() => {
  if (ui) render(null, ui);
  canvas?.destroy();
  document.body.replaceChildren();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

function click(element: HTMLElement) {
  act(() => {
    element.dispatchEvent(new MouseEvent("mousedown", { bubbles: true }));
    element.click();
  });
}

function button(label: string): HTMLButtonElement {
  const found = [...document.querySelectorAll<HTMLButtonElement>("button")].find(
    (element) =>
      element.getAttribute("aria-label") === label || element.textContent?.trim() === label,
  );
  if (!found) throw new Error(`没有找到「${label}」按钮`);
  return found;
}

function row(attribute: string): HTMLButtonElement | undefined {
  return [...document.querySelectorAll<HTMLButtonElement>(".npe-bindings__row")].find(
    (element) => element.firstElementChild?.textContent === attribute,
  );
}

function field(label: string): HTMLButtonElement {
  const found = [
    ...document.querySelectorAll<HTMLButtonElement>(
      '.npe-bindings__submenu [role="menuitemcheckbox"]',
    ),
  ].find((element) => element.querySelector(".npe-c-menu__text > span")?.textContent === label);
  if (!found) throw new Error(`没有找到「${label}」字段`);
  return found;
}

function press(key: string) {
  act(() => {
    document.activeElement!.dispatchEvent(
      new KeyboardEvent("keydown", { key, bubbles: true, cancelable: true }),
    );
  });
}

it("一个站点的属性绑定连接、解除、重置和撤销保留原值，目标及上下文切换取消旧请求", async () => {
  const requests: {
    signal: AbortSignal;
    block: Block;
    context?: PreviewContext;
    resolve: (items: readonly BindingSource[]) => void;
    reject: (error: Error) => void;
  }[] = [];
  const fetcher = vi.fn(
    (_input: string, init: RequestInit) =>
      new Promise<Response>((resolve, reject) => {
        const body = JSON.parse(String(init.body)) as { block: Block; context?: PreviewContext };
        requests.push({
          ...body,
          signal: init.signal!,
          resolve: (items) => resolve(new Response(JSON.stringify({ items }))),
          reject,
        });
      }),
  );
  vi.stubGlobal("fetch", fetcher);
  const preview = createPreviewClient({
    apiBase: context.apiBase,
    csrf: context.csrf,
    fetcher: async () => new Response(JSON.stringify({ html: "<p>动态预览</p>", cacheTags: [] })),
  });
  const host = document.createElement("div");
  ui = document.createElement("div");
  document.body.append(host, ui);
  const unknown = { source: "future/source", args: { arbitrary: [1, { keep: true }] } };
  const opaque = {
    content: unknown,
    unsupported: { source: "vendor/other", args: { nested: { key: "keep" } } },
  };
  const original = {
    text: "<strong>原始文字</strong>",
    subtitle: "原始副标题",
    count: 7,
    readonly: "普通属性",
  };
  canvas = createCanvas(host, {
    definitions: [...CORE_BLOCKS.filter((item) => item.name !== definition.name), definition],
    tree: {
      v: 1,
      blocks: [
        { id: "first", type: definition.name, attrs: original },
        {
          id: "second",
          type: definition.name,
          attrs: { text: "第二块原值" },
          bindings: { legacy: unknown },
        },
        { id: "plain", type: "core/separator" },
        { id: "heading", type: "core/heading", attrs: { text: "标题原文" } },
        { id: "image", type: "core/image", attrs: { src: "/original.png", alt: "图片原文" } },
        {
          id: "buttons",
          type: "core/buttons",
          children: [
            { id: "button", type: "core/button", attrs: { text: "按钮原文", url: "/original" } },
          ],
        },
        {
          id: "imported",
          type: definition.name,
          attrs: { text: "导入原文", wpBindingDeclarations: opaque },
        },
      ],
    },
    plugins: {
      preview,
      modules: createModuleRegistry(),
      host: {
        apiBase: context.apiBase,
        csrf: context.csrf,
        locale: context.locale,
        user: context.user,
        contentId: 1,
        contentType: "post",
      },
    },
  });
  const editor = canvas;
  const { view } = editor;
  let store = createStore(editor, context);
  view.setProps({
    dispatchTransaction(transaction) {
      view.updateState(view.state.apply(transaction));
      store.notify(transaction);
    },
  });
  const mount = () =>
    act(() => render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, ui!));
  const select = (index: number) =>
    act(() => {
      let pos = 0;
      for (let i = 0; i < index; i++) pos += view.state.doc.child(i).nodeSize;
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
    });
  const resolve = async (index: number, items = sources) => {
    await act(async () => {
      requests[index]!.resolve(items);
      await new Promise((done) => setTimeout(done, 0));
    });
  };
  const first = () => editor.getTree().blocks[0]!;
  const second = () => editor.getTree().blocks[1]!;
  const undoOnce = () =>
    act(() => {
      expect(undo(view.state, view.dispatch)).toBe(true);
    });
  const redoOnce = () =>
    act(() => {
      expect(redo(view.state, view.dispatch)).toBe(true);
    });
  const showAttribute = (attribute: string) => {
    if (row(attribute)) return;
    click(button("属性 选项"));
    click(button(`显示 ${attribute}`));
    press("Escape");
  };
  const openField = (attribute = "content", source = "文章元数据") => {
    showAttribute(attribute);
    click(row(attribute)!);
    click(button(source));
  };
  const closeMenus = () => {
    press("Escape");
    expect(document.querySelector(".npe-bindings__popover")).toBeNull();
  };

  select(0);
  mount();
  expect(ui.querySelector(".npe-bindings")).toBeNull();
  expect(requests).toHaveLength(1);
  expect(requests[0]!.block.id).toBe("first");
  expect(fetcher).toHaveBeenCalledWith(
    "/api/v1/blocks/bindings",
    expect.objectContaining({ method: "POST", credentials: "same-origin" }),
  );
  await resolve(0, []);
  expect(ui.querySelector(".npe-bindings")).toBeNull();

  act(() =>
    preview.setContext!({ contentId: 1, draft: { title: "草稿标题", excerpt: null, fields: {} } }),
  );
  expect(requests[0]!.signal.aborted).toBe(true);
  expect(requests[1]!.context?.draft?.title).toBe("草稿标题");
  await resolve(1);
  expect(ui.querySelector(".npe-bindings__heading h2")?.textContent).toBe("属性");
  expect(ui.querySelector(".npe-bindings__empty")?.textContent).toBe("当前全部选项已隐藏");
  expect(ui.querySelectorAll(".npe-bindings__row")).toHaveLength(0);
  expect(ui.querySelector(".npe-bindings__help")).toBeNull();
  click(button("属性 选项"));
  expect(button("显示 content").getAttribute("aria-checked")).toBe("false");
  press("Escape");
  for (const attribute of ["content", "subtitle", "unavailable"]) showAttribute(attribute);
  expect(row("content")?.textContent).toBe("content未连接");
  expect(row("readonly")).toBeUndefined();
  expect(row("unavailable")?.textContent).toBe("unavailable无可用来源");
  expect(row("unavailable")?.disabled).toBe(true);
  expect(row("subtitle")?.firstElementChild?.textContent).toBe("subtitle");

  // 与真实 WP 源码一致：窄屏向下，两级间距 8；桌面主菜单向左 36、字段向左 8。
  const rect = vi.spyOn(HTMLElement.prototype, "getBoundingClientRect");
  for (const mobile of [false, true]) {
    vi.stubGlobal("innerWidth", mobile ? 360 : 1024);
    vi.stubGlobal("innerHeight", 768);
    rect.mockImplementation(function (this: HTMLElement) {
      if (this.classList.contains("npe-bindings__row"))
        return new DOMRect(mobile ? 20 : 600, 100, mobile ? 250 : 150, 54);
      if (this.classList.contains("npe-bindings__source"))
        return new DOMRect(mobile ? 24 : 420, mobile ? 166 : 120, 140, 32);
      return new DOMRect(0, 0, 160, 100);
    });
    act(() => {
      window.dispatchEvent(new Event("resize"));
    });
    openField();
    const menu = document.querySelector<HTMLElement>(".npe-bindings__popover")!;
    const submenu = document.querySelector<HTMLElement>(".npe-bindings__submenu")!;
    expect(menu.style.left).toBe(mobile ? "20px" : "404px");
    expect(menu.style.top).toBe(mobile ? "162px" : "100px");
    expect(submenu.style.left).toBe(mobile ? "24px" : "252px");
    expect(submenu.style.top).toBe(mobile ? "206px" : "120px");
    closeMenus();
  }
  rect.mockRestore();
  vi.unstubAllGlobals();
  // 恢复 fetch 桩；视口桩不影响后续来源请求。
  vi.stubGlobal("fetch", fetcher);
  act(() => {
    window.dispatchEvent(new Event("resize"));
  });

  click(row("content")!);
  expect(document.activeElement?.textContent).toBe("文章元数据");
  expect(document.querySelector('[role="menu"]')?.textContent).not.toMatch(/空来源|布尔来源/);
  press("End");
  expect(document.activeElement?.textContent).toBe("文章数据");
  press("Home");
  press("ArrowRight");
  expect(field("文章摘要").textContent).toBe("文章摘要摘要 & 预览");
  expect(document.querySelector(".npe-bindings__submenu img")).toBeNull();
  expect(document.querySelector(".npe-bindings__submenu")?.textContent).not.toContain("阅读量");
  click(field("文章摘要"));
  expect(first().bindings?.text).toEqual({ source: "core/field", args });
  expect(first().attrs).toMatchObject(original);
  expect(field("文章摘要").getAttribute("aria-checked")).toBe("true");
  expect(undoDepth(view.state)).toBe(1);
  expect(row("content")?.textContent).toBe("content文章摘要");

  click(field("文章摘要"));
  expect(first().bindings).toBeUndefined();
  expect(first().attrs).toMatchObject(original);
  expect(field("文章摘要").getAttribute("aria-checked")).toBe("false");
  undoOnce();
  expect(field("文章摘要").getAttribute("aria-checked")).toBe("true");
  undoOnce();
  expect(first().bindings).toBeUndefined();
  redoOnce();

  // 绑定命令后的普通编辑必须单独撤销，不能和绑定合并。
  act(() => {
    setBlockAttrs({ subtitle: "手工副标题" })(view.state, view.dispatch);
  });
  undoOnce();
  expect(first().bindings?.text?.source).toBe("core/field");
  expect(first().attrs?.subtitle).toBe(original.subtitle);
  press("ArrowLeft");
  expect(document.activeElement?.textContent).toBe("文章元数据");
  click(button("文章数据"));
  expect(field("文章标题").getAttribute("aria-checked")).toBe("false");
  expect(field("文章标题").textContent).toContain("<b>纯文本标题</b>");
  click(field("文章标题"));
  expect(first().bindings?.text?.source).toBe("core/content");
  closeMenus();
  expect(document.activeElement).toBe(row("content"));
  expect(row("content")?.getAttribute("aria-expanded")).toBe("false");

  openField("subtitle", "文章数据");
  click(field("默认内容"));
  expect(first().bindings?.subtitle).toEqual({ source: "core/content" });
  expect([...ui.querySelectorAll("input")].some((input) => input.value === original.subtitle)).toBe(
    false,
  );
  closeMenus();
  click(button("属性 选项"));
  expect(button("隐藏并重置 content").getAttribute("role")).toBe("menuitemcheckbox");
  click(button("重置全部"));
  expect(ui.querySelectorAll(".npe-bindings__row")).toHaveLength(0);
  expect(ui.querySelector(".npe-bindings__empty")?.textContent).toBe("当前全部选项已隐藏");
  expect(first().bindings).toBeUndefined();
  expect([...ui.querySelectorAll("input")].some((input) => input.value === original.subtitle)).toBe(
    true,
  );
  undoOnce();
  expect(Object.keys(first().bindings!)).toEqual(["text", "subtitle"]);
  expect(first().attrs).toMatchObject(original);

  click(button("属性 选项"));
  click(button("隐藏并重置 content"));
  expect(row("content")).toBeUndefined();
  expect(first().bindings?.text).toBeUndefined();
  undoOnce();
  expect(row("content")?.textContent).toBe("content文章标题");
  redoOnce();
  click(button("显示 content"));
  expect(row("content")?.textContent).toBe("content未连接");
  const historyBeforeHide = undoDepth(view.state);
  click(button("隐藏并重置 content"));
  expect(row("content")).toBeUndefined();
  expect(undoDepth(view.state)).toBe(historyBeforeHide);
  click(button("显示 content"));
  press("Escape");

  openField();
  press("Tab");
  expect(document.querySelector(".npe-bindings__popover")).toBeNull();
  expect(document.activeElement).toBe(row("content"));
  openField();
  click(ui.querySelector(".npe-bindings__heading h2")!);
  expect(document.querySelector(".npe-bindings__popover")).toBeNull();

  // 尚未结束的请求切块立即取消，即使底层仍返回，也不能污染新块。
  act(() => preview.setContext!({ contentId: 2 }));
  const oldTargetRequest = requests.length - 1;
  select(1);
  const secondRequest = requests.length - 1;
  expect(requests[oldTargetRequest]!.signal.aborted).toBe(true);
  expect(requests[secondRequest]!.block.id).toBe("second");
  await resolve(oldTargetRequest);
  expect(row("legacy")?.textContent).toBe("legacy来源未注册");
  expect(second().bindings?.legacy).toEqual(unknown);
  await resolve(secondRequest);
  expect(row("legacy")?.disabled).toBe(true);
  click(button("属性 选项"));
  click(button("隐藏并重置 legacy"));
  expect(second().bindings).toBeUndefined();
  undoOnce();
  expect(second().bindings?.legacy).toEqual(unknown);
  expect(row("legacy")?.textContent).toBe("legacy来源未注册");
  press("Escape");

  // 来源刷新使用最新目标，通用参数的对象键顺序不改变选中态。
  select(0);
  await resolve(requests.length - 1);
  expect(row("unavailable")).toBeUndefined();
  showAttribute("unavailable");
  openField();
  click(field("文章摘要"));
  closeMenus();
  act(() => preview.setContext!({ contentId: 3 }));
  const oldContextRequest = requests.length - 1;
  act(() => preview.setContext!({ contentId: 4 }));
  expect(requests[oldContextRequest]!.signal.aborted).toBe(true);
  await resolve(oldContextRequest, []);
  await resolve(requests.length - 1, [
    {
      ...sources[0]!,
      fields: [
        {
          ...sources[0]!.fields[0]!,
          args: { fallback: false, selector: { locale: "zh-CN", path: ["draft", "excerpt"] } },
          value: "<em>最新草稿</em>",
        },
      ],
    },
  ]);
  openField();
  expect(field("文章摘要").getAttribute("aria-checked")).toBe("true");
  expect(field("文章摘要").textContent).toContain("最新草稿");
  expect(row("unavailable")?.textContent).toBe("unavailable无可用来源");

  act(() => preview.setContext!({ contentId: 5 }));
  expect(document.querySelector(".npe-bindings__submenu")).not.toBeNull();
  const beforeHostChange = requests.length - 1;
  store = createStore(editor, { ...context, apiBase: "/other/api" });
  mount();
  expect(requests[beforeHostChange]!.signal.aborted).toBe(true);
  expect(fetcher.mock.lastCall?.[0]).toBe("/other/api/blocks/bindings");
  await act(async () => {
    requests.at(-1)!.reject(new Error("字段发现失败"));
    await new Promise((done) => setTimeout(done, 0));
  });
  expect(first().bindings?.text).toEqual({ source: "core/field", args });
  expect(row("content")?.textContent).toBe("content来源未注册");

  select(2);
  const requestCount = requests.length;
  expect(ui.querySelector(".npe-bindings")).toBeNull();
  act(() => preview.setContext!({ contentId: 6 }));
  expect(requests).toHaveLength(requestCount);

  // 同一站点核对真实 WP 的属性行/菜单名，但落盘仍用 NP 的 text/src 键。
  for (const [index, label, key] of [
    [3, "content", "text"],
    [4, "url", "src"],
    [4, "title", "title"],
    [4, "id", "media"],
    [5, "text", "text"],
    [5, "linkTarget", "target"],
    [5, "rel", "rel"],
  ] as const) {
    select(index);
    if (index === 5)
      act(() => {
        view.dispatch(
          view.state.tr.setSelection(
            NodeSelection.create(view.state.doc, view.state.selection.from + 1),
          ),
        );
      });
    // 图片的属性面板位于设置页；同图后续操作保留页签，换块则按真实界面重新进入。
    const imageSettings = ui.querySelector<HTMLButtonElement>('[id$="-image-tab-settings"]');
    if (index === 4) {
      expect(imageSettings).not.toBeNull();
      expect(ui.querySelectorAll('.npe-cover-tabs [role="tab"]')).toHaveLength(3);
      if (imageSettings!.getAttribute("aria-selected") !== "true") {
        expect(ui.querySelector('[id$="-image-tab-content"]')!.getAttribute("aria-selected")).toBe(
          "true",
        );
        expect(ui.querySelector(".npe-bindings")).toBeNull();
        click(imageSettings!);
      }
      expect(imageSettings!.getAttribute("aria-selected")).toBe("true");
    } else {
      expect(imageSettings).toBeNull();
    }
    await resolve(requests.length - 1);
    if (key === "media") {
      const schema = CORE_BLOCKS.find((item) => item.name === "core/image")!.attributes.media!;
      expect(bindingMatches(schema, { name: "asset", label: "媒体", type: "media" })).toBe(true);
      expect(bindingMatches(schema, { name: "text", label: "文本", type: "string" })).toBe(false);
    }
    const selected = () =>
      index === 5 ? editor.getTree().blocks[index]!.children![0]! : editor.getTree().blocks[index]!;
    const originalAttrs = selected().attrs;
    showAttribute(label);
    expect(row(label)).toBeDefined();
    if (label !== key) expect(row(key)).toBeUndefined();
    openField(label);
    expect(document.querySelector(".npe-bindings__sources")?.getAttribute("aria-label")).toBe(
      label,
    );
    click(field(key === "media" ? "媒体编号" : "文章摘要"));
    expect(selected().bindings?.[key]).toEqual({ source: "core/field", args });
    click(field(key === "media" ? "媒体编号" : "文章摘要"));
    expect(selected().bindings).toBeUndefined();
    expect(selected().attrs).toEqual(originalAttrs);
    closeMenus();
    expect(document.activeElement).toBe(row(label));
    click(button("属性 选项"));
    expect(button(`隐藏并重置 ${label}`).textContent).toBe(label);
    press("Escape");
  }

  // 导入的未知 WP 声明被显式替换后不复活；旁边声明与撤销前的完整数据都要保留。
  select(6);
  await resolve(requests.length - 1);
  const imported = () => editor.getTree().blocks[6]!;
  expect(imported().attrs?.wpBindingDeclarations).toEqual(opaque);
  expect(row("content")?.textContent).toBe("content来源未注册");
  expect(row("unsupported")).toBeUndefined();
  expect(imported().bindings).toBeUndefined();
  click(button("属性 选项"));
  expect(button("隐藏并重置 content").getAttribute("aria-checked")).toBe("true");
  click(button("隐藏并重置 content"));
  expect(row("content")).toBeUndefined();
  expect(imported().attrs?.wpBindingDeclarations).toEqual({ unsupported: opaque.unsupported });
  undoOnce();
  expect(row("content")?.textContent).toBe("content来源未注册");
  press("Escape");
  openField();
  click(field("文章摘要"));
  expect(imported().bindings?.text).toEqual({ source: "core/field", args });
  expect(imported().attrs?.wpBindingDeclarations).toEqual({ unsupported: opaque.unsupported });
  click(field("文章摘要"));
  expect(imported().bindings).toBeUndefined();
  expect(field("文章摘要").getAttribute("aria-checked")).toBe("false");
  expect(row("content")?.textContent).toBe("content未连接");
  expect(imported().attrs?.wpBindingDeclarations).toEqual({ unsupported: opaque.unsupported });
  undoOnce();
  expect(imported().bindings?.text).toEqual({ source: "core/field", args });
  undoOnce();
  expect(imported().bindings).toBeUndefined();
  expect(imported().attrs?.wpBindingDeclarations).toEqual(opaque);
  expect(imported().attrs?.text).toBe("导入原文");
  closeMenus();
  click(button("属性 选项"));
  click(button("重置全部"));
  expect(imported().attrs?.wpBindingDeclarations).toBeUndefined();
  expect(row("content")).toBeUndefined();
  undoOnce();
  expect(row("content")?.textContent).toBe("content来源未注册");
  select(0);
  const unmountRequest = requests.at(-1)!;
  act(() => render(null, ui!));
  expect(unmountRequest.signal.aborted).toBe(true);
  act(() => preview.setContext!({ contentId: 7 }));
  expect(requests.at(-1)).toBe(unmountRequest);
  await resolve(requests.length - 1);
  expect(document.querySelector(".npe-bindings")).toBeNull();
});

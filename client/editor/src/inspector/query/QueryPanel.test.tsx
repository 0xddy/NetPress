import { render } from "preact";
import { act } from "preact/test-utils";
import { NodeSelection } from "prosemirror-state";
import { closeHistory, redo, undo } from "prosemirror-history";
import { afterEach, expect, it, vi } from "vitest";
import { __, setTranslations } from "@netpress/editor-sdk";
import { setBlockAttrs } from "../../canvas/blocks";
import { createCanvas, type Canvas } from "../../canvas/create";
import type { MountContext } from "../../context";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { createStore } from "../../ui/store";
import { BlockPanel } from "../BlockPanel";

// 循环查询的定义来自宿主，离线镜像尚未包含它，测试沿用服务端扁平契约。
const query: BlockDefinition = {
  name: "core/query",
  title: "循环查询",
  category: "theme",
  icon: "list",
  attributes: {
    inherit: { type: "boolean", default: false },
    enhancedPagination: { type: "boolean", default: false },
    postType: { type: "string", default: "post" },
    orderBy: { type: "enum", values: ["date", "title", "modified", "menu_order"], default: "date" },
    order: { type: "enum", values: ["desc", "asc"], default: "desc" },
    sticky: { type: "enum", values: ["", "ignore", "exclude", "only"], default: "" },
    perPage: { type: "integer", min: 1, max: 100, default: 10 },
    offset: { type: "integer", min: 0, default: 0 },
    pages: { type: "integer", min: 0, default: 0 },
    search: { type: "string" },
    author: { type: "integer", min: 1 },
    authors: { type: "array", items: "integer", default: [] },
    excludeCurrent: { type: "boolean" },
    parents: { type: "array", items: "integer", default: [] },
    formats: { type: "array", items: "string", default: [] },
    taxonomy: { type: "string" },
    terms: { type: "string" },
    termFilters: { type: "array", items: "object", default: [] },
    tagName: { type: "enum", values: ["div", "section", "main", "aside"], default: "div" },
  },
  content: { kind: "blocks" },
  supports: { anchor: true, backgroundColor: true },
};

const context: MountContext = {
  apiBase: "/api/v1/",
  csrf: { header: "X-Csrf", token: "t" },
  user: { id: 1, name: "作者", capabilities: [] },
  locale: "zh-CN",
  page: { url: "/admin/content/post/1", title: "编辑", pluginId: "netpress" },
};

let canvas: Canvas | undefined;
const mounts: HTMLElement[] = [];

afterEach(() => {
  for (const mount of mounts) {
    render(null, mount);
    mount.remove();
  }
  mounts.length = 0;
  canvas?.destroy();
  canvas = undefined;
  setTranslations(undefined);
  vi.unstubAllGlobals();
});

function click(element: HTMLElement) {
  act(() => element.click());
}

function byLabel<T extends HTMLElement>(root: HTMLElement, label: string): T {
  const direct = [...root.querySelectorAll<HTMLElement>("[aria-label]")].find(
    (element) => element.getAttribute("aria-label") === label,
  );
  if (direct) return direct as T;
  const fieldLabel = [...root.querySelectorAll<HTMLLabelElement>("label")].find(
    (element) => element.textContent === label,
  );
  const field = fieldLabel && document.getElementById(fieldLabel.htmlFor);
  if (!field) throw new Error(`没有找到「${label}」控件`);
  return field as T;
}

function button(root: HTMLElement, label: string): HTMLButtonElement {
  const result = [...root.querySelectorAll<HTMLButtonElement>("button")].find(
    (element) => element.textContent?.trim() === label,
  );
  if (!result) throw new Error(`没有找到「${label}」按钮`);
  return result;
}

function edit(element: HTMLInputElement | HTMLSelectElement, value: string) {
  act(() => {
    element.value = value;
    element.dispatchEvent(
      new Event(element instanceof HTMLSelectElement ? "change" : "input", { bubbles: true }),
    );
  });
}

it("一个站点的循环查询从默认切换自定义，编辑与重置扁平属性并保留旧值入口", async () => {
  const fetcher = vi.fn(async (input: string | Request) => ({
    ok: true,
    json: async () =>
      String(input).includes("/users")
        ? (/\/users\/7$/u.test(String(input)) ? { id: 7, displayName: "作者七" }
          : /\/users\/8$/u.test(String(input)) ? { id: 8, displayName: "作者八" }
          : { items: [{ id: 7, name: "作者七" }, { id: 8, name: "作者八" }] })
        : String(input).includes("/content/page")
        ? (String(input).endsWith("/31") ? { id: 31, title: "页面父级" } : { items: [{ id: 31, title: "页面父级" }] })
        : String(input).includes("/terms/")
        ? {
            items: [
              { id: 21, name: "小说", slug: "fiction", parentId: null },
              { id: 22, name: "诗歌", slug: "poetry", parentId: null },
            ],
          }
        : {
            types: [
              { name: "post", label: "文章", isPublic: true, taxonomies: [] },
              { name: "page", label: "页面", isPublic: true, taxonomies: [] },
              {
                name: "book",
                label: "图书",
                isPublic: true,
                taxonomies: [{ name: "genre", label: "体裁" }],
              },
              { name: "private", label: "内部资料", isPublic: false, taxonomies: [] },
            ],
          },
  }));
  vi.stubGlobal("fetch", fetcher);
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  mounts.push(host, ui);
  const editor = createCanvas(host, {
    definitions: [...CORE_BLOCKS, query],
    tree: {
      v: 1,
      blocks: [
        {
          id: "query",
          type: "core/query",
          attrs: {
            inherit: true,
            orderBy: "menu_order",
            order: "asc",
            customQuery: { enabled: true },
          },
        },
      ],
    },
  });
  canvas = editor;
  const store = createStore(editor, context);
  editor.view.setProps({
    dispatchTransaction(transaction) {
      editor.view.updateState(editor.view.state.apply(transaction));
      store.notify(transaction);
    },
  });
  editor.view.dispatch(
    editor.view.state.tr.setSelection(NodeSelection.create(editor.view.state.doc, 0)),
  );
  const attrs = () => editor.view.state.doc.firstChild!.attrs;
  const patch = (value: Readonly<Record<string, unknown>>) =>
    act(() => {
      setBlockAttrs(value)(editor.view.state, editor.view.dispatch);
    });
  const mount = (hosted = true, sidebar = true) =>
    act(() => {
      render(
        <BlockPanel
          store={hosted ? store : { ...store, get state() { return store.state; }, context: null }}
          variant={sidebar ? "sidebar" : "inspector"}
          announce={() => {}}
        />,
        ui,
      );
    });
  mount();
  await act(async () => {
    await Promise.resolve();
  });
  expect(fetcher).toHaveBeenCalledWith(
    "/api/v1/types/",
    expect.objectContaining({ credentials: "same-origin" }),
  );
  expect(attrs()).toMatchObject({ inherit: true, orderBy: "menu_order", order: "asc" });
  expect(ui.textContent).toContain("根据当前模板显示文章或自定义文章类型的列表。");
  expect(ui.querySelector(".npe-query__range")).toBeNull();

  click(button(ui, "自定义"));
  expect(attrs().inherit).toBe(false);
  expect(ui.textContent).toContain("根据特定标准显示文章或自定义文章类型的列表。");
  const sort = byLabel<HTMLSelectElement>(ui, "排序依据");
  expect(sort.value).toBe("menu_order/asc");
  expect(sort.selectedOptions[0]!.textContent).toContain("已保存的排序");
  expect(ui.textContent).toContain("当前全部选项已隐藏");
  expect(ui.textContent).not.toContain("内部资料");
  click(button(ui, "页面"));
  expect(attrs().postType).toBe("page");
  expect(sort.selectedOptions[0]!.textContent).toBe("按顺序值升序排列");
  click(byLabel(ui, "筛选条件 选项"));
  click(button(document.body, "父级"));
  const parent = byLabel<HTMLInputElement>(ui, "父级");
  act(() => parent.focus());
  edit(parent, "页面父级");
  await vi.waitFor(() => expect(ui.querySelector('[role="option"]')?.textContent).toBe("页面父级"));
  click(ui.querySelector<HTMLElement>('[role="option"]')!);
  expect(attrs().parents).toEqual([31]);
  click(button(ui, "图书"));
  expect(attrs()).toMatchObject({ postType: "book", orderBy: "menu_order", order: "asc" });
  expect(attrs().parents).toEqual([]);
  for (const value of ["date/desc", "date/asc", "title/asc", "title/desc"]) {
    edit(sort, value);
    const [orderBy, order] = value.split("/");
    expect(attrs()).toMatchObject({ orderBy, order });
  }
  click(button(ui, "文章"));
  const sticky = byLabel<HTMLSelectElement>(ui, "置顶文章");
  for (const value of ["ignore", "exclude", "only", ""]) {
    edit(sticky, value);
    expect(attrs().sticky).toBe(value);
  }
  edit(sticky, "ignore");
  click(byLabel(ui, "设置 选项"));
  click(byLabel(document.body, "重置 置顶文章"));
  expect(attrs()).toMatchObject({ inherit: false, postType: "post", orderBy: "title", order: "desc", sticky: "" });
  expect(ui.textContent).toContain("置顶文章始终优先显示，无论其发布日期如何。");
  edit(sticky, "only");
  click(button(ui, "图书"));
  expect(attrs().sticky).toBe("");
  expect(sticky.isConnected).toBe(false);

  const perPage = ui.querySelector<HTMLInputElement>("#npe-query-perPage")!;
  expect(perPage.value).toBe("10");
  expect(perPage.min).toBe("1");
  expect(perPage.max).toBe("100");
  expect(ui.querySelector("#npe-query-offset")).toBeNull();
  expect(ui.querySelector("#npe-query-pages")).toBeNull();
  click(byLabel(ui, "显示 选项"));
  expect(document.querySelector('[role="group"][aria-label="显示"]')).not.toBeNull();
  for (const [label, checked] of [
    ["隐藏并重置 每页项目", "true"],
    ["显示 偏移", "false"],
    ["显示 要显示的最大页面数", "false"],
  ]) {
    const item = byLabel(document.body, label!);
    expect(item.getAttribute("role")).toBe("menuitemcheckbox");
    expect(item.getAttribute("aria-checked")).toBe(checked);
  }
  expect(button(document.body, "重置全部").disabled).toBe(false);
  act(() => {
    byLabel(document.body, "隐藏并重置 每页项目").dispatchEvent(
      new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
    );
  });
  edit(perPage, "25");
  expect(attrs().perPage).toBe(25);
  edit(ui.querySelector<HTMLInputElement>('input[type="range"]')!, "33");
  expect(attrs().perPage).toBe(33);
  for (const value of ["", "0", "101", "1.5"]) {
    edit(perPage, value);
    expect(attrs().perPage).toBe(33);
  }
  edit(perPage, "100");
  expect(attrs().perPage).toBe(100);

  const displayMenu = (name: string) => {
    const toggle = byLabel(ui, "显示 选项");
    if (toggle.getAttribute("aria-expanded") !== "true") click(toggle);
    const item = button(document.body, name);
    click(item);
    if (name !== "重置全部") {
      expect(toggle.getAttribute("aria-expanded")).toBe("true");
      act(() => {
        item.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
      });
    }
  };
  const beforeShow = editor.view.state.doc;
  displayMenu("偏移");
  displayMenu("要显示的最大页面数");
  expect(editor.view.state.doc).toBe(beforeShow);
  expect(ui.querySelectorAll('input[type="range"]')).toHaveLength(1);
  expect(ui.textContent).toContain(
    "限制要显示的页面数目，即使有更多查询结果。要显示所有页面，请使用 0（零）。",
  );
  for (const [name, label, value] of [
    ["offset", "偏移", "80"],
    ["pages", "要显示的最大页面数", "2"],
  ]) {
    const input = byLabel<HTMLInputElement>(ui, label!);
    expect(input.type).toBe("number");
    expect(input.min).toBe("0");
    const limit = name === "offset" ? 100 : 2147483647;
    expect(input.getAttribute("max")).toBe(name === "offset" ? "100" : null);
    expect(input.closest(".npe-query__range")).toBeNull();
    edit(input, String(limit));
    expect(attrs()[name!]).toBe(limit);
    for (const invalid of ["", "-1", "1.5", String(limit + 1)]) {
      const beforeEdit = editor.view.state.doc;
      edit(input, invalid);
      expect(editor.view.state.doc).toBe(beforeEdit);
    }
    edit(input, "");
    expect(input.value).toBe("");
    act(() => {
      input.focus();
      input.blur();
    });
    expect(input.value).toBe(String(limit));
    edit(input, "0");
    expect(attrs()[name!]).toBe(0);
    expect(input.isConnected).toBe(true);
    edit(input, value!);
  }
  expect(editor.getTree().blocks[0]!.attrs).toMatchObject({
    perPage: 100,
    offset: 80,
    pages: 2,
    customQuery: { enabled: true },
  });
  click(button(ui, "默认"));
  expect(attrs()).toMatchObject({ inherit: true, perPage: 100, offset: 80, pages: 2 });
  expect(ui.querySelector("#npe-query-offset")).toBeNull();
  click(button(ui, "自定义"));
  expect(byLabel<HTMLInputElement>(ui, "偏移").value).toBe("80");
  expect(byLabel<HTMLInputElement>(ui, "要显示的最大页面数").value).toBe("2");

  // 重挂侧栏时直接从持久化值显示字段，渲染本身不创建文档事务。
  const savedDisplay = editor.view.state.doc;
  act(() => render(null, ui));
  mount();
  await act(async () => {
    await Promise.resolve();
  });
  expect(editor.view.state.doc).toBe(savedDisplay);
  click(byLabel(ui, "显示 选项"));
  for (const label of ["隐藏并重置 每页项目", "隐藏并重置 偏移", "隐藏并重置 要显示的最大页面数"])
    expect(byLabel(document.body, label).getAttribute("aria-checked")).toBe("true");
  act(() => {
    editor.view.dispatch(closeHistory(editor.view.state.tr));
  });
  click(byLabel(document.body, "隐藏并重置 偏移"));
  expect(attrs().offset).toBe(0);
  expect(ui.querySelector("#npe-query-offset")).toBeNull();
  act(() => {
    undo(editor.view.state, editor.view.dispatch);
  });
  expect(attrs().offset).toBe(80);
  expect(byLabel<HTMLInputElement>(ui, "偏移").value).toBe("80");
  act(() => {
    redo(editor.view.state, editor.view.dispatch);
  });
  expect(ui.querySelector("#npe-query-offset")).toBeNull();
  displayMenu("要显示的最大页面数");
  displayMenu("每页项目");
  expect(attrs()).toMatchObject({ perPage: 100, offset: 0, pages: 0 });
  expect(ui.querySelector("#npe-query-perPage")).toBeNull();
  expect(ui.querySelector("#npe-query-pages")).toBeNull();
  displayMenu("每页项目");
  expect(ui.querySelector<HTMLInputElement>("#npe-query-perPage")!.value).toBe("100");
  expect(ui.querySelector("#npe-query-offset")).toBeNull();
  expect(ui.querySelector("#npe-query-pages")).toBeNull();
  patch({ perPage: 25, offset: 130, pages: 2 });
  expect(byLabel<HTMLInputElement>(ui, "偏移").value).toBe("130");
  expect(byLabel<HTMLInputElement>(ui, "要显示的最大页面数").value).toBe("2");
  displayMenu("重置全部");
  expect(attrs()).toMatchObject({ perPage: 25, offset: 0, pages: 0 });
  expect(ui.querySelector("#npe-query-perPage")).toBeNull();
  expect(ui.querySelector("#npe-query-offset")).toBeNull();
  expect(ui.querySelector("#npe-query-pages")).toBeNull();
  expect(editor.getTree().blocks[0]!.attrs!.customQuery).toEqual({ enabled: true });
  displayMenu("每页项目");
  edit(ui.querySelector<HTMLInputElement>("#npe-query-perPage")!, "100");

  const filterMenu = (name: string) => {
    click(byLabel(ui, "筛选条件 选项"));
    click(button(document.body, name));
  };
  filterMenu("关键字");
  edit(byLabel<HTMLInputElement>(ui, "关键字"), "查询测试");
  expect(attrs().search).toBe("查询测试");
  click(byLabel(ui, "筛选条件 选项"));
  const hideSearch = byLabel(document.body, "隐藏并重置 关键字");
  expect(hideSearch.getAttribute("aria-checked")).toBe("true");
  click(hideSearch);
  expect(attrs().search).toBe("");
  expect(ui.textContent).toContain("当前全部选项已隐藏");
  filterMenu("关键字");
  edit(byLabel<HTMLInputElement>(ui, "关键字"), "保留排序");
  filterMenu("排除");
  click(byLabel(ui, "排除当前"));
  expect(attrs().excludeCurrent).toBe(true);
  expect(ui.textContent).toContain("从查询中排除当前的 图书。");

  patch({ author: null, authors: [7, 8] });
  await vi.waitFor(() => expect(byLabel<HTMLInputElement>(ui, "作者").parentElement!.textContent).toContain("作者八"));
  const hostedAuthor = byLabel<HTMLInputElement>(ui, "作者");
  expect(hostedAuthor.parentElement!.textContent).toContain("作者七");
  click(hostedAuthor.parentElement!.querySelector<HTMLButtonElement>("button")!);
  expect(attrs()).toMatchObject({ author: 8, authors: [] });
  act(() => hostedAuthor.focus());
  await vi.waitFor(() => expect([...ui.querySelectorAll('[role="option"]')].some((item) => item.textContent === "作者七")).toBe(true));
  click([...ui.querySelectorAll<HTMLElement>('[role="option"]')].find((item) => item.textContent === "作者七")!);
  expect(attrs()).toMatchObject({ author: null, authors: [8, 7] });
  filterMenu("作者");
  expect(attrs()).toMatchObject({ author: null, authors: [] });

  patch({ author: 7, taxonomy: "genre", terms: "fiction", offset: 3, orderBy: "modified" });
  expect(ui.querySelector("#npe-query-author")!.parentElement!.textContent).toContain("#7");
  click(ui.querySelector("#npe-query-author")!.parentElement!.querySelector<HTMLButtonElement>("button")!);
  expect(attrs().author).toBeNull();
  expect(ui.querySelector("#npe-query-author")).not.toBeNull();
  expect(byLabel<HTMLSelectElement>(ui, "排序依据").value).toBe("modified/desc");
  await vi.waitFor(() => expect(ui.textContent).toContain("小说"));
  expect(attrs()).toMatchObject({ taxonomy: "genre", terms: "fiction", termFilters: [] });
  click(byLabel(ui, "移除项目"));
  expect(attrs()).toMatchObject({ taxonomy: "", terms: "", termFilters: [] });
  const genre = byLabel<HTMLInputElement>(ui, "体裁");
  act(() => genre.focus());
  edit(genre, "诗歌");
  await vi.waitFor(() => expect(ui.querySelector('[role="option"]')).not.toBeNull());
  const poetry = [...ui.querySelectorAll<HTMLElement>('[role="option"]')].find(
    (option) => option.textContent === "诗歌",
  )!;
  click(poetry);
  expect(attrs().termFilters).toEqual([
    { taxonomy: "genre", ids: [22], slugs: [], exclude: false },
  ]);
  act(() => {
    undo(editor.view.state, editor.view.dispatch);
  });
  expect(attrs()).toMatchObject({ taxonomy: "", terms: "", termFilters: [], search: "保留排序" });
  act(() => {
    redo(editor.view.state, editor.view.dispatch);
  });
  click(button(ui, "页面"));
  expect(ui.querySelector('[aria-label="体裁"]')).toBeNull();
  expect(ui.textContent).not.toContain("排除：体裁");
  expect(attrs().termFilters).toEqual([
    { taxonomy: "genre", ids: [22], slugs: [], exclude: false },
  ]);
  click(button(ui, "图书"));
  expect(byLabel<HTMLInputElement>(ui, "体裁")).toBeTruthy();
  const excludedGenre = byLabel<HTMLInputElement>(ui, "排除：体裁");
  act(() => excludedGenre.focus());
  edit(excludedGenre, "诗歌");
  await vi.waitFor(() => expect(ui.querySelector('[role="option"]')).not.toBeNull());
  expect(
    [...ui.querySelectorAll('[role="option"]')].map((option) => option.textContent),
  ).not.toContain("诗歌");
  act(() => {
    excludedGenre.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
  });
  edit(byLabel<HTMLInputElement>(ui, "偏移"), "5");
  expect(attrs()).toMatchObject({
    taxonomy: "",
    terms: "",
    termFilters: [{ taxonomy: "genre", ids: [22], slugs: [], exclude: false }],
    offset: 5,
    orderBy: "modified",
  });
  filterMenu("重置全部");
  expect(attrs()).toMatchObject({
    author: null,
    search: "",
    excludeCurrent: null,
    taxonomy: "",
    terms: "",
    termFilters: [],
    offset: 5,
    orderBy: "modified",
    order: "desc",
    perPage: 100,
  });
  expect(ui.textContent).toContain("当前全部选项已隐藏");

  click(button(ui, "高级"));
  const reload = () => byLabel<HTMLInputElement>(ui, __("QueryPanel.ReloadFullPage"));
  expect(reload().checked).toBe(true);
  expect(reload().disabled).toBe(false);
  click(reload());
  expect(attrs().enhancedPagination).toBe(true);
  click(reload());
  expect(attrs().enhancedPagination).toBe(false);
  edit(byLabel<HTMLSelectElement>(ui, "HTML 元素"), "section");
  edit(byLabel<HTMLInputElement>(ui, "HTML 锚点"), "2026 图书#目录");
  edit(byLabel<HTMLInputElement>(ui, "额外的 CSS 类"), "catalog");
  expect(attrs()).toMatchObject({ tagName: "section", anchor: "2026-图书-目录", className: "catalog" });
  click(byLabel(ui, "样式"));
  expect(ui.textContent).toContain("颜色");
  expect(ui.textContent).not.toContain("高级");
  click(byLabel(ui, "设置"));
  expect(attrs().orderBy).toBe("modified");

  // 模块导入之后再切换译文，验证标签在渲染时求值。
  setTranslations({
    locale: "en-US",
    domains: {
      netpress: {
        messages: {
          "QueryPanel.QueryType": "Query type",
          "ColorRow.Custom": "Custom",
          "CommandPalette.Settings": "Settings",
        },
      },
    },
  });
  mount();
  expect(ui.textContent).toContain("Query type");
  expect(button(ui, "Custom").getAttribute("aria-checked")).toBe("true");
  setTranslations(undefined);
  mount(false);
  expect(button(ui, "文章")).toBeTruthy();
  expect(button(ui, "页面")).toBeTruthy();
  expect(attrs().postType).toBe("book");
  filterMenu("作者");
  const authorInput = byLabel<HTMLInputElement>(ui, "作者");
  edit(authorInput, "9");
  act(() => { authorInput.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })); });
  expect(attrs()).toMatchObject({ author: 9, authors: [] });
  expect(authorInput.isConnected).toBe(true);
  expect(authorInput.parentElement!.textContent).toContain("#9");
  edit(authorInput, "10");
  act(() => { authorInput.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })); });
  expect(attrs()).toMatchObject({ author: null, authors: [9, 10] });
  expect(authorInput.parentElement!.textContent).toContain("#9");
  expect(authorInput.parentElement!.textContent).toContain("#10");
  click(authorInput.parentElement!.querySelector<HTMLButtonElement>("button")!);
  expect(attrs()).toMatchObject({ author: 10, authors: [] });
  filterMenu("作者");
  expect(attrs()).toMatchObject({ author: null, authors: [] });
  patch({ author: null, authors: [9, 10] });
  expect(byLabel<HTMLInputElement>(ui, "作者").parentElement!.textContent).toContain("#10");
  filterMenu("重置全部");
  expect(attrs()).toMatchObject({ author: null, authors: [] });
  mount(false, false);
  expect(ui.querySelector(".npe-query")).toBeNull();
  expect(ui.querySelector("#npe-query-perPage")).not.toBeNull();
});

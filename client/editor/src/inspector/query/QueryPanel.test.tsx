import { render } from "preact";
import { act } from "preact/test-utils";
import { NodeSelection } from "prosemirror-state";
import { redo, undo } from "prosemirror-history";
import { afterEach, expect, it, vi } from "vitest";
import { setTranslations } from "@netpress/editor-sdk";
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
    postType: { type: "string", default: "post" },
    orderBy: { type: "enum", values: ["date", "title", "modified", "menu_order"], default: "date" },
    order: { type: "enum", values: ["desc", "asc"], default: "desc" },
    sticky: { type: "enum", values: ["", "ignore", "exclude", "only"], default: "" },
    perPage: { type: "integer", min: 1, max: 100, default: 10 },
    offset: { type: "integer", min: 0, max: 100, default: 0 },
    search: { type: "string" },
    author: { type: "integer", min: 1 },
    excludeCurrent: { type: "boolean", default: false },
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
      String(input).includes("/terms/")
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
          attrs: { inherit: true, orderBy: "menu_order", order: "asc" },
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
          store={hosted ? store : { ...store, context: null }}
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
  const sort = byLabel<HTMLSelectElement>(ui, "排序");
  expect(sort.value).toBe("menu_order/asc");
  expect(sort.selectedOptions[0]!.textContent).toContain("已保存的排序");
  expect(ui.textContent).toContain("当前全部选项已隐藏");
  expect(ui.textContent).not.toContain("内部资料");
  click(button(ui, "页面"));
  expect(attrs().postType).toBe("page");
  click(button(ui, "图书"));
  expect(attrs()).toMatchObject({ postType: "book", orderBy: "menu_order", order: "asc" });
  for (const value of ["date/desc", "date/asc", "title/asc", "title/desc"]) {
    edit(sort, value);
    const [orderBy, order] = value.split("/");
    expect(attrs()).toMatchObject({ orderBy, order });
  }
  const sticky = byLabel<HTMLSelectElement>(ui, "置顶文章");
  for (const value of ["ignore", "exclude", "only", ""]) {
    edit(sticky, value);
    expect(attrs().sticky).toBe(value);
  }
  expect(ui.textContent).toContain("置顶文章始终优先显示，无论其发布日期如何。");

  const perPage = ui.querySelector<HTMLInputElement>("#npe-query-perPage")!;
  expect(perPage.value).toBe("10");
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

  patch({ author: 7, taxonomy: "genre", terms: "fiction", offset: 3, orderBy: "modified" });
  expect(ui.querySelector("#npe-query-author")!.textContent).toContain("#7");
  click(button(ui, "清除"));
  expect(attrs().author).toBeNull();
  expect(ui.querySelector("#npe-query-author")).not.toBeNull();
  expect(byLabel<HTMLSelectElement>(ui, "排序").value).toBe("modified/desc");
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
  edit(byLabel<HTMLInputElement>(ui, "跳过几篇"), "5");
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
    excludeCurrent: false,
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
  edit(byLabel<HTMLSelectElement>(ui, "HTML 元素"), "section");
  edit(byLabel<HTMLInputElement>(ui, "HTML 锚点"), "books");
  edit(byLabel<HTMLInputElement>(ui, "额外的 CSS 类"), "catalog");
  expect(attrs()).toMatchObject({ tagName: "section", anchor: "books", className: "catalog" });
  click(byLabel(ui, "样式"));
  expect(ui.textContent).toContain("颜色");
  expect(ui.textContent).not.toContain("高级");
  click(byLabel(ui, "设置"));
  expect(attrs().orderBy).toBe("modified");

  // 模块导入之后再切换译文，验证标签在渲染时求值。
  setTranslations({
    locale: "en-US",
    messages: { 查询类型: "Query type", 自定义: "Custom", 设置: "Settings" },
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
  edit(byLabel<HTMLInputElement>(ui, "作者（ID）"), "9");
  expect(attrs().author).toBe(9);
  mount(false, false);
  expect(ui.querySelector(".npe-query")).toBeNull();
  expect(ui.querySelector("#npe-query-perPage")).not.toBeNull();
});

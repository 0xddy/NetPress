import { __, type Block } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { redo, undo, undoDepth } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS } from "../schema/definitions";
import { BINDINGS_ATTR } from "../schema/schema";
import { DEFAULT_TERM_QUERY } from "../schema/terms-query";
import { findById } from "../serialize/ids";
import { BlockTools } from "../toolbar/BlockTools";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";

it("术语查询整场景：起始模板、原生设置、结果选择、只读叶子与历史锁定", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const term = {
    id: 9,
    name: "分类甲",
    slug: "alpha",
    parentId: null,
    count: 3,
    url: "/category/alpha",
  };
  const secondTerm = { ...term, id: 10, name: "分类乙", slug: "beta" };
  vi.stubGlobal(
    "fetch",
    vi.fn(async (input: RequestInfo | URL) => {
      if (String(input).endsWith("taxonomies/"))
        return Response.json([
          { name: "category", label: "Categories", hierarchical: true, isPublic: true },
          { name: "tag", label: "Tags", hierarchical: false, isPublic: true },
        ]);
      if (String(input).endsWith("/9")) return Response.json(term);
      if (String(input).endsWith("/10")) return Response.json(secondTerm);
      return Response.json({ items: [term, secondTerm], page: 1, total: 2, totalPages: 1 });
    }),
  );
  let empty = false;
  let templateSlug = "";
  const preview = vi.fn(async (block: Block) => {
    const leaf = block.children?.[0]?.children?.[0];
    const content = (index: number) => {
      if (leaf?.type === "core/term-count") return `<span>${index + 3}</span>`;
      if (leaf?.type === "core/term-description") return `<p>真实说明${index}</p>`;
      return `<a href="/category/${index}">真实分类${index}</a>`;
    };
    return {
      html: `<div class="np-term-template">${empty ? "" : [0, 1].map((index) => `<div>${content(index)}</div>`).join("")}</div>`,
      styles: [],
      cacheTags: [],
    };
  });
  const context = {
    apiBase: "/api/terms-query-scene",
    csrf: { header: "X", token: "t" },
    locale: "zh-CN",
    user: { id: 1, name: "作者", capabilities: [] },
    page: { url: "/editor", title: "编辑", pluginId: "core" },
  };
  const canvas = createCanvas(mount, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        {
          id: "query",
          type: "core/terms-query",
          attrs: { termQuery: { ...DEFAULT_TERM_QUERY, perPage: 125, extension: "keep" } },
        },
        { id: "standalone-name", type: "core/term-name", attrs: { levelOptions: [0, 2, 4] } },
        { id: "standalone-description", type: "core/term-description" },
        { id: "locked-query", type: "core/terms-query", attrs: { templateLock: "all" } },
      ],
    },
    plugins: {
      preview: { render: preview, getContext: () => ({ contentId: 1, contentType: "post", templateSlug }) },
      modules: createModuleRegistry(),
      host: { ...context, contentId: 1, contentType: "post" },
    },
  });
  const view = canvas.view,
    store = createStore(canvas, context);
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(view, tr);
      store.notify(tr);
    },
  });
  const found = (id = "query") => findById(view.state.doc, id)!;
  const root = () => view.nodeDOM(found().pos) as HTMLElement;
  const flush = async (wait = false) => {
    await act(() => new Promise((resolve) => setTimeout(resolve, wait ? 360 : 0)));
  };
  const select = (id = "query") => {
    act(() =>
      view.dispatch(
        view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)),
      ),
    );
  };
  const press = async (parent: ParentNode, label: string) => {
    const button = [...parent.querySelectorAll<HTMLButtonElement>("button")].find(
      (item) =>
        item.getAttribute("aria-label") === label ||
        item.textContent?.trim() === label ||
        item.querySelector(".npe-c-menu__text > span")?.textContent === label,
    );
    expect(button, label).toBeDefined();
    act(() => button!.click());
    await flush();
  };
  const input = (key: string) => sidebar.querySelector<HTMLInputElement>(`[id$="-${key}"]`)!;
  const change = async (key: string, value: string) => {
    act(() => {
      input(key).value = value;
      input(key).dispatchEvent(
        new Event(input(key).tagName === "SELECT" ? "change" : "input", { bubbles: true }),
      );
    });
    await flush();
  };
  const query = () => found().node.attrs.termQuery;
  async function startAndHistory() {
    select();
    await flush();
    const before = undoDepth(view.state);
    await press(root(), __("TermsQuery.DisplayNames"));
    expect(found().node.firstChild?.firstChild?.attrs.isLink).toBe(true);
    expect(undoDepth(view.state)).toBe(before + 1);
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(root().querySelector(".npe-query-starter")).not.toBeNull();
    await press(root(), __("TermsQuery.NamesAndCounts"));
    expect(found().node.firstChild?.firstChild?.attrs.layout).toMatchObject({
      type: "flex",
      flexWrap: "nowrap",
    });
    expect(found().node.firstChild?.firstChild?.childCount).toBe(2);
    act(() => {
      undo(view.state, view.dispatch);
      redo(view.state, view.dispatch);
    });
    await flush(true);
  }
  async function settingsAndReset() {
    select();
    await flush();
    expect(sidebar.querySelector('[role="radiogroup"] [data-value="default"]')).toBeNull();
    const advanced = [...sidebar.querySelectorAll("summary")].find((item) => item.textContent?.trim() === __("QueryPanel.Advanced"));
    expect(advanced).toBeDefined();
    act(() => advanced!.click());
    await change("tag", "main");
    expect(root().tagName).toBe("MAIN");
    act(() => { undo(view.state, view.dispatch); });
    await flush();
    expect(root().tagName).toBe("DIV");
    act(() => { redo(view.state, view.dispatch); });
    await flush();
    expect(root().tagName).toBe("MAIN");
    const maxRange = input("max-range");
    expect([maxRange.type, maxRange.min, maxRange.max, maxRange.step]).toEqual([
      "range", "0", "100", "1",
    ]);
    expect(input("max").value).toBe("125");
    expect(query().perPage).toBe(125);
    await change("max-range", "17");
    expect(input("max").value).toBe("17");
    expect(query().perPage).toBe(17);
    act(() => { undo(view.state, view.dispatch); });
    await flush();
    expect(input("max").value).toBe("125");
    expect(maxRange.value).toBe("100");
    act(() => { redo(view.state, view.dispatch); });
    await flush();
    expect([input("max").value, maxRange.value]).toEqual(["17", "17"]);
    await change("max", "0");
    expect(maxRange.value).toBe("0");
    expect(query().perPage).toBe(0);
    await press(sidebar, __("TermsQuery.Options"));
    await press(document.body, __("TermsQuery.MaxTerms"));
    expect(input("max")).toBeNull();
    expect(input("max-range")).toBeNull();
    expect(query().perPage).toBe(10);
    await press(sidebar, __("TermsQuery.Options"));
    await press(document.body, __("TermsQuery.MaxTerms"));
    expect([input("max").value, input("max-range").value]).toEqual(["10", "10"]);
    await change("max", "0");
    act(() => input("empty").click());
    await flush();
    expect(query().hideEmpty).toBe(false);
    await change("order", "count/desc");
    expect(query()).toMatchObject({ orderBy: "count", order: "desc", extension: "keep" });
    act(() => {
      input("include").dispatchEvent(new FocusEvent("focus", { bubbles: true }));
    });
    await flush(true);
    const option = sidebar.querySelector<HTMLElement>('[role="option"]');
    expect(option).not.toBeNull();
    act(() => option!.click());
    await flush();
    const secondOption = sidebar.querySelector<HTMLElement>('[role="option"]');
    expect(secondOption).not.toBeNull();
    act(() => secondOption!.click());
    await flush();
    await change("max-range", "1");
    expect(query()).toMatchObject({ include: [9, 10], perPage: 1 });
    expect(input("order").disabled).toBe(true);
    expect(input("nested").disabled).toBe(true);
    await change("taxonomy", "tag");
    expect(query().include).toEqual([]);
    expect(input("nested")).toBeNull();
    act(() => {
      view.dispatch(view.state.tr.setNodeAttribute(found().pos, "termQuery", { ...query(), include: [9] }));
    });
    await flush();
    await press(sidebar, __("TermsQuery.Options"));
    await press(document.body, __("TermsQuery.Taxonomy"));
    expect(query()).toMatchObject({ taxonomy: "category", include: [9] });
    act(() => { undo(view.state, view.dispatch); });
    await flush();
    expect(query()).toMatchObject({ taxonomy: "tag", include: [9] });
    await press(sidebar, __("TermsQuery.Options"));
    await press(document.body, __("TermsQuery.ResetAll"));
    expect(query()).toMatchObject({ ...DEFAULT_TERM_QUERY, extension: "keep" });
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(query().taxonomy).toBe("tag");
    act(() => {
      redo(view.state, view.dispatch);
    });
    await flush(true);
    act(() =>
      view.dispatch(
        view.state.tr
          .setNodeAttribute(found().pos, "termQuery", { ...query(), inherit: true })
          .setMeta("addToHistory", false),
      ),
    );
    await flush();
    expect(input("taxonomy")).toBeNull();
    expect(input("include")).toBeNull();
    await change("max", "1");
    expect(query().inherit).toBe(true);
    await press(sidebar, __("TermsQuery.Options"));
    await press(document.body, __("TermsQuery.ResetAll"));
    expect(query().inherit).toBe(false);
    await flush(true);

    templateSlug = "taxonomy-category-alpha";
    select();
    await flush();
    const custom = query();
    await press(sidebar, __("Common.Default"));
    expect(query()).toEqual({ ...custom, inherit: true });
    expect(input("taxonomy")).toBeNull();
    expect(input("include")).toBeNull();
    await press(sidebar, __("ColorRow.Custom"));
    expect(query()).toEqual(custom);
    expect(input("taxonomy")).not.toBeNull();
    expect(input("include")).not.toBeNull();
    templateSlug = "";
  }
  async function dynamicLeavesAndSelection() {
    const templateId = String(found().node.firstChild!.attrs.id);
    select(templateId);
    await flush();
    await press(toolbar, __("PostTemplate.GridView"));
    expect(found(templateId).node.attrs.layout).toMatchObject({ type: "grid", columnCount: 3 });
    await press(toolbar, __("PostTemplate.ListView"));
    expect(found(templateId).node.attrs.layout).toMatchObject({ type: "default" });
    await flush(true);
    const snapshot = canvas.getTree();
    const other = root().querySelector<HTMLElement>(".npe-query-template__preview")!;
    expect(other.textContent).toBe("真实分类1");
    act(() => other.click());
    await flush(true);
    expect(root().querySelector(".npe-term-leaf a")?.textContent).toBe("真实分类1");
    expect(canvas.getTree()).toEqual(snapshot);
    const anchor = root().querySelector(".npe-term-leaf a")!;
    expect(anchor.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }))).toBe(
      false,
    );
    const name = found().node.firstChild!.firstChild!.firstChild!;
    const count = found().node.firstChild!.firstChild!.lastChild!;
    select(String(count.attrs.id));
    await flush();
    await press(toolbar, __("TermsQuery.Brackets"));
    expect(document.body.querySelectorAll('[role="menuitemradio"]')).toHaveLength(5);
    await press(document.body, `[#] ${__("TermsQuery.SquareBrackets")}`);
    expect(found(String(count.attrs.id)).node.attrs.bracketType).toBe("square");
    select(String(name.attrs.id));
    await flush();
    expect(sidebar.querySelector('[id$="-link"]')).not.toBeNull();
    await press(sidebar, __("TermsQuery.Options"));
    await press(document.body, __("TermsQuery.LinkName"));
    expect(input("link")).toBeNull();
    expect(found(String(name.attrs.id)).node.attrs.isLink).toBe(false);
    await press(sidebar, __("TermsQuery.Options"));
    await press(document.body, __("TermsQuery.LinkName"));
    expect(input("link")).not.toBeNull();
    expect((view.nodeDOM(found(String(name.attrs.id)).pos) as HTMLElement).contentEditable).toBe(
      "false",
    );
    select("standalone-name");
    await flush();
    await press(toolbar, __("TermsQuery.Level"));
    expect(document.body.textContent).toContain("H2");
    const levelItems = [...document.body.querySelectorAll('[role="menuitemradio"]')].map(
      (item) => item.textContent,
    );
    expect(levelItems.some((text) => text === "H3")).toBe(false);
    await press(document.body, "H2");
    expect(found("standalone-name").node.attrs.level).toBe(2);
    expect(
      (view.nodeDOM(found("standalone-name").pos) as HTMLElement).querySelector("h2")?.textContent,
    ).toBe(__("TermsQuery.NamePlaceholder"));
    expect((view.nodeDOM(found("standalone-description").pos) as HTMLElement).textContent).toBe(
      __("TermsQuery.DescriptionPlaceholder"),
    );
    empty = true;
    select();
    await flush();
    await change("max", "1");
    await flush(true);
    expect(root().querySelector(".npe-query-template__active")?.hasAttribute("hidden")).toBe(true);
    expect(root().querySelector(".npe-query-template__notice")?.textContent).toBe(__("TermsQuery.NoTerms"));
    expect(root().querySelector(".npe-term-leaf")?.textContent).not.toContain(
      __("TermsQuery.NamePlaceholder"),
    );
  }
  async function readonlyAndLocks() {
    const locked = view.nodeDOM(found("locked-query").pos) as HTMLElement;
    expect([...locked.querySelectorAll("button")].every((button) => button.disabled)).toBe(true);
    select();
    await flush();
    view.setProps({ editable: () => false });
    act(() => store.notify(view.state.tr));
    await flush();
    expect(input("max").disabled).toBe(true);
    expect(input("max-range").disabled).toBe(true);
    await press(sidebar, __("TermsQuery.Options"));
    await press(document.body, __("TermsQuery.MaxTerms"));
    expect(input("max")).not.toBeNull();
    expect(input("max").disabled).toBe(true);
    act(() => {
      document.body.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
    view.setProps({ editable: () => true });
    act(() =>
      view.dispatch(
        view.state.tr
          .setNodeAttribute(found().pos, "templateLock", "all")
          .setMeta("addToHistory", false),
      ),
    );
    const before = canvas.getTree();
    // 锁定容器仍允许改查询条件，结构删除由现有锁插件拦截。
    act(() =>
      view.dispatch(view.state.tr.delete(found().pos + 1, found().pos + found().node.nodeSize - 1)),
    );
    expect(canvas.getTree()).toEqual(before);
    act(() =>
      view.dispatch(
        view.state.tr
          .setNodeAttribute(found().pos, BINDINGS_ATTR, { termQuery: { source: "test/query" } })
          .setMeta("addToHistory", false),
      ),
    );
    await flush();
    expect(input("max").disabled).toBe(true);
    expect(input("max-range").disabled).toBe(true);
  }
  try {
    act(() => {
      render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, sidebar);
      render(<BlockTools store={store} container={mount} announce={() => {}} fixed />, toolbar);
    });
    await startAndHistory();
    await settingsAndReset();
    await dynamicLeavesAndSelection();
    await readonlyAndLocks();
  } finally {
    act(() => {
      render(null, sidebar);
      render(null, toolbar);
    });
    canvas.destroy();
    mount.remove();
    sidebar.remove();
    toolbar.remove();
    vi.unstubAllGlobals();
  }
});

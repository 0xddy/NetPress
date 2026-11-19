import { __ } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo, undoDepth } from "prosemirror-history";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { catalogItems } from "../inserter/catalog";
import { CORE_BLOCKS } from "../schema/definitions";
import { BINDINGS_ATTR } from "../schema/schema";
import { findById } from "../serialize/ids";
import { BlockTools } from "../toolbar/BlockTools";
import { QuoteFormatToolbar } from "../toolbar/QuoteFormatToolbar";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";
import { quoteInlineView } from "./quote-inline";

it("术语列表整场景：共享分页、层级筛选、标签富文本、重置历史及迟到响应隔离", async () => {
  const entries = catalogItems(
    CORE_BLOCKS.find((definition) => definition.name === "core/categories")!,
  );
  expect(entries.map((entry) => entry.key)).toEqual([
    "core/categories#terms",
    "core/categories#categories",
  ]);
  expect(entries.map((entry) => entry.variation?.attributes.taxonomy)).toEqual(["tag", "category"]);
  const mount = document.body.appendChild(document.createElement("div"));
  const ui = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const terms = [
    { id: 1, name: "父分类", slug: "parent", parentId: null, count: 0, url: "/category/parent" },
    { id: 2, name: "子分类", slug: "child", parentId: 1, count: 1, url: "/category/child" },
    { id: 3, name: "空分类", slug: "empty", parentId: null, count: 0, url: "/category/empty" },
  ];
  let releaseTag: ((value: Response) => void) | undefined;
  let tagFailed = false;
  const fetcher = vi.fn(async (input: RequestInfo | URL) => {
    const url = String(input);
    if (url.includes("taxonomies"))
      return Response.json([
        { name: "category", label: "分类", itemLabel: "分类", hierarchical: true, isPublic: true },
        { name: "tag", label: "标签", itemLabel: "标签", hierarchical: false, isPublic: true },
        { name: "private", label: "内部", hierarchical: false, isPublic: false },
      ]);
    if (url.includes("terms/tag")) {
      if (tagFailed)
        return Response.json({ items: [], page: 1, pageSize: 100, total: 0, totalPages: 0 });
      return new Promise<Response>((resolve) => {
        releaseTag = resolve;
      });
    }
    const page = Number(new URL(url, "https://site.test").searchParams.get("page"));
    return Response.json({
      items: page === 1 ? terms.slice(0, 2) : terms.slice(2),
      page,
      pageSize: 100,
      total: 3,
      totalPages: 2,
    });
  });
  vi.stubGlobal("fetch", fetcher);
  const canvas = createCanvas(mount, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        { id: "before", type: "core/paragraph", attrs: { text: "前文" } },
        {
          id: "terms",
          type: "core/categories",
          attrs: { className: "retained", style: { spacing: { padding: { top: "12px" } } } },
        },
        { id: "after", type: "core/paragraph", attrs: { text: "后文" } },
      ],
    },
  });
  const view = canvas.view,
    store = createStore(canvas, null);
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(view, tr);
      store.notify(tr);
    },
  });
  const found = (id = "terms") => findById(view.state.doc, id)!;
  const root = () => view.nodeDOM(found().pos) as HTMLElement;
  const select = (id = "terms") =>
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)));
  const patch = (key: string, value: unknown) =>
    view.dispatch(
      view.state.tr.setNodeAttribute(found().pos, key, value).setMeta("addToHistory", false),
    );
  const flush = async () => {
    await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
  };
  const press = async (parent: ParentNode, label: string) => {
    const button = [...parent.querySelectorAll<HTMLButtonElement>("button")].find(
      (button) =>
        button.getAttribute("aria-label") === label ||
        button.textContent?.trim() === label ||
        button.querySelector(".npe-c-menu__text > span")?.textContent === label,
    );
    expect(button, label).toBeDefined();
    act(() => {
      button!.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true }));
      button!.click();
    });
    await flush();
  };
  const toggle = async (key: string) => {
    const input = sidebar.querySelector<HTMLInputElement>(`input[id$="-${key}"]`)!;
    expect(input, key).not.toBeNull();
    act(() => input.click());
    await flush();
  };
  const taxonomy = async (value: string) => {
    const input = sidebar.querySelector<HTMLSelectElement>('select[id$="-taxonomy"]')!;
    act(() => {
      input.value = value;
      input.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await flush();
  };
  try {
    act(() =>
      render(
        <>
          <BlockTools store={store} container={mount} announce={() => {}} />
          <QuoteFormatToolbar store={store} enabled announce={() => {}} />
        </>,
        ui,
      ),
    );
    act(() => render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, sidebar));
    select();
    await flush();
    const original = root(),
      before = view.nodeDOM(found("before").pos),
      after = view.nodeDOM(found("after").pos);
    expect(root().querySelectorAll("li")).toHaveLength(2);
    expect(fetcher).toHaveBeenCalledTimes(3);
    expect(
      [...sidebar.querySelectorAll('select[id$="-taxonomy"] option')].map(
        (item) => item.textContent,
      ),
    ).toEqual(["分类", "标签"]);
    expect(
      root()
        .querySelector("a")!
        .dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true })),
    ).toBe(false);
    const settings = canvas.getTree(),
      depth = undoDepth(view.state);
    await toggle("showHierarchy");
    expect(root().querySelector("ul.children li")?.textContent).toBe("子分类");
    expect(undoDepth(view.state)).toBe(depth + 1);
    undo(view.state, view.dispatch);
    await flush();
    expect(canvas.getTree()).toEqual(settings);
    await toggle("showHierarchy");
    await toggle("showOnlyTopLevel");
    expect(sidebar.querySelector('input[id$="-showHierarchy"]')).toBeNull();
    expect(found().node.attrs.showHierarchy).toBe(true);
    expect(root().querySelectorAll("li")).toHaveLength(1);
    await toggle("showOnlyTopLevel");
    await toggle("showPostCounts");
    await toggle("showEmpty");
    expect(root().textContent).toContain("父分类 (0)");
    expect(root().textContent).toContain("空分类 (0)");
    await toggle("displayAsDropdown");
    expect(root().querySelectorAll("select option")).toHaveLength(4);
    expect(root().querySelectorAll("select option")[2]!.textContent).toBe(
      "\u00a0\u00a0\u00a0子分类 (1)",
    );
    const label = root().querySelector<HTMLElement>("[data-richtext-editable]")!,
      inner = quoteInlineView(label)!;
    label.focus();
    inner.dispatch(inner.state.tr.insertText("选择分类"));
    inner.dispatch(inner.state.tr.setSelection(TextSelection.create(inner.state.doc, 0, 2)));
    await flush();
    await press(document.querySelector(".npe-quote-format")!, __("Main.Bold"));
    expect(label.querySelector("strong")?.textContent).toBe("选择");
    expect(inner.state.schema.marks.link).toBeUndefined();
    expect(
      inner.state.doc.type.contentMatch.matchType(inner.state.schema.nodes.footnote!),
    ).toBeNull();
    inner.dispatch(inner.state.tr.setSelection(TextSelection.atEnd(inner.state.doc)));
    inner.pasteHTML(
      '<a href="https://example.test">链接</a><sup data-fn="external">1</sup>',
      new Event("paste") as ClipboardEvent,
    );
    expect(label.querySelector("a,sup[data-fn]")).toBeNull();
    inner.dispatch(inner.state.tr.setSelection(TextSelection.create(inner.state.doc, 0, 2)));
    const savedLabel = found().node.attrs.label;
    patch("textColor", "#cc2200");
    expect(root()).toBe(original);
    expect(root().querySelector("[data-richtext-editable]")).toBe(label);
    expect(inner.state.selection.toJSON()).toMatchObject({ anchor: 0, head: 2 });
    const dropdownTree = canvas.getTree();
    const dropdown = root().querySelector("select")!;
    dropdown.value = "2";
    dropdown.dispatchEvent(new Event("change", { bubbles: true }));
    expect(canvas.getTree()).toEqual(dropdownTree);
    select();
    await flush();
    await toggle("showLabel");
    expect(label.hidden).toBe(true);
    await press(sidebar, __("GallerySettings.Options"));
    await press(document.querySelector('[role="menu"]')!, __("TermsList.ShowLabel"));
    expect(label.hidden).toBe(false);
    await press(sidebar, __("Cover.Styles"));
    expect(sidebar.querySelector(".npe-categories-settings")).toBeNull();
    await press(sidebar, __("Cover.Settings"));
    const beforeReset = canvas.getTree(),
      resetDepth = undoDepth(view.state);
    await press(sidebar, __("GallerySettings.Options"));
    await press(document.querySelector('[role="menu"]')!, __("GallerySettings.ResetAll"));
    expect(found().node.attrs).toMatchObject({
      taxonomy: "category",
      displayAsDropdown: false,
      showHierarchy: false,
      showPostCounts: false,
      showOnlyTopLevel: false,
      showEmpty: false,
      showLabel: true,
      label: savedLabel,
      className: "retained",
      textColor: "#cc2200",
    });
    expect(undoDepth(view.state)).toBe(resetDepth + 1);
    undo(view.state, view.dispatch);
    await flush();
    expect(canvas.getTree()).toEqual(beforeReset);
    await taxonomy("tag");
    expect(root().textContent).toContain(__("TermsList.Loading"));
    await taxonomy("category");
    releaseTag!(Response.json({}, { status: 500 }));
    await flush();
    expect(root().querySelector("select")).not.toBeNull();
    expect(root().textContent).not.toContain(__("TermsList.LoadError"));
    await taxonomy("tag");
    expect(root().textContent).toContain(__("TermsList.LoadError"));
    tagFailed = true;
    await press(root(), __("Preview.Retry"));
    expect(root().querySelector("select")).toBeNull();
    expect(root().querySelector('[role="status"]')).not.toBeNull();
    await taxonomy("category");
    patch(BINDINGS_ATTR, {
      label: { source: "test", args: {} },
      showPostCounts: { source: "test", args: {} },
    });
    await flush();
    inner.dispatch(inner.state.tr.insertText("拒写"));
    expect(found().node.attrs.label).toBe(savedLabel);
    expect(sidebar.querySelector<HTMLInputElement>('input[id$="-showPostCounts"]')!.disabled).toBe(
      true,
    );
    patch(BINDINGS_ATTR, null);
    view.setProps({ editable: () => false });
    view.dom.dispatchEvent(new Event("npe:layout"));
    store.notify();
    await flush();
    inner.dispatch(inner.state.tr.insertText("只读拒写"));
    expect(found().node.attrs.label).toBe(savedLabel);
    expect(sidebar.querySelector<HTMLInputElement>('input[id$="-showEmpty"]')!.disabled).toBe(true);
    view.setProps({ editable: () => true });
    view.dom.dispatchEvent(new Event("npe:layout"));
    const staleToggle = sidebar.querySelector<HTMLInputElement>('input[id$="-showEmpty"]')!;
    const beforeStale = canvas.getTree();
    select("after");
    await flush();
    act(() => {
      staleToggle.dispatchEvent(new Event("change", { bubbles: true }));
    });
    expect(canvas.getTree()).toEqual(beforeStale);
    expect(view.nodeDOM(found("before").pos)).toBe(before);
    expect(view.nodeDOM(found("after").pos)).toBe(after);
    expect(canvas.getTree().blocks[1]!.attrs!.style).toEqual({
      spacing: { padding: { top: "12px" } },
    });
    expect(
      fetcher.mock.calls.filter(([url]) => String(url).includes("terms/category")),
    ).toHaveLength(2);
  } finally {
    render(null, ui);
    render(null, sidebar);
    canvas.destroy();
    mount.remove();
    ui.remove();
    sidebar.remove();
    vi.unstubAllGlobals();
  }
});

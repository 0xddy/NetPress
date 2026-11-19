import { __, type Block, type PreviewResult } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { buildCatalog } from "../inserter/catalog";
import { rowLabel } from "../list-view/labels";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { BlockTools } from "../toolbar/BlockTools";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";
import { quoteInlineView } from "./quote-inline";

it("相邻文章与查询标题整场景：原生变体、标签历史、设置复位、关联分类法与只读标题", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const host = { apiBase: "/api/navigation-title", csrf: { header: "X", token: "t" }, locale: "zh-CN",
    user: { id: 1, name: "作者", capabilities: [] }, contentId: 3, contentType: "book" };
  const fetcher = vi.fn(async () => new Response(JSON.stringify({ types: [
    { name: "post", taxonomies: [{ name: "category", label: "分类", isPublic: true }] },
    { name: "book", itemLabel: "书籍", taxonomies: [{ name: "genre", label: "体裁", isPublic: true }, { name: "internal", label: "内部", isPublic: false }] },
  ] }), { status: 200 }));
  vi.stubGlobal("fetch", fetcher);
  const preview = vi.fn(async (block: Block): Promise<PreviewResult> => {
    if (block.type === "core/query") {
      const title = block.children?.find(child => child.type === "core/query-title");
      const html = title ? '<h1 class="np-block-query-title">文章</h1>' : "";
      return { html: `<div class="np-query">${html}</div>`, styles: [], cacheTags: [] };
    }
    const attrs = block.attrs ?? {};
    const type = attrs.type;
    const text = type === "archive" ? attrs.showPrefix === false ? __("QueryTitle.ArchivePlaceholder") : __("QueryTitle.ArchiveExample")
      : type === "search" ? attrs.showSearchTerm === false ? __("QueryTitle.SearchTitle") : __("QueryTitle.SearchExample")
      : type === "post-type" ? attrs.showPrefix === false ? "书籍" : "内容类型：书籍" : __("QueryTitle.UnsupportedType");
    const tag = attrs.level === 0 ? "p" : `h${attrs.level ?? 1}`;
    return { html: `<${tag} class="np-block-query-title">${text}</${tag}>`, styles: [], cacheTags: [] };
  });
  const canvas = createCanvas(mount, { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [
    { id: "nav", type: "core/post-navigation-link", attrs: { label: "<strong>Label</strong>", taxonomy: "genre", future: { kept: true } } },
    ...["archive", "search", "post-type", "future"].map((type, index) => ({ id: type, type: "core/query-title", attrs: { type, level: index === 2 ? 0 : 1, levelOptions: [0, 2, 4], future: "retained" } })),
    { id: "empty-query", type: "core/query", attrs: { inherit: false, postType: "post", search: "no matches" }, children: [
      { id: "empty-query-title", type: "core/query-title", attrs: { type: "post-type", showPrefix: false } },
    ] },
    { id: "imported-nav", type: "core/post-navigation-link", attrs: { type: "future", arrow: "future" } },
  ] }, plugins: { host, preview: { render: preview, getContext: () => host }, modules: createModuleRegistry() } });
  const store = createStore(canvas, { ...host, page: { url: "/", title: "编辑", pluginId: "core" } });
  const view = canvas.view;
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({ dispatchTransaction(tr) { dispatch.call(view, tr); store.notify(tr); } });
  const flush = async (ms = 0) => { await act(() => new Promise(resolve => setTimeout(resolve, ms))); };
  const found = (id: string) => findById(view.state.doc, id)!;
  const root = (id: string) => view.nodeDOM(found(id).pos) as HTMLElement;
  const select = async (id: string) => {
    await act(() => {
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)));
      render(<BlockPanel store={store} variant="sidebar" announce={() => {}} />, sidebar);
      render(<BlockTools store={store} container={mount} fixed announce={() => {}} />, toolbar);
    });
    await flush();
  };
  const click = async (element: HTMLElement | null | undefined) => { expect(element).toBeTruthy(); await act(() => element!.click()); await flush(); };
  const button = (label: string, container: ParentNode = sidebar) => Array.from(container.querySelectorAll<HTMLButtonElement>("button")).find(item => item.textContent === label || item.getAttribute("aria-label") === label);
  try {
    const nav = CORE_BLOCKS.find(item => item.name === "core/post-navigation-link")!;
    const title = CORE_BLOCKS.find(item => item.name === "core/query-title")!;
    expect(buildCatalog(CORE_BLOCKS).filter(item => item.definition === nav).map(item => item.variation?.name)).toEqual(["post-previous", "post-next"]);
    expect(buildCatalog(CORE_BLOCKS).filter(item => item.definition === title)).toHaveLength(3);
    expect(nav.attributes.type?.type).toBe("string");
    expect(title.attributes.type?.default).toBeUndefined();
    expect(title.attributes.elements).toBeUndefined();
    expect(nav.supports?.padding).toBe(false);
    expect(nav.supports?.margin).toEqual([]);
    await flush();
    expect(root("empty-query-title").querySelector("h1")?.textContent).toBe("文章");
    await select("nav");
    expect(sidebar.querySelectorAll('[role="tab"]')).toHaveLength(2);
    const label = root("nav").querySelector<HTMLAnchorElement>(".npe-post-navigation-label")!;
    expect(label.getAttribute("href")).toBeNull();
    expect(label.querySelector("strong")?.textContent).toBe("Label");
    const inline = quoteInlineView(label)!;
    expect(inline.state.schema.marks.link).toBeUndefined();
    await act(() => inline.dispatch(inline.state.tr.insertText("Edited ")));
    expect(found("nav").node.attrs.label).toContain("Edited");
    await act(() => { expect(undo(view.state, view.dispatch)).toBe(true); });
    expect(found("nav").node.attrs.label).toBe("<strong>Label</strong>");
    expect(root("nav").querySelector<HTMLAnchorElement>('[href="#post-navigation-pseudo-link"]')?.hidden).toBe(true);
    await click(sidebar.querySelector<HTMLInputElement>('[id$="-showTitle"]'));
    expect(label.dataset.placeholder).toBe(`${__("PostNavigation.NextPrefix").trimEnd()} `);
    const beforeLinkLabel = root("nav").innerHTML;
    await click(sidebar.querySelector<HTMLInputElement>('[id$="-linkLabel"]'));
    expect(root("nav").innerHTML).toBe(beforeLinkLabel);
    await click(sidebar.querySelector<HTMLElement>('[role="radio"][data-value="chevron"]'));
    expect(root("nav").textContent).toContain("»");
    const advanced = button(__("QueryPanel.Advanced"));
    if (advanced) await click(advanced);
    const taxonomy = sidebar.querySelector<HTMLSelectElement>('[id$="-taxonomy"]');
    expect(taxonomy).toBeTruthy();
    expect(Array.from(taxonomy!.options).map(item => item.value)).toEqual(["", "genre"]);
    await click(sidebar.querySelector<HTMLButtonElement>(".npe-query__heading button"));
    await click(Array.from(document.querySelectorAll<HTMLElement>('[role="menuitem"]')).find(item => item.textContent?.includes(__("GallerySettings.ResetAll"))));
    expect(found("nav").node.attrs).toMatchObject({ showTitle: false, linkLabel: false, arrow: "none", label: "<strong>Label</strong>", taxonomy: "genre" });
    expect(canvas.getTree().blocks[0]!.attrs?.future).toEqual({ kept: true });
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(found("nav").node.attrs.arrow).toBe("chevron");
    await flush();
    await click(toolbar.querySelector<HTMLButtonElement>(".npe-wbt__switcher button"));
    await click(Array.from(document.querySelectorAll<HTMLElement>('[role="menuitemradio"]')).find(item => item.textContent?.includes(__("PostNavigation.PreviousPost"))));
    expect(found("nav").node.attrs.type).toBe("previous");
    expect(root("nav").querySelector(".np-block-post-navigation-link__arrow-previous")?.textContent).toBe("«");
    for (const type of ["archive", "search", "post-type"]) {
      await select(type);
      expect(rowLabel(canvas.codec, found(type).node).label).toBe(title.variations!.find(item => item.attributes.type === type)!.title);
      expect(root(type).querySelector('[contenteditable="true"], input, textarea')).toBeNull();
      expect(root(type).textContent).toContain(type === "post-type" ? "书籍" : __(type === "search" ? "QueryTitle.SearchExample" : "QueryTitle.ArchiveExample"));
      const key = type === "search" ? "showSearchTerm" : "showPrefix";
      expect(sidebar.querySelectorAll('input[type="checkbox"]')).toHaveLength(1);
      if (type === "archive") {
        await click(button(__("TermsQuery.Level"), toolbar));
        const menuItems = Array.from(document.querySelectorAll<HTMLElement>('[role="menuitemcheckbox"]'));
        expect(menuItems.map(item => item.textContent)).toEqual([__("TermsQuery.Paragraph"), "H2", "H4"]);
        await click(menuItems.find(item => item.textContent === "H2"));
        expect(found(type).node.attrs.level).toBe(2);
        await flush(330);
        expect(root(type).querySelector("h2")).toBeTruthy();
      }
      await click(sidebar.querySelector<HTMLInputElement>(`[id$="-${key}"]`));
      await flush(330);
      expect(found(type).node.attrs[key]).toBe(false);
      await click(sidebar.querySelector<HTMLButtonElement>(".npe-query__heading button"));
      await click(Array.from(document.querySelectorAll<HTMLElement>('[role="menuitem"]')).find(item => item.textContent?.includes(__("GallerySettings.ResetAll"))));
      expect(found(type).node.attrs[key]).toBe(true);
      await flush(330);
      expect(canvas.getTree().blocks.find(item => item.id === type)?.attrs?.future).toBe("retained");
    }
    expect(root("post-type").querySelector("p")?.textContent).toBe("内容类型：书籍");
    await select("future");
    expect(sidebar.querySelector('[role="alert"]')?.textContent).toBe(__("QueryTitle.UnsupportedType"));
    expect(canvas.getTree().blocks.find(item => item.id === "future")?.attrs?.type).toBe("future");
    expect(canvas.getTree().blocks.find(item => item.id === "imported-nav")?.attrs).toMatchObject({ type: "future", arrow: "future" });
  } finally {
    render(null, sidebar); render(null, toolbar); canvas.destroy(); mount.remove(); sidebar.remove(); toolbar.remove(); vi.unstubAllGlobals();
  }
});

import { __, type Block, type PreviewContext, type PreviewResult } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { closeHistory, redo, undo, undoDepth } from "prosemirror-history";
import { DOMSerializer } from "prosemirror-model";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { BlockTools } from "../toolbar/BlockTools";
import { catalogItems } from "../inserter/catalog";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { BINDINGS_ATTR } from "../schema/schema";
import { findById } from "../serialize/ids";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";
import { queryPreviewKey } from "./query";
import { quoteInlineView } from "./quote-inline";

it("文章术语整场景：动态变体、稳定富文本、只读关联、版本刷新、循环隔离与历史守卫", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const core = CORE_BLOCKS.find((item) => item.name === "core/post-terms")!;
  expect(core.styles?.some((style) => style.name === "pill")).toBeFalsy();
  const definition = {
    ...core,
    styles: [
      { name: "default", label: "Default", isDefault: true },
      { name: "pill", label: "Pill" },
    ],
    variations: [
      {
        name: "category",
        title: "Categories",
        icon: "category",
        isDefault: true,
        attributes: { term: "category" },
      },
      { name: "tag", title: "Tags", icon: "tag", attributes: { term: "tag" } },
      { name: "genre", title: "Genres", icon: "category", attributes: { term: "genre" } },
    ],
  };
  expect(catalogItems(definition).map((item) => item.key)).toEqual([
    "core/post-terms#category",
    "core/post-terms#tag",
    "core/post-terms#genre",
  ]);
  const fetcher = vi.fn(async () =>
    Response.json([
      { name: "category", label: "Categories", hierarchical: true, isPublic: true },
      { name: "tag", label: "Tags", hierarchical: false, isPublic: true },
      { name: "genre", label: "Genres", hierarchical: true, isPublic: true },
    ]),
  );
  vi.stubGlobal("fetch", fetcher);
  let context: PreviewContext = { contentId: 3, contentType: "post", contentVersion: 1 };
  const listeners = new Set<() => void>();
  let fail = false,
    empty = false,
    pending: ((value: { html: string; styles: string[]; cacheTags: string[] }) => void) | undefined;
  const markup = (name: string) =>
    `<div class="np-post-terms"><a rel="tag" href="/terms/one">${name}</a><span>, </span><a rel="tag" href="/terms/two">第二项</a></div>`;
  const preview = vi.fn(async (block: Block): Promise<PreviewResult> => {
    if (fail) throw new Error("offline");
    if (block.attrs?.term === "tag")
      return new Promise<{ html: string; styles: string[]; cacheTags: string[] }>((resolve) => {
        pending = resolve;
      });
    const html =
      block.type === "core/query"
        ? `<div class="np-post-template"><li class="post-11">${markup("循环甲")}</li><li class="post-12">${markup("循环乙")}</li></div>`
        : empty
          ? ""
          : markup("关联分类");
    const boundText = String(context.draft?.fields.boundText ?? "运行时前缀");
    if (block.type === "core/terms-query")
      return {
        html: '<ul class="np-term-template"><li class="term-21"></li><li class="term-22"></li></ul>',
        cacheTags: [],
        bindingValues: [
          {
            blockId: "term-loop",
            contentId: context.contentId ?? null,
            termId: 21,
            values: { prefix: "术语甲绑定" },
          },
          {
            blockId: "term-loop",
            contentId: context.contentId ?? null,
            termId: 22,
            values: { prefix: "术语乙绑定" },
          },
        ],
      };
    return {
      html,
      styles: [".np-post-terms{--test:1}"],
      cacheTags: [],
      bindingValues:
        block.type === "core/query"
          ? [
              { blockId: "loop", contentId: 11, termId: null, values: { prefix: "循环甲绑定" } },
              { blockId: "loop", contentId: 12, termId: null, values: { prefix: "循环乙绑定" } },
            ]
          : block.bindings?.prefix
            ? [
                {
                  blockId: "other",
                  contentId: context.contentId ?? null,
                  termId: null,
                  values: { prefix: "错误区块" },
                },
                {
                  blockId: block.id ?? null,
                  contentId: 999,
                  termId: null,
                  values: { prefix: "错误文章" },
                },
                {
                  blockId: block.id ?? null,
                  contentId: context.contentId ?? null,
                  termId: null,
                  values: { prefix: `<strong>${boundText}</strong>` },
                },
              ]
            : [],
    };
  });
  const definitions: BlockDefinition[] = [
    ...CORE_BLOCKS.map((item) => (item === core ? definition : item)),
    {
      name: "core/query",
      title: "Query",
      category: "theme",
      icon: "list",
      attributes: {},
      content: { kind: "blocks" },
    },
    {
      name: "core/post-template",
      title: "Template",
      category: "theme",
      icon: "posts",
      attributes: {},
      content: { kind: "blocks" },
      parent: ["core/query"],
    },
  ];
  const canvas = createCanvas(mount, {
    definitions,
    tree: {
      v: 1,
      blocks: [
        {
          id: "terms",
          type: "core/post-terms",
          name: "自定义名称",
          attrs: { term: "category", className: "retained" },
        },
        { id: "after", type: "core/paragraph", attrs: { text: "后文" } },
        {
          id: "query",
          type: "core/query",
          children: [
            {
              id: "template",
              type: "core/post-template",
              children: [{ id: "loop", type: "core/post-terms", attrs: { term: "category" } }],
            },
          ],
        },
        {
          id: "locked",
          type: "core/group",
          attrs: { templateLock: "all" },
          children: [{ id: "locked-terms", type: "core/post-terms", attrs: { term: "genre" } }],
        },
        {
          id: "term-query",
          type: "core/terms-query",
          children: [
            {
              id: "term-template",
              type: "core/term-template",
              children: [
                {
                  id: "term-loop",
                  type: "core/post-terms",
                  bindings: { prefix: { source: "core/term", args: { key: "name" } } },
                },
              ],
            },
          ],
        },
      ],
    },
    plugins: {
      preview: {
        render: preview,
        getContext: () => context,
        subscribe: (listener) => {
          listeners.add(listener);
          return () => {
            listeners.delete(listener);
          };
        },
      },
      modules: createModuleRegistry(),
      host: {
        apiBase: "/api/post-terms-test",
        csrf: { header: "X", token: "t" },
        locale: "zh-CN",
        user: { id: 1, name: "作者", capabilities: [] },
        contentId: 3,
        contentType: "post",
      },
    },
  });
  const view = canvas.view,
    store = createStore(canvas, null),
    dispatch = view.props.dispatchTransaction!;
  view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(view, tr);
      store.notify(tr);
    },
  });
  const found = (id = "terms") => findById(view.state.doc, id)!;
  const root = (id = "terms") => view.nodeDOM(found(id).pos) as HTMLElement;
  const select = (id = "terms") =>
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)));
  const patch = (name: string, value: unknown, id = "terms") =>
    view.dispatch(
      view.state.tr.setNodeAttribute(found(id).pos, name, value).setMeta("addToHistory", false),
    );
  const flush = async (ms = 0) => {
    await act(() => new Promise((resolve) => setTimeout(resolve, ms)));
  };
  const refresh = () => {
    context = { ...context, contentVersion: (context.contentVersion ?? 0) + 1 };
    listeners.forEach((listener) => listener());
  };
  const inline = (attribute: "prefix" | "suffix", id = "terms") =>
    quoteInlineView(root(id).querySelector(`.np-post-terms__${attribute}`)!)!;
  const key = (attribute: "prefix" | "suffix", shiftKey = false, id = "terms") =>
    inline(attribute, id).dom.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Enter", shiftKey, bubbles: true, cancelable: true }),
    );
  const showPanel = async () => {
    await act(() =>
      render(<BlockPanel store={store} variant="sidebar" announce={() => {}} />, sidebar),
    );
    await flush();
  };
  try {
    await flush();
    expect(fetcher).toHaveBeenCalledTimes(1);
    expect(root().querySelectorAll("a[rel=tag]")).toHaveLength(2);
    expect(root().querySelector("style")?.textContent).toContain("--test");
    select("after");
    expect((root().querySelector(".np-post-terms__prefix") as HTMLElement).hidden).toBe(true);
    select();
    await showPanel();
    expect(sidebar.textContent).toContain("自定义名称");
    expect(sidebar.textContent).toContain("Categories");
    await act(async () => render(<BlockTools store={store} container={mount} fixed announce={() => {}} />, toolbar));
    expect(toolbar.querySelector(".npe-wbt__switcher button, button.npe-wbt__switcher-static")?.getAttribute("aria-label")).toContain("Categories");
    const separatorInput = sidebar.querySelector<HTMLInputElement>(`#npe-terms-separator`)!;
    expect(separatorInput.type).toBe("text");
    expect(separatorInput.closest("details")?.querySelector("summary")?.textContent).toContain(
      __("QueryPanel.Advanced"),
    );
    expect(sidebar.querySelector('[role="tablist"]')).toBeNull();
    expect((root().querySelector(".np-post-terms__prefix") as HTMLElement).hidden).toBe(false);
    const savedInline = inline("prefix"),
      initialCalls = preview.mock.calls.filter(([block]) => block.id === "terms").length;
    savedInline.dispatch(savedInline.state.tr.insertText("前缀 "));
    patch("separator", " | ");
    context = {
      ...context,
      draft: { title: "临时标题", excerpt: null, fields: {}, body: canvas.getTree() },
    };
    listeners.forEach((listener) => listener());
    await flush(330);
    expect(preview.mock.calls.filter(([block]) => block.id === "terms").length).toBe(initialCalls);
    expect(inline("prefix")).toBe(savedInline);
    expect(root().querySelector(".np-post-terms__separator")?.textContent).toBe(" | ");
    savedInline.dispatch(
      savedInline.state.tr.addMark(0, 2, savedInline.state.schema.marks.strong!.create()),
    );
    savedInline.dispatch(
      savedInline.state.tr.addMark(
        0,
        2,
        savedInline.state.schema.marks.link!.create({ href: "/prefix" }),
      ),
    );
    expect(found().node.attrs.prefix).toContain("<strong>");
    expect(found().node.attrs.prefix).toContain('href="/prefix"');
    expect(savedInline.state.schema.marks.underline).toBeUndefined();
    expect(savedInline.state.schema.nodes.footnote).toBeUndefined();
    expect(savedInline.state.schema.nodes.inlineMath).toBeUndefined();
    const image = savedInline.state.schema.nodes.inlineImage;
    expect(image).toBeDefined();
    savedInline.dispatch(
      savedInline.state.tr.insert(
        savedInline.state.doc.content.size,
        image!.create({ src: "/inline.png", alt: "小图" }),
      ),
    );
    expect(found().node.attrs.prefix).toContain("inline.png");
    key("prefix");
    expect(found().node.attrs.prefix).toContain("<br>");
    const suffix = inline("suffix");
    suffix.dispatch(suffix.state.tr.insertText(" 后缀"));
    suffix.dispatch(
      suffix.state.tr.setSelection(
        TextSelection.create(suffix.state.doc, suffix.state.doc.content.size),
      ),
    );
    key("suffix", true);
    expect(found().node.attrs.suffix).toContain("<br>");
    const count = view.state.doc.childCount;
    key("suffix");
    expect(view.state.doc.childCount).toBe(count + 1);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.childCount).toBe(count);
    expect(redo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.childCount).toBe(count + 1);
    select();
    await showPanel();
    const beforeVariation = undoDepth(view.state);
    await act(() =>
      sidebar.querySelector<HTMLButtonElement>('button[aria-label="Genres"]')!.click(),
    );
    await flush(330);
    expect(found().node.attrs.term).toBe("genre");
    expect(undoDepth(view.state)).toBe(beforeVariation + 1);
    expect(found().node.attrs.prefix).toContain("inline.png");
    expect(found().node.attrs.separator).toBe(" | ");
    expect(found().node.attrs.className).toBe("retained");
    expect(root().querySelector(".np-post-terms__prefix")).toBe(savedInline.dom);
    const link = root().querySelector<HTMLAnchorElement>(".npe-post-terms__items a")!;
    expect(link.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }))).toBe(
      false,
    );
    expect(JSON.stringify(canvas.getTree())).not.toContain("关联分类");
    const exported = document.createElement("div");
    exported.append(
      DOMSerializer.fromSchema(view.state.schema).serializeFragment(view.state.doc.content),
    );
    expect(exported.textContent).not.toContain("关联分类");
    patch("className", "is-style-pill");
    expect(root().classList.contains("is-style-pill")).toBe(true);
    expect(root("loop").textContent).toContain("循环甲");
    view.dispatch(view.state.tr.setMeta(queryPreviewKey, { pos: found("query").pos, index: 1 }));
    await flush(330);
    expect(root("loop").textContent).toContain("循环乙");
    expect(root("loop").textContent).not.toContain("关联分类");
    empty = true;
    refresh();
    await flush(330);
    expect(root().textContent).toContain(__("PostTerms.NoCategories"));
    fail = true;
    refresh();
    await flush(330);
    expect(root().querySelector("button")?.textContent).toBe(__("Preview.Retry"));
    fail = false;
    empty = false;
    root().querySelector<HTMLButtonElement>("button")!.click();
    await flush();
    expect(root().textContent).toContain("关联分类");
    patch("term", "tag");
    await flush(330);
    expect(pending).toBeDefined();
    patch("term", "genre");
    await flush(330);
    pending!({ html: markup("迟到标签"), styles: [], cacheTags: [] });
    await flush();
    expect(root().textContent).not.toContain("迟到标签");
    select();
    patch(BINDINGS_ATTR, { prefix: { source: "test", args: {} } });
    const prefixBefore = found().node.attrs.prefix;
    inline("prefix").dispatch(inline("prefix").state.tr.insertText("禁止"));
    expect(found().node.attrs.prefix).toBe(prefixBefore);
    await flush(330);
    expect(inline("prefix").state.doc.textContent).toBe("运行时前缀");
    expect(root().querySelector(".np-post-terms__prefix strong")).not.toBeNull();
    expect(found().node.attrs.prefix).toBe(prefixBefore);
    expect(
      preview.mock.calls.filter(([block]) => block.id === "terms").at(-1)?.[0].bindings?.prefix
        ?.source,
    ).toBe("test");
    // 已解析前缀只读；另一个字段仍可编辑，字段草稿改变时重新解析。
    inline("suffix").dispatch(inline("suffix").state.tr.insertText("可编辑后缀"));
    expect(found().node.attrs.suffix).toContain("可编辑后缀");
    empty = true;
    context = {
      ...context,
      draft: { title: "绑定草稿", excerpt: null, fields: { boundText: "草稿字段绑定" } },
    };
    listeners.forEach((listener) => listener());
    await flush(330);
    expect(inline("prefix").state.doc.textContent).toBe("草稿字段绑定");
    expect(root().querySelector(".npe-post-terms__items a")).toBeNull();
    expect(found().node.attrs.prefix).toBe(prefixBefore);
    expect(JSON.stringify(canvas.getTree())).not.toContain("草稿字段绑定");
    patch(BINDINGS_ATTR, { prefix: { source: "test", args: {} } }, "loop");
    await flush(330);
    expect(inline("prefix", "loop").state.doc.textContent).toBe("循环乙绑定");
    view.dispatch(view.state.tr.setMeta(queryPreviewKey, { pos: found("query").pos, index: 0 }));
    await flush(330);
    expect(inline("prefix", "loop").state.doc.textContent).toBe("循环甲绑定");
    expect(found("loop").node.attrs.prefix).toBe("");
    expect(inline("prefix", "term-loop").state.doc.textContent).toBe("术语甲绑定");
    view.dispatch(
      view.state.tr.setMeta(queryPreviewKey, { pos: found("term-query").pos, index: 1 }),
    );
    await flush(330);
    expect(inline("prefix", "term-loop").state.doc.textContent).toBe("术语乙绑定");
    expect(found("term-loop").node.attrs.prefix).toBe("");
    empty = false;
    patch(BINDINGS_ATTR, null);
    view.setProps({ editable: () => false });
    inline("suffix").dispatch(inline("suffix").state.tr.insertText("禁止"));
    expect(found().node.attrs.suffix).not.toContain("禁止");
    view.setProps({ editable: () => true });
    select("locked-terms");
    const lockedCount = found("locked").node.childCount;
    key("suffix", false, "locked-terms");
    expect(found("locked").node.childCount).toBe(lockedCount);
    select();
    patch("prefix", "");
    patch("suffix", "");
    select("after");
    expect((root().querySelector(".np-post-terms__suffix") as HTMLElement).hidden).toBe(true);
    context = { contentId: null, contentType: null };
    listeners.forEach((listener) => listener());
    expect(root().textContent).toContain("Genres");
    patch(BINDINGS_ATTR, { prefix: { source: "core/site", args: { key: "name" } } });
    await flush(330);
    expect(inline("prefix").state.doc.textContent).toBe("运行时前缀");
    expect(found().node.attrs.prefix).toBe("");
    expect(JSON.stringify(canvas.getTree())).not.toContain("运行时前缀");
    view.dispatch(closeHistory(view.state.tr));
  } finally {
    render(null, sidebar);
    render(null, toolbar);
    canvas.destroy();
    mount.remove();
    sidebar.remove();
    toolbar.remove();
    vi.unstubAllGlobals();
  }
}, 10000);

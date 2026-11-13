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
import { PostTextPort, type PostTextState } from "../post-text";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";
import { blockTarget, transformBlock, transformOptions } from "./blocks";
import { recreatePostAuthor } from "./author-recreate";
import { blockOf } from "../serialize/json";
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
  let context: PreviewContext = { contentId: 3, contentType: "post", contentVersion: 1, draft: { title: "实际文章标题", excerpt: null, fields: {}, authorId: 1 } };
  const listeners = new Set<() => void>();
  let fail = false,
    empty = false,
    pending: ((value: { html: string; styles: string[]; cacheTags: string[] }) => void) | undefined;
  const markup = (name: string) =>
    `<div class="np-post-terms"><a rel="tag" href="/terms/one">${name}</a><span>, </span><a rel="tag" href="/terms/two">第二项</a></div>`;
  let foreignLeaf = false;
  let postState: PostTextState = { contentId: 3, contentType: "post", title: "实际文章标题", excerpt: "", editableTitle: true, editableExcerpt: true };
  const postWrites = vi.fn((field: "title" | "excerpt", value: string) => {
    postState = { ...postState, [field]: value }; postText.notify();
  });
  const postText = new PostTextPort("owned-draft", () => postState, postWrites);
  const leafMarkup = (title: string, id = foreignLeaf ? 999 : postState.contentId ?? 3) => `<h2 class="np-post-title" data-np-post-id="${id}" data-np-post-type="post"><a href="/post">${title}</a></h2><div class="np-post-excerpt" data-np-post-id="${id}" data-np-post-type="post" data-np-excerpt-source="自动摘要初值"><p class="np-post-excerpt__excerpt">正文摘要</p><p class="np-post-excerpt__more"><a class="np-post-excerpt__more-link" href="/post">更多</a></p></div><div class="np-post-author"><div class="np-post-author__avatar"><svg width="0" height="0"><defs><filter id="np-duotone-server" onload="unexpected()"><feComponentTransfer><feFuncR type="table" tableValues="0 1"/><feFuncG type="table" tableValues="0 1"/><feFuncB type="table" tableValues="0 1"/><feFuncA type="table" tableValues="1 1"/></feComponentTransfer></filter></defs></svg><img src="/avatar.png" width="48" height="48" style="filter:url(#np-duotone-server)"></div><div class="np-post-author__content"><p class="np-post-author__byline">服务端署名</p><p class="np-post-author__name"><a href="/author">真实作者</a></p><p class="np-post-author__bio">作者简介</p></div></div>`;
  const authorMarkup = (name: string) => `<div class="np-post-author-name"><a class="np-post-author-name__link" href="#author-pseudo-link">${name}</a></div>`;
  const preview = vi.fn(async (block: Block): Promise<PreviewResult> => {
    if (fail) throw new Error("offline");
    if (block.type === "core/post-author-name") return { html: authorMarkup(context.draft?.authorId === 2 ? "草稿新作者" : "独立真实作者"), cacheTags: [] };
    if (["core/post-title", "core/post-excerpt", "core/post-author"].includes(block.type)) return { html: leafMarkup("实际文章标题").replace("自动摘要初值", String(context.draft?.body?.blocks[0]?.attrs?.text ?? "自动摘要初值")), cacheTags: [] };
    if (block.attrs?.term === "tag")
      return new Promise<{ html: string; styles: string[]; cacheTags: string[] }>((resolve) => {
        pending = resolve;
      });
    const html =
      block.type === "core/query"
        ? `<div class="np-post-template"><li class="post-11">${markup("循环甲")}${leafMarkup("循环标题甲", 11)}${authorMarkup("循环作者甲")}</li><li class="post-12">${markup("循环乙")}${leafMarkup("循环标题乙", 12)}${authorMarkup("循环作者乙")}</li></div>`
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
    postText,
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
        { id: "leaf-title", type: "core/post-title", attrs: { level: 0, levelOptions: [0, 2, 4], isLink: true } },
        { id: "leaf-title-copy", type: "core/post-title" },
        { id: "leaf-excerpt", type: "core/post-excerpt", attrs: { length: 120 } },
        { id: "leaf-author-name", type: "core/post-author-name" },
        { id: "restricted-author-parent", type: "core/quote", attrs: { allowedBlocks: ["core/post-author"] }, children: [{ id: "restricted-author", type: "core/post-author" }] },
        { id: "leaf-author", type: "core/post-author", name: "保留作者名称", attrs: { showAvatar: true, byline: "<strong>撰写</strong>" } },
        {
          id: "query",
          type: "core/query",
          children: [
            {
              id: "template",
              type: "core/post-template",
              children: [{ id: "loop", type: "core/post-terms", attrs: { term: "category" } },
                { id: "loop-title", type: "core/post-title" },
                { id: "loop-excerpt", type: "core/post-excerpt" },
                { id: "loop-author-name", type: "core/post-author-name" }],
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
    await postContentScenario();
    // 同一画布覆盖原生文章叶：真实预览、专用面板、内联历史、循环及失败占位。
    expect(root("leaf-title").querySelector("p a .npe-post-leaf__entity")?.textContent).toBe("实际文章标题");
    // 真实宿主端口、父历史和多个文章叶共享字段，草稿文字不进入正文。
    const entity = (id: string) => quoteInlineView(root(id).querySelector(".npe-post-leaf__entity")!)!;
    const titleEditor = entity("leaf-title");
    const copyEditor = entity("leaf-title-copy");
    const replaceEntity = (editor: typeof titleEditor, text: string) => editor.dispatch(editor.state.tr.insertText(text, 0, editor.state.doc.content.size));
    expect(Object.keys(titleEditor.state.schema.marks)).toEqual([]);
    expect(titleEditor.state.schema.nodes.inlineImage).toBeUndefined();
    expect(titleEditor.state.schema.nodes.inlineMath).toBeUndefined();
    expect(titleEditor.dom.dispatchEvent(new MouseEvent("mousedown", { button: 0, bubbles: true, cancelable: true }))).toBe(true);
    titleEditor.dom.dispatchEvent(new FocusEvent("focus", { bubbles: false }));
    expect(view.state.selection instanceof NodeSelection && view.state.selection.node.attrs.id).toBe("leaf-title");
    view.dispatch(closeHistory(view.state.tr));
    replaceEntity(titleEditor, "<b>纯文本标题</b>");
    expect(postState.title).toBe("<b>纯文本标题</b>");
    expect(copyEditor.state.doc.textContent).toBe("<b>纯文本标题</b>");
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(postState.title).toBe("实际文章标题");
    expect(redo(view.state, view.dispatch)).toBe(true);
    expect(postState.title).toBe("<b>纯文本标题</b>");
    undo(view.state, view.dispatch);
    // 服务端回包替换显示结构后恢复真实焦点和 PM 选区，IME 中则延后应用。
    titleEditor.focus();
    titleEditor.dispatch(titleEditor.state.tr.setSelection(TextSelection.create(titleEditor.state.doc, 1, 3)));
    refresh(); await flush(330);
    expect(document.activeElement).toBe(titleEditor.dom);
    expect(titleEditor.state.selection.from).toBe(1); expect(titleEditor.state.selection.to).toBe(3);
    const paste = { clipboardData: { getData: (kind: string) => kind === "text/plain" ? "粘贴纯文本" : '<strong>错误富文本</strong><img src="/x">' } } as unknown as ClipboardEvent;
    titleEditor.dispatch(titleEditor.state.tr.setSelection(TextSelection.create(titleEditor.state.doc, 0, titleEditor.state.doc.content.size)));
    titleEditor.someProp("handlePaste", handler => handler(titleEditor, paste, null as never));
    expect(postState.title).toBe("粘贴纯文本");
    expect(titleEditor.dom.querySelector("strong,img")).toBeNull();
    undo(view.state, view.dispatch);
    titleEditor.dom.dispatchEvent(new CompositionEvent("compositionstart", { bubbles: true }));
    replaceEntity(titleEditor, "输入法提交");
    expect(postState.title).toBe("实际文章标题");
    refresh(); await flush(330);
    expect(document.activeElement).toBe(titleEditor.dom);
    expect(titleEditor.state.doc.textContent).toBe("输入法提交");
    titleEditor.dom.dispatchEvent(new CompositionEvent("compositionend", { bubbles: true }));
    await flush(70);
    expect(document.activeElement).toBe(titleEditor.dom);
    expect(postState.title).toBe("输入法提交");
    undo(view.state, view.dispatch);
    await flush(550);
    select("leaf-title");
    titleEditor.dispatch(titleEditor.state.tr.setSelection(TextSelection.create(titleEditor.state.doc, titleEditor.state.doc.content.size)));
    expect(titleEditor.composing).toBe(false);
    expect(titleEditor.editable).toBe(true);
    expect(titleEditor.state.selection.to).toBe(titleEditor.state.doc.content.size);
    const beforeTitleEnter = view.state.doc.childCount;
    titleEditor.dom.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true }));
    expect(view.state.doc.childCount).toBe(beforeTitleEnter + 1);
    expect(view.state.selection instanceof TextSelection).toBe(true);
    undo(view.state, view.dispatch); expect(view.state.doc.childCount).toBe(beforeTitleEnter);
    select("leaf-excerpt");
    const excerptEditor = entity("leaf-excerpt");
    expect(excerptEditor.state.doc.textContent).toBe("自动摘要初值");
    expect(postState.excerpt).toBe("");
    context = { ...context, draft: { ...context.draft!, body: { v: 1, blocks: [{ id: "draft-paragraph", type: "core/paragraph", attrs: { text: "正文更新后的自动摘要" } }] } } };
    listeners.forEach(listener => listener()); await flush(330);
    expect(excerptEditor.state.doc.textContent).toBe("正文更新后的自动摘要");
    expect(postState.excerpt).toBe("");
    view.dispatch(closeHistory(view.state.tr));
    replaceEntity(excerptEditor, "手写摘要");
    expect(postState.excerpt).toBe("手写摘要");
    expect(found("leaf-excerpt").node.attrs.excerpt).toBeUndefined();
    undo(view.state, view.dispatch); expect(postState.excerpt).toBe("");
    redo(view.state, view.dispatch); expect(postState.excerpt).toBe("手写摘要");
    postState = { ...postState, excerpt: "<strong>原始摘要</strong>" }; postText.notify();
    expect(excerptEditor.state.doc.textContent).toBe("原始摘要");
    view.dispatch(closeHistory(view.state.tr));
    replaceEntity(excerptEditor, "字面 <b>文字</b> & 符号");
    expect(postState.excerpt).toBe("字面 &lt;b&gt;文字&lt;/b&gt; &amp; 符号");
    expect(excerptEditor.state.doc.textContent).toBe("字面 <b>文字</b> & 符号");
    undo(view.state, view.dispatch); expect(postState.excerpt).toBe("<strong>原始摘要</strong>");
    expect(excerptEditor.state.doc.textContent).toBe("原始摘要");
    select("after");
    expect(root("leaf-excerpt").textContent).toContain("正文摘要");
    expect(root("leaf-excerpt").querySelector<HTMLElement>(".npe-post-leaf__entity")?.hidden).toBe(true);
    // 外部实体身份、原生查询及只读宿主都不能写拥有的草稿，属性槽保持独立。
    const beforeReadonly = postWrites.mock.calls.length;
    expect(root("loop-title").querySelector(".npe-post-leaf__entity")).toBeNull();
    expect(root("loop-excerpt").querySelector<HTMLElement>(".npe-post-leaf__inline")?.hidden).toBe(false);
    select("loop-excerpt");
    const loopMore = quoteInlineView(root("loop-excerpt").querySelector(".npe-post-leaf__inline")!)!;
    loopMore.dispatch(loopMore.state.tr.insertText("循环更多"));
    expect(found("loop-excerpt").node.attrs.moreText).toBe("循环更多");
    foreignLeaf = true; refresh(); await flush(330);
    replaceEntity(titleEditor, "外部文章禁止");
    expect(postWrites.mock.calls.length).toBe(beforeReadonly);
    foreignLeaf = false; refresh(); await flush(330);
    view.setProps({ editable: () => false });
    replaceEntity(titleEditor, "只读禁止");
    expect(postWrites.mock.calls.length).toBe(beforeReadonly);
    view.setProps({ editable: () => true });
    patch(BINDINGS_ATTR, { title: { source: "unknown", args: {} } }, "leaf-title");
    replaceEntity(titleEditor, "未知绑定禁止");
    expect(postWrites.mock.calls.length).toBe(beforeReadonly);
    patch(BINDINGS_ATTR, null, "leaf-title");
    const copy = found("leaf-title-copy");
    view.dispatch(view.state.tr.delete(copy.pos, copy.pos + copy.node.nodeSize));
    expect(copyEditor.isDestroyed).toBe(true);
    expect(JSON.stringify(canvas.getTree())).not.toContain("输入法提交");
    expect(JSON.stringify(canvas.getTree())).not.toContain("原始摘要");
    expect(found("leaf-title").node.attrs.title).toBeUndefined();
    const leafLink = root("leaf-title").querySelector("a")!;
    expect(leafLink.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }))).toBe(false);
    expect(found("leaf-excerpt").node.attrs.excerptLength).toBeNull();
    select("leaf-excerpt"); await showPanel();
    expect(sidebar.textContent).toContain(__("PostLeafSettings.LegacyExcerpt").split("%s")[0]);
    expect(sidebar.querySelector('[id$="-moreText"]')).toBeNull();
    const settingsTab = sidebar.querySelector<HTMLButtonElement>('[role="tab"][id$="-tab-settings"]')!;
    const stylesTab = sidebar.querySelector<HTMLButtonElement>('[role="tab"][id$="-tab-styles"]')!;
    expect(settingsTab.getAttribute("aria-selected")).toBe("true");
    await act(() => stylesTab.click());
    expect(stylesTab.getAttribute("aria-selected")).toBe("true");
    expect(sidebar.querySelector('[id$="-excerptLength"]')).toBeNull();
    expect(sidebar.querySelector('[role="tabpanel"]')?.textContent).toContain(__("BlockPanel.Typography"));
    await act(() => settingsTab.click());
    const wrap = () => sidebar.querySelector<HTMLInputElement>('[id$="-showMoreOnNewLine"]')!;
    const length = () => sidebar.querySelector<HTMLInputElement>('[id$="-excerptLength"]')!;
    const range = () => sidebar.querySelector<HTMLInputElement>('[id$="-excerptLength-range"]')!;
    expect([...sidebar.querySelectorAll('[id$="-showMoreOnNewLine"],[id$="-excerptLength-range"],[id$="-excerptLength"]')])
      .toEqual([wrap(), range(), length()]);
    expect([range().min, range().max, length().min, length().max]).toEqual(["10", "100", "10", "100"]);
    const settingsMenu = () => sidebar.querySelector<HTMLButtonElement>(".npe-query__heading button")!;
    const menuItem = (label: string) => Array.from(document.body.querySelectorAll<HTMLButtonElement>(".npe-c-menu__item")).find(button => button.textContent?.includes(label))!;
    const maxWordsItem = () => menuItem(__("PostLeafSettings.MaxWords"));
    const wrapItem = () => menuItem(__("PostLeafSettings.NewLine"));
    const resetAllItem = () => menuItem(__("GallerySettings.ResetAll"));
    await act(() => settingsMenu().click());
    expect(maxWordsItem().getAttribute("aria-disabled")).toBe("true");
    expect(maxWordsItem().disabled).toBe(false);
    expect(wrapItem().getAttribute("aria-disabled")).toBe("true");
    expect(resetAllItem().getAttribute("aria-disabled")).toBe("true");
    await act(() => settingsMenu().click());
    await act(() => wrap().click());
    await act(() => settingsMenu().click());
    await act(() => resetAllItem().click());
    expect(found("leaf-excerpt").node.attrs).toMatchObject({ showMoreOnNewLine: true, excerptLength: null, length: 120 });
    expect(sidebar.textContent).toContain(__("PostLeafSettings.LegacyExcerpt").split("%s")[0]);
    await act(() => wrap().click());
    length().value = "32"; await act(() => { length().dispatchEvent(new Event("input", { bubbles: true })); });
    expect(found("leaf-excerpt").node.attrs.excerptLength).toBe(32);
    range().value = "41"; await act(() => { range().dispatchEvent(new Event("input", { bubbles: true })); });
    expect(found("leaf-excerpt").node.attrs.excerptLength).toBe(41);
    await act(() => settingsMenu().click());
    await act(() => maxWordsItem().click());
    expect(found("leaf-excerpt").node.attrs).toMatchObject({ excerptLength: 55, showMoreOnNewLine: false, length: 120 });
    expect([range().value, length().value, wrap().checked]).toEqual(["55", "55", false]);
    await act(() => { undo(view.state, view.dispatch); });
    expect(found("leaf-excerpt").node.attrs).toMatchObject({ excerptLength: 41, showMoreOnNewLine: false });
    await act(() => { patch(BINDINGS_ATTR, { excerptLength: { source: "unknown", args: {} } }, "leaf-excerpt"); });
    expect(range().disabled && length().disabled).toBe(true);
    await act(() => settingsMenu().click());
    expect(maxWordsItem().getAttribute("aria-disabled")).toBe("true");
    expect(resetAllItem().getAttribute("aria-disabled")).toBeNull();
    await act(() => resetAllItem().click());
    expect(found("leaf-excerpt").node.attrs).toMatchObject({ excerptLength: 41, showMoreOnNewLine: true });
    await act(() => settingsMenu().click());
    expect(resetAllItem().getAttribute("aria-disabled")).toBe("true");
    await act(() => settingsMenu().click());
    await act(() => { patch(BINDINGS_ATTR, null, "leaf-excerpt"); });
    const more = quoteInlineView(root("leaf-excerpt").querySelector(".npe-post-leaf__inline")!)!;
    expect(more.state.schema.marks.link).toBeUndefined();
    more.dispatch(more.state.tr.insertText("继续阅读"));
    expect(found("leaf-excerpt").node.attrs.moreText).toBe("继续阅读");
    expect(quoteInlineView(root("leaf-excerpt").querySelector(".npe-post-leaf__inline")!)).toBe(more);
    select("leaf-author"); await showPanel();
    expect(sidebar.querySelector('[id$="-showAvatar"]')).not.toBeNull();
    expect(sidebar.querySelector('[id$="-byline"]')).toBeNull();
    expect(sidebar.querySelector('[id$="-avatarSize"]')?.tagName).toBe("SELECT");
    const avatar = () => root("leaf-author").querySelector<HTMLImageElement>(".np-post-author__avatar img")!;
    const filters = () => root("leaf-author").querySelectorAll(".np-post-author__avatar filter");
    expect(avatar().style.filter).toContain("#np-duotone-server");
    expect(filters()).toHaveLength(1);
    expect(filters()[0]?.hasAttribute("onload")).toBe(false);
    patch("duotone", ["#112233", "#eeddcc"], "leaf-author"); await flush(330);
    expect(avatar().style.filter).toContain("#np-duotone-");
    expect(avatar().style.filter).not.toContain("#np-duotone-server");
    expect(filters()).toHaveLength(1);
    patch("duotonePreset", "unset", "leaf-author");
    expect(avatar().style.filter).toBe("");
    expect(filters()).toHaveLength(0);
    expect(root("leaf-author").style.filter).toBe("");
    const byline = quoteInlineView(root("leaf-author").querySelector(".npe-post-leaf__inline")!)!;
    expect(byline.state.doc.textContent).toBe("撰写");
    view.dispatch(closeHistory(view.state.tr));
    byline.dispatch(byline.state.tr.insertText("作者："));
    expect(found("leaf-author").node.attrs.byline).toContain("作者：");
    undo(view.state, view.dispatch); expect(byline.state.doc.textContent).toBe("撰写");
    redo(view.state, view.dispatch); expect(byline.state.doc.textContent).toContain("作者：");
    patch(BINDINGS_ATTR, { byline: { source: "core/site", args: { key: "name" } } }, "leaf-author");
    const savedByline = found("leaf-author").node.attrs.byline;
    byline.dispatch(byline.state.tr.insertText("禁止")); expect(found("leaf-author").node.attrs.byline).toBe(savedByline);
    patch(BINDINGS_ATTR, null, "leaf-author");
    // 独立作者名称保持动态只读，未知绑定不能替换专用画布。
    select("leaf-author-name"); await showPanel();
    expect(root("leaf-author-name").textContent).toContain("独立真实作者");
    expect(root("leaf-author-name").querySelector(".npe-post-leaf__entity,.npe-post-leaf__inline,[contenteditable=true]")).toBeNull();
    expect(root("leaf-author-name").querySelector("a")!.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }))).toBe(false);
    expect(sidebar.querySelector('[id$="-linkTarget"]')).toBeNull();
    expect(sidebar.querySelector('[id$="-showAvatar"],[id$="-avatarSize"],[id$="-showBio"],[id$="-byline"],[id$="-rel"]')).toBeNull();
    const linkToggle = () => sidebar.querySelector<HTMLButtonElement>('[id$="-isLink"]')!;
    await act(() => linkToggle().click());
    expect(found("leaf-author-name").node.attrs.isLink).toBe(true);
    const targetToggle = () => sidebar.querySelector<HTMLButtonElement>('[id$="-linkTarget"]')!;
    await act(() => targetToggle().click());
    expect(found("leaf-author-name").node.attrs.linkTarget).toBe("_blank");
    await act(() => settingsMenu().click());
    expect(document.body.querySelectorAll(".npe-c-menu__item")).toHaveLength(3);
    await act(() => menuItem(__("Avatar.OpenNewTab")).click());
    expect(found("leaf-author-name").node.attrs.linkTarget).toBe("_self");
    expect(targetToggle()).not.toBeNull();
    await act(() => settingsMenu().click());
    await act(() => menuItem(__("GallerySettings.ResetAll")).click());
    expect(found("leaf-author-name").node.attrs.isLink).toBe(false);
    expect(found("leaf-author-name").node.attrs.linkTarget).toBe("_self");
    await act(() => linkToggle().click());
    expect(targetToggle()).not.toBeNull();
    view.setProps({ editable: () => false }); await showPanel();
    expect(linkToggle().disabled).toBe(true);
    view.setProps({ editable: () => true });
    patch(BINDINGS_ATTR, { isLink: { source: "unknown", args: {} } }, "leaf-author-name"); await showPanel(); await flush(330);
    expect(linkToggle().disabled).toBe(true);
    expect(root("leaf-author-name").classList.contains("npe-post-leaf")).toBe(true);
    patch(BINDINGS_ATTR, null, "leaf-author-name");
    const versionBeforeAuthor = context.contentVersion;
    context = { ...context, draft: { ...context.draft!, authorId: 2 } };
    listeners.forEach(listener => listener()); await flush(330);
    expect(context.contentVersion).toBe(versionBeforeAuthor);
    expect(root("leaf-author-name").textContent).toContain("草稿新作者");
    expect(JSON.stringify(canvas.getTree())).not.toContain("草稿新作者");
    await act(async () => render(<BlockTools store={store} container={mount} fixed announce={() => {}} />, toolbar));
    const alignButton = toolbar.querySelector<HTMLButtonElement>(`button[aria-label="${__("BlockTools.AlignText")}"]`)!;
    expect(alignButton).not.toBeNull();
    await act(() => alignButton.click());
    await act(() => menuItem(__("BlockTools.AlignTextCenter")).click());
    expect(found("leaf-author-name").node.attrs.textAlign).toBe("center");
    expect(root("leaf-author-name").style.textAlign).toBe("center");
    // 旧作者仅向原生两种原语转换；绑定、删除锁和父允许类型都守卫同一命令。
    select("leaf-author");
    const transformAuthor = (name: string, dispatch = false) => transformBlock(canvas.codec, name)(view.state, dispatch ? view.dispatch : undefined, view);
    expect(transformOptions(canvas.codec, blockTarget(view.state)!).map(item => item.name)).toEqual(["core/post-author-name", "core/post-author-biography"]);
    patch("textAlign", "right", "leaf-author"); patch("isLink", true, "leaf-author"); patch("linkTarget", "_blank", "leaf-author");
    patch("lock", { move: true }, "leaf-author");
    view.dispatch(closeHistory(view.state.tr));
    // 推荐组合一次替换，整树的身份、属性与历史完整恢复。
    patch("showBio", true, "leaf-author");
    const originalAuthor = found("leaf-author").node;
    const originalAuthorDoc = view.state.doc;
    const authorPos = found("leaf-author").pos;
    const recreationDepth = undoDepth(view.state);
    expect(recreatePostAuthor(canvas.codec)(view.state, view.dispatch, view)).toBe(true);
    expect(undoDepth(view.state)).toBe(recreationDepth + 1);
    const recreatedAuthor = blockOf(canvas.codec, view.state.doc.nodeAt(authorPos)!);
    expect(recreatedAuthor.type).toBe("core/group");
    expect(recreatedAuthor.id).not.toBe("leaf-author");
    expect(recreatedAuthor.name).toBe("保留作者名称");
    expect(recreatedAuthor.attrs).toMatchObject({ lock: { move: true }, customBlockGap: "1em", layout: { type: "flex", flexWrap: "nowrap", verticalAlignment: "top" } });
    expect(recreatedAuthor.attrs?.duotone).toBeUndefined();
    expect(recreatedAuthor.children?.map(child => child.type)).toEqual(["core/avatar", "core/group"]);
    expect(recreatedAuthor.children?.[0]?.attrs).toMatchObject({ size: 48, borderRadius: "0px", duotone: ["#112233", "#eeddcc"] });
    const authorText = recreatedAuthor.children?.[1];
    expect(authorText?.attrs).toMatchObject({ customBlockGap: "0", flexItem: { selfStretch: "fill", flexSize: null } });
    expect(authorText?.children?.map(child => child.type)).toEqual(["core/paragraph", "core/post-author-name", "core/post-author-biography"]);
    expect(authorText?.children?.[0]?.attrs).toMatchObject({ customFontSize: "0.5em", align: "right" });
    expect(authorText?.children?.[1]?.attrs).toMatchObject({ isLink: true, linkTarget: "_blank", customFontSize: "1em", textAlign: "right" });
    expect(authorText?.children?.[2]?.attrs).toMatchObject({ customFontSize: "0.7em", textAlign: "right" });
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.eq(originalAuthorDoc)).toBe(true);
    expect(found("leaf-author").node.eq(originalAuthor)).toBe(true);
    expect(redo(view.state, view.dispatch)).toBe(true);
    expect(blockOf(canvas.codec, view.state.doc.nodeAt(authorPos)!)).toEqual(recreatedAuthor);
    undo(view.state, view.dispatch);
    select("leaf-author");
    const noAvatarCodec = { ...canvas.codec, definitions: new Map([...canvas.codec.definitions].filter(([name]) => !["core/avatar", "core/post-author-biography"].includes(name))) };
    expect(recreatePostAuthor(noAvatarCodec)(view.state, view.dispatch, view)).toBe(true);
    const filteredAuthor = blockOf(canvas.codec, view.state.doc.nodeAt(authorPos)!);
    expect(filteredAuthor.children?.map(child => child.type)).toEqual(["core/group"]);
    expect(filteredAuthor.children?.[0]?.children?.map(child => child.type)).toEqual(["core/paragraph", "core/post-author-name"]);
    undo(view.state, view.dispatch);
    select("leaf-author");
    const beforeAuthorTransform = undoDepth(view.state);
    expect(transformAuthor("core/post-author-name", true)).toBe(true);
    expect(undoDepth(view.state)).toBe(beforeAuthorTransform + 1);
    expect(found("leaf-author").node.type.name).toBe("core_post_author_name");
    expect(found("leaf-author").node.attrs).toMatchObject({ id: "leaf-author", npName: "保留作者名称", textAlign: "right", lock: { move: true }, isLink: false, linkTarget: "_self" });
    expect(found("leaf-author").node.attrs.showAvatar).toBeUndefined();
    expect(transformOptions(canvas.codec, blockTarget(view.state)!)).toEqual([]);
    expect(transformAuthor("core/post-author")).toBe(false);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(found("leaf-author").node.attrs.showAvatar).toBe(true);
    expect(redo(view.state, view.dispatch)).toBe(true);
    expect(found("leaf-author").node.type.name).toBe("core_post_author_name");
    undo(view.state, view.dispatch);
    patch(BINDINGS_ATTR, { byline: { source: "unknown", args: {} } }, "leaf-author");
    expect(transformAuthor("core/post-author-name")).toBe(false);
    expect(recreatePostAuthor(canvas.codec)(view.state, undefined, view)).toBe(false);
    patch(BINDINGS_ATTR, null, "leaf-author"); patch("lock", { remove: true }, "leaf-author");
    expect(transformAuthor("core/post-author-name")).toBe(false);
    expect(recreatePostAuthor(canvas.codec)(view.state, undefined, view)).toBe(false);
    patch("lock", null, "leaf-author");
    view.setProps({ editable: () => false });
    expect(recreatePostAuthor(canvas.codec)(view.state, undefined, view)).toBe(false);
    expect(transformAuthor("core/post-author-name")).toBe(false);
    view.setProps({ editable: () => true });
    select("restricted-author");
    expect(recreatePostAuthor(canvas.codec)(view.state, undefined, view)).toBe(false);
    expect(transformOptions(canvas.codec, blockTarget(view.state)!)).toEqual([]);
    expect(transformAuthor("core/post-author-name")).toBe(false);
    select("leaf-author");
    expect(transformAuthor("core/post-author-biography", true)).toBe(true);
    expect(found("leaf-author").node.attrs.textAlign).toBe("right");
    undo(view.state, view.dispatch);
    select("leaf-title");
    await act(async () => render(<BlockTools store={store} container={mount} fixed announce={() => {}} />, toolbar));
    const levels = Array.from(toolbar.querySelectorAll<HTMLButtonElement>("button")).find(button => button.getAttribute("aria-label") === __("PostLeafSettings.Level"))!;
    expect(levels).toBeDefined(); await act(() => levels.click());
    expect(document.body.querySelector('[role="menu"]')?.textContent).toContain("H2"); expect(document.body.querySelector('[role="menu"]')?.textContent).toContain("H4"); expect(document.body.querySelector('[role="menu"]')?.textContent).not.toContain("H3");
    document.body.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    expect(root("loop-author-name").textContent).toContain("循环作者甲");
    expect(root("loop-author-name").querySelector(".npe-post-leaf__entity,.npe-post-leaf__inline")).toBeNull();
    expect(root("loop-title").textContent).toContain("循环标题甲");
    view.dispatch(view.state.tr.setMeta(queryPreviewKey, { pos: found("query").pos, index: 1 })); await flush(330);
    expect(root("loop-author-name").textContent).toContain("循环作者乙");
    expect(root("loop-title").textContent).toContain("循环标题乙");
    expect(root("loop-title").textContent).not.toContain("实际文章标题");
    view.dispatch(view.state.tr.setMeta(queryPreviewKey, { pos: found("query").pos, index: 0 }));
    fail = true; refresh(); await flush(330);
    expect(root("leaf-title").textContent).toContain(CORE_BLOCKS.find(item => item.name === "core/post-title")!.title);
    fail = false; refresh(); await flush(330);
    render(null, toolbar);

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
    savedInline.dom.dispatchEvent(new KeyboardEvent("keydown", { key: "Home", bubbles: true, cancelable: true }));
    expect(savedInline.state.selection.head).toBe(0);
    savedInline.dom.dispatchEvent(new KeyboardEvent("keydown", { key: "End", shiftKey: true, bubbles: true, cancelable: true }));
    expect(savedInline.state.selection.from).toBe(0);
    expect(savedInline.state.selection.to).toBe(savedInline.state.doc.content.size);
    savedInline.dom.dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true, cancelable: true }));
    expect(savedInline.state.selection.empty).toBe(true);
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
    // 同一端口在新建、首次获得 ID 后继续共享历史；无预览证明时暂不开放已有文章。
    postState = { ...postState, contentId: null, title: "新草稿", excerpt: "" };
    context = { contentId: null, contentType: "post" }; postText.notify();
    listeners.forEach((listener) => listener());
    const newTitle = entity("leaf-title");
    expect(newTitle.state.doc.textContent).toBe("新草稿");
    view.dispatch(closeHistory(view.state.tr)); replaceEntity(newTitle, "首次保存前");
    expect(postState.title).toBe("首次保存前");
    postState = { ...postState, contentId: 30 };
    context = { contentId: 30, contentType: "post" }; postText.notify();
    listeners.forEach((listener) => listener()); await flush(330);
    expect(entity("leaf-title").state.doc.textContent).toBe("首次保存前");
    undo(view.state, view.dispatch); expect(postState.title).toBe("新草稿");
    redo(view.state, view.dispatch); expect(postState.title).toBe("首次保存前");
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
    postText.destroy();
    mount.remove();
    sidebar.remove();
    toolbar.remove();
    vi.unstubAllGlobals();
  }
}, 25000);

/** 同一场景集中核对正文原语；独立画布不改变文章叶的宿主与历史证明。 */
async function postContentScenario() {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const definition = CORE_BLOCKS.find(item => item.name === "core/post-content")!;
  const registeredNames = CORE_BLOCKS.map(item => item.name);
  expect(new Set(registeredNames).size).toBe(CORE_BLOCKS.length);
  expect(registeredNames).toEqual(expect.arrayContaining([
    "core/post-content", "core/post-terms", "core/query", "core/post-template",
  ]));
  expect(CORE_BLOCKS.find(item => item.name === "core/post-template")!.ancestor).toContain("core/query");
  expect(definition.content.kind).toBe("none");
  expect(definition.attributes).not.toHaveProperty("textAlign");
  expect(definition.attributes).not.toHaveProperty("linkTarget");
  expect(definition.supports?.layout).toBe(true);
  expect(definition.supports?.minHeight).toBe(true);
  expect(definition.attributes.backgroundImage?.type).toBe("object");
  let context: PreviewContext = { contentId: 3, contentType: "post", contentVersion: 1 };
  const listeners = new Set<() => void>();
  const pending: { resolve: (result: PreviewResult) => void; reject: (error: Error) => void; signal: AbortSignal | undefined }[] = [];
  let deferred = false;
  const content = (text: string) => `<article class="np-post-content"><p>${text}</p><a href="javascript:alert(1)" onclick="alert(1)">链接</a><form action="/submit"><button type="submit">提交</button><input autofocus></form><script>alert(1)</script><iframe src="/frame"></iframe><p contenteditable="true" onmouseover="alert(1)">只读</p><math><mi>公式甲</mi><mo>+</mo><mn>1</mn></math><svg viewBox="0 0 24 24"><title>图标甲</title><path d="M1 1h10v10z"/><script>alert(1)</script><foreignObject><p>主动外来内容</p></foreignObject><animate attributeName="href" values="javascript:alert(1)"/><a href="javascript:alert(1)" onmouseover="alert(1)"><text>图标文字</text></a></svg></article>`;
  const shown = (text: string) => content(text).replace("</article>", '<p class="safe-background" style="background-image:url(/body-bg.jpg);filter:url(#body-effect)">背景图片</p></article>');
  const result = (text: string): PreviewResult => ({ html: `<ul class="np-post-template"><li>${shown(`${text}甲`)}</li><li>${shown(`${text}乙`)}</li></ul>`, styles: [".np-post-content{--content-test:1}"], cacheTags: [] });
  const renderPreview = vi.fn((block: Block, signal?: AbortSignal): Promise<PreviewResult> => {
    // 仅截获专用叶的请求，父查询模板的预览继续独立完成。
    const leaf = block.type === "core/query" && block.children?.[0]?.id === "query-preview-template" && block.children[0].children?.[0]?.type === "core/post-content";
    if (!leaf) return Promise.resolve({ html: '<ul class="np-post-template"><li><p>父模板甲</p></li><li><p>父模板乙</p></li></ul>', cacheTags: [] });
    if (deferred)
      return new Promise((resolve, reject) => pending.push({ resolve, reject, signal }));
    return Promise.resolve(result(String(context.draft?.fields?.bodyText ?? `正文${context.contentVersion}`)));
  });
  const plugins = {
    preview: { render: renderPreview, getContext: () => context, subscribe: (listener: () => void) => { listeners.add(listener); return () => { listeners.delete(listener); }; } },
    modules: createModuleRegistry(),
    host: { apiBase: "/api/post-content-test", csrf: { header: "X", token: "t" }, locale: "zh-CN", user: { id: 1, name: "作者", capabilities: [] }, contentId: 3, contentType: "post" },
  };
  const canvas = createCanvas(mount, { definitions: CORE_BLOCKS, plugins, tree: { v: 1, blocks: [
    { id: "content-placeholder", type: "core/post-content", attrs: { tagName: "section", align: "wide", padding: "12px", minHeight: "120px", layout: { type: "flex" }, backgroundImage: { url: "/body.jpg" }, backgroundSize: "cover", elements: { link: { color: { text: "#123456" } } } } },
    { id: "content-query", type: "core/query", children: [{ id: "content-template", type: "core/post-template", children: [{ id: "content-loop", type: "core/post-content" }] }] },
  ] } });
  const store = createStore(canvas, null);
  const view = canvas.view;
  const found = (id: string) => findById(view.state.doc, id)!;
  const root = (id = "content-loop") => view.nodeDOM(found(id).pos) as HTMLElement;
  const flush = async (ms = 330) => { await act(() => new Promise(resolve => setTimeout(resolve, ms))); };
  const refresh = () => { context = { ...context, contentVersion: (context.contentVersion ?? 0) + 1 }; listeners.forEach(listener => listener()); };
  let recursiveCanvas: ReturnType<typeof createCanvas> | undefined;
  const port = new PostTextPort("content-owner", () => ({ contentId: 3, contentType: "post", title: "文章", excerpt: "", editableTitle: true, editableExcerpt: true }), () => {});
  const recursiveMount = document.body.appendChild(document.createElement("div"));
  try {
    await flush(0);
    const placeholder = root("content-placeholder");
    expect(placeholder.tagName).toBe("DIV");
    expect(placeholder.style.minHeight).toBe("120px");
    expect(placeholder.style.backgroundImage).toContain("/body.jpg");
    expect(placeholder.classList.contains("is-layout-flex")).toBe(true);
    expect(placeholder.querySelectorAll("p")).toHaveLength(3);
    for (const key of ["PostContent.Placeholder", "PostContent.PlaceholderComposition", "PostContent.PlaceholderCustomTypes"]) expect(placeholder.textContent).toContain(__(key));
    expect(renderPreview.mock.calls.some(([block]) => block.type === "core/post-content")).toBe(false);
    expect(root().textContent).toContain("正文1甲");
    expect(root().querySelector(":scope > p")?.textContent).toBe("正文1甲");
    expect(root().querySelector("style")?.textContent).toContain("--content-test:1");
    expect(root().querySelector("script,iframe,form,[onclick],[onmouseover],[contenteditable=true]")).toBeNull();
    expect(root().querySelector("math mi")?.textContent).toBe("公式甲");
    expect(root().querySelector("svg title")?.textContent).toBe("图标甲");
    expect(root().querySelector("svg path")?.getAttribute("d")).toBe("M1 1h10v10z");
    expect(root().querySelector("svg script,svg foreignObject,svg animate")).toBeNull();
    expect(root().querySelector("svg a")?.hasAttribute("href")).toBe(false);
    expect(root().querySelector<HTMLElement>(".safe-background")?.style.backgroundImage).toContain("/body-bg.jpg");
    expect(root().querySelector<HTMLElement>(".safe-background")?.style.filter).toBe('url("#body-effect")');
    expect(root().querySelector("a")?.hasAttribute("href")).toBe(false);
    expect(root().querySelector("button")?.disabled).toBe(true);
    const click = new MouseEvent("click", { bubbles: true, cancelable: true });
    root().querySelector("a")!.dispatchEvent(click); expect(click.defaultPrevented).toBe(true);
    root().querySelector("p")!.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true, button: 0 }));
    expect((view.state.selection as NodeSelection).node.attrs.id).toBe("content-loop");
    const tree = canvas.getTree();
    expect(JSON.stringify(tree)).not.toContain("正文1");
    expect(found("content-loop").node.childCount).toBe(0);
    expect(tree.blocks[0]?.attrs).toMatchObject({ tagName: "section", align: "wide", padding: "12px" });
    canvas.setTree(tree);
    expect(canvas.getTree()).toEqual(tree);
    // 高级语义标签直接沿共享面板出现，不增加专有设置页签。
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found("content-placeholder").pos)));
    await act(() => render(<BlockPanel store={store} variant="sidebar" announce={() => {}} />, sidebar));
    const tag = sidebar.querySelector<HTMLSelectElement>('[id$="-tag"]')!;
    expect(tag).not.toBeNull();
    expect(Array.from(tag.options).map(option => option.value)).toEqual(["div", "main", "section", "article"]);
    expect(sidebar.querySelector('[role="tablist"]')).toBeNull();
    const spacing = sidebar.querySelector<HTMLInputElement>(`input[type="range"][aria-label="${__("DimensionsPanel.BlockSpacing")}"]`);
    expect(spacing?.disabled).toBe(false);
    tag.value = "article"; await act(() => { tag.dispatchEvent(new Event("change", { bubbles: true })); });
    expect(found("content-placeholder").node.attrs.tagName).toBe("article");
    expect(root("content-placeholder").tagName).toBe("DIV");
    view.dispatch(view.state.tr.setMeta(queryPreviewKey, { pos: found("content-query").pos, index: 1 }));
    await flush(); expect(root().textContent).toContain("正文1乙");
    context = { ...context, draft: { title: "", excerpt: null, fields: {}, body: { v: 1, blocks: [{ id: "draft-content", type: "core/paragraph", attrs: { text: "草稿正文变化" } }] } } };
    const calls = renderPreview.mock.calls.length;
    view.dom.dispatchEvent(new Event("npe:layout")); await flush();
    expect(renderPreview.mock.calls.length).toBeGreaterThan(calls);
    // 正文里的绑定可只依赖实体字段；body 未变时也必须刷新实际输出。
    context = { ...context, draft: { ...context.draft!, fields: { bodyText: "正文绑定已改" } } };
    listeners.forEach(listener => listener()); await flush();
    expect(root().textContent).toContain("正文绑定已改乙");
    context = { ...context, draft: { ...context.draft!, fields: {} } };
    refresh(); await flush(); expect(root().textContent).toContain("正文2乙");
    // 旧身份回包与旧失败均不能覆盖更新后的正文；卸载取消剩余请求。
    deferred = true; refresh(); await flush();
    const stale = pending.at(-1)!;
    context = { ...context, contentId: 99 }; refresh(); await flush();
    expect(stale.signal?.aborted).toBe(true);
    pending.at(-1)!.resolve(result("新身份正文")); await flush(0);
    stale.resolve(result("陈旧正文")); await flush(0);
    expect(root().textContent).toContain("新身份正文乙");
    expect(root().textContent).not.toContain("陈旧正文");
    refresh(); await flush(); const oldFailure = pending.at(-1)!;
    refresh(); await flush(); pending.at(-1)!.resolve(result("恢复正文")); await flush(0);
    oldFailure.reject(new Error("old offline")); await flush(0); expect(root().textContent).toContain("恢复正文乙");
    refresh(); await flush(); pending.at(-1)!.reject(new Error("offline")); await flush(0);
    expect(root().dataset.state).toBe("placeholder");
    recursiveCanvas = createCanvas(recursiveMount, { definitions: CORE_BLOCKS, plugins, postText: port, tree: { v: 1, blocks: [{ id: "recursive-content", type: "core/post-content" }] } });
    expect(recursiveMount.textContent).toContain(__("PostContent.Recursive"));
    expect(renderPreview.mock.calls.some(([block]) => block.type === "core/post-content")).toBe(false);
    refresh(); await flush(); const unmounted = pending.at(-1)!;
    canvas.destroy(); expect(unmounted.signal?.aborted).toBe(true);
    unmounted.resolve(result("卸载正文")); await flush(0);
  } finally {
    render(null, sidebar); canvas.destroy(); recursiveCanvas?.destroy(); port.destroy();
    mount.remove(); sidebar.remove(); recursiveMount.remove();
  }
}

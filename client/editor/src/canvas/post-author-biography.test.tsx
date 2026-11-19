import { __, type Block, type PreviewContext, type PreviewResult } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { DOMSerializer } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { BlockTools } from "../toolbar/BlockTools";
import { buildCatalog, searchCatalog } from "../inserter/catalog";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { createStore } from "../ui/store";
import { insertBlock } from "./blocks";
import { createCanvas } from "./create";
import { queryPreviewKey } from "./query";

it("作者简介整场景：原生插入、只读预览、通用样式、草稿作者刷新、循环隔离与过期取消", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const definition = CORE_BLOCKS.find((item) => item.name === "core/post-author-biography")!;
  const item = searchCatalog(buildCatalog(CORE_BLOCKS), definition.title)
    .find((entry) => entry.definition.name === definition.name)!;
  expect(item).toBeDefined();
  expect(definition.icon).toBe("post-author");
  expect(definition.content.kind).toBe("none");
  let context: PreviewContext = {
    contentId: 3, contentType: "post", contentVersion: 1,
    draft: { title: "草稿标题", excerpt: null, authorId: 1, fields: { retained: "草稿字段" } },
  };
  const listeners = new Set<() => void>();
  let fail = false;
  let pending: { resolve: (value: PreviewResult) => void; signal: AbortSignal } | undefined;
  const markup = (text: string) =>
    `<div class="wp-block-post-author-biography"><strong>${text}</strong><a href="/author/profile">作者链接</a></div>`;
  const result = (html: string): PreviewResult => ({ html, styles: [], cacheTags: [] });
  const preview = vi.fn(async (block: Block, signal: AbortSignal): Promise<PreviewResult> => {
    if (block.type === "core/query") return result(
      `<ul class="np-post-template"><li class="post-11">${markup("循环作者甲")}</li><li class="post-12">${markup("循环作者乙")}</li></ul>`,
    );
    if (fail) throw new Error("offline");
    const author = context.draft?.authorId;
    if (author === 2) return new Promise((resolve) => { pending = { resolve, signal }; });
    return result(author === 5
      ? `<div class="wp-block-post-author-biography">${__("PostAuthorBiography.Placeholder")}</div>`
      : markup(`运行时简介${author}`));
  });
  const canvas = createCanvas(mount, {
    definitions: [
      ...CORE_BLOCKS,
      { name: "core/query", title: "Query", category: "theme", icon: "list", attributes: {}, content: { kind: "blocks" } },
      { name: "core/post-template", title: "Template", category: "theme", icon: "posts", attributes: {}, content: { kind: "blocks" }, parent: ["core/query"] },
    ],
    tree: { v: 1, blocks: [
      { id: "after", type: "core/paragraph", attrs: { text: "正文" } },
      { id: "query", type: "core/query", children: [
        { id: "template", type: "core/post-template", children: [
          { id: "loop", type: definition.name },
        ] },
      ] },
    ] },
    plugins: {
      preview: {
        render: preview, getContext: () => context,
        subscribe: (listener) => { listeners.add(listener); return () => { listeners.delete(listener); }; },
      },
      modules: createModuleRegistry(),
      host: {
        apiBase: "/api/biography-test", csrf: { header: "X", token: "t" }, locale: "zh-CN",
        user: { id: 1, name: "作者", capabilities: [] }, contentId: 3, contentType: "post",
      },
    },
  });
  const view = canvas.view, store = createStore(canvas, null), dispatch = view.props.dispatchTransaction!;
  store.setPalette({ ...store.palette, fontSizes: [{ slug: "small", name: "S", value: "14px" }] });
  view.setProps({ dispatchTransaction(tr) { dispatch.call(view, tr); store.notify(tr); } });
  const flush = async (ms = 0) => { await act(() => new Promise((resolve) => setTimeout(resolve, ms))); };
  const refresh = async (authorId: number | null) => {
    context = { ...context, draft: { ...context.draft!, authorId, body: canvas.getTree() } };
    listeners.forEach((listener) => listener());
    await flush(330);
  };
  try {
    expect(insertBlock(canvas.codec, item.definition, 0)(view.state, view.dispatch)).toBe(true);
    const id = canvas.getTree().blocks[0]!.id!;
    const found = (blockId = id) => findById(view.state.doc, blockId)!;
    const root = (blockId = id) => view.nodeDOM(found(blockId).pos) as HTMLElement;
    await flush();
    expect(root().querySelector("strong")?.textContent).toBe("运行时简介1");
    expect(root().querySelector(".npe-plugin__body")?.getAttribute("contenteditable")).toBe("false");
    expect(root().querySelector('[contenteditable="true"], textarea, input')).toBeNull();
    expect(root().querySelector("a")!.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }))).toBe(false);
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found().pos)));
    await act(() => {
      render(<BlockPanel store={store} variant="sidebar" announce={() => {}} />, sidebar);
      render(<BlockTools store={store} container={mount} fixed announce={() => {}} />, toolbar);
    });
    await flush();
    expect(sidebar.textContent).toContain(definition.title);
    expect(sidebar.textContent).toContain(definition.description);
    expect(sidebar.querySelector('[role="tablist"]')).toBeNull();
    expect(sidebar.querySelector(`#npe-${id}-textAlign`)).toBeNull();
    expect(sidebar.querySelector(`#npe-${id}-elements`)).toBeNull();
    expect(sidebar.querySelector("textarea")).toBeNull();
    expect(sidebar.textContent).toContain(__("QueryPanel.Advanced"));
    expect(sidebar.querySelector(".npe-typography")).not.toBeNull();
    expect(sidebar.querySelector(".npe-dimensions")).not.toBeNull();
    const alignment = toolbar.querySelector<HTMLButtonElement>(`button[aria-label="${__("BlockTools.AlignText")}"]`)!;
    expect(alignment).not.toBeNull();
    await act(() => alignment.click());
    const center = [...document.querySelectorAll<HTMLElement>('[role="menuitemradio"]')]
      .find((button) => button.textContent?.includes(__("BlockTools.AlignTextCenter")))!;
    expect(center).toBeDefined();
    await act(() => center.click());
    expect(found().node.attrs.textAlign).toBe("center");
    // 排版字号经真实侧栏控件更新，内容仍由作者记录决定。
    const size = sidebar.querySelector<HTMLButtonElement>('.npe-typography__choices button[role="radio"]')!;
    expect(size).not.toBeNull();
    await act(() => size.click());
    expect(found().node.attrs.fontSize).toBeTruthy();
    await refresh(2);
    expect(pending).toBeDefined();
    const late = pending!;
    await refresh(3);
    expect(late.signal.aborted).toBe(true);
    late.resolve(result(markup("迟到简介")));
    await flush();
    expect(root().textContent).toContain("运行时简介3");
    expect(root().textContent).not.toContain("迟到简介");
    expect(context.draft?.title).toBe("草稿标题");
    expect(context.draft?.fields.retained).toBe("草稿字段");
    expect(context.draft?.body).toEqual(canvas.getTree());
    fail = true;
    await refresh(4);
    expect(root().querySelector('[role="alert"]')).not.toBeNull();
    fail = false;
    await act(() => root().querySelector<HTMLButtonElement>("button")!.click());
    await flush(330);
    expect(root().textContent).toContain("运行时简介4");
    await refresh(5);
    expect(root().textContent).toContain(__("PostAuthorBiography.Placeholder"));
    expect(root().textContent).not.toContain(__("Preview.HasNoContentYetConfigureItInTheSettingsSidebar"));
    expect(root("loop").textContent).toContain("循环作者甲");
    expect(root("loop").textContent).not.toContain("循环作者乙");
    view.dispatch(view.state.tr.setMeta(queryPreviewKey, { pos: found("query").pos, index: 1 }));
    await flush(330);
    expect(root("loop").textContent).toContain("循环作者乙");
    expect(root("loop").textContent).not.toContain("循环作者甲");
    expect(root().textContent).not.toContain("循环作者乙");
    const stored = JSON.stringify(canvas.getTree());
    expect(stored).not.toMatch(/运行时简介|循环作者|迟到简介|作者链接/);
    const exported = document.createElement("div");
    exported.append(DOMSerializer.fromSchema(view.state.schema).serializeFragment(view.state.doc.content));
    expect(exported.textContent).not.toMatch(/运行时简介|循环作者|迟到简介|作者链接/);
  } finally {
    render(null, sidebar); render(null, toolbar);
    canvas.destroy(); mount.remove(); sidebar.remove(); toolbar.remove();
  }
}, 10000);

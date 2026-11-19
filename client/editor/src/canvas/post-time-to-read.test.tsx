import { __, sprintf, type Block, type PreviewContext, type PreviewResult } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { DOMSerializer } from "prosemirror-model";
import { closeHistory, undo } from "prosemirror-history";
import { BINDINGS_ATTR, EXTRA_ATTRS, NAME_ATTR } from "../schema/schema";
import { rowLabel } from "../list-view/labels";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { BlockTools } from "../toolbar/BlockTools";
import { buildCatalog, searchCatalog } from "../inserter/catalog";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { createStore } from "../ui/store";
import { insertBlockWith } from "./blocks";
import { createCanvas } from "./create";
import { canMoveBlock, canRemoveBlock } from "./locks";
import { queryPreviewKey } from "./query";

it("阅读时间整场景：两种原生入口、变体与范围、通用样式、正文刷新和循环隔离", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const definition = CORE_BLOCKS.find((item) => item.name === "core/post-time-to-read")!;
  const item = searchCatalog(buildCatalog(CORE_BLOCKS), definition.title).find(
    (entry) => entry.definition.name === definition.name,
  )!;
  expect(item).toBeDefined();
  expect(definition.icon).toBe("time");
  expect(definition.content.kind).toBe("none");
  const wordItem = buildCatalog(CORE_BLOCKS).find(
    (entry) => entry.definition.name === definition.name && entry.variation?.name === "word-count",
  )!;
  expect(item.variation?.name).toBe("time-to-read");
  expect(wordItem.icon).toBe("word-count");
  let context: PreviewContext = {
    contentId: 3,
    contentType: "post",
    contentVersion: 1,
    draft: {
      body: { v: 1, blocks: [] },
      title: "草稿标题",
      excerpt: null,
      authorId: 1,
      fields: { retained: "草稿字段" },
    },
  };
  const listeners = new Set<() => void>();
  let fail = false;
  let pending: { resolve: (value: PreviewResult) => void; signal: AbortSignal } | undefined;
  const markup = (text: string) =>
    `<div class="wp-block-post-time-to-read"><strong>${text}</strong></div>`;
  const result = (html: string): PreviewResult => ({ html, styles: [], cacheTags: [] });
  const preview = vi.fn(async (block: Block, signal: AbortSignal): Promise<PreviewResult> => {
    if (block.type === "core/query")
      return result(
        `<ul class="np-post-template"><li class="post-11">${markup("queryCount212")}</li><li class="post-12">${markup("queryCount84")}</li></ul>`,
      );
    if (fail) throw new Error("offline");
    const version = context.contentVersion;
    if (version === 2)
      return new Promise((resolve) => {
        pending = { resolve, signal };
      });
    return result(
      markup(
        version === 1
          ? block.attrs?.displayMode === "words"
            ? "0字"
            : "1–2 分钟"
          : `runtimeCount${version}`,
      ),
    );
  });
  const canvas = createCanvas(mount, {
    definitions: [
      ...CORE_BLOCKS,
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
    ],
    tree: {
      v: 1,
      blocks: [
        { id: "after", type: "core/paragraph", attrs: { text: "正文" } },
        {
          id: "query",
          type: "core/query",
          children: [
            {
              id: "template",
              type: "core/post-template",
              children: [{ id: "loop", type: definition.name }],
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
        apiBase: "/api/time-to-read-test",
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
  store.setPalette({ ...store.palette, fontSizes: [{ slug: "small", name: "S", value: "14px" }] });
  view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(view, tr);
      store.notify(tr);
    },
  });
  const flush = async (ms = 0) => {
    await act(() => new Promise((resolve) => setTimeout(resolve, ms)));
  };
  const refresh = async (contentVersion: number) => {
    context = { ...context, contentVersion, draft: { ...context.draft!, body: canvas.getTree() } };
    listeners.forEach((listener) => listener());
    await flush(330);
  };
  try {
    expect(
      insertBlockWith(
        canvas.codec,
        item.definition,
        item.variation?.attributes,
        0,
      )(view.state, view.dispatch),
    ).toBe(true);
    const id = canvas.getTree().blocks[0]!.id!;
    const found = (blockId = id) => findById(view.state.doc, blockId)!;
    const root = (blockId = id) => view.nodeDOM(found(blockId).pos) as HTMLElement;
    await flush();
    expect(root().querySelector("strong")?.textContent).toBe("1–2 分钟");
    expect(root().querySelector(".npe-plugin__body")?.getAttribute("contenteditable")).toBe(
      "false",
    );
    expect(root().querySelector('[contenteditable="true"], textarea, input')).toBeNull();

    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found().pos)));
    await act(() => {
      render(<BlockPanel store={store} variant="sidebar" announce={() => {}} />, sidebar);
      render(<BlockTools store={store} container={mount} fixed announce={() => {}} />, toolbar);
    });
    await flush();
    expect(sidebar.textContent).toContain(item.title);
    expect(sidebar.textContent).toContain(item.description);
    expect(sidebar.querySelectorAll('[role="tab"]')).toHaveLength(2);
    const click = async (button: HTMLElement | null | undefined) => {
      expect(button).toBeTruthy();
      await act(() => button!.click());
      await flush();
    };
    const variationButton = (title: string) =>
      sidebar.querySelector<HTMLButtonElement>(
        `.npe-post-time-variations button[aria-label="${title}"]`,
      );
    const transformLabel = (title: string) => sprintf(__("PostNavigation.TransformTo"), title);
    expect(variationButton(item.title)?.getAttribute("aria-pressed")).toBe("true");
    expect(variationButton(transformLabel(wordItem.title))?.getAttribute("aria-pressed")).toBe("false");
    const range = () => sidebar.querySelector<HTMLInputElement>(`#npe-${id}-display-as-range`)!;
    expect(range().checked).toBe(true);
    await click(range());
    expect(found().node.attrs.displayAsRange).toBe(false);
    view.dispatch(
      closeHistory(view.state.tr).setNodeMarkup(found().pos, undefined, {
        ...found().node.attrs,
        averageReadingSpeed: 210,
        className: "retained",
        [EXTRA_ATTRS]: { extension: { kept: true } },
      }),
    );
    await flush();
    await click(variationButton(transformLabel(wordItem.title)));
    expect(found().node.attrs.displayMode).toBe("words");
    expect(variationButton(wordItem.title)?.getAttribute("aria-pressed")).toBe("true");
    expect(variationButton(transformLabel(item.title))?.getAttribute("aria-pressed")).toBe("false");
    expect(found().node.attrs.displayAsRange).toBe(false);
    expect(found().node.attrs.averageReadingSpeed).toBe(210);
    expect(found().node.attrs.className).toBe("retained");
    expect(found().node.attrs[EXTRA_ATTRS]).toMatchObject({ extension: { kept: true } });
    expect(sidebar.querySelector('[role="tablist"]')).toBeNull();
    expect(range()).toBeNull();
    expect(sidebar.textContent).toContain(wordItem.description);
    expect(rowLabel(canvas.codec, found().node)).toMatchObject({
      label: wordItem.title,
      title: wordItem.title,
      icon: "word-count",
    });
    expect(undo(view.state, view.dispatch)).toBe(true);
    await flush();
    expect(found().node.attrs.displayMode).toBe("time");
    expect(found().node.attrs.displayAsRange).toBe(false);
    expect(sidebar.querySelector(`#npe-${id}-averageReadingSpeed`)).toBeNull();
    await click(sidebar.querySelector<HTMLButtonElement>(`#npe-${id}-tab-styles`));
    expect(sidebar.querySelector(".npe-typography")).not.toBeNull();
    expect(range()).toBeNull();
    await click(sidebar.querySelector<HTMLButtonElement>(`#npe-${id}-tab-settings`));
    await click(
      sidebar.querySelector<HTMLButtonElement>(".npe-post-time-settings button[aria-label]"),
    );
    await click(
      [...document.querySelectorAll<HTMLElement>('[role^="menuitem"]')].find((el) =>
        el.textContent?.includes(__("PostTimeToRead.DisplayAsRange")),
      ),
    );
    expect(range()).toBeNull();
    expect(found().node.attrs.displayAsRange).toBe(true);
    // 隐藏期间撤销重置只恢复作者值，重新显示不能覆盖它。
    expect(undo(view.state, view.dispatch)).toBe(true);
    await flush();
    expect(range()).toBeNull();
    expect(found().node.attrs.displayAsRange).toBe(false);
    await click(
      sidebar.querySelector<HTMLButtonElement>(".npe-post-time-settings button[aria-label]"),
    );
    await click(
      [...document.querySelectorAll<HTMLElement>('[role^="menuitem"]')].find((el) =>
        el.textContent?.includes(__("PostTimeToRead.DisplayAsRange")),
      ),
    );
    expect(range().checked).toBe(false);
    await click(
      sidebar.querySelector<HTMLButtonElement>(".npe-post-time-settings button[aria-label]"),
    );
    await click(
      [...document.querySelectorAll<HTMLElement>('[role^="menuitem"]')].find((el) =>
        el.textContent?.includes(__("GallerySettings.ResetAll")),
      ),
    );
    expect(range().checked).toBe(true);
    await click(toolbar.querySelector<HTMLButtonElement>(".npe-wbt__switcher button"));
    await click(
      [...document.querySelectorAll<HTMLElement>('[role="menuitemradio"]')].find((el) =>
        el.textContent?.includes(wordItem.title),
      ),
    );
    expect(found().node.attrs.displayMode).toBe("words");
    expect(
      toolbar.querySelector(".npe-wbt__switcher button")?.getAttribute("aria-label"),
    ).toContain(wordItem.title);
    await flush(330);
    expect(root().textContent).toContain("0字");
    expect(sidebar.querySelector('[role="tablist"]')).toBeNull();
    expect(sidebar.querySelector(`#npe-${id}-textAlign`)).toBeNull();
    expect(sidebar.querySelector(`#npe-${id}-elements`)).toBeNull();
    expect(sidebar.querySelector("textarea")).toBeNull();
    expect(sidebar.textContent).toContain(__("QueryPanel.Advanced"));
    expect(sidebar.querySelector(".npe-typography")).not.toBeNull();
    expect(sidebar.querySelector(".npe-dimensions")).not.toBeNull();
    const alignment = toolbar.querySelector<HTMLButtonElement>(
      `button[aria-label="${__("BlockTools.AlignText")}"]`,
    )!;
    expect(alignment).not.toBeNull();
    await act(() => alignment.click());
    const center = [...document.querySelectorAll<HTMLElement>('[role="menuitemradio"]')].find(
      (button) => button.textContent?.includes(__("BlockTools.AlignTextCenter")),
    )!;
    expect(center).toBeDefined();
    await act(() => center.click());
    expect(found().node.attrs.textAlign).toBe("center");
    // 排版字号经真实侧栏控件更新，预览内容继续由正文草稿决定。
    const size = sidebar.querySelector<HTMLButtonElement>(
      '.npe-typography__choices button[role="radio"]',
    )!;
    expect(size).not.toBeNull();
    await act(() => size.click());
    expect(found().node.attrs.fontSize).toBeTruthy();
    view.dispatch(view.state.tr.insertText("新增正文", found("after").pos + 1));
    await refresh(2);
    expect(pending).toBeDefined();
    const late = pending!;
    await refresh(3);
    expect(late.signal.aborted).toBe(true);
    late.resolve(result(markup("lateRuntimeCount")));
    await flush();
    expect(root().textContent).toContain("runtimeCount3");
    expect(root().textContent).not.toContain("lateRuntimeCount");
    expect(context.draft?.title).toBe("草稿标题");
    expect(context.draft?.fields.retained).toBe("草稿字段");
    expect(context.draft?.body).toEqual(canvas.getTree());
    fail = true;
    await refresh(4);
    expect(root().querySelector('[role="alert"]')).not.toBeNull();
    fail = false;
    await act(() => root().querySelector<HTMLButtonElement>("button")!.click());
    await flush(330);
    expect(root().textContent).toContain("runtimeCount4");
    await refresh(5);
    expect(root().textContent).toContain("runtimeCount5");
    expect(root().textContent).not.toContain(
      __("Preview.HasNoContentYetConfigureItInTheSettingsSidebar"),
    );
    expect(root("loop").textContent).toContain("queryCount212");
    expect(root("loop").textContent).not.toContain("queryCount84");
    view.dispatch(view.state.tr.setMeta(queryPreviewKey, { pos: found("query").pos, index: 1 }));
    await flush(330);
    expect(root("loop").textContent).toContain("queryCount84");
    expect(root("loop").textContent).not.toContain("queryCount212");
    expect(root().textContent).not.toContain("queryCount84");
    expect(
      insertBlockWith(
        canvas.codec,
        wordItem.definition,
        wordItem.variation?.attributes,
        view.state.doc.content.size,
      )(view.state, view.dispatch),
    ).toBe(true);
    const last = canvas.getTree().blocks.at(-1)!;
    expect(last.attrs?.displayMode).toBe("words");
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found().pos)));
    await flush();
    view.dispatch(
      view.state.tr.setNodeMarkup(found().pos, undefined, {
        ...found().node.attrs,
        lock: { move: true, remove: true },
      }),
    );
    await flush();
    expect(canMoveBlock(view.state.doc, found().pos)).toBe(false);
    expect(canRemoveBlock(view.state.doc, found().pos)).toBe(false);
    expect(variationButton(transformLabel(item.title))?.disabled).toBe(false);
    view.setProps({ editable: () => false });
    store.notify(view.state.tr);
    await flush();
    expect(variationButton(transformLabel(item.title))?.disabled).toBe(true);
    view.setProps({ editable: () => true });
    store.notify(view.state.tr);
    await flush();
    view.dispatch(
      view.state.tr.setNodeMarkup(found().pos, undefined, {
        ...found().node.attrs,
        [BINDINGS_ATTR]: { displayMode: { source: "test" } },
      }),
    );
    await flush();
    expect(variationButton(transformLabel(item.title))?.disabled).toBe(true);
    view.dispatch(
      view.state.tr.setNodeMarkup(found().pos, undefined, {
        ...found().node.attrs,
        [NAME_ATTR]: "自定义名称",
      }),
    );
    expect(rowLabel(canvas.codec, found().node).label).toBe("自定义名称");
    const stored = JSON.stringify(canvas.getTree());
    expect(stored).not.toMatch(/runtimeCount|queryCount|lateRuntimeCount/);
    const exported = document.createElement("div");
    exported.append(
      DOMSerializer.fromSchema(view.state.schema).serializeFragment(view.state.doc.content),
    );
    expect(exported.textContent).not.toMatch(/runtimeCount|queryCount|lateRuntimeCount/);
  } finally {
    render(null, sidebar);
    render(null, toolbar);
    canvas.destroy();
    mount.remove();
    sidebar.remove();
    toolbar.remove();
  }
}, 10000);

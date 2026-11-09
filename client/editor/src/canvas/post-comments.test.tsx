import { __, type Block, type PreviewContext, type PreviewResult } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { DOMSerializer } from "prosemirror-model";
import { closeHistory, undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BINDINGS_ATTR, EXTRA_ATTRS, NAME_ATTR, VISIBILITY_ATTR } from "../schema/schema";
import { BlockPanel } from "../inspector/BlockPanel";
import { BlockTools } from "../toolbar/BlockTools";
import { buildCatalog, searchCatalog } from "../inserter/catalog";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { createStore } from "../ui/store";
import { insertBlockWith } from "./blocks";
import { createCanvas } from "./create";
import { POST_COMMENTS, transformPostComments } from "./post-comments";
import { queryPreviewKey } from "./query";

it("评论叶子整场景：原生入口、只读初态、共用样式、原子互转、已保存上下文与循环隔离", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const definitions = POST_COMMENTS.map((name) => CORE_BLOCKS.find((item) => item.name === name)!);
  const [count, link] = definitions;
  for (const definition of definitions) {
    expect(
      searchCatalog(buildCatalog(CORE_BLOCKS), definition!.title).some(
        (item) => item.definition.name === definition!.name,
      ),
    ).toBe(true);
    expect(definition!.content.kind).toBe("none");
    expect(definition!.icon).toBe("post-comments-count");
  }
  expect(count!.supports?.textColor).toBe(true);
  expect(count!.attributes.gradient).toBeDefined();
  expect(link!.supports?.textColor).toBe(false);
  expect(link!.attributes.elements).toBeDefined();
  expect(link!.attributes.gradient).toBeUndefined();
  expect(link!.attributes.customGradient).toBeUndefined();
  let context: PreviewContext = {
    contentId: 3,
    contentType: "post",
    contentVersion: 1,
    draft: { title: "初始标题", excerpt: null, fields: {}, authorId: 1 },
  };
  const listeners = new Set<() => void>();
  const pending: {
    block: Block;
    resolve: (value: PreviewResult) => void;
    signal?: AbortSignal | undefined;
  }[] = [];
  let hold = true,
    fail = false;
  const result = (html: string): PreviewResult => ({ html, styles: [], cacheTags: [] });
  const markup = (name: string, text: string) =>
    `<div class="wp-block-${name.slice(5)}">${name === link!.name ? `<a href="/post#comments">${text}</a>` : text}</div>`;
  const preview = vi.fn(async (block: Block, signal?: AbortSignal): Promise<PreviewResult> => {
    if (block.type === "core/query") {
      const owner = block.id === "query-a" ? "ownerA" : "ownerB";
      return result(
        `<ul class="np-post-template"><li class="post-11">${markup(count!.name, `${owner}11`)}${markup(link!.name, `${owner}link11`)}</li><li class="post-12">${markup(count!.name, `${owner}12`)}${markup(link!.name, `${owner}link12`)}</li></ul>`,
      );
    }
    if (fail) throw new Error("offline");
    if (hold) return new Promise((resolve) => pending.push({ block, resolve, signal }));
    return result(markup(block.type, `runtime${context.contentId}v${context.contentVersion}`));
  });
  const query = (id: string): Block => ({
    id: `query-${id}`,
    type: "core/query",
    children: [
      {
        id: `template-${id}`,
        type: "core/post-template",
        children: [
          { id: `loop-count-${id}`, type: count!.name },
          { id: `loop-link-${id}`, type: link!.name },
        ],
      },
    ],
  });
  const canvas = createCanvas(mount, {
    definitions: [
      ...CORE_BLOCKS,
      {
        name: "test/comments-only",
        title: "Strict",
        icon: "group",
        category: "theme",
        attributes: {},
        content: { kind: "blocks", allowed: [count!.name] },
      },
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
        { id: "body", type: "core/paragraph", attrs: { text: "正文" } },
        query("a"),
        query("b"),
        {
          id: "strict",
          type: "test/comments-only",
          children: [{ id: "strict-count", type: count!.name }],
        },
        {
          id: "restricted",
          type: "core/media-text",
          attrs: { allowedBlocks: [count!.name] },
          children: [{ id: "restricted-count", type: count!.name }],
        },
        {
          id: "locked-parent",
          type: "core/group",
          attrs: { templateLock: "insert" },
          children: [{ id: "locked-count", type: count!.name, attrs: { lock: { remove: false } } }],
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
        apiBase: "/api/comments-test",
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
  store.setPalette({
    ...store.palette,
    colors: [{ slug: "blue", name: "蓝色", value: "#0000ff" }],
    fontSizes: [{ slug: "small", name: "S", value: "14px" }],
  });
  view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(view, tr);
      store.notify(tr);
    },
  });
  const flush = async (ms = 0) => {
    await act(() => new Promise((resolve) => setTimeout(resolve, ms)));
  };
  const found = (id: string) => findById(view.state.doc, id)!;
  const root = (id: string) => view.nodeDOM(found(id).pos) as HTMLElement;
  const select = async (id: string) => {
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)));
    await flush();
  };
  const patch = async (id: string, attrs: Record<string, unknown>) => {
    view.dispatch(
      closeHistory(view.state.tr).setNodeMarkup(found(id).pos, undefined, {
        ...found(id).node.attrs,
        ...attrs,
      }),
    );
    await flush();
  };
  const click = async (element: HTMLElement | undefined | null) => {
    expect(element).toBeTruthy();
    await act(() => element!.click());
    await flush();
  };
  const refresh = async (patch: Partial<PreviewContext>) => {
    context = { ...context, ...patch };
    listeners.forEach((listener) => listener());
    await flush(340);
  };
  const calls = (id: string) => preview.mock.calls.filter(([block]) => block.id === id).length;
  try {
    const inserted: string[] = [];
    for (const definition of definitions) {
      expect(
        insertBlockWith(canvas.codec, definition!, undefined, 0)(view.state, view.dispatch),
      ).toBe(true);
      inserted.push(canvas.getTree().blocks[0]!.id!);
    }
    const [countId, linkId] = inserted as [string, string];
    await flush();
    expect(pending.some((item) => item.block.id === countId)).toBe(true);
    expect(root(countId).textContent).toBe("0");
    expect(root(linkId).querySelector("a")?.getAttribute("href")).toBe(
      "#post-comments-link-pseudo-link",
    );
    expect(root(linkId).textContent).toBe(__("PostComments.NoComments"));
    const anchor = root(linkId).querySelector("a")!;
    expect(anchor.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }))).toBe(
      false,
    );
    for (const id of inserted) {
      expect(root(id).querySelector('.npe-plugin__body[contenteditable="false"]')).not.toBeNull();
      expect(root(id).querySelector('[contenteditable="true"], input, textarea')).toBeNull();
    }
    await patch(countId, {
      textDecoration: "underline",
      customFontSize: "23px",
      textAlign: "center",
      customBackgroundColor: "#123456",
    });
    expect(
      root(countId).querySelector<HTMLElement>(".wp-block-post-comments-count")?.style
        .textDecoration,
    ).toBe("");
    expect(
      root(countId).querySelector<HTMLElement>(".wp-block-post-comments-count")?.style.textAlign,
    ).toBe("center");
    expect(
      root(countId).querySelector<HTMLElement>(".wp-block-post-comments-count")?.style.fontSize,
    ).toBe("var(--npe-font-size-23px,23px)");
    hold = false;
    pending.forEach((item) =>
      item.resolve(result(markup(item.block.type, `runtime${item.block.id}`))),
    );
    await flush(350);
    await patch(countId, { customFontSize: null });
    await select(countId);
    await act(() => {
      render(<BlockPanel store={store} variant="sidebar" announce={() => {}} />, sidebar);
      render(
        <BlockTools
          store={store}
          container={mount}
          fixed
          announce={() => {}}
          onEditBlockHtml={() => {}}
        />,
        toolbar,
      );
    });
    await flush();
    expect(sidebar.querySelector('[role="tablist"]')).toBeNull();
    expect(sidebar.querySelector(".npe-typography")).not.toBeNull();
    expect(sidebar.querySelector(".npe-dimensions")).not.toBeNull();
    expect(sidebar.textContent).toContain(__("QueryPanel.Advanced"));
    expect(sidebar.querySelector(`#npe-${countId}-textAlign`)).toBeNull();
    await click(
      toolbar.querySelector<HTMLElement>(`button[aria-label="${__("MoreMenu.Options")}"]`),
    );
    expect(
      [...document.querySelectorAll<HTMLElement>('[role^="menuitem"]')].some(
        (item) => item.textContent === __("BlockHtml.Edit"),
      ),
    ).toBe(false);
    document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await flush();
    await click(
      toolbar.querySelector<HTMLElement>(`button[aria-label="${__("BlockTools.AlignText")}"]`),
    );
    await click(
      [...document.querySelectorAll<HTMLElement>('[role="menuitemradio"]')].find((element) =>
        element.textContent?.includes(__("BlockTools.AlignTextRight")),
      ),
    );
    expect(found(countId).node.attrs.textAlign).toBe("right");
    await patch(countId, { customFontSize: null });
    await click(
      sidebar.querySelector<HTMLElement>('.npe-typography__choices button[role="radio"]'),
    );
    expect(found(countId).node.attrs.fontSize).toBe("small");
    await patch(countId, {
      className: "custom",
      backgroundColor: "blue",
      textColor: "red",
      gradient: "sunset",
      anchor: "drop",
      fontWeight: "700",
      border: { radius: "4px" },
      customCss: "color:red",
      [NAME_ATTR]: "自定义",
      [VISIBILITY_ATTR]: { hidden: true },
      [EXTRA_ATTRS]: { metadata: { noteId: 3, unwanted: true }, unknown: true },
    });
    await click(toolbar.querySelector<HTMLElement>(".npe-wbt__switcher button"));
    await click(
      [...document.querySelectorAll<HTMLElement>('[role="menuitemradio"]')].find((element) =>
        element.textContent?.includes(link!.title),
      ),
    );
    expect(found(countId).node.type.name).toBe("core_post_comments_link");
    expect(found(countId).node.attrs).toMatchObject({
      id: countId,
      textAlign: "right",
      fontSize: "small",
      className: "custom",
      backgroundColor: "blue",
      [NAME_ATTR]: "自定义",
      [VISIBILITY_ATTR]: { hidden: true },
      [EXTRA_ATTRS]: { metadata: { noteId: 3 } },
    });
    expect(found(countId).node.attrs.textColor).toBeUndefined();
    expect(found(countId).node.attrs.gradient).toBeUndefined();
    for (const key of ["anchor", "fontWeight", "border", "customCss"])
      expect(found(countId).node.attrs[key]).toBeNull();
    expect(sidebar.querySelector('[role="tablist"]')).toBeNull();
    expect(undo(view.state, view.dispatch)).toBe(true);
    await flush();
    expect(found(countId).node.type.name).toBe("core_post_comments_count");
    expect(found(countId).node.attrs.fontWeight).toBe("700");
    expect(transformPostComments(canvas.codec, link!.name)(view.state, view.dispatch, view)).toBe(
      true,
    );
    await flush();
    await patch(countId, {
      elements: {
        heading: { color: { text: "#123456" } },
        link: { ":hover": { color: { text: "#abcdef" } } },
      },
    });
    expect(sidebar.querySelector(`#npe-${countId}-textColor`)).toBeNull();
    expect(sidebar.querySelector(`#npe-${countId}-gradient`)).toBeNull();
    view.dispatch(closeHistory(view.state.tr));
    expect(sidebar.querySelectorAll(".npe-elements")).toHaveLength(1);
    expect(sidebar.querySelector(".npe-post-comments-link-color")).toBeNull();
    await click(sidebar.querySelector<HTMLElement>(".npe-elements__button"));
    await click(
      document.querySelector<HTMLElement>('.npe-color-palette__option[aria-label="蓝色"]'),
    );
    expect(found(countId).node.attrs.elements).toMatchObject({
      heading: { color: { text: "#123456" } },
      link: { color: { text: "var:preset|color|blue" }, ":hover": { color: { text: "#abcdef" } } },
    });
    expect(undo(view.state, view.dispatch)).toBe(true);
    await flush();
    expect(found(countId).node.attrs.elements.link.color).toBeUndefined();
    expect(found(countId).node.attrs.elements.link[":hover"].color.text).toBe("#abcdef");
    document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await flush();
    expect(transformPostComments(canvas.codec, count!.name)(view.state, view.dispatch, view)).toBe(
      true,
    );
    await flush();
    expect(found(countId).node.type.name).toBe("core_post_comments_count");
    const stable = calls(countId);
    await refresh({
      draft: {
        title: "新标题",
        excerpt: "新摘要",
        fields: { changed: true },
        authorId: 9,
        body: canvas.getTree(),
      },
    });
    expect(calls(countId)).toBe(stable);
    await refresh({ contentVersion: 2 });
    expect(calls(countId)).toBeGreaterThan(stable);
    expect(root(countId).textContent).toContain("runtime3v2");
    await refresh({ contentId: 4 });
    expect(root(countId).textContent).toContain("runtime4v2");
    hold = true;
    await refresh({ contentVersion: 3 });
    const late = pending.filter((item) => item.block.id === countId).at(-1)!;
    hold = false;
    await refresh({ contentVersion: 4 });
    expect(late.signal?.aborted).toBe(true);
    late.resolve(result(markup(count!.name, "lateRuntime")));
    await flush();
    expect(root(countId).textContent).toContain("runtime4v4");
    expect(root(countId).textContent).not.toContain("lateRuntime");
    fail = true;
    await refresh({ contentVersion: 5 });
    expect(root(countId).querySelector('[role="alert"]')).not.toBeNull();
    fail = false;
    await click(root(countId).querySelector("button"));
    await flush(340);
    expect(root(countId).textContent).toContain("runtime4v5");
    expect(root("loop-count-a").textContent).toContain("ownerA11");
    expect(root("loop-link-a").textContent).toContain("ownerAlink11");
    expect(root("loop-count-b").textContent).toContain("ownerB11");
    view.dispatch(view.state.tr.setMeta(queryPreviewKey, { pos: found("query-a").pos, index: 1 }));
    await flush(340);
    expect(root("loop-count-a").textContent).toContain("ownerA12");
    expect(root("loop-link-a").textContent).toContain("ownerAlink12");
    expect(root("loop-count-b").textContent).toContain("ownerB11");
    expect(root("loop-link-b").textContent).toContain("ownerBlink11");
    await select("strict-count");
    expect(transformPostComments(canvas.codec, link!.name)(view.state, undefined, view)).toBe(
      false,
    );
    await select("restricted-count");
    expect(transformPostComments(canvas.codec, link!.name)(view.state, undefined, view)).toBe(
      false,
    );
    await select("locked-count");
    expect(transformPostComments(canvas.codec, link!.name)(view.state, undefined, view)).toBe(
      false,
    );
    await select(countId);
    await patch(countId, { lock: { remove: true } });
    expect(transformPostComments(canvas.codec, link!.name)(view.state, undefined, view)).toBe(
      false,
    );
    await patch(countId, { lock: null });
    view.setProps({ editable: () => false });
    expect(transformPostComments(canvas.codec, link!.name)(view.state, undefined, view)).toBe(
      false,
    );
    view.setProps({ editable: () => true });
    await patch(countId, { [BINDINGS_ATTR]: { className: { source: "test" } } });
    expect(transformPostComments(canvas.codec, link!.name)(view.state, undefined, view)).toBe(
      false,
    );
    await flush(340);
    const boundCalls = calls(countId);
    await refresh({ draft: { ...context.draft!, title: "绑定仍刷新" } });
    expect(calls(countId)).toBeGreaterThan(boundCalls);
    await select(linkId);
    await patch(linkId, { [BINDINGS_ATTR]: { elements: { source: "test" } } });
    expect(
      sidebar.querySelector<HTMLButtonElement>(
        `.npe-elements button[aria-label="${__("Elements.Options")}"]`,
      )?.disabled,
    ).toBe(true);
    await patch(linkId, { [BINDINGS_ATTR]: null });
    view.setProps({ editable: () => false });
    store.notify(view.state.tr);
    await flush();
    expect(
      sidebar.querySelector<HTMLButtonElement>(
        `.npe-elements button[aria-label="${__("Elements.Options")}"]`,
      )?.disabled,
    ).toBe(true);
    view.setProps({ editable: () => true });
    const stored = JSON.stringify(canvas.getTree());
    expect(stored).not.toMatch(/runtime|ownerA|ownerB|lateRuntime|post-comments-link-pseudo-link/);
    const exported = document.createElement("div");
    exported.append(
      DOMSerializer.fromSchema(view.state.schema).serializeFragment(view.state.doc.content),
    );
    expect(exported.textContent).not.toMatch(/runtime|ownerA|ownerB|lateRuntime/);
  } finally {
    render(null, sidebar);
    render(null, toolbar);
    canvas.destroy();
    mount.remove();
    sidebar.remove();
    toolbar.remove();
  }
}, 20000);

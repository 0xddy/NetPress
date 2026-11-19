import { __, type Block, type PreviewResult } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { DOMSerializer } from "prosemirror-model";
import { closeHistory, undo, redo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BINDINGS_ATTR } from "../schema/schema";
import { CORE_BLOCKS } from "../schema/definitions";
import { BlockPanel } from "../inspector/BlockPanel";
import { BlockTools } from "../toolbar/BlockTools";
import { findById } from "../serialize/ids";
import { createStore } from "../ui/store";
import { POST_DISCUSSION_CHANGED } from "../post-discussion";
import { createPostStore, emptyPost } from "../app/post";
import { createModuleRegistry } from "../plugins/modules";
import { insertBlockWith } from "./blocks";
import { createCanvas } from "./create";
import { queryPreviewKey } from "./query";

it("评论表单整场景：原生只读示意、讨论历史、共用样式与查询文章隔离", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const definition = CORE_BLOCKS.find((item) => item.name === "core/post-comments-form")!;
  let discussion = { contentType: "post", commentsOpen: false, supportsComments: true };
  let hold = false;
  let fail = false;
  const pending: {
    block: Block;
    signal?: AbortSignal | undefined;
    resolve: (result: PreviewResult) => void;
  }[] = [];
  const listeners = new Set<() => void>();
  const result = (block: Block): PreviewResult => ({
    html: `<ul class="np-post-template">${[0, 1].map((index) => `<li><div class="wp-block-post-comments-form" data-np-comment-owner="${block.id}-${index}" data-np-comment-type="${block.id === "q-b" ? "page" : "post"}" data-np-comments-supported="${block.id !== "q-b"}" data-np-comments-open="${index === 0 ? "closed" : "open"}"><form action="/runtime"><input name="runtime"></form></div></li>`).join("")}</ul>`,
    styles: [],
    cacheTags: [],
  });
  const preview = vi.fn(async (block: Block, signal?: AbortSignal): Promise<PreviewResult> => {
    if (fail) throw new Error("offline");
    if (hold) return new Promise((resolve) => pending.push({ block, signal, resolve }));
    return result(block);
  });
  const query = (key: string): Block => ({
    id: `q-${key}`,
    type: "core/query",
    children: [
      {
        id: `t-${key}`,
        type: "core/post-template",
        children: [{ id: `f-${key}`, type: definition.name }],
      },
    ],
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
        { id: "body", type: "core/paragraph", attrs: { text: "正文" } },
        { id: "second", type: definition.name },
        query("a"),
        query("b"),
      ],
    },
    discussion: {
      get: () => discussion,
      setOpen: (open) => {
        post.edit({ commentsOpen: open });
        discussion = { ...discussion, commentsOpen: open };
        canvas.events.dispatchEvent(new Event(POST_DISCUSSION_CHANGED));
      },
    },
    plugins: {
      preview: {
        render: preview,
        subscribe: (listener) => {
          listeners.add(listener);
          return () => {
            listeners.delete(listener);
          };
        },
      },
      modules: createModuleRegistry(),
      host: {
        apiBase: "/api/form-test",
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
  const post = createPostStore({
    context: { ...canvas.plugins!.host, page: { url: "/admin/content/post/3", title: "编辑", pluginId: "netpress" } },
    data: {
      type: { name: "post", label: "文章", icon: "post", supports: ["body", "comments"] },
      contentId: 3, can: { publish: true, delete: true, editOthers: true, unfilteredHtml: true },
      taxonomies: [], templates: [], authors: [],
      site: { name: "测试", url: "http://np.test", dateFormat: "yyyy-MM-dd", timeFormat: "HH:mm", timeZone: "UTC", weekStart: 1 },
      urls: { list: "/admin/content/post", new: "/new", edit: "/edit/{id}", classic: null, revisions: null, patterns: null },
      newerAutosave: null, metaBoxes: null,
    },
    initial: { ...emptyPost("post"), id: 3, commentsOpen: false, body: canvas.getTree() },
    getBody: () => canvas.getTree(),
  });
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
  const flush = async () => {
    await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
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
  const click = async (target: HTMLElement | null | undefined) => {
    expect(target).toBeTruthy();
    await act(() => target!.click());
    await flush();
  };
  const refresh = async () => {
    canvas.events.dispatchEvent(new Event(POST_DISCUSSION_CHANGED));
    await flush();
  };
  const escape = async () => {
    document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await flush();
  };
  try {
    expect(definition.content.kind).toBe("none");
    expect(definition.supports).toMatchObject({ fontFamily: false, textDecoration: false });
    expect(insertBlockWith(canvas.codec, definition, undefined, 0)(view.state, view.dispatch)).toBe(
      true,
    );
    const id = canvas.getTree().blocks[0]!.id!;
    await flush();
    expect(root(id).textContent).toContain(__("PostCommentsForm.NotEnabledForItem"));
    const before = canvas.getTree(),
      doc = view.state.doc;
    const enable = root(id).querySelector<HTMLButtonElement>("button")!;
    expect(enable.tabIndex).toBe(0);
    expect(enable.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true }))).toBe(false);
    await click(enable);
    expect(discussion.commentsOpen).toBe(true);
    expect(post.current().commentsOpen).toBe(true);
    expect(post.isDirty()).toBe(true);
    expect(canvas.getTree()).toEqual(before);
    expect(view.state.doc.eq(doc)).toBe(true);
    for (const key of [id, "second"]) {
      const dom = root(key),
        textarea = dom.querySelector("textarea")!,
        form = dom.querySelector("form")!;
      expect(dom.querySelector("h3")?.textContent).toBe(__("PostCommentsForm.LeaveReply"));
      expect(textarea.readOnly).toBe(true);
      expect(textarea.cols).toBe(45);
      expect(textarea.rows).toBe(8);
      expect(dom.querySelector("label")?.htmlFor).toBe(textarea.id);
      expect(dom.querySelector(`[id="${dom.getAttribute("aria-describedby")}"]`)?.textContent).toBe(
        __("PostCommentsForm.DisabledInEditor"),
      );
      expect(dom.querySelector('input[type="submit"]')?.getAttribute("aria-disabled")).toBe("true");
      expect(form.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }))).toBe(
        false,
      );
      expect(
        dom
          .querySelector("input")!
          .dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true })),
      ).toBe(false);
      expect(dom.querySelector('[contenteditable="true"]')).toBeNull();
    }
    expect(undo(view.state, view.dispatch)).toBe(true);
    await flush();
    expect(discussion.commentsOpen).toBe(false);
    expect(post.current().commentsOpen).toBe(false);
    expect(post.isDirty()).toBe(false);
    expect(canvas.getTree()).toEqual(before);
    expect(root("second").querySelector("textarea")).toBeNull();
    expect(redo(view.state, view.dispatch)).toBe(true);
    await flush();
    expect(discussion.commentsOpen).toBe(true);
    expect(canvas.getTree()).toEqual(before);
    const sent: Record<string, unknown>[] = [];
    const fetcher = vi.spyOn(globalThis, "fetch").mockImplementation(async (_url, options) => {
      const payload = JSON.parse(String(options?.body)) as Record<string, unknown>;
      sent.push(payload);
      return new Response(JSON.stringify({ ...post.current(), ...payload, version: 2 }), { headers: { "Content-Type": "application/json" } });
    });
    try {
      expect((await post.save("save")).ok).toBe(true);
      expect(sent).toHaveLength(1);
      expect(sent[0]!.commentsOpen).toBe(true);
      expect(sent[0]!.body).toEqual(before);
      expect(post.isDirty()).toBe(false);
    } finally { fetcher.mockRestore(); }
    discussion = { ...discussion, commentsOpen: false };
    await refresh();
    view.setProps({ editable: () => false });
    await refresh();
    expect(root(id).querySelector<HTMLButtonElement>("button")?.disabled).toBe(true);
    await click(root(id).querySelector("button"));
    expect(discussion.commentsOpen).toBe(false);
    view.setProps({ editable: () => true });
    discussion = { contentType: "page", commentsOpen: false, supportsComments: false };
    await refresh();
    expect(root(id).textContent).toContain("page");
    expect(root(id).querySelector("button")).toBeNull();
    discussion = { contentType: "post", commentsOpen: true, supportsComments: true };
    await refresh();
    await select(id);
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
    expect(sidebar.querySelector(`#npe-${id}-textAlign`)).toBeNull();
    expect(sidebar.querySelector(".npe-typography")).not.toBeNull();
    await click(
      toolbar.querySelector<HTMLElement>(`button[aria-label="${__("BlockTools.AlignText")}"]`),
    );
    await click(
      [...document.querySelectorAll<HTMLElement>('[role="menuitemradio"]')].find((el) =>
        el.textContent?.includes(__("BlockTools.AlignTextRight")),
      ),
    );
    expect(found(id).node.attrs.textAlign).toBe("right");
    expect(root(id).style.textAlign).toBe("right");
    await click(
      sidebar.querySelector<HTMLElement>('.npe-typography__choices button[role="radio"]'),
    );
    expect(found(id).node.attrs.fontSize).toBe("small");
    await patch(id, {
      customFontSize: "23px",
      elements: { heading: { color: { text: "#123456" } }, link: { color: { text: "#abcdef" } } },
    });
    expect(root(id).style.fontSize).toBe("var(--npe-font-size-23px,23px)");
    const headingButton = [
      ...sidebar.querySelectorAll<HTMLButtonElement>(".npe-elements__button"),
    ].find((el) => el.textContent === __("Elements.Heading"));
    await click(headingButton);
    // 原生共享标题颜色面板同时提供文字、背景和渐变，评论表单沿用同一能力。
    expect(document.querySelector(".npe-elements__popover")?.textContent).toContain(
      __("Supports.Background"),
    );
    expect(document.querySelector(".npe-elements__popover")?.textContent).toContain(
      __("GradientRow.Gradient"),
    );
    await click(
      document.querySelector<HTMLElement>(
        '.npe-elements__popover .npe-color-palette__option[aria-label="蓝色"]',
      ),
    );
    expect(found(id).node.attrs.elements.heading.color.text).toBe("var:preset|color|blue");
    await escape();
    await click(
      [...sidebar.querySelectorAll<HTMLButtonElement>(".npe-elements__button")].find(
        (el) => el.textContent === __("Elements.Link"),
      ),
    );
    expect([...document.querySelectorAll('[role="tab"]')].map((el) => el.textContent)).toContain(
      __("Elements.Hover"),
    );
    await escape();
    await click(
      toolbar.querySelector<HTMLElement>(`button[aria-label="${__("MoreMenu.Options")}"]`),
    );
    expect(
      [...document.querySelectorAll('[role^="menuitem"]')].some(
        (el) => el.textContent === __("BlockHtml.Edit"),
      ),
    ).toBe(false);
    await escape();
    await patch(id, { [BINDINGS_ATTR]: { elements: { source: "test" } } });
    expect(
      [...sidebar.querySelectorAll<HTMLButtonElement>(".npe-elements__button")].every(
        (el) => el.disabled,
      ),
    ).toBe(true);
    expect(root(id).classList.contains("npe-bound-block")).toBe(true);
    const boundForm = root(id).querySelector("form")!;
    expect(boundForm).not.toBeNull();
    const boundSubmit = new SubmitEvent("submit", { bubbles: true, cancelable: true });
    boundForm.dispatchEvent(boundSubmit);
    expect(boundSubmit.defaultPrevented).toBe(true);
    await patch(id, { [BINDINGS_ATTR]: null });
    view.setProps({ editable: () => false });
    store.notify(view.state.tr);
    await flush();
    expect(
      [...sidebar.querySelectorAll<HTMLButtonElement>(".npe-elements__button")].every(
        (el) => el.disabled,
      ),
    ).toBe(true);
    view.setProps({ editable: () => true });
    expect(root("f-a").textContent).toContain(__("PostCommentsForm.NotEnabledForItem"));
    expect(root("f-a").querySelector("button")).toBeNull();
    expect(root("f-b").textContent).toContain("page");
    expect(root("f-b").querySelector("button")).toBeNull();
    view.dispatch(view.state.tr.setMeta(queryPreviewKey, { pos: found("q-a").pos, index: 1 }));
    await flush();
    expect(root("f-a").querySelector("textarea")).not.toBeNull();
    expect(root("f-b").querySelector("textarea")).toBeNull();
    hold = true;
    listeners.forEach((listener) => listener());
    await flush();
    const late = pending
      .filter((item) => item.block.children?.[0]?.children?.[0]?.id === "f-a")
      .at(-1)!;
    expect(late).toBeTruthy();
    hold = false;
    view.dispatch(view.state.tr.setMeta(queryPreviewKey, { pos: found("q-a").pos, index: 0 }));
    await flush();
    expect(late.signal?.aborted).toBe(true);
    late.resolve(result(late.block));
    await flush();
    expect(root("f-a").querySelector("textarea")).toBeNull();
    expect(discussion.commentsOpen).toBe(true);
    fail = true;
    listeners.forEach((listener) => listener());
    await flush();
    expect(root("f-a").textContent).toContain(__("Preview.PreviewFailed"));
    await select("f-a");
    await refresh();
    await select(id);
    expect(root("f-a").textContent).toContain(__("Preview.PreviewFailed"));
    expect(root("f-a").getAttribute("aria-busy")).toBeNull();
    fail = false;
    await click(root("f-a").querySelector("button"));
    expect(root("f-a").textContent).toContain(__("PostCommentsForm.NotEnabledForItem"));
    expect(JSON.stringify(canvas.getTree())).not.toMatch(
      /runtime|np-comment-owner|comment_status|npe-comment/,
    );
    const exported = document.createElement("div");
    exported.append(
      DOMSerializer.fromSchema(view.state.schema).serializeFragment(view.state.doc.content),
    );
    expect(exported.innerHTML).not.toMatch(/textarea|runtime|np-comment-owner|comment-form/);
    const regionMount = document.body.appendChild(document.createElement("div"));
    const region = createCanvas(regionMount, {
      definitions: CORE_BLOCKS,
      tree: { v: 1, blocks: [{ id: "region", type: definition.name }] },
    });
    expect(region.view.dom.querySelector("textarea")?.readOnly).toBe(true);
    expect(region.view.dom.querySelector("button")).toBeNull();
    region.destroy();
    regionMount.remove();
  } finally {
    render(null, sidebar);
    render(null, toolbar);
    canvas.destroy();
    mount.remove();
    sidebar.remove();
    toolbar.remove();
  }
}, 20000);

import { __, type Block } from "@netpress/editor-sdk";
import { act } from "preact/test-utils";
import { closeHistory, undo, redo } from "prosemirror-history";
import { expect, it, vi } from "vitest";
import type { MountContext } from "../context";
import { CORE_BLOCKS } from "../schema/definitions";
import { BINDINGS_ATTR } from "../schema/schema";
import { createCanvas } from "../canvas/create";
import { findById } from "../serialize/ids";
import { saveDraft } from "./actions";
import type { EditorPageData } from "./data";
import { startApp, type MountedApp } from "./mount";
import { emptyPost } from "./post";

it("查询评论整场景：真实画布历史、相关文章审阅、排除与冲突重读、部分保存和并发撤销", async () => {
  vi.useFakeTimers();
  vi.stubGlobal("matchMedia", (query: string) => ({
    matches: query.includes("prefers-reduced-motion"),
    addEventListener() {},
    removeEventListener() {},
  }));
  const context: MountContext = {
    apiBase: "/api/related",
    csrf: { header: "X-Csrf", token: "token" },
    user: { id: 1, name: "作者", capabilities: [] },
    locale: "zh-CN",
    page: { url: "/admin/content/posts/7", title: "编辑", pluginId: "netpress" },
  };
  const data: EditorPageData = {
    type: { name: "posts", label: "文章", icon: "posts", supports: ["body", "comments"] },
    contentId: 7,
    can: { publish: true, delete: true, editOthers: true, unfilteredHtml: true },
    taxonomies: [],
    templates: [],
    authors: [],
    site: {
      name: "测试",
      url: "http://np.test",
      dateFormat: "yyyy-MM-dd",
      timeFormat: "HH:mm",
      timeZone: "UTC",
      weekStart: 1,
    },
    urls: {
      list: "/admin/content/posts",
      new: "/new",
      edit: "/edit/{id}",
      classic: null,
      revisions: null,
      patterns: null,
    },
    newerAutosave: null,
    metaBoxes: null,
  };
  const query = (id: string): Block => ({
    id,
    type: "core/query",
    children: [
      {
        id: `t-${id}`,
        type: "core/post-template",
        children: [{ id: `f-${id}`, type: "core/post-comments-form" }],
      },
    ],
  });
  const body = {
    v: 1 as const,
    blocks: [
      { id: "text", type: "core/paragraph", attrs: { text: "正文" } },
      ...["a", "duplicate", "b", "same", "denied", "unsupported", "invalid"].map(query),
    ],
  };
  const versions = new Map([
    [21, 3],
    [22, 4],
  ]);
  const savedOpen = new Map([
    [21, false],
    [22, false],
  ]);
  let failure: "offline" | "conflict" | null = "offline";
  let hold = false;
  let revoked = false;
  let release: (() => void) | undefined;
  const writes: { id: number; payload: Record<string, unknown> }[] = [];
  const json = (value: unknown, status = 200) =>
    new Response(JSON.stringify(value), {
      status,
      headers: { "Content-Type": "application/json" },
    });
  vi.stubGlobal(
    "fetch",
    vi.fn<typeof fetch>(async (url, init) => {
      const path = String(url);
      if (path.endsWith("/blocks/render")) {
        const { block } = JSON.parse(String(init?.body)) as { block: Block };
        const name = block.id;
        const id =
          name === "b"
            ? 22
            : name === "same"
              ? 7
              : name === "denied"
                ? 23
                : name === "unsupported"
                  ? 24
                  : 21;
        const lostCapability = revoked && (id === 22 || id === 7);
        const marker = `<div data-np-comment-owner="${name === "invalid" ? "21oops" : id}" data-np-comment-type="posts" data-np-comment-version="${versions.get(id) ?? 1}" data-np-comment-title="文章${id}" data-np-comment-editable="${name !== "denied" && !lostCapability}" data-np-comments-supported="${name !== "unsupported" && !lostCapability}" data-np-comments-open="closed"><form action="/runtime"><input name="runtime"></form></div>`;
        return json({
          html: `<ul class="np-post-template"><li>${marker}</li></ul>`,
          styles: [],
          cacheTags: [],
        });
      }
      const id = Number(path.split("/").at(-1));
      if (init?.method === "PUT") {
        const payload = JSON.parse(String(init.body)) as Record<string, unknown>;
        writes.push({ id, payload });
        if (id === 22 && failure)
          return json({ detail: failure }, failure === "conflict" ? 409 : 503);
        if (hold)
          await new Promise<void>((resolve) => {
            release = resolve;
          });
        versions.set(id, (versions.get(id) ?? 1) + 1);
        savedOpen.set(id, payload.commentsOpen as boolean);
        return json(
          id === 7
            ? { ...emptyPost("posts"), id, ...payload, version: versions.get(id) }
            : { version: versions.get(id), commentsOpen: payload.commentsOpen },
        );
      }
      if ((id === 21 || id === 22) && (!init?.method || init.method === "GET"))
        return json({
          version: versions.get(id),
          commentsOpen: savedOpen.get(id),
          title: `文章${id}`,
        });
      return json({ items: [] });
    }),
  );
  const host = document.body.appendChild(document.createElement("div"));
  let mounted: MountedApp | undefined;
  const flush = async () =>
    act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });
  const click = async (target: HTMLElement | null | undefined) => {
    expect(target).toBeTruthy();
    await act(async () => target!.click());
    await flush();
  };
  try {
    await act(async () => {
      mounted = startApp(
        host,
        context,
        data,
        [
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
        { ...emptyPost("posts"), id: 7, commentsOpen: false, body },
      );
    });
    await flush();
    const app = mounted!.services,
      canvas = app.store.canvas,
      view = canvas.view,
      related = canvas.relatedDiscussions!;
    const root = (name: string) =>
      view.nodeDOM(findById(view.state.doc, `f-${name}`)!.pos) as HTMLElement;
    const enable = (name: string) => click(root(name).querySelector("button"));
    const review = () => host.querySelector<HTMLElement>(".npe-site-changes")!;
    const button = (label: string) =>
      [...review().querySelectorAll<HTMLButtonElement>("button")].find(
        (item) => item.textContent === label,
      );
    const save = () =>
      click(review().querySelector<HTMLElement>(".npe-publish-panel__header-publish button"));
    const shortcut = async () => {
      await act(async () => {
        document.dispatchEvent(
          new KeyboardEvent("keydown", {
            key: "s",
            ctrlKey: true,
            bubbles: true,
            cancelable: true,
          }),
        );
      });
      await flush();
    };
    const history = async (command: typeof undo) => {
      await act(async () => {
        expect(command(view.state, view.dispatch)).toBe(true);
      });
      await flush();
    };
    const baseline = canvas.getTree();
    expect(root("denied").querySelector<HTMLButtonElement>("button")?.disabled).toBe(true);
    await enable("denied");
    expect(related.pending).toHaveLength(0);
    expect(root("unsupported").querySelector("button")).toBeNull();
    expect(root("invalid").querySelector("button")).toBeNull();
    expect(view.dom.querySelector('[name="runtime"]')).toBeNull();
    await enable("a");
    expect(related.pending.map((item) => item.key)).toEqual(["posts:21"]);
    expect(root("duplicate").querySelector("textarea")?.readOnly).toBe(true);
    expect(app.post.isDirty()).toBe(false);
    await history(undo);
    expect(related.pending).toHaveLength(0);
    expect(root("duplicate").querySelector("textarea")).toBeNull();
    const cleanLeave = new Event("beforeunload", { cancelable: true });
    window.dispatchEvent(cleanLeave);
    expect(cleanLeave.defaultPrevented).toBe(false);
    await history(redo);
    await enable("b");
    expect(canvas.getTree()).toEqual(baseline);
    const leave = new Event("beforeunload", { cancelable: true });
    window.dispatchEvent(leave);
    expect(leave.defaultPrevented).toBe(true);
    await shortcut();
    expect(review()).toBeTruthy();
    expect(review().querySelectorAll('input[type="checkbox"]:checked')).toHaveLength(2);
    await click(button(__("Common.Cancel")));
    expect(related.pending).toHaveLength(2);
    await act(async () => {
      expect(await saveDraft(app)).toBe(false);
    });
    await flush();
    expect(writes).toHaveLength(0);
    const exclude = [...review().querySelectorAll<HTMLInputElement>('input[type="checkbox"]')][1]!;
    await click(exclude);
    await save();
    expect(writes.map((item) => item.id)).toEqual([21]);
    expect(related.pending.map((item) => item.key)).toEqual(["posts:22"]);
    await history(undo);
    await history(undo);
    await enable("b");
    expect(related.pending).toHaveLength(2);
    await shortcut();
    await save();
    expect(writes.slice(1).map((item) => item.id)).toEqual([21, 22]);
    expect(review().textContent).toContain("offline");
    expect(related.pending).toHaveLength(1);
    failure = "conflict";
    await save();
    expect(related.read("posts:22")?.conflict).toBe(true);
    versions.set(22, 8);
    await click(button(__("RelatedDiscussions.ReloadConflict")));
    expect(related.read("posts:22")?.owner.version).toBe(8);
    expect(related.read("posts:22")?.commentsOpen).toBe(true);
    expect(related.read("posts:22")?.conflict).toBe(false);
    failure = null;
    hold = true;
    await save();
    expect(related.busy).toBe(true);
    // 网络保存期间仍允许画布撤销；响应只推进基线，保留后来作出的关闭选择。
    await history(undo);
    expect(related.read("posts:22")?.commentsOpen).toBe(false);
    await act(async () => release!());
    await flush();
    hold = false;
    expect(related.pending).toHaveLength(1);
    expect(related.pending[0]?.commentsOpen).toBe(false);
    await shortcut();
    await save();
    expect(related.pending).toHaveLength(0);
    expect(writes.at(-1)).toEqual({ id: 22, payload: { version: 9, commentsOpen: false } });
    // 同一文章沿当前文章端口，不产生第二份相关文章草稿。
    await enable("same");
    expect(app.post.current().commentsOpen).toBe(true);
    expect(related.read("posts:7")).toBeUndefined();
    await history(undo);
    expect(app.post.isDirty()).toBe(false);
    const overlayHost = document.body.appendChild(document.createElement("div"));
    const overlay = createCanvas(overlayHost, {
      definitions: [...canvas.codec.definitions.values()],
      tree: {
        v: 1,
        blocks: [query("same"), { id: "region-form", type: "core/post-comments-form" }],
      },
      plugins: canvas.plugins!,
      relatedDiscussions: related,
      queryDiscussion: canvas.discussion!,
    });
    try {
      await flush();
      const overlayForm = () =>
        overlay.view.nodeDOM(findById(overlay.view.state.doc, "f-same")!.pos) as HTMLElement;
      expect(overlayHost.querySelector("[data-block] textarea")).not.toBeNull();
      await click(overlayForm().querySelector("button"));
      expect(app.post.current().commentsOpen).toBe(true);
      expect(root("same").querySelector("textarea")).not.toBeNull();
      expect(related.read("posts:7")).toBeUndefined();
      await act(async () => {
        expect(undo(overlay.view.state, overlay.view.dispatch)).toBe(true);
      });
      await flush();
      expect(app.post.current().commentsOpen).toBe(false);
      expect(root("same").querySelector("textarea")).toBeNull();
      expect(overlayForm().querySelector("textarea")).toBeNull();
      await enable("same");
      expect(overlayForm().querySelector("textarea")).not.toBeNull();
      await history(undo);
      expect(overlayForm().querySelector("textarea")).toBeNull();
    } finally {
      overlay.destroy();
      overlayHost.remove();
    }
    await enable("same");
    await act(async () => {
      expect(await saveDraft(app)).toBe(true);
    });
    await flush();
    expect(writes.at(-1)?.id).toBe(7);
    expect(writes.at(-1)?.payload.commentsOpen).toBe(true);
    expect(writes.at(-1)?.payload.body).toEqual(baseline);
    expect(app.post.isDirty()).toBe(false);
    await enable("b");
    await shortcut();
    await click(button(__("RelatedDiscussions.Discard")));
    expect(related.pending).toHaveLength(0);
    await click(button(__("Common.Cancel")));
    // 已暂存文章丢失能力后，预览刷新撤销写权限，保存不发PUT，仍能丢弃。
    await enable("b");
    expect(related.pending).toHaveLength(1);
    revoked = true;
    await act(async () =>
      canvas.plugins!.preview.setContext!({
        ...canvas.plugins!.preview.getContext!(),
        contentVersion: 999,
      }),
    );
    await flush();
    expect(related.read("posts:22")?.owner.editable).toBe(false);
    expect(root("b").querySelector("textarea")).toBeNull();
    expect(root("b").querySelector("button")).toBeNull();
    expect(root("same").querySelector("textarea")).toBeNull();
    expect(root("same").querySelector("button")).toBeNull();
    const beforeDeniedSave = writes.length;
    await shortcut();
    await save();
    expect(writes).toHaveLength(beforeDeniedSave);
    expect(review().textContent).toContain(__("RelatedDiscussions.CannotEdit"));
    expect(related.pending).toHaveLength(1);
    await click(button(__("RelatedDiscussions.Discard")));
    expect(related.pending).toHaveLength(0);
    await click(button(__("Common.Cancel")));
    await history(undo);
    await history(redo);
    expect(related.pending).toHaveLength(0);
    revoked = false;
    await act(async () =>
      canvas.plugins!.preview.setContext!({
        ...canvas.plugins!.preview.getContext!(),
        contentVersion: 1000,
      }),
    );
    await flush();
    expect(related.read("posts:22")?.owner.editable).toBe(true);
    expect(root("same").querySelector("textarea")).not.toBeNull();
    // 无权限、只读画布和来源绑定均不可创建修改。
    view.setProps({ editable: () => false });
    await enable("b");
    expect(related.pending).toHaveLength(0);
    view.setProps({ editable: () => true });
    const target = findById(view.state.doc, "f-b")!;
    await act(async () =>
      view.dispatch(
        closeHistory(view.state.tr).setNodeMarkup(target.pos, undefined, {
          ...target.node.attrs,
          [BINDINGS_ATTR]: { elements: { source: "test" } },
        }),
      ),
    );
    await flush();
    expect(root("b").querySelector<HTMLButtonElement>("button")?.disabled).toBe(true);
    await enable("b");
    expect(related.pending).toHaveLength(0);
    expect(view.dom.querySelector('[name="runtime"]')).toBeNull();
    expect(JSON.stringify(canvas.getTree())).not.toMatch(/runtime|np-comment-owner|comment_status/);
    for (const { id, payload } of writes)
      if (id !== 7) expect(Object.keys(payload).sort()).toEqual(["commentsOpen", "version"]);
  } finally {
    act(() => mounted?.destroy());
    host.remove();
    window.localStorage.clear();
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
    vi.useRealTimers();
  }
}, 20000);

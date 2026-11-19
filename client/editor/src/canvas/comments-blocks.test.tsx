import { __, type Block } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo, redo, undoDepth } from "prosemirror-history";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS } from "../schema/definitions";
import { BINDINGS_ATTR, nodeName } from "../schema/schema";
import { findById } from "../serialize/ids";
import { blockOf } from "../serialize/json";
import { createStore } from "../ui/store";
import { createBlockNode } from "./blocks";
import { createCanvas } from "./create";
import { queryContext, queryItems } from "./query";

it("评论族集中场景：原生初始树、嵌套回复选择、只读SSR、控件重置与转换历史", async () => {
  const host = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  let failed = false,
    empty = false;
  const preview = vi.fn(async (block: Block) => {
    if (failed) throw new Error("preview-failed");
    const child = block.children?.[0];
    if (child?.type === "core/comments-title" || child?.type === "core/post-comments-form") {
      const body = child.type === "core/comments-title"
        ? `<h2 class="wp-block-comments-title">${empty ? "0 条回应" : "3 条回应"}</h2>`
        : '<div data-np-comment-owner="1" data-np-comment-type="post" data-np-comments-open="open" data-np-comments-supported="true"></div>';
      return { html: `<div class="np-block-comments">${body}</div>`, styles: [], cacheTags: [] };
    }
    const children = child?.children;
    const avatar = children?.length === 1 && children[0]?.type === "core/avatar";
    const row = (id: number, nested = "") => {
      const body = avatar
        ? `<div class="np-block-avatar"><img alt="头像${id}"></div>`
        : `<a href="/comment/${id}">作者${id}</a>`;
      return `<li class="wp-block-comment" data-np-comment-id="${id}" data-np-comment-depth="${id}">${body}${nested}</li>`;
    };
    return {
      html: `<ol class="np-comment-template">${empty ? "" : row(1, `<ol class="children">${row(2, `<ol class="children">${row(3)}</ol>`)}</ol>`)}</ol>`,
      styles: [],
      cacheTags: [],
    };
  });
  const context = {
    apiBase: "/api/comments-scene",
    csrf: { header: "X", token: "t" },
    locale: "zh-CN",
    user: { id: 1, name: "作者", capabilities: [] },
    page: { url: "/editor", title: "编辑", pluginId: "core" },
  };
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        {
          id: "comments",
          type: "core/comments",
          children: [
            {
              id: "template",
              type: "core/comment-template",
              children: [
                { id: "avatar", type: "core/avatar" },
                { id: "author", type: "core/comment-author-name" },
                { id: "date", type: "core/comment-date" },
              ],
            },
            {
              id: "pagination",
              type: "core/comments-pagination",
              children: [
                { id: "previous", type: "core/comments-pagination-previous" },
                { id: "numbers", type: "core/comments-pagination-numbers" },
                { id: "next", type: "core/comments-pagination-next" },
              ],
            },
          ],
        },
        { id: "latest", type: "core/latest-comments" },
        { id: "old-false", type: "core/latest-comments", attrs: { displayExcerpt: false } },
        { id: "old-true", type: "core/latest-comments", attrs: { displayExcerpt: true } },
        {
          id: "modern-full",
          type: "core/latest-comments",
          attrs: { displayExcerpt: false, displayContent: "full" },
        },
        { id: "legacy", type: "core/comments", attrs: { legacy: true } },
        {
          id: "empty",
          type: "core/comments",
          children: [
            { id: "empty-title", type: "core/comments-title" },
            { id: "empty-template", type: "core/comment-template" },
            { id: "empty-pagination", type: "core/comments-pagination" },
            { id: "empty-form", type: "core/post-comments-form" },
          ],
        },
      ],
    },
    plugins: {
      preview: { render: preview },
      modules: createModuleRegistry(),
      host: { ...context, contentId: 1, contentType: "post" },
    },
  });
  const store = createStore(canvas, context),
    view = canvas.view;
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(view, tr);
      store.notify(tr);
    },
  });
  const found = (id: string) => findById(view.state.doc, id)!;
  const flush = async (wait = 0) => {
    await act(() => new Promise((resolve) => setTimeout(resolve, wait)));
  };
  const select = async (id: string) => {
    act(() =>
      view.dispatch(
        view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)),
      ),
    );
    await flush();
    act(() =>
      render(
        <BlockPanel
          store={store}
          announce={() => {}}
          variant="sidebar"
          site={{ dateFormat: "yyyy-MM-dd", timeZone: "UTC" }}
        />,
        sidebar,
      ),
    );
    await flush();
  };
  const press = async (label: string) => {
    const button = Array.from(document.querySelectorAll<HTMLButtonElement>("button")).find(
      (button) =>
        button.getAttribute("aria-label") === label ||
        button.textContent?.trim() === label ||
        button.querySelector(".npe-c-menu__text > span")?.textContent === label,
    );
    expect(button, label).toBeDefined();
    act(() => button!.click());
    await flush();
  };
  try {
    // 旧布尔字段在补默认值前迁移，显式现代模式优先；保存不再携带旧值。
    for (const [id, mode] of [
      ["old-false", "none"],
      ["old-true", "excerpt"],
      ["modern-full", "full"],
    ]) {
      expect(found(id!).node.attrs.displayContent).toBe(mode);
      expect(found(id!).node.attrs.displayExcerpt).toBeNull();
      const serialized = blockOf(canvas.codec, found(id!).node);
      expect(serialized.attrs?.displayContent ?? "excerpt").toBe(mode);
      expect(serialized.attrs?.displayExcerpt).toBeUndefined();
    }
    // 族内图标逐项对应 WP 原生 glyph，插入器、块卡与列表视图共用定义。
    const glyphs = {
      comments: "post-comments",
      "comments-title": "title",
      "comment-template": "layout",
      "comment-author-name": "comment-author-name",
      "comment-date": "post-date",
      "comment-content": "comment-content",
      "comment-edit-link": "comment-edit-link",
      "comment-reply-link": "comment-reply-link",
      "comments-pagination": "query-pagination",
      "comments-pagination-previous": "query-pagination-previous",
      "comments-pagination-numbers": "query-pagination-numbers",
      "comments-pagination-next": "query-pagination-next",
      "latest-comments": "comment",
    };
    for (const [name, glyph] of Object.entries(glyphs)) {
      expect(CORE_BLOCKS.find((item) => item.name === `core/${name}`)?.icon, name).toBe(glyph);
    }
    const root = createBlockNode(
      canvas.codec,
      CORE_BLOCKS.find((item) => item.name === "core/comments")!,
    )!;
    expect(
      Array.from({ length: root.childCount }, (_, index) => root.child(index).type.name),
    ).toEqual(
      ["comments-title", "comment-template", "comments-pagination", "post-comments-form"].map(
        (name) => nodeName(`core/${name}`),
      ),
    );
    expect(root.child(1).firstChild?.firstChild?.firstChild?.attrs.size).toBe(40);
    const template = createBlockNode(
      canvas.codec,
      CORE_BLOCKS.find((item) => item.name === "core/comment-template")!,
    )!;
    expect(template.childCount).toBe(6);
    expect(
      (view.nodeDOM(found("pagination").pos) as HTMLElement).classList.contains(
        "wp-block-comments-pagination",
      ),
    ).toBe(true);
    const numbers = view.nodeDOM(found("numbers").pos) as HTMLElement;
    expect(Array.from(numbers.querySelectorAll(".page-numbers"), (page) => page.textContent))
      .toEqual(["1", "2", "3", "4", "5", "...", "8"]);
    expect(numbers.querySelector('[aria-current="page"]')?.textContent).toBe("3");
    view.dispatch(
      view.state.tr
        .setSelection(TextSelection.create(view.state.doc, found("previous").pos + 1))
        .insertText("更早评论"),
    );
    expect(blockOf(canvas.codec, found("previous").node).attrs?.label).toBe("更早评论");
    undo(view.state, view.dispatch);
    expect(found("previous").node.textContent).toBe("");
    expect(found("empty-template").node.childCount).toBe(0);
    expect(found("empty-pagination").node.childCount).toBe(0);
    expect(queryContext(view.state, found("empty-title").pos)?.template).toBeNull();
    expect(queryContext(view.state, found("empty-form").pos)?.template).toBeNull();
    view.dispatch(
      view.state.tr.delete(
        found("empty").pos + 1,
        found("empty").pos + found("empty").node.nodeSize - 1,
      ),
    );
    expect(found("empty").node.childCount).toBe(0);
    undo(view.state, view.dispatch);
    expect(found("empty-template").node.childCount).toBe(0);
    await flush(50);
    const dom = () => view.nodeDOM(found("template").pos) as HTMLElement;
    expect(dom().querySelectorAll("li[data-np-comment-id]")).toHaveLength(3);
    expect(dom().querySelectorAll("ol.children")).toHaveLength(2);
    const form = view.nodeDOM(found("empty-form").pos) as HTMLElement;
    expect(form.querySelector("form")).not.toBeNull();
    const avatar = view.nodeDOM(found("avatar").pos) as HTMLElement;
    expect(avatar.querySelector("img")?.alt).toBe("头像1");
    expect(avatar.querySelector("li")).toBeNull();
    const before = view.state.doc.toJSON(),
      history = undoDepth(view.state);
    act(() =>
      dom()
        .querySelector<HTMLElement>('[data-np-comment-id="3"] > .npe-comment-template__body')!
        .click(),
    );
    await flush(360);
    expect(queryContext(view.state, found("author").pos)?.index).toBe(2);
    expect(view.state.doc.toJSON()).toEqual(before);
    expect(undoDepth(view.state)).toBe(history);
    expect(dom().querySelectorAll("li[data-np-comment-id]")).toHaveLength(3);
    expect(
      dom().querySelector('[data-np-comment-id="3"] > .npe-query-template__active'),
    ).not.toBeNull();
    expect((view.nodeDOM(found("author").pos) as HTMLElement).textContent).toContain("作者3");
    expect((view.nodeDOM(found("author").pos) as HTMLElement).textContent).not.toContain("作者2");
    expect(avatar.querySelector("img")?.alt).toBe("头像3");
    expect(
      queryItems(
        '<ol class="np-comment-template"><li data-np-comment-id="1"><ol class="np-comment-template"><li data-np-comment-id="9"></li></ol></li></ol>',
        "core/comment-template",
      ),
    ).toHaveLength(1);
    // 评论日期复用原生默认、预设（含相对时间）、自定义与格式说明流程。
    const input = (suffix: string) =>
      sidebar.querySelector<HTMLInputElement>(`[id$="-${suffix}"]`)!;
    const value = async (suffix: string, next: string) => {
      act(() => {
        const control = input(suffix);
        control.value = next;
        control.dispatchEvent(
          new Event(control.tagName === "SELECT" ? "change" : "input", { bubbles: true }),
        );
      });
      await flush();
    };
    await select("author");
    expect(sidebar.textContent).toContain(__("CommentsUI.AuthorLink"));
    expect(input("linkTarget")).not.toBeNull();
    act(() => input("isLink").click());
    await flush();
    expect(input("linkTarget")).toBeNull();
    undo(view.state, view.dispatch);
    await select("author");
    expect(input("linkTarget")).not.toBeNull();
    await select("date");
    expect(input("date-default").checked).toBe(true);
    act(() => input("date-default").click());
    await flush();
    expect(found("date").node.attrs.wpDateFormat).toBe("Y-m-d");
    expect(input("date-format").value).toBe("Y-m-d");
    await value("date-format", "human-diff");
    expect(found("date").node.attrs.wpDateFormat).toBe("human-diff");
    expect(found("date").node.attrs.format).toBeNull();
    undo(view.state, view.dispatch);
    expect(found("date").node.attrs.wpDateFormat).toBe("Y-m-d");
    redo(view.state, view.dispatch);
    await select("date");
    await value("date-format", "custom");
    expect(sidebar.textContent).toContain(__("PostDateSettings.FormatHelp"));
    await value("date-custom", "j F Y");
    expect(found("date").node.attrs.wpDateFormat).toBe("j F Y");
    act(() => input("date-default").click());
    await flush();
    expect(found("date").node.attrs.wpDateFormat).toBeNull();
    expect(input("date-format")).toBeNull();
    undo(view.state, view.dispatch);
    await select("date");
    expect(input("date-custom").value).toBe("j F Y");
    await press(__("GallerySettings.Options"));
    await press(__("GallerySettings.ResetAll"));
    expect(found("date").node.attrs.wpDateFormat).toBeNull();
    expect(found("date").node.attrs.format).toBeNull();
    view.dispatch(
      view.state.tr.setNodeMarkup(found("date").pos, undefined, {
        ...found("date").node.attrs,
        format: "yyyy-MM-dd",
      }),
    );
    await select("date");
    expect(input("date-format").value).toBe("Y-m-d");
    await value("date-format", "Y-n-j");
    expect(found("date").node.attrs.format).toBeNull();
    expect(found("date").node.attrs.wpDateFormat).toBe("Y-n-j");
    view.setProps({ editable: () => false });
    await select("date");
    expect(input("date-default").disabled).toBe(true);
    expect(input("date-format").disabled).toBe(true);
    view.setProps({ editable: () => true });
    view.dispatch(
      view.state.tr.setNodeMarkup(found("date").pos, undefined, {
        ...found("date").node.attrs,
        [BINDINGS_ATTR]: { format: { source: "scene/date" } },
      }),
    );
    await select("date");
    expect(input("date-default").disabled).toBe(true);
    view.dispatch(
      view.state.tr.setNodeMarkup(found("date").pos, undefined, {
        ...found("date").node.attrs,
        [BINDINGS_ATTR]: null,
      }),
    );
    await select("latest");
    act(() => sidebar.querySelector<HTMLInputElement>('[id$="-displayAvatar"]')!.click());
    await flush();
    expect(found("latest").node.attrs.displayAvatar).toBe(false);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(found("latest").node.attrs.displayAvatar).toBe(true);
    expect(redo(view.state, view.dispatch)).toBe(true);
    expect(found("latest").node.attrs.displayAvatar).toBe(false);
    await select("latest");
    await press(__("GallerySettings.Options"));
    await press(__("GallerySettings.ResetAll"));
    expect(found("latest").node.attrs.displayAvatar).toBe(true);
    await select("legacy");
    const depth = undoDepth(view.state);
    await press(__("CommentsUI.Convert"));
    expect(found("legacy").node.attrs.legacy).toBe(false);
    expect(found("legacy").node.childCount).toBe(4);
    expect(
      (view.nodeDOM(found("legacy").pos) as HTMLElement).querySelector(
        '[data-block="core/comment-template"]',
      ),
    ).not.toBeNull();
    expect(undoDepth(view.state)).toBe(depth + 1);
    undo(view.state, view.dispatch);
    expect(found("legacy").node.attrs.legacy).toBe(true);
    view.setProps({ editable: () => false });
    await select("latest");
    expect(sidebar.querySelector<HTMLInputElement>('[id$="-displayAvatar"]')?.disabled).toBe(true);
    // 空结果与失败重试仅改变预览，不回填模板或评论正文。
    view.setProps({ editable: () => true });
    empty = true;
    await select("author");
    const listeners = preview.mock.calls.length;
    view.dispatch(
      view.state.tr
        .setNodeMarkup(found("author").pos, undefined, {
          ...found("author").node.attrs,
          isLink: false,
        })
        .setNodeMarkup(found("empty-title").pos, undefined, {
          ...found("empty-title").node.attrs,
          level: 3,
        }),
    );
    await flush(360);
    expect(preview.mock.calls.length).toBeGreaterThan(listeners);
    expect(dom().textContent).toContain(__("CommandPalette.NoResultsFound"));
    expect(view.nodeDOM(found("empty-title").pos)?.textContent).toContain("0 条回应");
    expect(form.querySelector("form")).not.toBeNull();
    failed = true;
    view.dispatch(
      view.state.tr.setNodeMarkup(found("author").pos, undefined, {
        ...found("author").node.attrs,
        isLink: true,
      }),
    );
    await flush(360);
    expect(dom().textContent).toContain(__("Preview.PreviewFailed"));
    const retry = dom().querySelector<HTMLButtonElement>("button")!;
    failed = false;
    empty = false;
    act(() => retry.click());
    await flush();
    expect(dom().querySelectorAll("li[data-np-comment-id]")).toHaveLength(3);
  } finally {
    render(null, sidebar);
    canvas.destroy();
    host.remove();
    sidebar.remove();
  }
});

import { __, sprintf, type Block, type PreviewResult } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo, undoDepth } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS } from "../schema/definitions";
import { BINDINGS_ATTR } from "../schema/schema";
import { findById } from "../serialize/ids";
import { BlockTools } from "../toolbar/BlockTools";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";

it("最新文章整场景：原生面板、动态预览、布局筛选、重置撤销与过期操作隔离", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const announce = vi.fn();
  let failed = false;
  let delayed = false;
  let release: ((value: PreviewResult) => void) | undefined;
  const preview = vi.fn(async (block: Block) => {
    if (delayed)
      return new Promise<PreviewResult>((resolve) => {
        release = resolve;
      });
    if (failed) throw new Error("preview failed");
    const attrs = block.attrs ?? {};
    const layout = attrs.layout as { type?: string; columnCount?: number } | undefined;
    const grid = layout?.type === "grid";
    const image = attrs.displayFeaturedImage
      ? `<div class="np-block-latest-posts__featured-image${attrs.featuredImageAlign ? ` align${attrs.featuredImageAlign}` : ""}"><img src="/real.jpg" width="300" height="200" alt="真实图片" style="max-width:${attrs.featuredImageSizeWidth ?? 300}px;max-height:${attrs.featuredImageSizeHeight ?? 200}px;"></div>`
      : "";
    const author = attrs.displayAuthor
      ? '<div class="np-block-latest-posts__post-author">作者甲</div>'
      : "";
    const date = attrs.displayPostDate
      ? '<time class="np-block-latest-posts__post-date" datetime="2026-11-05T00:00:00Z">2026年11月5日</time>'
      : "";
    const content = attrs.displayPostContent
      ? `<div class="np-block-latest-posts__post-${attrs.displayPostContentRadio === "full_post" ? "full-content" : "excerpt"}">真实文章内容</div>`
      : "";
    return {
      html: `<ul class="np-block-latest-posts np-block-latest-posts__list${grid ? ` is-grid is-layout-grid columns-${layout?.columnCount ?? 3}` : ""}" data-scene-latest><li>${image}<a class="np-block-latest-posts__post-title" href="/post">文章 ${attrs.postsToShow ?? 5}</a>${author}${date}${content}</li></ul>`,
      styles: grid
        ? [
            `[data-scene-latest].is-layout-grid{grid-template-columns:repeat(${layout?.columnCount ?? 3},minmax(0,1fr))}`,
          ]
        : [],
      cacheTags: [],
    };
  });
  const category = {
    id: 3,
    name: "新闻",
    slug: "news",
    parentId: null,
    count: 1,
    url: "/category/news",
  };
  vi.stubGlobal(
    "fetch",
    vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith("taxonomies/"))
        return Response.json([
          { name: "category", label: "分类", hierarchical: true, isPublic: true },
        ]);
      if (url.includes("media/defaults"))
        return Response.json({
          sizes: [
            { name: "thumbnail", label: "缩略图", width: 150, height: 150 },
            { name: "medium", label: "中等", width: 300, height: 200 },
          ],
        });
      if (url.includes("users"))
        return Response.json({ items: [{ id: 7, name: "作者甲" }], total: 1 });
      return Response.json({ items: [category], page: 1, total: 1, totalPages: 1 });
    }),
  );
  const context = {
    apiBase: "/api/latest-posts-scene",
    csrf: { header: "X", token: "t" },
    locale: "zh-CN",
    user: { id: 1, name: "编辑", capabilities: [] },
    page: { url: "/editor", title: "编辑", pluginId: "core" },
  };
  const canvas = createCanvas(mount, {
    definitions: CORE_BLOCKS,
    announce,
    tree: {
      v: 1,
      blocks: [
        { id: "before", type: "core/paragraph", attrs: { text: "前文" } },
        {
          id: "latest",
          type: "core/latest-posts",
          attrs: { className: "keep", style: { spacing: { padding: { top: "12px" } } } },
        },
        { id: "after", type: "core/paragraph", attrs: { text: "后文" } },
      ],
    },
    plugins: {
      preview: { render: preview },
      modules: createModuleRegistry(),
      host: { ...context, contentId: 1, contentType: "post" },
    },
  });
  const view = canvas.view,
    store = createStore(canvas, context);
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(view, tr);
      store.notify(tr);
    },
  });
  const found = (id = "latest") => findById(view.state.doc, id)!;
  const root = () => view.nodeDOM(found().pos) as HTMLElement;
  const flush = async (previewWait = false) => {
    await act(() => new Promise((resolve) => setTimeout(resolve, previewWait ? 340 : 0)));
  };
  const select = (id = "latest") => {
    act(() =>
      view.dispatch(
        view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)),
      ),
    );
  };
  const patch = (key: string, value: unknown) => {
    act(() =>
      view.dispatch(
        view.state.tr.setNodeAttribute(found().pos, key, value).setMeta("addToHistory", false),
      ),
    );
  };
  const input = (key: string) => sidebar.querySelector<HTMLInputElement>(`[id$="-${key}"]`)!;
  const change = async (key: string, value: string) => {
    act(() => {
      if (key === "displayPostContentRadio") {
        input(key).querySelector<HTMLInputElement>(`input[value="${value}"]`)!.click();
        return;
      }
      input(key).value = value;
      input(key).dispatchEvent(
        new Event(input(key).tagName === "SELECT" ? "change" : "input", { bubbles: true }),
      );
    });
    await flush();
  };
  const toggle = async (key: string) => {
    act(() => input(key).click());
    await flush();
  };
  const press = async (parent: ParentNode, label: string) => {
    const button = [...parent.querySelectorAll<HTMLButtonElement>("button")].find(
      (item) =>
        item.getAttribute("aria-label") === label ||
        item.textContent?.trim() === label ||
        item.querySelector(".npe-c-menu__text > span")?.textContent === label,
    );
    expect(button, label).toBeDefined();
    act(() => button!.click());
    await flush();
  };
  try {
    act(() => {
      render(<BlockPanel store={store} announce={announce} variant="sidebar" />, sidebar);
      render(<BlockTools store={store} container={mount} announce={announce} />, toolbar);
    });
    select();
    await flush(true);
    expect(root().classList.contains("npe-latest-posts")).toBe(true);
    const original = root(),
      before = view.nodeDOM(found("before").pos),
      after = view.nodeDOM(found("after").pos);
    expect(root().querySelector("a")?.textContent).toBe("文章 5");
    expect(
      root().querySelector(
        ".np-block-latest-posts__list > li > .np-block-latest-posts__post-title",
      ),
    ).not.toBeNull();
    expect(root().querySelector("img")).toBeNull();
    expect(
      root()
        .querySelector("a")!
        .dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true })),
    ).toBe(false);
    expect(announce).toHaveBeenCalledWith(__("TermsList.LinksDisabled"));
    expect(sidebar.querySelectorAll(".npe-latest-posts-settings")).toHaveLength(4);
    expect(sidebar.querySelectorAll('input[type="range"]')).toHaveLength(1);
    const depth = undoDepth(view.state);
    await toggle("displayPostContent");
    expect(undoDepth(view.state)).toBe(depth + 1);
    expect(input("excerptLength-range").type).toBe("range");
    expect(input("excerptLength-range").min).toBe("10");
    expect(input("excerptLength-range").max).toBe("100");
    await change("excerptLength-range", "28");
    expect(input("excerptLength").value).toBe("28");
    await change("excerptLength", "27");
    expect(input("excerptLength-range").value).toBe("27");
    await change("displayPostContentRadio", "full_post");
    expect(input("excerptLength")).toBeNull();
    expect(input("excerptLength-range")).toBeNull();
    await toggle("displayPostContent");
    expect(found().node.attrs.excerptLength).toBe(27);
    await toggle("displayPostContent");
    await change("displayPostContentRadio", "excerpt");
    expect(input("excerptLength").value).toBe("27");
    await toggle("displayAuthor");
    await toggle("displayPostDate");
    await toggle("displayFeaturedImage");
    await flush(true);
    expect(
      root().querySelector(".np-block-latest-posts__featured-image img")?.getAttribute("src"),
    ).toBe("/real.jpg");
    expect(root().querySelector(".np-block-latest-posts__post-author")?.textContent).toBe("作者甲");
    expect(
      root().querySelector(".np-block-latest-posts__post-date")?.getAttribute("datetime"),
    ).toBe("2026-11-05T00:00:00Z");
    expect(root().querySelector(".np-block-latest-posts__post-excerpt")?.textContent).toBe(
      "真实文章内容",
    );
    await change("featuredImageSizeSlug", "medium");
    expect(input("featuredImageSizeWidth").min).toBe("1");
    await change("featuredImageSizeWidth", "0");
    expect(found().node.attrs.featuredImageSizeWidth).toBeNull();
    await change("featuredImageSizeWidth", "123");
    await change("featuredImageSizeHeight", "89");
    const imageSection = () =>
      sidebar.querySelectorAll<HTMLElement>(".npe-latest-posts-settings")[2]!;
    const imageDepth = undoDepth(view.state);
    await press(imageSection(), "50%");
    expect(found().node.attrs.featuredImageSizeWidth).toBe(150);
    expect(found().node.attrs.featuredImageSizeHeight).toBe(100);
    expect(undoDepth(view.state)).toBe(imageDepth + 1);
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.featuredImageSizeWidth).toBe(123);
    expect(found().node.attrs.featuredImageSizeHeight).toBe(89);
    for (const [label, value] of [
      ["Labels.Left", "left"],
      ["Main.AlignCenter", "center"],
      ["Labels.Right", "right"],
      ["ButtonGroupLayout.None", null],
    ] as const) {
      await press(input("featuredImageAlign"), __(label));
      expect(found().node.attrs.featuredImageAlign).toBe(value);
    }
    await press(input("featuredImageAlign"), __("Labels.Right"));
    const imageBeforeReset = canvas.getTree();
    await press(
      imageSection(),
      sprintf(__("QueryPanel.Options"), __("LatestPosts.FeaturedImage")),
    );
    await press(document.body, __("LatestPosts.ImageAlign"));
    expect(found().node.attrs.featuredImageAlign).toBeNull();
    expect(found().node.attrs.featuredImageSizeWidth).toBe(123);
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(canvas.getTree()).toEqual(imageBeforeReset);
    expect(
      [...input("featuredImageSizeSlug").querySelectorAll("option")].some(
        (option) => option.value === "full",
      ),
    ).toBe(false);
    await toggle("addLinkToFeaturedImage");
    await toggle("displayFeaturedImage");
    expect(found().node.attrs.featuredImageSizeWidth).toBe(123);
    await toggle("displayFeaturedImage");
    await press(input("selectedAuthor"), __("MediaControl.Select"));
    await flush(true);
    const author = sidebar.querySelector<HTMLElement>('[role="option"]')!;
    expect(author.textContent).toContain("作者甲");
    act(() => {
      author.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true }));
    });
    await flush();
    expect(found().node.attrs.selectedAuthor).toBe(7);
    await change("order", "title/asc");
    expect(input("postsToShow-range").type).toBe("range");
    expect(input("postsToShow-range").min).toBe("1");
    expect(input("postsToShow-range").max).toBe("100");
    await change("postsToShow-range", "8");
    expect(input("postsToShow").value).toBe("8");
    act(() => input("categories").focus());
    await flush(true);
    const suggestion = sidebar.querySelector<HTMLElement>(".npe-query-terms__option")!;
    expect(suggestion.textContent).toBe("新闻");
    act(() => suggestion.click());
    await flush(true);
    expect(found().node.attrs.categories).toEqual([{ id: 3, name: "新闻" }]);
    expect(root().textContent).toContain("文章 8");
    await press(toolbar, __("LatestPosts.Grid"));
    expect(found().node.attrs.layout).toMatchObject({ type: "grid", columnCount: 3 });
    await flush(true);
    expect(
      root().querySelector("ul.np-block-latest-posts.is-grid.is-layout-grid.columns-3 > li"),
    ).not.toBeNull();
    expect(root().querySelector("style[data-np-preview-styles]")?.textContent).toContain(
      "grid-template-columns:repeat(3",
    );
    await press(sidebar, __("Cover.Styles"));
    await change("columns", "4");
    expect(found().node.attrs.layout).toMatchObject({ columnCount: 4 });
    await press(sidebar, __("Cover.Settings"));
    await press(toolbar, __("LatestPosts.List"));
    expect(found().node.attrs.layout).toMatchObject({ type: "default", columnCount: 4 });
    const sections = () => [...sidebar.querySelectorAll<HTMLElement>(".npe-latest-posts-settings")];
    const resetLabels = [
      ["LatestPosts.Content", "LatestPosts.DisplayContent"],
      ["LatestPosts.Metadata", "LatestPosts.DisplayAuthor"],
      ["LatestPosts.FeaturedImage", "LatestPosts.DisplayImage"],
      ["LatestPosts.Sorting", "LatestPosts.SortFilter"],
    ] as const;
    for (const [index, [groupLabel, itemLabel]] of resetLabels.entries()) {
      const saved = canvas.getTree();
      const options = sprintf(__("QueryPanel.Options"), __(groupLabel));
      await press(sections()[index]!, options);
      await press(document.body, __(itemLabel));
      act(() => {
        undo(view.state, view.dispatch);
      });
      await flush();
      expect(canvas.getTree()).toEqual(saved);
      await press(sections()[index]!, options);
      await press(document.body, __("GallerySettings.ResetAll"));
      expect(found().node.attrs.className).toBe("keep");
      expect(found().node.attrs.style).toEqual({ spacing: { padding: { top: "12px" } } });
      act(() => {
        undo(view.state, view.dispatch);
      });
      await flush();
      expect(canvas.getTree()).toEqual(saved);
    }
    expect(root()).toBe(original);
    const stale = input("postsToShow");
    select("after");
    await flush();
    act(() => {
      stale.value = "17";
      stale.dispatchEvent(new Event("input", { bubbles: true }));
    });
    expect(found().node.attrs.postsToShow).toBe(8);
    select();
    await flush();
    view.setProps({ editable: () => false });
    store.notify();
    await flush();
    expect(input("postsToShow").disabled).toBe(true);
    view.setProps({ editable: () => true });
    patch(BINDINGS_ATTR, { postsToShow: { source: "test/readonly" } });
    await flush();
    expect(input("postsToShow").disabled).toBe(true);
    expect(input("postsToShow-range").disabled).toBe(true);
    patch(BINDINGS_ATTR, null);
    await flush();
    failed = true;
    await change("postsToShow", "9");
    await flush(true);
    expect(root().querySelector('[role="alert"]')).not.toBeNull();
    failed = false;
    await press(root(), __("Preview.Retry"));
    await flush(true);
    expect(root().textContent).toContain("文章 9");
    delayed = true;
    await change("postsToShow", "10");
    await flush(true);
    delayed = false;
    await change("postsToShow", "11");
    await flush(true);
    act(() => release?.({ html: "迟到内容", cacheTags: [] }));
    await flush();
    expect(root().textContent).toContain("文章 11");
    expect(root().textContent).not.toContain("迟到内容");
    const saved = canvas.getTree().blocks[1]!;
    expect(saved.children).toBeUndefined();
    expect(saved.attrs).not.toHaveProperty("html");
    expect(view.nodeDOM(found("before").pos)).toBe(before);
    expect(view.nodeDOM(found("after").pos)).toBe(after);
    expect(JSON.parse(JSON.stringify(saved))).toEqual(saved);
  } finally {
    act(() => {
      render(null, sidebar);
      render(null, toolbar);
    });
    canvas.destroy();
    mount.remove();
    sidebar.remove();
    toolbar.remove();
    vi.unstubAllGlobals();
  }
}, 30000);

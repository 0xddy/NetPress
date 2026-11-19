import { __, hasWpIcon, type Block, type PreviewResult } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { redo, undo, undoDepth } from "prosemirror-history";
import { removeBlocks } from "./blocks";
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

it("RSS集中场景：地址、动态预览、原生设置、历史和过期操作隔离", async () => {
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
    if (failed) throw new Error("feed failed");
    if (block.attrs?.itemsToShow === 19) return { html: "", cacheTags: [] };
    return {
      html: `<ul class="wp-block-rss${block.attrs?.blockLayout === "grid" ? ` is-grid columns-${block.attrs.columns}` : ""}"><li><a href="https://feed.invalid/item">订阅 ${block.attrs?.itemsToShow ?? 5}</a></li></ul>`,
      cacheTags: [],
    };
  });
  const context = {
    apiBase: "/api/rss-scene",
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
          id: "rss",
          type: "core/rss",
          attrs: {
            rel: "nofollow",
            className: "keep",
            style: { spacing: { padding: { top: "12px" } } },
          },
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
  const found = (id = "rss") => findById(view.state.doc, id)!;
  const root = () => view.nodeDOM(found().pos) as HTMLElement;
  const flush = async (previewWait = false) => {
    await act(() => new Promise((resolve) => setTimeout(resolve, previewWait ? 340 : 0)));
  };
  const select = (id = "rss") => {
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
    await flush();
    const definition = CORE_BLOCKS.find((item) => item.name === "core/rss")!;
    expect(hasWpIcon(definition.icon)).toBe(true);
    expect(definition.content.kind).toBe("none");
    expect(definition.attributes.feedURL).toMatchObject({
      type: "string",
      maxLength: 4096,
      default: "",
    });
    expect(definition.supports?.align).toEqual(["left", "center", "right", "wide", "full"]);
    expect(definition.supports?.fontSize).toBeUndefined();
    expect(preview).not.toHaveBeenCalled();
    expect(sidebar.querySelector(".npe-rss-settings")).toBeNull();
    expect(sidebar.querySelector('[role="tablist"]')).toBeNull();
    expect(toolbar.querySelector(`[aria-label="${__("Rss.GridView")}"]`)).toBeNull();
    const address = () => root().querySelector<HTMLInputElement>('input[type="url"]')!;
    const typeURL = (value: string) =>
      act(() => {
        address().value = value;
        address().dispatchEvent(new Event("input", { bubbles: true }));
      });
    const submit = async () => {
      act(() => {
        root()
          .querySelector("form")!
          .dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
      });
      await flush();
    };
    await submit();
    expect(preview).not.toHaveBeenCalled();
    typeURL("feed.invalid/rss");
    expect(found().node.attrs.feedURL).toBe("feed.invalid/rss");
    delayed = true;
    await submit();
    await flush();
    expect(root().querySelector('[role="status"]')).not.toBeNull();
    delayed = false;
    act(() =>
      release?.({
        html: '<ul class="wp-block-rss"><li><a href="https://feed.invalid/item">订阅 5</a></li></ul>',
        cacheTags: [],
      }),
    );
    await flush();
    expect(found().node.attrs.feedURL).toBe("https://feed.invalid/rss");
    expect(root().textContent).toContain("订阅 5");
    expect(
      root()
        .querySelector("a")!
        .dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true })),
    ).toBe(false);
    expect(announce).toHaveBeenCalledWith(__("TermsList.LinksDisabled"));
    const tabs = [...sidebar.querySelectorAll<HTMLButtonElement>('[role="tab"]')];
    expect(tabs).toHaveLength(2);
    act(() => { tabs[0]!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true })); });
    await flush();
    expect(tabs[1]!.getAttribute("aria-selected")).toBe("true");
    expect(sidebar.querySelector(".npe-rss-settings")).toBeNull();
    act(() => { tabs[1]!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowLeft", bubbles: true })); });
    await flush();
    const countRange = () => sidebar.querySelector<HTMLInputElement>('input[type="range"][id*="itemsToShow"]')!;
    expect(countRange()).toMatchObject({ min: "1", max: "20", value: "5" });
    act(() => {
      countRange().value = "6";
      countRange().dispatchEvent(new Event("input", { bubbles: true }));
    });
    await flush();
    expect(input("itemsToShow").value).toBe("6");
    expect(input("columns")).toBeNull();
    expect(input("excerptLength")).toBeNull();
    const depth = undoDepth(view.state);
    await toggle("displayAuthor");
    expect(undoDepth(view.state)).toBe(depth + 1);
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.displayAuthor).toBe(false);
    act(() => {
      redo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.displayAuthor).toBe(true);
    await toggle("displayDate");
    await toggle("displayExcerpt");
    await toggle("openInNewTab");
    await change("excerptLength", "27");
    await change("excerptLength", "9");
    expect(found().node.attrs.excerptLength).toBe(27);
    await press(toolbar, __("Rss.GridView"));
    await change("columns", "6");
    await change("columns", "7");
    expect(found().node.attrs.columns).toBe(6);
    await change("itemsToShow", "20");
    await change("itemsToShow", "21");
    expect(found().node.attrs.itemsToShow).toBe(20);
    await flush(true);
    expect(root().querySelector(".is-grid.columns-6")).not.toBeNull();
    await change("rel", "noopener sponsored");
    const settings = () => sidebar.querySelector<HTMLElement>(".npe-rss-settings")!;
    const saved = canvas.getTree();
    await press(settings(), __("GallerySettings.Options"));
    await press(document.body, __("Rss.DisplayAuthor"));
    expect(found().node.attrs.displayAuthor).toBe(false);
    expect(found().node.attrs.displayDate).toBe(true);
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(canvas.getTree()).toEqual(saved);
    await press(settings(), __("GallerySettings.Options"));
    await press(document.body, __("GallerySettings.ResetAll"));
    expect(found().node.attrs).toMatchObject({
      itemsToShow: 5,
      columns: 2,
      excerptLength: 55,
      displayExcerpt: false,
      displayAuthor: false,
      displayDate: false,
      openInNewTab: false,
      blockLayout: "grid",
      rel: "noopener sponsored",
      className: "keep",
    });
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(canvas.getTree()).toEqual(saved);
    const stale = input("itemsToShow");
    select("after");
    await flush();
    act(() => {
      stale.value = "3";
      stale.dispatchEvent(new Event("input", { bubbles: true }));
    });
    expect(found().node.attrs.itemsToShow).toBe(20);
    select();
    await flush();
    view.setProps({ editable: () => false });
    store.notify();
    await flush();
    expect(input("itemsToShow").disabled).toBe(true);
    view.setProps({ editable: () => true });
    patch(BINDINGS_ATTR, { itemsToShow: { source: "test/readonly" } });
    await flush();
    expect(input("itemsToShow").disabled).toBe(true);
    patch(BINDINGS_ATTR, null);
    await flush();
    failed = true;
    await change("itemsToShow", "9");
    await flush(true);
    expect(root().querySelector('[role="alert"]')).not.toBeNull();
    failed = false;
    await press(root(), __("Preview.Retry"));
    await flush(true);
    expect(root().textContent).toContain("订阅 9");
    await change("itemsToShow", "19");
    await flush(true);
    expect(root().textContent).toContain(__("RssBlock.EmptyError"));
    delayed = true;
    await change("itemsToShow", "10");
    await flush(true);
    expect(release).toBeDefined();
    delayed = false;
    await change("itemsToShow", "11");
    await flush(true);
    act(() => release?.({ html: "迟到内容", cacheTags: [] }));
    await flush();
    expect(root().textContent).toContain("订阅 11");
    expect(root().textContent).not.toContain("迟到内容");
    await press(toolbar, __("Rss.EditURL"));
    expect(document.activeElement).toBe(address());
    expect(sidebar.querySelector(".npe-rss-settings")).toBeNull();
    expect(toolbar.querySelector(`[aria-label="${__("Rss.GridView")}"]`)).toBeNull();
    expect(address().value).toBe("https://feed.invalid/rss");
    const staleAddress = address();
    patch(BINDINGS_ATTR, { feedURL: { source: "test/readonly" } });
    await flush();
    expect(address()).toBeNull();
    act(() => {
      staleAddress.value = "https://blocked.invalid/";
      staleAddress.dispatchEvent(new Event("input", { bubbles: true }));
    });
    expect(found().node.attrs.feedURL).toBe("https://feed.invalid/rss");
    patch(BINDINGS_ATTR, null);
    await flush();
    await press(toolbar, __("Rss.EditURL"));
    typeURL("https://feed.invalid/atom");
    await submit();
    await flush(true);
    expect(preview.mock.lastCall?.[0].attrs?.feedURL).toBe("https://feed.invalid/atom");
    const tree = canvas.getTree();
    expect(tree.blocks[1]?.children).toBeUndefined();
    expect(tree.blocks[1]?.attrs).not.toHaveProperty("html");
    const remount = document.body.appendChild(document.createElement("div"));
    const reopened = createCanvas(remount, {
      definitions: CORE_BLOCKS,
      announce,
      tree,
      plugins: {
        preview: { render: preview },
        modules: createModuleRegistry(),
        host: { ...context, contentId: 1, contentType: "post" },
      },
    });
    expect(reopened.getTree()).toEqual(tree);
    reopened.destroy();
    remount.remove();
    delayed = true;
    await change("itemsToShow", "12");
    await flush(true);
    act(() => {
      removeBlocks(view.state, view.dispatch);
    });
    await flush();
    act(() => release?.({ html: "删除后迟到内容", cacheTags: [] }));
    await flush();
    expect(findById(view.state.doc, "rss")).toBeNull();
    expect(mount.textContent).not.toContain("删除后迟到内容");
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

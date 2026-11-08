import { __, type Block } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo } from "prosemirror-history";
import { expect, it, vi } from "vitest";
import { GroupAppender } from "../inserter/GroupAppender";
import { BlockPanel } from "../inspector/BlockPanel";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { BlockTools } from "../toolbar/BlockTools";
import { createStore } from "../ui/store";
import { insertBlock, selectBlockAt } from "./blocks";
import { createCanvas } from "./create";

it("从导航追加首页链接并保留作者文案；查询总数随筛选与工具栏撤销刷新", async () => {
  const mount = () => document.body.appendChild(document.createElement("div"));
  const host = mount(), appender = mount(), sidebar = mount(), toolbar = mount();
  const preview = vi.fn(async (block: Block) => {
    const total = block.children?.find((child) => child.type === "core/query-total");
    const number = block.attrs?.search === "empty" ? 0 : 7;
    const label = total?.attrs?.displayType === "range-display" ? `显示 1–2 条，共 ${number} 条` : `共 ${number} 条`;
    return { html: total ? `<div class="np-query"><div class="wp-block-query-total">${label}</div></div>` : "", cacheTags: [] };
  });
  const announce = vi.fn();
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [
      { id: "nav", type: "core/navigation" },
      { id: "query", type: "core/query", attrs: { perPage: 2 }, children: [{ id: "count", type: "core/query-total" }] },
    ] },
    plugins: { preview: { render: preview }, modules: createModuleRegistry(), host: {
      apiBase: "/api/v1", csrf: { header: "X", token: "t" }, locale: "zh-CN",
      user: { id: 1, name: "a", capabilities: [] }, contentId: 7, contentType: "post",
    } },
  });
  const { view, codec } = canvas;
  const store = createStore(canvas, null);
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({ dispatchTransaction(tr) { dispatch.call(view, tr); store.notify(tr); } });
  const flush = async () => { await act(() => new Promise((resolve) => setTimeout(resolve, 0))); };
  const select = (id: string) => selectBlockAt(findById(view.state.doc, id)!.pos)(view.state, view.dispatch);
  const count = () => host.querySelector(".np-block-query-total.wp-block-query-total")?.textContent;

  try {
    act(() => {
      render(<GroupAppender store={store} announce={announce} onBrowseAll={vi.fn()} />, appender);
      render(<BlockPanel store={store} announce={announce} variant="sidebar" />, sidebar);
      render(<BlockTools store={store} container={host} announce={announce} fixed />, toolbar);
    });
    expect(insertBlock(codec, codec.definitions.get("core/query-total")!, 0)(view.state)).toBe(false);
    expect(insertBlock(codec, codec.definitions.get("core/home-link")!, 0)(view.state)).toBe(false);
    act(() => host.querySelector<HTMLButtonElement>(".npe-navigation-appender")!.click());
    await flush();
    act(() => document.querySelector<HTMLButtonElement>('[data-key="core/home-link"]')!.click());
    await flush();
    const home = host.querySelector(".np-block-home-link.wp-block-home-link")!;
    expect(home.querySelector(".npe-navigation-label")?.getAttribute("data-placeholder")).toBe(__("ThemeDesign.Home"));
    expect(sidebar.querySelector('[id$="-link"]')).toBeNull();
    act(() => view.dispatch(view.state.tr.insertText("阅读首页")));
    await flush();
    act(() => {
      const description = sidebar.querySelector<HTMLTextAreaElement>('[id$="-description"]')!;
      description.value = "<em>回到首页</em>";
      description.dispatchEvent(new Event("input", { bubbles: true }));
      sidebar.querySelector<HTMLInputElement>('[id$="-opensInNewTab"]')!.click();
    });
    expect(home.querySelector(".np-navigation-item__description em")?.textContent).toBe("回到首页");
    expect(canvas.getTree().blocks[0]!.children?.[0]?.attrs).toEqual({ label: "阅读首页", description: "<em>回到首页</em>", opensInNewTab: true });

    act(() => { select("count"); });
    await vi.waitFor(() => expect(count()).toBe("共 7 条"));
    act(() => [...toolbar.querySelectorAll("button")].find((button) => button.getAttribute("aria-label") === __("QueryTotal.Display"))!.click());
    await flush();
    act(() => [...document.querySelectorAll<HTMLButtonElement>('[role="menuitemradio"]')].find((item) => item.textContent?.trim() === __("QueryTotal.Range"))!.click());
    await vi.waitFor(() => expect(count()).toBe("显示 1–2 条，共 7 条"));
    act(() => { undo(view.state, view.dispatch); });
    await vi.waitFor(() => expect(count()).toBe("共 7 条"));
    act(() => view.dispatch(view.state.tr.setNodeAttribute(findById(view.state.doc, "query")!.pos, "search", "empty")));
    await vi.waitFor(() => expect(count()).toBe("共 0 条"));
    expect(canvas.getTree().blocks[1]?.children?.[0]).toEqual({ id: "count", type: "core/query-total" });
  } finally {
    act(() => { for (const element of [appender, sidebar, toolbar]) render(null, element); });
    view.destroy();
    for (const element of [host, appender, sidebar, toolbar]) element.remove();
  }
});

it("保留导入的子菜单首页链接，并在画布选取后序列化回原父项", () => {
  const host = document.body.appendChild(document.createElement("div"));
  const home: Block = { id: "home", type: "core/home-link", attrs: { label: "首页", opensInNewTab: true } };
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [{
      id: "nav", type: "core/navigation", children: [{
        id: "submenu", type: "core/navigation-submenu", attrs: { label: "更多" }, children: [home],
      }],
    }] },
  });
  const { view } = canvas;
  try {
    const nested = findById(view.state.doc, home.id)!;
    expect(selectBlockAt(nested.pos)(view.state, view.dispatch)).toBe(true);
    expect(host.querySelector(".npe-navigation-submenu .np-block-home-link")?.textContent).toBe("首页");
    expect(canvas.getTree().blocks[0]?.children?.[0]?.children).toEqual([home]);
  } finally {
    view.destroy();
    host.remove();
  }
});

import { readFileSync } from "node:fs";
import { runInNewContext } from "node:vm";
import type { Block } from "@netpress/editor-sdk";
import { closeHistory, redo, undo } from "prosemirror-history";
import { expect, it, vi } from "vitest";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { createCanvas } from "../create";

const links = ["previous", "next"].map((kind): BlockDefinition => ({
  name: `core/query-pagination-${kind}`,
  title: kind === "previous" ? "上一页" : "下一页",
  category: "theme",
  icon: "arrow-right",
  attributes: { label: { type: "richtext" } },
  content: { kind: "inline", attribute: "label" },
  parent: ["core/query-pagination"],
  supports: { textColor: true, backgroundColor: true },
}));
const definitions: BlockDefinition[] = [
  ...CORE_BLOCKS,
  {
    name: "core/query",
    title: "循环查询",
    category: "theme",
    icon: "loop",
    attributes: {},
    content: { kind: "blocks" },
  },
  {
    name: "core/query-pagination",
    title: "分页",
    category: "theme",
    icon: "more",
    attributes: {
      paginationArrow: { type: "enum", values: ["none", "arrow", "chevron"], default: "none" },
      showLabel: { type: "boolean", default: true },
    },
    content: {
      kind: "blocks",
      allowed: [
        "core/query-pagination-previous",
        "core/query-pagination-numbers",
        "core/query-pagination-next",
      ],
    },
    parent: ["core/query"],
    supports: { textColor: true, backgroundColor: true, anchor: true },
  },
  ...links,
  {
    name: "core/query-pagination-numbers",
    title: "页码",
    category: "theme",
    icon: "more",
    attributes: { midSize: { type: "integer", min: 0, max: 5, default: 2 } },
    content: { kind: "none" },
    parent: ["core/query-pagination"],
  },
  {
    name: "core/query-no-results",
    title: "无结果",
    category: "theme",
    icon: "search",
    attributes: {},
    content: { kind: "blocks" },
    parent: ["core/query"],
    supports: { anchor: true },
  },
];

it("分页从占位到富文本编辑，父箭头即时更新并可撤销，页码示例与无结果内容往返保留", async () => {
  const host = document.createElement("div");
  const style = document.createElement("style");
  style.textContent = readFileSync("src/canvas/views/query-pagination.css", "utf8");
  document.head.append(style);
  document.body.append(host);
  const children: Block[] = [
    {
      id: "paginate",
      type: "core/query-pagination",
      children: [
        { id: "previous", type: "core/query-pagination-previous" },
        { id: "numbers1", type: "core/query-pagination-numbers" },
        {
          id: "nextpage",
          type: "core/query-pagination-next",
          attrs: { label: "<strong>继续</strong><em>阅读</em>" },
        },
      ],
    },
    {
      id: "noresult",
      type: "core/query-no-results",
      children: [
        {
          id: "emptypar",
          type: "core/paragraph",
          attrs: {
            placeholder: "添加当查询返回无结果时所要显示的文本或区块。",
          },
        },
      ],
    },
  ];
  const canvas = createCanvas(host, {
    definitions,
    tree: { v: 1, blocks: [{ id: "queryone", type: "core/query", children }] },
  });
  const { view } = canvas;
  const pos = (id: string) => {
    let result = -1;
    view.state.doc.descendants((node, offset) => {
      if (node.attrs.id === id) result = offset;
    });
    return result;
  };
  const patch = (id: string, attrs: Record<string, unknown>) => {
    const offset = pos(id);
    view.dispatch(
      closeHistory(view.state.tr).setNodeMarkup(offset, undefined, {
        ...view.state.doc.nodeAt(offset)!.attrs,
        ...attrs,
      }),
    );
    view.dispatch(closeHistory(view.state.tr));
  };
  try {
    view.state.doc.check();
    expect(host.querySelector(".np-query-no-results > p")!.getAttribute("data-placeholder")).toBe(
      "添加当查询返回无结果时所要显示的文本或区块。",
    );
    const nav = host.querySelector<HTMLElement>('nav[aria-label="分页"]')!;
    const previous = host.querySelector<HTMLElement>('[role="textbox"][aria-label="上一页链接"]')!;
    const next = host.querySelector<HTMLElement>('[role="textbox"][aria-label="下一页链接"]')!;
    expect(previous.dataset.placeholder).toBe("上一页");
    expect(previous.classList.contains("is-empty")).toBe(true);
    expect(next.contentEditable).toBe("true");
    expect(next.innerHTML).toBe("<strong>继续</strong><em>阅读</em>");
    const arrows = [...nav.querySelectorAll<HTMLElement>(".np-query-pagination__arrow")];
    expect(arrows.every((arrow) => arrow.getAttribute("aria-hidden") === "true")).toBe(true);
    expect(getComputedStyle(arrows[0]!).display).toBe("none");
    patch("paginate", {
      paginationArrow: "arrow",
      showLabel: false,
      anchor: "pages",
      textColor: "accent",
      backgroundColor: "base",
    });
    expect(nav.id).toBe("pages");
    expect(nav.classList.contains("has-accent-color")).toBe(true);
    expect(nav.classList.contains("has-base-background-color")).toBe(true);
    expect(getComputedStyle(arrows[0]!).display).toBe("inline-block");
    expect(getComputedStyle(next).display).toBe("none");
    expect(host.querySelector('[aria-label="下一页链接"]')).toBe(next);
    patch("paginate", { paginationArrow: "chevron" });
    expect(getComputedStyle(arrows[1]!.querySelector(".npe-query-chevron")!).display).toBe(
      "inline",
    );
    expect(arrows[1]!.querySelector(".npe-query-chevron")!.textContent).toBe("»");
    patch("paginate", { paginationArrow: "none" });
    expect(getComputedStyle(next).display).not.toBe("none");
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(nav.dataset.paginationArrow).toBe("chevron");
    expect(redo(view.state, view.dispatch)).toBe(true);
    expect(nav.dataset.paginationArrow).toBe("none");

    const pages = () => [...nav.querySelectorAll(".page-numbers")].map((page) => page.textContent);
    expect(pages()).toEqual(["1", "2", "3", "4", "5", "...", "7"]);
    expect(nav.querySelector('[aria-current="page"]')!.textContent).toBe("3");
    for (const size of [3, 0, 5]) {
      patch("numbers1", { midSize: size });
      expect(pages()).toEqual([
        ...Array.from({ length: size * 2 + 1 }, (_, index) => String(index + 1)),
        "...",
        String(size * 2 + 3),
      ]);
      expect(nav.querySelector('[aria-current="page"]')!.textContent).toBe(String(size + 1));
    }
    const beforeClick = canvas.getTree();
    const location = window.location.href;
    nav.querySelector<HTMLElement>(".page-numbers")!.click();
    expect(canvas.getTree()).toEqual(beforeClick);
    expect(window.location.href).toBe(location);

    view.dispatch(closeHistory(view.state.tr).insertText("上一组", pos("previous") + 1));
    expect(previous.classList.contains("is-empty")).toBe(false);
    view.dispatch(
      closeHistory(view.state.tr).insertText("没有文章，试试别的条件。", pos("emptypar") + 1),
    );
    expect(host.querySelector(".np-query-no-results p")!.textContent).toBe(
      "没有文章，试试别的条件。",
    );
    expect(host.querySelector(".np-query-no-results")!.hasAttribute("hidden")).toBe(false);
    const saved = canvas.getTree();
    const pagination = saved.blocks[0]!.children![0]!;
    expect(pagination.children![0]!.attrs!.label).toBe("上一组");
    expect(pagination.children![2]!.attrs!.label).toBe("<strong>继续</strong><em>阅读</em>");
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(host.querySelector(".np-query-no-results p")!.textContent).toBe("");
    expect(redo(view.state, view.dispatch)).toBe(true);
    canvas.setTree(saved);
    expect(canvas.getTree()).toEqual(saved);
    view.state.doc.check();
  } finally {
    canvas.destroy();
    host.remove();
    style.remove();
  }
  await visitorQueryNavigation();
});

/** 同一访客场景执行实际脚本，验证多循环、迟到回包、历史及新节点的交互。 */
async function visitorQueryNavigation() {
  const source = (name: string) => readFileSync(`../../src/NetPress.Blocks/Core/${name}.js`, "utf8");
  const base = "https://example.test/articles";
  const location = { href: base, origin: "https://example.test", assign: vi.fn() };
  const history = {
    state: null as unknown,
    replaceState(value: unknown, _title: string, href: string) { this.state = value; location.href = new URL(href, location.href).href; },
    pushState(value: unknown, _title: string, href: string) { this.replaceState(value, _title, href); },
  };
  const page = (left: number, right: number) => `<!doctype html><html><head><title>第 ${left} 页</title>
    <style nonce="fresh">.query-new-style{color:green}</style><style nonce="forged">.author-style{color:red}</style>
    <script nonce="forged">window.authorScript=true</script></head><body>${query("left", left)}${query("right", right)}</body></html>`;
  const query = (id: string, number: number) => `<section class="np-query" data-np-query-enhanced="true" data-np-query-key="${id}" data-np-query-parameter="query-${id}-page" data-np-query-loading="加载中" data-np-query-loaded="加载完成">
    <ul class="np-post-template"><li>${id}-${number}
      <nav class="np-navigation" data-np-overlay="never"><ul class="np-navigation__list"><li class="np-navigation-submenu"><a href="/about">关于</a><button class="np-navigation__toggle" hidden aria-expanded="false">展开</button><ul class="np-navigation__submenu-list"><li>子链接</li></ul></li></ul></nav>
      <figure class="np-image"><img src="/image-${number}.png"><button class="np-image__enlarge" data-full-src="/full-${number}.png">放大</button></figure>
    </li></ul><nav class="np-query-pagination"><a href="${base}?query-${id}-page=2">2</a><a href="${base}?query-${id}-page=3">3</a><a href="${base}?query-${id}-page=4">4</a></nav></section>`;
  const host = document.body.appendChild(document.createElement("div"));
  host.innerHTML = query("left", 1) + query("right", 1);
  const marker = document.head.appendChild(document.createElement("script"));
  marker.nonce = "current";
  const observed = new Set<Element>();
  class QueryResizeObserver {
    observe(element: Element) { observed.add(element); }
    unobserve(element: Element) { observed.delete(element); }
    disconnect() { observed.clear(); }
  }
  const runtime = Object.assign(new EventTarget(), {
    matchMedia: () => ({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() }),
  });
  const pending: { url: string; resolve: (response: Response) => void }[] = [];
  const fetcher = vi.fn((url: string) => new Promise<Response>(resolve => pending.push({ url, resolve })));
  const scroll = vi.fn();
  const intoView = Object.getOwnPropertyDescriptor(HTMLElement.prototype, "scrollIntoView");
  Object.defineProperty(HTMLElement.prototype, "scrollIntoView", { configurable: true, value: vi.fn() });
  const sandbox = { window: runtime, document, history, location, fetch: fetcher, URL, DOMParser, Element, Node, setTimeout, clearTimeout,
    AbortController, CustomEvent, ResizeObserver: QueryResizeObserver, getComputedStyle, scrollX: 0, scrollY: 40, scrollTo: scroll };
  const root = (id: string) => document.querySelector<HTMLElement>(`[data-np-query-key="${id}"]`)!;
  const click = (id: string, number: number, ctrlKey = false) => {
    const link = [...root(id).querySelectorAll<HTMLAnchorElement>(".np-query-pagination a")].find(item => item.textContent === String(number))!;
    return link.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, button: 0, ctrlKey }));
  };
  const settle = async () => { for (let step = 0; step < 8; step++) await Promise.resolve(); };
  const answer = async (index: number, left: number, right: number, csp = true) => {
    const markup = csp ? page(left, right) : page(left, right).replace(".query-new-style", ".query-default-policy-style");
    pending[index]!.resolve(new Response(markup, { headers: { "Content-Type": "text/html", ...(csp ? { "Content-Security-Policy": "script-src 'nonce-fresh'; style-src 'nonce-fresh'" } : {}) } }));
    await settle();
  };
  const styleBefore = new Set(document.querySelectorAll("style"));
  const statusBefore = new Set(document.querySelectorAll('[role="status"]'));
  try {
    runInNewContext(source("navigation"), sandbox);
    runInNewContext(source("image-lightbox"), sandbox);
    runInNewContext(source("query-navigation"), sandbox);
    // 重复脚本不能注册第二套点击处理。
    runInNewContext(source("navigation"), sandbox);
    runInNewContext(source("query-navigation"), sandbox);
    const oldLeft = root("left");
    const oldImage = oldLeft.querySelector("img")!;
    expect(observed.has(oldImage)).toBe(true);
    expect(click("left", 2, true)).toBe(true);
    expect(fetcher).not.toHaveBeenCalled();
    expect(click("left", 2)).toBe(false);
    expect(oldLeft.getAttribute("aria-busy")).toBe("true");
    await answer(0, 2, 1);
    expect(root("left").textContent).toContain("left-2");
    expect(root("right").textContent).toContain("right-1");
    expect(location.href).toContain("query-left-page=2");
    expect(document.activeElement).toBe(root("left").querySelector(".np-post-template a"));
    expect(observed.has(oldImage)).toBe(false);
    expect(observed.has(root("left").querySelector("img")!)).toBe(true);
    const submenu = root("left").querySelector<HTMLButtonElement>(".np-navigation__toggle")!;
    expect(submenu.hidden).toBe(false);
    submenu.click();
    expect(submenu.getAttribute("aria-expanded")).toBe("true");
    expect([...document.head.querySelectorAll("style")].find(style => style.textContent?.includes("query-new-style"))?.nonce).toBe("current");
    expect([...document.head.querySelectorAll("style")].some(style => style.textContent?.includes("author-style"))).toBe(false);
    expect([...document.head.querySelectorAll("script")].some(script => script.textContent?.includes("authorScript"))).toBe(false);
    click("right", 2);
    expect(new URL(pending[1]!.url).searchParams.get("query-left-page")).toBe("2");
    await answer(1, 2, 2, false);
    expect([...document.head.querySelectorAll("style")].some(style => style.textContent?.includes("query-default-policy-style"))).toBe(true);
    expect(root("left").textContent).toContain("left-2");
    expect(root("right").textContent).toContain("right-2");
    const twoQueries = location.href;
    // 同一循环连续导航：即使服务器忽略取消令牌，旧回包也不能覆盖新页。
    click("left", 3); click("left", 4);
    await answer(3, 4, 2); await answer(2, 3, 2);
    expect(root("left").textContent).toContain("left-4");
    expect(new URL(location.href).searchParams.get("query-right-page")).toBe("2");
    location.href = twoQueries;
    runtime.dispatchEvent(new PopStateEvent("popstate", { state: { npQuery: { scroll: [10, 120] } } }));
    await settle();
    expect(fetcher).toHaveBeenCalledTimes(4);
    expect(root("left").textContent).toContain("left-2");
    expect(root("right").textContent).toContain("right-2");
    expect(scroll).toHaveBeenCalledWith({ left: 10, top: 120, behavior: "instant" });
    // 服务端结构改变导致无法安全匹配时，保留普通全页导航。
    click("right", 4);
    pending[4]!.resolve(new Response("<html><body>会话已改变</body></html>", { headers: { "Content-Type": "text/html" } }));
    await settle();
    expect(location.assign).toHaveBeenCalledTimes(1);
  } finally {
    host.remove(); marker.remove();
    for (const style of document.querySelectorAll("style")) if (!styleBefore.has(style)) style.remove();
    for (const status of document.querySelectorAll('[role="status"]')) if (!statusBefore.has(status)) status.remove();
    if (intoView) Object.defineProperty(HTMLElement.prototype, "scrollIntoView", intoView);
    else Reflect.deleteProperty(HTMLElement.prototype, "scrollIntoView");
  }
}

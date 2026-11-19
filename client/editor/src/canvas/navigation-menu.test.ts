import { readFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { __, type PreviewResult } from "@netpress/editor-sdk";
import { toggleMark } from "prosemirror-commands";
import { closeHistory, redo, undo } from "prosemirror-history";
import { NodeSelection, TextSelection, type Command } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { layoutStyle } from "../schema/layout";
import { BINDINGS_ATTR, nodeName } from "../schema/schema";
import { findById } from "../serialize/ids";
import { buildTree } from "../list-view/tree";
import { dragSource, insertPos, moveTransaction } from "../list-view/drag";
import { blockTarget, insertBlock, moveBlocks, setBlockAttrs } from "./blocks";
import { createCanvas } from "./create";
import { enterNavigationMode, selectFirstChildBlock, selectParentBlock } from "./navigation";
import { addNavigationSubmenu, setNavigationLink } from "./navigation-menu";
import { addNavigationLink } from "./navigation-menu";
import { createModuleRegistry } from "../plugins/modules";
import { canInsertAt } from "./blocks";

it("空导航插入真实链接、富文本和地址编辑、子菜单转换与嵌套移动保留身份并支持撤销", () => {
  const host = document.createElement("div");
  document.body.append(host);
  const canvas = createCanvas(host, { definitions: CORE_BLOCKS });
  const { view, codec } = canvas;
  const run = (command: Command) => expect(command(view.state, view.dispatch)).toBe(true);
  const find = (id: string) => findById(view.state.doc, id)!;
  try {
    run(insertBlock(codec, codec.definitions.get("core/navigation")!));
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect(canvas.getTree().blocks[0]!.children).toBeUndefined();
    const add = host.querySelector<HTMLButtonElement>(".npe-navigation-appender")!;
    expect(add.textContent).toContain(__("Navigation.AddLink"));
    expect(add.disabled).toBe(false);
    add.click();
    expect(view.state.selection.$from.parent.type.name).toBe(nodeName("core/navigation-link"));
    const id = String(view.state.selection.$from.parent.attrs.id);
    view.dispatch(view.state.tr.insertText("栏目"));
    let found = find(id);
    view.dispatch(
      view.state.tr.setSelection(
        TextSelection.create(view.state.doc, found.pos + 1, found.pos + 3),
      ),
    );
    run(toggleMark(view.state.schema.marks.strong!));
    run(setNavigationLink(id, "https://example.org/nav", true));
    expect(canvas.getTree().blocks[0]!.children![0]!.attrs).toMatchObject({
      label: "<strong>栏目</strong>",
      url: "https://example.org/nav",
      opensInNewTab: true,
    });
    run(setNavigationLink(id, "/updated", false));
    expect(find(id).node.attrs.opensInNewTab).toBe(false);
    found = find(id);
    view.dispatch(
      closeHistory(view.state.tr).setNodeMarkup(found.pos, undefined, {
        ...found.node.attrs,
        targetId: 42,
        entityType: "page",
        kind: "custom",
        title: "标题",
        description: "描述",
        rel: "external",
        customAuthor: "ignored",
        [BINDINGS_ATTR]: { url: { source: "core/content", args: { key: "url" } } },
      }),
    );
    // 未登记的作者属性经编解码器的额外属性槽保留。
    const initial = canvas.getTree();
    const menu = initial.blocks[0]!;
    const first = menu.children![0]!;
    canvas.setTree({
      ...initial,
      blocks: [
        {
          ...menu,
          children: [
            { ...first, attrs: { ...first.attrs, authorData: { preserve: true } } },
            {
              id: "neighbor",
              type: "core/navigation-link",
              attrs: { label: "邻项", url: "/next" },
            },
          ],
        },
      ],
    });
    view.dispatch(
      view.state.tr.setSelection(TextSelection.create(view.state.doc, find(id).pos + 1)),
    );
    expect(setNavigationLink(id, "/blocked", false)(view.state)).toBe(false);
    const before = canvas.getTree();
    run(addNavigationSubmenu);
    const submenu = canvas.getTree().blocks[0]!.children![0]!;
    expect(submenu.type).toBe("core/navigation-submenu");
    expect(submenu.id).toBe(id);
    expect(submenu.attrs).toEqual(before.blocks[0]!.children![0]!.attrs);
    expect(submenu.bindings).toEqual(before.blocks[0]!.children![0]!.bindings);
    expect(submenu.children).toHaveLength(1);
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect(blockTarget(view.state)?.node.attrs.id).toBe(id);
    run(undo);
    expect(canvas.getTree()).toEqual(before);
    run(redo);
    const childId = canvas.getTree().blocks[0]!.children![0]!.children![0]!.id!;
    view.dispatch(
      view.state.tr.setSelection(TextSelection.create(view.state.doc, find(id).pos + 2)),
    );
    expect(blockTarget(view.state)?.node.attrs.id).toBe(id);
    run(enterNavigationMode);
    run(selectFirstChildBlock);
    expect(blockTarget(view.state)?.node.attrs.id).toBe(childId);
    run(selectParentBlock);
    expect(blockTarget(view.state)?.node.attrs.id).toBe(id);
    run(moveBlocks(1));
    expect(canvas.getTree().blocks[0]!.children!.map((block) => block.id)).toEqual([
      "neighbor",
      id,
    ]);
    const rows = buildTree(
      codec,
      view.state.doc,
      new Set([String(view.state.doc.firstChild!.attrs.id), id]),
    );
    const index = rows.findIndex((row) => row.id === "neighbor");
    const source = dragSource(rows, index, [index]);
    const parentPos = find(id).pos;
    const tr = moveTransaction(view.state, source, {
      parentPos,
      index: 2,
      at: insertPos(view.state.doc, parentPos, 2),
      depth: 2,
      nestIn: -1,
      gapBefore: rows.length,
    });
    expect(tr).not.toBeNull();
    view.dispatch(closeHistory(tr!));
    expect(canvas.getTree().blocks[0]!.children![0]!.children!.map((block) => block.id)).toEqual([
      childId,
      "neighbor",
    ]);
    run(undo);
    expect(canvas.getTree().blocks[0]!.children!.map((block) => block.id)).toEqual([
      "neighbor",
      id,
    ]);
    // 作者间距属于内层布局；外层只承接区块对齐，历史与重开不能改变菜单身份。
    const styledBefore = canvas.getTree();
    view.dispatch(closeHistory(view.state.tr).setSelection(NodeSelection.create(view.state.doc, 0)));
    run(setBlockAttrs({ align: "wide", customBlockGap: "17px" }));
    view.dispatch(closeHistory(view.state.tr));
    const styled = canvas.getTree();
    const definition = codec.definitions.get("core/navigation")!;
    const checkLayout = () => {
      const layout = layoutStyle(definition, view.state.doc.firstChild!.attrs)!;
      const root = host.querySelector<HTMLElement>(".npe-navigation.np-navigation")!;
      const inner = root.querySelector<HTMLElement>(".npe-navigation-items.np-navigation__list")!;
      expect.soft(root.classList.contains("alignwide")).toBe(true);
      expect.soft(root.classList.contains(layout.className)).toBe(false);
      expect.soft(inner.classList.contains(layout.className)).toBe(true);
      expect.soft(layout.css).toContain("gap:17px");
    };
    expect.soft(styled.blocks[0]!.children).toEqual(styledBefore.blocks[0]!.children);
    checkLayout();
    run(undo);
    expect(canvas.getTree()).toEqual(styledBefore);
    run(redo);
    expect(canvas.getTree()).toEqual(styled);
    checkLayout();
    canvas.setTree(JSON.parse(JSON.stringify(styled)));
    expect(canvas.getTree()).toEqual(styled);
    checkLayout();
  } finally {
    canvas.destroy();
    host.remove();
  }
});

it.each([false, true])("共享导航含 ref=0 均只读预览真实菜单，隐藏影子子项且不允许插入（区域=%s）", async (regionNavigation) => {
  const host = document.createElement("div");
  document.body.append(host);
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    regionNavigation,
    tree: {
      v: 1,
      blocks: [
        {
          id: "shared",
          type: "core/navigation",
          attrs: { ref: 42 },
          children: [{ id: "shadow", type: "core/navigation-link", attrs: { label: "影子" } }],
        },
      ],
    },
    plugins: {
      preview: {
        render: async () => ({
          html: '<nav aria-label="真实菜单"><ul><li class="np-navigation-submenu np-navigation-submenu--interactive"><a class="np-navigation-item__content" href="/real">真实子项</a><ul class="np-navigation__submenu-list"><li>后代</li></ul></li></ul></nav>',
          cacheTags: [],
        }),
      },
      modules: createModuleRegistry(),
      host: {
        apiBase: "/api/v1",
        csrf: { header: "X", token: "t" },
        locale: "zh-CN",
        user: { id: 1, name: "a", capabilities: [] },
        contentId: 7,
        contentType: "post",
      },
    },
  });
  try {
    await Promise.resolve();
    expect(host.textContent).toContain("真实子项");
    expect(host.textContent).not.toContain("影子");
    expect(!!host.querySelector(".npe-region-submenu-toggle")).toBe(regionNavigation);
    expect(host.querySelector(".npe-navigation-appender")).toBeNull();
    expect(buildTree(canvas.codec, canvas.view.state.doc, new Set(["shared"]))).toHaveLength(1);
    expect(addNavigationLink("shared")(canvas.view.state)).toBe(false);
    expect(
      canInsertAt(
        canvas.view.state.doc,
        1,
        canvas.codec.schema.nodes[nodeName("core/navigation-link")]!,
      ),
    ).toBe(false);
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, 2)),
    );
    if (regionNavigation) {
      const link = host.querySelector(".npe-navigation-preview a")!;
      const press = new MouseEvent("mousedown", { button: 0, bubbles: true, cancelable: true });
      link.dispatchEvent(press);
      expect(press.defaultPrevented).toBe(true);
      expect(canvas.view.state.selection).toBeInstanceOf(NodeSelection);
      expect(blockTarget(canvas.view.state)?.node.attrs.id).toBe("shared");
    }
    expect(addNavigationSubmenu(canvas.view.state)).toBe(false);
    expect(setNavigationLink("shadow", "/change", true)(canvas.view.state)).toBe(false);
    canvas.view.dispatch(
      canvas.view.state.tr.setNodeMarkup(0, undefined, {
        ...canvas.view.state.doc.firstChild!.attrs,
        ref: 0,
      }),
    );
    await Promise.resolve();
    expect(host.querySelector(".npe-navigation-appender")).toBeNull();
    expect(addNavigationLink("shared")(canvas.view.state)).toBe(false);
    expect(canvas.getTree().blocks[0]!.children).toBeUndefined();
  } finally {
    canvas.destroy();
    host.remove();
  }
});

it("区域页眉以实际画布宽度折叠，展开保留可编辑的原链接和追加器", async () => {
  const observers: RegionResizeObserver[] = [];
  class RegionResizeObserver {
    readonly targets = new Set<Element>();
    constructor(readonly callback: () => void) { observers.push(this); }
    observe(element: Element) { this.targets.add(element); }
    disconnect() { this.targets.clear(); }
  }
  vi.stubGlobal("ResizeObserver", RegionResizeObserver);
  const frame = document.createElement("div");
  frame.className = "npe-app__frame";
  const host = document.createElement("div");
  document.body.append(frame);
  let width = 599;
  frame.getBoundingClientRect = () => new DOMRect(0, 0, width, 40);
  const onChange = vi.fn();
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS, regionNavigation: true, onChange,
    tree: {
      v: 1,
      blocks: [
        { id: "title", type: "core/paragraph", attrs: { content: "页眉" } },
        {
          id: "region-menu", type: "core/navigation",
          children: [{ id: "about", type: "core/navigation-link", attrs: { label: "关于" } }],
        },
      ],
    },
  });
  const { view } = canvas;
  const resize = async (nextWidth: number, target: Element = frame) => {
    width = nextWidth;
    for (const observer of observers)
      if (observer.targets.has(target)) observer.callback();
    await new Promise(requestAnimationFrame);
  };
  const nav = host.querySelector<HTMLElement>("nav.npe-navigation")!;
  const opener = nav.querySelector<HTMLButtonElement>('[aria-haspopup="dialog"]')!;
  const panel = nav.querySelector<HTMLElement>(".npe-region-navigation-panel")!;
  const closer = panel.querySelector<HTMLButtonElement>(".npe-region-navigation-close")!;
  const label = panel.querySelector<HTMLElement>(".npe-navigation-label")!;
  const escape = (target: HTMLElement) => target.dispatchEvent(
    new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }),
  );
  try {
    // 真实宿主会在建立 EditorView 后才把画布接入区域框。
    frame.append(host);
    await resize(599, view.dom);
    expect(panel.hidden).toBe(true);
    expect(opener.hidden).toBe(false);
    const press = new MouseEvent("mousedown", { bubbles: true, cancelable: true });
    opener.querySelector("svg")!.dispatchEvent(press);
    expect(press.defaultPrevented).toBe(true);
    opener.click();
    expect(panel.getAttribute("role")).toBe("dialog");
    expect(document.activeElement).toBe(closer);
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect(blockTarget(view.state)?.node.attrs.id).toBe("region-menu");
    expect(nav.querySelector(".npe-navigation-trigger-preview__toggle")).not.toBeNull();
    escape(closer);
    expect(panel.hidden).toBe(true);
    expect(document.activeElement).toBe(opener);
    expect(onChange).not.toHaveBeenCalled();

    opener.click();
    const link = findById(view.state.doc, "about")!;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, link.pos + 1)));
    view.focus();
    label.textContent = "作者菜单";
    label.dispatchEvent(new InputEvent("input", { bubbles: true, inputType: "insertText" }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(findById(view.state.doc, "about")?.node.textContent).toBe("作者菜单");
    panel.querySelector<HTMLButtonElement>(".npe-navigation-appender")!.click();
    expect(view.state.selection.$from.parent.type.name).toBe(nodeName("core/navigation-link"));
    expect(view.state.doc.lastChild?.childCount).toBe(2);
    escape(view.dom);
    expect(document.activeElement).toBe(opener);
    expect(panel.hidden).toBe(true);

    opener.click();
    await resize(600);
    expect(panel.getAttribute("role")).toBeNull();
    expect(panel.hidden).toBe(false);
    expect(opener.hidden).toBe(true);
    expect(panel.querySelector(".npe-navigation-label")).toBe(label);
    await resize(599);
    expect(panel.hidden).toBe(true);

    expect(setBlockAttrs({ overlayMenu: "always", hasIcon: false })(view.state, view.dispatch)).toBe(true);
    expect(opener.textContent).toBe(__("Navigation.Menu"));
    opener.click();
    await resize(1440);
    expect(panel.getAttribute("role")).toBe("dialog");
    expect(setBlockAttrs({ overlayMenu: "never" })(view.state, view.dispatch)).toBe(true);
    await resize(375);
    expect(panel.getAttribute("role")).toBeNull();
    expect(panel.hidden).toBe(false);
    expect(opener.hidden).toBe(true);
  } finally {
    canvas.destroy();
    frame.remove();
    vi.unstubAllGlobals();
  }
  expect(observers.every((observer) => observer.targets.size === 0)).toBe(true);
});

it.each([false, true])("空内联导航展示真实回退，添加后可编辑且撤销恢复预览，迟到响应不覆盖作者内容（区域=%s）", async (regionNavigation) => {
  const host = document.createElement("div");
  document.body.append(host);
  const signals: AbortSignal[] = [];
  const requests: ((result: PreviewResult) => void)[] = [];
  const listeners = new Set<() => void>();
  const render = vi.fn((_block, signal: AbortSignal) => {
    signals.push(signal);
    return new Promise<PreviewResult>((resolve) => requests.push(resolve));
  });
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    regionNavigation,
    tree: { v: 1, blocks: [
      { id: "inline", type: "core/navigation", attrs: {} },
      { id: "outside", type: "core/paragraph", attrs: { content: "页眉" } },
    ] },
    plugins: {
      preview: {
        render,
        subscribe: (listener) => {
          listeners.add(listener);
          return () => listeners.delete(listener);
        },
      },
      modules: createModuleRegistry(),
      host: {
        apiBase: "/api/v1",
        csrf: { header: "X", token: "t" },
        locale: "zh-CN",
        user: { id: 1, name: "a", capabilities: [] },
        contentId: 7,
        contentType: "post",
      },
    },
  });
  const result = (label: string): PreviewResult => ({
    html: `<nav><ul class="np-navigation__list"><li class="np-navigation-submenu np-navigation-submenu--interactive"><a class="np-navigation-item__content" href="/fallback">${label}</a><button type="button" class="np-navigation__toggle" hidden aria-expanded="false" aria-label="页面子菜单"></button><ul class="np-navigation__submenu-list"><li><a href="/child">子页面</a></li></ul></li></ul></nav>`,
    cacheTags: [],
  });
  const appender = () => host.querySelector<HTMLButtonElement>(".npe-navigation-appender")!;
  try {
    expect(render).toHaveBeenCalledTimes(1);
    expect(appender().disabled).toBe(false);
    expect(canvas.getTree().blocks[0]!.children).toBeUndefined();
    requests[0]!(result("共享菜单回退"));
    await Promise.resolve();
    expect(host.textContent).toContain("共享菜单回退");
    const toggle = host.querySelector<HTMLButtonElement>(".np-navigation__toggle")!;
    expect(toggle.hidden).toBe(!regionNavigation);
    if (regionNavigation) {
      const { view } = canvas;
      const outside = findById(view.state.doc, "outside")!;
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, outside.pos + 1)));
      const press = (target: Element, button: number) => {
        const event = new MouseEvent("mousedown", { button, bubbles: true, cancelable: true });
        target.dispatchEvent(event);
        return event.defaultPrevented;
      };
      expect(toggle.getAttribute("aria-expanded")).toBe("false");
      expect(toggle.getAttribute("aria-label")).toBe("页面子菜单");
      press(toggle.querySelector("svg")!, 0);
      toggle.click();
      expect(toggle.getAttribute("aria-expanded")).toBe("true");
      expect(document.activeElement).toBe(toggle);
      expect(blockTarget(view.state)?.node.attrs.id).toBe("outside");
      const link = host.querySelector(".npe-navigation-preview a")!;
      expect(press(link, 2)).toBe(false);
      expect(blockTarget(view.state)?.node.attrs.id).toBe("outside");
      expect(press(link, 0)).toBe(true);
      expect(view.state.selection).toBeInstanceOf(NodeSelection);
      expect(blockTarget(view.state)?.node.attrs.id).toBe("inline");
      expect(canvas.getTree().blocks[0]!.children).toBeUndefined();
    }
    const click = new MouseEvent("click", { bubbles: true, cancelable: true });
    host.querySelector(".npe-navigation-preview .np-navigation__submenu-list a")!.dispatchEvent(click);
    expect(click.defaultPrevented).toBe(true);

    // 服务端数据变更会刷新回退，但不改变作者文档；添加后取消仍在进行的预览。
    for (const listener of listeners) listener();
    expect(render).toHaveBeenCalledTimes(2);
    appender().click();
    expect(signals[1]!.aborted).toBe(true);
    expect(listeners.size).toBe(0);
    expect(host.querySelector(".npe-navigation-preview")).toBeNull();
    expect(canvas.view.state.selection.$from.parent.type.name).toBe(
      nodeName("core/navigation-link"),
    );
    requests[1]!(result("迟到的经典菜单"));
    await Promise.resolve();
    expect(host.textContent).not.toContain("迟到的经典菜单");
    canvas.view.dispatch(canvas.view.state.tr.insertText("作者链接"));
    expect(canvas.getTree().blocks[0]!.children![0]!.attrs!.label).toBe("作者链接");
    expect(host.querySelector<HTMLElement>(".npe-navigation-items")!.hidden).toBe(false);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(canvas.getTree().blocks[0]!.children).toBeUndefined();
    expect(render).toHaveBeenCalledTimes(3);
    requests[2]!(result("页面列表回退"));
    await Promise.resolve();
    expect(host.textContent).toContain("页面列表回退");
    expect(appender().disabled).toBe(false);
    expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(host.querySelector(".npe-navigation-preview")).toBeNull();
    expect(listeners.size).toBe(0);
    expect(canvas.getTree().blocks[0]!.children).toHaveLength(1);
  } finally {
    canvas.destroy();
    host.remove();
  }
  expect(signals.every((signal) => signal.aborted)).toBe(true);
});

it("宽幅区域按菜单选区显示追加器，内联和页面列表子菜单通过按钮展开", async () => {
  const host = document.body.appendChild(document.createElement("div"));
  const styles = document.head.appendChild(document.createElement("style"));
  styles.textContent = ["navigation-menu.css", "page-list.css"].map(
    (file) => readFileSync(resolve(dirname(fileURLToPath(import.meta.url)), "views", file), "utf8"),
  ).join("\n");
  const pages = [
    { id: 1, parentId: null, title: "关于", url: "/about" },
    { id: 2, parentId: 1, title: "子页面", url: "/about/child" },
  ];
  const request = vi.spyOn(globalThis, "fetch").mockResolvedValue(new Response(JSON.stringify({
    items: pages, page: 1, pageSize: 100, total: pages.length, totalPages: 1,
  })));
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS, regionNavigation: true,
    tree: { v: 1, blocks: [
      { id: "outside", type: "core/paragraph", attrs: { content: "页眉" } },
      { id: "menu", type: "core/navigation", children: [
        { id: "submenu", type: "core/navigation-submenu", attrs: { label: "内联" }, children: [
          { id: "child", type: "core/navigation-link", attrs: { label: "子链接" } },
        ] },
        { id: "pages", type: "core/page-list" },
      ] },
    ] },
  });
  const { view } = canvas;
  const select = (id: string) => {
    const { pos } = findById(view.state.doc, id)!;
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
  };
  try {
    const initial = canvas.getTree();
    const appender = host.querySelector<HTMLElement>(".npe-region-navigation-panel > .npe-navigation-appender")!;
    const submenu = host.querySelector<HTMLElement>(".npe-navigation-submenu")!;
    const child = submenu.querySelector<HTMLElement>(".npe-navigation-link")!;
    const toggle = submenu.querySelector<HTMLButtonElement>(".npe-region-submenu-toggle")!;
    expect(getComputedStyle(appender).display).toBe("none");
    expect(getComputedStyle(child).display).toBe("none");
    select("menu");
    expect(getComputedStyle(appender).display).not.toBe("none");
    expect(getComputedStyle(child).display).toBe("none");
    toggle.click();
    expect(getComputedStyle(child).display).not.toBe("none");
    toggle.click();
    expect(getComputedStyle(child).display).toBe("none");
    select("child");
    await Promise.resolve();
    expect(toggle.getAttribute("aria-expanded")).toBe("true");
    expect(getComputedStyle(child).display).not.toBe("none");
    expect(getComputedStyle(appender).display).not.toBe("none");
    toggle.click();
    expect(blockTarget(view.state)?.node.attrs.id).toBe("submenu");
    select("outside");
    expect(getComputedStyle(appender).display).toBe("none");
    await vi.waitFor(() => expect(host.querySelector(".npe-page-list button")).not.toBeNull());
    const pagesToggle = host.querySelector<HTMLButtonElement>(".npe-page-list button")!;
    const pagesChildren = document.getElementById(pagesToggle.getAttribute("aria-controls")!)!;
    expect(getComputedStyle(pagesChildren).display).toBe("none");
    pagesToggle.click();
    expect(getComputedStyle(pagesChildren).display).toBe("block");
    expect(canvas.getTree()).toEqual(initial);
  } finally {
    canvas.destroy();
    host.remove();
    styles.remove();
    request.mockRestore();
  }
});


it("共享菜单同步两篇文章和多个引用，父属性与菜单子项独立撤销，冲突及放弃只影响菜单草稿", async () => {
  const { NavigationMenus, selectNavigationMenu } = await import("../navigation-menus");
  const context = { apiBase: "/menus-test", csrf: { header: "X", token: "t" }, locale: "zh-CN", user: { id: 741, name: "admin", capabilities: ["site:themes"] }, contentId: null, contentType: "post" };
  const submenu = {
    id: "canonical-submenu", type: "core/navigation-submenu", attrs: { label: "栏目", url: "/section" },
    children: [
      { id: "canonical-first", type: "core/navigation-link", attrs: { label: "第一项", url: "/first" } },
      { id: "canonical-next", type: "core/navigation-link", attrs: { label: "第二项", url: "/next" } },
    ],
  };
  const sharedLink = { id: "canonical-link", type: "core/navigation-link", attrs: { label: "Shared Link", url: "#shared", kind: "custom" } };
  const initialBody = { v: 1 as const, blocks: [sharedLink, submenu] };
  // 服务端响应的属性顺序和空 children 与画布输出不同，撤销仍应恢复未修改的存档。
  const persistedBody = { ...initialBody, blocks: [
    { ...sharedLink, attrs: { label: "Shared Link", kind: "custom", url: "#shared" }, children: [] },
    submenu,
  ] };
  const record = { id: 7, title: "Shared Test", body: persistedBody, version: 3, status: "published" };
  let conflict = false;
  const request = vi.spyOn(globalThis, "fetch").mockImplementation(async (_url, init) => {
    if (init?.method === "PUT") return new Response(JSON.stringify(conflict ? { title: "Conflict" } : { ...record, version: 4, body: JSON.parse(String(init.body)).body }), { status: conflict ? 409 : 200 });
    return new Response(JSON.stringify(record), { status: 200 });
  });
  const manager = new NavigationMenus(context);
  const first = createCanvas(document.createElement("div"), { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [
    { id: "one", type: "core/navigation", attrs: { ref: 7 } },
    { id: "two", type: "core/navigation", attrs: { ref: 7, overlayMenu: "never", ariaLabel: "页脚导航" } },
  ] } });
  const second = createCanvas(document.createElement("div"), { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [{ id: "third", type: "core/navigation", attrs: { ref: 7 } }] } });
  const detach1 = manager.attach(first.view, first.codec), detach2 = manager.attach(second.view, second.codec);
  const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
  const article = first.getTree();
  const otherArticle = second.getTree();
  const link = (canvas: typeof first, index = 0) => canvas.view.state.doc.child(index).firstChild!;
  const edit = (label: string) => {
    first.view.dispatch(closeHistory(first.view.state.tr).insertText(label, 2, 2 + link(first).content.size));
  };
  try {
    await manager.load(7); await flush();
    expect(link(first).textContent).toBe("Shared Link");
    expect(link(first, 1).textContent).toBe("Shared Link");
    expect(link(first).attrs.id).not.toBe(link(first, 1).attrs.id);
    document.body.append(first.view.dom.parentElement!);
    const label = first.view.dom.querySelector<HTMLElement>(".npe-navigation-label")!;
    first.view.focus();
    label.textContent = "DOM Typed Link";
    label.dispatchEvent(new InputEvent("input", { bubbles: true, inputType: "insertText", data: "DOM Typed Link" }));
    await flush();
    expect(link(first).textContent).toBe("DOM Typed Link");
    expect(manager.pending).toHaveLength(1);
    expect(link(second).textContent).toBe("DOM Typed Link");
    expect(undo(first.view.state, first.view.dispatch)).toBe(true);
    first.view.dom.parentElement!.remove();
    edit("Changed Link");
    expect(link(second).textContent).toBe("Changed Link");
    expect(link(first, 1).textContent).toBe("Changed Link");
    expect(first.getTree()).toEqual(article);
    expect(manager.pending).toHaveLength(1);
    expect(undo(first.view.state, first.view.dispatch)).toBe(true);
    expect(link(second).textContent).toBe("Shared Link");
    expect(manager.pending).toHaveLength(0);

    // 在同一篇文章先改引用 A，再从引用 B 移动共享菜单里的子项。
    const { view } = first;
    const select = (id: string) => {
      const { pos } = findById(view.state.doc, id)!;
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
    };
    const references = () => [view.state.doc.child(0), view.state.doc.child(1), second.view.state.doc.firstChild!];
    const projected = references().map((nav) => ({
      attrs: nav.attrs,
      untouched: nav.firstChild!,
      submenuId: nav.lastChild!.attrs.id,
      children: [nav.lastChild!.child(1).attrs.id, nav.lastChild!.child(2).attrs.id],
    }));
    const reorderedBody = { ...initialBody, blocks: [
      initialBody.blocks[0],
      { ...submenu, children: [...submenu.children].reverse() },
    ] };
    const expectState = (overlayMenu: "mobile" | "always", moved: boolean) => {
      const draft = manager.drafts.get(7)!;
      expect(draft.body).toEqual(moved ? reorderedBody : persistedBody);
      if (!moved) expect(draft.body).toBe(draft.saved);
      expect(manager.pending).toHaveLength(moved ? 1 : 0);
      references().forEach((nav, index) => {
        const before = projected[index]!;
        expect(nav.attrs).toEqual(index === 0 ? { ...before.attrs, overlayMenu } : before.attrs);
        expect(nav.firstChild).toBe(before.untouched);
        expect(nav.lastChild!.attrs.id).toBe(before.submenuId);
        const ids = [nav.lastChild!.child(1).attrs.id, nav.lastChild!.child(2).attrs.id];
        expect(ids).toEqual(moved ? [...before.children].reverse() : before.children);
      });
      expect(first.getTree()).toEqual(overlayMenu === "mobile" ? article : {
        ...article, blocks: [
          { ...article.blocks[0], attrs: { ...article.blocks[0]!.attrs, overlayMenu } },
          article.blocks[1],
        ],
      });
      expect(second.getTree()).toEqual(otherArticle);
    };
    const run = (command: Command) => expect(command(view.state, view.dispatch, view)).toBe(true);
    select("one");
    run(setBlockAttrs({ overlayMenu: "always" }));
    expectState("always", false);
    select(String(projected[1]!.children[0]));
    run(moveBlocks(1));
    expectState("always", true);
    run(undo);
    expectState("always", false);
    run(undo);
    expectState("mobile", false);
    run(redo);
    expectState("always", false);
    run(redo);
    expectState("always", true);
    run(undo);
    run(undo);

    edit("Unsaved Link"); conflict = true;
    await expect(manager.save(manager.drafts.get(7)!)).rejects.toThrow();
    expect(manager.drafts.get(7)!.body.blocks[0]!.attrs!.label).toBe("Unsaved Link");
    expect(manager.pending).toHaveLength(1);
    conflict = false; await manager.save(manager.drafts.get(7)!);
    expect(manager.pending).toHaveLength(0);
    edit("Discarded Link"); manager.discard(manager.drafts.get(7)!);
    expect(link(first).textContent).toBe("Unsaved Link");
    expect(link(second).textContent).toBe("Unsaved Link");
    expect(manager.pending).toHaveLength(0);
    first.view.setProps({ editable: () => false });
    expect(selectNavigationMenu(first.view, "one", 8)).toBe(false);
  } finally { detach1(); detach2(); first.destroy(); second.destroy(); request.mockRestore(); }
});

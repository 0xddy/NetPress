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

it("共享导航含 ref=0 均只读预览真实菜单，隐藏影子子项且不允许插入", async () => {
  const host = document.createElement("div");
  document.body.append(host);
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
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
          html: '<nav aria-label="真实菜单"><a href="/real">真实子项</a></nav>',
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

it("空内联导航展示真实回退，添加后可编辑且撤销恢复预览，迟到响应不覆盖作者内容", async () => {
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
    tree: { v: 1, blocks: [{ id: "inline", type: "core/navigation", attrs: {} }] },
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
    html: `<nav><a href="/fallback">${label}</a></nav>`,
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
    const click = new MouseEvent("click", { bubbles: true, cancelable: true });
    host.querySelector(".npe-navigation-preview a")!.dispatchEvent(click);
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


it("共享菜单两篇文章及多个引用复用独立草稿，正常文字编辑与撤销不写文章，冲突及分项放弃保留实体边界", async () => {
  const { NavigationMenus, selectNavigationMenu } = await import("../navigation-menus");
  const context = { apiBase: "/menus-test", csrf: { header: "X", token: "t" }, locale: "zh-CN", user: { id: 741, name: "admin", capabilities: ["site:themes"] }, contentId: null, contentType: "post" };
  const initialBody = { v: 1 as const, blocks: [{ id: "canonical-link", type: "core/navigation-link", attrs: { label: "Shared Link", url: "/shared" } }] };
  const record = { id: 7, title: "Shared Test", body: initialBody, version: 3, status: "published" };
  let conflict = false;
  const request = vi.spyOn(globalThis, "fetch").mockImplementation(async (_url, init) => {
    if (init?.method === "PUT") return new Response(JSON.stringify(conflict ? { title: "Conflict" } : { ...record, version: 4, body: JSON.parse(String(init.body)).body }), { status: conflict ? 409 : 200 });
    return new Response(JSON.stringify(record), { status: 200 });
  });
  const manager = new NavigationMenus(context);
  const first = createCanvas(document.createElement("div"), { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [{ id: "one", type: "core/navigation", attrs: { ref: 7 } }, { id: "two", type: "core/navigation", attrs: { ref: 7 } }] } });
  const second = createCanvas(document.createElement("div"), { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [{ id: "third", type: "core/navigation", attrs: { ref: 7 } }] } });
  const detach1 = manager.attach(first.view, first.codec), detach2 = manager.attach(second.view, second.codec);
  const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
  const article = first.getTree();
  const edit = (label: string) => { const link = first.view.state.doc.firstChild!.firstChild!; first.view.dispatch(closeHistory(first.view.state.tr).insertText(label, 2, 2 + link.content.size)); };
  try {
    await manager.load(7); await flush();
    expect(first.view.state.doc.child(0).textContent).toBe("Shared Link");
    expect(first.view.state.doc.child(1).textContent).toBe("Shared Link");
    expect(first.view.state.doc.child(0).firstChild!.attrs.id).not.toBe(first.view.state.doc.child(1).firstChild!.attrs.id);
    document.body.append(first.view.dom.parentElement!);
    const label = first.view.dom.querySelector<HTMLElement>(".npe-navigation-label")!;
    first.view.focus();
    label.textContent = "DOM Typed Link";
    label.dispatchEvent(new InputEvent("input", { bubbles: true, inputType: "insertText", data: "DOM Typed Link" }));
    await flush();
    expect(first.view.state.doc.child(0).textContent).toBe("DOM Typed Link");
    expect(manager.pending).toHaveLength(1);
    expect(second.view.state.doc.textContent).toBe("DOM Typed Link");
    expect(undo(first.view.state, first.view.dispatch)).toBe(true);
    first.view.dom.parentElement!.remove();
    edit("Changed Link");
    expect(second.view.state.doc.textContent).toBe("Changed Link");
    expect(first.view.state.doc.child(1).textContent).toBe("Changed Link");
    expect(first.getTree()).toEqual(article);
    expect(manager.pending).toHaveLength(1);
    expect(undo(first.view.state, first.view.dispatch)).toBe(true);
    expect(second.view.state.doc.textContent).toBe("Shared Link");
    expect(manager.pending).toHaveLength(0);
    edit("Unsaved Link"); conflict = true;
    await expect(manager.save(manager.drafts.get(7)!)).rejects.toThrow();
    expect(manager.drafts.get(7)!.body.blocks[0]!.attrs!.label).toBe("Unsaved Link");
    expect(manager.pending).toHaveLength(1);
    conflict = false; await manager.save(manager.drafts.get(7)!);
    expect(manager.pending).toHaveLength(0);
    edit("Discarded Link"); manager.discard(manager.drafts.get(7)!);
    expect(first.view.state.doc.firstChild!.textContent).toBe("Unsaved Link");
    expect(second.view.state.doc.textContent).toBe("Unsaved Link");
    expect(manager.pending).toHaveLength(0);
    first.view.setProps({ editable: () => false });
    expect(selectNavigationMenu(first.view, "one", 8)).toBe(false);
  } finally { detach1(); detach2(); first.destroy(); second.destroy(); request.mockRestore(); }
});

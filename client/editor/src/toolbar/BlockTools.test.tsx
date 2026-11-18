import { readFileSync } from "node:fs";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { splitBlock } from "prosemirror-commands";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { editedSectionId } from "../canvas/editing-mode";
import { redo, undo } from "prosemirror-history";
import { SiblingSelection } from "../canvas/block-selection";
import { findById } from "../serialize/ids";
import { afterEach, describe, expect, it, vi } from "vitest";
import { createCanvas, type Canvas } from "../canvas/create";
import type { MediaService } from "../media/service";
import { fakeMediaService, mediaInfo } from "../media/testing";
import { CORE_BLOCKS } from "../schema/definitions";
import { docToTree } from "../serialize/json";
import { createStore } from "../ui/store";
import { BlockTools } from "./BlockTools";
import { DefaultAppender } from "./DefaultAppender";

const THREE = {
  v: 1 as const,
  blocks: [
    { id: "a", type: "core/paragraph", attrs: { text: "一" } },
    { id: "b", type: "core/heading", attrs: { text: "二", level: 2 } },
    {
      id: "g",
      type: "core/group",
      children: [{ id: "p", type: "core/paragraph", attrs: { text: "里面" } }],
    },
  ],
};

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let mounts: HTMLElement[] = [];

async function setup(
  select: (canvas: Canvas) => void,
  fixed = false,
  definitions = CORE_BLOCKS,
  media?: MediaService,
) {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  host.className = "npe-app__canvas";
  document.body.append(host, ui);
  mounts.push(host, ui);
  const said: string[] = [];
  const canvas = createCanvas(host, { definitions, tree: THREE, media });
  const store = createStore(canvas, null, media);
  canvas.view.setProps({
    dispatchTransaction(tr) {
      canvas.view.updateState(canvas.view.state.apply(tr));
      store.notify(tr);
    },
  });
  select(canvas);
  store.notify();
  const renderTools = (
    isFixed: boolean,
    linkRequested = false,
    onLinkClose?: () => void,
    mobile = false,
  ) =>
    render(
      <BlockTools
        store={store}
        container={host}
        fixed={isFixed}
        mobile={mobile}
        linkRequested={linkRequested}
        onLinkClose={onLinkClose}
        announce={(text) => said.push(text)}
      />,
      ui,
    );
  renderTools(fixed);
  await flush();
  return { canvas, store, ui, said, host, renderTools };
}

afterEach(() => {
  for (const element of mounts) {
    render(null, element);
    element.remove();
  }
  mounts = [];
  document.body.querySelectorAll(".npe-c-popover").forEach((node) => node.remove());
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

function button(root: ParentNode, label: string): HTMLButtonElement {
  const found = [...root.querySelectorAll<HTMLButtonElement>("button")].find(
    (item) => (item.getAttribute("aria-label") ?? item.textContent?.trim()) === label,
  );
  if (!found) throw new Error(`没有「${label}」`);
  return found;
}

function click(root: ParentNode, label: string): void {
  button(root, label).dispatchEvent(new MouseEvent("click", { bubbles: true }));
}

const switcherLabel = (title: string) => sprintf(__("BlockTools.ChangeBlockTypeOrStyle"), title);

async function openTransformMenu(ui: HTMLElement, title: string): Promise<HTMLElement> {
  await act(async () => click(ui, switcherLabel(title)));
  const menu = document.body.querySelector<HTMLElement>('[role="menu"]');
  expect(menu).not.toBeNull();
  return menu!;
}

function menuLabels(menu: HTMLElement): string[] {
  return [...menu.querySelectorAll('[role^="menuitem"]')].map((item) => item.textContent!.trim());
}

describe("区块工具栏（WordPress 式）", () => {
  it("空段落聚焦才显示追加器，文档尺寸变化时更新位置与行高", async () => {
    const { canvas, store, host, ui } = await setup(() => {});
    render(null, ui);
    canvas.setTree({
      v: 1,
      blocks: [{ id: "empty", type: "core/paragraph", attrs: { text: "" } }],
    });
    host.classList.add("npe-body");
    host.append(ui);
    const title = document.createElement("input");
    host.prepend(title);
    const style = document.createElement("style");
    style.textContent = readFileSync("src/toolbar/wp-block-tools.css", "utf8");
    document.head.append(style);
    mounts.push(style);
    const paragraph = canvas.view.dom.firstElementChild!;
    let rect = new DOMRect(40, 120, 640, 32);
    vi.spyOn(paragraph, "getBoundingClientRect").mockImplementation(() => rect);
    const observe = vi.fn();
    const disconnect = vi.fn();
    let resize = () => {};
    vi.stubGlobal(
      "ResizeObserver",
      class {
        constructor(callback: () => void) {
          resize = callback;
        }
        observe = observe;
        disconnect = disconnect;
      },
    );
    act(() => {
      render(
        <DefaultAppender
          store={store}
          container={host}
          onBrowseAll={() => {}}
          announce={() => {}}
        />,
        ui,
      );
    });
    const appender = ui.querySelector<HTMLElement>(".npe-appender")!;
    expect(observe).toHaveBeenCalledWith(host);
    expect(observe).toHaveBeenCalledWith(canvas.view.dom);
    expect(appender.style.top).toBe("120px");
    expect(appender.style.height).toBe("32px");
    expect(getComputedStyle(appender).alignItems).toBe("center");
    title.focus();
    expect(getComputedStyle(appender).visibility).toBe("hidden");
    act(() => canvas.view.focus());
    expect(getComputedStyle(appender).visibility).toBe("visible");
    button(ui, "添加区块").focus();
    expect(getComputedStyle(appender).visibility).toBe("visible");

    // 短页容器保持原尺寸，只由文档的 ResizeObserver 通知重新测量。
    rect = new DOMRect(40, 152, 640, 32);
    act(() => resize());
    expect(appender.style.top).toBe("152px");
    rect = new DOMRect(40, 152, 640, 48);
    act(() => resize());
    expect(appender.style.height).toBe("48px");
    host.scrollTop = 64;
    rect = new DOMRect(40, 88, 640, 20);
    act(() => resize());
    expect(appender.style.top).toBe("152px");
    expect(appender.style.height).toBe("20px");
    title.focus();
    expect(getComputedStyle(appender).visibility).toBe("hidden");
    act(() => canvas.view.focus());
    vi.spyOn(window, "scrollBy").mockImplementation(() => {});
    act(() => click(ui, "添加区块"));
    expect(button(ui, "添加区块").getAttribute("aria-expanded")).toBe("true");
    expect(document.body.querySelector(".npe-quick")).not.toBeNull();
    expect(getComputedStyle(appender).visibility).toBe("visible");
    expect(canvas.view.state.selection).toBeInstanceOf(TextSelection);
    const toggle = button(ui, "添加区块");
    act(() => toggle.click());
    expect(document.body.querySelector(".npe-quick")).toBeNull();
    expect(document.activeElement).toBe(toggle);
    act(() => toggle.click());
    // 面板打开期间，正文前方发生变化，点击标题仍应保留末尾的空段落。
    act(() => {
      const { state } = canvas.view;
      canvas.view.dispatch(state.tr.insert(0, state.doc.lastChild!.type.create()));
    });
    act(() => {
      title.dispatchEvent(new MouseEvent("mousedown", { bubbles: true }));
      title.focus();
    });
    expect(document.body.querySelector(".npe-quick")).toBeNull();
    expect(document.activeElement).toBe(title);
    expect(canvas.view.state.doc.childCount).toBe(2);
    expect(paragraph.classList.contains("ProseMirror-selectednode")).toBe(false);
    expect(getComputedStyle(appender).visibility).toBe("hidden");
    act(() => render(null, ui));
    expect(disconnect).toHaveBeenCalled();
    canvas.destroy();
  });

  it("挂载后立即改变选区，格式按钮同步可用状态", async () => {
    const { canvas, ui } = await setup(
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 1))),
      true,
    );
    expect(button(ui, "粗体").disabled).toBe(true);
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, 1, 2)),
    );
    await flush();
    expect(button(ui, "粗体").disabled).toBe(false);
  });

  it("重新挂载时仍响应 Ctrl K 请求，关闭后再次挂载不会重开", async () => {
    const { ui, renderTools } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 1, 2))),
    );
    render(null, ui);
    const close = vi.fn(() => renderTools(false));
    renderTools(false, true, close);
    await flush();
    const input = document.body.querySelector<HTMLInputElement>(".npe-wlink__input")!;
    expect(input).not.toBeNull();
    expect(input.closest(".npe-c-popover")?.classList.contains("is-positioned")).toBe(true);
    expect(document.activeElement).toBe(input);
    // Popover 的键盘监听在 effect 中安装。
    await new Promise((resolve) => setTimeout(resolve, 60));
    input.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await flush();
    expect(close).toHaveBeenCalledOnce();
    expect(document.body.querySelector(".npe-wlink")).toBeNull();
    render(null, ui);
    renderTools(false);
    await flush();
    expect(document.body.querySelector(".npe-wlink")).toBeNull();
  });

  it("顶部与手机停靠跳过测量和拖动，切回浮动恢复父选择器、定位与滚动监听", async () => {
    const addListener = vi.spyOn(HTMLElement.prototype, "addEventListener");
    const { ui, host, canvas, renderTools } = await setup((c) => {
      c.view.dispatch(
        c.view.state.tr.setSelection(
          TextSelection.create(c.view.state.doc, c.view.state.doc.content.size - 3),
        ),
      );
      vi.spyOn(
        c.view.nodeDOM(c.view.state.selection.$from.before()) as HTMLElement,
        "getBoundingClientRect",
      ).mockReturnValue(new DOMRect(40, -80, 600, 32));
      vi.spyOn(c.view, "nodeDOM");
    }, true);
    expect(canvas.view.nodeDOM).not.toHaveBeenCalled();
    expect(addListener.mock.calls.filter(([type]) => type === "scroll")).toHaveLength(0);
    const wrap = ui.querySelector<HTMLElement>(".npe-wbt-wrap")!;
    expect(wrap.classList.contains("is-fixed")).toBe(true);
    expect(wrap.style.top).toBe("");
    expect(wrap.style.left).toBe("");
    expect(ui.querySelector(".npe-wbt__parent")).toBeNull();
    expect(ui.querySelector('[aria-label="拖动"]')).toBeNull();

    await act(async () => {
      renderTools(false);
      await flush();
    });
    expect(canvas.view.nodeDOM).toHaveBeenCalled();
    const floatingWrap = ui.querySelector<HTMLElement>(".npe-wbt-wrap")!;
    expect(floatingWrap.style.top).toBe("-136px");
    expect(floatingWrap.style.left).toBe("40px");
    // 区块滚出视口时浮动栏随区块离开，不能钳在画布顶部。
    const target = canvas.view.nodeDOM(canvas.view.state.selection.$from.before()) as HTMLElement;
    vi.mocked(target.getBoundingClientRect).mockReturnValue(new DOMRect(56, -160, 600, 32));
    act(() => {
      host.dispatchEvent(new Event("scroll"));
    });
    expect(floatingWrap.style.top).toBe("-216px");
    expect(floatingWrap.style.left).toBe("56px");
    expect(ui.querySelector(".npe-wbt__parent")).not.toBeNull();
    expect(button(ui, "拖动").draggable).toBe(true);
    const removeListener = vi.spyOn(host, "removeEventListener");
    const nodeDOM = vi.mocked(canvas.view.nodeDOM);
    nodeDOM.mockClear();
    renderTools(false, false, undefined, true);
    await flush();
    expect(removeListener).toHaveBeenCalledWith("scroll", expect.any(Function));
    host.dispatchEvent(new Event("scroll"));
    expect(nodeDOM).not.toHaveBeenCalled();
    expect(ui.querySelector(".npe-wbt__parent")).toBeNull();
    expect(ui.querySelector<HTMLElement>(".npe-wbt-wrap")!.style.top).toBe("");
    expect(ui.querySelector<HTMLElement>(".npe-wbt-wrap")!.style.left).toBe("");
    expect(ui.querySelector(".npe-wbt-wrap.is-mobile")).not.toBeNull();
    expect(ui.querySelector(".npe-wbt-wrap.is-fixed")).toBeNull();
    expect(ui.querySelector('[aria-label="拖动"]')).toBeNull();
    renderTools(false);
    await flush();
    expect(ui.querySelector(".npe-wbt__parent")).not.toBeNull();
    expect(button(ui, "拖动").draggable).toBe(true);
  });

  it.each([1, 4])("文本对齐写入既有 align，更新菜单和图标（位置 %i）", async (pos) => {
    const { ui, canvas } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, pos))),
    );
    expect(ui.querySelector('[aria-label="更改对齐方式"]')).toBeNull();
    const before = button(ui, "对齐文本").querySelector("svg")!.innerHTML;
    click(ui, "对齐文本");
    await flush();
    const items = [...document.body.querySelectorAll<HTMLElement>('[role="menuitemradio"]')];
    expect(items.map((item) => item.textContent)).toEqual(["左对齐文字", "居中文字", "右对齐文字"]);
    expect(items.every((item) => item.getAttribute("aria-checked") === "false")).toBe(true);
    expect(items.every((item) => item.querySelector("svg"))).toBe(true);
    items[1]!.click();
    await flush();
    expect(canvas.view.state.doc.nodeAt(pos - 1)!.attrs.align).toBe("center");
    expect(button(ui, "对齐文本").querySelector("svg")!.innerHTML).not.toBe(before);
    click(ui, "对齐文本");
    await flush();
    expect(
      document.body.querySelector('[role="menuitemradio"][aria-checked="true"]')!.textContent,
    ).toBe("居中文字");
  });

  it("从区块工具栏立即上移，单次撤销保留刚输入的两段", async () => {
    const { ui, canvas } = await setup((c) =>
      c.setTree({ v: 1, blocks: [{ id: "first", type: "core/paragraph" }] }),
    );
    const { view } = canvas;
    const clock = vi.spyOn(Date, "now").mockReturnValue(1_000);
    try {
      view.dispatch(view.state.tr.insertText("第一段"));
      expect(splitBlock(view.state, view.dispatch)).toBe(true);
      view.dispatch(view.state.tr.insertText("第二段"));
      const before = canvas.getTree();
      const beforeSelection = view.state.selection;
      expect(before.blocks.map((block) => block.attrs?.text)).toEqual(["第一段", "第二段"]);

      await flush();
      click(ui, "上移");
      const moved = canvas.getTree();
      const movedSelection = view.state.selection;
      expect(moved.blocks).toEqual([before.blocks[1], before.blocks[0]]);
      expect(movedSelection.$from.parent.textContent).toBe("第二段");

      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(before);
      expect(view.state.selection.eq(beforeSelection)).toBe(true);
      expect(redo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(moved);
      expect(view.state.selection.eq(movedSelection)).toBe(true);
    } finally {
      clock.mockRestore();
      render(null, ui);
      canvas.destroy();
    }
  });

  it("分组：切换器、拖动把手、上移下移、文字格式、选项", async () => {
    const { ui, canvas, said } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 4))),
    );
    const toolbar = ui.querySelector('[role="toolbar"]')!;
    expect(toolbar.getAttribute("aria-label")).toBe("区块工具");
    // 切换器（点开「变换为 / 包进」）、把手和上下移动按钮
    expect(ui.querySelector('[aria-label="二级标题：更改区块类型或样式"]')).not.toBeNull();
    expect(button(ui, "拖动").draggable).toBe(true);
    expect(ui.querySelectorAll(".npe-wbt__mover-btn")).toHaveLength(2);
    // 文字格式并进了工具栏，不再是单独浮着的一条
    expect(ui.querySelector('[aria-label="粗体"]')).not.toBeNull();
    expect(ui.querySelector('[aria-label="斜体"]')).not.toBeNull();
    expect(ui.querySelector('[aria-label="链接"]')).not.toBeNull();
    expect(ui.querySelector('[aria-label="选项"]')).not.toBeNull();
    // 工具栏只有一个按钮能用 Tab 停进来（其余 -1），← → 在里面走
    const items = [...ui.querySelectorAll<HTMLElement>("[data-npe-tb-item]")];
    expect(items.filter((item) => item.tabIndex === 0)).toHaveLength(1);

    click(ui, "下移");
    await flush();
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((b) => b.id)).toEqual([
      "a",
      "g",
      "b",
    ]);
    expect(said).toContain("已下移");

    // 只有 supports.align 的导航也显示真实宽度操作，清除后恢复普通流且保留子项。
    canvas.setTree({ v: 1, blocks: [{ id: "implicit-nav", type: "core/navigation", children: [
      { id: "implicit-link", type: "core/navigation-link", attrs: { label: "保留链接", url: "/target" } },
    ] }] });
    canvas.view.dispatch(canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)));
    await flush();
    const navigationBefore = canvas.getTree();
    for (const [label, value] of [[__("LayoutPanel.WideWidth"), "wide"], [__("BlockTools.FullWidth"), "full"], [__("BlockToolbar.AlignNone"), null]] as const) {
      click(ui, __("BlockTools.ChangeAlignment"));
      await flush();
      const choices = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitemradio"]')];
      const choice = choices.find((item) => item.textContent === label)!;
      expect(choice).toBeDefined();
      choice.click();
      await flush();
      expect(canvas.view.state.doc.firstChild!.attrs.align).toBe(value);
      expect(canvas.getTree().blocks[0]!.children).toEqual(navigationBefore.blocks[0]!.children);
    }
    expect(canvas.getTree()).toEqual(navigationBefore);

    const justification = __("LayoutToolbar.ChangeItemsJustification");
    const trigger = button(ui, justification);
    const center = __("LayoutPanel.JustifyItemsCenter");
    expect(ui.querySelector(`[aria-label="${__("ButtonGroupLayout.ChangeVertical")}"]`)).toBeNull();
    for (const [checked, value] of [[false, "center"], [true, undefined]] as const) {
      trigger.click();
      await flush();
      const choice = button(document.querySelector('[role="menu"]')!, center);
      expect(choice.getAttribute("role")).toBe("menuitemradio");
      expect(choice.getAttribute("aria-checked")).toBe(String(checked));
      choice.focus();
      // jsdom 不会根据 Enter 的默认行为生成按钮点击。
      const enter = new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true });
      if (choice.dispatchEvent(enter)) {
        choice.click();
      }
      await flush();
      expect(canvas.view.state.doc.firstChild!.attrs.layout.justifyContent).toBe(value);
      expect(trigger.getAttribute("aria-expanded")).toBe("false");
      expect(document.activeElement).toBe(trigger);
    }
    trigger.click();
    await flush();
    const left = button(document.querySelector('[role="menu"]')!, __("LayoutPanel.JustifyItemsLeft"));
    expect(left.getAttribute("aria-checked")).toBe("true");
    left.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await flush();
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(document.activeElement).toBe(trigger);
    expect(canvas.getTree().blocks).toEqual([
      { ...navigationBefore.blocks[0], attrs: { layout: { type: "flex" } } },
    ]);
  });

  it("标题切换器按当前级别显示，切换保留富文本和锚点，可撤销并应用已注册样式", async () => {
    const heading = {
      id: "heading",
      type: "core/heading",
      attrs: { text: "<strong>路线</strong>与<a href=\"/map\">地图</a>", level: 3, anchor: "route", levelOptions: [2, 3] },
    };
    const definitions = CORE_BLOCKS.map((definition) => definition.name === heading.type
      ? { ...definition, styles: [{ name: "boxed", label: "带框" }] }
      : definition);
    const { canvas, ui } = await setup((c) => {
      c.setTree({ v: 1, blocks: [heading] });
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 2)));
    }, false, definitions);
    const expectIcon = (title: string, level: number) => {
      const expected = document.createElement("div");
      render(<WpIcon name={`heading-level-${level}`} />, expected);
      expect(button(ui, switcherLabel(title)).querySelector("svg")?.innerHTML)
        .toBe(expected.querySelector("svg")!.innerHTML);
      render(null, expected);
    };
    const menu = () => document.body.querySelector<HTMLElement>('[role="menu"]')!;
    const open = async (title: string) => {
      click(ui, switcherLabel(title));
      await flush();
    };
    try {
      expect(canvas.getTree().blocks).toEqual([heading]);
      expectIcon("三级标题", 3);
      await open("三级标题");
      const levels = [...menu().querySelectorAll<HTMLButtonElement>('[role="menuitem"]')]
        .filter((item) => item.textContent?.endsWith("级标题"));
      expect(levels.map((item) => item.textContent)).toEqual([
        "一级标题", "二级标题", "四级标题", "五级标题", "六级标题",
      ]);
      click(menu(), "四级标题");
      await flush();
      expect(canvas.getTree().blocks).toEqual([{ ...heading, attrs: { ...heading.attrs, level: 4 } }]);
      expect(canvas.view.dom.querySelector("h4#route strong")?.textContent).toBe("路线");
      expectIcon("四级标题", 4);

      expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
      await flush();
      expect(canvas.getTree().blocks).toEqual([heading]);
      expectIcon("三级标题", 3);

      await open("三级标题");
      click(menu(), "带框");
      await flush();
      expect(canvas.getTree().blocks).toEqual([{ ...heading, attrs: { ...heading.attrs, style: "boxed" } }]);
      expect(canvas.view.dom.querySelector("h3#route.is-style-boxed")).not.toBeNull();
      await open("三级标题");
      expect(button(menu(), "带框").getAttribute("aria-checked")).toBe("true");
    } finally {
      canvas.destroy();
    }
  });

  it("布局区块的切换菜单选中旧样式类，应用注册样式或默认样式时保留自定义类", async () => {
    const layouts = [
      { id: "group", type: "core/group", title: __("GroupLayout.Group"), label: "组高亮" },
      { id: "columns", type: "core/columns", title: __("Blocks.Columns"), label: "多栏高亮" },
      { id: "column", type: "core/column", title: __("Blocks.Columns"), label: "单栏高亮" },
    ];
    const definitions = CORE_BLOCKS.map((definition) => {
      const layout = layouts.find(({ type }) => type === definition.name);
      return layout ? { ...definition, styles: [
        { name: "boxed", label: "带框" },
        { name: "accent", label: layout.label },
      ] } : definition;
    });
    const className = "feature is-style-local";
    const attrs = { className: "feature is-style-boxed is-style-local is-style-default" };
    const { canvas, ui } = await setup((c) => c.setTree({
      v: 1,
      blocks: [{ id: "group", type: "core/group", attrs, children: [
        { id: "columns", type: "core/columns", attrs, children: [
          { id: "column", type: "core/column", attrs, children: [
            { id: "text", type: "core/paragraph", attrs: { text: "布局内容" } },
          ] },
        ] },
      ] }],
    }), true, definitions);
    const defaultLabel = __("Common.Default");
    const openStyles = async (title: string) => {
      const menu = await openTransformMenu(ui, title);
      const styles = menu.querySelector<HTMLElement>(`[role="group"][aria-label="${__("BlockStyles.Styles")}"]`);
      expect(styles).not.toBeNull();
      return styles!;
    };
    try {
      const { view } = canvas;
      for (const { id, title, label } of layouts) {
        const current = () => findById(view.state.doc, id)!;
        await act(() => view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, current().pos))));

        const styles = await openStyles(title);
        expect(menuLabels(styles)).toEqual([defaultLabel, "带框", label]);
        expect(button(styles, "带框").getAttribute("aria-checked")).toBe("true");
        await act(() => click(styles, label));
        expect(current().node.attrs).toMatchObject({ style: "accent", className });

        const applied = await openStyles(title);
        expect(button(applied, label).getAttribute("aria-checked")).toBe("true");
        await act(() => click(applied, defaultLabel));
        expect(current().node.attrs).toMatchObject({ style: null, className });
      }
    } finally {
      canvas.destroy();
    }
  });

  it("内容锁定的组按注册顺序轮换样式并经过默认项，保留锁和内容", async () => {
    const definitions = CORE_BLOCKS.map((definition) => definition.name === "core/group"
      ? { ...definition, styles: [
          { name: "accent", label: "高亮" },
          { name: "default", label: __("Common.Default") },
          { name: "quiet", label: "淡雅" },
        ] }
      : definition);
    const section = {
      id: "section", type: "core/group",
      attrs: { templateLock: "contentOnly", className: "feature is-style-quiet" },
      children: [{ id: "text", type: "core/paragraph", attrs: { text: "可编辑内容" } }],
    };
    const { canvas, ui } = await setup((c) => {
      c.setTree({ v: 1, blocks: [section] });
      c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0)));
    }, true, definitions);
    try {
      for (const style of ["accent", null, "quiet"]) {
        await act(() => click(ui, __("Zoom.ShuffleStyles")));
        expect(canvas.getTree().blocks).toEqual([{
          ...section,
          attrs: { templateLock: "contentOnly", className: "feature", ...(style ? { style } : {}) },
        }]);
      }
    } finally {
      canvas.destroy();
    }
  });

  it("视频与 GIF 变体按当前类型提供切换，切回视频时只恢复播放控件", async () => {
    const video = {
      id: "route-video", type: "core/video",
      attrs: {
        src: "/media/route.mp4", poster: "/media/route.jpg", caption: "<strong>路线</strong>",
        anchor: "route", playsInline: false, preload: "metadata",
      },
    };
    const gifAttrs = { controls: false, autoplay: true, loop: true, muted: true, playsInline: true };
    const { canvas, ui } = await setup((c) => {
      c.setTree({ v: 1, blocks: [{
        id: "group", type: "core/group", attrs: { allowedBlocks: ["core/image", "core/video"] },
        children: [video],
      }] });
      const { pos } = findById(c.view.state.doc, video.id)!;
      c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, pos)));
    }, true);
    try {
      const currentAttrs = () => findById(canvas.view.state.doc, video.id)!.node.attrs;
      const originalAttrs = currentAttrs();
      const videoTitle = __("Video.Video");
      const gifTitle = __("Video.Gif");
      const videoMenu = await openTransformMenu(ui, videoTitle);
      expect(menuLabels(videoMenu)).not.toContain(videoTitle);
      await act(async () => click(videoMenu, gifTitle));
      expect(currentAttrs()).toEqual({ ...originalAttrs, ...gifAttrs });

      const gifMenu = await openTransformMenu(ui, gifTitle);
      expect(menuLabels(gifMenu)).not.toContain(gifTitle);
      await act(async () => click(gifMenu, videoTitle));
      expect(currentAttrs()).toEqual({ ...originalAttrs, ...gifAttrs, controls: true });
      expect(canvas.getTree().blocks[0]?.children?.[0]).toMatchObject({
        id: video.id, type: video.type, attrs: { caption: video.attrs.caption },
      });
      expect(button(ui, switcherLabel(videoTitle))).toBeDefined();
    } finally {
      canvas.destroy();
    }
  });

  it("GIF 图片只用匹配的伴生视频转换，保留块 ID、锚点和富文本图注", async () => {
    const animated = mediaInfo(43, {
      url: "/media/43.gif", mimeType: "image/gif", width: 640, height: 360,
      animatedVideoUrl: "/media/43-animated.mp4", animatedVideoPosterUrl: "/media/43-poster.png",
    });
    const media = fakeMediaService({ items: {
      41: mediaInfo(41, { url: "/media/41.gif", mimeType: "image/gif" }),
      42: animated,
      43: animated,
    } });
    const caption = "<strong>路线</strong>预览";
    const blocks = [41, 42, 43].map((id) => ({
      id: `image-${id}`, type: "core/image",
      attrs: { media: id, src: `/media/${id}.gif`, caption, anchor: `route-${id}` },
    }));
    const select = (c: Canvas, id: number) => {
      const { pos } = findById(c.view.state.doc, `image-${id}`)!;
      c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, pos)));
    };
    const { canvas, ui } = await setup((c) => {
      c.setTree({ v: 1, blocks });
      select(c, 41);
    }, true, CORE_BLOCKS, media);
    try {
      const imageTitle = __("Image.Image");
      const videoTitle = __("Video.Video");
      for (const id of [41, 42]) {
        await act(async () => select(canvas, id));
        const menu = await openTransformMenu(ui, imageTitle);
        expect(media.calls).toContain(`get:${id}`);
        expect(menuLabels(menu)).not.toContain(videoTitle);
        await act(async () => click(ui, switcherLabel(imageTitle)));
      }

      await act(async () => select(canvas, 43));
      const menu = await openTransformMenu(ui, imageTitle);
      expect(media.calls).toContain("get:43");
      await act(async () => click(menu, videoTitle));
      expect(canvas.getTree().blocks[2]).toMatchObject({
        id: "image-43", type: "core/video",
        attrs: {
          media: 43, caption, anchor: "route-43", src: animated.animatedVideoUrl,
          poster: animated.animatedVideoPosterUrl, width: 640, height: 360,
          controls: false, autoplay: true, loop: true, muted: true,
        },
      });
      expect(findById(canvas.view.state.doc, "image-43")!.node.attrs.playsInline).toBe(true);
      expect(button(ui, switcherLabel(__("Video.Gif")))).toBeDefined();
    } finally {
      canvas.destroy();
    }
  });

  it("选项菜单按 WP 的分组列出，带快捷键", async () => {
    const { ui } = await setup((c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 1))),
    );
    click(ui, "选项");
    await flush();
    const menu = document.body.querySelector('[role="menu"]')!;
    const labels = [...menu.querySelectorAll(".npe-c-menu__text")].map((node) =>
      node.textContent?.trim(),
    );
    expect(labels).toContain("创建副本");
    expect(labels).toContain("在之前添加");
    expect(labels).toContain("在之后添加");
    expect(labels).toContain("删除");
    expect(labels).not.toContain("解除组合");
    const shortcuts = [...menu.querySelectorAll(".npe-c-menu__shortcut")].map(
      (node) => node.textContent,
    );
    expect(shortcuts).toContain("Ctrl+Shift+D");
    expect(shortcuts).toContain("Shift+Alt+Z");
    menu.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await flush();
  });

  it("嵌套区块：左边挂父级选择器，点它选中父区块", async () => {
    const { ui, canvas, said } = await setup((c) => {
      // 分组里的段落（group 在最后一块）
      const pos = c.view.state.doc.content.size - 3;
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, pos)));
    });
    expect(ui.querySelector(".npe-wbt__parent")).not.toBeNull();
    click(ui, "选择组");
    await flush();
    expect(said).toContain("已选中组");
    expect(canvas.view.state.selection.from).toBe(
      canvas.view.state.doc.content.size - canvas.view.state.doc.lastChild!.nodeSize,
    );
  });

  it("多选时显示数量、把手、移动、四种分组方式和选项", async () => {
    const { ui, canvas, said } = await setup((c) =>
      c.view.dispatch(
        c.view.state.tr.setSelection(
          TextSelection.create(c.view.state.doc, 1, c.view.state.doc.content.size - 4),
        ),
      ),
    );
    const toolbar = ui.querySelector('[role="toolbar"]')!;
    expect(toolbar.getAttribute("aria-label")).toBe("已选 2 个区块");
    expect(ui.querySelector(".npe-wbt__count")!.textContent).toBe("2 个区块");
    expect(button(ui, __("GroupLayout.Group"))).not.toBeNull();
    expect(ui.querySelector('[aria-label="粗体"]')).toBeNull();
    expect(button(ui, __("GroupLayout.WrapAsRow"))).not.toBeNull();
    expect(button(ui, __("GroupLayout.Stack"))).not.toBeNull();
    expect(button(ui, __("GroupLayout.Grid"))).not.toBeNull();
    const original = canvas.getTree();
    await act(() => click(ui, __("GroupLayout.WrapAsRow")));
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.layout).toEqual({
      type: "flex",
      flexWrap: "nowrap",
    });
    expect(canvas.view.state.doc.firstChild!.childCount).toBe(2);
    expect(button(ui, "更改项目对齐")).not.toBeNull();
    expect(button(ui, "修改垂直对齐")).not.toBeNull();

    const grouped = canvas.getTree();
    const view = canvas.view;
    click(ui, "选项");
    await flush();
    const ungroup = [
      ...document.body.querySelectorAll<HTMLButtonElement>('[role="menuitem"]'),
    ].find((item) => item.textContent === "解除组合")!;
    expect(ungroup).toBeDefined();
    await act(() => ungroup.click());
    await flush();
    expect(canvas.getTree()).toEqual(original);
    expect(view.state.selection).toBeInstanceOf(SiblingSelection);
    expect(said).toContain("已解除组合");
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree()).toEqual(grouped);
    expect(redo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree()).toEqual(original);

    // 模板、子块锁和父容器限制都由同一命令判定，菜单不提供失效入口。
    const group = THREE.blocks[2]!;
    for (const blocks of [
      [{ ...group, attrs: { lock: { remove: true } } }],
      [{ ...group, attrs: { templateLock: "all" } }],
      [
        {
          ...group,
          children: [{ ...group.children![0]!, attrs: { text: "里面", lock: { move: true } } }],
        },
      ],
      [
        {
          ...group,
          children: [{ ...group.children![0]!, attrs: { text: "里面", lock: { remove: true } } }],
        },
      ],
      [
        {
          id: "parent",
          type: "core/quote",
          attrs: { allowedBlocks: ["core/group"] },
          children: [group],
        },
      ],
    ]) {
      canvas.setTree({ v: 1, blocks });
      const pos = findById(view.state.doc, "g")!.pos;
      await act(() =>
        view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos))),
      );
      await flush();
      click(ui, "选项");
      await flush();
      expect(
        [...document.body.querySelectorAll('[role="menuitem"]')].some(
          (item) => item.textContent === "解除组合",
        ),
      ).toBe(false);
      click(ui, "选项");
      await flush();
    }

    canvas.setTree({ v: 1, blocks: [{ ...group, attrs: { templateLock: "contentOnly" } }] });
    await act(() => view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0))));
    await flush();
    const sectionBody = canvas.getTree();
    await act(() => click(ui, __("DesignSection.EditPattern")));
    await flush();
    expect(editedSectionId(view.state)).toBe("g");
    expect(canvas.getTree()).toEqual(sectionBody);
    expect(button(ui, __("DesignSection.ExitPattern"))).toBeDefined();
    // 工具栏 Escape 只处理工具栏导航，退出快捷键仅由画布焦点触发。
    button(ui, __("DesignSection.ExitPattern")).dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    expect(editedSectionId(view.state)).toBe("g");
    await act(() => click(ui, __("DesignSection.ExitPattern")));
    await flush();
    expect(editedSectionId(view.state)).toBeNull();
    await act(() => view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 2))));
    await flush();
    expect(ui.querySelector(".npe-wbt__mover-group")).toBeNull();
    expect(ui.querySelector(".npe-wbt__switcher")).toBeNull();
    expect(button(ui, "粗体")).toBeDefined();
  });
});

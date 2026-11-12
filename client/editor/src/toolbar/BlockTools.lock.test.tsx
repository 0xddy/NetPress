import { __, type BlockTree } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo } from "prosemirror-history";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it, vi } from "vitest";
import { createCanvas, type Canvas } from "../canvas/create";
import { blockTarget, transformOptions } from "../canvas/blocks";
import { setBlockLock } from "../canvas/locks";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { docToTree } from "../serialize/json";
import { createStore } from "../ui/store";
import { BlockTools } from "./BlockTools";
import * as clipboard from "./clipboard";

const TREE: BlockTree = {
  v: 1,
  blocks: [
    { id: "a", type: "core/paragraph", attrs: { text: "一" } },
    { id: "b", type: "core/heading", attrs: { text: "二", level: 2 } },
    { id: "c", type: "core/paragraph", attrs: { text: "三" } },
  ],
};
const cleanups: (() => void)[] = [];

afterEach(() => {
  for (const cleanup of cleanups.splice(0)) cleanup();
  vi.restoreAllMocks();
});

function select(canvas: Canvas, id: string) {
  let position = -1;
  canvas.view.state.doc.descendants((node, pos) => {
    if (node.attrs.id === id) position = pos;
  });
  canvas.view.dispatch(
    canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, position)),
  );
}

async function setup(
  prepare: (canvas: Canvas) => void = (canvas) => select(canvas, "b"),
  options: { tree?: BlockTree; definitions?: readonly BlockDefinition[]; fixed?: boolean } = {},
) {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  const canvas = createCanvas(host, {
    definitions: options.definitions ?? CORE_BLOCKS,
    tree: options.tree ?? TREE,
  });
  const store = createStore(canvas, null);
  const announce = vi.fn();
  const onLockBlock = vi.fn();
  canvas.view.setProps({
    dispatchTransaction(tr) {
      canvas.view.updateState(canvas.view.state.apply(tr));
      store.notify(tr);
    },
  });
  prepare(canvas);
  const renderTools = async (withLock = true) => {
    await act(() =>
      render(
        <BlockTools
          store={store}
          container={host}
          fixed={options.fixed}
          announce={announce}
          onLockBlock={withLock ? onLockBlock : undefined}
        />,
        ui,
      ),
    );
  };
  cleanups.push(() => {
    render(null, ui);
    canvas.destroy();
    host.remove();
    ui.remove();
  });
  await renderTools();
  return { canvas, ui, announce, onLockBlock, renderTools };
}

function button(ui: ParentNode, label: string) {
  return ui.querySelector<HTMLButtonElement>(`button[aria-label="${label}"]`)!;
}

function menuItem(label: string) {
  return [...document.querySelectorAll<HTMLButtonElement>('[role^="menuitem"]')].find(
    (item) => item.querySelector(".npe-c-menu__text")?.textContent === label,
  )!;
}

function menuLabels() {
  return [...document.querySelectorAll('[role^="menuitem"] .npe-c-menu__text')].map(
    (item) => item.textContent,
  );
}

async function click(element: HTMLElement) {
  await act(() => element.click());
}

function drag(element: HTMLElement) {
  const event = new Event("dragstart", { bubbles: true, cancelable: true });
  const dataTransfer = { effectAllowed: "", setData: vi.fn(), setDragImage: vi.fn() };
  Object.defineProperty(event, "dataTransfer", { value: dataTransfer });
  element.dispatchEvent(event);
  return { event, dataTransfer };
}

describe("新外壳区块工具栏的锁定入口", () => {
  it.each([false, true])(
    "浮动/固定模式 %s 下按 ID 交给外壳，双锁用解锁入口替代移动控件",
    async (fixed) => {
      const { canvas, ui, onLockBlock, announce } = await setup(undefined, { fixed });
      const opened = canvas.view.state.doc;
      await click(button(ui, "选项"));
      expect(menuLabels()).toContain("锁定");
      await click(menuItem("锁定"));
      expect(onLockBlock).toHaveBeenCalledWith("b");
      expect(canvas.view.state.doc).toBe(opened);
      expect(announce).not.toHaveBeenCalled();
      await act(() => {
        setBlockLock("b", { move: true, remove: true })(canvas.view.state, canvas.view.dispatch);
      });
      expect(button(ui, "拖动")).toBeNull();
      expect(button(ui, "上移")).toBeNull();
      expect(button(ui, "下移")).toBeNull();
      const unlock = button(ui, "解锁");
      expect(unlock.getAttribute("aria-haspopup")).toBe("dialog");
      expect(unlock.querySelector("svg")!.classList.contains("npe-wp-icon")).toBe(true);
      expect(unlock.querySelector("svg")!.getAttribute("width")).toBe("24");
      await click(unlock);
      expect(onLockBlock).toHaveBeenLastCalledWith("b");
      await click(button(ui, "选项"));
      expect(menuLabels()).toEqual([
        "复制",
        "创建副本",
        "在之前添加",
        "在之后添加",
        "复制样式",
        "粘贴样式",
        "解锁",
      ]);
      expect(menuItem("复制").disabled).toBe(false);
      expect(menuItem("创建副本").disabled).toBe(false);
      expect(menuItem("在之前添加").disabled).toBe(false);
      expect(menuItem("在之后添加").disabled).toBe(false);
      await click(menuItem("解锁"));
      expect(onLockBlock).toHaveBeenCalledTimes(3);
      expect(button(ui, "二级标题").getAttribute("aria-disabled")).toBe("true");
      expect(canvas.view.state.doc.nodeAt(3)!.attrs.lock).toEqual({ move: true, remove: true });
      await click(button(ui, "对齐文本"));
      await click(menuItem("居中文字"));
      expect(canvas.view.state.doc.nodeAt(3)!.attrs.align).toBe("center");
    },
  );

  it("只锁移动仍能剪切、删除、组合与类型变换", async () => {
    const { canvas, ui } = await setup((canvas) => {
      select(canvas, "b");
      setBlockLock("b", { move: true, remove: false })(canvas.view.state, canvas.view.dispatch);
    });
    expect(button(ui, "拖动")).toBeNull();
    await click(button(ui, "选项"));
    expect(menuLabels()).toEqual([
      "复制",
      "剪切",
      "创建副本",
      "在之前添加",
      "在之后添加",
      "复制样式",
      "粘贴样式",
      "组合",
      "解锁",
      "删除",
    ]);
    await click(button(ui, "选项"));
    await click(button(ui, "二级标题：更改区块类型或样式"));
    expect(menuLabels()).toEqual([
      "一级标题", "三级标题", "四级标题", "五级标题", "六级标题",
      "段落", "列表", "引用", "引文", "代码", "栏目", __("Finite.Details"), "组",
    ]);
    const target = blockTarget(canvas.view.state)!;
    expect(transformOptions(canvas.codec, target).map(item => item.name)).toContain("core/pullquote");
    expect(menuItem(CORE_BLOCKS.find(item => item.name === "core/pullquote")!.title).disabled).toBe(false);
    await click(menuItem("段落"));
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[1]!.type).toBe("core/paragraph");
    await click(button(ui, "选项"));
    await click(menuItem("组合"));
    const group = docToTree(canvas.codec, canvas.view.state.doc).blocks[1]!;
    expect(group.type).toBe("core/group");
    expect(group.children![0]!.id).toBe("b");
    await act(() => select(canvas, "b"));
    await click(button(ui, "选项"));
    await click(menuItem("删除"));
    const remaining: string[] = [];
    canvas.view.state.doc.descendants((node) => {
      if (typeof node.attrs.id === "string") remaining.push(node.attrs.id);
    });
    expect(remaining).not.toContain("b");
  });

  it("只锁移除保留同父移动和拖动，切换列表同类型选项仍可用", async () => {
    const { canvas, ui } = await setup((canvas) => {
      select(canvas, "b");
      setBlockLock("b", { move: false, remove: true })(canvas.view.state, canvas.view.dispatch);
    });
    expect(button(ui, "拖动").draggable).toBe(true);
    expect(button(ui, "解锁")).not.toBeNull();
    expect(button(ui, "上移").getAttribute("aria-disabled")).toBeNull();
    await click(button(ui, "下移"));
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((block) => block.id)).toEqual([
      "a",
      "c",
      "b",
    ]);
    await click(button(ui, "选项"));
    for (const label of ["剪切", "删除", "组合"]) expect(menuLabels()).not.toContain(label);
    await click(button(ui, "选项"));
    const started = drag(button(ui, "拖动"));
    expect(started.event.defaultPrevented).toBe(false);
    expect(canvas.view.dragging?.move).toBe(true);
    button(ui, "拖动").dispatchEvent(new Event("dragend", { bubbles: true }));
    expect(canvas.view.dragging).toBeNull();
    expect(document.querySelector(".npe-wbt__chip")).toBeNull();
    await act(() => {
      canvas.setTree({
        v: 1,
        blocks: [
          {
            id: "list",
            type: "core/list",
            attrs: { lock: { move: true, remove: true } },
            children: [{ id: "item", type: "core/list-item", attrs: { text: "项目" } }],
          },
        ],
      });
      select(canvas, "list");
    });
    expect(button(ui, "列表").getAttribute("aria-disabled")).toBe("true");
    await click(button(ui, "顺序"));
    expect(canvas.view.state.doc.firstChild!.attrs.ordered).toBe(true);
  });

  it("继承模板锁控制显隐，复制保留，副本和插入由核心 can 禁用", async () => {
    const copy = vi.spyOn(clipboard, "copyBlocks").mockResolvedValue(true);
    const { canvas, ui, onLockBlock } = await setup((canvas) => select(canvas, "b"), {
      tree: {
        v: 1,
        blocks: [
          { id: "g", type: "core/group", attrs: { templateLock: "all" }, children: TREE.blocks },
        ],
      },
    });
    expect(button(ui, "拖动")).toBeNull();
    await click(button(ui, "解锁"));
    expect(onLockBlock).toHaveBeenCalledWith("b");
    await click(button(ui, "选项"));
    expect(menuLabels()).toEqual([
      "复制",
      "创建副本",
      "在之前添加",
      "在之后添加",
      "复制样式",
      "粘贴样式",
      "解锁",
    ]);
    for (const label of ["创建副本", "在之前添加", "在之后添加"])
      expect(menuItem(label).disabled).toBe(true);
    await click(menuItem("复制"));
    expect(copy).toHaveBeenCalledOnce();
    await act(() => {
      setBlockLock("b", { move: false, remove: false })(canvas.view.state, canvas.view.dispatch);
    });
    expect(button(ui, "拖动")).not.toBeNull();
    await click(button(ui, "下移"));
    expect(
      docToTree(canvas.codec, canvas.view.state.doc).blocks[0]!.children!.map((block) => block.id),
    ).toEqual(["a", "c", "b"]);
    await click(button(ui, "选项"));
    expect(menuLabels()).toContain("锁定");
    expect(menuLabels()).toContain("删除");
    expect(menuLabels()).toContain("剪切");
    expect(menuLabels()).not.toContain("组合");
    expect(menuItem("创建副本").disabled).toBe(true);
  });

  it("多选按每个区块的有效锁隐藏操作，锁定子块不反向限制整个父容器", async () => {
    const { canvas, ui } = await setup((canvas) => {
      setBlockLock("b", { move: false, remove: true })(canvas.view.state, canvas.view.dispatch);
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, 1, 5)),
      );
    });
    expect(button(ui, "拖动")).not.toBeNull();
    expect(button(ui, __("GroupLayout.Group"))).toBeNull();
    expect(button(ui, __("BlockToolbar.TransformTo"))).toBeNull();
    await click(button(ui, "选项"));
    expect(menuLabels()).toEqual([
      "复制",
      "创建副本",
      "在之前添加",
      "在之后添加",
      "复制样式",
      "粘贴样式",
    ]);
    await click(button(ui, "选项"));
    await act(() => {
      setBlockLock("b", { move: true, remove: false })(canvas.view.state, canvas.view.dispatch);
    });
    expect(button(ui, "拖动")).toBeNull();
    expect(button(ui, "上移")).toBeNull();
    expect(button(ui, "下移")).toBeNull();
    expect(button(ui, __("GroupLayout.Group"))).not.toBeNull();
    const before = canvas.getTree();
    await click(button(ui, __("BlockToolbar.TransformTo")));
    expect(menuLabels()).toEqual(["栏目", __("Finite.Details"), __("Common.Quote")]);
    await click(menuItem(__("Finite.Details")));
    const details = canvas.getTree().blocks[0]!;
    expect(details.type).toBe("core/details");
    expect(details.children).toEqual(before.blocks.slice(0, 2));
    await act(() => {
      expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    });
    await click(button(ui, __("GroupLayout.Group")));
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[0]!.type).toBe("core/group");
    expect(button(ui, "拖动")).not.toBeNull();
    await click(button(ui, "选项"));
    expect(menuLabels()).toContain("锁定");
    expect(menuLabels()).toContain("删除");
  });

  it("未知块、不支持锁的定义与缺少外壳回调时不提供编辑锁入口", async () => {
    const { canvas, ui, renderTools } = await setup((canvas) => select(canvas, "b"), {
      tree: {
        v: 1,
        blocks: [
          ...TREE.blocks,
          { id: "u", type: "plugin/unknown", attrs: { lock: { move: true, remove: true } } },
        ],
      },
      definitions: CORE_BLOCKS.map((definition) =>
        definition.name === "core/heading"
          ? { ...definition, supports: { ...definition.supports, lock: false } }
          : definition,
      ),
    });
    await click(button(ui, "选项"));
    expect(menuLabels()).not.toContain("锁定");
    await click(button(ui, "选项"));
    await act(() => select(canvas, "u"));
    expect(button(ui, "解锁")).toBeNull();
    expect(button(ui, "拖动")).toBeNull();
    await click(button(ui, "选项"));
    expect(menuLabels()).not.toContain("解锁");
    expect(menuLabels()).not.toContain("剪切");
    await click(button(ui, "选项"));
    await act(() => select(canvas, "a"));
    await renderTools(false);
    await click(button(ui, "选项"));
    expect(menuLabels()).not.toContain("锁定");
  });

  it("拖动开始时重读有效锁，即使把手还未重画也阻止拖动", async () => {
    const { canvas, ui, announce } = await setup();
    const handle = button(ui, "拖动");
    setBlockLock("b", { move: true, remove: false })(canvas.view.state, canvas.view.dispatch);
    const { event, dataTransfer } = drag(handle);
    expect(event.defaultPrevented).toBe(true);
    expect(dataTransfer.setData).not.toHaveBeenCalled();
    expect(dataTransfer.setDragImage).not.toHaveBeenCalled();
    expect(canvas.view.dragging).toBeNull();
    expect(document.querySelector(".npe-wbt__chip")).toBeNull();
    expect(announce).not.toHaveBeenCalled();
    await act(() => {});
    expect(button(ui, "拖动")).toBeNull();
    await act(() => {
      setBlockLock("b", { move: false, remove: false })(canvas.view.state, canvas.view.dispatch);
    });
    await act(() => {
      drag(button(ui, "拖动"));
    });
    expect(canvas.view.dragging).not.toBeNull();
    expect(document.querySelector(".npe-wbt__chip")).not.toBeNull();
    await act(() => {
      setBlockLock("b", { move: true, remove: false })(canvas.view.state, canvas.view.dispatch);
    });
    expect(canvas.view.dragging).toBeNull();
    expect(document.querySelector(".npe-wbt__chip")).toBeNull();
  });

  it("剪切入口重验当前锁，剪贴板等待期间新增移除锁后保留文档", async () => {
    const copy = vi.spyOn(clipboard, "copyBlocks").mockResolvedValue(true);
    const { canvas, ui, announce } = await setup();
    await click(button(ui, "选项"));
    const staleCut = menuItem("剪切");
    setBlockLock("b", { move: false, remove: true })(canvas.view.state, canvas.view.dispatch);
    await click(staleCut);
    expect(copy).not.toHaveBeenCalled();
    expect(announce).not.toHaveBeenCalled();
    await act(() => {
      setBlockLock("b", { move: true, remove: false })(canvas.view.state, canvas.view.dispatch);
    });
    let complete!: (value: boolean) => void;
    copy.mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          complete = resolve;
        }),
    );
    await click(button(ui, "选项"));
    await click(menuItem("剪切"));
    expect(copy).toHaveBeenCalledOnce();
    await act(() => {
      setBlockLock("b", { move: true, remove: true })(canvas.view.state, canvas.view.dispatch);
    });
    const locked = canvas.view.state.doc;
    await act(() => complete(true));
    expect(canvas.view.state.doc).toBe(locked);
    expect(announce).not.toHaveBeenCalled();
    await act(() => {
      setBlockLock("b", { move: true, remove: false })(canvas.view.state, canvas.view.dispatch);
    });
    await click(button(ui, "选项"));
    await click(menuItem("剪切"));
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks.map((block) => block.id)).toEqual([
      "a",
      "c",
    ]);
    expect(announce).toHaveBeenCalledWith("已剪切");
  });
});

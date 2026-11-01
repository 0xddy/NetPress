import { render } from "preact";
import { act } from "preact/test-utils";
import { undo } from "prosemirror-history";
import { TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it, vi } from "vitest";
import { createCanvas } from "../canvas/create";
import { lockAt, setBlockLock } from "../canvas/locks";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import type { BlockTree } from "@netpress/editor-sdk";
import { createStore } from "../ui/store";
import { BlockLockDialog } from "./BlockLockDialog";

const TREE: BlockTree = {
  v: 1,
  blocks: [
    { id: "a", type: "core/paragraph", attrs: { text: "一" } },
    { id: "b", type: "core/paragraph", attrs: { text: "二" } },
  ],
};
const cleanups: (() => void)[] = [];

afterEach(() => {
  for (const cleanup of cleanups.splice(0)) cleanup();
  vi.restoreAllMocks();
});

async function setup(
  tree = TREE,
  blockId = "a",
  definitions: readonly BlockDefinition[] = CORE_BLOCKS,
) {
  const host = document.createElement("div");
  const root = document.createElement("div");
  document.body.append(host, root);
  const canvas = createCanvas(host, { definitions, tree });
  const store = createStore(canvas, null);
  canvas.view.setProps({
    dispatchTransaction(tr) {
      canvas.view.updateState(canvas.view.state.apply(tr));
      store.notify(tr);
    },
  });
  const onClose = vi.fn(() => render(null, root));
  const open = async (id = blockId) => {
    await act(() => render(<BlockLockDialog store={store} blockId={id} onClose={onClose} />, root));
  };
  await open();
  cleanups.push(() => {
    render(null, root);
    canvas.view.destroy();
    host.remove();
    root.remove();
  });
  return { canvas, onClose, open };
}

function dialog() {
  return document.querySelector<HTMLElement>('.npe-block-lock[role="dialog"]')!;
}

function input(label: string) {
  return [...dialog().querySelectorAll<HTMLInputElement>("input")].find(
    (element) => element.labels?.[0]?.textContent === label,
  )!;
}

function button(label: string) {
  return [...dialog().querySelectorAll<HTMLButtonElement>("button")].find(
    (element) => element.textContent === label,
  )!;
}

async function click(element: HTMLElement) {
  await act(() => element.click());
}

describe("区块锁定弹窗", () => {
  it("默认文案、半选态与原始图标，恢复原选项禁用应用，取消不写文档", async () => {
    const { canvas, onClose } = await setup();
    const opened = canvas.view.state.doc;
    expect(dialog().getAttribute("aria-label")).toBe("锁定 段落");
    expect(dialog().textContent).toBe(
      "锁定 段落选择您想要锁定的功能全部锁定锁定移动锁定移除取消应用",
    );
    expect(button("应用").disabled).toBe(true);
    expect(dialog().querySelector('[role="switch"]')).toBeNull();
    const unlockedPath = dialog()
      .querySelector(".npe-block-lock__option > svg path")!
      .getAttribute("d");
    await click(input("锁定移动"));
    expect(input("全部锁定").indeterminate).toBe(true);
    expect(input("全部锁定").getAttribute("aria-checked")).toBe("mixed");
    expect(dialog().querySelector(".npe-block-lock__option > svg")!.getAttribute("width")).toBe(
      "24",
    );
    expect(
      dialog().querySelector(".npe-block-lock__option > svg path")!.getAttribute("d"),
    ).not.toBe(unlockedPath);
    expect(button("应用").disabled).toBe(false);
    await click(input("全部锁定"));
    expect(input("锁定移动").checked).toBe(true);
    expect(input("锁定移除").checked).toBe(true);
    expect(input("全部锁定").indeterminate).toBe(false);
    await click(input("全部锁定"));
    expect(button("应用").disabled).toBe(true);
    await click(input("锁定移除"));
    await click(button("取消"));
    expect(canvas.view.state.doc).toBe(opened);
    expect(onClose).toHaveBeenCalledOnce();
    expect(canvas.view.hasFocus()).toBe(true);
  });

  it("读取继承锁，以 ID 跟随位置和选区变化，保留不支持的内部锁，并隔开后续编辑历史", async () => {
    const { canvas } = await setup({
      v: 1,
      blocks: [
        {
          id: "g",
          type: "core/group",
          attrs: { templateLock: "all" },
          children: [
            { id: "a", type: "core/paragraph", attrs: { text: "一", templateLock: "insert" } },
          ],
        },
        TREE.blocks[1]!,
      ],
    });
    const { view } = canvas;
    expect(input("全部锁定").checked).toBe(true);
    await click(input("全部锁定"));
    await act(() => {
      view.dispatch(
        view.state.tr.insert(0, canvas.schema.nodes.core_paragraph!.create({ id: "new" })),
      );
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 8)));
    });
    await click(button("应用"));
    expect(lockAt(view.state.doc, 3)).toEqual({ move: false, remove: false });
    expect(view.state.doc.nodeAt(3)!.attrs.templateLock).toBe("insert");
    expect(view.state.doc.lastChild!.attrs.lock).toBeNull();
    view.dispatch(view.state.tr.insertText("新", 4));
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.nodeAt(3)!.textContent).toBe("一");
    expect(lockAt(view.state.doc, 3)).toEqual({ move: false, remove: false });
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(lockAt(view.state.doc, 3)).toEqual({ move: true, remove: true });
  });

  it.each([
    [true, true, "all"],
    [false, true, "insert"],
    [true, false, false],
    [false, false, false],
  ] as const)(
    "容器内部开关映射移动 %s、移除 %s 为 %s，再关闭清除本节点设置",
    async (move, remove, expected) => {
      const { canvas, open } = await setup(
        {
          v: 1,
          blocks: [{ id: "g", type: "core/group", children: [TREE.blocks[0]!] }],
        },
        "g",
      );
      expect(input("应用于所有内部区块").checked).toBe(false);
      if (move) await click(input("锁定移动"));
      if (remove) await click(input("锁定移除"));
      await click(input("应用于所有内部区块"));
      await click(button("应用"));
      expect(canvas.view.state.doc.firstChild!.attrs.templateLock).toBe(expected);
      expect(canvas.view.state.doc.firstChild!.attrs.lock).toEqual({ move, remove });
      await open();
      expect(input("应用于所有内部区块").checked).toBe(true);
      expect(button("应用").disabled).toBe(true);
      await click(input("应用于所有内部区块"));
      await click(button("应用"));
      expect(canvas.view.state.doc.firstChild!.attrs.templateLock).toBeNull();
    },
  );

  it("切换目标重读当前有效锁，节点删除后关闭可编辑界面", async () => {
    const { canvas, open, onClose } = await setup();
    await click(input("锁定移动"));
    await open("b");
    expect(input("锁定移动").checked).toBe(false);
    await act(() => {
      setBlockLock("b", { move: false, remove: true })(canvas.view.state, canvas.view.dispatch);
    });
    expect(input("锁定移除").checked).toBe(true);
    await open("a");
    await act(() => canvas.view.dispatch(canvas.view.state.tr.delete(0, 3)));
    expect(dialog()).toBeNull();
    expect(onClose).not.toHaveBeenCalled();
  });

  it("未知块、缺失 ID 和显式关闭锁定能力的区块不显示编辑锁", async () => {
    const { open } = await setup(
      {
        v: 1,
        blocks: [{ id: "u", type: "plugin/unknown" }, ...TREE.blocks],
      },
      "u",
      CORE_BLOCKS.map((definition) =>
        definition.name === "core/paragraph"
          ? { ...definition, supports: { ...definition.supports, lock: false } }
          : definition,
      ),
    );
    expect(dialog()).toBeNull();
    await open("missing");
    expect(dialog()).toBeNull();
    await open("a");
    expect(dialog()).toBeNull();
  });
});

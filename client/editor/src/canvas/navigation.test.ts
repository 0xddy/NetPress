import { NodeSelection, TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { createCanvas, type Canvas } from "./create";
import { isNavigationMode } from "./navigation";

const TREE = {
  v: 1 as const,
  blocks: [
    { id: "a", type: "core/paragraph", attrs: { text: "一" } },
    { id: "b", type: "core/paragraph", attrs: { text: "二" } },
    {
      id: "g",
      type: "core/group",
      children: [{ id: "p", type: "core/paragraph", attrs: { text: "里面" } }],
    },
  ],
};

let hosts: HTMLElement[] = [];

function setup(): Canvas {
  const host = document.createElement("div");
  document.body.appendChild(host);
  hosts.push(host);
  return createCanvas(host, { definitions: CORE_BLOCKS, tree: TREE });
}

afterEach(() => {
  for (const host of hosts) host.remove();
  hosts = [];
});

/** 往画布上按一个键。 */
function key(canvas: Canvas, init: KeyboardEventInit): void {
  canvas.view.dom.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, ...init }));
}

describe("导航模式", () => {
  it("Esc 整块选中并进导航模式，回车回到编辑", () => {
    const canvas = setup();
    const { view } = canvas;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    key(canvas, { key: "Escape" });
    expect(isNavigationMode(view.state)).toBe(true);
    expect(view.state.selection instanceof NodeSelection).toBe(true);
    expect(view.state.selection.from).toBe(0);
    key(canvas, { key: "Enter" });
    expect(isNavigationMode(view.state)).toBe(false);
    expect(view.state.selection instanceof TextSelection).toBe(true);
  });

  it("↓ ↑ 在同级区块之间走，→ 进第一个子区块，← 回父级", () => {
    const canvas = setup();
    const { view } = canvas;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    key(canvas, { key: "Escape" });
    key(canvas, { key: "ArrowDown" });
    expect(view.state.selection.from).toBe(view.state.doc.child(0).nodeSize);
    key(canvas, { key: "ArrowDown" });
    const groupPos = view.state.doc.content.size - view.state.doc.lastChild!.nodeSize;
    expect(view.state.selection.from).toBe(groupPos);
    key(canvas, { key: "ArrowRight" });
    expect(view.state.selection.from).toBe(groupPos + 1);
    key(canvas, { key: "ArrowLeft" });
    expect(view.state.selection.from).toBe(groupPos);
    key(canvas, { key: "ArrowUp" });
    expect(view.state.selection.from).toBe(view.state.doc.child(0).nodeSize);

    canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "outer",
          type: "core/list",
          children: [
            {
              id: "parent",
              type: "core/list-item",
              attrs: { text: "父项" },
              children: [
                {
                  id: "inner",
                  type: "core/list",
                  children: [{ id: "child", type: "core/list-item", attrs: { text: "子项" } }],
                },
              ],
            },
          ],
        },
      ],
    });
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3)));
    // 左右键按实际列表层级导航，不选中列表项内部用来保存文字的首段。
    for (const [pressed, id] of [
      ["Escape", "parent"],
      ["ArrowRight", "inner"],
      ["ArrowRight", "child"],
      ["ArrowLeft", "inner"],
      ["ArrowLeft", "parent"],
      ["ArrowLeft", "outer"],
    ] as const) {
      key(canvas, { key: pressed });
      expect((view.state.selection as NodeSelection).node.attrs.id).toBe(id);
    }
  });

  it("导航模式里打字不会把整块替换掉", () => {
    const canvas = setup();
    const { view } = canvas;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    key(canvas, { key: "Escape" });
    const before = view.state.doc.toString();
    const event = new KeyboardEvent("keydown", { key: "x", bubbles: true, cancelable: true });
    view.dom.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    expect(view.state.doc.toString()).toBe(before);
  });

  it("Backspace 删掉整块，还留在导航模式", () => {
    const canvas = setup();
    const { view } = canvas;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    key(canvas, { key: "Escape" });
    key(canvas, { key: "Backspace" });
    expect(view.state.doc.childCount).toBe(2);
  });

  it("多选时 Esc 先清掉多选（同 WP 的「清除所选内容」）", () => {
    const canvas = setup();
    const { view } = canvas;
    view.dispatch(
      view.state.tr.setSelection(
        TextSelection.create(view.state.doc, 1, view.state.doc.child(0).nodeSize + 2),
      ),
    );
    key(canvas, { key: "Escape" });
    expect(isNavigationMode(view.state)).toBe(false);
    expect(view.state.selection.empty).toBe(true);
  });
});

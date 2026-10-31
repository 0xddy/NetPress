/**
 * 画布层的读屏播报（第 10 周的无障碍收尾）：键盘走的撤销 / 重做 / 移动 / 重复 / 前后插入、
 * 顶层多选的块数、往画布里拖放落位。工具栏上那几条在各自的组件测试里。
 */
import { Slice } from "prosemirror-model";
import { TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { createCanvas, type Canvas } from "./create";

const TREE = {
  v: 1 as const,
  blocks: [
    { id: "a", type: "core/paragraph", attrs: { text: "一" } },
    { id: "b", type: "core/paragraph", attrs: { text: "二" } },
    { id: "c", type: "core/paragraph", attrs: { text: "三" } },
  ],
};

let hosts: HTMLElement[] = [];

function setup() {
  const host = document.createElement("div");
  document.body.appendChild(host);
  hosts.push(host);
  const said: string[] = [];
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: TREE,
    announce: (text) => said.push(text),
  });
  return { canvas, said };
}

afterEach(() => {
  for (const host of hosts) host.remove();
  hosts = [];
  document.body.innerHTML = "";
});

/** 往画布上敲一个键（走 ProseMirror 的键位表）。 */
function key(canvas: Canvas, init: KeyboardEventInit): void {
  canvas.view.dom.dispatchEvent(
    new KeyboardEvent("keydown", { bubbles: true, cancelable: true, ...init }),
  );
}

/** 第 n 块里的一个文字位置（每块都是「一个字」的段落）。 */
const inside = (n: number) => n * 3 + 1;

describe("画布的播报", () => {
  it("撤销与重做", () => {
    const { canvas, said } = setup();
    const { view } = canvas;
    view.dispatch(view.state.tr.insertText("改", inside(0)));
    key(canvas, { key: "z", ctrlKey: true });
    expect(said).toContain("已撤销");
    key(canvas, { key: "y", ctrlKey: true });
    expect(said).toContain("已重做");
  });

  it("键盘的上移 / 下移 / 创建副本 / 前后插入", () => {
    const { canvas, said } = setup();
    const { view } = canvas;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, inside(1))));
    key(canvas, { key: "ArrowUp", ctrlKey: true, altKey: true });
    key(canvas, { key: "ArrowDown", ctrlKey: true, altKey: true });
    key(canvas, { key: "d", ctrlKey: true, shiftKey: true });
    key(canvas, { key: "t", ctrlKey: true, altKey: true });
    expect(said).toEqual(["已上移", "已下移", "已创建副本", "已插入段落"]);
  });

  it("顶层多选报块数；回到光标与打字都不报", () => {
    const { canvas, said } = setup();
    const { view } = canvas;
    const two = TextSelection.between(
      view.state.doc.resolve(inside(0)),
      view.state.doc.resolve(inside(1) + 1),
    );
    view.dispatch(view.state.tr.setSelection(two));
    expect(said).toEqual(["已选 2 个区块"]);

    view.dispatch(
      view.state.tr.setSelection(TextSelection.create(view.state.doc, inside(0))).insertText("字"),
    );
    expect(said).toEqual(["已选 2 个区块"]);
  });

  it("拖放落位", () => {
    const { canvas, said } = setup();
    const event = new Event("drop") as unknown as DragEvent;
    canvas.view.someProp("handleDrop", (handler) => handler(canvas.view, event, Slice.empty, true));
    canvas.view.someProp("handleDrop", (handler) =>
      handler(canvas.view, event, Slice.empty, false),
    );
    expect(said).toEqual(["已移动", "已放下"]);
  });
});

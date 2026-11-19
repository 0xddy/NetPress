import { NodeSelection, TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { createCanvas } from "./create";

let hosts: HTMLElement[] = [];

function setup(blocks: object[]) {
  const host = document.createElement("div");
  document.body.appendChild(host);
  hosts.push(host);
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: blocks as never },
  });
  return canvas.view;
}

afterEach(() => {
  for (const host of hosts) host.remove();
  hosts = [];
});

describe("占位提示", () => {
  it("空标题 / 空代码 / 空按钮：光标在里面时按类型提示", () => {
    const view = setup([
      { id: "h", type: "core/heading", attrs: { level: 2 } },
      { id: "c", type: "core/code" },
      { id: "bs", type: "core/buttons", children: [{ id: "b", type: "core/button" }] },
    ]);
    // heading(0) 内 1；code 在 2，内 3；buttons 在 4 > button 5，内 6
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    expect(view.dom.querySelector("h2")!.getAttribute("data-placeholder")).toBe("标题");
    expect(view.dom.querySelector("pre")!.hasAttribute("data-placeholder")).toBe(false);

    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3)));
    expect(view.dom.querySelector("pre")!.getAttribute("data-placeholder")).toBe("代码");
    expect(view.dom.querySelector("h2")!.hasAttribute("data-placeholder")).toBe(false);

    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 6)));
    const button = view.dom.querySelector(".npe-button")!;
    expect(button.getAttribute("data-placeholder")).toBe("按钮文字");
    expect(button.parentElement!.classList.contains("npe-empty")).toBe(true);
    expect(view.domAtPos(6).node).toBe(button);
  });

  it("有字的块不提示；空段落不管光标在不在都提示（同 WordPress）", () => {
    const view = setup([
      { id: "h", type: "core/heading", attrs: { text: "有字", level: 2 } },
      { id: "p", type: "core/paragraph" },
      {
        id: "empty",
        type: "core/paragraph",
        attrs: { placeholder: "添加当查询返回无结果时所要显示的文本或区块。" },
      },
    ]);
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    expect(view.dom.querySelector("h2")!.hasAttribute("data-placeholder")).toBe(false);
    expect(view.dom.querySelector("p")!.getAttribute("data-placeholder")).toBe(
      "输入 / 来选择一个区块",
    );
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 5)));
    expect(view.dom.querySelector("p")!.getAttribute("data-placeholder")).toBe(
      "输入 / 来选择一个区块",
    );
    expect(view.dom.querySelectorAll("p")[1]!.getAttribute("data-placeholder")).toBe(
      "添加当查询返回无结果时所要显示的文本或区块。",
    );
  });

  it("表格的格不提示（空格子太多，提示会糊成一片）", () => {
    const view = setup([{ id: "t", type: "core/table", attrs: { rows: [{ cells: ["", ""] }] } }]);
    // table(0) > row(1) > cell(2) 内 3
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3)));
    expect(view.dom.querySelector("td")!.hasAttribute("data-placeholder")).toBe(false);
  });

  it("选中的图片说明为空：外层带占位；选中别的块就没有", () => {
    const view = setup([
      { id: "i", type: "core/image", attrs: { src: "/a.png" } },
      { id: "p", type: "core/paragraph", attrs: { text: "x" } },
    ]);
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    const figure = view.dom.querySelector("figure")!;
    expect(figure.getAttribute("data-placeholder")).toBe("添加说明文字");
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 3)));
    expect(view.dom.querySelector("figure")!.hasAttribute("data-placeholder")).toBe(false);
  });
});

import { render } from "preact";
import { __ } from "@netpress/editor-sdk";
import { act } from "preact/test-utils";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { closeHistory, undo } from "prosemirror-history";
import { afterEach, expect, it, vi } from "vitest";
import { createCanvas, type Canvas } from "../canvas/create";
import { CORE_BLOCKS } from "../schema/definitions";
import { createStore, useEditorState, type EditorStore } from "../ui/store";
import { renderInlineMath, useInlineMath } from "./InlineMath";
import type { EditorView } from "prosemirror-view";
import { QUOTE_FORMAT_EVENT, type QuoteFormatDetail } from "../canvas/quote-format";
import { BlockFormats } from "./BlockFormats";
import { InlineToolbar } from "./InlineToolbar";

let canvas: Canvas, store: EditorStore, ui: HTMLElement;
function Controls({ view = canvas.view }: { view?: EditorView }) {
  useEditorState(store);
  const math = useInlineMath(store, view, view.state, null, "npe-quote-format-toolbar");
  return (
    <>
      <button
        disabled={!math.editable}
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => void math.toggle()}
      >
        math
      </button>
      {math.popover}
    </>
  );
}
function ActualMenu({ block }: { block: boolean }) {
  const state = useEditorState(store);
  return block ? (
    <BlockFormats store={store} state={state} announce={() => {}} />
  ) : (
    <InlineToolbar store={store} container={canvas.view.dom.parentElement} linkRequest={0} />
  );
}
function open(type = "core/paragraph") {
  const host = document.createElement("div");
  ui = document.createElement("div");
  document.body.append(host, ui);
  canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [{ id: "a", type, attrs: { text: "x^2" } }] },
    onTransaction: (tr) => store?.notify(tr),
  });
  store = createStore(canvas, null);
  canvas.view.dispatch(
    canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, 1, 4)),
  );
  act(() => render(<Controls />, ui));
}
async function click() {
  act(() => ui.querySelector("button")!.click());
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 15));
  });
}
async function input(value: string) {
  await act(async () => {
    const field = document.querySelector<HTMLInputElement>(".npe-inline-math input")!;
    field.value = value;
    field.dispatchEvent(new Event("input", { bubbles: true }));
    await new Promise((resolve) => setTimeout(resolve, 5));
  });
}
afterEach(() => {
  if (ui) render(null, ui);
  canvas?.destroy();
  document.body.replaceChildren();
});

it("正文的两个实际格式菜单都按数学条目转换和还原选区", async () => {
  for (const block of [true, false]) {
    open();
    act(() => render(<ActualMenu block={block} />, ui));
    const choose = async () => {
      const expected =
        canvas.view.state.doc.firstChild!.firstChild!.type.name === "inlineMath"
          ? "text"
          : "inlineMath";
      act(() =>
        ui
          .querySelector<HTMLElement>(
            `[aria-label="${block ? __("Common.More") : __("InlineToolbar.MoreFormatting")}"]`,
          )!
          .click(),
      );
      const item = [
        ...document.querySelectorAll<HTMLButtonElement>(
          '[role="menu"] button,[role="menuitemcheckbox"]',
        ),
      ].find((button) => button.textContent === __("InlineMath.Title"))!;
      expect(item).toBeDefined();
      act(() => item.click());
      await act(async () => {
        await vi.waitFor(() =>
          expect(canvas.view.state.doc.firstChild!.firstChild!.type.name).toBe(expected),
        );
      });
    };
    await choose();
    expect(canvas.view.state.doc.firstChild!.firstChild!.type.name).toBe("inlineMath");
    expect(document.querySelector(".npe-inline-math input")).not.toBeNull();
    await choose();
    expect(canvas.view.state.doc.firstChild!.textContent).toBe("x^2");
    expect(canvas.view.state.selection).toBeInstanceOf(TextSelection);
    act(() => render(null, ui));
    canvas.destroy();
  }
});

it("真实Temml转换文字并实时编辑对象，无效源码保持最近公式，清空/Enter/移除与撤销正确", async () => {
  open();
  await click();
  const node = () => canvas.view.state.doc.firstChild!.firstChild!;
  expect(node().type.name).toBe("inlineMath");
  expect(node().attrs.latex).toBe("x^2");
  expect(node().attrs.mathML).toContain("<msup>");
  expect(node().attrs.mathML).toContain('encoding="application/x-tex"');
  expect(document.querySelector<HTMLElement>("[role=dialog] > div")!.style.width).toBe("300px");
  canvas.view.dispatch(closeHistory(canvas.view.state.tr));
  await input("\\frac{a}{b}");
  const valid = canvas.getTree();
  expect(node().attrs.mathML).toContain("<mfrac>");
  await input("\\frac{");
  expect(canvas.getTree()).toEqual(valid);
  expect(document.querySelector("[role=alert]")!.textContent).toContain("expected '}'");
  await input("");
  expect(node().attrs).toMatchObject({ latex: "", mathML: "" });
  expect(document.querySelector("[role=alert]")).toBeNull();
  act(() => {
    undo(canvas.view.state, canvas.view.dispatch);
  });
  expect(node().attrs.latex).toBe("x^2");
  await input("a+b");
  await act(async () => {
    document
      .querySelector(".npe-inline-math input")!
      .dispatchEvent(
        new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true }),
      );
    await Promise.resolve();
  });
  expect(document.querySelector(".npe-inline-math")).toBeNull();
  expect(canvas.view.state.selection).toBeInstanceOf(NodeSelection);
  await click();
  expect(canvas.view.state.doc.firstChild!.textContent).toBe("a+b");
  expect(canvas.view.state.selection.from).toBe(1);
  expect(canvas.view.state.selection.to).toBe(4);
  act(() => {
    undo(canvas.view.state, canvas.view.dispatch);
  });
  expect(node().type.name).toBe("inlineMath");
});

it("代码可插入数学，异步选择往返或只读会作废请求，输出拒绝不可信资源", async () => {
  open("core/code");
  act(() => {
    ui.querySelector("button")!.click();
    const view = canvas.view;
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 2)));
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1, 4)));
  });
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 15));
  });
  expect(canvas.view.state.doc.firstChild!.firstChild!.isText).toBe(true);
  await click();
  expect(canvas.view.state.doc.firstChild!.firstChild!.type.name).toBe("inlineMath");
  act(() => {
    canvas.view.setProps({ editable: () => false });
    store.notify();
  });
  expect(ui.querySelector("button")!.disabled).toBe(true);
  const before = canvas.getTree();
  await click();
  expect(canvas.getTree()).toEqual(before);
  await expect(renderInlineMath("\\frac{")).rejects.toThrow();
  await expect(renderInlineMath("\\href{javascript:alert(1)}{x}")).rejects.toThrow("not trusted");
});

it("引用独立视图使用相同数学对象和父撤销，工作区只读不允许嵌套视图写入", async () => {
  open();
  canvas.setTree({
    v: 1,
    blocks: [
      {
        id: "quote",
        type: "core/quote",
        attrs: { text: "正文", citation: "x^2", citationFormat: "html" },
      },
    ],
  });
  let inner: EditorView | undefined;
  canvas.view.dom.addEventListener(QUOTE_FORMAT_EVENT, (event) => {
    inner = (event as CustomEvent<QuoteFormatDetail>).detail.view;
  });
  document.querySelector<HTMLElement>("cite")!.focus();
  expect(inner).toBeDefined();
  act(() => {
    inner!.dispatch(inner!.state.tr.setSelection(TextSelection.create(inner!.state.doc, 0, 3)));
    render(<Controls view={inner!} />, ui);
  });
  await click();
  expect(inner!.state.doc.firstChild!.type.name).toBe("inlineMath");
  expect(canvas.getTree().blocks[0]!.attrs!.citation).toContain('data-latex="x^2"');
  await input("a+b");
  expect(canvas.getTree().blocks[0]!.attrs!.citation).toContain('data-latex="a+b"');
  act(() => {
    canvas.view.setProps({ editable: () => false });
    store.notify();
  });
  expect(ui.querySelector("button")!.disabled).toBe(true);
  const before = canvas.getTree();
  await click();
  expect(canvas.getTree()).toEqual(before);
  act(() => {
    canvas.view.setProps({ editable: () => true });
    undo(canvas.view.state, canvas.view.dispatch);
  });
  expect(canvas.getTree().blocks[0]!.attrs!.citation).toBe("x^2");
});

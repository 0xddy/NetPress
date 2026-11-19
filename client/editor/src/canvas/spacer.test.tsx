import { __, sprintf, type BlockTree } from "@netpress/editor-sdk";
import { render } from "preact";
import { closeHistory, undo, redo, undoDepth } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { afterEach, expect, it } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { buttonGapValue, flexItemStyle } from "../schema/layout";
import { createCanvas, type Canvas } from "./create";
import { setBlockAttrs } from "./blocks";
import { findById } from "../serialize/ids";
import { treeToDoc, docToTree } from "../serialize/json";
import { createStore } from "../ui/store";
import { BlockPanel } from "../inspector/BlockPanel";

let canvas: Canvas;
let ui: HTMLElement;
const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
afterEach(() => {
  if (ui) render(null, ui);
  canvas?.destroy();
  document.body.replaceChildren();
});
const found = (id: string) => findById(canvas.view.state.doc, id)!;
const select = (id: string) =>
  canvas.view.dispatch(
    canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, found(id).pos)),
  );
const attrs = (id: string) => found(id).node.attrs;
function setup(tree: BlockTree) {
  const host = document.createElement("div");
  ui = document.createElement("div");
  document.body.append(host, ui);
  canvas = createCanvas(host, { definitions: CORE_BLOCKS, tree });
  return canvas;
}
function pointer(element: HTMLElement, type: string, x: number, y: number) {
  const event = new Event(type, { bubbles: true, cancelable: true });
  Object.assign(event, { pointerId: 1, button: 0, isPrimary: true, clientX: x, clientY: y });
  element.dispatchEvent(event);
}
function drag(id: string, horizontal: boolean, size = 100) {
  select(id);
  const dom = canvas.view.nodeDOM(found(id).pos) as HTMLElement;
  dom.getBoundingClientRect = () => ({ width: size, height: size }) as DOMRect;
  const handle = dom.querySelector<HTMLElement>(".npe-spacer__handle")!;
  Object.assign(handle, {
    setPointerCapture() {},
    hasPointerCapture() {
      return false;
    },
  });
  const depth = undoDepth(canvas.view.state);
  pointer(handle, "pointerdown", 0, 0);
  pointer(handle, "pointermove", horizontal ? 21 : 0, horizontal ? 0 : 21);
  pointer(handle, "pointermove", horizontal ? 42 : 0, horizontal ? 0 : 42);
  expect(undoDepth(canvas.view.state)).toBe(depth);
  pointer(handle, "pointerup", horizontal ? 42 : 0, horizontal ? 0 : 42);
  expect(undoDepth(canvas.view.state)).toBe(depth + 1);
}

it("一个站点的间隔在流、行、堆叠间同步尺寸，拖动单步撤销并往返保存，普通组子项共享flex尺寸", () => {
  setup({
    v: 1,
    blocks: [
      { id: "flow", type: "core/spacer" },
      {
        id: "row",
        type: "core/group",
        attrs: { layout: { type: "flex" } },
        children: [
          { id: "horizontal", type: "core/spacer" },
          {
            id: "plain",
            type: "core/group",
            attrs: { flexItem: { selfStretch: "fixedNoShrink", flexSize: "25%" } },
          },
        ],
      },
      {
        id: "stack",
        type: "core/group",
        attrs: { layout: { type: "flex", orientation: "vertical" } },
        children: [{ id: "vertical", type: "core/spacer", attrs: { height: "200px" } }],
      },
    ],
  });
  const horizontalDom = canvas.view.nodeDOM(found("horizontal").pos) as HTMLElement;
  const utility = document.createElement("style");
  utility.textContent = ".np-spacer{flex:1 1 auto}";
  document.body.append(utility);
  expect(getComputedStyle(horizontalDom).flexGrow).not.toBe("1");
  expect(horizontalDom.classList.contains("np-spacer")).toBe(false);
  expect(horizontalDom.classList.contains("np-block-spacer")).toBe(true);
  expect(horizontalDom.dataset.spacerDirection).toBe("horizontal");
  expect(horizontalDom.style.height).toBe("24px");
  select("horizontal");
  expect(horizontalDom.querySelector<HTMLElement>(".npe-spacer__handle")!.hidden).toBe(false);
  expect((canvas.view.nodeDOM(found("vertical").pos) as HTMLElement).dataset.spacerDirection).toBe(
    "vertical",
  );
  expect(attrs("horizontal").width).toBe("0px");
  expect(attrs("horizontal").flexItem).toEqual({ selfStretch: "fixed", flexSize: "100px" });
  expect(attrs("vertical").height).toBe("0px");
  expect(attrs("vertical").flexItem.flexSize).toBe("200px");
  expect((canvas.view.nodeDOM(found("plain").pos) as HTMLElement).style.flexBasis).toBe("25%");
  expect(flexItemStyle({ selfStretch: "fixed", flexSize: "url(https://invalid)" })).toBeNull();
  expect(buttonGapValue("var:preset|spacing|40")).toBe("var(--np-spacing-40)");
  drag("flow", false);
  expect(attrs("flow").height).toBe("142px");
  undo(canvas.view.state, canvas.view.dispatch);
  expect(attrs("flow").height).toBe("100px");
  redo(canvas.view.state, canvas.view.dispatch);
  expect(attrs("flow").height).toBe("142px");
  drag("horizontal", true);
  expect(attrs("horizontal").width).toBe("142px");
  expect(attrs("horizontal").flexItem.flexSize).toBe("142px");
  undo(canvas.view.state, canvas.view.dispatch);
  expect(attrs("horizontal").width).toBe("0px");
  redo(canvas.view.state, canvas.view.dispatch);
  select("horizontal");
  setBlockAttrs({ width: "0px", flexItem: { selfStretch: "fixed", flexSize: "160px" } })(
    canvas.view.state,
    canvas.view.dispatch,
  );
  expect(horizontalDom.style.flexBasis).toBe("160px");
  drag("horizontal", true, 160);
  expect(attrs("horizontal").width).toBe("202px");
  expect(attrs("horizontal").flexItem.flexSize).toBe("202px");
  expect(horizontalDom.style.flexGrow).toBe("");
  select("horizontal");
  setBlockAttrs({ flexItem: { selfStretch: "fill", flexSize: null } })(
    canvas.view.state,
    canvas.view.dispatch,
  );
  expect(attrs("horizontal").width).toBeNull();
  expect((canvas.view.nodeDOM(found("horizontal").pos) as HTMLElement).style.flexGrow).toBe("1");
  select("row");
  setBlockAttrs({ layout: { type: "constrained" } })(canvas.view.state, canvas.view.dispatch);
  expect(attrs("horizontal").flexItem).toBeNull();
  select("stack");
  setBlockAttrs({ layout: { type: "constrained" } })(canvas.view.state, canvas.view.dispatch);
  expect(attrs("vertical").height).toBe("200px");
  expect(attrs("vertical").flexItem).toBeNull();
  select("row");
  setBlockAttrs({ layout: { type: "flex", orientation: "vertical" } })(
    canvas.view.state,
    canvas.view.dispatch,
  );
  expect(attrs("horizontal").height).toBe("0px");
  expect(attrs("horizontal").flexItem.selfStretch).toBe("fixed");
  const saved = canvas.getTree();
  expect(docToTree(canvas.codec, treeToDoc(canvas.codec, saved))).toEqual(saved);
  const before = attrs("flow").height;
  canvas.view.setProps({ editable: () => false });
  select("flow");
  const handle = (canvas.view.nodeDOM(found("flow").pos) as HTMLElement).querySelector<HTMLElement>(
    ".npe-spacer__handle",
  )!;
  expect(handle.hidden).toBe(true);
  expect(handle.tabIndex).toBe(-1);
  const key = new KeyboardEvent("keydown", { key: "ArrowUp", bubbles: true, cancelable: true });
  handle.dispatchEvent(key);
  expect(key.defaultPrevented).toBe(false);
  pointer(handle, "pointerdown", 0, 0);
  pointer(handle, "pointermove", 0, 30);
  pointer(handle, "pointerup", 0, 30);
  expect(attrs("flow").height).toBe(before);
});

it("一个站点侧栏高度含键盘、单位和预设，父flex四模式只修改flexSize，组子项同样可用", async () => {
  setup({
    v: 1,
    blocks: [
      { id: "flow", type: "core/spacer" },
      {
        id: "row",
        type: "core/group",
        attrs: { layout: { type: "flex" } },
        children: [
          { id: "horizontal", type: "core/spacer" },
          { id: "plain", type: "core/group" },
        ],
      },
    ],
  });
  const store = createStore(canvas, null, canvas.media);
  store.setPalette({
    colors: [],
    fontSizes: [],
    spacing: [{ slug: "40", name: "中", value: "2rem" }],
  });
  const show = async (id: string) => {
    select(id);
    store.notify();
    render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, ui);
    await flush();
  };
  const number = (label: string) =>
    ui.querySelector<HTMLInputElement>(`input[type=number][aria-label="${label}"]`)!;
  const click = async (label: string) => {
    [...document.querySelectorAll<HTMLButtonElement>("button")]
      .find((b) => b.getAttribute("aria-label") === label || b.textContent === label)!
      .click();
    await flush();
    await show(
      String(
        canvas.view.state.selection instanceof NodeSelection
          ? canvas.view.state.selection.node.attrs.id
          : "flow",
      ),
    );
  };
  await show("flow");
  expect(number(__("Spacer.Height")).value).toBe("100");
  number(__("Spacer.Height")).dispatchEvent(
    new KeyboardEvent("keydown", { key: "ArrowUp", bubbles: true }),
  );
  await show("flow");
  expect(attrs("flow").height).toBe("101px");
  const unit = ui.querySelector<HTMLSelectElement>(
    `select[aria-label="${__("UnitInput.SelectUnit")}"]`,
  )!;
  unit.value = "rem";
  unit.dispatchEvent(new Event("change", { bubbles: true }));
  await show("flow");
  expect(attrs("flow").height).toBe("101rem");
  await click(__("DimensionsPanel.UsePreset"));
  const range = ui.querySelector<HTMLInputElement>(
    `input[type=range][aria-label="${__("Spacer.Height")}"]`,
  )!;
  range.value = "1";
  range.dispatchEvent(new Event("input", { bubbles: true }));
  await show("flow");
  expect(attrs("flow").height).toBe("var:preset|spacing|40");
  await click(__("Spacer.SettingsOptions"));
  await click(sprintf(__("DimensionsPanel.Reset"), __("Spacer.Height")));
  expect(attrs("flow").height).toBe("100px");
  select("flow");
  setBlockAttrs({ height: "42px", width: "72px" })(canvas.view.state, canvas.view.dispatch);
  await show("flow");
  await click(__("Spacer.SettingsOptions"));
  await click(__("BindingsPanel.ResetAll"));
  expect(attrs("flow").height).toBe("100px");
  expect(attrs("flow").width).toBeNull();
  await show("horizontal");
  const input = number(__("Common.Width"));
  input.value = "150";
  input.dispatchEvent(new Event("input", { bubbles: true }));
  await show("horizontal");
  expect(attrs("horizontal").flexItem.flexSize).toBe("150px");
  expect(attrs("horizontal").width).toBe("0px");
  const max = ui.querySelector<HTMLButtonElement>(
    '.npe-flex-item [role="radio"][data-value="fixed"]',
  )!;
  max.focus();
  max.dispatchEvent(
    new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true, cancelable: true }),
  );
  await Promise.resolve();
  expect(attrs("horizontal").flexItem.selfStretch).toBe("fixedNoShrink");
  expect(document.activeElement?.getAttribute("data-value")).toBe("fixedNoShrink");
  for (const [key, value] of [
    ["FlexItem.Fit", "fit"],
    ["FlexItem.Fill", "fill"],
    ["FlexItem.Fixed", "fixed"],
    ["FlexItem.FixedNoShrink", "fixedNoShrink"],
  ]) {
    await click(__(key!));
    expect(attrs("horizontal").flexItem.selfStretch).toBe(value);
  }
  await show("plain");
  await click(__("FlexItem.FixedNoShrink"));
  expect(attrs("plain").flexItem.selfStretch).toBe("fixedNoShrink");
  expect(ui.querySelectorAll(".npe-flex-item")).toHaveLength(1);
  canvas.view.dispatch(closeHistory(canvas.view.state.tr));
});

import { __ } from "@netpress/editor-sdk";
import { h, render } from "preact";
import { closeHistory, redo, undo, undoDepth } from "prosemirror-history";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { expect, it } from "vitest";
import { BlockPanel } from "../../inspector/BlockPanel";
import { CORE_BLOCKS } from "../../schema/definitions";
import { BINDINGS_ATTR, EXTRA_ATTRS, nodeName } from "../../schema/schema";
import { findById } from "../../serialize/ids";
import { createStore } from "../../ui/store";
import { canInsert, insertionPoint } from "../blocks";
import { createCanvas } from "../create";

it("内容边界完整画布场景：单行及组合输入、稳定邻块、历史、摘要设置与分页边界", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const canvas = createCanvas(mount, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        { id: "before", type: "core/paragraph", attrs: { text: "摘要正文" } },
        { id: "more", type: "core/more", attrs: { customText: "", noTeaser: false } },
        { id: "after", type: "core/paragraph", attrs: { text: "保留正文" } },
        { id: "page", type: "core/nextpage" },
        {
          id: "group",
          type: "core/group",
          children: [{ id: "inside", type: "core/paragraph", attrs: { text: "容器正文" } }],
        },
      ],
    },
  });
  const view = canvas.view;
  const store = createStore(canvas, null);
  const found = (id = "more") => findById(view.state.doc, id)!;
  const boundary = () => view.nodeDOM(found().pos) as HTMLElement;
  const input = boundary().querySelector("input")!;
  const after = view.nodeDOM(found("after").pos);
  const select = () =>
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found().pos)));
  const patch = (key: string, value: unknown) =>
    view.dispatch(
      view.state.tr.setNodeAttribute(found().pos, key, value).setMeta("addToHistory", false),
    );
  const type = (value: string) => {
    input.value = value;
    input.dispatchEvent(new Event("input", { bubbles: true }));
  };
  const enter = (isComposing = false) =>
    input.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Enter", isComposing, bubbles: true, cancelable: true }),
    );
  const panel = () =>
    render(h(BlockPanel, { store, announce: () => {}, variant: "sidebar" }), sidebar);
  const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
  try {
    expect(input.placeholder).toBe(__("ContentBoundary.ReadMore"));
    select();
    input.focus();
    patch(EXTRA_ATTRS, { imported: "keep" });
    const original = boundary();
    const history = undoDepth(view.state);
    type("继续");
    type("继续阅读");
    expect(undoDepth(view.state)).toBe(history + 1);
    expect(found().node.attrs.customText).toBe("继续阅读");
    expect(found().node.attrs.id).toBe("more");
    expect(found().node.attrs[EXTRA_ATTRS]).toEqual({ imported: "keep" });
    expect(boundary()).toBe(original);
    expect(view.nodeDOM(found("after").pos)).toBe(after);
    input.dispatchEvent(new CompositionEvent("compositionstart", { bubbles: true }));
    type("继续阅读中文");
    expect(found().node.attrs.customText).toBe("继续阅读");
    enter(true);
    input.dispatchEvent(new CompositionEvent("compositionend", { bubbles: true }));
    expect(found().node.attrs.customText).toBe("继续阅读中文");
    type("<b>阅读</b>\n单行");
    expect(found().node.attrs.customText).toBe("<b>阅读</b>单行");
    expect(boundary().querySelector("b")).toBeNull();
    enter();
    expect(view.state.selection).toBeInstanceOf(TextSelection);
    expect(view.state.doc.nodeAt(found().pos + 1)?.type.name).toBe(nodeName("core/paragraph"));
    expect(undoDepth(view.state)).toBe(history + 2);
    undo(view.state, view.dispatch);
    expect(found().node.attrs.customText).toBe("<b>阅读</b>单行");
    undo(view.state, view.dispatch);
    expect(found().node.attrs.customText).toBe("");
    redo(view.state, view.dispatch);
    select();
    input.focus();
    input.dispatchEvent(new CompositionEvent("compositionstart", { bubbles: true }));
    type("迟到文字");
    patch(BINDINGS_ATTR, { customText: { source: "test", args: {} } });
    patch(BINDINGS_ATTR, null);
    input.dispatchEvent(new CompositionEvent("compositionend", { bubbles: true }));
    expect(found().node.attrs.customText).toBe("<b>阅读</b>单行");
    view.setProps({ editable: () => false });
    type("只读写入");
    expect(found().node.attrs.customText).toBe("<b>阅读</b>单行");
    view.setProps({ editable: () => true });
    patch(BINDINGS_ATTR, { customText: { source: "test", args: {} } });
    type("绑定写入");
    expect(found().node.attrs.customText).toBe("<b>阅读</b>单行");
    patch(BINDINGS_ATTR, null);
    select();
    view.dispatch(closeHistory(view.state.tr));
    panel();
    const label = found().node.attrs.customText;
    const depth = undoDepth(view.state);
    const toggle = sidebar.querySelector<HTMLInputElement>("input[type=checkbox]")!;
    toggle.click();
    expect(found().node.attrs.noTeaser).toBe(true);
    expect(undoDepth(view.state)).toBe(depth + 1);
    panel();
    sidebar
      .querySelector<HTMLButtonElement>(".npe-content-boundary-settings button[aria-haspopup]")!
      .click();
    await flush();
    const menu = [...document.querySelectorAll<HTMLButtonElement>(".npe-c-menu__item")];
    expect(menu).toHaveLength(2);
    menu.find((b) => b.textContent?.includes(__("GallerySettings.ResetAll")))!.click();
    expect(found().node.attrs.noTeaser).toBe(false);
    expect(found().node.attrs.customText).toBe(label);
    expect(undoDepth(view.state)).toBe(depth + 2);
    undo(view.state, view.dispatch);
    expect(found().node.attrs.noTeaser).toBe(true);
    panel();
    sidebar
      .querySelector<HTMLButtonElement>(".npe-content-boundary-settings button[aria-haspopup]")!
      .click();
    await flush();
    [...document.querySelectorAll<HTMLButtonElement>(".npe-c-menu__item")]
      .find((b) => b.textContent?.includes(__("ContentBoundary.HideExcerpt")))!
      .click();
    expect(found().node.attrs.noTeaser).toBe(false);
    panel();
    expect(sidebar.querySelector("input[type=checkbox]")).toBeTruthy();
    const page = view.nodeDOM(found("page").pos) as HTMLElement;
    expect(page.querySelector("input")).toBeNull();
    expect(page.textContent).toBe(__("ContentBoundary.PageBreak"));
    view.dispatch(
      view.state.tr.setSelection(NodeSelection.create(view.state.doc, found("page").pos)),
    );
    panel();
    expect(sidebar.querySelector(".npe-content-boundary-settings")).toBeNull();
    expect(sidebar.querySelector("input[type=checkbox]")).toBeNull();
    expect(
      canInsert(
        insertionPoint(view.state, found("inside").pos),
        canvas.schema.nodes[nodeName("core/nextpage")]!,
      ),
    ).toBe(false);
    expect(view.nodeDOM(found("after").pos)).toBe(after);
  } finally {
    render(null, sidebar);
    canvas.destroy();
    mount.remove();
    sidebar.remove();
  }
});

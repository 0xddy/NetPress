import { __, sprintf } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo, undoDepth } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { createCanvas } from "../canvas/create";
import { CORE_BLOCKS } from "../schema/definitions";
import { parseGradient } from "../schema/gradient";
import { BINDINGS_ATTR } from "../schema/schema";
import { createStore } from "../ui/store";
import { BlockPanel } from "./BlockPanel";
import { CoverInspector } from "./CoverInspector";

it("封面在同一叠加层编辑纯色和渐变，并独立重置不透明度及保留绑定", async () => {
  const host = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const definition = CORE_BLOCKS.find((item) => item.name === "core/cover")!;
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [{
      id: "cover",
      type: "core/cover",
      attrs: { src: "/cover.jpg", dimRatio: 70, customOverlayColor: "#ffffff", isDark: false },
      children: [{ id: "caption", type: "core/paragraph", attrs: { text: "Cover" } }],
    }] },
  });
  const store = createStore(canvas, {
    apiBase: "/api", csrf: { header: "X-CSRF", token: "test" },
    user: { id: 1, name: "Author", capabilities: [] },
    locale: "en-US", page: { url: "/editor", title: "Editor", pluginId: "test" },
  });
  store.setPalette({
    colors: [{ slug: "ink", name: "Ink", value: "#123456" }],
    gradients: [{ slug: "dawn", name: "Dawn", value: "linear-gradient(90deg,#123456,#ffffff)" }],
    spacing: [], fontSizes: [], fontFamilies: [],
  });
  const node = () => canvas.view.state.doc.firstChild!;
  const draw = () => render(
    <CoverInspector store={store} node={node()} definition={definition} prefix="test" sidebar announce={() => {}} />,
    sidebar,
  );
  const click = async (selector: string) => {
    await act(() => document.querySelector<HTMLButtonElement>(selector)!.click());
    await act(draw);
  };
  const key = (element: Element, value: string) => act(() => {
    element.dispatchEvent(new KeyboardEvent("keydown", { key: value, bubbles: true, cancelable: true }));
  });
  const menu = () => click(".npe-cover-color .npe-c-dropdown button");
  const action = (label: string) => [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')]
    .find((button) => button.textContent === label)!;
  const reset = (label: string) => action(sprintf(__("DimensionsPanel.Reset"), label));
  const resetAll = () => action(__("BindingsPanel.ResetAll"));
  const run = async (button: HTMLButtonElement) => {
    await act(() => button.click());
    await act(draw);
  };
  const gradientTab = () => document.querySelector<HTMLButtonElement>("#test-overlay-gradient")!;
  const overlay = () => sidebar.querySelector<HTMLButtonElement>("#test-overlay")!;
  const range = () => sidebar.querySelector<HTMLInputElement>("#test-dim-range")!;
  const number = () => sidebar.querySelector<HTMLInputElement>("#test-dim")!;
  try {
    await act(draw);
    await click("#test-tab-styles");
    const initial = node().attrs;
    await click("#test-overlay");
    expect(document.activeElement?.id).toBe("test-overlay-color");
    await key(document.activeElement!, "ArrowRight");
    expect(gradientTab().getAttribute("aria-selected")).toBe("true");
    expect(document.activeElement).toBe(gradientTab());
    expect(node().attrs).toEqual(initial);

    await click('button[aria-label="Dawn"]');
    expect(node().attrs).toMatchObject({ overlayGradient: "dawn", customOverlayColor: "#ffffff", isDark: false, dimRatio: 70 });
    await act(() => {
      const type = document.querySelector<HTMLSelectElement>(".npe-gradient__type select")!;
      type.value = "radial";
      type.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await act(draw);
    expect(node().attrs.overlayGradient).toBeNull();
    expect(parseGradient(node().attrs.customOverlayGradient)?.type).toBe("radial");
    await key(gradientTab(), "Escape");
    expect(document.activeElement).toBe(overlay());
    expect(document.querySelector(".npe-cover-color__popover")).toBeNull();
    expect(range().step).toBe("10");

    await menu();
    await run(reset(__("Cover.Opacity")));
    expect(node().attrs.dimRatio).toBe(50);
    expect(node().attrs.customOverlayColor).toBe("#ffffff");
    expect(node().attrs.customOverlayGradient).toBeTruthy();
    expect(number().value).toBe("50");
    await act(() => {
      range().value = "80";
      range().dispatchEvent(new Event("input", { bubbles: true }));
    });
    expect(number().value).toBe("80");
    expect(node().attrs.dimRatio).toBe(50);
    await act(() => { range().dispatchEvent(new Event("change", { bubbles: true })); });
    await act(draw);

    const before = node().attrs;
    const depth = undoDepth(canvas.view.state);
    await menu();
    await run(resetAll());
    expect(node().attrs).toMatchObject({
      dimRatio: 50, overlayColor: null, customOverlayColor: null,
      overlayGradient: null, customOverlayGradient: null, isDark: false,
    });
    expect(undoDepth(canvas.view.state)).toBe(depth + 1);
    await act(() => { expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true); });
    expect(node().attrs).toEqual(before);

    const binding = { customOverlayGradient: { source: "test/gradient" } };
    await act(() => {
      canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, binding).setNodeAttribute(0, "src", ""));
      draw();
    });
    expect(overlay().disabled).toBe(true);
    await menu();
    expect(reset(__("Cover.Overlay")).disabled).toBe(true);
    await run(resetAll());
    expect(node().attrs).toMatchObject({
      dimRatio: 100, customOverlayColor: before.customOverlayColor,
      customOverlayGradient: before.customOverlayGradient, [BINDINGS_ATTR]: binding,
    });

    const opacityBinding = { dimRatio: { source: "test/opacity" } };
    await act(() => {
      canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, opacityBinding));
      draw();
    });
    expect(range().disabled).toBe(true);
    expect(number().disabled).toBe(true);
    await click("#test-overlay");
    expect(document.activeElement).toBe(gradientTab());
    await key(gradientTab(), "Home");
    await click('button[aria-label="Ink"]');
    expect(node().attrs).toMatchObject({
      overlayColor: "ink", isUserOverlayColor: true, isDark: true, customOverlayGradient: before.customOverlayGradient,
    });
    const clear = [...document.querySelectorAll<HTMLButtonElement>(".npe-cover-color__popover button")]
      .find((button) => button.textContent === __("RefControl.Clear"))!;
    await run(clear);
    expect(node().attrs).toMatchObject({
      dimRatio: 100, overlayColor: null, customOverlayColor: null,
      overlayGradient: null, customOverlayGradient: null, isDark: true, [BINDINGS_ATTR]: opacityBinding,
    });
  } finally {
    await act(() => render(null, sidebar));
    canvas.destroy();
    sidebar.remove();
    host.remove();
  }
});

it("封面焦点拖动即时预览固定平铺背景，松开只保存一次并可撤销或取消", async () => {
  const host = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const onChange = vi.fn();
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    onChange,
    onTransaction: (transaction): void => store.notify(transaction),
    tree: { v: 1, blocks: [{
      id: "cover",
      type: "core/cover",
      attrs: {
        src: "/cover.jpg", hasParallax: true, isRepeated: true,
        focalPoint: { x: 0.35, y: 0.45 },
      },
      children: [{ id: "caption", type: "core/paragraph", attrs: { text: "封面正文" } }],
    }] },
  });
  const store = createStore(canvas, null);
  const { view } = canvas;
  const background = () => host.querySelector<HTMLDivElement>(".np-cover__media--fixed")!;
  const focal = () => sidebar.querySelector<HTMLButtonElement>('button[aria-labelledby="npe-cover-focal-heading"]')!;
  const coordinates = () => [...sidebar.querySelectorAll<HTMLInputElement>("#npe-cover-focal-x, #npe-cover-focal-y")]
    .map((input) => input.value);
  const pointer = (type: string, clientX: number, clientY: number, shiftKey = false) => act(() => {
    focal().dispatchEvent(new PointerEvent(type, {
      pointerId: 7, button: 0, clientX, clientY, shiftKey, bubbles: true, cancelable: true,
    }));
  });
  try {
    await act(() => {
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
      render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, sidebar);
    });
    vi.spyOn(focal(), "getBoundingClientRect").mockReturnValue(new DOMRect(20, 40, 200, 200));
    const before = view.state.doc;
    const depth = undoDepth(view.state);
    expect(background().style.backgroundRepeat).toBe("repeat");
    expect(background().style.backgroundPosition).toBe("35% 45%");

    await pointer("pointerdown", 80, 110);
    expect(background().style.backgroundPosition).toBe("30% 35%");
    await pointer("pointermove", 188, 167, true);
    expect(background().style.backgroundPosition).toBe("80% 60%");
    expect(coordinates()).toEqual(["80", "60"]);
    await pointer("pointermove", 167, 211);
    expect(background().style.backgroundPosition).toBe("74% 86%");
    expect(view.state.doc).toBe(before);
    expect(undoDepth(view.state)).toBe(depth);
    expect(onChange).toHaveBeenCalledTimes(0);

    await pointer("pointerup", 167, 211);
    expect(view.state.doc.firstChild!.attrs.focalPoint).toEqual({ x: 0.74, y: 0.86 });
    expect(background().style.backgroundPosition).toBe("74% 86%");
    expect(undoDepth(view.state)).toBe(depth + 1);
    expect(onChange).toHaveBeenCalledTimes(1);

    await act(() => { expect(undo(view.state, view.dispatch)).toBe(true); });
    expect(view.state.doc.eq(before)).toBe(true);
    expect(background().style.backgroundPosition).toBe("35% 45%");
    expect(coordinates()).toEqual(["35", "45"]);

    const restored = view.state.doc;
    await pointer("pointerdown", 60, 80);
    expect(background().style.backgroundPosition).toBe("20% 20%");
    await act(() => {
      focal().dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }));
    });
    expect(background().style.backgroundPosition).toBe("35% 45%");
    await pointer("pointerup", 60, 80);
    expect(view.state.doc).toBe(restored);
    expect(undoDepth(view.state)).toBe(depth);
    expect(onChange).toHaveBeenCalledTimes(2);
  } finally {
    await act(() => render(null, sidebar));
    canvas.destroy();
    sidebar.remove();
    host.remove();
  }
});

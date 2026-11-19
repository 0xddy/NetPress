import { __, sprintf, WpIcon, type BlockTree } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { NodeSelection, TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it, vi } from "vitest";
import { createCanvas, type Canvas } from "../canvas/create";
import { setBlockAttrs } from "../canvas/blocks";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { docToTree } from "../serialize/json";
import { findById } from "../serialize/ids";
import { createStore } from "../ui/store";
import { Inspector } from "./Inspector";
import { BlockPanel } from "./BlockPanel";
import { nullMediaService, type MediaInfo, type MediaService } from "../media/service";
import { BINDINGS_ATTR, EXTRA_ATTRS } from "../schema/schema";
import type { MountContext } from "../context";
import * as separatorGlobal from "../app/block-global";
import { closeHistory, redo, undo, undoDepth } from "prosemirror-history";
import { pasteBlockStyles } from "../canvas/styles";
import { gallerySettingsCommand } from "./gallery-settings";
import { fakeMediaService, mediaInfo } from "../media/testing";
import {
  postDateExample,
  postDatePresetLabel,
  postDateVariation,
  postDateWpFormat,
} from "./post-date";

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let mounts: HTMLElement[] = [];

function focalPointer(
  button: HTMLButtonElement, type: string, clientX: number, clientY: number, shiftKey = false,
) {
  button.dispatchEvent(new PointerEvent(type, {
    pointerId: 7, button: 0, clientX, clientY, shiftKey, bubbles: true, cancelable: true,
  }));
}

it("真实检查器分别编辑与清除设备和交互状态，保留基础样式与布局", async () => {
  const { ui, canvas, store } = setup({
    v: 1,
    blocks: [
      {
        id: "buttons",
        type: "core/buttons",
        children: [{
          id: "responsive-button",
          type: "core/button",
          attrs: { text: "按钮", buttonWidth: "48px", backgroundColor: "surface" },
        }],
      },
      {
        id: "next",
        type: "core/group",
        attrs: { layout: { type: "flex", justifyContent: "right", flexWrap: "nowrap" } },
        children: [{ id: "next-text", type: "core/paragraph", attrs: { text: "后续" } }],
      },
    ],
  }, (c) => c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 1))),
  nullMediaService, null, [...CORE_BLOCKS]);
  const show = async (viewport?: "@mobile" | "@tablet") => {
    render(<BlockPanel variant="sidebar" store={store} announce={() => {}} styleViewport={viewport} />, ui);
    await flush();
  };
  const click = async (element: HTMLElement) => {
    element.click();
    await flush();
  };
  const stateToggle = () => ui.querySelector<HTMLButtonElement>(".npe-block-card .npe-c-dropdown button")!;
  const stateItem = (label: string) =>
    [...document.querySelectorAll<HTMLButtonElement>('[role="menuitemradio"]')].find(item => item.textContent === label)!;
  const attrs = () => findById(canvas.view.state.doc, "responsive-button")!.node.attrs;
  const width = () => ui.querySelector<HTMLInputElement>('.npe-button-width-control input[type="range"]')!;
  const preview = () => canvas.view.dom.querySelector(".npe-button")?.getAttribute("data-npe-style-state");
  const clear = () => [...ui.querySelectorAll("button")].find(item => item.textContent === __("BlockPanel.ClearStyleOverrides"))!;
  const radio = (label: string) => ui.querySelector<HTMLButtonElement>(`[role="radio"][aria-label="${label}"]`)!;
  try {
    await show("@mobile");
    expect(width().value).toBe("0");
    width().dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true, cancelable: true }));
    await flush();
    expect(attrs().viewportStyles).toEqual({ "@mobile": { dimensions: { width: "var:preset|dimension|100" } } });
    expect(attrs().buttonWidth).toBe("48px");
    await click(stateToggle());
    await click(stateItem(__("Elements.Hover")));
    expect(document.activeElement).toBe(stateToggle());
    expect(width().value).toBe("0");
    await click(ui.querySelector<HTMLInputElement>('input[role="switch"]')!);
    expect(preview()).toBe("hover");
    await flush();
    await click(ui.querySelector<HTMLButtonElement>("#npe-responsive-button-backgroundColor")!);
    await click(document.querySelector<HTMLButtonElement>('.npe-color-palette [role="option"][aria-label*="主色"]')!);
    expect(attrs().viewportStyles["@mobile"][":hover"]).toEqual({ color: { background: "var:preset|color|primary" } });
    expect(attrs().backgroundColor).toBe("surface");
    expect(preview()).toBe("hover");
    await show("@tablet");
    expect(width().value).toBe("0");
    expect(attrs().viewportStyles["@tablet"]).toBeUndefined();
    await show("@mobile");
    await click(clear());
    expect(attrs().viewportStyles).toEqual({ "@mobile": { dimensions: { width: "var:preset|dimension|100" } } });
    const next = findById(canvas.view.state.doc, "next")!;
    canvas.view.dispatch(canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, next.pos)));
    await flush();
    expect(preview()).toBeNull();
    expect(ui.querySelector(".npe-layout__variations")).toBeNull();
    await click(radio(__("GroupLayout.Vertical")));
    await click(radio(__("LayoutPanel.JustifyItemsLeft")));
    const groupAttrs = () => findById(canvas.view.state.doc, "next")!.node.attrs;
    expect(groupAttrs().viewportStyles).toEqual({
      "@mobile": { layout: { orientation: "vertical", justifyContent: null } },
    });
    expect(groupAttrs().layout).toEqual({ type: "flex", justifyContent: "right", flexWrap: "nowrap" });
    await click(clear());
    expect(groupAttrs().viewportStyles).toBeNull();
    expect(radio(__("LayoutPanel.JustifyItemsRight")).getAttribute("aria-checked")).toBe("true");
    canvas.view.dispatch(canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 1)));
    await show();
    expect(stateToggle().textContent).toBe(sprintf(__("BlockPanel.StyleState"), __("Common.Default")));
    expect(ui.querySelector(".npe-styles")).not.toBeNull();
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

it("手机侧栏单独重置默认排版与颜色，保留控件、同设备链接和其它设备样式", async () => {
  const id = "mobile-quote";
  const base = { fontSize: "large", textColor: "primary", backgroundColor: "surface" };
  const tablet = { typography: { fontSize: "24px" }, color: { text: "#111111", background: "#eeeeee" } };
  const mobile = {
    typography: { fontSize: "18px", lineHeight: "1.6" },
    color: { text: "var:preset|color|surface", background: "#121212" },
    elements: { link: { color: { text: "#abcdef" } } },
  };
  const { ui, canvas, store } = setup(
    {
      v: 1,
      blocks: [{
        id,
        type: "core/quote",
        attrs: {
          text: '<a href="/post">链接</a>',
          ...base,
          viewportStyles: { "@mobile": mobile, "@tablet": tablet },
        },
      }],
    },
    (c) => c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
    nullMediaService, null, definitions, true,
  );
  const click = async (button: HTMLButtonElement) => {
    button.click();
    await flush();
  };
  const options = (key: string) => ui.querySelector<HTMLButtonElement>(`button[aria-label="${__(key)}"]`)!;
  const items = () => [...document.querySelectorAll<HTMLButtonElement>('.npe-c-menu button[role^="menuitem"]')];
  const reset = (label: string) => items().find((item) =>
    item.getAttribute("aria-label") === null && item.textContent === label + __("ColorRow.Reset"))!;
  const marker = (label: string) => items().find((item) => item.textContent === label)!;
  const expectMarker = (label: string) => {
    const item = marker(label);
    expect(item.getAttribute("role")).toBe("menuitemcheckbox");
    expect(item.getAttribute("aria-checked")).toBe("true");
    expect(item.getAttribute("aria-disabled")).toBe("true");
    expect(item.disabled).toBe(false);
    expect(document.activeElement).toBe(item);
  };
  const control = (name: string) => ui.querySelector(`#npe-${id}-${name}`);
  const { view } = canvas;
  const expectMobile = (style: object) => {
    const attrs = view.state.doc.firstChild!.attrs;
    expect(attrs).toMatchObject(base);
    expect(attrs.viewportStyles).toEqual({ "@mobile": style, "@tablet": tablet });
  };
  const color = __("ColorRow.Color");
  const size = __("DimensionsPanel.Size");
  try {
    render(<BlockPanel variant="sidebar" store={store} announce={() => {}} styleViewport="@mobile" />, ui);
    await flush();
    await click(options("TypographyPanel.TypographyOptions"));
    expect(reset(color).getAttribute("role")).toBe("menuitem");
    reset(color).focus();
    await click(reset(color));
    const withoutText = { ...mobile, color: { background: mobile.color.background } };
    expectMobile(withoutText);
    expect(control("textColor")).not.toBeNull();
    expectMarker(color);

    // 重置后可以从原位置继续使用键盘操作同一个菜单。
    document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
    expect(reset(size).getAttribute("role")).toBe("menuitem");
    expect(document.activeElement).toBe(reset(size));
    const depth = undoDepth(view.state);
    await click(reset(size));
    expectMobile({ ...withoutText, typography: { lineHeight: mobile.typography.lineHeight } });
    expect(control("fontSize")).not.toBeNull();
    expectMarker(size);
    expect(undoDepth(view.state)).toBe(depth + 1);
    expect(undo(view.state, view.dispatch)).toBe(true);
    await flush();
    expectMobile(withoutText);

    await click(options("TypographyPanel.TypographyOptions"));
    await click(options("TypographyPanel.BackgroundOptions"));
    expect(reset(color).getAttribute("role")).toBe("menuitem");
    reset(color).focus();
    await click(reset(color));
    expectMobile({ typography: mobile.typography, elements: mobile.elements });
    expect(control("backgroundColor")).not.toBeNull();
    expectMarker(color);
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

/** 分组带上 supports 与样式变体（本地镜像没有，服务端定义有）。 */
const definitions: BlockDefinition[] = CORE_BLOCKS.map((d) =>
  d.name === "core/group"
    ? {
        ...d,
        supports: {
          align: ["wide", "full"],
          backgroundColor: true,
          textColor: true,
          padding: true,
          margin: ["top"],
          anchor: true,
          className: true,
        },
        styles: [{ name: "boxed", label: "带框" }],
      }
    : d,
);

function setup(
  tree: BlockTree,
  select?: (canvas: Canvas) => void,
  media: MediaService = nullMediaService,
  context: MountContext | null = null,
  editorDefinitions: BlockDefinition[] = definitions,
  useCanvasHistory = false,
  canvasMedia: MediaService = nullMediaService,
) {
  const host = document.createElement("div");
  const ui = document.createElement("div");
  document.body.append(host, ui);
  mounts.push(host, ui);
  const canvas = createCanvas(host, { definitions: editorDefinitions, tree, media: canvasMedia });
  const store = createStore(canvas, context, media);
  const dispatchCanvas = canvas.view.props.dispatchTransaction!;
  canvas.view.setProps({
    dispatchTransaction(tr) {
      if (useCanvasHistory) dispatchCanvas.call(canvas.view, tr);
      else canvas.view.updateState(canvas.view.state.apply(tr));
      store.notify(tr);
    },
  });
  store.setPalette({
    colors: [
      { slug: "primary", name: "主色", value: "#2f5fd0" },
      { slug: "surface", name: "底色", value: "#fff" },
    ],
    fontSizes: [],
    spacing: [{ slug: "20", name: "小", value: "0.5rem" }],
  });
  select?.(canvas);
  store.notify();
  const said: string[] = [];
  render(<Inspector store={store} announce={(t) => said.push(t)} />, ui);
  return { canvas, store, ui, said };
}

afterEach(() => {
  vi.restoreAllMocks();
  for (const el of mounts) render(null, el);
  for (const el of mounts) el.remove();
  mounts = [];
});

const THREE: BlockTree = {
  v: 1,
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

it("就绪的视频和站内嵌入提供媒体设置，切换和重置独立撤销", async () => {
  const vimeo = "https://vimeo.com/76979871";
  const youtube = "https://www.youtube.com/watch?v=M7lc1UVf-VE";
  const local = "https://site.test/post";
  const offline = "https://site.test/unavailable";
  const sources = new Map([[vimeo, "vimeo"], [youtube, "youtube"], [local, "wordpress"]]);
  vi.spyOn(nullMediaService, "resolveEmbed").mockImplementation(async (url) => {
    const provider = sources.get(url);
    if (!provider) throw new Error("离线");
    return { provider, url, title: null, html: '<iframe width="500" height="281"></iframe>' };
  });
  const { canvas, store, ui } = setup({
    v: 1,
    blocks: [{ id: "video-embed", type: "core/embed", attrs: { url: vimeo, provider: "vimeo", caption: "原说明" } }],
  }, (canvas) => canvas.view.dispatch(canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0))),
  nullMediaService, null, [...CORE_BLOCKS]);
  const { view } = canvas;
  const attrs = () => view.state.doc.firstChild!.attrs;
  const field = () => ui.querySelector<HTMLInputElement>('.npe-finite-settings [role="switch"]');
  const help = () => document.getElementById(field()!.getAttribute("aria-describedby")!)?.textContent;
  const tab = (name: string) => ui.querySelector<HTMLButtonElement>(`[role="tab"][id$="-tab-${name}"]`)!;
  const options = () => ui.querySelector<HTMLButtonElement>(
    `button[aria-label="${sprintf(__("QueryPanel.Options"), __("Embed.MediaSettings"))}"]`,
  )!;
  const resetAll = () => [...document.querySelectorAll<HTMLButtonElement>('.npe-c-menu [role="menuitem"]')]
    .find((item) => item.textContent === __("GallerySettings.ResetAll"))!;
  const setSource = (url: string) => setBlockAttrs({ url, provider: sources.get(url) ?? "" })(view.state, view.dispatch, view);
  try {
    render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, ui);
    expect(field()).toBeNull();
    await flush();
    expect(field()?.checked).toBe(true);
    expect(help()).toBe(__("Embed.ResizeResponsiveHelp"));
    expect(ui.querySelector(`input[aria-label="${__("Common.URL")}"]`)).toBeNull();
    tab("styles").click();
    await flush();
    expect(field()).toBeNull();
    expect(ui.querySelector(`button[aria-label="${__("DimensionsPanel.DimensionsOptions")}"]`)).not.toBeNull();
    tab("settings").click();
    await flush();

    field()!.click();
    await flush();
    expect(field()?.checked).toBe(false);
    expect(help()).toBe(__("Embed.ResizeFixedHelp"));
    options().click();
    await flush();
    resetAll().click();
    await flush();
    expect(field()?.checked).toBe(true);
    expect(undoDepth(view.state)).toBe(2);
    expect(undo(view.state, view.dispatch)).toBe(true);
    await flush();
    expect(field()?.checked).toBe(false);
    expect(undo(view.state, view.dispatch)).toBe(true);
    await flush();
    expect(field()?.checked).toBe(true);
    expect(redo(view.state, view.dispatch)).toBe(true);
    await flush();
    expect(field()?.checked).toBe(false);

    expect(setSource(youtube)).toBe(true);
    await flush();
    expect(field()?.checked).toBe(false);
    expect(attrs()).toMatchObject({ url: youtube, provider: "youtube", allowResponsive: false });
    expect(view.state.doc.firstChild!.textContent).toBe("原说明");
    view.setProps({ editable: () => false });
    store.notify();
    await flush();
    expect(field()?.disabled).toBe(true);
    view.setProps({ editable: () => true });
    view.dispatch(view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, { allowResponsive: { source: "core/post-meta" } }));
    await flush();
    expect(field()?.disabled).toBe(true);
    options().click();
    await flush();
    expect(resetAll().disabled).toBe(true);
    expect(attrs().allowResponsive).toBe(false);

    expect(setSource(local)).toBe(true);
    await flush();
    expect(field()?.checked).toBe(false);
    expect(field()?.disabled).toBe(true);
    expect(setSource(offline)).toBe(true);
    await flush();
    expect(field()).toBeNull();
  } finally {
    canvas.destroy();
  }
});

it("动态标题、相邻文章与登录区块只在样式页提供一套排版，并在设置页保留绑定", async () => {
  const names = ["core/query-title", "core/post-navigation-link", "core/loginout"];
  const navigation = { type: "previous", label: "相邻文章", showTitle: true, linkLabel: true, arrow: "chevron", taxonomy: "category" };
  const { canvas, store, ui } = setup({
    v: 1,
    blocks: names.map((type) => ({
      id: type.slice(5),
      type,
      ...(type === "core/query-title" ? { attrs: { type: "archive" } } : {}),
      ...(type === "core/post-navigation-link" ? { attrs: navigation } : {}),
    })),
  });
  const { view } = canvas;
  store.setPalette({ ...store.palette, fontSizes: [{ slug: "medium", name: "中等", value: "22px" }] });
  render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, ui);
  const openTab = async (tab: "settings" | "styles") => {
    ui.querySelector<HTMLButtonElement>(`.npe-navigation-query-tabs [id$="-tab-${tab}"]`)!.click();
    await flush();
  };
  const variationRadio = (type: "previous" | "next") =>
    ui.querySelector<HTMLButtonElement>(`.npe-navigation-variations [role="radio"][data-value="${type}"]`)!;
  try {
    for (const name of names) {
      const id = name.slice(5);
      const target = () => findById(view.state.doc, id)!;
      const size = () => ui.querySelector<HTMLButtonElement>(`#npe-${id}-fontSize [role="radio"]`)!;
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, target().pos)));
      await flush();
      expect(ui.querySelector(".npe-typography-panels")).toBeNull();
      const navigationBlock = name === "core/post-navigation-link";
      if (navigationBlock) {
        const previous = variationRadio("previous");
        const next = variationRadio("next");
        const group = previous.closest('[role="radiogroup"]')!;
        const label = document.getElementById(group.getAttribute("aria-labelledby")!);
        expect(label?.textContent).toBe(__("PostNavigation.TransformToVariation"));
        expect([...group.querySelectorAll('[role="radio"]')]).toEqual([previous, next]);
        expect(previous.getAttribute("aria-label")).toBe(__("PostNavigation.PreviousPost"));
        expect(next.getAttribute("aria-label")).toBe(sprintf(__("PostNavigation.TransformTo"), __("PostNavigation.NextPost")));
        expect(previous.getAttribute("aria-checked")).toBe("true");
        expect(next.getAttribute("aria-checked")).toBe("false");
        const attrs = target().node.attrs;
        const history = undoDepth(view.state);
        previous.focus();
        previous.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true, cancelable: true }));
        await flush();
        expect(document.activeElement).toBe(next);
        expect(next.getAttribute("aria-checked")).toBe("true");
        expect(next.getAttribute("aria-label")).toBe(__("PostNavigation.NextPost"));
        expect(previous.getAttribute("aria-label")).toBe(sprintf(__("PostNavigation.TransformTo"), __("PostNavigation.PreviousPost")));
        expect(target().node.attrs).toEqual({ ...attrs, type: "next" });
        expect(undoDepth(view.state)).toBe(history + 1);
        expect(undo(view.state, view.dispatch)).toBe(true);
        await flush();
        expect(target().node.attrs).toEqual(attrs);
        expect(previous.getAttribute("aria-checked")).toBe("true");
        expect(redo(view.state, view.dispatch)).toBe(true);
        await flush();
        expect(target().node.attrs).toEqual({ ...attrs, type: "next" });
        expect(next.getAttribute("aria-checked")).toBe("true");
      } else {
        expect(ui.querySelector(".npe-navigation-variations")).toBeNull();
      }
      await openTab("styles");
      expect(ui.querySelectorAll(".npe-typography-panels")).toHaveLength(1);
      expect(ui.querySelectorAll(`#npe-${id}-fontSize`)).toHaveLength(1);
      expect(size().disabled).toBe(false);
      size().click();
      await flush();
      expect(target().node.attrs.fontSize).toBe("medium");
      view.dispatch(view.state.tr.setNodeAttribute(target().pos, BINDINGS_ATTR, { fontSize: { source: "test" } }));
      await flush();
      expect(size().disabled).toBe(true);
      if (navigationBlock) {
        const click = async (button: HTMLButtonElement) => {
          button.click();
          await flush();
        };
        const button = (key: string) => ui.querySelector<HTMLButtonElement>(`button[aria-label="${__(key)}"]`)!;
        const menu = () => [...document.querySelectorAll<HTMLButtonElement>('.npe-c-menu button[role^="menuitem"]')];
        const menuName = (item: HTMLButtonElement) => item.getAttribute("aria-label") ?? item.textContent;
        const show = (label: string) => sprintf(__("BindingsPanel.Show"), label);
        const item = (label: string) => menu().find((entry) => menuName(entry) === label)!;
        const color = __("ColorRow.Color");
        const reset = () => item(__("BindingsPanel.ResetAll"));
        const textColor = () => ui.querySelector<HTMLButtonElement>(`#npe-${id}-textColor`)!;
        const backgroundColor = () => ui.querySelector<HTMLButtonElement>(`#npe-${id}-backgroundColor`)!;
        const link = () => ui.querySelector<HTMLButtonElement>(".npe-elements__button")!;
        const emptyBackground = () => ui.querySelector(".npe-typography__empty");
        expect(variationRadio("next").getAttribute("aria-checked")).toBe("true");
        expect(textColor()).toBeNull();
        expect(backgroundColor()).toBeNull();
        expect(emptyBackground()?.textContent).toBe(__("QueryPanel.AllOptionsAreCurrentlyHidden"));
        expect(link().textContent).toBe(__("Elements.Link"));
        expect(link().disabled).toBe(false);
        await click(button("TypographyPanel.TypographyOptions"));
        expect(menu().map(menuName)).toEqual([
          __("DimensionsPanel.Size"),
          show(color),
          ...["Font", "Appearance", "LineHeight", "LetterSpacing", "Decoration", "Orientation", "LetterCase"]
            .map((key) => show(__(`TypographyPanel.${key}`))),
          __("BindingsPanel.ResetAll"),
        ]);
        expect(menu()[0]!.getAttribute("aria-checked")).toBe("true");
        expect(menu()[0]!.disabled).toBe(true);
        expect(reset().disabled).toBe(true);
        await click(item(show(color)));
        expect(item(sprintf(__("BindingsPanel.HideAndReset"), color)).getAttribute("aria-checked")).toBe("true");
        await click(item(show(__("TypographyPanel.Orientation"))));
        await click(button("TypographyPanel.TypographyOptions"));
        await click(button("TypographyPanel.Vertical"));
        expect(target().node.attrs.writingMode).toBe("vertical-rl");
        expect(textColor()).not.toBeNull();

        await click(button("TypographyPanel.BackgroundOptions"));
        expect(menu().map(menuName)).toEqual([show(color), __("BindingsPanel.ResetAll")]);
        expect(reset().disabled).toBe(true);
        await click(item(show(color)));
        expect(reset().disabled).toBe(false);
        expect(backgroundColor()).not.toBeNull();
        await click(button("TypographyPanel.BackgroundOptions"));
        await click(button("Elements.Options"));
        expect(menu().map(menuName)).toEqual([__("Elements.Link"), __("BindingsPanel.ResetAll")]);
        expect(menu()[0]!.getAttribute("aria-checked")).toBe("true");
        expect(menu()[0]!.getAttribute("aria-disabled")).toBe("true");
        expect(reset().disabled).toBe(true);
        await click(button("Elements.Options"));
        await click(link());
        await click(document.querySelector<HTMLButtonElement>(".npe-elements__popover .npe-color-palette__option")!);
        const elements = { link: { color: { text: "var:preset|color|primary" } } };
        expect(target().node.attrs.elements).toEqual(elements);
        await click(link());
        view.dispatch(view.state.tr.setNodeMarkup(target().pos, undefined, {
          ...target().node.attrs, textColor: "primary", backgroundColor: "surface",
        }));
        await flush();

        await click(button("TypographyPanel.TypographyOptions"));
        await click(reset());
        expect(target().node.attrs).toMatchObject({
          fontSize: "medium", textColor: null, writingMode: null, backgroundColor: "surface", elements,
          [BINDINGS_ATTR]: { fontSize: { source: "test" } },
        });
        expect(textColor()).toBeNull();
        expect(backgroundColor()).not.toBeNull();
        await click(button("TypographyPanel.BackgroundOptions"));
        await click(reset());
        expect(target().node.attrs).toMatchObject({ fontSize: "medium", backgroundColor: null, elements });
        expect(backgroundColor()).toBeNull();
        expect(emptyBackground()).not.toBeNull();
        await click(button("Elements.Options"));
        await click(reset());
        expect(target().node.attrs.elements).toBeNull();
        expect(link().disabled).toBe(false);
      }
      expect(ui.querySelector(".npe-bindings")).toBeNull();
      await openTab("settings");
      expect(ui.querySelectorAll(".npe-bindings")).toHaveLength(1);
      expect(ui.querySelector(".npe-typography-panels")).toBeNull();
      if (navigationBlock) {
        variationRadio("previous").click();
        await flush();
        expect(target().node.attrs).toMatchObject(navigation);
        view.dispatch(view.state.tr.setNodeAttribute(target().pos, BINDINGS_ATTR, { type: { source: "test" } }));
        await flush();
        expect(variationRadio("next").matches(":disabled")).toBe(true);
        variationRadio("next").click();
        expect(target().node.attrs.type).toBe("previous");
      }
      view.dispatch(view.state.tr.setNodeAttribute(target().pos, BINDINGS_ATTR, null));
      view.setProps({ editable: () => false });
      store.notify();
      await openTab("styles");
      expect(size().disabled).toBe(true);
      if (navigationBlock) {
        expect(variationRadio("previous").matches(":disabled")).toBe(true);
        expect(variationRadio("next").matches(":disabled")).toBe(true);
      }
      view.setProps({ editable: () => true });
    }
  } finally {
    canvas.destroy();
  }
});

it("媒体和文本设置按实际媒体显示，宽度、填充焦点与分辨率支持撤销并保留正文", async () => {
  const media = fakeMediaService({
    items: {
      31: mediaInfo(31, {
        variants: {
          medium: { url: "/medium.png", width: 300, height: 200 },
        },
      }),
    },
  });
  const { canvas, store, ui } = setup(
    {
      v: 1,
      blocks: [
        {
          id: "mt",
          type: "core/media-text",
          attrs: { mediaId: 31, mediaUrl: "/media/31.png", mediaType: "image" },
          children: [{ id: "body", type: "core/paragraph", attrs: { text: "保留正文" } }],
        },
      ],
    },
    (canvas) =>
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
      ),
    media,
    null,
    definitions,
    true,
  );
  const show = () => render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, ui);
  const input = (suffix: string) => ui.querySelector<HTMLInputElement>(`[id$="${suffix}"]`)!;
  const focalButton = () => ui.querySelector<HTMLButtonElement>(".npe-focal-point")!;
  try {
    show();
    await flush();
    await flush();
    const width = ui.querySelector<HTMLInputElement>('input[type="range"]')!;
    expect(width.min).toBe("15");
    expect(width.max).toBe("85");
    width.value = "68";
    width.dispatchEvent(new Event("input", { bubbles: true }));
    expect(canvas.view.state.doc.firstChild!.attrs.mediaWidth).toBe(50);
    width.dispatchEvent(new Event("change", { bubbles: true }));
    await flush();
    show();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.mediaWidth).toBe(68);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    show();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.mediaWidth).toBe(50);
    expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    show();
    await flush();
    expect(input("-stack").checked).toBe(true);
    input("-stack").click();
    await flush();
    show();
    await flush();
    input("-fill").click();
    await flush();
    show();
    await flush();
    focalButton().dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }));
    await flush();
    show();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.focalPoint).toEqual({ x: 0.51, y: 0.5 });
    const resolution = ui.querySelector<HTMLSelectElement>('select[id$="-resolution"]')!;
    expect([...resolution.options].map((option) => option.value)).toEqual(["medium", "full"]);
    resolution.value = "medium";
    resolution.dispatchEvent(new Event("change", { bubbles: true }));
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
      mediaUrl: "/medium.png",
      mediaSizeSlug: "medium",
      mediaWidth: 68,
      isStackedOnMobile: false,
    });
    expect(canvas.view.state.doc.firstChild!.textContent).toBe("保留正文");
    // 拖动只改本块预览，放开只形成一条历史；取消始终保留作者值。
    show();
    await flush();
    const picture = canvas.view.dom.querySelector<HTMLImageElement>(".np-media-text__media img")!;
    const bodyDOM = canvas.view.dom.querySelector(".np-media-text__content");
    const startDrag = async (x: number, y: number) => {
      const button = focalButton();
      vi.spyOn(button, "getBoundingClientRect").mockReturnValue(new DOMRect(0, 0, 100, 100));
      await act(() => focalPointer(button, "pointerdown", x, y));
      return button;
    };
    const beforeDrag = canvas.view.state.doc;
    const depth = undoDepth(canvas.view.state);
    const dragButton = await startDrag(20, 30);
    await act(() => focalPointer(dragButton, "pointermove", 75, 85));
    expect(canvas.view.state.doc).toBe(beforeDrag);
    expect(undoDepth(canvas.view.state)).toBe(depth);
    expect(picture.style.objectPosition).toBe("75% 85%");
    expect(dragButton.querySelector<HTMLElement>(".npe-focal-point__marker")!.style.left).toBe("75%");
    expect([input("-focal-x").value, input("-focal-y").value]).toEqual(["75", "85"]);
    focalPointer(dragButton, "pointerup", 75, 85);
    await flush();
    show();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.focalPoint).toEqual({ x: 0.75, y: 0.85 });
    expect(undoDepth(canvas.view.state)).toBe(depth + 1);
    expect(canvas.view.dom.querySelector(".np-media-text__media img")).toBe(picture);
    expect(canvas.view.dom.querySelector(".np-media-text__content")).toBe(bodyDOM);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    show();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.focalPoint).toEqual({ x: 0.51, y: 0.5 });
    expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    show();
    await flush();
    for (const cancel of ["Escape", "pointercancel"]) {
      const before = canvas.view.state.doc;
      const button = await startDrag(10, 20);
      expect(picture.style.objectPosition).toBe("10% 20%");
      if (cancel === "Escape")
        button.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }));
      else focalPointer(button, "pointercancel", 10, 20);
      await flush();
      expect(canvas.view.state.doc).toBe(before);
      expect(undoDepth(canvas.view.state)).toBe(depth + 1);
      expect(picture.style.objectPosition).toBe("75% 85%");
    }
    const authorAttrs = canvas.view.state.doc.firstChild!.attrs;
    for (const guard of ["binding", "source", "readonly"]) {
      const button = await startDrag(10, 20);
      expect(canvas.view.dom.querySelector<HTMLImageElement>(".np-media-text__media img")!.style.objectPosition).toBe("10% 20%");
      if (guard === "readonly") {
        canvas.view.setProps({ editable: () => false });
        store.notify();
      } else {
        const tr = canvas.view.state.tr.setNodeMarkup(0, undefined, {
          ...authorAttrs,
          ...(guard === "binding"
            ? { [BINDINGS_ATTR]: { focalPoint: { source: "test/focal" } } }
            : { mediaUrl: "/new-author.png", focalPoint: { x: 0.35, y: 0.45 } }),
        });
        canvas.view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, 0)));
      }
      show();
      await flush();
      const current = canvas.view.state.doc;
      const currentDepth = undoDepth(canvas.view.state);
      focalPointer(button, "pointerup", 90, 90);
      await flush();
      expect(canvas.view.state.doc).toBe(current);
      expect(undoDepth(canvas.view.state)).toBe(currentDepth);
      expect(canvas.view.dom.querySelector<HTMLImageElement>(".np-media-text__media img")!.style.objectPosition).toBe(guard === "source" ? "35% 45%" : "75% 85%");
      canvas.view.setProps({ editable: () => true });
      const tr = canvas.view.state.tr.setNodeMarkup(0, undefined, authorAttrs);
      canvas.view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, 0)));
      show();
      await flush();
    }
    const options = () =>
      ui.querySelector<HTMLButtonElement>(`button[aria-label="${__("GallerySettings.Options")}"]`)!;
    const menu = (label: string) =>
      [
        ...document.querySelectorAll<HTMLButtonElement>(
          '[role="menuitem"], [role="menuitemcheckbox"]',
        ),
      ].find((item) => item.textContent?.startsWith(label))!;
    const open = async () => {
      options().click();
      await flush();
    };
    await open();
    expect(menu(__("Common.AlternativeText")).getAttribute("aria-checked")).toBe("true");
    expect(menu(__("Common.AlternativeText")).getAttribute("aria-disabled")).toBe("true");
    expect(menu(__("Common.AlternativeText")).disabled).toBe(false);
    menu(__("MediaText.Width")).click();
    await flush();
    show();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.mediaWidth).toBe(50);
    expect(document.activeElement).toBe(options());
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    show();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.mediaWidth).toBe(68);
    expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    show();
    await flush();
    const beforeReset = canvas.view.state.doc;
    const resetDepth = undoDepth(canvas.view.state);
    await open();
    menu(__("GallerySettings.ResetAll")).click();
    await flush();
    show();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
      mediaWidth: 50,
      isStackedOnMobile: true,
      imageFill: false,
      focalPoint: null,
      mediaAlt: "",
      mediaSizeSlug: "full",
      mediaUrl: mediaInfo(31).url,
    });
    expect(undoDepth(canvas.view.state)).toBe(resetDepth + 1);
    expect(canvas.view.state.doc.firstChild!.textContent).toBe("保留正文");
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    show();
    await flush();
    expect(canvas.view.state.doc.eq(beforeReset)).toBe(true);
    expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    show();
    await flush();
    // 绑定字段使整体重置不可接受，不能先重置其它字段。
    const mutate = (patch: Record<string, unknown>) => {
      const tr = canvas.view.state.tr.setNodeMarkup(0, undefined, {
        ...canvas.view.state.doc.firstChild!.attrs,
        ...patch,
      });
      canvas.view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, 0)));
    };
    mutate({ mediaWidth: 65, [BINDINGS_ATTR]: { mediaAlt: { source: "test/alt" } } });
    show();
    await flush();
    await open();
    expect(menu(__("GallerySettings.ResetAll")).disabled).toBe(true);
    options().click();
    await flush();
    mutate({ [BINDINGS_ATTR]: null, mediaType: "video" });
    show();
    await flush();
    await open();
    expect(menu(__("MediaText.Fill"))).toBeUndefined();
    expect(menu(__("Cover.Resolution"))).toBeUndefined();
    expect(menu(__("Common.AlternativeText"))).toBeUndefined();
    options().click();
    await flush();
    mutate({ mediaType: "image", useFeaturedImage: true });
    show();
    await flush();
    await open();
    expect(menu(__("MediaText.Fill"))).toBeDefined();
    expect(menu(__("Cover.Resolution"))).toBeUndefined();
    expect(menu(__("Common.AlternativeText"))).toBeUndefined();
    options().click();
    await flush();
    canvas.view.setProps({ editable: () => false });
    show();
    await flush();
    expect(input("-fill").disabled).toBe(true);
    expect(ui.querySelector<HTMLInputElement>('input[type="range"]')!.disabled).toBe(true);
    await open();
    expect(menu(__("MediaText.Width")).getAttribute("aria-disabled")).toBe("true");
    options().click(); await flush();
    canvas.view.setProps({ editable: () => true });
    mutate({ useFeaturedImage: false, imageFill: true }); show(); await flush();
    const beforeUnmount = canvas.view.state.doc;
    const unmountedButton = await startDrag(15, 25);
    expect(canvas.view.dom.querySelector<HTMLImageElement>(".np-media-text__media img")!.style.objectPosition).toBe("15% 25%");
    render(null, ui); await flush();
    focalPointer(unmountedButton, "pointerup", 95, 95); await flush();
    expect(canvas.view.state.doc).toBe(beforeUnmount);
    expect(canvas.view.dom.querySelector<HTMLImageElement>(".np-media-text__media img")!.style.objectPosition).toBe("50% 50%");

  } finally {
    canvas.destroy();
  }
});

it.each([
  { region: false, targetKey: "ImageLink.OpenInNewWindow" },
  { region: true, targetKey: "WpLinkPopover.OpenInNewTab" },
])("站点标题链接、样式分栏与副标题检查器（区域=$region）", async ({ region, targetKey }) => {
  const { canvas, store, ui } = setup(
    {
      v: 1,
      blocks: [
        { id: "title", type: "core/site-title" },
        { id: "tagline", type: "core/site-tagline" },
      ],
    },
    (canvas) =>
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
      ),
  );
  const show = () =>
    render(<BlockPanel store={store} announce={() => {}} variant="sidebar" region={region} />, ui);
  const tabs = () => [...ui.querySelectorAll<HTMLButtonElement>('.npe-cover-tabs [role="tab"]')];
  const toggle = (key: string) => {
    const label = [...ui.querySelectorAll("label")].find((label) => label.textContent === __(key))!;
    return (document.getElementById(label.htmlFor) ??
      label.querySelector("input")) as HTMLInputElement;
  };
  try {
    show();
    await flush();
    expect(tabs().map((tab) => tab.textContent)).toEqual(
      region ? [__("Cover.Settings"), __("Cover.Styles")] : [],
    );
    if (region) {
      expect(tabs()[0]!.getAttribute("aria-selected")).toBe("true");
      expect(ui.querySelector(".npe-typography")).toBeNull();
      expect(ui.textContent).toContain(__("QueryPanel.Advanced"));
      tabs()[1]!.click();
      await flush();
      expect(ui.querySelector(".npe-typography")).not.toBeNull();
      expect(ui.textContent).not.toContain(__("QueryPanel.Advanced"));
      expect(ui.textContent).not.toContain(__("SiteIdentity.LinkToHome"));
      tabs()[0]!.click();
      await flush();
    }
    expect(toggle("SiteIdentity.LinkToHome").checked).toBe(true);
    toggle(targetKey).click();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.linkTarget).toBe("_blank");
    toggle("SiteIdentity.LinkToHome").click();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.isLink).toBe(false);
    expect(ui.textContent).not.toContain(__(targetKey));
    expect(canvas.view.dom.querySelector("h1 a")).toBeNull();
    if (region) {
      tabs()[1]!.click();
      await flush();
    }
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 1)),
    );
    await flush();
    expect(tabs()).toHaveLength(0);
    expect(ui.textContent).not.toContain(__("SiteIdentity.LinkToHome"));
    if (region) {
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
      );
      await flush();
      expect(tabs()[0]!.getAttribute("aria-selected")).toBe("true");
      expect(toggle("SiteIdentity.LinkToHome").checked).toBe(false);
    }
    expect(canvas.getTree().blocks.every((block) => !block.attrs?.text)).toBe(true);
  } finally {
    render(null, ui);
    canvas.destroy();
  }
});

it("关闭导航浮层在画布编辑富文本，三模式往返保留标签并逐步撤销，图标使用无格式的可访问名称", async () => {
  const { canvas, store, ui } = setup(
    {
      v: 1,
      blocks: [
        {
          id: "close",
          type: "core/navigation-overlay-close",
          attrs: {
            displayMode: "both",
            text: "<strong>自定</strong>关闭",
          },
        },
      ],
    },
    (c) => c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
  );
  render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
  const button = () =>
    canvas.view.dom.querySelector<HTMLButtonElement>("button.np-navigation__custom-close")!;
  const label = () => button().querySelector<HTMLElement>(".np-navigation__custom-close-text")!;
  const radio = (mode: string) =>
    ui.querySelector<HTMLButtonElement>(`[role="radio"][data-value="${mode}"]`)!;
  const change = async (mode: string) => {
    radio(mode).click();
    await flush();
  };
  const treeText = () => canvas.getTree().blocks[0]!.attrs!.text;
  expect(button().type).toBe("button");
  expect(label().querySelector("strong")?.textContent).toBe("自定");
  expect(button().hasAttribute("aria-label")).toBe(false);
  expect(label().hidden).toBe(false);
  expect(ui.textContent).toContain(__("Navigation.OverlayCloseDisplay"));
  expect([...ui.querySelectorAll("[role='radio']")].map((element) => element.textContent)).toEqual([
    __("GalleryLink.Icon"),
    __("Elements.Text"),
    __("GalleryLink.Both"),
  ]);
  expect(ui.querySelector("select")).toBeNull();
  expect(ui.querySelector("#npe-close-text")).toBeNull();
  await change("text");
  expect(button().querySelector("svg")!.style.display).toBe("none");
  await change("icon");
  expect(label().hidden).toBe(true);
  expect(button().getAttribute("aria-label")).toBe("自定关闭");
  expect(treeText()).toBe("<strong>自定</strong>关闭");
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  await flush();
  expect(label().hidden).toBe(false);
  expect(canvas.view.state.doc.firstChild!.attrs.displayMode).toBe("text");
  await change("both");
  expect(label().querySelector("strong")?.textContent).toBe("自定");
  expect(button().querySelector("svg")!.style.display).toBe("");
  // PM 内容就是原生文字编辑区，浏览器输入触发的 DOM 变化会写回区块树。
  label().textContent = "保留文字";
  await flush();
  expect(treeText()).toContain("保留文字");
  const edited = treeText();
  await change("icon");
  expect(button().getAttribute("aria-label")).toBe("保留文字");
  await change("text");
  expect(label().textContent).toBe("保留文字");
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  await flush();
  expect(canvas.view.state.doc.firstChild!.attrs.displayMode).toBe("icon");
  expect(treeText()).toBe(edited);
  canvas.view.setProps({ editable: () => false });
  store.notify();
  await flush();
  expect(radio("text").closest("fieldset")!.disabled).toBe(true);
  await change("text");
  expect(canvas.view.state.doc.firstChild!.attrs.displayMode).toBe("icon");
  canvas.destroy();
});

it("关闭浮层未输入文字时显示关闭占位，切换模式不写入默认标签", async () => {
  const { canvas, store, ui } = setup(
    { v: 1, blocks: [{ id: "close", type: "core/navigation-overlay-close" }] },
    (c) => c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
  );
  render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
  const button = canvas.view.dom.querySelector<HTMLButtonElement>(
    "button.np-navigation__custom-close",
  )!;
  expect(button.getAttribute("aria-label")).toBe(__("Common.Close"));
  ui.querySelector<HTMLButtonElement>("[role='radio'][data-value='text']")!.click();
  await flush();
  expect(button.hasAttribute("aria-label")).toBe(false);
  expect(button.querySelector<HTMLElement>("[data-placeholder]")!.dataset.placeholder).toBe(
    __("Common.Close"),
  );
  expect(canvas.getTree().blocks[0]!.attrs?.text || "").toBe("");
  canvas.destroy();
});

it("日期面板保留旧格式，按来源转换三种变体并单步撤销，日期绑定不被格式和链接改写", async () => {
  const dateDefinition: BlockDefinition = {
    name: "core/post-date",
    title: "日期",
    category: "theme",
    icon: "calendar",
    attributes: {
      datetime: { type: "string", default: null, bindable: true },
      wpDateFormat: { type: "string", default: null },
      format: { type: "string", default: null },
      displayType: { type: "enum", values: ["date", "modified"], default: "date" },
      isLink: { type: "boolean", default: false, bindable: true },
    },
    content: { kind: "none" },
    supports: { className: true },
  };
  const { canvas, store, ui } = setup(
    {
      v: 1,
      blocks: [
        {
          id: "date",
          type: "core/post-date",
          attrs: { format: "yyyy/MM/dd", displayType: "modified", className: "keep" },
          bindings: { other: { source: "test/keep" } },
        },
      ],
    },
    (c) => c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
    nullMediaService,
    null,
    [...definitions, dateDefinition],
  );
  render(
    <BlockPanel
      variant="sidebar"
      store={store}
      announce={() => {}}
      site={{ dateFormat: "yyyy-MM-dd", timeZone: "Asia/Shanghai" }}
    />,
    ui,
  );
  const current = () => canvas.view.state.doc.firstChild!;
  const input = (suffix: string) => ui.querySelector<HTMLInputElement>(`#npe-date-${suffix}`)!;
  const click = async (element: HTMLElement) => {
    element.click();
    await flush();
  };
  const transform = async (index: number) => {
    await click(ui.querySelector<HTMLButtonElement>(".npe-post-date-transform button")!);
    await click(
      ui.querySelectorAll<HTMLButtonElement>('.npe-post-date-transform [role="menuitemradio"]')[
        index
      ]!,
    );
  };
  expect(postDateVariation(current())).toBe("modified");
  expect(input("date-custom").value).toBe("yyyy/MM/dd");
  expect(ui.querySelectorAll("#npe-date-displayType")).toHaveLength(0);
  await click(input("date-link"));
  expect(current().attrs.format).toBe("yyyy/MM/dd");
  expect(current().attrs.wpDateFormat).toBeNull();
  await transform(1);
  expect(current().attrs[BINDINGS_ATTR]).toEqual({
    other: { source: "test/keep" },
    datetime: { source: "core/content", args: { key: "date" } },
  });
  const published = current().attrs;
  await transform(2);
  expect(postDateVariation(current())).toBe("modified");
  expect(current().attrs.className).toBe("keep wp-block-post-date__modified-date");
  undo(canvas.view.state, canvas.view.dispatch);
  await flush();
  expect(current().attrs).toEqual(published);
  const formatSelect = ui.querySelector<HTMLSelectElement>("#npe-date-date-format")!;
  formatSelect.value = "Y-n-j H:i";
  formatSelect.dispatchEvent(new Event("change", { bubbles: true }));
  await flush();
  expect(current().attrs.format).toBeNull();
  expect(current().attrs.wpDateFormat).toBe("Y-n-j H:i");
  expect(current().attrs.datetime).toBeNull();
  expect(current().attrs[BINDINGS_ATTR]).toEqual(published[BINDINGS_ATTR]);
  await click(input("date-default"));
  expect(input("date-default").checked).toBe(true);
  await click(input("date-default"));
  expect(current().attrs.wpDateFormat).toBe("Y-m-d");
  await transform(0);
  expect(Number.isFinite(Date.parse(current().attrs.datetime))).toBe(true);
  expect(current().attrs[BINDINGS_ATTR]).toEqual({ other: { source: "test/keep" } });
  expect(current().attrs.className).toBe("keep");
  const custom = current().attrs.datetime;
  canvas.view.dispatch(
    canvas.view.state.tr.setNodeMarkup(0, undefined, {
      ...current().attrs,
      [EXTRA_ATTRS]: {
        wpBindingDeclarations: {
          datetime: { source: "test/date" },
          title: { source: "test/title" },
        },
      },
    }),
  );
  await flush();
  await transform(1);
  expect(current().attrs[EXTRA_ATTRS]).toEqual({
    wpBindingDeclarations: { title: { source: "test/title" } },
  });
  expect(custom).toBeTruthy();
  canvas.view.setProps({ editable: () => false });
  store.notify();
  await flush();
  expect(input("date-default").disabled).toBe(true);
  expect(ui.querySelector<HTMLButtonElement>(".npe-post-date-transform button")!.disabled).toBe(
    true,
  );
  const example = postDateExample(new Date("2026-08-03T00:00:00Z"));
  expect(example.getMonth()).toBe(3);
  expect(example.getDate()).toBe(20);
  expect(
    postDatePresetLabel(
      "Y-n-j H:i",
      new Date("2026-11-03T16:05:00Z"),
      { dateFormat: "yyyy-MM-dd", timeZone: "Asia/Shanghai" },
      "zh-CN",
    ),
  ).toBe("2026-11-4 00:05");
  expect(postDateWpFormat("yyyy年MM月dd日")).toBe("Y年m月d日");
});

it("网格直接子项按实际列数编辑两轴并单步撤销，组合重置保留身份、绑定和结构锁", async () => {
  const { canvas, store, ui } = setup(
    {
      v: 1,
      blocks: [
        {
          id: "grid",
          type: "core/group",
          attrs: { layout: { type: "grid", columnCount: 3 } },
          children: [
            {
              id: "child",
              type: "core/paragraph",
              attrs: { text: "原正文", className: "keep", lock: { move: true, remove: true } },
            },
            {
              id: "nested",
              type: "core/group",
              children: [{ id: "deep", type: "core/paragraph", attrs: { text: "深层" } }],
            },
          ],
        },
      ],
    },
    (canvas) =>
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 1)),
      ),
    nullMediaService,
    null,
    definitions.map((definition) =>
      definition.name === "core/group"
        ? { ...definition, supports: { ...definition.supports, layout: true } }
        : definition,
    ),
  );
  const { view } = canvas;
  render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
  await flush();
  const child = () => view.state.doc.firstChild!.firstChild!;
  const column = () => ui.querySelector<HTMLInputElement>('input[id$="-columnSpan"]')!;
  const row = () => ui.querySelector<HTMLInputElement>('input[id$="-rowSpan"]')!;
  const change = async (field: HTMLInputElement, value: string) => {
    field.value = value;
    field.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
  };
  expect(column().min).toBe("1");
  expect(column().max).toBe("3");
  expect(row().max).toBe("");
  expect(column().value).toBe("1");
  const original = child().attrs;
  await change(column(), "2");
  await change(row(), "4");
  expect(child().attrs).toEqual({ ...original, gridSpan: { columnSpan: 2, rowSpan: 4 } });
  expect(undoDepth(view.state)).toBe(2);
  undo(view.state, view.dispatch);
  await flush();
  expect(child().attrs.gridSpan).toEqual({ columnSpan: 2 });
  await change(row(), "4");
  const gridElement = view.nodeDOM(0) as HTMLElement;
  const getComputed = window.getComputedStyle.bind(window);
  vi.spyOn(window, "getComputedStyle").mockImplementation((element, pseudo) => {
    const computed = getComputed(element, pseudo);
    return element === gridElement
      ? new Proxy(computed, {
          get: (target, key) =>
            key === "gridTemplateColumns" ? "220px 220px" : Reflect.get(target, key),
        })
      : computed;
  });
  window.dispatchEvent(new Event("resize"));
  await flush();
  await vi.waitFor(() => expect(column().max).toBe("2"));
  await change(column(), "3");
  expect(child().attrs.gridSpan).toEqual({ columnSpan: 2, rowSpan: 4 });
  const button = (label: string) =>
    document.querySelector<HTMLButtonElement>(`button[aria-label="${label}"]`)!;
  button(__("DimensionsPanel.DimensionsOptions")).click();
  await flush();
  button(sprintf(__("DimensionsPanel.Reset"), __("DimensionsPanel.GridSpan"))).click();
  await flush();
  expect(child().attrs).toEqual({ ...original, gridSpan: null });
  undo(view.state, view.dispatch);
  await flush();
  expect(child().attrs.gridSpan).toEqual({ columnSpan: 2, rowSpan: 4 });
  button(__("DimensionsPanel.DimensionsOptions")).click();
  await flush();
  await change(column(), "");
  expect(child().attrs.gridSpan).toEqual({ rowSpan: 4 });
  await change(row(), "");
  expect(child().attrs.gridSpan).toBeNull();
  view.dispatch(
    view.state.tr.setNodeMarkup(1, undefined, {
      ...child().attrs,
      [BINDINGS_ATTR]: { gridSpan: { source: "test/source", args: {} } },
    }),
  );
  await flush();
  expect(column().disabled).toBe(true);
  await change(column(), "2");
  expect(child().attrs.gridSpan).toBeNull();
  view.setProps({ editable: () => false });
  store.notify();
  await flush();
  expect(row().disabled).toBe(true);
  view.setProps({ editable: () => true });
  const parent = view.state.doc.firstChild!;
  view.dispatch(
    view.state.tr.setNodeMarkup(0, undefined, { ...parent.attrs, layout: { type: "flex" } }),
  );
  await flush();
  expect(column()).toBeNull();
  view.dispatch(
    view.state.tr.setNodeMarkup(0, undefined, { ...parent.attrs, layout: { type: "grid" } }),
  );
  const nestedPos = 1 + child().nodeSize;
  view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, nestedPos + 1)));
  await flush();
  expect(column()).toBeNull();
  expect(view.state.doc.firstChild!.firstChild!.attrs.id).toBe("child");
  expect(view.state.doc.firstChild!.firstChild!.attrs.lock).toEqual({ move: true, remove: true });
  canvas.destroy();
});

describe("检查器 · 区块标签", () => {
  it("图片宽高按原生场景与逐字负值合并历史，等待和段落选择保留整组，全部重置独立撤销", async () => {
    let now = 10_000;
    vi.spyOn(Date, "now").mockImplementation(() => now);
    const { canvas, ui } = setup({
      v: 1,
      blocks: [
        { id: "image", type: "core/image", attrs: {
          src: "/history.jpg", width: "0px", height: "auto", caption: "保留说明",
          alt: "独立替代文本", link: "/preserved", customMarginTop: "12px",
        } },
        { id: "sibling", type: "core/paragraph", attrs: { text: "保留兄弟段落" } },
        { id: "other-image", type: "core/image", attrs: { src: "/other.jpg" } },
      ],
    }, undefined, nullMediaService, null, definitions, true);
    const { view } = canvas;
    const initial = canvas.getTree();
    const field = (name: string) => ui.querySelector<HTMLInputElement>(`#npe-image-image-${name}`)!;
    const selectImage = async () => {
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
      await flush();
    };
    const input = async (axis: string, value: string) => {
      field(axis).focus();
      field(axis).value = value;
      field(axis).dispatchEvent(new Event("input", { bubbles: true }));
      await flush();
    };
    const tab = async (axis: string) => {
      field(axis).dispatchEvent(new KeyboardEvent("keydown", { key: "Tab", bubbles: true }));
      // jsdom 不执行 Tab 的浏览器默认行为，真实转移焦点以触发 blur。
      field(axis === "width" ? "height" : "width").focus();
      await flush();
    };
    const reset = async (all = false) => {
      ui.querySelector<HTMLButtonElement>(`button[aria-label="${__("DimensionsPanel.DimensionsOptions")}"]`)!.click();
      await flush();
      if (all) {
        [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')]
          .find((item) => item.textContent === __("BindingsPanel.ResetAll"))!.click();
      } else {
        document.querySelector<HTMLButtonElement>(`button[aria-label="${__("Common.Reset")} ${__("Common.Width")}"]`)!.click();
      }
      await flush();
    };
    const snapshot = () => ({ tree: canvas.getTree(), pm: view.state.doc.toJSON() });
    const expectSnapshot = (expected: ReturnType<typeof snapshot>) => {
      expect(canvas.getTree()).toEqual(expected.tree);
      expect(view.state.doc.toJSON()).toEqual(expected.pm);
    };
    try {
      for (const scenario of [
        { name: "zero-short", width: "0px", height: "auto", action: "zero", gap: 1 },
        { name: "zero-750", width: "0px", height: "auto", action: "zero", gap: 750 },
        { name: "uppercase-750", width: "20PX", height: "auto", action: "uppercase", gap: 750 },
        { name: "negative-short", width: "50%", height: "auto", action: "negative", gap: 1 },
        { name: "negative-750", width: "50%", height: "auto", action: "negative", gap: 750 },
        { name: "negative-typed", width: "50%", height: "auto", action: "negative-typed", gap: 1 },
        { name: "em-reset-all", width: "20em", height: "auto", action: "all", gap: 1 },
        { name: "cross-paragraph", width: "240px", height: "150px", action: "cross", gap: 750 },
        { name: "reset-control", width: "240px", height: "150px", action: "reset", gap: 1 },
      ]) {
        now += 2000;
        canvas.setTree({ ...initial, blocks: initial.blocks.map((block, index) => index ? block : {
          ...block, attrs: { ...block.attrs, width: scenario.width, height: scenario.height },
        }) });
        await selectImage();
        const baseline = snapshot();
        let intermediate: ReturnType<typeof snapshot> | undefined;
        if (scenario.action === "zero") {
          await input("width", "8");
          await tab("width");
          now += scenario.gap;
          await reset();
          expect(view.state.doc.firstChild!.attrs).toMatchObject({ width: null, height: null, scale: "cover" });
        } else if (scenario.action === "uppercase") {
          await input("height", "120");
          await tab("height");
          expect(view.state.doc.firstChild!.attrs.width).toBe("20PX");
          now += scenario.gap;
          field("width").stepUp();
          field("width").dispatchEvent(new Event("input", { bubbles: true }));
          await flush();
          await tab("width");
          expect(view.state.doc.firstChild!.attrs).toMatchObject({ width: "21px", height: "120px", scale: "cover" });
        } else if (scenario.action === "negative-typed") {
          // jsdom 不保留数字输入中的单个负号，模拟 Chromium 此时 value 为空且 badInput 为真。
          const numeric = field("width");
          const badInput = vi.spyOn(numeric.validity, "badInput", "get").mockReturnValue(true);
          try {
            await input("width", "");
            expect(view.state.doc.firstChild!.attrs).toMatchObject({ width: null, height: null });
            expect(field("width").parentElement!.querySelector("select")).toBeNull();
          } finally {
            badInput.mockRestore();
          }
          await input("width", "-2");
          await input("width", "-20");
          expect(view.state.doc.firstChild!.attrs.width).toBe("-20px");
          await tab("width");
          expect(field("width").value).toBe("0");
          expect(view.state.doc.firstChild!.attrs).toMatchObject({ width: "0px", height: null, scale: null });
        } else if (scenario.action === "negative") {
          await input("width", "-20");
          expect(view.state.doc.firstChild!.attrs.width).toBe("-20%");
          now += scenario.gap;
          await tab("width");
          expect(field("width").value).toBe("0");
          expect(view.state.doc.firstChild!.attrs).toMatchObject({ width: "0%", height: null, scale: null });
        } else if (scenario.action === "all") {
          await input("width", "1.25");
          await tab("width");
          expect(view.state.doc.firstChild!.attrs.width).toBe("1.25em");
          intermediate = snapshot();
          await reset(true);
          expect(view.state.doc.firstChild!.attrs).toMatchObject({ width: null, height: null, scale: null });
        } else {
          if (scenario.action === "cross") {
            await input("width", "180");
            await tab("width");
            view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, view.state.doc.firstChild!.nodeSize + 1)));
            view.focus();
            await flush();
            expect(view.state.selection.$from.parent.attrs.id).toBe("sibling");
            expect(ui.querySelector("#npe-image-image-width")).toBeNull();
            now += scenario.gap;
            await selectImage();
          }
          await reset();
          expect(view.state.doc.firstChild!.attrs).toMatchObject({ width: "auto", height: "150px", scale: null });
        }
        const final = snapshot();
        // 整个 PM 文档与区块树同时核验，旁侧属性、说明与兄弟内容不得被历史覆盖。
        expect(final.tree.blocks.slice(1)).toEqual(baseline.tree.blocks.slice(1));
        expect(view.state.doc.firstChild!.textContent).toBe("保留说明");
        expect(view.state.doc.firstChild!.attrs).toMatchObject({ alt: "独立替代文本", link: "/preserved" });
        expect(undo(view.state, view.dispatch), scenario.name).toBe(true);
        await flush();
        if (intermediate) {
          expectSnapshot(intermediate);
          expect(undo(view.state, view.dispatch)).toBe(true);
          await flush();
        }
        expectSnapshot(baseline);
        expect(undo(view.state, view.dispatch), scenario.name).toBe(false);
        expect(redo(view.state, view.dispatch)).toBe(true);
        await flush();
        if (intermediate) {
          expectSnapshot(intermediate);
          expect(redo(view.state, view.dispatch)).toBe(true);
          await flush();
        }
        expectSnapshot(final);
        expect(redo(view.state, view.dispatch)).toBe(false);
        // 单项菜单保持打开，下一组只通过 setTree 重开，关闭菜单避免跨组 UI 状态。
        if (document.querySelector('[role="menu"]')) {
          ui.querySelector<HTMLButtonElement>(`button[aria-label="${__("DimensionsPanel.DimensionsOptions")}"]`)!.click();
          await flush();
        }
      }
    } finally {
      canvas.destroy();
    }
  });

  it("图片同一尺寸菜单管理像素、比例、拉伸、焦点和独立撤销，分辨率保留显示属性且旧控件不能跨块写入", async () => {
    const item: MediaInfo = {
      id: 7,
      url: "/full.jpg",
      mimeType: "image/jpeg",
      title: "图片",
      alt: "",
      fileName: "full.jpg",
      variants: {
        thumbnail: { url: "/thumb.jpg", width: 150, height: 150 },
        medium: { url: "/medium.jpg", width: 300, height: 200 },
        unknown: { url: "/unknown.jpg", width: 500, height: 500 },
      },
    };
    const media = { ...nullMediaService, get: vi.fn(async () => item) };
    const { canvas, ui, store } = setup(
      {
        v: 1,
        blocks: [
          {
            id: "image-a",
            type: "core/image",
            attrs: {
              media: 7,
              src: "/full.jpg",
              width: 123,
              height: 77,
              caption: "保留说明",
              link: "/independent",
              customMarginTop: "12px",
              customMarginBottom: "12px",
              customMarginLeft: "8px",
              customMarginRight: "8px",
            },
          },
          { id: "image-b", type: "core/image", attrs: { src: "/other.jpg" } },
        ],
      },
      (canvas) =>
        canvas.view.dispatch(
          canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
        ),
      media,
      null,
      definitions,
      true,
      media,
    );
    const { view } = canvas;
    const attrs = () => view.state.doc.firstChild!.attrs;
    const field = (name: string) =>
      ui.querySelector<HTMLInputElement>(`#npe-image-a-image-${name}`)!;
    const input = async (name: string, value: string) => {
      field(name).value = value;
      field(name).dispatchEvent(new Event("input", { bubbles: true }));
      await flush();
    };
    const choose = async (name: string, value: string) => {
      const select = field(name) as unknown as HTMLSelectElement;
      select.value = value;
      select.dispatchEvent(new Event("change", { bubbles: true }));
      await flush();
    };
    const button = (label: string) =>
      document.querySelector<HTMLButtonElement>(`button[aria-label="${label}"]`)!;
    const open = async () => {
      button(__("DimensionsPanel.DimensionsOptions")).click();
      await flush();
    };
    try {
      await vi.waitFor(() =>
        expect(ui.querySelector(".npe-image-resolution select")).not.toBeNull(),
      );
      expect(ui.querySelectorAll(".npe-dimensions")).toHaveLength(1);
      for (const axis of ["Vertical", "Horizontal"] as const) {
        const label = `${__(`DimensionsPanel.${axis}`)} ${__("DimensionsPanel.Margin")}`;
        expect(ui.querySelector(`.npe-dimensions input[aria-label="${label}"]`)).not.toBeNull();
      }
      expect(field("width").value).toBe("123");
      expect(field("height").value).toBe("77");
      expect(field("width").min).toBe("0");
      expect(field("width").step).toBe("1");
      expect(field("width").max).toBe("");
      expect(attrs().scale).toBeNull();
      // 原生单位场景：异轴编辑保留作者原文，每次操作独立撤销。
      const initial = canvas.getTree();
      for (const [width, displayed, unit, step] of [
        ["50%", "50", "%", "0.1"],
        ["20em", "20", "em", "0.01"],
        ["-20px", "-20", "px", "1"],
        ["-1%", "-1", "%", "0.1"],
        ["-0", "0", "px", "1"],
        ["20PX", "20", "px", "1"],
        ["2e2px", "200", "px", "1"],
        ["calc(50% - 10px)", "", "px", "1"],
        ["var(--qa-Image-Width, 240px)", "", "px", "1"],
      ]) {
        canvas.setTree({
          ...initial,
          blocks: initial.blocks.map((block, index) => index ? block : {
            ...block, attrs: { ...block.attrs, width, height: "auto" },
          }),
        });
        view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
        await flush();
        const original = canvas.getTree();
        expect(field("width").value).toBe(displayed);
        expect(field("width").step).toBe(step);
        const unitSelect = () => field("width").parentElement!.querySelector("select");
        if (unit !== "px") {
          expect(unitSelect()!.getAttribute("aria-label")).toBe(__("UnitInput.SelectUnit"));
          expect([...unitSelect()!.options].map((option) => option.value)).toEqual([unit, "px"]);
          // 数字控件的原生步进产生 input 事件；保留当前单位而非把数字误当 px。
          if (Number(displayed) >= 0) {
            field("width").stepUp();
            field("width").dispatchEvent(new Event("input", { bubbles: true }));
            await flush();
            expect(attrs()).toMatchObject({ width: `${Number(displayed) + Number(step)}${unit}`, height: null });
            expect(undo(view.state, view.dispatch)).toBe(true);
            await flush();
            expect(canvas.getTree()).toEqual(original);
          }
          unitSelect()!.value = "px";
          unitSelect()!.dispatchEvent(new Event("change", { bubbles: true }));
          await flush();
          expect(attrs()).toMatchObject({ width: `${displayed}px`, height: null });
          expect(unitSelect()).toBeNull();
          expect(undo(view.state, view.dispatch)).toBe(true);
          await flush();
          expect(canvas.getTree()).toEqual(original);
        } else {
          expect(unitSelect()).toBeNull();
          if (width === "20PX" || width === "2e2px") {
            // 原生 ArrowUp 步进会触发 input，同轴编辑才规范化单位与科学记数。
            field("width").stepUp();
            field("width").dispatchEvent(new Event("input", { bubbles: true }));
            await flush();
            expect(field("width").value).toBe(String(Number(displayed) + 1));
            expect(attrs().width).toBe(`${Number(displayed) + 1}px`);
            expect(undo(view.state, view.dispatch)).toBe(true);
            await flush();
            expect(canvas.getTree()).toEqual(original);
          }
        }
        await input("height", "120");
        expect(attrs()).toMatchObject({ width, height: "120px", scale: "cover" });
        expect(undo(view.state, view.dispatch)).toBe(true);
        await flush();
        expect(canvas.getTree()).toEqual(original);
        await input("width", "180");
        expect(attrs()).toMatchObject({ width: `180${unit}`, height: null, scale: null });
        expect(undo(view.state, view.dispatch)).toBe(true);
        await flush();
        expect(canvas.getTree()).toEqual(original);
        if (!button(`${__("Common.Reset")} ${__("Common.Width")}`)) await open();
        button(`${__("Common.Reset")} ${__("Common.Width")}`).click();
        await flush();
        expect(attrs()).toMatchObject({ width: null, height: null, scale: "cover" });
        expect(undo(view.state, view.dispatch)).toBe(true);
        await flush();
        expect(canvas.getTree()).toEqual(original);
        // 逐项重置菜单保持打开。
        [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')]
          .find((item) => item.textContent === __("BindingsPanel.ResetAll"))!.click();
        await flush();
        expect(attrs()).toMatchObject({ width: null, height: null, scale: null });
        expect(undo(view.state, view.dispatch)).toBe(true);
        await flush();
        expect(canvas.getTree()).toEqual(original);
        if (document.querySelector('[role="menu"]')) await open();
      }
      // 输入态保留负值；真实失焦才归零，撤销恢复作者数据及所有旁侧属性。
      for (const [width, unit] of [["50%", "%"], ["20em", "em"], ["20px", "px"]]) {
        canvas.setTree({
          ...initial,
          blocks: initial.blocks.map((block, index) => index ? block : {
            ...block, attrs: { ...block.attrs, width, height: "auto" },
          }),
        });
        view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
        await flush();
        const original = canvas.getTree();
        field("width").focus();
        await input("width", "-20");
        expect(field("width").value).toBe("-20");
        expect(attrs()).toMatchObject({ width: `-20${unit}`, height: null });
        field("width").blur();
        await flush();
        expect(field("width").value).toBe("0");
        expect(attrs().width).toBe(`0${unit}`);
        // 原生 ArrowDown 在最小值处停住，不能再次产生负值。
        field("width").stepDown();
        field("width").dispatchEvent(new Event("input", { bubbles: true }));
        await flush();
        expect(field("width").value).toBe("0");
        expect(attrs().width).toBe(`0${unit}`);
        expect(undo(view.state, view.dispatch)).toBe(true);
        await flush();
        expect(canvas.getTree()).toEqual(original);
        await input("width", "2.5");
        expect(field("width").value).toBe("2.5");
        expect(attrs().width).toBe(`2.5${unit}`);
        const decimal = canvas.getTree();
        view.dispatch(closeHistory(view.state.tr));
        await input("width", "");
        expect(field("width").value).toBe("");
        expect(attrs()).toMatchObject({ width: null, height: null });
        expect(undo(view.state, view.dispatch)).toBe(true);
        await flush();
        expect(canvas.getTree()).toEqual(decimal);
        expect(undo(view.state, view.dispatch)).toBe(true);
        await flush();
        expect(canvas.getTree()).toEqual(original);
      }
      canvas.setTree(initial);
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
      await flush();
      await input("width", "0");
      expect(field("width").value).toBe("0");
      await input("width", "123");
      await choose("ratio", "1");
      expect(attrs()).toMatchObject({
        width: "123px",
        height: null,
        aspectRatio: "1",
        scale: "cover",
      });
      const preservedDimensions = { width: attrs().width, height: attrs().height };
      for (const align of ["wide", "full"]) {
        view.dispatch(view.state.tr.setNodeMarkup(0, undefined, { ...attrs(), align }));
        await flush();
        expect(field("width")).toBeNull();
        expect(field("height")).toBeNull();
        expect(field("ratio")).not.toBeNull();
        expect(ui.querySelector(".npe-image-dimensions__scale")).not.toBeNull();
        await open();
        const menuItems = [
          ...document.querySelectorAll<HTMLElement>('[role="menuitem"], [role="menuitemcheckbox"]'),
        ];
        expect(menuItems.some((item) => item.textContent?.trim() === __("Common.Width"))).toBe(
          false,
        );
        expect(menuItems.some((item) => item.textContent?.trim() === __("Spacer.Height"))).toBe(
          false,
        );
        await open();
        expect(attrs()).toMatchObject(preservedDimensions);
      }
      view.dispatch(view.state.tr.setNodeMarkup(0, undefined, { ...attrs(), align: null }));
      await flush();
      expect(field("width").value).toBe("123");
      const contain = [
        ...ui.querySelectorAll<HTMLButtonElement>(".npe-image-dimensions__scale button"),
      ][1]!;
      contain.click();
      await flush();
      expect(attrs().scale).toBe("contain");
      const x = ui.querySelector<HTMLInputElement>(
        '.npe-focal-point__coordinates input[id$="-focal-x"]',
      )!;
      const y = ui.querySelector<HTMLInputElement>(
        '.npe-focal-point__coordinates input[id$="-focal-y"]',
      )!;
      x.value = "25";
      x.dispatchEvent(new Event("input", { bubbles: true }));
      await flush();
      expect(attrs().focalPoint).toEqual({ x: 0.25, y: 0.5 });
      const focal = ui.querySelector<HTMLButtonElement>(".npe-focal-point")!;
      focal.setPointerCapture = vi.fn();
      focal.releasePointerCapture = vi.fn();
      focal.hasPointerCapture = () => true;
      vi.spyOn(focal, "getBoundingClientRect").mockReturnValue(new DOMRect(0, 0, 200, 100));
      const picture = () =>
        (view.nodeDOM(0) as HTMLElement).querySelector<HTMLImageElement>(".npe-image__body img")!;
      const pointer = (type: string, clientX: number, clientY: number, shiftKey = false) =>
        act(() => focalPointer(focal, type, clientX, clientY, shiftKey));
      const beforeDrag = view.state.doc;
      const depth = undoDepth(view.state);
      const dispatch = vi.spyOn(view, "dispatch");
      await pointer("pointerdown", 50, 25);
      expect(focal.setPointerCapture).toHaveBeenCalledWith(7);
      expect(ui.querySelector(".npe-focal-point")).toBe(focal);
      expect(picture().style.objectPosition).toBe("25% 25%");
      await pointer("pointermove", 151, 67, true);
      expect(picture().style.objectPosition).toBe("80% 70%");
      expect([x.value, y.value]).toEqual(["80", "70"]);
      await pointer("pointermove", 147, 86);
      expect(picture().style.objectPosition).toBe("74% 86%");
      expect([x.value, y.value]).toEqual(["74", "86"]);
      expect(view.state.doc).toBe(beforeDrag);
      expect(undoDepth(view.state)).toBe(depth);
      expect(dispatch.mock.calls.filter(([tr]) => tr.docChanged)).toHaveLength(0);
      await pointer("pointerup", 147, 86);
      expect(focal.releasePointerCapture).toHaveBeenCalledWith(7);
      expect(attrs().focalPoint).toEqual({ x: 0.74, y: 0.86 });
      expect(picture().style.objectPosition).toBe("74% 86%");
      expect(view.state.doc.firstChild!.textContent).toBe("保留说明");
      expect(undoDepth(view.state)).toBe(depth + 1);
      expect(dispatch.mock.calls.filter(([tr]) => tr.docChanged)).toHaveLength(1);
      dispatch.mockRestore();
      expect(undo(view.state, view.dispatch)).toBe(true);
      await flush();
      expect(view.state.doc.eq(beforeDrag)).toBe(true);
      expect(picture().style.objectPosition).toBe("25% 50%");
      expect(redo(view.state, view.dispatch)).toBe(true);
      await flush();
      const beforeCancel = view.state.doc;
      await pointer("pointerdown", 80, 50);
      expect(picture().style.objectPosition).toBe("40% 50%");
      await pointer("lostpointercapture", 80, 50);
      await pointer("pointerup", 150, 75);
      expect(view.state.doc).toBe(beforeCancel);
      expect(undoDepth(view.state)).toBe(depth + 1);
      expect(picture().style.objectPosition).toBe("74% 86%");
      focal.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowLeft", bubbles: true }));
      await flush();
      expect(attrs().focalPoint).toEqual({ x: 0.73, y: 0.86 });
      focal.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", shiftKey: true, bubbles: true }));
      await flush();
      expect(attrs().focalPoint).toEqual({ x: 0.73, y: 0.96 });
      const beforeHeightAndReset = canvas.getTree();
      await input("height", "77");
      expect(attrs().aspectRatio).toBeNull();
      await open();
      button(`${__("Common.Reset")} ${__("Common.Width")}`).click();
      await flush();
      expect(attrs().width).toBe("auto");
      expect(attrs().height).toBe("77px");
      undo(view.state, view.dispatch);
      await flush();
      expect(canvas.getTree()).toEqual(beforeHeightAndReset);
      await open();
      const resolution = ui.querySelector<HTMLSelectElement>(".npe-image-resolution select")!;
      expect([...resolution.options].map((option) => option.value)).toEqual([
        "thumbnail",
        "medium",
        "full",
      ]);
      const before = { ...attrs() };
      resolution.value = "medium";
      resolution.dispatchEvent(new Event("change", { bubbles: true }));
      await flush();
      expect(attrs()).toEqual({ ...before, src: "/medium.jpg", size: "medium" });
      await open();
      [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')]
        .find((item) => item.textContent === __("BindingsPanel.ResetAll"))!
        .click();
      await flush();
      expect(attrs()).toMatchObject({
        width: null,
        height: null,
        aspectRatio: null,
        scale: null,
        focalPoint: null,
        src: "/medium.jpg",
        size: "medium",
        link: "/independent",
        customMarginTop: null,
        customMarginBottom: null,
        customMarginLeft: null,
        customMarginRight: null,
      });
      expect(view.state.doc.firstChild!.textContent).toBe("保留说明");
      undo(view.state, view.dispatch);
      await flush();
      expect(attrs()).toEqual({ ...before, src: "/medium.jpg", size: "medium" });
      await open();
      const stale = field("width");
      view.dispatch(
        view.state.tr.setSelection(
          NodeSelection.create(view.state.doc, view.state.doc.firstChild!.nodeSize),
        ),
      );
      stale.value = "999";
      stale.dispatchEvent(new Event("input", { bubbles: true }));
      await flush();
      expect(view.state.doc.lastChild!.attrs.width).toBeNull();
      view.setProps({ editable: () => false });
      store.notify();
      await flush();
      expect(ui.querySelector<HTMLInputElement>("#npe-image-b-image-width")!.disabled).toBe(true);
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
      await flush();
      expect(ui.querySelector("input#npe-image-a-link")).not.toBeNull();
      render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, ui);
      await flush();
      const tabs = () => [
        ...ui.querySelectorAll<HTMLButtonElement>('.npe-cover-tabs [role="tab"]'),
      ];
      const selected = () => tabs().find((tab) => tab.getAttribute("aria-selected") === "true")!;
      const checkTab = (name: string) => {
        expect(selected().id).toBe(`npe-image-a-image-tab-${name}`);
        expect(tabs().filter((tab) => tab.tabIndex === 0)).toEqual([selected()]);
        for (const tab of tabs()) {
          const panel = document.getElementById(tab.getAttribute("aria-controls")!)!;
          expect(panel.getAttribute("aria-labelledby")).toBe(tab.id);
          expect(panel.hidden).toBe(tab !== selected());
        }
      };
      const key = async (name: string) => {
        selected().dispatchEvent(new KeyboardEvent("keydown", { key: name, bubbles: true }));
        await flush();
        expect(document.activeElement).toBe(selected());
      };
      expect(tabs().map((tab) => tab.textContent)).toEqual([
        __("CommandPalette.Content"),
        __("Cover.Settings"),
        __("Cover.Styles"),
      ]);
      const icon = document.createElement("div");
      for (const [index, name] of ["page", "cog", "styles"].entries()) {
        render(<WpIcon name={name} />, icon);
        expect(tabs()[index]!.querySelector("svg")!.outerHTML).toBe(
          icon.querySelector("svg")!.outerHTML,
        );
      }
      render(null, icon);
      checkTab("content");
      expect(ui.querySelector(".npe-image-media")).not.toBeNull();
      expect(ui.querySelector(".npe-image-resolution")).toBeNull();
      expect(ui.querySelector(".npe-dimensions")).toBeNull();
      expect(ui.textContent).not.toContain(__("QueryPanel.Advanced"));
      await key("ArrowRight");
      checkTab("settings");
      await vi.waitFor(() => expect(ui.querySelector(".npe-image-resolution")).not.toBeNull());
      expect(ui.querySelector(".npe-image-media:not(.npe-image-resolution)")).toBeNull();
      expect(ui.querySelector("input#npe-image-a-link")).toBeNull();
      expect(
        [...ui.querySelectorAll("details > summary")].some(
          (summary) =>
            summary.textContent === definitions.find((d) => d.name === "core/image")!.title,
        ),
      ).toBe(false);
      expect(ui.textContent).toContain(__("QueryPanel.Advanced"));
      await key("ArrowRight");
      checkTab("styles");
      expect(ui.querySelector(".npe-image-resolution")).toBeNull();
      expect(ui.querySelector(".npe-image-media:not(.npe-image-resolution)")).toBeNull();
      expect(ui.querySelectorAll(".npe-dimensions")).toHaveLength(1);
      expect(field("width").disabled).toBe(true);
      await key("ArrowRight");
      checkTab("content");
      await key("ArrowLeft");
      checkTab("styles");
      await key("Home");
      checkTab("content");
      await key("End");
      checkTab("styles");
      ui.dir = "rtl";
      await key("ArrowLeft");
      checkTab("content");
      await key("ArrowRight");
      checkTab("styles");
      for (const tab of tabs()) tab.style.direction = "ltr";
      await key("ArrowLeft");
      checkTab("settings");
      for (const tab of tabs()) tab.style.removeProperty("direction");
      ui.removeAttribute("dir");
      tabs()[1]!.click();
      await flush();
      checkTab("settings");
      view.dispatch(
        view.state.tr.setSelection(
          NodeSelection.create(view.state.doc, view.state.doc.firstChild!.nodeSize),
        ),
      );
      await flush();
      expect(selected().id).toBe("npe-image-b-image-tab-content");
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
      await flush();
      checkTab("content");
    } finally {
      canvas.destroy();
    }
  });

  it("同站点图片随图库和父布局显示尺寸工具，比例保留隐藏宽高，统一重置可独立撤销且绑定来源不变", async () => {
    const image = (id: string, attrs: Record<string, unknown> = {}) => ({
      id,
      type: "core/image",
      attrs: { src: `/${id}.jpg`, width: "240px", height: "150px", ...attrs },
    });
    const margin = {
      customMarginTop: "12px",
      customMarginBottom: "12px",
      customMarginLeft: "8px",
      customMarginRight: "8px",
    };
    const galleryAttrs = {
      ...margin,
      aspectRatio: "1",
      scale: "contain",
      focalPoint: { x: 0.2, y: 0.7 },
    };
    const { canvas, store, ui } = setup(
      {
        v: 1,
        blocks: [
          ...[true, false].map((imageCrop) => ({
            id: imageCrop ? "crop" : "free",
            type: "core/gallery",
            attrs: { imageCrop },
            children: [image(imageCrop ? "crop-image" : "free-image", galleryAttrs)],
          })),
          {
            id: "flex",
            type: "core/group",
            attrs: { layout: { type: "flex" } },
            children: [
              image("flex-image", margin),
              {
                ...image("bound-image", { ...margin, url: "/legacy-fallback.jpg" }),
                bindings: { src: { source: "test/readonly", args: { key: "picture" } } },
              },
            ],
          },
          {
            id: "grid",
            type: "core/group",
            attrs: { layout: { type: "grid", columnCount: 3 } },
            children: [image("grid-image", margin)],
          },
          {
            id: "flow",
            type: "core/group",
            attrs: { layout: { type: "default" } },
            children: [image("flow-image", galleryAttrs)],
          },
        ],
      },
      undefined,
      nullMediaService,
      null,
      definitions.map((definition) =>
        definition.name === "core/group"
          ? { ...definition, supports: { ...definition.supports, layout: true } }
          : definition,
      ),
    );
    const { view } = canvas;
    const target = (id: string) => findById(view.state.doc, id)!;
    const attrs = (id: string) => target(id).node.attrs;
    const select = async (id: string) => {
      view.dispatch(
        view.state.tr.setSelection(NodeSelection.create(view.state.doc, target(id).pos)),
      );
      render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
      await flush();
      ui.querySelector<HTMLButtonElement>('[id$="-image-tab-styles"]')!.click();
      await flush();
    };
    const field = (name: string) =>
      ui.querySelector<HTMLInputElement | HTMLSelectElement>(`[id$="-image-${name}"]`);
    const button = (label: string) =>
      document.querySelector<HTMLButtonElement>(`button[aria-label="${label}"]`)!;
    const open = async () => {
      button(__("DimensionsPanel.DimensionsOptions")).click();
      await flush();
    };
    const choose = async (value: string) => {
      field("ratio")!.value = value;
      field("ratio")!.dispatchEvent(new Event("change", { bubbles: true }));
      await flush();
    };
    const menu = () => [
      ...document.querySelectorAll<HTMLElement>('[role="menuitem"], [role="menuitemcheckbox"]'),
    ];
    const assertMargin = () => {
      for (const axis of ["Vertical", "Horizontal"]) {
        const label = `${__(`DimensionsPanel.${axis}`)} ${__("DimensionsPanel.Margin")}`;
        expect(ui.querySelector(`.npe-dimensions input[aria-label="${label}"]`)).not.toBeNull();
      }
    };
    const assertHidden = async (gallery: boolean) => {
      expect(field("ratio") === null).toBe(gallery);
      expect(field("width")).toBeNull();
      expect(field("height")).toBeNull();
      expect(ui.querySelector(".npe-image-dimensions__scale")).toBeNull();
      assertMargin();
      await open();
      for (const label of [
        __("Spacer.Height"),
        __("ImageDimensions.Scale"),
        ...(gallery || ui.querySelector(".npe-grid-span") ? [__("Common.Width")] : []),
        ...(gallery ? [__("GallerySettings.AspectRatio")] : []),
      ]) {
        expect(
          menu().some(
            (item) => item.querySelector(".npe-c-menu__text > span")?.textContent === label,
          ),
        ).toBe(false);
      }
      if (!gallery) {
        expect(
          menu().some(
            (item) =>
              item.querySelector(".npe-c-menu__text > span")?.textContent ===
              __("GallerySettings.AspectRatio"),
          ),
        ).toBe(true);
      }
      await open();
    };
    const resetAll = async (id: string) => {
      const before = { ...attrs(id) };
      const depth = undoDepth(view.state);
      await open();
      menu()
        .find((item) => item.textContent === __("BindingsPanel.ResetAll"))!
        .click();
      await flush();
      expect(attrs(id)).toEqual({
        ...before,
        width: null,
        height: null,
        aspectRatio: null,
        scale: null,
        focalPoint: null,
        customMarginTop: null,
        customMarginBottom: null,
        customMarginLeft: null,
        customMarginRight: null,
        ...(before.flexItem ? { flexItem: null } : {}),
        ...(before.gridSpan ? { gridSpan: null } : {}),
      });
      assertMargin();
      expect(undoDepth(view.state)).toBe(depth + 1);
      expect(undo(view.state, view.dispatch)).toBe(true);
      await flush();
      expect(attrs(id)).toEqual(before);
      await open();
    };
    try {
      for (const id of ["crop-image", "free-image"]) {
        await select(id);
        await assertHidden(true);
        expect(ui.querySelector(".npe-focal-point")).not.toBeNull();
        await open();
        expect(button(`${__("Common.Reset")} ${__("Cover.FocalPoint")}`)).not.toBeNull();
        await open();
        await resetAll(id);
      }
      for (const id of ["flex-image", "grid-image", "bound-image"]) {
        await select(id);
        await assertHidden(false);
        expect(field("ratio")!.value).toBe("auto");
        expect(
          [...(field("ratio") as HTMLSelectElement).options].some((o) => o.value === "custom"),
        ).toBe(false);
        const original = { ...attrs(id) };
        if (id === "grid-image") {
          const column = ui.querySelector<HTMLInputElement>('input[id$="-columnSpan"]')!;
          expect(column.max).toBe("3");
          column.value = "2";
          column.dispatchEvent(new Event("input", { bubbles: true }));
          await flush();
          expect(attrs(id).gridSpan).toEqual({ columnSpan: 2 });
        } else {
          const fill = [...ui.querySelectorAll<HTMLButtonElement>(".npe-flex-item button")].find(
            (item) => item.textContent === __("FlexItem.Fill"),
          )!;
          fill.click();
          await flush();
          expect(attrs(id).flexItem).toMatchObject({ selfStretch: "fill" });
        }
        await choose("16/9");
        expect(attrs(id)).toMatchObject({
          width: "240px",
          height: "150px",
          aspectRatio: "16/9",
          scale: "cover",
        });
        await choose("auto");
        expect(attrs(id)).toMatchObject({
          width: "240px",
          height: "150px",
          aspectRatio: null,
          scale: "cover",
        });
        await choose("16/9");
        await open();
        button(`${__("Common.Reset")} ${__("GallerySettings.AspectRatio")}`).click();
        await flush();
        expect(attrs(id)).toMatchObject({
          width: "240px",
          height: "150px",
          aspectRatio: null,
          scale: "cover",
        });
        expect(undo(view.state, view.dispatch)).toBe(true);
        await flush();
        expect(attrs(id).aspectRatio).toBe("16/9");
        await open();
        await resetAll(id);
        expect(attrs(id).src).toBe(original.src);
        expect(attrs(id).url).toBe(original.url);
        expect(attrs(id)[BINDINGS_ATTR]).toEqual(original[BINDINGS_ATTR]);
      }
      await select("flow-image");
      expect(field("ratio")!.value).toBe("custom");
      expect(field("width")!.value).toBe("240");
      expect(field("height")!.value).toBe("150");
      expect(ui.querySelector(".npe-image-dimensions__scale")).not.toBeNull();
      await open();
      for (const label of [
        "Common.Width",
        "Spacer.Height",
        "ImageDimensions.Scale",
        "GallerySettings.AspectRatio",
      ]) {
        expect(menu().some((item) => item.textContent?.includes(__(label)))).toBe(true);
      }
      await open();
      // 父布局刚改变、尚未重绘时，旧比例事件也不能按 flow 规则清掉隐藏高度。
      const stale = field("ratio")!;
      const before = { ...attrs("flow-image") };
      const parent = target("flow");
      view.dispatch(
        view.state.tr.setNodeMarkup(parent.pos, undefined, {
          ...parent.node.attrs,
          layout: { type: "flex" },
        }),
      );
      stale.value = "16/9";
      stale.dispatchEvent(new Event("change", { bubbles: true }));
      await flush();
      expect(attrs("flow-image")).toEqual(before);
      await assertHidden(false);
      expect(field("ratio")!.value).toBe("1");
    } finally {
      canvas.destroy();
    }
  });

  it("图库单图保留设置、空图隐藏面板，异步分辨率回包不覆盖已切换的区块", async () => {
    let finish!: (value: MediaInfo | null) => void;
    const media = {
      ...nullMediaService,
      get: vi.fn(
        () =>
          new Promise<MediaInfo | null>((resolve) => {
            finish = resolve;
          }),
      ),
    };
    const { canvas, ui } = setup(
      {
        v: 1,
        blocks: [
          {
            id: "single",
            type: "core/gallery",
            attrs: { dynamicContent: { source: "plugin/media" } },
            children: [{ id: "img", type: "core/image", attrs: { media: 7, src: "/old.jpg" } }],
          },
          { id: "empty", type: "core/gallery" },
        ],
      },
      (canvas) =>
        canvas.view.dispatch(
          canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
        ),
      media,
    );
    const { view } = canvas;
    expect(ui.querySelectorAll(".npe-gallery-settings")).toHaveLength(1);
    expect(ui.querySelector("[id$='-dynamicContent']")).toBeNull();
    expect(ui.querySelector(".npe-gallery-settings input[type=range]")).toBeNull();
    const resolution = ui.querySelector<HTMLSelectElement>(".npe-gallery-settings select")!;
    expect([...resolution.options].map((option) => option.value)).toEqual([
      "thumbnail",
      "medium",
      "large",
      "full",
    ]);
    resolution.value = "thumbnail";
    resolution.dispatchEvent(new Event("change", { bubbles: true }));
    expect(media.get).toHaveBeenCalledWith(7);
    view.dispatch(
      view.state.tr.setSelection(
        NodeSelection.create(view.state.doc, view.state.doc.firstChild!.nodeSize),
      ),
    );
    await flush();
    expect(ui.querySelector(".npe-gallery-settings")).toBeNull();
    expect(ui.querySelector("[id$='-dynamicContent']")).toBeNull();
    finish({
      id: 7,
      url: "/full.jpg",
      title: "",
      alt: "",
      mimeType: "image/jpeg",
      fileName: "full.jpg",
      variants: { thumbnail: { url: "/thumb.jpg", width: 150, height: 150 } },
    });
    await flush();
    expect(view.state.doc.firstChild!.attrs.sizeSlug).toBe("large");
    expect(view.state.doc.firstChild!.child(0).attrs.src).toBe("/old.jpg");
    expect(canvas.getTree().blocks[0]!.attrs!.dynamicContent).toEqual({ source: "plugin/media" });
    expect(view.state.doc.child(1).attrs.sizeSlug).toBe("large");
    canvas.destroy();
  });

  it("图库工具菜单重置单项和全部设置保留内容，并可一次撤销全部重置", async () => {
    const { canvas, ui } = setup(
      {
        v: 1,
        blocks: [
          {
            id: "gallery",
            type: "core/gallery",
            attrs: {
              columns: 1,
              imageCrop: false,
              randomOrder: true,
              aspectRatio: "1",
              sizeSlug: "thumbnail",
            },
            children: [
              { id: "one", type: "core/image", attrs: { src: "/one.jpg", aspectRatio: "1" } },
              { id: "two", type: "core/image", attrs: { src: "/two.jpg", aspectRatio: "1" } },
            ],
          },
        ],
      },
      (canvas) =>
        canvas.view.dispatch(
          canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
        ),
    );
    const { view } = canvas;
    const open = async () => {
      ui.querySelector<HTMLButtonElement>(".npe-gallery-settings__heading button")!.click();
      await flush();
    };
    await open();
    const crop = [...document.querySelectorAll<HTMLButtonElement>("[role=menuitem]")].find(
      (button) => button.textContent?.includes(__("GallerySettings.CropImages")),
    )!;
    crop.click();
    await flush();
    expect(view.state.doc.firstChild!.attrs.imageCrop).toBe(true);
    expect(view.state.doc.firstChild!.attrs.randomOrder).toBe(true);
    const beforeReset = view.state.doc;
    const depth = undoDepth(view.state);
    await open();
    [...document.querySelectorAll<HTMLButtonElement>("[role=menuitem]")]
      .find((button) => button.textContent === __("GallerySettings.ResetAll"))!
      .click();
    await flush();
    expect(view.state.doc.firstChild!.attrs).toMatchObject({
      columns: null,
      sizeSlug: "large",
      imageCrop: true,
      randomOrder: false,
      aspectRatio: "auto",
    });
    expect(view.state.doc.firstChild!.child(0).attrs).toMatchObject({
      src: "/one.jpg",
      aspectRatio: null,
    });
    expect(view.state.doc.firstChild!.child(1).attrs.id).toBe("two");
    expect(undoDepth(view.state)).toBe(depth + 1);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.eq(beforeReset)).toBe(true);
    canvas.destroy();
  });

  it("图库设置批量同步真实分辨率、清除比例覆盖、一次撤销并保护缺档和绑定", async () => {
    const tree: BlockTree = {
      v: 1,
      blocks: [
        {
          id: "gallery",
          type: "core/gallery",
          children: [
            {
              id: "one",
              type: "core/image",
              attrs: {
                media: 1,
                src: "/one.jpg",
                width: 600,
                height: 400,
                size: "full",
                caption: "保留说明",
              },
            },
            {
              id: "two",
              type: "core/image",
              attrs: { media: 2, src: "/two.jpg", width: 400, height: 600, size: "full" },
            },
          ],
        },
      ],
    };
    const { canvas, ui } = setup(tree, (canvas) =>
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
      ),
    );
    const { view } = canvas;
    const info: MediaInfo = {
      id: 1,
      url: "/one.jpg",
      mimeType: "image/jpeg",
      title: "",
      alt: "",
      fileName: "one.jpg",
      variants: { thumbnail: { url: "/one-small.jpg", width: 150, height: 150 } },
    };
    const media = new Map([[1, info]]);
    const before = view.state.doc;
    const depth = undoDepth(view.state);
    expect(
      gallerySettingsCommand(
        "gallery",
        { sizeSlug: "thumbnail", aspectRatio: "4/3", columns: 1 },
        media,
      )(view.state, view.dispatch),
    ).toBe(true);
    view.dispatch(closeHistory(view.state.tr));
    const gallery = view.state.doc.firstChild!;
    expect(gallery.attrs).toMatchObject({ sizeSlug: "thumbnail", columns: 1 });
    expect(gallery.child(0).attrs).toMatchObject({
      src: "/one-small.jpg",
      size: "thumbnail",
      width: null,
      height: null,
      aspectRatio: "4/3",
    });
    expect(gallery.child(1).attrs).toMatchObject({
      src: "/two.jpg",
      size: "full",
      width: 400,
      height: 600,
      aspectRatio: "4/3",
    });
    expect(undoDepth(view.state)).toBe(depth + 1);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.eq(before)).toBe(true);
    expect(
      gallerySettingsCommand("gallery", {
        aspectRatio: "auto",
        imageCrop: false,
        randomOrder: true,
      })(view.state, view.dispatch),
    ).toBe(true);
    expect(view.state.doc.firstChild!.child(0).attrs.aspectRatio).toBeNull();
    expect(view.state.doc.firstChild!.child(1).attrs.id).toBe("two");
    expect(view.state.doc.firstChild!.attrs.fixedHeight).toBe(true);
    const snapshot = view.state.doc.firstChild!;
    view.dispatch(
      view.state.tr.setNodeMarkup(1, undefined, {
        ...snapshot.child(0).attrs,
        [BINDINGS_ATTR]: { src: { source: "test/value" } },
      }),
    );
    expect(gallerySettingsCommand("gallery", { sizeSlug: "full" }, media)(view.state)).toBe(false);
    expect(gallerySettingsCommand("gallery", { columns: 2 }, media, snapshot)(view.state)).toBe(
      false,
    );
    await flush();
    expect(ui.querySelectorAll(".npe-gallery-settings")).toHaveLength(1);
    expect(ui.querySelector<HTMLInputElement>(".npe-gallery-settings input[type=range]")?.max).toBe(
      "2",
    );
    canvas.destroy();
  });

  it("子按钮仅有填充和轮廓，默认不写变体，外观复用面板且旧类与绑定受保护", async () => {
    const { canvas, store, ui } = setup(
      {
        v: 1,
        blocks: [
          {
            id: "buttons",
            type: "core/buttons",
            children: [
              {
                id: "button",
                type: "core/button",
                attrs: { text: "按钮", url: "/detail", target: "named-frame", rel: "external" },
              },
            ],
          },
        ],
      },
      (canvas) =>
        canvas.view.dispatch(
          canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 1)),
        ),
      nullMediaService,
      {
        apiBase: "/api",
        csrf: { header: "X-CSRF", token: "test" },
        user: { id: 1, name: "admin", capabilities: ["site:themes", "html:unfiltered"] },
        locale: "zh-CN",
        page: { url: "/edit", title: "编辑", pluginId: "core" },
      },
    );
    render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
    const variants = () => [
      ...ui.querySelectorAll<HTMLInputElement>('.npe-styles input[type="radio"]'),
    ];
    const attrs = () => canvas.getTree().blocks[0]!.children![0]!.attrs!;
    const patch = async (values: Record<string, unknown>) => {
      const tr = canvas.view.state.tr;
      for (const [name, value] of Object.entries(values)) tr.setNodeAttribute(1, name, value);
      canvas.view.dispatch(tr);
      await flush();
    };
    try {
      await flush();
      expect(variants().map((input) => input.value)).toEqual(["fill", "outline"]);
      expect(variants()[0]!.checked).toBe(true);
      expect(attrs().style).toBeUndefined();
      expect(ui.querySelector('.npe-typography label[for$="-fontSize"]')).not.toBeNull();
      expect(ui.querySelector(".npe-gradient-row")).not.toBeNull();
      expect(ui.querySelectorAll(".npe-dimensions fieldset")).toHaveLength(2);
      expect(ui.querySelectorAll('.npe-border input[type="number"]')).toHaveLength(2);
      expect(ui.querySelector('textarea[id$="-custom-css"]')).not.toBeNull();
      expect(ui.querySelector(".npe-block-global")).not.toBeNull();
      const relation = () => ui.querySelector<HTMLInputElement>("input#npe-button-rel")!;
      expect(relation().value).toBe("external");
      expect(relation().closest("details")!.querySelector("summary")!.textContent).toContain(
        __("QueryPanel.Advanced"),
      );
      expect(ui.querySelector('label[for="npe-button-rel"]')!.textContent).toBe(
        __("ImageLink.Relation"),
      );
      expect(ui.querySelector("#npe-button-rel-help a")!.getAttribute("href")).toBe(
        "https://developer.mozilla.org/docs/Web/HTML/Attributes/rel",
      );
      expect(relation().getAttribute("aria-describedby")).toBe("npe-button-rel-help");
      expect(ui.querySelector("input#npe-button-target")).toBeNull();
      const element = () => ui.querySelector<HTMLSelectElement>("select#npe-button-tagName")!;
      expect([...element().options].map((option) => option.value)).toEqual(["a", "button"]);
      expect(element().value).toBe("a");
      const switchElement = async (value: string) => {
        element().value = value;
        element().dispatchEvent(new Event("change", { bubbles: true }));
        await flush();
      };
      const anchorInput = ui.querySelector<HTMLInputElement>("input#npe-button-anchor")!;
      expect(anchorInput).not.toBeNull();
      anchorInput.value = "button-destination";
      anchorInput.dispatchEvent(new Event("input", { bubbles: true }));
      await flush();
      expect(attrs().anchor).toBe("button-destination");
      expect(canvas.view.dom.querySelector(".np-button-box")?.id).toBe("button-destination");
      expect(canvas.view.dom.querySelector(".npe-button")?.id).toBe("");
      await switchElement("button");
      expect(attrs().tagName).toBe("button");
      expect(attrs().anchor).toBe("button-destination");
      expect(canvas.view.dom.querySelectorAll("#button-destination")).toHaveLength(1);
      expect(attrs()).not.toHaveProperty("url");
      expect(relation()).toBeNull();
      expect(canvas.view.state.doc.nodeAt(1)!.attrs.url).toBe("/detail");
      expect(canvas.view.dom.querySelector("button.npe-button")?.getAttribute("type")).toBe(
        "button",
      );
      expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
      await flush();
      expect(element().value).toBe("a");
      expect(attrs()).toMatchObject({ url: "/detail", target: "named-frame", rel: "external" });
      await patch({ type: "submit" });
      await switchElement("button");
      expect(canvas.view.dom.querySelector("button.npe-button")?.getAttribute("type")).toBe(
        "submit",
      );
      await switchElement("a");
      expect(attrs().type).toBe("submit");
      expect(attrs().url).toBe("/detail");
      await patch({ [BINDINGS_ATTR]: { tagName: { source: "test" } } });
      expect(element().disabled).toBe(true);
      await switchElement("button");
      expect(canvas.view.state.doc.nodeAt(1)!.attrs.tagName).toBe("a");
      await patch({ [BINDINGS_ATTR]: null });
      expect(ui.querySelector("#npe-button-type, #npe-button-title")).toBeNull();

      for (const value of ["nofollow sponsored", ""]) {
        relation().value = value;
        relation().dispatchEvent(new Event("input", { bubbles: true }));
        await flush();
        expect(attrs().rel).toBe(value);
        expect(attrs().target).toBe("named-frame");
      }
      for (const name of ["gradient", "customGradient", "customCss", "textAlign"])
        expect(ui.querySelector(`:is(input,textarea,select)[id="npe-button-${name}"]`)).toBeNull();
      expect(
        ui.querySelector("textarea#npe-button-border, textarea#npe-button-borderRadius"),
      ).toBeNull();
      variants()[1]!.click();
      await flush();
      expect(attrs().style).toBe("outline");
      await patch({ style: null, className: "author is-style-outline" });
      expect(variants()[1]!.checked).toBe(true);
      variants()[0]!.click();
      await flush();
      expect(attrs()).toMatchObject({
        style: "fill",
        className: "author",
        text: "按钮",
        url: "/detail",
      });
      await patch({
        style: null,
        className: "author is-style-outline",
        [BINDINGS_ATTR]: { className: { source: "test" } },
      });
      expect(variants().every((input) => input.disabled)).toBe(true);
      expect(attrs().className).toBe("author is-style-outline");
      await patch({
        [BINDINGS_ATTR]: { style: { source: "test" }, customCss: { source: "test" } },
      });
      expect(variants().every((input) => input.disabled)).toBe(true);
      expect(ui.querySelector<HTMLTextAreaElement>('textarea[id$="-custom-css"]')!.disabled).toBe(
        true,
      );
      await patch({ rel: "作者关系", [BINDINGS_ATTR]: { rel: { source: "test/rel" } } });
      expect(relation().disabled).toBe(true);
      relation().value = "越权写入";
      relation().dispatchEvent(new Event("input", { bubbles: true }));
      expect(attrs().rel).toBe("作者关系");
      await patch({ [BINDINGS_ATTR]: null });
      canvas.view.setProps({ editable: () => false });
      store.notify();
      await flush();
      expect(relation().disabled).toBe(true);
    } finally {
      canvas.destroy();
    }
  });

  it("装饰图开关单步清除文案与链接，关闭不恢复，绑定与只读保护且不改媒体库", async () => {
    const extendedDefinitions = definitions.map((definition) =>
      definition.name === "core/image"
        ? {
            ...definition,
            attributes: {
              ...definition.attributes,
              pluginHint: { type: "string" as const, title: "插件扩展属性" },
            },
          }
        : definition,
    );
    const original = {
      src: "/decorative.png",
      alt: "山湖",
      caption: "图<strong>注</strong>",
      link: "/detail",
    };
    const { canvas, store, ui } = setup(
      { v: 1, blocks: [{ id: "image", type: "core/image", attrs: original }] },
      (canvas) =>
        canvas.view.dispatch(
          canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
        ),
      nullMediaService,
      null,
      extendedDefinitions,
    );
    const checkbox = () => ui.querySelector<HTMLInputElement>('input[id$="-isDecorative"]')!;
    try {
      await flush();
      expect(checkbox().checked).toBe(false);
      const title = () => ui.querySelector<HTMLInputElement>("input#npe-image-title")!;
      expect(title().value).toBe("");
      expect(title().closest("details")!.querySelector("summary")!.textContent).toContain(
        __("QueryPanel.Advanced"),
      );
      expect(ui.querySelector('label[for="npe-image-title"]')!.textContent).toBe(
        __("MenuEditor.TitleAttribute"),
      );
      const help = ui.querySelector("#npe-image-title-help")!;
      expect(help.textContent).not.toContain("<a>");
      expect(help.querySelector("a")!.getAttribute("href")).toBe(
        "https://www.w3.org/TR/html52/dom.html#the-title-attribute",
      );
      expect(title().getAttribute("aria-describedby")).toBe(help.id);
      for (const value of ['作者标题 "<&', ""]) {
        title().value = value;
        title().dispatchEvent(new Event("input", { bubbles: true }));
        await flush();
        expect(canvas.getTree().blocks[0]!.attrs!.title).toBe(value);
      }
      canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(0, "title", null));
      await flush();
      const depth = undoDepth(canvas.view.state);
      checkbox().click();
      await flush();
      expect(checkbox().checked).toBe(true);
      expect(ui.textContent).toContain(__("Image.DecorativeHelp"));
      expect(ui.querySelector('input[id$="-alt"],input[id$="-link"]')).toBeNull();
      expect(canvas.view.state.doc.firstChild!.content.size).toBe(0);
      const image = canvas.view.dom.querySelector("img")!;
      expect(image.alt).toBe("");
      expect(image.getAttribute("role")).toBe("none");
      expect(canvas.view.dom.querySelector<HTMLElement>("figcaption")!.hidden).toBe(true);
      expect(canvas.getTree().blocks[0]!.attrs).toEqual({ src: original.src, isDecorative: true });
      expect(undoDepth(canvas.view.state) - depth).toBe(1);
      undo(canvas.view.state, canvas.view.dispatch);
      await flush();
      expect(canvas.getTree().blocks[0]!.attrs).toEqual(original);
      checkbox().click();
      await flush();
      checkbox().click();
      await flush();
      expect(canvas.getTree().blocks[0]!.attrs).toEqual({ src: original.src, alt: "" });
      expect(checkbox().checked).toBe(false);
      canvas.view.dispatch(
        canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, { alt: { source: "test/alt" } }),
      );
      await flush();
      expect(checkbox()).toBeNull();
      canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, null));
      canvas.view.setProps({ editable: () => false });
      store.notify();
      await flush();
      expect(checkbox().disabled).toBe(true);
      expect(title().disabled).toBe(true);
      canvas.view.setProps({ editable: () => true });
      canvas.view.dispatch(
        canvas.view.state.tr
          .setNodeAttribute(0, "title", "原始标题")
          .setNodeAttribute(0, BINDINGS_ATTR, { title: { source: "test/title" } }),
      );
      await flush();
      expect(title().disabled).toBe(true);
      title().value = "绑定时不可覆盖";
      title().dispatchEvent(new Event("input", { bubbles: true }));
      expect(canvas.getTree().blocks[0]!.attrs!.title).toBe("原始标题");
      // 图片的内置链接由工具栏管理，插件声明的扩展属性仍在设置页可编辑。
      canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(0, "pluginHint", "保留插件值"));
      render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, ui);
      await flush();
      ui.querySelector<HTMLButtonElement>("#npe-image-image-tab-settings")!.click();
      await flush();
      expect(ui.querySelector("input#npe-image-link")).toBeNull();
      const plugin = ui.querySelector<HTMLInputElement>("input#npe-image-pluginHint")!;
      expect(plugin.value).toBe("保留插件值");
      expect(plugin.disabled).toBe(false);
      plugin.value = "编辑插件值";
      plugin.dispatchEvent(new Event("input", { bubbles: true }));
      await flush();
      expect(canvas.getTree().blocks[0]!.attrs!.pluginHint).toBe("编辑插件值");
    } finally {
      render(null, ui);
      canvas.destroy();
    }
  });
  it("链接对比度读取实际画布与祖先背景，仅默认链接告警，透明与焦点沿用WP", async () => {
    const { ui, canvas, store, said } = setup(
      {
        v: 1,
        blocks: [
          {
            id: "contrast",
            type: "core/quote",
            attrs: {
              text: '正文<a href="https://example.com">链接</a>',
              elements: { link: { color: { text: "#eeeeee" } } },
            },
          },
          {
            id: "hover-only",
            type: "core/quote",
            attrs: {
              text: '<a href="https://example.com">另一个链接</a>',
              elements: { link: { ":hover": { color: { text: "#eeeeee" } } } },
            },
          },
        ],
      },
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
    );
    const root = canvas.view.nodeDOM(0) as HTMLElement;
    expect(root.querySelector("a")!.textContent).toBe("链接");
    let foreground = "rgb(238, 238, 238)",
      background = "rgb(255, 255, 255)";
    const computed = window.getComputedStyle.bind(window);
    vi.spyOn(window, "getComputedStyle").mockImplementation((element, pseudo) => {
      const style = computed(element, pseudo);
      return new Proxy(style, {
        get(target, key) {
          if (key === "color" && element.matches("a") && root.contains(element)) return foreground;
          if (key === "backgroundColor" && element === root) return "rgba(0, 0, 0, 0)";
          if (key === "backgroundColor" && element === canvas.view.dom) return background;
          const value = Reflect.get(target, key, target);
          return typeof value === "function" ? value.bind(target) : value;
        },
      });
    });
    render(<BlockPanel variant="sidebar" store={store} announce={(text) => said.push(text)} />, ui);
    const warning = () => ui.querySelector<HTMLButtonElement>(".npe-elements__warning-button");
    await vi.waitFor(() => expect(warning()).not.toBeNull());
    await vi.waitFor(() => expect(said).toContain(__("Elements.LinkContrastWarning")));
    warning()!.focus();
    warning()!.click();
    await flush();
    expect(document.querySelector(".npe-elements__warning")!.textContent).toBe(
      __("Elements.LinkContrastWarning"),
    );
    expect(
      document.querySelector('.npe-elements__popover [role="tab"][aria-selected="true"]')!
        .textContent,
    ).toBe(__("Common.Default"));
    document.activeElement!.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
    );
    await flush();
    expect(document.activeElement).toBe(warning());
    let refresh = 0;
    const update = async (text: string, bg = "rgb(255, 255, 255)") => {
      foreground = text;
      background = bg;
      root.style.setProperty("--contrast-test", String(refresh++));
      await flush();
    };
    await update("rgb(0, 0, 0)");
    expect(warning()).toBeNull();
    await update("rgba(238, 238, 238, 0.5)");
    expect(warning()).toBeNull();
    await update("rgba(0, 0, 0, 0.5)");
    expect(warning()).not.toBeNull();
    warning()!.click();
    await flush();
    expect(document.querySelector(".npe-elements__warning")!.textContent).toBe(
      __("Elements.TransparentTextWarning"),
    );
    document.activeElement!.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
    );
    await flush();
    await update("rgb(238, 238, 238)", "rgba(255, 255, 255, 0.5)");
    expect(warning()).toBeNull();
    await update("rgb(238, 238, 238)");
    expect(warning()).not.toBeNull();
    const pos = canvas.view.state.doc.firstChild!.nodeSize;
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, pos)),
    );
    await flush();
    expect(warning()).toBeNull();
    canvas.destroy();
  });

  it("引用元素显隐不写文档，链接状态与标题颜色互不混入，梯度互斥、清除与绑定可回归", async () => {
    const { ui, canvas, store } = setup(
      {
        v: 1,
        blocks: [
          { id: "elements", type: "core/quote", attrs: { text: "保留正文", citation: "作者" } },
        ],
      },
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
    );
    store.setPalette({
      ...store.palette,
      gradients: [{ slug: "sunset", name: "日落", value: "linear-gradient(90deg, red, blue)" }],
    });
    render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
    const section = () => ui.querySelector<HTMLElement>(".npe-elements")!;
    const pop = () => document.querySelector<HTMLElement>(".npe-elements__popover")!;
    const attrs = () => canvas.view.state.doc.firstChild!.attrs;
    const click = async (element: HTMLElement) => {
      element.click();
      await flush();
    };
    const escape = async () => {
      document.activeElement!.dispatchEvent(
        new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
      );
      await flush();
    };
    const option = async (label: string) => {
      await click(section().querySelector<HTMLButtonElement>(".npe-typography__heading button")!);
      await click(
        [
          ...document.querySelectorAll<HTMLButtonElement>('.npe-c-menu [role="menuitemcheckbox"]'),
        ].find((button) => button.textContent?.trim() === label)!,
      );
      await escape();
    };
    const target = (label: string) =>
      [...section().querySelectorAll<HTMLButtonElement>(".npe-elements__button")].find(
        (button) => button.textContent === label,
      )!;
    const tab = async (label: string) =>
      click(
        [...pop().querySelectorAll<HTMLButtonElement>('[role="tab"]')].find(
          (button) => button.textContent === label,
        )!,
      );
    const color = async (index: number) =>
      click(pop().querySelectorAll<HTMLButtonElement>(".npe-color-palette__option")[index]!);
    expect(section().querySelector(".npe-elements__empty")!.textContent).toBe(
      __("QueryPanel.AllOptionsAreCurrentlyHidden"),
    );
    await option(__("Elements.Link"));
    expect(attrs().elements).toBeNull();
    await click(target(__("Elements.Link")));
    await color(0);
    await tab(__("Elements.Hover"));
    await color(1);
    await click(pop().querySelector<HTMLButtonElement>(".npe-color-palette__preview")!);
    const hex = document.querySelector<HTMLInputElement>(
      `input[aria-label="${__("ColorPicker.HexColor")}"]`,
    )!;
    hex.value = "12345680";
    hex.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    expect(attrs().elements.link).toEqual({
      color: { text: "var:preset|color|primary" },
      ":hover": { color: { text: "#12345680" } },
    });
    await escape();
    await tab(__("Common.Default"));
    await click(pop().querySelector<HTMLButtonElement>(".npe-color-palette__clear")!);
    expect(attrs().elements.link.color).toBeUndefined();
    expect(attrs().elements.link[":hover"].color.text).toBe("#12345680");
    await color(0);
    await escape();
    expect(document.activeElement).toBe(target(__("Elements.Link")));
    await option(__("Elements.Heading"));
    await click(target(__("Elements.Heading")));
    await color(0);
    await tab(__("Supports.Background"));
    await color(1);
    await tab(__("GradientRow.Gradient"));
    expect(pop().querySelector(".npe-gradient--inline")).not.toBeNull();
    await click(pop().querySelector<HTMLButtonElement>(".npe-gradient__preset")!);
    expect(attrs().elements.heading.color).toEqual({
      text: "var:preset|color|primary",
      gradient: "var:preset|gradient|sunset",
    });
    await tab(__("Supports.Background"));
    await color(1);
    expect(attrs().elements.heading.color).toEqual({
      text: "var:preset|color|primary",
      background: "var:preset|color|surface",
    });
    await click(pop().querySelector<HTMLButtonElement>(".npe-color-palette__clear")!);
    expect(attrs().elements.heading.color).toEqual({ text: "var:preset|color|primary" });
    await color(1);
    await escape();
    await option("H2");
    await click(target("H2"));
    await color(1);
    await escape();
    const before = attrs().elements;
    await click(
      target("H2").parentElement!.querySelector<HTMLButtonElement>(
        'button[aria-label="' + __("ColorRow.Reset") + '"]',
      )!,
    );
    expect(attrs().elements.h2).toBeUndefined();
    expect(attrs().elements.link).toEqual(before.link);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    expect(attrs().elements.h2).toEqual(before.h2);
    for (const label of ["H1", "H3", "H4", "H5", "H6"]) {
      await option(label);
      await click(target(label));
      expect(pop().querySelectorAll('[role="tab"]')).toHaveLength(3);
      await escape();
    }
    expect(attrs().elements).toEqual(before);
    canvas.view.dispatch(
      canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, { elements: { source: "test" } }),
    );
    await flush();
    expect(
      [...section().querySelectorAll<HTMLButtonElement>(".npe-elements__row button")].every(
        (button) => button.disabled,
      ),
    ).toBe(true);
    expect(attrs().elements).toEqual(before);
    expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({ text: "保留正文", citation: "作者" });
    canvas.destroy();
  });

  it("引用背景图经图片选择器替换、切换模式与焦点，绑定锁定且重置可独立撤销", async () => {
    const image: MediaInfo = {
      id: 15,
      url: "/uploads/mountain.png",
      mimeType: "image/png",
      title: "山景",
      alt: "",
      fileName: "mountain.png",
    };
    const pick = vi.fn().mockResolvedValue([image]);
    const upload = vi
      .fn()
      .mockResolvedValue({ ...image, id: 17, title: "上传图片", url: "/uploads/new.png" });
    const { ui, canvas, store } = setup(
      {
        v: 1,
        blocks: [
          {
            id: "quote-background",
            type: "core/quote",
            attrs: {
              text: "保留正文",
              citation: "作者",
              customGradient: "linear-gradient(90deg, red, blue)",
            },
          },
        ],
      },
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
      { ...nullMediaService, canPick: true, canUpload: true, pick, upload },
    );
    render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
    const attrs = () => canvas.view.state.doc.firstChild!.attrs;
    const row = () => ui.querySelector<HTMLElement>(".npe-background-image")!;
    const toggle = () => row().querySelector<HTMLButtonElement>(".npe-background-image__toggle")!;
    const popover = () => document.querySelector<HTMLElement>(".npe-background-image__popover")!;
    const click = async (button: HTMLElement) => {
      button.click();
      await flush();
    };
    const mediaItem = (label: string) =>
      [
        ...document.querySelectorAll<HTMLButtonElement>(
          '.npe-background-image__menu [role="menuitem"]',
        ),
      ].find((button) => button.textContent === label)!;
    const field = (label: string) =>
      popover().querySelector<HTMLInputElement>(`input[aria-label="${label}"]`)!;
    const type = async (label: string, value: string) => {
      const input = field(label);
      input.value = value;
      input.dispatchEvent(new Event("input", { bubbles: true }));
      await flush();
    };
    const radio = (value: string) =>
      popover().querySelector<HTMLInputElement>(`input[type=radio][value="${value}"]`)!;
    const check = (label: string) => {
      const item = [...popover().querySelectorAll<HTMLLabelElement>("label")].find(
        (item) => item.textContent === label,
      )!;
      return document.getElementById(item.htmlFor) as HTMLInputElement;
    };
    await click(toggle());
    expect(document.querySelectorAll('.npe-background-image__menu [role="menuitem"]')).toHaveLength(
      2,
    );
    await click(mediaItem(__("InserterLibrary.OpenMediaLibrary")));
    expect(pick).toHaveBeenCalledWith({ mime: "image/" });
    expect(attrs().backgroundImage).toEqual({
      url: image.url,
      id: 15,
      source: "file",
      title: "山景",
    });
    expect(attrs().backgroundSize).toBeNull();
    await click(toggle());
    expect(popover().querySelector(".npe-background-image__attachment")!.textContent).toBe("山景");
    await click(popover().querySelector<HTMLButtonElement>(".npe-background-image__attachment")!);
    mediaItem(__("InserterLibrary.OpenMediaLibrary")).dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }),
    );
    await flush();
    expect(document.activeElement).toBe(mediaItem(__("Gallery.Upload")));
    mediaItem(__("Gallery.Upload")).dispatchEvent(
      new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
    );
    await flush();
    expect(document.querySelector(".npe-background-image__menu")).toBeNull();
    expect(document.activeElement).toBe(
      popover().querySelector(".npe-background-image__attachment"),
    );
    expect(radio("cover").checked).toBe(true);
    expect(field(__("BackgroundImage.Width")).disabled).toBe(true);
    expect(check(__("BackgroundImage.Repeat")).disabled).toBe(true);
    await click(radio("contain"));
    expect(attrs().backgroundSize).toBe("contain");
    expect(attrs().backgroundRepeat).toBe("no-repeat");
    expect(field(__("BackgroundImage.FocalLeft")).value).toBe("50");
    expect(check(__("BackgroundImage.Repeat")).disabled).toBe(false);
    await click(check(__("BackgroundImage.Fixed")));
    await click(radio("auto"));
    await type(__("BackgroundImage.Width"), "180");
    await type(__("BackgroundImage.FocalLeft"), "20");
    await type(__("BackgroundImage.FocalTop"), "30");
    await type(__("BackgroundImage.FocalTop"), "0");
    expect(attrs().backgroundPosition).toBe("20% 0");
    expect(field(__("BackgroundImage.FocalTop")).value).toBe("0");
    await type(__("BackgroundImage.FocalTop"), "30");
    expect(attrs()).toMatchObject({
      backgroundSize: "180px",
      backgroundPosition: "20% 30%",
      backgroundAttachment: "fixed",
      backgroundRepeat: null,
    });
    const preview = popover().querySelector<HTMLButtonElement>(".npe-background-image__preview")!;
    preview.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }));
    await flush();
    expect(attrs().backgroundPosition).toBe("21% 30%");
    preview.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowLeft", bubbles: true }));
    await flush();
    const unit = popover().querySelector<HTMLSelectElement>("select")!;
    unit.value = "%";
    unit.dispatchEvent(new Event("change", { bubbles: true }));
    await flush();
    expect(attrs().backgroundSize).toBe("180%");
    await click(check(__("BackgroundImage.Repeat")));
    expect(attrs().backgroundRepeat).toBe("no-repeat");
    await click(radio("cover"));
    expect(attrs()).toMatchObject({
      backgroundSize: "cover",
      backgroundPosition: null,
      backgroundRepeat: null,
    });
    pick.mockResolvedValue([{ ...image, id: 16, title: "替换", url: "/uploads/replaced.png" }]);
    await click(popover().querySelector<HTMLButtonElement>(".npe-background-image__attachment")!);
    expect(document.querySelectorAll('.npe-background-image__menu [role="menuitem"]')).toHaveLength(
      3,
    );
    await click(mediaItem(__("InserterLibrary.OpenMediaLibrary")));
    expect(attrs().backgroundImage.id).toBe(16);
    await click(popover().querySelector<HTMLButtonElement>(".npe-background-image__attachment")!);
    const file = popover().querySelector<HTMLInputElement>('input[type="file"]')!;
    expect(file.accept).toBe("image/*");
    const nativeOpen = vi.spyOn(file, "click");
    await click(mediaItem(__("Gallery.Upload")));
    expect(nativeOpen).toHaveBeenCalledOnce();
    Object.defineProperty(file, "files", {
      configurable: true,
      value: [new File(["png"], "new.png", { type: "image/png" })],
    });
    file.dispatchEvent(new Event("change", { bubbles: true }));
    await flush();
    expect(upload).toHaveBeenCalledOnce();
    expect(attrs().backgroundImage.id).toBe(17);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    expect(attrs().backgroundImage.id).toBe(16);
    canvas.view.dispatch(
      canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
        backgroundPosition: { source: "test" },
        backgroundImage: { source: "test" },
      }),
    );
    await flush();
    expect(field(__("BackgroundImage.FocalLeft")).matches(":disabled")).toBe(true);
    expect(radio("cover").matches(":disabled")).toBe(true);
    expect(
      row().querySelector<HTMLButtonElement>('button[aria-label="' + __("ColorRow.Reset") + '"]')!
        .disabled,
    ).toBe(true);
    canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {}));
    await flush();
    field(__("BackgroundImage.FocalLeft")).dispatchEvent(
      new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
    );
    await flush();
    expect(popover()).toBeNull();
    expect(document.activeElement).toBe(toggle());
    await click(
      row().querySelector<HTMLButtonElement>('button[aria-label="' + __("ColorRow.Reset") + '"]')!,
    );
    expect(attrs().backgroundImage).toBeNull();
    expect(attrs().customGradient).toBe("linear-gradient(90deg, red, blue)");
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    expect(attrs().backgroundImage.id).toBe(16);
    await click(toggle());
    await click(popover().querySelector<HTMLButtonElement>(".npe-background-image__attachment")!);
    await click(mediaItem(__("ColorRow.Reset")));
    expect(attrs().backgroundImage).toBeNull();
    expect(popover()).toBeNull();
    expect(document.querySelector(".npe-background-image__menu")).toBeNull();
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({ text: "保留正文", citation: "作者" });
    await click(toggle());
    await click(popover().querySelector<HTMLButtonElement>(".npe-background-image__attachment")!);
    let finishUpload!: (value: MediaInfo) => void;
    upload.mockImplementationOnce(
      () =>
        new Promise<MediaInfo>((resolve) => {
          finishUpload = resolve;
        }),
    );
    const lateFile = popover().querySelector<HTMLInputElement>('input[type="file"]')!;
    await click(mediaItem(__("Gallery.Upload")));
    Object.defineProperty(lateFile, "files", {
      configurable: true,
      value: [new File(["png"], "late.png", { type: "image/png" })],
    });
    lateFile.dispatchEvent(new Event("change", { bubbles: true }));
    await flush();
    canvas.view.dispatch(
      canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
        backgroundImage: { source: "test" },
      }),
    );
    await flush();
    finishUpload({ ...image, id: 18, url: "/uploads/late.png" });
    await flush();
    expect(attrs().backgroundImage.id).toBe(16);
    canvas.destroy();
    render(null, ui);
    // 组块经同一真实侧栏入口选择背景，不再落到通用 JSON 属性输入。
    const groupBody = [{ id: "group-child", type: "core/paragraph", attrs: { text: "保留组正文" } }];
    const group = setup({ v: 1, blocks: [{ id: "group-background", type: "core/group", children: groupBody }] },
      c => c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
      { ...nullMediaService, canPick: true, pick });
    pick.mockResolvedValueOnce([image]);
    render(<BlockPanel variant="sidebar" store={group.store} announce={() => {}} />, group.ui);
    const groupAttrs = () => group.canvas.view.state.doc.firstChild!.attrs;
    const groupToggle = () => group.ui.querySelector<HTMLButtonElement>(".npe-background-image__toggle")!;
    await click(groupToggle());
    await click(mediaItem(__("InserterLibrary.OpenMediaLibrary")));
    expect(groupAttrs().backgroundImage.id).toBe(image.id);
    await click(groupToggle());
    await click(radio("contain"));
    await click(check(__("BackgroundImage.Fixed")));
    await type(__("BackgroundImage.FocalLeft"), "25");
    await type(__("BackgroundImage.FocalTop"), "75");
    await click(check(__("BackgroundImage.Repeat")));
    expect(groupAttrs()).toMatchObject({ backgroundSize: "contain", backgroundAttachment: "fixed", backgroundPosition: "25% 75%", backgroundRepeat: null });
    expect(check(__("BackgroundImage.Repeat")).checked).toBe(true);
    const groupDom = group.canvas.view.nodeDOM(0) as HTMLElement;
    expect(groupDom.style.backgroundImage).toContain(image.url);
    expect(groupDom.style.backgroundPosition).toBe("25% 75%");
    const savedGroup = group.canvas.getTree();
    expect(savedGroup.blocks[0]!.children).toEqual(groupBody);
    await click(popover().querySelector<HTMLButtonElement>(".npe-background-image__attachment")!);
    await click(mediaItem(__("ColorRow.Reset")));
    expect(groupAttrs().backgroundImage).toBeNull();
    expect(undo(group.canvas.view.state, group.canvas.view.dispatch)).toBe(true);
    expect(group.canvas.getTree()).toEqual(savedGroup);
    group.canvas.destroy();
  });

  it("允许的区块草稿按搜索分类选择，保留未知名称，应用独立撤销且取消不写入", async () => {
    const initial = ["future/plugin", "core/paragraph"];
    const { ui, canvas, store } = setup(
      {
        v: 1,
        blocks: [
          {
            id: "quote",
            type: "core/quote",
            attrs: { text: "正文", citation: "作者", allowedBlocks: initial },
            children: [
              { id: "existing-child", type: "core/paragraph", attrs: { text: "保留子区块" } },
            ],
          },
        ],
      },
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
    );
    const originalChildren = canvas.getTree().blocks[0]!.children;
    render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
    const opener = () =>
      ui.querySelector<HTMLButtonElement>(".npe-allowed-blocks-control > button")!;
    const dialog = () => document.querySelector<HTMLElement>(".npe-allowed-blocks")!;
    const button = (label: string) =>
      [...dialog().querySelectorAll<HTMLButtonElement>("button")].find(
        (item) => (item.getAttribute("aria-label") ?? item.textContent?.trim()) === label,
      )!;
    const checkbox = (label: string) => {
      const field = [...dialog().querySelectorAll<HTMLLabelElement>("label")].find(
        (item) => item.textContent === label,
      )!;
      return document.getElementById(field.htmlFor) as HTMLInputElement;
    };
    const open = async () => {
      opener().closest("details")!.open = true;
      opener().focus();
      opener().click();
      await flush();
    };
    const search = async (text: string) => {
      const field = dialog().querySelector<HTMLInputElement>('input[type="search"]')!;
      field.value = text;
      field.dispatchEvent(new Event("input", { bubbles: true }));
      await flush();
    };
    await open();
    await vi.waitFor(() =>
      expect(document.activeElement).toBe(dialog().querySelector('input[type="search"]')),
    );
    expect(checkbox(__("Separator.SelectAll")).indeterminate).toBe(true);
    expect(dialog().textContent).not.toContain(__("Main.ListItem"));
    await search("代码");
    expect(checkbox(__("Catalog.Text")).checked).toBe(false);
    checkbox(__("Catalog.Text")).click();
    await flush();
    expect(checkbox(__("Catalog.Text")).checked).toBe(true);
    expect(checkbox(__("Separator.SelectAll")).indeterminate).toBe(true);
    expect(canvas.view.state.doc.firstChild!.attrs.allowedBlocks).toEqual(initial);
    button(__("Separator.Apply")).click();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.allowedBlocks).toEqual([
      ...initial,
      "core/code",
    ]);
    expect(undoDepth(canvas.view.state)).toBe(1);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.allowedBlocks).toEqual(initial);
    await open();
    for (const fieldset of dialog().querySelectorAll("fieldset")) {
      const category = fieldset.querySelector<HTMLInputElement>('input[type="checkbox"]')!;
      if (!category.checked || category.indeterminate) {
        category.click();
        await flush();
      }
    }
    button(__("Separator.Apply")).click();
    await flush();
    expect(canvas.getTree().blocks[0]!.attrs!.allowedBlocks).toBeUndefined();
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.allowedBlocks).toEqual(initial);
    await open();
    await search("zzzz-no-results");
    expect(dialog().querySelector('[role="status"]')!.textContent).toBe(
      __("AllowedBlocks.NoResults"),
    );
    checkbox(__("Separator.SelectAll")).click();
    await flush();
    expect(checkbox(__("Separator.SelectAll")).checked).toBe(true);
    button(__("Common.Cancel")).click();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.allowedBlocks).toEqual(initial);
    await open();
    await search("代码");
    checkbox(__("Separator.SelectAll")).click();
    await flush();
    button(__("Separator.Apply")).click();
    await flush();
    expect(canvas.getTree().blocks[0]!.attrs!.allowedBlocks).toBeUndefined();
    await open();
    await search("代码");
    checkbox(__("Separator.SelectAll")).click();
    await flush();
    button(__("Separator.Apply")).click();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.allowedBlocks).toEqual([]);
    await open();
    dialog()
      .querySelector<HTMLInputElement>('input[type="search"]')!
      .dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await vi.waitFor(() => expect(dialog()).toBeNull());
    expect(document.activeElement).toBe(opener());
    await open();
    canvas.view.dispatch(
      canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
        allowedBlocks: { source: "test" },
      }),
    );
    await flush();
    expect(
      [...dialog().querySelectorAll<HTMLInputElement>('input[type="checkbox"]')].every(
        (input) => input.disabled,
      ),
    ).toBe(true);
    expect(button(__("Separator.Apply")).disabled).toBe(true);
    button(__("Common.Cancel")).click();
    await flush();
    expect(opener().disabled).toBe(true);
    expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({
      text: "正文",
      citation: "作者",
      allowedBlocks: [],
    });
    expect(canvas.getTree().blocks[0]!.children).toEqual(originalChildren);
    canvas.destroy();
  });

  it("引用全局审阅显示区块间距、字号、最小高度、内边距四行并按选择提交", async () => {
    const context: MountContext = {
      apiBase: "/api",
      csrf: { header: "X-CSRF", token: "test" },
      user: { id: 1, name: "作者", capabilities: ["site:themes"] },
      locale: "zh-CN",
      page: { url: "/edit", title: "编辑", pluginId: "core" },
    };
    const { ui, canvas, store } = setup(
      {
        v: 1,
        blocks: [
          {
            id: "quote-global",
            type: "core/quote",
            attrs: {
              text: "正文",
              customBlockGap: "18px",
              minHeight: "240px",
              customFontSize: "23px",
            },
          },
        ],
      },
      (canvas) =>
        canvas.view.dispatch(
          canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
        ),
      nullMediaService,
      context,
    );
    const rows: readonly separatorGlobal.GlobalStyleReviewRow[] = [
      { id: "blockGap", current: "20px", next: "18px" },
      { id: "fontSize", current: "主题字号", next: "23px" },
      { id: "minHeight", current: "—", next: "240px" },
      { id: "padding", current: "20px 30px", next: "12px 16px 20px 24px" },
    ];
    const globals = separatorGlobal.blockGlobals(store);
    vi.spyOn(globals, "review").mockResolvedValue(rows);
    const apply = vi.spyOn(globals, "apply").mockReturnValue(true);
    ui.querySelector<HTMLButtonElement>(".npe-block-global > button")!.click();
    await flush();
    const labels = [...document.querySelectorAll(".npe-separator-review tbody th span")].map(
      (element) => element.textContent,
    );
    expect(labels).toEqual([
      __("DimensionsPanel.BlockSpacing"),
      __("TypographyPanel.FontSize"),
      __("DimensionsPanel.MinimumHeight"),
      __("Announce.Padding"),
    ]);
    const inputs = document.querySelectorAll<HTMLInputElement>(".npe-separator-review tbody input");
    inputs[1]!.click();
    await flush();
    document.querySelector<HTMLButtonElement>(".npe-separator-review-footer button")!.click();
    await flush();
    expect(apply).toHaveBeenCalledWith("quote-global", [rows[0], rows[2], rows[3]]);
    canvas.destroy();
  });

  it("父列表页签隔离编号与样式，保留空值和有符号起始值并响应绑定", async () => {
    const { ui, canvas, store } = setup(
      {
        v: 1,
        blocks: [
          {
            id: "list",
            type: "core/list",
            attrs: { ordered: true, type: "upper-roman", reversed: true },
            children: [{ id: "item", type: "core/list-item", attrs: { text: "本列表内容" } }],
          },
          { id: "outside", type: "core/paragraph", attrs: { text: "外部内容" } },
        ],
      },
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
      nullMediaService,
      {
        apiBase: "/api",
        csrf: { header: "X-CSRF", token: "test" },
        user: { id: 1, name: "admin", capabilities: ["site:themes", "html:unfiltered"] },
        locale: "zh-CN",
        page: { url: "/edit", title: "编辑", pluginId: "core" },
      },
    );
    render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
    const tabs = () => [
      ...ui.querySelectorAll<HTMLButtonElement>('.npe-list-inspector [role="tab"]'),
    ];
    const panels = () => [
      ...ui.querySelectorAll<HTMLElement>('.npe-list-inspector [role="tabpanel"]'),
    ];
    expect(tabs().map((tab) => tab.getAttribute("aria-selected"))).toEqual([
      "true",
      "false",
      "false",
    ]);
    expect(panels()[0]!.textContent).toContain("本列表内容");
    expect(panels()[0]!.textContent).not.toContain("外部内容");
    tabs()[0]!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }));
    await flush();
    expect(document.activeElement).toBe(tabs()[1]);
    expect(panels().map((panel) => panel.hidden)).toEqual([true, false, true]);
    const start = () => ui.querySelector<HTMLInputElement>('input[id$="-list-start"]')!;
    expect(start().value).toBe("");
    for (const value of ["0", "1", "-3", ""]) {
      start().value = value;
      start().dispatchEvent(new Event("input", { bubbles: true }));
      await flush();
      expect(canvas.getTree().blocks[0]!.attrs?.start).toBe(
        value === "" ? undefined : Number(value),
      );
    }
    const patch = async (values: Record<string, unknown>) => {
      const node = canvas.view.state.doc.firstChild!;
      // 模拟外部更新后明确重新选择父列表，普通文字光标现在会选中列表项。
      const tr = canvas.view.state.tr.setNodeMarkup(0, undefined, { ...node.attrs, ...values });
      canvas.view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, 0)));
      await flush();
    };
    await patch({ ordered: false, start: -3 });
    expect(start()).toBeNull();
    expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({
      type: "upper-roman",
      start: -3,
      reversed: true,
    });
    await patch({
      ordered: true,
      [BINDINGS_ATTR]: {
        start: { source: "test" },
        type: { source: "test" },
        reversed: { source: "test" },
      },
    });
    expect(start().value).toBe("-3");
    expect(start().disabled).toBe(true);
    expect(ui.querySelector<HTMLSelectElement>('select[id$="-list-type"]')!.disabled).toBe(true);
    expect(ui.querySelector<HTMLInputElement>('input[id$="-list-reversed"]')!.disabled).toBe(true);
    tabs()[1]!.dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true }));
    await flush();
    expect(panels().map((panel) => panel.hidden)).toEqual([true, true, false]);
    expect(panels()[2]!.querySelector(".npe-typography")).not.toBeNull();
    expect(panels()[2]!.querySelector('[id$="-anchor"]')).toBeNull();
    expect(panels()[1]!.querySelector('[id$="-anchor"]')).not.toBeNull();
    expect(panels()[2]!.querySelector(".npe-block-global")).toBeNull();
    const globalStyles = panels()[1]!.querySelector<HTMLElement>(".npe-block-global")!;
    const css = panels()[1]!.querySelector('textarea[id$="-custom-css"]')!;
    expect(globalStyles.closest("details")).toBe(css.closest("details"));
    expect(
      css.compareDocumentPosition(globalStyles) & Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();
    expect(
      ui.querySelector("#npe-list-ordered, #npe-list-type, #npe-list-reversed, #npe-list-start"),
    ).toBeNull();
    canvas.view.destroy();
  });

  it("父引用单栏外观默认显隐与变体兼容旧类，绑定不允许清理冲突类", async () => {
    const { ui, canvas, store } = setup(
      {
        v: 1,
        blocks: [
          {
            id: "quote",
            type: "core/quote",
            attrs: { text: "正文", citation: "作者", textAlign: "right", anchor: "quote-anchor" },
          },
        ],
      },
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
      nullMediaService,
      {
        apiBase: "/api",
        csrf: { header: "X-CSRF", token: "test" },
        user: { id: 1, name: "admin", capabilities: ["site:themes", "html:unfiltered"] },
        locale: "zh-CN",
        page: { url: "/edit", title: "编辑", pluginId: "core" },
      },
    );
    render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
    expect(ui.querySelector('[id$="-citation"]')).toBeNull();
    expect(ui.querySelector('[id$="-textAlign"]')).toBeNull();
    expect(ui.querySelector<HTMLInputElement>('input[id$="-anchor"]')!.value).toBe("quote-anchor");
    expect(ui.querySelector('[role="tablist"]')).toBeNull();
    expect(ui.querySelectorAll('.npe-styles input[type="radio"]')).toHaveLength(2);
    expect(canvas.getTree().blocks[0]!.attrs!.style).toBeUndefined();
    expect(ui.querySelectorAll('.npe-border input[type="number"]')).toHaveLength(2);
    expect(ui.querySelector(".npe-gradient-row")).not.toBeNull();
    expect(ui.querySelector('textarea[id$="-custom-css"]')).not.toBeNull();
    expect(ui.querySelector(".npe-block-global")!.closest("details")).not.toBeNull();
    expect(
      ui
        .querySelector(".npe-block-global")!
        .closest("details")!
        .contains(ui.querySelector('textarea[id$="-custom-css"]')),
    ).toBe(true);
    const dimensions = ui.querySelector(".npe-dimensions")!;
    expect(dimensions.textContent).toContain(__("Announce.Padding"));
    expect(dimensions.textContent).toContain(__("DimensionsPanel.Margin"));
    expect(dimensions.querySelector(".npe-gap-control")).not.toBeNull();
    expect(canvas.view.state.doc.firstChild!.attrs.layout).toBeUndefined();
    expect(ui.querySelector(".npe-layout")).toBeNull();
    expect(ui.querySelector('input[id$="-minHeight"]')).toBeNull();
    for (const name of ["customCss", "gradient", "customGradient", "minHeight"])
      expect(ui.querySelector(`:is(input,textarea,select)[id="npe-quote-${name}"]`)).toBeNull();
    expect(
      ui.querySelector("textarea#npe-quote-border, textarea#npe-quote-borderRadius"),
    ).toBeNull();
    const pick = async (value: string) => {
      ui.querySelector<HTMLInputElement>(`.npe-styles input[value="${value}"]`)!.click();
      await flush();
    };
    const patch = async (values: Record<string, unknown>) => {
      canvas.view.dispatch(
        canvas.view.state.tr.setNodeMarkup(0, undefined, {
          ...canvas.view.state.doc.firstChild!.attrs,
          ...values,
        }),
      );
      await flush();
    };
    const gap = () =>
      (canvas.view.nodeDOM(0) as HTMLElement).style.getPropertyValue("--np-child-block-gap");
    const gapField = () => ui.querySelector<HTMLElement>(".npe-gap-control")!;
    gapField().querySelector<HTMLButtonElement>("button")!.click();
    await flush();
    const gapInput = gapField().querySelector<HTMLInputElement>('input[type="number"]')!;
    gapInput.value = "12";
    gapInput.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    expect(gap()).toBe("12px");
    gapInput.value = "";
    gapInput.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    expect(gap()).toBe("");
    await patch({ blockGap: "20", customBlockGap: "12px" });
    expect(gap()).toBe("var(--np-spacing-20)");
    for (const invalid of ["-1px", "calc(1px + 2px)", "url(/x)", " 12px"]) {
      await patch({ blockGap: null, customBlockGap: invalid });
      expect(gap()).toBe("");
    }
    const copyGap = (blockGap: string | null, customBlockGap: string | null) =>
      pasteBlockStyles(
        canvas.codec,
        ["quote"],
        [{ id: "source-gap", type: "core/quote", attrs: { blockGap, customBlockGap } }],
      )(canvas.view.state, canvas.view.dispatch);
    copyGap(null, "2rem");
    expect(gap()).toBe("2rem");
    copyGap("20", null);
    expect(gap()).toBe("var(--np-spacing-20)");
    await patch({ [BINDINGS_ATTR]: { customBlockGap: { source: "test" } } });
    expect(
      [...gapField().querySelectorAll<HTMLInputElement | HTMLButtonElement>("input,button")].every(
        (field) => field.disabled,
      ),
    ).toBe(true);
    copyGap(null, "3rem");
    expect(gap()).toBe("var(--np-spacing-20)");
    await patch({ [BINDINGS_ATTR]: null });
    copyGap(null, null);
    expect(gap()).toBe("");
    await pick("plain");
    expect(canvas.view.state.doc.firstChild!.attrs.style).toBe("plain");
    await pick("default");
    expect(canvas.view.state.doc.firstChild!.attrs.style).toBe("default");
    await patch({ style: null, className: "author is-style-plain is-style-default" });
    expect(ui.querySelector<HTMLInputElement>('.npe-styles input[value="plain"]')!.checked).toBe(
      true,
    );
    await pick("default");
    expect(canvas.view.state.doc.firstChild!.attrs.className).toBe("author");
    await patch({
      style: null,
      className: "author is-style-plain",
      [BINDINGS_ATTR]: { className: { source: "test" } },
    });
    expect(
      [...ui.querySelectorAll<HTMLInputElement>(".npe-styles input")].every(
        (input) => input.disabled,
      ),
    ).toBe(true);
    expect(canvas.view.state.doc.firstChild!.attrs.className).toBe("author is-style-plain");
    await patch({
      style: null,
      className: "author",
      [BINDINGS_ATTR]: { className: { source: "test" } },
    });
    await pick("plain");
    expect(canvas.view.state.doc.firstChild!.attrs.className).toBe("author");
    await patch({ [BINDINGS_ATTR]: { style: { source: "test" } } });
    expect(
      [...ui.querySelectorAll<HTMLInputElement>(".npe-styles input")].every(
        (input) => input.disabled,
      ),
    ).toBe(true);
    expect(canvas.view.state.doc.firstChild!.attrs.citation).toBe("作者");
    canvas.view.destroy();
  });

  it("代码使用专用外观面板，保留可编辑语言且不展示文字对齐或首字下沉", async () => {
    const { ui, canvas, store } = setup(
      {
        v: 1,
        blocks: [
          { id: "code", type: "core/code", attrs: { text: "  <tag>\n\t&", language: "html" } },
        ],
      },
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
    );
    render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
    const language = ui.querySelector<HTMLInputElement>('input[id$="-language"]')!;
    expect(language.value).toBe("html");
    language.value = "xml";
    language.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.language).toBe("xml");
    expect(canvas.view.state.doc.firstChild!.textContent).toBe("  <tag>\n\t&");
    expect(ui.querySelector(".npe-typography")).not.toBeNull();
    expect(ui.querySelector(".npe-border")).not.toBeNull();
    for (const name of [
      "gradient",
      "customGradient",
      "border",
      "borderRadius",
      "blockWidth",
      "align",
      "dropCap",
    ])
      expect(
        ui.querySelector(`:is(input,textarea,select)[id="${language.id.slice(0, -8)}${name}"]`),
      ).toBeNull();
    expect(ui.textContent).not.toContain(__("TypographyPanel.DropCap"));
    canvas.view.destroy();
  });

  it.each(["core/separator", "core/paragraph", "core/heading", "core/code", "core/quote"])(
    "%s 额外 CSS 保留原文、校验、清空与撤销，绑定和权限控制编辑入口",
    async (type) => {
      const context: MountContext = {
        apiBase: "/api",
        csrf: { header: "X-CSRF", token: "test" },
        user: { id: 1, name: "admin", capabilities: ["html:unfiltered"] },
        locale: "zh-CN",
        page: { url: "/edit", title: "编辑", pluginId: "core" },
      };
      const { ui, canvas, store } = setup(
        { v: 1, blocks: [{ id: "separator-css", type, attrs: {} }] },
        (c) =>
          c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
        nullMediaService,
        context,
      );
      const field = () => ui.querySelector<HTMLTextAreaElement>('textarea[id$="-custom-css"]')!;
      const edit = async (value: string) => {
        field().value = value;
        field().dispatchEvent(new Event("input", { bubbles: true }));
        await flush();
      };
      const raw = "  border-bottom-style: dashed;\n opacity: 0.8;  ";
      await edit(raw);
      expect(canvas.view.state.doc.firstChild!.attrs.customCss).toBe(raw);
      expect(field().value).toBe(raw);
      expect(field().getAttribute("aria-invalid")).toBeNull();
      const nested =
        "letter-spacing:2.5px; & strong { color:rgb(18,52,86); } &:hover { letter-spacing:4.5px; } @media (min-width:600px) { & { word-spacing:6px; } }";
      await edit(nested);
      expect(field().getAttribute("aria-invalid")).toBeNull();
      expect(canvas.view.state.doc.firstChild!.attrs.customCss).toBe(nested);
      await edit("background-image: url(https://example.com/a);");
      expect(field().getAttribute("aria-invalid")).toBe("true");
      expect(ui.querySelector('[role="alert"]')).not.toBeNull();
      expect(
        canvas.view.dom
          .querySelector(`[class*="np-block-${type.slice(5)}"]`)!
          .getAttribute("style") ?? "",
      ).not.toContain("example.com");
      canvas.view.dispatch(closeHistory(canvas.view.state.tr));
      await edit("");
      expect(canvas.view.state.doc.firstChild!.attrs.customCss).toBeNull();
      expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
      await flush();
      expect(field().value).toBe("background-image: url(https://example.com/a);");
      const bound = canvas.view.state.tr.setNodeMarkup(0, undefined, {
        ...canvas.view.state.doc.firstChild!.attrs,
        customCss: raw,
        [BINDINGS_ATTR]: { customCss: { source: "test" } },
      });
      canvas.view.dispatch(bound.setSelection(NodeSelection.create(bound.doc, 0)));
      await flush();
      expect(field().disabled).toBe(true);
      render(<BlockPanel store={{ ...store, context: null }} announce={() => {}} />, ui);
      expect(ui.querySelector('textarea[id$="-custom-css"]')).toBeNull();
      expect(ui.textContent).toContain(__("Separator.CssRemovedOnSave"));
      canvas.view.destroy();
    },
  );

  it("分隔符全局应用支持读取重试、半选、全选、空选禁用与应用后焦点返回", async () => {
    const rows: readonly separatorGlobal.GlobalStyleReviewRow[] = [
      { id: "gradient", current: "—", next: "linear-gradient(90deg,#123 0%,#fff 100%)" },
      { id: "background", current: "#fff", next: "#f00" },
      { id: "margin", current: "—", next: "12px — 30px —" },
    ];
    const review = vi.fn().mockRejectedValueOnce(new Error("offline")).mockResolvedValue(rows);
    const apply = vi.fn().mockReturnValueOnce(false).mockReturnValue(true);
    const context: MountContext = {
      apiBase: "/api",
      csrf: { header: "X-CSRF", token: "test" },
      user: { id: 1, name: "admin", capabilities: ["site:themes"] },
      locale: "zh-CN",
      page: { url: "/edit", title: "编辑", pluginId: "core" },
    };
    const { ui, canvas, store } = setup(
      {
        v: 1,
        blocks: [
          {
            id: "block-global",
            type: "core/separator",
            attrs: { customBackgroundColor: "#f00" },
          },
        ],
      },
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
      nullMediaService,
      context,
    );
    vi.spyOn(separatorGlobal.blockGlobals(store), "review").mockImplementation(review);
    vi.spyOn(separatorGlobal.blockGlobals(store), "apply").mockImplementation(apply);
    const opener = ui.querySelector<HTMLButtonElement>(".npe-block-global > button")!;
    expect(opener.disabled).toBe(false);
    opener.focus();
    opener.click();
    await flush();
    expect(document.querySelector('[role="dialog"] [role="alert"]')).not.toBeNull();
    document.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await flush();
    const checkboxes = () => [
      ...document.querySelectorAll<HTMLInputElement>('[role="dialog"] input[type="checkbox"]'),
    ];
    expect(checkboxes().every((input) => input.checked)).toBe(true);
    checkboxes()[1]!.click();
    await flush();
    expect(checkboxes()[0]!.indeterminate).toBe(true);
    expect(checkboxes().at(-1)!.indeterminate).toBe(true);
    checkboxes()[0]!.click();
    await flush();
    expect(checkboxes().every((input) => input.checked)).toBe(true);
    checkboxes().at(-1)!.click();
    await flush();
    const submit = () =>
      document.querySelector<HTMLButtonElement>(".npe-separator-review-footer button")!;
    expect(submit().disabled).toBe(true);
    checkboxes()[2]!.click();
    await flush();
    submit().click();
    await flush();
    expect(apply).toHaveBeenCalledWith("block-global", [rows[1]]);
    expect(document.querySelector('[role="dialog"] [role="alert"]')).not.toBeNull();
    document.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await flush();
    submit().click();
    await flush();
    expect(apply).toHaveBeenLastCalledWith("block-global", rows);
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(document.activeElement).toBe(opener);
    let finish: (value: readonly separatorGlobal.GlobalStyleReviewRow[]) => void = () => {};
    review.mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          finish = resolve;
        }),
    );
    opener.click();
    await flush();
    expect(document.querySelector('[role="dialog"] [role="status"]')).not.toBeNull();
    document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await new Promise((resolve) => setTimeout(resolve, 220));
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    finish(rows);
    await flush();
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(document.activeElement).toBe(opener);
    canvas.view.destroy();
  });

  it.each(["core/paragraph", "core/heading", "core/code"])(
    "%s 高级面板展示五行全局确认、按所选行应用并返回焦点",
    async (type) => {
      const context: MountContext = {
        apiBase: "/api",
        csrf: { header: "X-CSRF", token: "test" },
        user: { id: 1, name: "admin", capabilities: ["site:themes", "html:unfiltered"] },
        locale: "zh-CN",
        page: { url: "/edit", title: "编辑", pluginId: "core" },
      };
      const { ui, canvas, store } = setup(
        {
          v: 1,
          blocks: [
            {
              id: "text-global",
              type,
              attrs: {
                text: "参考文本",
                customBackgroundColor: "#ffcc00",
                customTextColor: "#234567",
                customFontSize: "21px",
                lineHeight: "1.6",
                customMarginTop: "12px",
              },
            },
          ],
        },
        (c) =>
          c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
        nullMediaService,
        context,
      );
      const rows: readonly separatorGlobal.GlobalStyleReviewRow[] = [
        { id: "background", current: "—", next: "#ffcc00" },
        { id: "color", current: "—", next: "#234567" },
        { id: "fontSize", current: "—", next: "21px" },
        { id: "lineHeight", current: "—", next: "1.6" },
        { id: "margin", current: "—", next: "12px — — —" },
      ];
      vi.spyOn(separatorGlobal.blockGlobals(store), "review").mockResolvedValue(rows);
      const apply = vi.spyOn(separatorGlobal.blockGlobals(store), "apply").mockReturnValue(true);
      const opener = ui.querySelector<HTMLButtonElement>(".npe-block-global > button")!;
      opener.focus();
      opener.click();
      await flush();
      expect(document.querySelectorAll(".npe-separator-review tbody tr")).toHaveLength(5);
      expect(document.querySelector('[role="dialog"]')?.textContent).toContain(
        `全局应用 ${type === "core/heading" ? "标题" : type === "core/code" ? "代码" : "段落"} 样式`,
      );
      expect(document.querySelector(".npe-separator-review")?.textContent).toContain(
        __("TextGlobal.TextColor"),
      );
      const table = document.querySelector<HTMLTableElement>(".npe-separator-review")!;
      expect(table.querySelector("colgroup")).toBeNull();
      expect(table.getAttribute("role")).toBeNull();
      expect(table.querySelectorAll('tbody th[scope="row"]')).toHaveLength(5);
      const bodyRows = Array.from(table.querySelectorAll<HTMLTableRowElement>("tbody tr"));
      const checkbox = table.querySelectorAll<HTMLInputElement>("tbody input");
      const selections = () => Array.from(checkbox).map((input) => input.checked);
      const key = async (value: string) => {
        document.activeElement!.dispatchEvent(
          new KeyboardEvent("keydown", { key: value, bubbles: true, cancelable: true }),
        );
        await flush();
      };
      expect(bodyRows.map((row) => row.tabIndex)).toEqual([0, -1, -1, -1, -1]);
      bodyRows[1]!.querySelector("th")!.click();
      await flush();
      expect(selections()).toEqual([true, false, true, true, true]);
      expect(document.activeElement).toBe(bodyRows[1]);
      expect(bodyRows[1]!.getAttribute("aria-selected")).toBe("false");
      await key("ArrowDown");
      expect(document.activeElement).toBe(bodyRows[2]);
      expect(selections()).toEqual([true, false, true, true, true]);
      await key(" ");
      expect(selections()).toEqual([true, false, false, true, true]);
      await key("ArrowUp");
      await key(" ");
      expect(selections()).toEqual([true, true, false, true, true]);
      await key("ArrowUp");
      await key("ArrowUp");
      expect(document.activeElement).toBe(bodyRows[0]);
      for (let index = 0; index < 5; index++) await key("ArrowDown");
      expect(document.activeElement).toBe(bodyRows[4]);
      expect(bodyRows.map((row) => row.tabIndex)).toEqual([-1, -1, -1, -1, 0]);
      await key(" ");
      expect(selections()).toEqual([true, true, false, true, false]);
      // 输入框点击只切换一次；所有原生复选框仍有可访问名称。
      checkbox[2]!.click();
      await flush();
      expect(selections()).toEqual([true, true, true, true, false]);
      expect(Array.from(checkbox).every((input) => !!input.getAttribute("aria-label"))).toBe(true);
      const headerAll = table.querySelector<HTMLInputElement>("thead input")!;
      const footerAll = document.querySelector<HTMLInputElement>(
        ".npe-separator-review-footer input",
      )!;
      expect(headerAll.indeterminate).toBe(true);
      expect(footerAll.indeterminate).toBe(true);
      headerAll.click();
      await flush();
      expect(selections()).toEqual([true, true, true, true, true]);
      headerAll.click();
      await flush();
      expect(selections()).toEqual([false, false, false, false, false]);
      expect(
        document.querySelector<HTMLButtonElement>(".npe-separator-review-footer button")!.disabled,
      ).toBe(true);
      footerAll.click();
      await flush();
      checkbox[0]!.click();
      await flush();
      document.querySelector<HTMLButtonElement>(".npe-separator-review-footer button")!.click();
      await flush();
      expect(apply).toHaveBeenCalledWith("text-global", rows.slice(1));
      expect(document.querySelector('[role="dialog"]')).toBeNull();
      expect(document.activeElement).toBe(opener);
      canvas.view.destroy();
    },
  );

  it.each(["core/paragraph", "core/heading"])(
    "%s 十四行审阅保持参考顺序，可取消并独立选择字体样式与粗细",
    async (type) => {
      const context: MountContext = {
        apiBase: "/api",
        csrf: { header: "X-CSRF", token: "test" },
        user: { id: 1, name: "admin", capabilities: ["site:themes"] },
        locale: "zh-CN",
        page: { url: "/edit", title: "编辑", pluginId: "core" },
      };
      const attrs = {
        text: "完整文字",
        customGradient: "linear-gradient(#000,#fff)",
        fontFamily: "body",
        fontStyle: "italic",
        fontWeight: "700",
        align: "left",
        padding: "20",
        customPaddingLeft: "5px",
      };
      const { ui, canvas, store } = setup(
        { v: 1, blocks: [{ id: "thirteen", type, attrs }] },
        (c) =>
          c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
        nullMediaService,
        context,
      );
      const rows: readonly separatorGlobal.GlobalStyleReviewRow[] = [
        { id: "gradient", current: "—", next: "linear-gradient(#000,#fff)" },
        { id: "background", current: "—", next: "#ffcc00" },
        { id: "color", current: "—", next: "#234567" },
        { id: "fontFamily", current: "—", next: "正文" },
        { id: "fontSize", current: "—", next: "21px" },
        { id: "fontStyle", current: "—", next: "italic" },
        { id: "fontWeight", current: "—", next: "700" },
        { id: "lineHeight", current: "—", next: "1.6" },
        { id: "margin", current: "—", next: "12px — — —" },
        { id: "padding", current: "—", next: "8px 8px 8px 5px" },
        { id: "textAlign", current: "—", next: "left" },
        { id: "textDecoration", current: "—", next: "underline" },
        { id: "textTransform", current: "—", next: "uppercase" },
        { id: "letterSpacing", current: "—", next: "1.2px" },
      ];
      vi.spyOn(separatorGlobal.blockGlobals(store), "review").mockResolvedValue(rows);
      const apply = vi.spyOn(separatorGlobal.blockGlobals(store), "apply").mockReturnValue(true);
      const opener = ui.querySelector<HTMLButtonElement>(".npe-block-global > button")!;
      opener.focus();
      opener.click();
      await flush();
      expect(
        Array.from(document.querySelectorAll('tbody th[scope="row"]')).map(
          (cell) => cell.textContent,
        ),
      ).toEqual([
        __("GradientRow.Gradient"),
        __("Separator.BackgroundColor"),
        __("TextGlobal.TextColor"),
        __("TypographyPanel.Font"),
        __("TypographyPanel.FontSize"),
        __("TextGlobal.FontStyle"),
        __("TextGlobal.FontWeight"),
        __("TypographyPanel.LineHeight"),
        __("Separator.Margin"),
        __("Announce.Padding"),
        __("TextGlobal.TextAlign"),
        __("TextGlobal.TextDecoration"),
        __("TypographyPanel.LetterCase"),
        __("TypographyPanel.LetterSpacing"),
      ]);
      expect(document.querySelectorAll("tbody input:checked")).toHaveLength(14);
      const firstRow = document.querySelector<HTMLTableRowElement>("tbody tr")!;
      firstRow.focus();
      const key = async (value: string) => {
        document.activeElement!.dispatchEvent(
          new KeyboardEvent("keydown", { key: value, bubbles: true, cancelable: true }),
        );
        await flush();
      };
      await key("ArrowDown");
      await key("ArrowUp");
      expect(document.activeElement).toBe(firstRow);
      await key(" ");
      expect(document.querySelector<HTMLInputElement>("thead input")!.indeterminate).toBe(true);
      expect(firstRow.getAttribute("aria-selected")).toBe("false");
      await key(" ");
      document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
      await new Promise((resolve) => setTimeout(resolve, 220));
      expect(document.querySelector('[role="dialog"]')).toBeNull();
      expect(apply).not.toHaveBeenCalled();
      expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[0]!.attrs).toMatchObject(attrs);
      expect(document.activeElement).toBe(opener);
      opener.click();
      await flush();
      document.querySelector<HTMLInputElement>(".npe-separator-review thead input")!.click();
      await flush();
      const checkbox = document.querySelectorAll<HTMLInputElement>(
        ".npe-separator-review tbody input",
      );
      checkbox[5]!.click();
      await flush();
      checkbox[6]!.click();
      await flush();
      checkbox[5]!.click();
      await flush();
      checkbox[9]!.click();
      await flush();
      checkbox[10]!.click();
      await flush();
      expect(
        Array.from(checkbox)
          .filter((input) => input.checked)
          .map((input) => input.getAttribute("aria-label")),
      ).toEqual([__("TextGlobal.FontWeight"), __("Announce.Padding"), __("TextGlobal.TextAlign")]);
      document.querySelector<HTMLButtonElement>(".npe-separator-review-footer button")!.click();
      await flush();
      expect(apply).toHaveBeenCalledWith("thirteen", [rows[6], rows[9], rows[10]]);
      expect(document.activeElement).toBe(opener);
      canvas.view.destroy();
    },
  );

  it("原生视频封面可设置、替换、移除和拖放海报，撤销及异步权限保护保持有效", async () => {
    const image: MediaInfo = {
      id: 71,
      url: "/poster.jpg",
      mimeType: "image/jpeg",
      title: "海报",
      alt: "",
      fileName: "poster.jpg",
    };
    const pick = vi.fn<MediaService["pick"]>().mockResolvedValue([image]);
    const upload = vi
      .fn<MediaService["upload"]>()
      .mockResolvedValue({ ...image, url: "/uploaded.jpg" });
    const { ui, canvas, store } = setup(
      {
        v: 1,
        blocks: [
          {
            id: "cover",
            type: "core/cover",
            attrs: { src: "/cover.mp4", backgroundType: "video", media: 7 },
            children: [{ id: "inner", type: "core/paragraph", attrs: { text: "封面" } }],
          },
          { id: "other", type: "core/paragraph", attrs: { text: "邻块" } },
        ],
      },
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
      { ...nullMediaService, canPick: true, canUpload: true, pick, upload },
    );
    const attrs = () => canvas.view.state.doc.firstChild!.attrs;
    const buttons = () => ui.querySelectorAll<HTMLButtonElement>(".npe-poster__actions button");
    const patch = async (values: Record<string, unknown>) => {
      const tr = canvas.view.state.tr;
      for (const [name, value] of Object.entries(values)) tr.setNodeAttribute(0, name, value);
      canvas.view.dispatch(tr);
      await flush();
    };
    const drop = async (file: File) => {
      const event = new Event("drop", { bubbles: true, cancelable: true });
      Object.defineProperty(event, "dataTransfer", { value: { files: [file] } });
      ui.querySelector(".npe-poster")!.dispatchEvent(event);
      await flush();
    };
    try {
      await flush();
      expect(buttons()).toHaveLength(1);
      expect(buttons()[0]!.textContent).toBe(__("VideoSettings.SetPoster"));
      buttons()[0]!.click();
      await flush();
      expect(pick).toHaveBeenCalledWith({ mime: "image/", title: __("Cover.SelectPosterImage") });
      expect(attrs()).toMatchObject({
        poster: "/poster.jpg",
        src: "/cover.mp4",
        media: 7,
        backgroundType: "video",
      });
      expect(
        ui.querySelector<HTMLImageElement>(".npe-poster__preview img")!.getAttribute("src"),
      ).toBe("/poster.jpg");
      pick.mockResolvedValueOnce([{ ...image, url: "/replacement.jpg" }]);
      ui.querySelector<HTMLButtonElement>(".npe-poster__preview")!.click();
      await flush();
      expect(attrs().poster).toBe("/replacement.jpg");
      expect(buttons()[0]!.textContent).toBe(__("ImageReplace.Replace"));
      expect(buttons()[1]!.textContent).toBe(__("MediaControl.Remove"));
      buttons()[1]!.click();
      await flush();
      expect(attrs().poster).toBe("");
      expect(document.activeElement).toBe(buttons()[0]);
      expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
      await flush();
      expect(attrs().poster).toBe("/replacement.jpg");
      await drop(new File(["image"], "poster.jpg", { type: "image/jpeg" }));
      expect(upload).toHaveBeenCalledTimes(1);
      expect(attrs().poster).toBe("/uploaded.jpg");
      await drop(new File(["video"], "bad.mp4", { type: "video/mp4" }));
      expect(upload).toHaveBeenCalledTimes(1);
      upload.mockRejectedValueOnce(new Error("upload"));
      await drop(new File(["image"], "poster.jpg", { type: "image/jpeg" }));
      expect(ui.textContent).toContain(__("Files.UploadFailed"));
      let finishUpload: (value: MediaInfo) => void = () => {};
      upload.mockImplementationOnce(
        () =>
          new Promise((resolve) => {
            finishUpload = resolve;
          }),
      );
      await drop(new File(["image"], "poster.jpg", { type: "image/jpeg" }));
      await patch({ src: "/other.mp4" });
      finishUpload(image);
      await flush();
      expect(attrs().poster).toBe("/uploaded.jpg");
      await patch({ src: "/cover.mp4" });
      for (const result of [
        null,
        [{ ...image, mimeType: "video/mp4" }],
        [{ ...image, url: "javascript:alert(1)" }],
      ]) {
        pick.mockResolvedValueOnce(result);
        buttons()[0]!.click();
        await flush();
        expect(attrs().poster).toBe("/uploaded.jpg");
      }
      pick.mockRejectedValueOnce(new Error("picker"));
      buttons()[0]!.click();
      await flush();
      expect(ui.textContent).toContain(__("MediaControl.CouldNotOpenThePicker"));
      let finish: (value: readonly MediaInfo[]) => void = () => {};
      const deferPicker = async () => {
        pick.mockImplementationOnce(
          () =>
            new Promise((resolve) => {
              finish = resolve;
            }),
        );
        buttons()[0]!.click();
        await flush();
        expect(buttons()[0]!.disabled).toBe(true);
      };
      await deferPicker();
      await patch({ backgroundType: "image" });
      finish([image]);
      await flush();
      expect(attrs().poster).toBe("/uploaded.jpg");
      expect(ui.querySelector(".npe-poster")).toBeNull();
      await patch({ backgroundType: "video" });
      await deferPicker();
      await patch({ [BINDINGS_ATTR]: { poster: { source: "test" } } });
      finish([image]);
      await flush();
      expect(attrs().poster).toBe("/uploaded.jpg");
      expect([...buttons()].every((button) => button.disabled)).toBe(true);
      await drop(new File(["image"], "poster.jpg", { type: "image/jpeg" }));
      expect(upload).toHaveBeenCalledTimes(3);
      await patch({ [BINDINGS_ATTR]: {} });
      await deferPicker();
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(
          TextSelection.create(
            canvas.view.state.doc,
            canvas.view.state.doc.firstChild!.nodeSize + 1,
          ),
        ),
      );
      // 选择离开后立即切回，同一次异步结果仍然无效。
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
      );
      await flush();
      finish([image]);
      await flush();
      expect(attrs().poster).toBe("/uploaded.jpg");
      await deferPicker();
      canvas.view.setProps({ editable: () => false });
      store.notify();
      finish([image]);
      await flush();
      expect(attrs().poster).toBe("/uploaded.jpg");
      expect([...buttons()].every((button) => button.disabled)).toBe(true);
      canvas.view.setProps({ editable: () => true });
      await patch({ backgroundType: "embed-video" });
      expect(ui.querySelector(".npe-poster")).toBeNull();
      await patch({ backgroundType: "video", useFeaturedImage: true });
      expect(ui.querySelector(".npe-poster")).toBeNull();
      expect(canvas.getTree().blocks[1]!.attrs).toEqual({ text: "邻块" });
    } finally {
      canvas.view.destroy();
    }
  });

  it("视频设置可改播放策略和海报，异步选图不污染邻块，绑定属性保持禁用", async () => {
    const image: MediaInfo = {
      id: 71,
      url: "/poster.jpg",
      mimeType: "image/jpeg",
      title: "海报",
      alt: "",
      fileName: "poster.jpg",
    };
    const pick = vi.fn<MediaService["pick"]>().mockResolvedValue([image]);
    const { ui, canvas } = setup(
      {
        v: 1,
        blocks: [
          {
            id: "v",
            type: "core/video",
            attrs: { src: "/v.mp4", media: 7, pluginHint: { keep: true } },
          },
          { id: "p", type: "core/paragraph", attrs: { text: "邻块" } },
        ],
      },
      (c) =>
        c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
      { ...nullMediaService, canPick: true, pick },
    );
    const control = (name: string) =>
      ui.querySelector<HTMLInputElement>(`.npe-video-settings input[id$='-${name}']`)!;
    expect(control("playsInline").checked).toBe(true);
    expect(control("controls").checked).toBe(true);
    for (const name of ["autoplay", "loop"]) {
      control(name).click();
      await flush();
    }
    expect(control("muted").checked).toBe(true);
    expect(control("muted").disabled).toBe(true);
    expect(control("playsInline").checked).toBe(true);
    expect(control("playsInline").disabled).toBe(true);
    const preload = ui.querySelector<HTMLSelectElement>("select[id$='-preload']")!;
    preload.value = "none";
    preload.dispatchEvent(new Event("change", { bubbles: true }));
    await flush();
    const settings = ui.querySelector(".npe-video-settings")!;
    (settings.querySelector("button") as HTMLButtonElement).click();
    await flush();
    expect(pick).toHaveBeenCalledWith({ mime: "image/" });
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[0]!.attrs).toMatchObject({
      src: "/v.mp4",
      media: 7,
      autoplay: true,
      loop: true,
      muted: true,
      preload: "none",
      poster: "/poster.jpg",
      pluginHint: { keep: true },
    });
    pick.mockResolvedValueOnce([{ ...image, id: 72, url: "/replacement.jpg" }]);
    (settings.querySelector("button") as HTMLButtonElement).click();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.poster).toBe("/replacement.jpg");
    (settings.querySelectorAll("button")[1] as HTMLButtonElement).click();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.poster).toBe("");
    let finish: (value: readonly MediaInfo[]) => void = () => {};
    pick.mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          finish = resolve;
        }),
    );
    (settings.querySelector("button") as HTMLButtonElement).click();
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(
        TextSelection.create(canvas.view.state.doc, canvas.view.state.doc.firstChild!.nodeSize + 1),
      ),
    );
    await flush();
    finish([image]);
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.poster).toBe("");
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[1]!.attrs).toEqual({
      text: "邻块",
    });
    const node = canvas.view.state.doc.firstChild!;
    const bound = canvas.view.state.tr.setNodeMarkup(0, undefined, {
      ...node.attrs,
      [BINDINGS_ATTR]: { playsInline: { source: "test" }, poster: { source: "test" } },
    });
    canvas.view.dispatch(bound.setSelection(NodeSelection.create(bound.doc, 0)));
    await flush();
    expect(control("playsInline").disabled).toBe(true);
    expect(ui.querySelector<HTMLButtonElement>(".npe-video-settings button")!.disabled).toBe(true);
    control("controls").click();
    await flush();
    expect(canvas.view.state.doc.firstChild!.attrs.controls).toBe(false);
    expect(ui.querySelector(".npe-video-settings")).toBeNull();
  });

  it.each(["core/separator", "core/paragraph", "core/heading", "core/code", "core/quote"])(
    "%s 梯度保留独立纯色，背景全部重置遵守梯度绑定",
    async (type) => {
      const { ui, canvas, store } = setup(
        {
          v: 1,
          blocks: [
            {
              id: "separator",
              type,
              attrs: {
                customBackgroundColor: "#123456",
                customGradient: "linear-gradient(#f00,#00f)",
              },
            },
          ],
        },
        (c) =>
          c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
      );
      render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
      const section = () =>
        ui.querySelector<HTMLElement>('section[aria-labelledby$="-background-heading"]')!;
      const gradient = () =>
        section().querySelector<HTMLButtonElement>(".npe-gradient-row > button")!;
      gradient().click();
      await flush();
      const angle = document.querySelector<HTMLInputElement>(".npe-gradient__angle input")!;
      angle.value = "90";
      angle.dispatchEvent(new Event("input", { bubbles: true }));
      await flush();
      expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({
        customBackgroundColor: "#123456",
        gradient: null,
        customGradient: "linear-gradient(90deg,rgb(255,0,0) 0%,rgb(0,0,255) 100%)",
      });
      document
        .querySelector(".npe-gradient__dial")!
        .dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
      await flush();
      const bind = (bound: boolean) => {
        const tr = canvas.view.state.tr.setNodeMarkup(0, undefined, {
          ...canvas.view.state.doc.firstChild!.attrs,
          [BINDINGS_ATTR]: bound ? { customGradient: { source: "test" } } : {},
        });
        canvas.view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, 0)));
      };
      const reset = async () => {
        section().querySelector<HTMLButtonElement>(".npe-typography__heading button")!.click();
        await flush();
        [...document.querySelectorAll<HTMLButtonElement>('.npe-c-menu [role="menuitem"]')]
          .find((item) => item.textContent === __("BindingsPanel.ResetAll"))!.click();
        await flush();
      };
      bind(true);
      await flush();
      expect(gradient().disabled).toBe(true);
      await reset();
      expect(canvas.view.state.doc.firstChild!.attrs.customBackgroundColor).toBeNull();
      expect(canvas.view.state.doc.firstChild!.attrs.customGradient).toBe(
        "linear-gradient(90deg,rgb(255,0,0) 0%,rgb(0,0,255) 100%)",
      );
      bind(false);
      await flush();
      await reset();
      expect(canvas.view.state.doc.firstChild!.attrs.customGradient).toBeNull();
      canvas.view.destroy();
    },
  );

  it.each(["core/paragraph", "core/heading", "core/code"])(
    "%s 边框与圆角真实控件保留模式、单位、颜色、绑定及独立撤销",
    async (type) => {
      const initial = {
        text: "边框正文",
        border: { width: "2px", style: "solid", color: "#778899" },
        borderRadius: { all: "5px" },
        future: { keep: true },
      };
      const { ui, canvas, store } = setup(
        { v: 1, blocks: [{ id: "border", type, attrs: initial }] },
        (c) =>
          c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 0))),
      );
      render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
      const section = () => ui.querySelector<HTMLElement>(".npe-border")!;
      const input = (id: string) =>
        section().querySelector<HTMLInputElement>(`input[id$="${id}"]`)!;
      const click = async (element: HTMLElement) => {
        element.click();
        await flush();
      };
      const change = async (element: HTMLInputElement, value: string) => {
        element.value = value;
        element.dispatchEvent(new Event("input", { bubbles: true }));
        await flush();
      };
      const node = () => canvas.view.state.doc.firstChild!;
      expect(
        section().querySelector<HTMLInputElement>(".npe-border__edges input[type=range]")!.max,
      ).toBe("100");
      expect(
        section().querySelector<HTMLInputElement>(".npe-border__radius input[type=range]")!.max,
      ).toBe("300");
      expect(input("-border").min).toBe("0");
      expect(input("-border").max).toBe("");
      expect(input("-border").step).toBe("1");

      await click(
        section().querySelector<HTMLButtonElement>(".npe-border__edges .npe-border__label button")!,
      );
      await click(
        section().querySelector<HTMLButtonElement>(
          ".npe-border__radius .npe-border__label button",
        )!,
      );
      expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[0]!.attrs).toEqual(initial);
      await change(input("-borderTop"), "3");
      expect(node().attrs.borderTop).toMatchObject({
        width: "3px",
        style: "solid",
        color: "#778899",
      });
      expect(node().attrs.border).toBeNull();
      expect(node().attrs.borderRight).toEqual({ width: "2px", style: "solid", color: "#778899" });
      const unit = input("-borderTop").parentElement!.querySelector<HTMLSelectElement>("select")!;
      unit.value = "em";
      unit.dispatchEvent(new Event("change", { bubbles: true }));
      await flush();
      expect(node().attrs.borderTop.width).toBe("3em");
      await change(
        section().querySelector<HTMLInputElement>(".npe-border__edge input[type=range]")!,
        "4",
      );
      expect(node().attrs.borderTop.width).toBe("4em");
      await click(section().querySelector<HTMLButtonElement>(".npe-border__color")!);
      await click(document.querySelectorAll<HTMLButtonElement>(".npe-border__styles button")[1]!);
      expect(node().attrs.borderTop.style).toBe("dashed");
      await click(document.querySelector<HTMLButtonElement>(".npe-color-palette__option")!);
      expect(node().attrs.borderTop.color).toBe("var:preset|color|primary");
      // 按层关闭嵌套弹层，焦点仍留在当前边框控件。
      document.activeElement!.dispatchEvent(
        new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
      );
      await flush();
      await change(input("-radius-topLeft"), "8");
      expect(node().attrs.borderRadius).toEqual({
        topLeft: "8px",
        topRight: "5px",
        bottomLeft: "5px",
        bottomRight: "5px",
      });
      const bind = (active: boolean) => {
        const tr = canvas.view.state.tr.setNodeAttribute(
          0,
          BINDINGS_ATTR,
          active ? { borderTop: { source: "test" }, borderRadius: { source: "test" } } : {},
        );
        canvas.view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, 0)));
      };
      await change(input("-borderRight"), "1");
      bind(true);
      await flush();
      expect(input("-borderTop").disabled).toBe(true);
      expect(input("-borderRight").disabled).toBe(false);
      expect(input("-radius-topLeft").disabled).toBe(true);
      const reset = async () => {
        await click(section().querySelector<HTMLButtonElement>(".npe-typography__heading button")!);
        const options = [
          ...document.querySelectorAll<HTMLButtonElement>('.npe-c-menu [role="menuitem"]'),
        ];
        await click(options.at(-1)!);
      };
      await reset();
      expect(node().attrs.borderTop.width).toBe("4em");
      expect(node().attrs.borderRadius.topLeft).toBe("8px");
      bind(false);
      await flush();
      await reset();
      expect(node().attrs.borderTop).toBeNull();
      expect(node().attrs.border).toBeNull();
      expect(node().attrs.borderRadius).toBeNull();
      expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
      await flush();
      expect(node().attrs.borderRadius.topLeft).toBe("8px");
      expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[0]!.attrs).toMatchObject({
        text: "边框正文",
        future: { keep: true },
      });
      const beforeModes = canvas.getTree();
      await click(
        section().querySelector<HTMLButtonElement>(".npe-border__edges .npe-border__label button")!,
      );
      await click(
        section().querySelector<HTMLButtonElement>(
          ".npe-border__radius .npe-border__label button",
        )!,
      );
      expect(canvas.getTree()).toEqual(beforeModes);
      await change(input("-border"), "6");
      expect(node().attrs.border).toMatchObject({
        width: "6em",
        style: "dashed",
        color: "var:preset|color|primary",
      });
      expect(node().attrs.borderTop).toBeNull();
      await change(input("-radius-all"), "9");
      expect(node().attrs.borderRadius).toEqual({ all: "9px" });
      await click(section().querySelector<HTMLButtonElement>(".npe-border__color")!);
      // 一级色板直接可用，仅自定义颜色打开第二级取色器。
      expect(
        document.querySelectorAll(".npe-border__popover .npe-color-palette__option").length,
      ).toBeGreaterThan(0);
      await click(
        document.querySelector<HTMLButtonElement>(
          ".npe-border__popover .npe-color-palette__preview",
        )!,
      );
      expect(document.querySelector(".npe-color-palette__picker")).not.toBeNull();
      document.activeElement!.dispatchEvent(
        new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
      );
      await flush();
      expect(document.activeElement).toBe(
        document.querySelector(".npe-border__popover .npe-color-palette__preview"),
      );
      await click(
        document.querySelector<HTMLButtonElement>(
          ".npe-border__popover > .npe-c-popover__content > button",
        )!,
      );
      expect(node().attrs.border).toEqual({ width: "6em" });
      expect(node().attrs.borderRadius).toEqual({ all: "9px" });
      document.activeElement!.dispatchEvent(
        new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
      );
      await flush();
      expect(document.activeElement).toBe(section().querySelector(".npe-border__color"));
      await click(section().querySelector<HTMLButtonElement>(".npe-typography__heading button")!);
      const toggle = (index: number) =>
        document.querySelectorAll<HTMLButtonElement>(".npe-c-menu__item")[index]!;
      await click(toggle(0));
      await click(toggle(1));
      expect(section().querySelectorAll("input")).toHaveLength(0);
      const hidden = canvas.getTree();
      await click(toggle(0));
      await click(toggle(1));
      expect(section().querySelectorAll("input[type=number]")).toHaveLength(2);
      expect(canvas.getTree()).toEqual(hidden);
      canvas.view.destroy();
    },
  );

  it("标题头部显示当前级别，属性组不重复提供正文或级别控件", () => {
    const { ui } = setup(THREE, (c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 4))),
    );
    expect(ui.querySelector(".npe-insp__title strong")!.textContent).toBe("二级标题");
    expect(ui.querySelector(".npe-insp__title span")!.textContent).toBe("第 2 个区块");
    expect(ui.querySelector("input[type=number]")).toBeNull();
    expect(ui.querySelector("textarea")).toBeNull();
  });

  it("supports：样式变体、对齐、颜色、间距、锚点都落到属性上，画布带同样的类", async () => {
    const { ui, canvas, store, said } = setup(THREE, (c) =>
      c.view.dispatch(c.view.state.tr.setSelection(NodeSelection.create(c.view.state.doc, 6))),
    );
    expect(ui.querySelector(".npe-insp__title strong")!.textContent).toBe("组");
    // 样式变体
    const boxed = ui.querySelector<HTMLInputElement>('.npe-style input[value="boxed"]')!;
    boxed.click();
    await flush();
    // 对齐：分段里的「宽」
    const wide = [...ui.querySelectorAll<HTMLInputElement>("input[type=radio]")].find(
      (i) => i.value === "wide",
    )!;
    wide.click();
    await flush();
    // 背景色：第二个圆点（第一个是无）
    const swatches = ui.querySelectorAll<HTMLElement>('[aria-label="背景"] [role=radio]');
    expect(swatches[0]!.getAttribute("aria-label")).toBe("无");
    swatches[1]!.click();
    await flush();
    // 内边距
    const padding = ui.querySelector<HTMLSelectElement>("select[id$='-padding']")!;
    padding.value = "20";
    padding.dispatchEvent(new Event("change", { bubbles: true }));
    await flush();
    // 锚点
    const anchor = ui.querySelector<HTMLInputElement>("input[id$='-anchor']")!;
    anchor.value = "intro";
    anchor.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();

    const group = docToTree(canvas.codec, canvas.view.state.doc).blocks[2]!;
    expect(group.attrs).toMatchObject({
      style: "boxed",
      align: "wide",
      backgroundColor: "primary",
      padding: "20",
      anchor: "intro",
    });
    const dom = canvas.view.nodeDOM(6) as HTMLElement;
    expect(dom.className).toContain("alignwide");
    expect(dom.className).toContain("has-primary-background-color");
    expect(dom.className).toContain("has-padding-20");
    expect(dom.className).toContain("is-style-boxed");
    expect(dom.id).toBe("intro");
    // 画布上看不出变化的播一句；颜色与锚点眼睛看得见，不播
    expect(said).toEqual(["样式：带框", "对齐：宽", "内边距：小"]);
    // HTML 元素只在高级组出现，标签与动态帮助通过原生表单语义关联。
    const tag = () => ui.querySelector<HTMLSelectElement>("select[id$='-tag']")!;
    const advanced = tag().closest("details")!;
    expect(advanced.open).toBe(false);
    advanced.querySelector("summary")!.click();
    expect(advanced.open).toBe(true);
    expect(ui.querySelectorAll("select[id$='-tag']")).toHaveLength(1);
    expect(ui.querySelector("[id$='-tagName']")).toBeNull();
    expect([...tag().options].map((option) => [option.value, option.textContent])).toEqual([
      ["div", __("Group.DefaultDiv")],
      ["header", "<header>"],
      ["main", "<main>"],
      ["section", "<section>"],
      ["article", "<article>"],
      ["aside", "<aside>"],
      ["footer", "<footer>"],
      ["nav", "<nav>"],
    ]);
    expect(ui.querySelector(`label[for='${tag().id}']`)!.textContent).toBe(
      __("QueryPanel.HTMLElement"),
    );
    const changeTag = async (value: string) => {
      tag().value = value;
      tag().dispatchEvent(new Event("change", { bubbles: true }));
      await flush();
    };
    for (const [value, message] of [
      ["header", "Header"],
      ["main", "Main"],
      ["section", "Section"],
      ["article", "Article"],
      ["aside", "Aside"],
      ["footer", "Footer"],
      ["div", "Div"],
    ]) {
      await changeTag(value!);
      expect(canvas.view.state.doc.nodeAt(6)!.attrs.tagName).toBe(value);
      expect(document.getElementById(tag().getAttribute("aria-describedby")!)!.textContent).toBe(
        __(`Group.ElementHelp${message}`),
      );
    }
    expect(docToTree(canvas.codec, canvas.view.state.doc).blocks[2]!.children).toEqual(
      group.children,
    );
    // 从侧栏的正常入口同样可改，撤销保持选区和原有分组属性。
    render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
    await flush();
    canvas.view.dispatch(closeHistory(canvas.view.state.tr));
    await changeTag("main");
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    expect(tag().value).toBe("div");
    const current = () => canvas.view.state.doc.nodeAt(6)!;
    const patchGroup = (patch: Record<string, unknown>) => {
      const tr = canvas.view.state.tr.setNodeMarkup(6, undefined, { ...current().attrs, ...patch });
      canvas.view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, 6)));
    };
    canvas.view.dispatch(
      canvas.view.state.tr.insert(
        canvas.view.state.doc.content.size,
        current().type.create({ id: "other-main", tagName: "main" }, current().content),
      ),
    );
    await flush();
    expect(tag().options[2]!.disabled).toBe(true);
    expect(tag().options[2]!.textContent).toBe(
      __("Group.ElementAlreadyInUse").replace("{0}", "<main>"),
    );
    await changeTag("main");
    expect(current().attrs.tagName).toBe("div");
    // 导入的重复 main 可显示警告并允许改回其他语义标签。
    patchGroup({ tagName: "main" });
    await flush();
    expect(ui.querySelector("[role=alert]")!.textContent).toBe(__("Group.MultipleMainWarning"));
    expect(tag().getAttribute("aria-describedby")).toContain(`${tag().id}-warning`);
    await changeTag("article");
    expect(ui.querySelector("[role=alert]")).toBeNull();
    await changeTag("nav");
    const label = document.getElementById(tag().id.replace(/-tag$/, "-aria-label")) as HTMLInputElement;
    label.value = "Post navigation";
    label.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    expect(current().attrs.ariaLabel).toBe("Post navigation");
    expect(canvas.view.dom.querySelector("nav[aria-label]")?.getAttribute("aria-label")).toBe("Post navigation");
    await changeTag("article");
    patchGroup({ [BINDINGS_ATTR]: { tagName: { source: "test" } } });
    await flush();
    expect(tag().disabled).toBe(true);
    await changeTag("aside");
    expect(current().attrs.tagName).toBe("article");
    patchGroup({ [BINDINGS_ATTR]: null });
    canvas.view.setProps({ editable: () => false });
    store.notify();
    await flush();
    expect(tag().disabled).toBe(true);
    await changeTag("footer");
    expect(current().attrs.tagName).toBe("article");
    // 缩小模式只保留已有样式变体及高级；模式切换本身不改文档。
    canvas.view.setProps({ editable: () => true });
    const beforeZoom = canvas.getTree();
    render(
      <BlockPanel
        variant="sidebar"
        section="zoom"
        store={store}
        announce={() => {}}
        footer={() => <p data-testid="plugin-footer">插件</p>}
      />,
      ui,
    );
    await flush();
    expect(
      [...ui.querySelectorAll("details > summary")].map((summary) => summary.textContent?.trim()),
    ).toEqual([__("Announce.Style"), __("QueryPanel.Advanced")]);
    expect(ui.querySelector(".npe-block-card__title")?.textContent).toBe("组");
    expect(ui.querySelector(".npe-typography")).toBeNull();
    expect(ui.querySelector(".npe-dimensions")).toBeNull();
    expect(ui.querySelector("[data-testid='plugin-footer']")).toBeNull();
    expect(tag().value).toBe("article");
    expect(canvas.getTree()).toEqual(beforeZoom);
    ui.querySelector<HTMLInputElement>('.npe-style input[value=""]')!.click();
    await flush();
    expect(current().attrs.style).toBeNull();
    await changeTag("aside");
    expect(current().attrs.tagName).toBe("aside");
    expect(canvas.getTree().blocks[2]!.children).toEqual(group.children);
    // 主题未开启位置能力时不泄漏动态属性入口；开启后复用相同的可选控件流程。
    expect(ui.querySelector(".npe-position")).toBeNull();
    expect(ui.querySelector("[id$='-position']")).toBeNull();
    store.setPalette({ ...store.palette, supportsStickyPosition: true });
    await flush();
    const position = () => ui.querySelector<HTMLElement>(".npe-position")!;
    const positionCombo = () => position().querySelector<HTMLButtonElement>('[role="combobox"]');
    const positionMenu = () =>
      position().querySelector<HTMLButtonElement>(".npe-position__heading button")!;
    const menuItems = () => [...document.querySelectorAll<HTMLButtonElement>(".npe-c-menu__item")];
    const click = async (button: HTMLElement) => {
      button.click();
      await flush();
    };
    const escape = async () => {
      document.activeElement!.dispatchEvent(
        new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
      );
      await flush();
    };
    expect(positionCombo()).toBeNull();
    const beforeReveal = canvas.getTree();
    await click(positionMenu());
    expect(menuItems()[0]!.getAttribute("aria-checked")).toBe("false");
    expect(menuItems()[1]!.disabled).toBe(true);
    await click(menuItems()[0]!);
    expect(positionCombo()!.textContent).toBe(__("MediaControl.Select"));
    expect(canvas.getTree()).toEqual(beforeReveal);
    await escape();
    await click(positionCombo()!);
    const options = () => [
      ...document.querySelectorAll<HTMLButtonElement>('.npe-position__popover [role="option"]'),
    ];
    expect(options()).toHaveLength(2);
    expect(options()[0]!.getAttribute("aria-selected")).toBe("true");
    expect(document.activeElement).toBe(options()[0]);
    expect(options()[0]!.firstElementChild?.className).toBe("npe-position__check");
    // 尚未设置时选择默认仍保留占位，并且不制造属性或撤销步骤。
    const beforeDefaultDepth = undoDepth(canvas.view.state);
    await click(options()[0]!);
    expect(positionCombo()!.textContent).toBe(__("MediaControl.Select"));
    expect(canvas.getTree()).toEqual(beforeReveal);
    expect(undoDepth(canvas.view.state)).toBe(beforeDefaultDepth);
    await click(positionCombo()!);
    expect(options()[1]!.getAttribute("aria-describedby")).toBeTruthy();
    expect(options()[1]!.textContent).toContain(__("Group.PositionStickyHint"));
    options()[0]!.dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true }));
    expect(document.activeElement).toBe(options()[1]);
    await click(options()[1]!);
    expect(current().attrs.position).toBe("sticky");
    expect(document.activeElement).toBe(positionCombo());
    expect(position().querySelector(".npe-position__help")).toBeNull();
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    expect(current().attrs.position).toBe("default");
    expect(positionCombo()).toBeNull();
    await click(positionMenu());
    await click(menuItems()[0]!);
    await escape();
    await click(positionCombo()!);
    await click(options()[1]!);
    const savedPosition = canvas.getTree();
    // 重挂检查器从持久化值恢复已开启的位置项，普通模式同样支持重置与选择。
    render(null, ui);
    render(<BlockPanel variant="sidebar" store={store} announce={() => {}} />, ui);
    await flush();
    expect(positionCombo()!.textContent).toBe(__("Group.PositionSticky"));
    // 置顶改回默认会隐藏控件，焦点落回仍然存在的面板选项按钮。
    await click(positionCombo()!);
    options()[1]!.dispatchEvent(new KeyboardEvent("keydown", { key: "Home", bubbles: true }));
    expect(document.activeElement).toBe(options()[0]);
    await click(options()[0]!);
    expect(positionCombo()).toBeNull();
    expect(current().attrs.position).toBe("default");
    expect(document.activeElement).toBe(positionMenu());
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    await flush();
    expect(positionCombo()!.textContent).toBe(__("Group.PositionSticky"));
    await click(positionMenu());
    await click(menuItems()[1]!);
    expect(positionCombo()).toBeNull();
    expect(current().attrs.position).toBe("default");
    await escape();
    patchGroup({ position: "sticky", [BINDINGS_ATTR]: { position: { source: "test" } } });
    await flush();
    expect(positionCombo()!.disabled).toBe(true);
    await click(positionMenu());
    expect(menuItems().every((item) => item.disabled)).toBe(true);
    await escape();
    patchGroup({ [BINDINGS_ATTR]: null });
    canvas.view.setProps({ editable: () => false });
    store.notify();
    await flush();
    expect(positionCombo()!.disabled).toBe(true);
    canvas.view.setProps({ editable: () => true });
    canvas.setTree(savedPosition);
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 6)),
    );
    store.setPalette({ ...store.palette, supportsStickyPosition: false });
    await flush();
    expect(ui.querySelector(".npe-position")).toBeNull();
    expect(current().attrs.position).toBe("sticky");
    canvas.setTree({
      v: 1,
      blocks: [
        {
          id: "outer",
          type: "core/group",
          children: [
            {
              id: "inner",
              type: "core/group",
              attrs: { position: "sticky" },
              children: group.children!,
            },
          ],
        },
      ],
    });
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 1)),
    );
    store.setPalette({ ...store.palette, supportsStickyPosition: true });
    await flush();
    expect(position().querySelector(".npe-position__help")!.textContent).toBe(
      sprintf(__("Group.PositionParentHelp"), "组"),
    );
    expect(positionCombo()!.getAttribute("aria-describedby")).toBe(
      position().querySelector(".npe-position__help")!.id,
    );
  });

  it("没选中、多选、未知区块各有说法", async () => {
    const unknown = setup({
      v: 1,
      blocks: [{ id: "x", type: "acme/gone", attrs: { a: 1 } }],
    });
    expect(unknown.ui.textContent).toContain("该插件没有启用");
    const multi = setup(THREE, (c) =>
      c.view.dispatch(c.view.state.tr.setSelection(TextSelection.create(c.view.state.doc, 1, 5))),
    );
    expect(multi.ui.textContent).toContain("已选 2 个区块");
  });

  it("文档标签", async () => {
    const { ui } = setup(THREE);
    const tab = [...ui.querySelectorAll<HTMLElement>("[role=tab]")].find(
      (t) => t.textContent === "文档",
    )!;
    tab.click();
    await flush();
    expect(ui.textContent).toContain("区块数");
    expect(ui.querySelectorAll("[aria-level]").length).toBe(1);
  });
});

it("导航检查器分开布局设置与四项颜色，切换覆盖层后可独立清除和全部重置", async () => {
  const { canvas, store, ui } = setup(
    {
      v: 1,
      blocks: [{
        id: "navigation-colors",
        type: "core/navigation",
        attrs: {
          textColor: "primary",
          customBackgroundColor: "#eeeeee",
          customOverlayTextColor: "#123456",
          overlayBackgroundColor: "surface",
        },
        children: [{ id: "home", type: "core/navigation-link", attrs: { label: "首页", url: "/" } }],
      }],
    },
    (canvas) => canvas.view.dispatch(
      canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
    ),
  );
  const click = async (element: HTMLButtonElement) => {
    element.click();
    await flush();
  };
  const tab = (name: "settings" | "styles") =>
    ui.querySelector<HTMLButtonElement>(`[role="tab"][id$="-tab-${name}"]`)!;
  const colorGroups = () => [...ui.querySelectorAll<HTMLElement>("section[aria-labelledby]")]
    .filter((section) => section.querySelector("h2")?.textContent === __("ColorRow.Color"));
  const colorButtons = () => [...colorGroups()[0]!.querySelectorAll<HTMLButtonElement>(".npe-color-row__button")];
  const colorButton = (label: string) => colorButtons().find((button) => button.textContent === label)!;
  const paletteButton = (selector: string) =>
    document.querySelector<HTMLButtonElement>(`.npe-color-palette ${selector}`)!;
  const attrs = () => canvas.view.state.doc.firstChild!.attrs;
  const nav = () => canvas.view.dom.querySelector<HTMLElement>('nav[data-block="core/navigation"]')!;
  const expectPopupColors = (text: string, background: string) => {
    expect(nav().style.getPropertyValue("--np-navigation-popup-text")).toBe(text);
    expect(nav().style.getPropertyValue("--np-navigation-popup-background")).toBe(background);
  };
  const overlayText = __("Navigation.SubmenuOverlayText");
  const submenuText = __("Navigation.SubmenuText");
  const submenuBackground = __("Navigation.SubmenuBackground");

  try {
    render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, ui);
    await flush();
    expect(tab("settings").getAttribute("aria-selected")).toBe("true");
    expect(ui.querySelector(".npe-layout")).toBeNull();
    expect(ui.querySelector('.npe-navigation-submenus, input[id$="-showSubmenuIcon"]')).toBeNull();
    expect(ui.querySelector(".npe-navigation-overlay")).not.toBeNull();
    expect(colorGroups()).toHaveLength(0);

    await click(tab("styles"));
    expect(ui.querySelector(".npe-layout h2")?.textContent).toBe(__("LayoutPanel.Layout"));
    expect(ui.querySelector(".npe-navigation-overlay")).toBeNull();
    expect(colorGroups()).toHaveLength(1);
    expect(colorButtons().map((button) => button.textContent)).toEqual([
      __("Catalog.Text"), __("Supports.Background"), overlayText, __("Navigation.SubmenuOverlayBackground"),
    ]);
    expect(nav().hasAttribute("data-custom-overlay")).toBe(false);
    expectPopupColors("#123456", "var(--np-color-surface)");

    // 使用实际色板按钮将自定义色切成预设色。
    await click(colorButton(overlayText));
    await click(paletteButton('[role="option"][aria-label="主色"]'));
    expect(attrs()).toMatchObject({ overlayTextColor: "primary", customOverlayTextColor: null });
    expectPopupColors("var(--np-color-primary)", "var(--np-color-surface)");
    await click(colorButton(overlayText));

    const { view } = canvas;
    expect(setBlockAttrs({ overlay: "custom-menu" })(view.state, view.dispatch, view)).toBe(true);
    await flush();
    expect(colorGroups()).toHaveLength(1);
    expect(colorButtons().map((button) => button.textContent)).toEqual([
      __("Catalog.Text"), __("Supports.Background"), submenuText, submenuBackground,
    ]);
    expect(nav().hasAttribute("data-custom-overlay")).toBe(true);
    expectPopupColors("var(--np-color-primary)", "var(--np-color-surface)");

    // 写回自定义色会清除预设，单项清除只作用于当前颜色。
    await click(colorButton(submenuText));
    await click(paletteButton(".npe-color-palette__preview"));
    const hex = document.querySelector<HTMLInputElement>(`input[aria-label="${__("ColorPicker.HexColor")}"]`)!;
    hex.value = "345678";
    hex.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    expect(attrs()).toMatchObject({ overlayTextColor: null, customOverlayTextColor: "#345678" });
    expectPopupColors("#345678", "var(--np-color-surface)");
    await click(paletteButton(".npe-color-palette__preview"));
    await click(paletteButton(".npe-color-palette__clear"));
    expect(attrs()).toMatchObject({
      overlayTextColor: null, customOverlayTextColor: null, overlayBackgroundColor: "surface",
    });
    expectPopupColors("", "var(--np-color-surface)");
    await click(paletteButton('[role="option"][aria-label="底色"]'));
    await click(colorButton(submenuText));
    await click(colorButton(submenuBackground));
    await click(paletteButton('[role="option"][aria-label="主色"]'));
    expect(attrs()).toMatchObject({ overlayBackgroundColor: "primary", customOverlayBackgroundColor: null });
    expectPopupColors("var(--np-color-surface)", "var(--np-color-primary)");
    await click(colorButton(submenuBackground));

    await click(colorGroups()[0]!.querySelector<HTMLButtonElement>(
      `button[aria-label="${__("ThemeDesignElements.ColorOptions")}"]`,
    )!);
    const resetAll = [...document.querySelectorAll<HTMLButtonElement>('.npe-c-menu [role="menuitem"]')]
      .find((item) => item.textContent === __("BindingsPanel.ResetAll"))!;
    await click(resetAll);
    expect(attrs()).toMatchObject({
      textColor: null, customTextColor: null,
      backgroundColor: null, customBackgroundColor: null,
      overlayTextColor: null, customOverlayTextColor: null,
      overlayBackgroundColor: null, customOverlayBackgroundColor: null,
      overlay: "custom-menu",
    });
    expectPopupColors("", "");
  } finally {
    canvas.destroy();
  }
});

it("共享菜单选择、新建及经典导入只保存ref，真实内容可编辑，管理链接与主题权限匹配", async () => {
  const context: MountContext = {
    apiBase: "/shared-ui",
    csrf: { header: "X", token: "t" },
    user: { id: 901, name: "admin", capabilities: ["site:themes"] },
    locale: "zh-CN",
    page: { url: "/edit", title: "", pluginId: "core" },
  };
  const shared = {
    id: 7,
    version: 1,
    title: "Shared Test",
    status: "published",
    body: {
      v: 1,
      blocks: [
        {
          id: "link",
          type: "core/navigation-link",
          attrs: { label: "Shared Link", url: "/shared" },
        },
      ],
    },
  };
  const alternative = {
    ...shared,
    id: 10,
    title: "Alternative Test",
    body: {
      v: 1,
      blocks: [
        {
          id: "alternative-link",
          type: "core/navigation-link",
          attrs: { label: "Alternative Link", url: "/alternative" },
        },
      ],
    },
  };
  const request = vi.spyOn(globalThis, "fetch").mockImplementation(async (url, init) => {
    if (String(url).endsWith("/menus")) return Response.json([{ id: 5, name: "Classic Test" }]);
    if (String(url).includes("import-classic"))
      return Response.json({ ...shared, id: 9, title: "Classic Test", status: "draft" });
    if (init?.method === "POST")
      return Response.json({
        ...shared,
        id: 8,
        title: __("Navigation.DefaultMenuTitle"),
        status: "draft",
        body: { v: 1, blocks: [] },
      });
    if (String(url).includes("?"))
      return Response.json({ items: [shared, alternative], total: 2, totalPages: 1 });
    return Response.json(String(url).endsWith("/10") ? alternative : shared);
  });
  const { canvas, store, ui } = setup(
    {
      v: 1,
      blocks: [
        { id: "before-menu", type: "core/paragraph", attrs: { text: "Before menu" } },
        { id: "nav-shared", type: "core/navigation" },
        { id: "after-menu", type: "core/paragraph", attrs: { text: "After menu" } },
      ],
    },
    (canvas) =>
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(
          NodeSelection.create(canvas.view.state.doc, canvas.view.state.doc.child(0).nodeSize),
        ),
      ),
    nullMediaService,
    context,
  );
  render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, ui);
  const choose = async (label: string) => {
    ui.querySelector<HTMLButtonElement>(
      ".npe-shared-navigation-control button[aria-haspopup]",
    )!.click();
    const item = await vi.waitFor(() => {
      const option = [...document.body.querySelectorAll<HTMLButtonElement>('[role="menuitem"], [role="menuitemradio"]')]
        .find((button) => button.textContent?.trim() === label);
      expect(option).toBeDefined();
      return option!;
    });
    item.click();
    expect(canvas.view.state.selection).toBeInstanceOf(NodeSelection);
    expect((canvas.view.state.selection as NodeSelection).node.attrs.id).toBe("nav-shared");
    await flush();
    await flush();
    expect(canvas.view.state.selection).toBeInstanceOf(NodeSelection);
    expect((canvas.view.state.selection as NodeSelection).node.attrs.id).toBe("nav-shared");
    expect(ui.querySelector(".npe-shared-navigation-control")).not.toBeNull();
    expect(canvas.getTree().blocks[0]!.attrs!.text).toBe("Before menu");
    expect(canvas.getTree().blocks[2]!.attrs!.text).toBe("After menu");
  };
  try {
    await flush();
    await flush();
    await choose("Shared Test");
    expect(canvas.getTree().blocks[1]!.attrs!.ref).toBe(7);
    expect(canvas.getTree().blocks[1]!.children).toBeUndefined();
    expect(canvas.view.state.doc.child(1).textContent).toBe("Shared Link");
    expect(canvas.view.dom.querySelector(".npe-navigation-label")).not.toBeNull();
    await choose("Alternative Test");
    expect(canvas.getTree().blocks[1]!.attrs!.ref).toBe(10);
    expect(canvas.view.state.doc.child(1).textContent).toBe("Alternative Link");
    await choose(__("Navigation.CreateMenu"));
    expect(canvas.getTree().blocks[1]!.attrs!.ref).toBe(8);
    const creation = request.mock.calls.find(
      (call) => call[1]?.method === "POST" && !String(call[0]).includes("import-classic"),
    )!;
    expect(JSON.parse(String(creation[1]!.body))).toEqual({
      title: __("Navigation.DefaultMenuTitle"),
      status: "draft",
      body: { v: 1, blocks: [] },
    });
    await choose("Classic Test");
    expect(canvas.getTree().blocks[1]!.attrs!.ref).toBe(9);
    expect(ui.querySelector(".npe-shared-navigation-control a")?.getAttribute("href")).toBe(
      "/admin/site-editor/navigation/9",
    );
    expect(canvas.getTree().blocks[1]!.children).toBeUndefined();
    const unauthorized = setup(
      { v: 1, blocks: [{ id: "restricted", type: "core/navigation", attrs: { ref: 7 } }] },
      (canvas) =>
        canvas.view.dispatch(
          canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
        ),
      nullMediaService,
      { ...context, user: { ...context.user, capabilities: [] } },
    );
    render(
      <BlockPanel store={unauthorized.store} announce={() => {}} variant="sidebar" />,
      unauthorized.ui,
    );
    await flush();
    expect(unauthorized.ui.querySelector(".npe-shared-navigation-control")).toBeNull();
    expect(
      unauthorized.canvas.view.dom.querySelector<HTMLElement>(".npe-navigation-shared")
        ?.contentEditable,
    ).toBe("false");
    unauthorized.canvas.destroy();
  } finally {
    canvas.destroy();
    request.mockRestore();
  }
});

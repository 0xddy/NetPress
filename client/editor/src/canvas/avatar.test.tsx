import { __, type Block, type PreviewResult } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { buildCatalog } from "../inserter/catalog";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";

it("头像整场景：服务端预览布局、设置复位、作者竞态、只读、RTL触屏缩放与重建清理", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const host = { apiBase: "/api/avatar", csrf: { header: "X", token: "t" }, locale: "zh-CN", contentId: 3, contentType: "post", user: { id: 0, name: "", capabilities: [] } };
  const requests: { url: string; signal: AbortSignal; resolve: (value: Response) => void }[] = [];
  vi.stubGlobal("fetch", vi.fn((url: string, init: RequestInit) => new Promise<Response>(resolve => requests.push({ url, signal: init.signal!, resolve }))));
  const preview = vi.fn(async (_block: Block): Promise<PreviewResult> => ({
    html: `<div class="np-block-avatar" data-np-avatar-kind="${_block.id === "comment" ? "comment" : "user"}" data-np-avatar-name="Outside" data-np-avatar-user="999"><a href="#avatar-pseudo-link"><img src="/avatar.png" width="96" height="96"></a></div>`, styles: [], cacheTags: [],
  }));
  const canvas = createCanvas(mount, { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [
    { id: "row", type: "core/group", attrs: { layout: { type: "flex" } }, children: [
      { id: "avatar", type: "core/avatar", attrs: {
        userId: 999, className: "custom-border-color", future: { kept: true },
        border: { color: "var:preset|color|brand", width: "2px", style: "solid" },
        borderRadius: { topLeft: "12px" }, duotone: ["#000000", "#ffffff"], paddingTop: "4px",
        customMarginTop: "0", customMarginLeft: "-6px", marginBottom: "30",
        flexItem: { selfStretch: "fixedNoShrink", flexSize: "8rem" },
        viewportStyles: { "@mobile": { spacing: { margin: { top: "12px" } } } },
      } },
    ] },
    { id: "bound", type: "core/avatar", bindings: { size: { source: "test", args: {} } } },
    { id: "comment", type: "core/avatar", attrs: {
      className: "custom-border-color has-brand-border-color", customCss: "margin-inline-start:11px",
    } },
  ] }, plugins: { host, preview: { render: preview, getContext: () => host }, modules: createModuleRegistry() } });
  const store = createStore(canvas, { ...host, page: { url: "/", title: "编辑", pluginId: "core" } });
  const view = canvas.view;
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({ dispatchTransaction(tr) { dispatch.call(view, tr); store.notify(tr); } });
  const flush = async (ms = 0) => { await act(() => new Promise(resolve => setTimeout(resolve, ms))); };
  const found = (id = "avatar") => findById(view.state.doc, id)!;
  const root = () => view.nodeDOM(found().pos) as HTMLElement;
  const select = async (id = "avatar") => {
    await act(() => {
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)));
      render(<BlockPanel store={store} variant="sidebar" announce={() => {}} />, sidebar);
    }); await flush();
  };
  const click = async (element: HTMLElement | undefined | null) => { expect(element).toBeTruthy(); await act(() => element!.click()); await flush(); };
  const input = async (element: HTMLInputElement, value: string) => { await act(() => { element.value = value; element.dispatchEvent(new Event("input", { bubbles: true })); }); await flush(); };
  const menu = async (label: string) => {
    await click(sidebar.querySelector<HTMLButtonElement>(".npe-query__heading button"));
    await click(Array.from(document.querySelectorAll<HTMLElement>('[role="menuitem"], [role="menuitemcheckbox"]')).find(item => item.textContent?.includes(label)));
  };
  const pointer = (target: EventTarget, type: string, x: number, y = 0) => {
    const event = new MouseEvent(type, { bubbles: true, cancelable: true, button: 0, clientX: x, clientY: y });
    Object.defineProperties(event, { pointerId: { value: 12 }, pointerType: { value: "touch" } }); target.dispatchEvent(event);
  };
  try {
    const definition = CORE_BLOCKS.find(item => item.name === "core/avatar")!;
    expect(definition.attributes.userId?.type).toBe("number");
    expect(definition.variations).toBeUndefined();
    expect(buildCatalog(CORE_BLOCKS).filter(item => item.definition === definition)).toHaveLength(1);
    await select(); await flush(330);
    expect(sidebar.querySelector<HTMLInputElement>('[role="combobox"]')?.value).toBe("Outside");
    expect(root().querySelector("a")!.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }))).toBe(false);
    // 行布局的直接子项承载桌面与设备外边距，内层仍保留服务端头像。
    const layoutItem = root();
    expect(layoutItem.matches(".is-layout-flex > .npe-plugin.np-block-avatar[data-npe-layout-preview]")).toBe(true);
    expect(layoutItem.style.marginTop).toBe("0px");
    expect(layoutItem.style.marginLeft).toBe("-6px");
    expect(layoutItem.style.marginBottom).toBe("var(--np-spacing-30)");
    expect(layoutItem.style.flexBasis).toBe("8rem");
    expect(layoutItem.style.flexShrink).toBe("0");
    const layoutClass = layoutItem.dataset.npeLayoutPreview;
    expect(layoutClass).toBeTruthy();
    const selector = `.npe-canvas [data-npe-responsive-css="${view.dom.dataset.npeResponsiveCss}"] [data-npe-layout-preview="${layoutClass}"]`;
    expect(layoutItem.matches(selector)).toBe(true);
    const stylesheet = mount.querySelector("style[data-np-layout]")?.textContent;
    expect(stylesheet).toContain("@container npe-canvas-width (width <= 480px)");
    expect(stylesheet).toContain(`${selector}{margin-top:12px!important}`);
    const assertImage = () => {
      const img = root().querySelector("img")!;
      const wrapper = root().querySelector<HTMLElement>(".np-block-avatar")!;
      expect(img.style.borderTopWidth).toBe("2px");
      expect(img.style.filter).toMatch(/^url/);
      expect(wrapper.style.borderTopWidth).toBe("");
      expect(wrapper.classList.contains("has-border-color")).toBe(false);
      expect(wrapper.classList.contains("has-brand-border-color")).toBe(false);
      expect(img.classList.contains("has-border-color")).toBe(true);
      expect(img.classList.contains("has-brand-border-color")).toBe(true);
      expect(img.width).toBe(found().node.attrs.size);
      expect(img.classList.contains(`avatar-${found().node.attrs.size}`)).toBe(true);
      expect(wrapper.classList.contains("custom-border-color")).toBe(true);
      expect(img.classList.contains("custom-border-color")).toBe(false);
    };
    assertImage();
    await click(sidebar.querySelector<HTMLInputElement>('[id$="-isLink"]'));
    await click(sidebar.querySelector<HTMLInputElement>('[id$="-linkTarget"]'));
    await input(sidebar.querySelector<HTMLInputElement>('input[type="range"]')!, "150");
    expect(found().node.attrs).toMatchObject({ size: 150, isLink: true, linkTarget: "_blank" });
    await menu(__("GallerySettings.ResetAll"));
    expect(found().node.attrs).toMatchObject({ size: 96, isLink: false, linkTarget: "_self" });
    expect(found().node.attrs.userId).toBeNull();
    await act(() => { expect(undo(view.state, view.dispatch)).toBe(true); }); await flush();
    expect(found().node.attrs).toMatchObject({ size: 150, isLink: true, linkTarget: "_blank", userId: 999 });
    expect(canvas.getTree().blocks[0]!.children![0]!.attrs).toMatchObject({ future: { kept: true }, duotone: ["#000000", "#ffffff"] });
    const combo = sidebar.querySelector<HTMLInputElement>('[role="combobox"]')!;
    await act(() => combo.focus()); await flush(320);
    expect(requests.at(-1)?.url).toContain('/users/authors?search=&page=1&pageSize=100');
    const old = requests.at(-1)!;
    await input(combo, "New"); await flush(320);
    expect(old.signal.aborted).toBe(true);
    const failed = requests.at(-1)!;
    await act(() => { failed.resolve(new Response("Server error", { status: 500 })); }); await flush();
    const requestCount = requests.length;
    await click(Array.from(sidebar.querySelectorAll<HTMLElement>("button")).find(button => button.textContent === __("Preview.Retry")));
    await flush(320);
    expect(requests).toHaveLength(requestCount + 1);
    expect(failed.signal.aborted).toBe(true);
    expect(requests.at(-1)?.url).toContain('/users/authors?search=New&page=1&pageSize=100');
    const fresh = requests.at(-1)!;
    await act(() => { fresh.resolve(new Response(JSON.stringify({ items: [{ id: 7, name: "New User" }] }), { status: 200, headers: { "Content-Type": "application/json" } })); }); await flush();
    await act(() => { old.resolve(new Response(JSON.stringify({ items: [{ id: 8, name: "Old User" }] }), { status: 200 })); }); await flush();
    expect(sidebar.textContent).not.toContain("Old User");
    expect(Array.from(sidebar.querySelectorAll("button")).some(button => button.textContent === __("Preview.Retry"))).toBe(false);
    await click(sidebar.querySelector<HTMLElement>('[role="option"]'));
    expect(found().node.attrs.userId).toBe(7);
    await flush(330); assertImage();
    await click(sidebar.querySelector<HTMLElement>('[role="tab"][id$="-styles"]'));
    expect(sidebar.querySelector('[role="tabpanel"]')?.textContent).toContain(__("Border.Title"));
    expect(sidebar.querySelector('[role="tabpanel"]')?.textContent).not.toContain(__("BlockPanel.Typography"));
    await click(sidebar.querySelector<HTMLElement>('[role="tab"][id$="-settings"]'));
    await click(sidebar.querySelector<HTMLElement>('[aria-label="' + __("RefControl.Clear") + '"]'));
    expect(canvas.getTree().blocks[0]!.children![0]!.attrs?.userId).toBeUndefined();
    mount.style.direction = "rtl";
    await select();
    window.dispatchEvent(new Event("resize"));
    const handle = root().querySelector<HTMLElement>('.npe-avatar-resize__handle--left')!;
    expect(handle).toBeTruthy();
    const before = found().node.attrs.size;
    pointer(handle, "pointerdown", 200); pointer(window, "pointermove", 900); pointer(window, "pointercancel", 900);
    expect(found().node.attrs.size).toBe(before);
    expect(root().querySelector("img")!.style.width).toBe(`${before}px`);
    pointer(handle, "pointerdown", 200); pointer(window, "pointermove", 170);
    expect(found().node.attrs.size).toBe(before);
    expect(root().querySelector("img")!.style.width).toBe(`${before + 30}px`);
    await act(() => pointer(window, "pointerup", 170)); await flush();
    expect(found().node.attrs.size).toBe(before + 30);
    await act(() => { expect(undo(view.state, view.dispatch)).toBe(true); }); await flush();
    expect(found().node.attrs.size).toBe(before);
    await select("bound");
    expect(sidebar.querySelector<HTMLInputElement>('input[type="range"]')?.disabled).toBe(true);
    await flush(330);
    await select("comment");
    const boundRoot = view.nodeDOM(found("comment").pos) as HTMLElement;
    expect(boundRoot.hasAttribute("data-npe-layout-preview")).toBe(false);
    expect(boundRoot.querySelector<HTMLElement>(".np-block-avatar")?.style.marginInlineStart).toBe("11px");
    expect(boundRoot.querySelector(".np-block-avatar")?.classList.contains("custom-border-color")).toBe(true);
    expect(boundRoot.querySelector(".np-block-avatar")?.classList.contains("has-brand-border-color")).toBe(true);
    expect(boundRoot.querySelector("img")?.classList.contains("custom-border-color")).toBe(false);
    expect(boundRoot.querySelector("img")?.classList.contains("has-brand-border-color")).toBe(false);
    expect(sidebar.querySelector('[role="combobox"]')).toBeNull();
    view.setProps({ editable: () => false }); await select();
    expect(sidebar.querySelector<HTMLInputElement>('input[type="range"]')?.disabled).toBe(true);
    const saved = canvas.getTree();
    const detached = root().querySelector<HTMLElement>('.npe-avatar-resize__handle--left')!;
    canvas.destroy(); pointer(detached, "pointerdown", 100); pointer(window, "pointerup", 0);
    expect(saved.blocks[0]!.children![0]!.attrs?.size).toBe(before);
  } finally {
    render(null, sidebar); if (!view.isDestroyed) canvas.destroy(); mount.remove(); sidebar.remove(); vi.unstubAllGlobals();
  }
});

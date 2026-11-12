import { render } from "preact";
import { act } from "preact/test-utils";
import { __ } from "@netpress/editor-sdk";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { NodeSelection } from "prosemirror-state";
import { undo, redo } from "prosemirror-history";
import { createCanvas } from "./create";
import { changeSiteLogo, siteLogoResizeQuery, syncSiteLogoIcon } from "./site-logo";
import { CORE_BLOCKS } from "../schema/definitions";
import { fakeMediaService, mediaInfo, type FakeMediaOptions } from "../media/testing";
import type { SiteIdentityStore } from "../site-identity";
import { createStore } from "../ui/store";
import { SiteLogoSegment, SiteLogoMediaControl } from "../toolbar/SiteLogoControls";
import { BlockPanel } from "../inspector/BlockPanel";
import { blockTarget, setBlockAttrs } from "./blocks";
import type { MountContext } from "../context";
import { isFieldEditOnly } from "../bindings/field-edits";

const flush = () => act(async () => { await new Promise((resolve) => setTimeout(resolve, 25)); });
function setup(iconId = 0, editable = true, mediaOptions: FakeMediaOptions = {}) {
  let snapshot = { name: "Site", description: "", logoId: 0, iconId, editable, loaded: true, url: "https://site.test/" };
  const listeners = new Set<() => void>();
  const identity = {
    get: () => snapshot,
    load: async () => {},
    subscribe: (listener: () => void) => { listeners.add(listener); return () => listeners.delete(listener); },
    edit: (field: "logoId" | "iconId", value: number) => { snapshot = { ...snapshot, [field]: value }; for (const listener of listeners) listener(); },
  } as unknown as SiteIdentityStore;
  const host = document.createElement("div"); const ui = document.createElement("div"); document.body.append(host, ui);
  const media = fakeMediaService({ items: { 8: mediaInfo(8), 9: mediaInfo(9) }, picks: [[mediaInfo(8)], [mediaInfo(9)]], ...mediaOptions });
  const changes: unknown[] = []; const siteOnly: boolean[] = [];
  const canvas = createCanvas(host, { definitions: CORE_BLOCKS, siteIdentity: identity, media,
    tree: { v: 1, blocks: [{ id: "one", type: "core/site-logo" }, { id: "two", type: "core/site-logo" }] },
    onChange: (tree) => changes.push(tree), onTransaction: (tr) => { if (tr.docChanged) siteOnly.push(isFieldEditOnly(tr)); },
  });
  const store = createStore(canvas, null, media);
  return { host, ui, canvas, identity, changes, siteOnly, store, media,
    dispose() { render(null, ui); canvas.destroy(); host.remove(); ui.remove(); document.querySelectorAll(".npe-popover").forEach((el) => el.remove()); } };
}
function press(container: ParentNode, label: string) {
  const button = [...container.querySelectorAll<HTMLButtonElement>("button")].find((el) => el.textContent === label || el.getAttribute("aria-label") === label);
  expect(button, label).toBeTruthy(); button!.click();
}

describe("站点 Logo", () => {
  beforeEach(() => {
    vi.stubGlobal("matchMedia", (query: string) => ({
      matches: query === siteLogoResizeQuery,
      addEventListener() {},
      removeEventListener() {},
    }));
  });
  afterEach(() => vi.unstubAllGlobals());

  it("画布初选初始化图标同步，多个Logo共享媒体，属性与站点草稿可一起撤销且不内联媒体", async () => {
    const s = setup();
    try {
      const buttons = [...s.host.querySelectorAll("button")];
      expect(buttons.map((button) => button.getAttribute("aria-label"))).toEqual([__("SiteLogo.Choose"), __("SiteLogo.Choose")]);
      expect(s.host.querySelector(".npe-ph")).toBeNull();
      press(s.host, __("SiteLogo.Choose")); await flush();
      expect(s.identity.get()).toMatchObject({ logoId: 8, iconId: 8 });
      expect(s.host.querySelectorAll('img[src="/media/8.png"]')).toHaveLength(2);
      expect(s.canvas.getTree().blocks[0]!.attrs).toMatchObject({ shouldSyncIcon: true });
      expect(s.canvas.getTree().blocks[1]!.attrs?.shouldSyncIcon).toBeUndefined();
      expect(s.host.querySelector("img")?.style.width).toBe("120px");
      expect(s.host.querySelector("a")?.href).toBe("https://site.test/");
      expect(JSON.stringify(s.canvas.getTree())).not.toMatch(/\/media\/|logoId|iconId/);
      undo(s.canvas.view.state, s.canvas.view.dispatch); await flush();
      expect(s.identity.get()).toMatchObject({ logoId: 0, iconId: 0 });
      redo(s.canvas.view.state, s.canvas.view.dispatch); await flush();
      expect(s.identity.get().logoId).toBe(8);
      syncSiteLogoIcon(s.identity, "one", false)(s.canvas.view.state, s.canvas.view.dispatch, s.canvas.view);
      expect(s.identity.get().iconId).toBe(0);
      undo(s.canvas.view.state, s.canvas.view.dispatch);
      expect(s.identity.get().iconId).toBe(8);
      changeSiteLogo(s.identity, "one", 0)(s.canvas.view.state, s.canvas.view.dispatch, s.canvas.view);
      expect(s.identity.get()).toMatchObject({ logoId: 0, iconId: 0 });
    } finally { s.dispose(); }
  });
  it("打开第二个 Logo 的媒体窗口前选中该区块，取消保留按钮焦点且不写草稿", async () => {
    const s = setup();
    try {
      const button = s.host.querySelectorAll<HTMLButtonElement>("button")[1]!;
      const dialogFocus = document.createElement("button");
      s.ui.append(dialogFocus);
      let cancel!: () => void;
      const pick = vi.spyOn(s.media, "pick").mockImplementationOnce(() => {
        expect(document.activeElement).toBe(button);
        dialogFocus.focus();
        return new Promise((resolve) => { cancel = () => { dialogFocus.remove(); resolve(null); }; });
      });
      button.focus();
      button.click();
      expect(pick).toHaveBeenCalledExactlyOnceWith({ mime: "image/" });
      expect(blockTarget(s.canvas.view.state)?.node.attrs.id).toBe("two");
      expect(document.activeElement).toBe(dialogFocus);
      expect(s.host.querySelectorAll("button")[1]).toBe(button);
      button.click();
      expect(pick).toHaveBeenCalledTimes(1);
      cancel(); await flush();
      expect(document.activeElement).toBe(button);
      expect(s.identity.get()).toMatchObject({ logoId: 0, iconId: 0 });
      expect(s.changes).toHaveLength(0);
      expect(s.siteOnly).toHaveLength(0);
    } finally { s.dispose(); }
  });
  it("工具栏选择保持未指定同步偏好，仅站点事务不产生正文更改，检查器设置独立可编辑", async () => {
    const s = setup();
    try {
      render(<SiteLogoMediaControl store={s.store} id="one" toolbar />, s.ui); await flush();
      press(s.ui, __("SiteLogo.Choose")); await flush();
      const menu = document.querySelector<HTMLElement>('[role="menu"]')!;
      menu.dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true }));
      expect(document.activeElement?.textContent).toBe(__("ImageReplace.Upload"));
      menu.dispatchEvent(new KeyboardEvent("keydown", { key: "Home", bubbles: true }));
      expect(document.activeElement?.textContent).toBe(__("ImageReplace.OpenLibrary"));
      press(document.querySelector('[role="dialog"]')!, __("ImageReplace.OpenLibrary")); await flush();
      expect(s.identity.get()).toMatchObject({ logoId: 8, iconId: 0 });
      expect(s.canvas.getTree().blocks[0]!.attrs?.shouldSyncIcon).toBeUndefined();
      expect(s.changes).toHaveLength(0); expect(s.siteOnly).toEqual([true]);
      s.canvas.view.dispatch(s.canvas.view.state.tr.setSelection(NodeSelection.create(s.canvas.view.state.doc, 0)));
      render(<BlockPanel store={s.store} announce={() => {}} variant="sidebar" />, s.ui); await flush();
      expect(s.ui.textContent).toContain(__("SiteLogo.UseAsIcon"));
      const width = s.ui.querySelector<HTMLInputElement>('input[type="range"]');
      expect(width).toMatchObject({ min: "27", max: "1450", value: "120" });
      setBlockAttrs({ width: 160, align: "center", style: "rounded", duotone: ["#000000", "#ffffff"], isLink: false })(s.canvas.view.state, s.canvas.view.dispatch);
      expect(s.host.querySelector("img")?.style.width).toBe("160px");
      expect(s.host.querySelector(".npe-site-logo")?.querySelector("a")).toBeNull();
      expect(s.host.querySelector(".npe-site-logo")?.classList.contains("is-style-rounded")).toBe(true);
      expect(s.host.querySelector("svg filter")).toBeTruthy();
    } finally { s.dispose(); }
  });
  it("实际拖柄和键盘调整只提交一次；裁剪对话框支持取消、撤销、重做，保存后共享Logo进入站点撤销栈", async () => {
    const s = setup();
    const asset = { ...mediaInfo(8), width: 800, height: 600, size: 100, createdAt: "2026-11-04T00:00:00Z", attachedTo: null, canCreateEditedCopy: true };
    const requests: { url: string; init?: RequestInit }[] = [];
    const originalFetch = globalThis.fetch;
    const naturalWidth = vi.spyOn(HTMLImageElement.prototype, "naturalWidth", "get").mockReturnValue(asset.width);
    const naturalHeight = vi.spyOn(HTMLImageElement.prototype, "naturalHeight", "get").mockReturnValue(asset.height);
    const imageBox = vi.spyOn(HTMLImageElement.prototype, "getBoundingClientRect").mockImplementation(function (this: HTMLImageElement) {
      const width = Number.parseFloat(this.style.width);
      return new DOMRect(0, 0, width, width * asset.height / asset.width);
    });
    const handle = () => {
      const button = s.host.querySelector<HTMLButtonElement>('.npe-site-logo-resize__handle[data-side="right"]')!;
      Object.assign(button, { setPointerCapture() {}, hasPointerCapture: () => false });
      return button;
    };
    const pointer = (button: HTMLButtonElement, type: string, clientX: number) => {
      const event = new MouseEvent(type, { clientX, button: 0, bubbles: true });
      Object.defineProperties(event, { pointerId: { value: 1 }, isPrimary: { value: true } });
      button.dispatchEvent(event);
    };
    globalThis.fetch = vi.fn(async (input, init) => {
      const url = String(input); requests.push({ url, init });
      return new Response(JSON.stringify(init?.method === "POST" ? { ...asset, id: 9, url: "/media/9.png" } : asset), { status: 200, headers: { "Content-Type": "application/json" } });
    });
    try {
      changeSiteLogo(s.identity, "one", 8, true)(s.canvas.view.state, s.canvas.view.dispatch, s.canvas.view); await flush();
      s.canvas.view.dispatch(s.canvas.view.state.tr.setSelection(NodeSelection.create(s.canvas.view.state.doc, 0)));
      await flush();
      const first = handle();
      pointer(first, "pointerdown", 120);
      pointer(first, "pointermove", 180);
      expect(s.canvas.getTree().blocks[0]!.attrs?.width).toBeUndefined();
      pointer(first, "pointerup", 180);
      expect(s.canvas.getTree().blocks[0]!.attrs?.width).toBe(180);
      await flush();
      const current = handle();
      pointer(current, "pointerdown", 180);
      pointer(current, "pointermove", 250);
      window.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
      expect(s.host.querySelector<HTMLImageElement>("img")?.style.width).toBe("180px");
      current.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", shiftKey: true, bubbles: true }));
      expect(s.canvas.getTree().blocks[0]!.attrs?.width).toBe(190);
      undo(s.canvas.view.state, s.canvas.view.dispatch);
      expect(s.canvas.getTree().blocks[0]!.attrs?.width).toBe(180);
      undo(s.canvas.view.state, s.canvas.view.dispatch);
      expect(s.canvas.getTree().blocks[0]!.attrs?.width).toBeUndefined();
      const store = createStore(s.canvas, { apiBase: "/api/v1", csrf: { header: "X-CSRF", token: "token" } } as MountContext, s.media);
      render(<SiteLogoSegment store={store} target={blockTarget(s.canvas.view.state)!} definition={CORE_BLOCKS.find((d) => d.name === "core/site-logo")!}
        run={(command) => command(s.canvas.view.state, s.canvas.view.dispatch, s.canvas.view)} can={(command) => command(s.canvas.view.state)} announce={() => {}} openLink={() => {}} />, s.ui);
      await flush();
      await flush();
      expect(requests.some((request) => request.url.includes("editContext=1"))).toBe(true);
      press(s.ui, __("ImageCrop.Crop")); await flush();
      press(document, __("ImageDialog.Close")); await flush();
      expect(document.querySelector(".npe-image-editor")).toBeNull();
      press(s.ui, __("ImageCrop.Crop")); await flush();
      press(document, __("ImageDialog.RotateRight")); await flush();
      press(document, __("ImageDialog.Undo")); await flush();
      press(document, __("ImageDialog.Redo")); await flush();
      press(document, __("ImageDialog.Save")); await flush();
      expect(requests.some((request) => request.url.endsWith("/8/edit-copy") && request.init?.method === "POST")).toBe(true);
      expect(s.identity.get()).toMatchObject({ logoId: 9, iconId: 9 });
      undo(s.canvas.view.state, s.canvas.view.dispatch); await flush();
      expect(s.identity.get()).toMatchObject({ logoId: 8, iconId: 8 });
      redo(s.canvas.view.state, s.canvas.view.dispatch); await flush();
      expect(s.identity.get().logoId).toBe(9);
    } finally {
      globalThis.fetch = originalFetch;
      naturalWidth.mockRestore(); naturalHeight.mockRestore(); imageBox.mockRestore();
      s.dispose();
    }
  });
  it("只有上传权限时，画布选择 Logo 按钮打开文件选择并走同一初选流程", async () => {
    const s = setup(0, true, { canPick: false });
    try {
      const input = s.host.querySelector<HTMLInputElement>('input[type="file"]')!;
      const open = vi.spyOn(input, "click");
      press(s.host, __("SiteLogo.Choose"));
      expect(open).toHaveBeenCalledOnce();
      Object.defineProperty(input, "files", { configurable: true, value: [new File(["image"], "logo.png", { type: "image/png" })] });
      input.dispatchEvent(new Event("change")); await flush();
      expect(s.identity.get()).toMatchObject({ logoId: 1001, iconId: 1001 });
      expect(s.media.calls).toContain("upload:logo.png");
      expect(s.media.calls).not.toContain("pick:image/");
      expect(s.canvas.getTree().blocks[0]!.attrs?.shouldSyncIcon).toBe(true);
    } finally { s.dispose(); }
  });
  it("附件丢失时保留说明，并可仅用媒体库选择另一张图", async () => {
    const s = setup(0, true, { canUpload: false });
    try {
      s.identity.edit("logoId", 99); await flush();
      expect(s.host.textContent).toContain(__("Image.ImageNotFoundItHasBeenDeletedFromTheMedia"));
      press(s.host, __("SiteLogo.Choose")); await flush();
      expect(s.host.querySelectorAll('img[src="/media/8.png"]')).toHaveLength(2);
      expect(s.host.textContent).not.toContain(__("Image.ImageNotFoundItHasBeenDeletedFromTheMedia"));
    } finally { s.dispose(); }
  });
  it("已有站点图标的画布选择保留图标；无站点权限时仍可设置区块但不能修改全站媒体", async () => {
    const s = setup(99);
    try {
      changeSiteLogo(s.identity, "one", 8, true)(s.canvas.view.state, s.canvas.view.dispatch, s.canvas.view); await flush();
      expect(s.identity.get().iconId).toBe(99);
      expect(s.canvas.getTree().blocks[0]!.attrs?.shouldSyncIcon).toBe(false);
    } finally { s.dispose(); }
    const read = setup(99, false);
    try {
      expect(read.host.querySelector("button")).toBeNull();
      expect(read.host.querySelectorAll('span.npe-site-logo__placeholder[aria-hidden="true"]')).toHaveLength(2);
      expect(changeSiteLogo(read.identity, "one", 8)(read.canvas.view.state, read.canvas.view.dispatch, read.canvas.view)).toBe(false);
      expect(syncSiteLogoIcon(read.identity, "one", true)(read.canvas.view.state, read.canvas.view.dispatch, read.canvas.view)).toBe(false);
    } finally { read.dispose(); }
    const unavailable = setup(99, true, { canPick: false, canUpload: false });
    try {
      expect(unavailable.host.querySelector("button")).toBeNull();
      expect(unavailable.host.querySelectorAll('span.npe-site-logo__placeholder[aria-hidden="true"]')).toHaveLength(2);
    } finally { unavailable.dispose(); }
  });
});

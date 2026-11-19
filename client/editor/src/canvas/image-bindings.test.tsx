import {
  __,
  createPreviewClient,
  type BindingEditor,
  type BlockBinding,
} from "@netpress/editor-sdk";
import { render } from "preact";
import { closeHistory, redo, undo, undoDepth, redoDepth } from "prosemirror-history";
import { NodeSelection, Plugin, TextSelection } from "prosemirror-state";
import { afterEach, expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS } from "../schema/definitions";
import { BINDINGS_ATTR } from "../schema/schema";
import { cssLength } from "../schema/css-length";
import { imageDimension, imageDimensionStyle } from "../schema/dimensions";
import { findById } from "../serialize/ids";
import { fakeMediaService, mediaInfo } from "../media/testing";
import { BlockTools } from "../toolbar/BlockTools";
import { createStore } from "../ui/store";
import { createCanvas, type Canvas } from "./create";
import { replaceImage } from "./image-replace";
import { resetImageMedia } from "./image-media";
import { setImageDecorative } from "./image-decorative";
import { setImageDimensions, setImageResolution } from "./image-dimensions";
import { FieldEdit, bindingFieldValue } from "../bindings/field-edits";
import { quoteInlineView } from "./quote-inline";

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
const mounted: { canvas: Canvas; ui: HTMLElement }[] = [];
afterEach(() => {
  for (const { canvas, ui } of mounted.splice(0)) {
    render(null, ui);
    canvas.destroy();
  }
  document.body.replaceChildren();
  vi.restoreAllMocks();
});

async function setup(
  src: string | null = "sample/write",
  alt: string | null = "sample/write",
  attributes: Record<string, unknown> = {},
  initialFields: Readonly<Record<string, string>> = {},
  caption: string | null = null,
) {
  const form = document.createElement("form");
  form.innerHTML =
    '<input name="field.binding_url" data-np-binding-text="true" value="/source.png"><textarea name="field.binding_alt" data-np-binding-text="true">来源替代文本</textarea>' +
    (caption === "core/field" ? '<textarea name="field.binding_caption" data-np-binding-text="true" data-np-binding-richtext="true"></textarea>' : "");
  const field = (key: string) => form.elements.namedItem("field." + key) as HTMLInputElement;
  for (const [key, value] of Object.entries(initialFields)) {
    field(key).value = value;
    field(key).toggleAttribute("data-np-binding-empty", value === "");
  }
  const host = document.createElement("div"),
    ui = document.createElement("div");
  document.body.append(form, host, ui);
  const editor = (source: string): BindingEditor => ({
    getValues: (ctx) => ctx.getField(String(ctx.binding.args?.key)),
    canUserEditValue: () => source !== "sample/readonly" && source !== "sample/denied",
    ...(source === "sample/readonly"
      ? {}
      : {
          setValues: (ctx, value) =>
            source === "sample/reject"
              ? { binding_url: value, invalid: value }
              : { [String(ctx.binding.args?.key)]: value },
          ...(source === "sample/legacy"
            ? {}
            : {
                resetValues: (ctx) =>
                  source === "sample/reject"
                    ? { [String(ctx.binding.args?.key)]: undefined, invalid: undefined }
                    : { [String(ctx.binding.args?.key)]: undefined },
              }),
        }),
  });
  const bindings: Record<string, BlockBinding> = {};
  if (src) bindings.src = { source: src, args: { key: "binding_url" } };
  if (alt) bindings.alt = { source: alt, args: { key: "binding_alt" } };
  if (caption) bindings.caption = { source: caption, args: { key: caption === "core/field" ? "binding_caption" : "binding_alt" } };
  const media = fakeMediaService();
  const preview = createPreviewClient({
    apiBase: "/api/v1",
    csrf: { header: "X-CSRF", token: "t" },
    fetcher: async (_url, init) => {
      const { block } = JSON.parse(String(init?.body));
      // 模拟新后端的显式 CSS；绑定预览必须保留它，不能再覆盖 height:auto。
      const dimensions = imageDimensionStyle(block.attrs ?? {});
      const style = dimensions ? ` style="${dimensions}"` : "";
      return Response.json({
        html: `<figure><img src="${field("binding_url").value}" alt="${field("binding_alt").value}"${style}><figcaption>作者说明</figcaption></figure>`,
        cacheTags: [],
        styles: [],
      });
    },
  });
  form.addEventListener("input", () =>
    preview.setContext?.({
      contentId: 1,
      contentType: "event",
      draft: {
        title: "图片绑定",
        excerpt: null,
        fields: {
          binding_url: field("binding_url").value,
          binding_alt: field("binding_alt").value,
        },
      },
    }),
  );
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    bindingForm: form,
    media,
    plugins: {
      preview,
      modules: createModuleRegistry(),
      bindingModules: {
        load: async (source) => (source === "sample/pending" ? null : editor(source)),
      },
      host: {
        apiBase: "/api/v1",
        csrf: { header: "X-CSRF", token: "t" },
        locale: "zh-CN",
        user: { id: 1, name: "admin", capabilities: [] },
        contentType: "event",
        contentId: 1,
      },
    },
    tree: {
      v: 1,
      blocks: [
        {
          id: "image",
          type: "core/image",
          attrs: {
            src: "/fallback.png",
            url: "/legacy-fallback.png",
            alt: "作者回退",
            caption: "作者说明",
            ...attributes,
          },
          bindings,
        },
      ],
    },
  });
  const store = createStore(canvas, null, media);
  const dispatch = canvas.view.props.dispatchTransaction!;
  canvas.view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(canvas.view, tr);
      store.notify(tr);
    },
  });
  mounted.push({ canvas, ui });
  render(
    <>
      <BlockTools store={store} container={host} announce={() => {}} />
      <BlockPanel store={store} announce={() => {}} />
    </>,
    ui,
  );
  await flush();
  await flush();
  return { canvas, ui, form, field, media, store };
}

it("retains the bound image caption and its focus across a preview refresh", async () => {
  const { canvas, field } = await setup("sample/write", null, {}, {}, "sample/write");
  const caption = canvas.view.dom.querySelector("figcaption")!;
  const input = caption.querySelector<HTMLElement>("[data-np-bound-field]")!;
  expect(caption.textContent).toBe("来源替代文本");
  expect(input.getAttribute("aria-label")).toBe(__("ImageDialog.Caption"));
  input.focus();
  expect(document.activeElement).toBe(input);

  field("binding_url").value = "/new-source.png";
  field("binding_url").dispatchEvent(new Event("input", { bubbles: true }));
  await vi.waitFor(() => {
    expect(canvas.view.dom.querySelector("img")?.getAttribute("src")).toBe("/new-source.png");
  });

  expect(canvas.view.dom.querySelector("figcaption")).toBe(caption);
  expect(document.activeElement).toBe(input);
  // 触摸结束时若选块改变命中位置，浏览器会将 click 发送给共同外层。
  caption.closest("figure")!.dispatchEvent(new MouseEvent("click", { bubbles: true }));
  expect(document.activeElement).toBe(input);
  expect(caption.textContent).toBe("来源替代文本");
  expect(canvas.getTree().blocks[0]?.attrs?.caption).toBe("作者说明");
});

it("stores rich image caption formatting in its field and preserves the authored fallback through history", async () => {
  const initial = '<em>来源</em><a href="javascript:attack()">文字</a><script>attack()</script>';
  const { canvas, field } = await setup(null, null, {}, {}, "core/field");
  const input = canvas.view.dom.querySelector<HTMLElement>('[data-np-bound-field="binding_caption"]')!;
  const inner = quoteInlineView(input)!;
  expect(inner.editable).toBe(true);
  expect(input.textContent).toBe("作者说明");
  field("binding_caption").value = initial;
  field("binding_caption").dispatchEvent(new Event("input", { bubbles: true }));
  expect(input.querySelector("em")?.textContent).toBe("来源");
  expect(input.textContent).toBe("来源文字");
  expect(input.querySelector("script,a")).toBeNull();

  inner.focus();
  const strong = inner.state.schema.marks.strong!.create();
  inner.dispatch(inner.state.tr.addMark(2, 4, strong));
  expect(field("binding_caption").value).toBe("<em>来源</em><strong>文字</strong>");
  expect(canvas.getTree().blocks[0]?.attrs?.caption).toBe("作者说明");

  inner.dispatch(inner.state.tr.delete(0, 4));
  expect(bindingFieldValue(canvas.bindingForm!, "binding_caption")).toBe("");
  expect(input.hasAttribute("data-np-field-empty")).toBe(true);
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(input.querySelector("strong")?.textContent).toBe("文字");
  expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(input.hasAttribute("data-np-field-empty")).toBe(true);
  expect(canvas.getTree().blocks[0]?.attrs?.caption).toBe("作者说明");
});

function click(root: ParentNode, text: string) {
  const button = [...root.querySelectorAll("button")].find(
    (node) => node.textContent?.trim() === text || node.getAttribute("aria-label") === text,
  );
  if (!button) throw new Error("Missing " + text);
  button.click();
}

function addImageButton(ui: HTMLElement, sidebar: boolean) {
  return [...ui.querySelectorAll<HTMLButtonElement>("button")].find(
    (button) =>
      button.textContent?.trim() === __("ImageReplace.AddImage") &&
      !!button.closest(".npe-image-add-control") === sidebar,
  )!;
}

it("绑定尺寸保存重开保留123×77，分辨率只改来源和尺寸档并分两步撤销", async () => {
  const item = mediaInfo(7, { variants: { medium: { url: "/medium.png", width: 300, height: 200 } } });
  const { canvas, field } = await setup("sample/write", null, { media: 7, size: "full", link: "/independent", lightbox: { enabled: true } });
  const view = canvas.view;
  const before = canvas.getTree();
  expect(setImageDimensions(view.state.doc.firstChild!, { width: "123px", height: "77px", aspectRatio: "123/77", scale: "contain", focalPoint: { x: 0, y: 1 } }, true)(view.state, view.dispatch, view)).toBe(true);
  const saved = JSON.parse(JSON.stringify(canvas.getTree()));
  expect(saved.blocks[0].attrs).toMatchObject({ width: "123px", height: "77px", caption: "作者说明", link: "/independent", src: "/fallback.png" });
  expect(saved.blocks[0].bindings).toEqual(before.blocks[0]!.bindings);
  await vi.waitFor(() => expect(view.dom.querySelector("img")?.style.height).toBe("77px"));
  expect(view.dom.querySelector("img")?.style.width).toBe("123px");
  expect(undo(view.state, view.dispatch)).toBe(true);
  expect(canvas.getTree()).toEqual(before);
  expect(redo(view.state, view.dispatch)).toBe(true);
  expect(canvas.getTree()).toEqual(saved);
  canvas.setTree(saved);
  await vi.waitFor(() => expect(view.dom.querySelector("img")?.style.height).toBe("77px"));
  expect(setImageResolution(view.state.doc.firstChild!, item, "medium", canvas)(view.state, view.dispatch, view)).toBe(true);
  expect(field("binding_url").value).toBe("/medium.png");
  expect(canvas.getTree().blocks[0]).toEqual({ ...saved.blocks[0], attrs: { ...saved.blocks[0].attrs, size: "medium" } });
  expect(undo(view.state, view.dispatch)).toBe(true);
  expect(canvas.getTree()).toEqual(saved);
  expect(field("binding_url").value).toBe("/medium.png");
  expect(undo(view.state, view.dispatch)).toBe(true);
  expect(field("binding_url").value).toBe("/source.png");
  expect(canvas.getTree()).toEqual(saved);
  expect(undoDepth(view.state)).toBe(0);
  const sameSource = { ...item, url: field("binding_url").value };
  expect(setImageResolution(view.state.doc.firstChild!, sameSource, "full", canvas, true)(view.state, view.dispatch, view)).toBe(true);
  expect(canvas.getTree().blocks[0]!.attrs).not.toHaveProperty("lightbox");
  expect(canvas.getTree().blocks[0]!.attrs!.width).toBe("123px");
  expect(canvas.getTree().blocks[0]!.attrs!.focalPoint).toEqual({ x: 0, y: 1 });
  expect(field("binding_url").value).toBe("/source.png");
  expect(undo(view.state, view.dispatch)).toBe(true);
  expect(canvas.getTree()).toEqual(saved);
  for (const width of ["50%", "20em", "calc(50% - 10px)", "var(--qa-Image-Width, 240px)"]) {
    expect(setImageDimensions(view.state.doc.firstChild!, { width, height: "auto" }, true)(view.state, view.dispatch, view)).toBe(true);
    const authored = JSON.parse(JSON.stringify(canvas.getTree()));
    canvas.setTree(authored);
    await vi.waitFor(() => expect(view.dom.querySelector("img")?.style.width).toBe(width));
    expect(view.dom.querySelector("img")?.getAttribute("width")).toBeNull();
    expect(canvas.getTree()).toEqual(authored);
    expect(authored.blocks[0].bindings).toEqual(before.blocks[0]!.bindings);
    expect(field("binding_url").value).toBe("/source.png");
  }
});

it("图片尺寸与分辨率拒绝非法成组补丁、锁定、只读和过期绑定身份而不产生历史", async () => {
  const { canvas, field } = await setup("sample/write", null, { media: 7 });
  const view = canvas.view;
  const expected = view.state.doc.firstChild!;
  const before = canvas.getTree();
  for (const value of [
    "0", "-0", "-20px", "-1%", "-.5em", "20PX", "2e2px", "auto", "50%", ".5em", "2REM", "1cqw", "1dvh", "1rlh", "1q",
    "calc(50% - 10px)", "calc(2 * 3em)", "calc(3em / 2)",
    "min(50%, 20em)", "max(10px, 2rem)", "clamp(1px, 50%, 10em)",
    "var(--qa-Image-Width, 240px)", "calc(var(--Width) + 1px)",
    "var(--" + "a".repeat(505) + ")", "calc(".repeat(16) + "1px" + ")".repeat(16),
  ]) {
    expect(cssLength(value), value).toBe(value);
    expect(imageDimension(value), value).toBe(value);
  }
  for (const value of [
    "", "-1", "42", "NaNpx", "Infinitypx", "1e309px",
    "url(https://example.test/x)", "expression(alert(1))", "1px/*x*/", "1\\70x",
    "calc(1px", "calc(1px))", "unknown(1px)", "min()", "clamp(1px, 2px)",
    "calc(1px + 2)", "calc(1px * 2px)", "calc(1px / 0)", "calc(1 + 2)",
    "calc(1px+ 2px)", "calc(1px +2px)", "var(width)", "1px;position:fixed",
    "1".repeat(513) + "px", "calc(".repeat(17) + "1px" + ")".repeat(17),
  ]) {
    expect(cssLength(value), value).toBeNull();
    expect(imageDimension(value), value).toBeNull();
    expect(setImageDimensions(expected, { width: value })(view.state, view.dispatch, view), value).toBe(false);
  }
  expect(imageDimension(123)).toBe("123px");
  expect(imageDimension(0)).toBe("0px");
  for (const value of [-1, NaN, Number.NEGATIVE_INFINITY, Number.POSITIVE_INFINITY])
    expect(imageDimension(value)).toBeNull();
  for (const patch of [
    { width: "123px", height: -1 }, { width: "1px;color:red" }, { width: Number.POSITIVE_INFINITY },
    { aspectRatio: "1/0" }, { scale: "fill" }, { focalPoint: { x: NaN, y: 0 } },
    { focalPoint: { x: 0, y: 1.1 } }, { caption: "不可通过尺寸命令改图注" },
  ]) expect(setImageDimensions(expected, patch)(view.state, view.dispatch, view)).toBe(false);
  expect(canvas.getTree()).toEqual(before);
  expect(undoDepth(view.state)).toBe(0);
  const item = mediaInfo(7);
  expect(setImageResolution(expected, item, "medium", canvas)(view.state, view.dispatch, view)).toBe(false);
  expect(setImageResolution(expected, mediaInfo(8), "full", canvas)(view.state, view.dispatch, view)).toBe(false);
  for (const tree of [
    { ...before, blocks: [{ ...before.blocks[0]!, attrs: { ...before.blocks[0]!.attrs, lock: { editing: true } } }] },
    { ...before, blocks: [{ id: "content-section", type: "core/group", attrs: { templateLock: "contentOnly" }, children: [before.blocks[0]!] }] },
  ]) {
    canvas.setTree(tree);
    expect(setImageDimensions(expected, { width: 0 })(view.state, view.dispatch, view)).toBe(false);
    expect(setImageResolution(expected, item, "full", canvas)(view.state, view.dispatch, view)).toBe(false);
    expect(canvas.getTree()).toEqual(tree);
    expect(undoDepth(view.state)).toBe(0);
  }
  canvas.setTree(before);
  view.setProps({ editable: () => false });
  expect(setImageDimensions(expected, { width: 0 })(view.state, view.dispatch, view)).toBe(false);
  expect(setImageResolution(expected, item, "full", canvas)(view.state, view.dispatch, view)).toBe(false);
  view.setProps({ editable: () => true });
  const rebound = { ...before, blocks: [{ ...before.blocks[0]!, bindings: { src: { source: "sample/readonly", args: { key: "binding_url" } } } }] };
  canvas.setTree(rebound);
  await flush();
  await flush();
  expect(setImageDimensions(expected, { width: 0 })(view.state, view.dispatch, view)).toBe(false);
  expect(setImageResolution(expected, item, "full", canvas)(view.state, view.dispatch, view)).toBe(false);
  expect(setImageResolution(view.state.doc.firstChild!, item, "full", canvas)(view.state, view.dispatch, view)).toBe(false);
  expect(canvas.getTree()).toEqual(rebound);
  expect(field("binding_url").value).toBe("/source.png");
  expect(undoDepth(view.state)).toBe(0);
  canvas.setTree({ ...before, blocks: [{ ...before.blocks[0]!, id: "replacement" }] });
  expect(setImageDimensions(expected, { width: 0 })(view.state, view.dispatch, view)).toBe(false);
  expect(setImageResolution(expected, item, "full", canvas)(view.state, view.dispatch, view)).toBe(false);
});

it("绑定当前URL读取来源且可提交等于raw的不同值，重绑关闭旧草稿；纯字段URL只有一次历史", async () => {
  const { canvas, ui, field } = await setup("sample/write", null, {
    size: "full",
    width: 123,
    height: 77,
  });
  const before = canvas.getTree();
  const sidebar = ui.querySelector<HTMLElement>(".npe-image-add-control")!;
  expect(sidebar.querySelector("img")?.getAttribute("src")).toBe("/source.png");
  click(sidebar, "source.png");
  await flush();
  let menu = document.querySelector<HTMLElement>(".npe-image-replace")!;
  expect(menu.querySelector('a[href="/source.png"]')).not.toBeNull();
  click(menu, __("ImageReplace.EditURL"));
  await flush();
  let input = menu.querySelector<HTMLInputElement>('[role="combobox"]')!;
  expect(input.value).toBe("/source.png");
  input.value = "/fallback.png";
  input.dispatchEvent(new Event("input", { bubbles: true }));
  await flush();
  click(menu, __("ImageReplace.Apply"));
  await flush();
  expect(field("binding_url").value).toBe("/fallback.png");
  expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({
    src: "/fallback.png",
    width: 123,
    height: 77,
    size: "large",
  });
  undo(canvas.view.state, canvas.view.dispatch);
  expect(canvas.getTree()).toEqual(before);
  expect(field("binding_url").value).toBe("/fallback.png");
  undo(canvas.view.state, canvas.view.dispatch);
  expect(field("binding_url").value).toBe("/source.png");
  click(ui, __("ImageReplace.Replace"));
  await flush();
  menu = document.querySelector<HTMLElement>(".npe-image-replace")!;
  click(menu, __("ImageReplace.EditURL"));
  await flush();
  input = menu.querySelector<HTMLInputElement>('[role="combobox"]')!;
  input.value = "/stale-url.png";
  input.dispatchEvent(new Event("input", { bubbles: true }));
  await flush();
  const oldForm = input.closest("form")!;
  canvas.view.dispatch(
    canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
      src: { source: "sample/readonly", args: { key: "binding_url" } },
    }),
  );
  await flush();
  await flush();
  const rebound = canvas.getTree();
  expect(document.querySelector(".npe-image-replace")).toBeNull();
  oldForm.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
  expect(canvas.getTree()).toEqual(rebound);
  expect(field("binding_url").value).toBe("/source.png");
  const only = await setup("sample/write", null, { size: "large" });
  const original = only.canvas.getTree();
  replaceImage(
    "image",
    { kind: "url", url: "/field-only.png" },
    only.canvas,
  )(only.canvas.view.state, only.canvas.view.dispatch);
  expect(undoDepth(only.canvas.view.state)).toBe(1);
  undo(only.canvas.view.state, only.canvas.view.dispatch);
  expect(only.canvas.getTree()).toEqual(original);
  expect(only.field("binding_url").value).toBe("/source.png");
});

it("普通和绑定大卡片的URL输入不进入正文，无setter镜像没有可执行入口", async () => {
  for (const bound of [false, true]) {
    const { canvas, ui, field } = await setup(bound ? "sample/write" : null, null);
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(TextSelection.create(canvas.view.state.doc, 1)),
    );
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
    );
    expect(canvas.view.dom.querySelector(".npe-editing-image-caption")).not.toBeNull();
    replaceImage("image", { kind: "reset" }, canvas)(canvas.view.state, canvas.view.dispatch);
    await flush();
    expect(canvas.view.dom.querySelector(".npe-editing-image-caption")).toBeNull();
    const empty = canvas.getTree();
    const card = canvas.view.dom.querySelector<HTMLElement>(".npe-image-empty-card")!;
    expect(card).not.toBeNull();
    click(card, __("ImagePlaceholder.InsertURL"));
    const input = card.querySelector<HTMLInputElement>('[role="combobox"]')!;
    expect(
      input.dispatchEvent(
        new MouseEvent("mousedown", {
          bubbles: true,
          cancelable: true,
          button: 0,
        }),
      ),
    ).toBe(true);
    expect(document.activeElement).toBe(input);
    input.value = "javascript:bad";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    click(card, __("ImageReplace.Submit"));
    expect(input.getAttribute("aria-invalid")).toBe("true");
    expect(card.querySelector<HTMLElement>('[role="alert"]')!.hidden).toBe(false);
    expect(canvas.getTree()).toEqual(empty);
    input.value = "/card-added.png";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    expect(input.hasAttribute("aria-invalid")).toBe(false);
    expect(canvas.getTree()).toEqual(empty);
    click(card, __("ImageReplace.Submit"));
    await flush();
    if (bound) expect(field("binding_url").value).toBe("/card-added.png");
    else expect(canvas.getTree().blocks[0]!.attrs!.src).toBe("/card-added.png");
    expect(canvas.view.dom.querySelector(".npe-editing-image-caption")).toBeNull();
    if (bound) {
      replaceImage("image", { kind: "reset" }, canvas)(canvas.view.state, canvas.view.dispatch);
      canvas.view.dispatch(
        canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
          src: { source: "sample/readonly", args: { key: "binding_url" } },
        }),
      );
      await flush();
      await flush();
      expect(canvas.view.dom.querySelector(".npe-image-empty-card button")).toBeNull();
      expect(addImageButton(ui, false)).toBeUndefined();
      expect(addImageButton(ui, true)).toBeUndefined();
    }
  }
});

it.each([false, true])(
  "添加图片的侧栏=%s入口从省略态恢复媒体，普通和双绑定的历史/原文布局保持",
  async (sidebar) => {
    for (const bound of [false, true]) {
      const { canvas, ui, media, field } = await setup(
        bound ? "sample/write" : null,
        bound ? "sample/write" : null,
        { width: 123, height: 77, link: "/target", rel: "external", size: "large" },
      );
      replaceImage("image", { kind: "reset" }, canvas)(canvas.view.state, canvas.view.dispatch);
      await flush();
      const reset = canvas.getTree();
      expect(addImageButton(ui, false)).toBeDefined();
      expect(addImageButton(ui, true)).toBeDefined();
      expect(ui.querySelector('[aria-label="添加说明文字"]')).toBeNull();
      addImageButton(ui, sidebar).click();
      await flush();
      const menu = document.querySelector<HTMLElement>(".npe-image-replace")!;
      expect(
        [...menu.querySelectorAll('[role="menuitem"]')].map((node) => node.textContent?.trim()),
      ).toEqual([__("ImageReplace.OpenLibrary"), __("ImageReplace.Upload")]);
      expect(menu.querySelector('input[role="combobox"]')).not.toBeNull();
      vi.spyOn(media, "pick").mockResolvedValue([
        mediaInfo(71, { url: "/new-added.png", alt: "", width: 900, height: 600 }),
      ]);
      click(menu, __("ImageReplace.OpenLibrary"));
      await flush();
      expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({
        media: 71,
        width: 123,
        height: 77,
      });
      expect(canvas.view.state.doc.firstChild!.attrs.size).toBe("full");
      if (bound) {
        expect(field("binding_url").value).toBe("/new-added.png");
        expect(field("binding_alt").value).toBe("");
        expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({
          src: "/fallback.png",
          alt: "作者回退",
        });
      } else expect(canvas.getTree().blocks[0]!.attrs!.src).toBe("/new-added.png");
      expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(reset);
      if (bound) {
        expect(field("binding_url").value).toBe("/new-added.png");
        expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
        expect(bindingFieldValue(canvas.bindingForm!, "binding_url")).toBeUndefined();
      }
    }
  },
);

it("空态添加选择器期间撤销重置或恢复来源，返回不能覆盖同ID同绑定的后续状态", async () => {
  for (const change of ["undo", "field"]) {
    const { canvas, ui, media, field } = await setup("sample/write", null);
    replaceImage("image", { kind: "reset" }, canvas)(canvas.view.state, canvas.view.dispatch);
    await flush();
    let finish!: (items: readonly ReturnType<typeof mediaInfo>[]) => void;
    vi.spyOn(media, "pick").mockReturnValue(
      new Promise((resolve) => {
        finish = resolve;
      }),
    );
    addImageButton(ui, false).click();
    await flush();
    click(document.querySelector(".npe-image-replace")!, __("ImageReplace.OpenLibrary"));
    if (change === "undo") {
      undo(canvas.view.state, canvas.view.dispatch);
      undo(canvas.view.state, canvas.view.dispatch);
    } else {
      field("binding_url").value = "/later.png";
      field("binding_url").dispatchEvent(new Event("input", { bubbles: true }));
    }
    const current = canvas.getTree(),
      value = field("binding_url").value;
    finish([mediaInfo(72, { url: "/stale.png" })]);
    await flush();
    await flush();
    expect(canvas.getTree()).toEqual(current);
    expect(field("binding_url").value).toBe(value);
  }
});

it("大卡片上传统一媒体替换并保留作者布局，等待期间撤销或换绑不能写入旧目标", async () => {
  for (const bound of [false, true]) {
    for (const change of ["upload", "undo", "binding"]) {
      const { canvas, media, field } = await setup(bound ? "sample/write" : null, null, {
        width: 400,
        height: 77,
        link: "/author-link",
        size: "large",
      });
      replaceImage("image", { kind: "reset" }, canvas)(canvas.view.state, canvas.view.dispatch);
      await flush();
      const empty = canvas.getTree();
      let finish!: (item: ReturnType<typeof mediaInfo>) => void;
      const upload = vi.spyOn(media, "upload").mockReturnValue(
        new Promise((resolve) => {
          finish = resolve;
        }),
      );
      click(canvas.view.dom.querySelector(".npe-image-empty-card")!, __("ImageReplace.Upload"));
      const input = canvas.view.dom.querySelector<HTMLInputElement>('input[type="file"]')!;
      const file = new File(["image"], "uploaded.png", { type: "image/png" });
      Object.defineProperty(input, "files", { configurable: true, value: [file] });
      input.dispatchEvent(new Event("change", { bubbles: true }));
      expect(upload).toHaveBeenCalledWith(file);
      if (change === "undo") {
        undo(canvas.view.state, canvas.view.dispatch);
        if (bound) undo(canvas.view.state, canvas.view.dispatch);
      } else if (change === "binding") {
        const found = findById(canvas.view.state.doc, "image")!;
        canvas.view.dispatch(
          canvas.view.state.tr.setNodeMarkup(found.pos, undefined, {
            ...found.node.attrs,
            [BINDINGS_ATTR]: { src: { source: "sample/readonly", args: { key: "binding_url" } } },
          }),
        );
      }
      const current = canvas.getTree(),
        value = field("binding_url").value;
      finish(mediaInfo(73, { url: "/uploaded.png", width: 900, height: 600 }));
      await flush();
      await flush();
      if (change !== "upload") {
        expect(canvas.getTree()).toEqual(current);
        expect(field("binding_url").value).toBe(value);
        continue;
      }
      expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({
        media: 73,
        width: 400,
        height: 77,
      });
      expect(canvas.view.state.doc.firstChild!.attrs).toMatchObject({ size: "full", link: "" });
      if (bound) {
        expect(field("binding_url").value).toBe("/uploaded.png");
        expect(canvas.getTree().blocks[0]!.attrs!.src).toBe("/fallback.png");
      } else expect(canvas.getTree().blocks[0]!.attrs!.src).toBe("/uploaded.png");
      expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(empty);
      if (bound) {
        expect(field("binding_url").value).toBe("/uploaded.png");
        expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
        expect(bindingFieldValue(canvas.bindingForm!, "binding_url")).toBeUndefined();
      }
    }
  }
});

it.each([false, true])(
  "普通空图侧栏=%s添加URL沿用显式布局，提交后一次撤销回空态",
  async (sidebar) => {
    const { canvas, ui } = await setup(null, null, { width: 123, height: 77, size: "large" });
    replaceImage("image", { kind: "reset" }, canvas)(canvas.view.state, canvas.view.dispatch);
    await flush();
    const empty = canvas.getTree();
    addImageButton(ui, sidebar).click();
    await flush();
    const dialog = document.querySelector<HTMLElement>(".npe-image-replace")!;
    const input = dialog.querySelector<HTMLInputElement>('[role="combobox"]')!;
    expect(input.labels?.[0]?.textContent).toBe(__("ImageReplace.PasteOrTypeURL"));
    expect(input.type).toBe("text");
    input.value = sidebar ? "example.test/direct-added.png" : "/direct-added.png";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    click(dialog, __("ImageReplace.Submit"));
    await flush();
    expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({
      src: sidebar ? "https://example.test/direct-added.png" : "/direct-added.png",
      width: 123,
      height: 77,
      size: "large",
    });
    expect(canvas.getTree().blocks[0]!.attrs).not.toHaveProperty("media");
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(canvas.getTree()).toEqual(empty);
  },
);

it.each([false, true])(
  "绑定空图侧栏=%s添加URL写来源保留原文和布局，字段及尺寸档分两步撤销",
  async (sidebar) => {
    const { canvas, ui, field } = await setup("sample/write", null, {
      width: 123,
      height: 77,
      size: "medium",
    });
    replaceImage("image", { kind: "reset" }, canvas)(canvas.view.state, canvas.view.dispatch);
    await flush();
    const empty = canvas.getTree();
    addImageButton(ui, sidebar).click();
    await flush();
    const dialog = document.querySelector<HTMLElement>(".npe-image-replace")!;
    const input = dialog.querySelector<HTMLInputElement>('[role="combobox"]')!;
    input.value = "/bound-direct.png";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    await flush();
    click(dialog, __("ImageReplace.Submit"));
    await flush();
    expect(field("binding_url").value).toBe("/bound-direct.png");
    expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({
      src: "/fallback.png",
      width: 123,
      height: 77,
      size: "large",
    });
    expect(canvas.getTree().blocks[0]!.attrs).not.toHaveProperty("media");
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(canvas.getTree()).toEqual(empty);
    expect(field("binding_url").value).toBe("/bound-direct.png");
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(bindingFieldValue(canvas.bindingForm!, "binding_url")).toBeUndefined();
  },
);

it.each([
  ["普通图片", null, null],
  ["可写URL", "sample/write", null],
  ["可写URL与alt", "sample/write", "sample/write"],
  ["可写URL与只读alt", "sample/write", "sample/readonly"],
  ["仅可写alt", null, "sample/write"],
  ["仅禁止直改alt", null, "sample/denied"],
  ["可写URL与禁止直改alt", "sample/write", "sample/denied"],
])("%s重置遵循WP属性边界，普通一次及绑定两次撤销重做保留中间态", async (_name, src, alt) => {
  const retained = {
    width: 123,
    height: 77,
    size: "large",
    link: "/target",
    linkDestination: "custom",
    linkTarget: "_blank",
    rel: "external",
  };
  const { canvas, ui, field } = await setup(src, alt, retained);
  const before = canvas.getTree();
  click(ui, "替换");
  await flush();
  click(document.querySelector(".npe-image-replace")!, "重置");
  await flush();
  const block = canvas.getTree().blocks[0]!;
  const resetTree = canvas.getTree();
  expect(block.attrs).toMatchObject(retained);
  expect(block.attrs).not.toHaveProperty("caption");
  expect(block.attrs).not.toHaveProperty("media");
  expect(block.bindings).toEqual(before.blocks[0]!.bindings);
  if (src) {
    expect(block.attrs).toMatchObject({ src: "/fallback.png", url: "/legacy-fallback.png" });
    expect(field("binding_url").hasAttribute("data-np-binding-omitted")).toBe(true);
    expect(canvas.view.dom.querySelector('[data-binding-image-empty="true"] svg')).not.toBeNull();
    expect(canvas.view.dom.querySelector("img")).toBeNull();
  } else {
    expect(block.attrs).not.toHaveProperty("src");
    expect(block.attrs).not.toHaveProperty("url");
    expect(field("binding_url").value).toBe("/source.png");
  }
  const writableAlt = alt === "sample/write" || alt === "sample/denied";
  const fieldHistory = !!src || writableAlt;
  if (writableAlt) {
    expect(block.attrs?.alt).toBe("作者回退");
    expect(field("binding_alt").hasAttribute("data-np-binding-omitted")).toBe(true);
  } else {
    expect(block.attrs?.alt).toBe("");
    expect(field("binding_alt").value).toBe("来源替代文本");
  }
  expect(
    [...ui.querySelectorAll("button")].some((button) => button.textContent?.trim() === "替换"),
  ).toBe(false);
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  await flush();
  expect(canvas.getTree()).toEqual(before);
  if (fieldHistory) {
    expect(bindingFieldValue(canvas.bindingForm!, "binding_url")).toBe(
      src ? undefined : "/source.png",
    );
    expect(bindingFieldValue(canvas.bindingForm!, "binding_alt")).toBe(
      writableAlt ? undefined : "来源替代文本",
    );
    if (src)
      expect(canvas.view.dom.querySelector('[data-binding-image-empty="true"]')).not.toBeNull();
    expect(undoDepth(canvas.view.state)).toBe(1);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  }
  expect(field("binding_url").value).toBe("/source.png");
  expect(field("binding_alt").value).toBe("来源替代文本");
  expect(undoDepth(canvas.view.state)).toBe(0);
  if (src) await vi.waitFor(() => expect(canvas.view.dom.querySelector("img")).not.toBeNull());
  expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  if (fieldHistory) {
    expect(canvas.getTree()).toEqual(before);
    expect(bindingFieldValue(canvas.bindingForm!, "binding_url")).toBe(
      src ? undefined : "/source.png",
    );
    expect(bindingFieldValue(canvas.bindingForm!, "binding_alt")).toBe(
      writableAlt ? undefined : "来源替代文本",
    );
    expect(redoDepth(canvas.view.state)).toBe(1);
    expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  }
  expect(canvas.getTree()).toEqual(resetTree);
  expect(redoDepth(canvas.view.state)).toBe(0);
  if (src) {
    expect(canvas.view.dom.querySelector('[data-binding-image-empty="true"]')).not.toBeNull();
    expect(bindingFieldValue(canvas.bindingForm!, "binding_url")).toBeUndefined();
  }
});

it("媒体空菜单保留可聚焦的默认项，禁用重置不执行；输入后逐项重置并保护旧菜单目标", async () => {
  const { canvas, ui } = await setup(null, null, { src: "", url: "", alt: "", caption: "" });
  const before = canvas.getTree();
  click(ui, __("ImageBinding.MediaOptions"));
  await flush();
  const menu = () => document.querySelector<HTMLElement>(".npe-image-media-menu")!;
  const defaults = [...menu().querySelectorAll<HTMLButtonElement>('[role="menuitemcheckbox"]')];
  expect(defaults).toHaveLength(3);
  for (const item of defaults) {
    expect(item.getAttribute("aria-checked")).toBe("true");
    expect(item.getAttribute("aria-disabled")).toBe("true");
    expect(item.disabled).toBe(false);
    item.focus();
    item.click();
    expect(document.activeElement).toBe(item);
    expect(menu()).not.toBeNull();
    expect(canvas.getTree()).toEqual(before);
  }
  const all = menu().querySelector<HTMLButtonElement>('[role="menuitem"]')!;
  expect(all.getAttribute("aria-disabled")).toBe("true");
  all.click();
  expect(menu()).not.toBeNull();
  expect(undoDepth(canvas.view.state)).toBe(0);
  menu().dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
  await flush();
  expect(menu()).toBeNull();
  const alt = ui.querySelector<HTMLTextAreaElement>('textarea[id$="-alt"]')!;
  alt.value = "作者输入";
  alt.dispatchEvent(new Event("input", { bubbles: true }));
  await flush();
  expect(canvas.getTree().blocks[0]!.attrs?.alt).toBe("作者输入");
  click(ui, __("ImageBinding.MediaOptions"));
  await flush();
  const oldReset = menu().querySelector<HTMLButtonElement>(
    `[aria-label="${__("Common.Reset")} ${__("Common.AlternativeText")}"]`,
  )!;
  expect(oldReset.getAttribute("aria-disabled")).toBeNull();
  oldReset.click();
  await flush();
  expect(canvas.getTree().blocks[0]!.attrs?.alt).toBe("");
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  await flush();
  expect(canvas.getTree().blocks[0]!.attrs?.alt).toBe("作者输入");
  click(ui, __("ImageBinding.MediaOptions"));
  await flush();
  const staleReset = menu().querySelector<HTMLButtonElement>(
    `[aria-label="${__("Common.Reset")} ${__("Common.AlternativeText")}"]`,
  )!;
  canvas.view.dispatch(
    canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
      alt: { source: "sample/write", args: { key: "binding_alt" } },
    }),
  );
  staleReset.click();
  await flush();
  expect(canvas.getTree().blocks[0]!.attrs?.alt).toBe("作者输入");
  expect(menu()).toBeNull();
});

it.each(["sample/write", "sample/denied", "sample/readonly"])(
  "%s媒体菜单逐项和全部重置遵循来源边界，不丢布局链接，历史按正文和字段分开",
  async (source) => {
    const retained = { width: 400, height: 100, size: "large", link: "/retained", rel: "external" };
    const { canvas, field } = await setup(source, source, retained);
    const { view } = canvas;
    const before = canvas.getTree();
    const reset = (part: "image" | "alt" | "all" | "decorative") =>
      resetImageMedia(view.state.doc.firstChild!, part, canvas)(view.state, view.dispatch, view);
    const setter = source !== "sample/readonly";
    expect(reset("alt")).toBe(true);
    const altReset = canvas.getTree().blocks[0]!;
    expect(altReset.attrs).toMatchObject({
      ...retained,
      src: "/fallback.png",
      caption: "作者说明",
    });
    expect(altReset.bindings).toEqual(before.blocks[0]!.bindings);
    expect(altReset.attrs?.alt).toBe(setter ? "作者回退" : "");
    expect(bindingFieldValue(canvas.bindingForm!, "binding_alt")).toBe(
      setter ? undefined : "来源替代文本",
    );
    expect(field("binding_url").value).toBe("/source.png");
    expect(undoDepth(view.state)).toBe(1);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree()).toEqual(before);
    expect(field("binding_alt").value).toBe("来源替代文本");
    if (source !== "sample/write") expect(reset("image")).toBe(false);
    expect(reset("all")).toBe(true);
    const after = canvas.getTree();
    expect(after.blocks[0]!.attrs).toMatchObject(retained);
    expect(after.blocks[0]!.attrs).not.toHaveProperty("caption");
    expect(after.blocks[0]!.attrs?.src).toBe(setter ? "/fallback.png" : undefined);
    expect(after.blocks[0]!.attrs?.alt).toBe(setter ? "作者回退" : "");
    expect(after.blocks[0]!.bindings).toEqual(before.blocks[0]!.bindings);
    expect(bindingFieldValue(canvas.bindingForm!, "binding_url")).toBe(
      setter ? undefined : "/source.png",
    );
    expect(bindingFieldValue(canvas.bindingForm!, "binding_alt")).toBe(
      setter ? undefined : "来源替代文本",
    );
    const depth = undoDepth(view.state);
    expect(reset("all")).toBe(true);
    expect(undoDepth(view.state)).toBe(depth);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree()).toEqual(before);
    if (setter) {
      expect(bindingFieldValue(canvas.bindingForm!, "binding_alt")).toBeUndefined();
      expect(undo(view.state, view.dispatch)).toBe(true);
    }
    expect(field("binding_url").value).toBe("/source.png");
    expect(field("binding_alt").value).toBe("来源替代文本");
    expect(undoDepth(view.state)).toBe(0);
    expect(redo(view.state, view.dispatch)).toBe(true);
    if (setter) expect(redo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree()).toEqual(after);
  },
);

it("媒体菜单拒绝未加载、无效字段、重绑和只读宿主，装饰逐项重置仅清标记", async () => {
  for (const source of ["sample/pending", "sample/reject"]) {
    const { canvas, field } = await setup("sample/write", source);
    const { view } = canvas;
    const before = canvas.getTree();
    expect(
      resetImageMedia(view.state.doc.firstChild!, "all", canvas)(view.state, view.dispatch, view),
    ).toBe(false);
    expect(canvas.getTree()).toEqual(before);
    expect(field("binding_url").value).toBe("/source.png");
    expect(field("binding_alt").value).toBe("来源替代文本");
    expect(undoDepth(view.state)).toBe(0);
  }
  const { canvas, field } = await setup();
  const { view } = canvas;
  const stale = resetImageMedia(view.state.doc.firstChild!, "all", canvas);
  view.dispatch(
    view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
      alt: { source: "sample/readonly", args: { key: "binding_alt" } },
    }),
  );
  const rebound = canvas.getTree();
  expect(stale(view.state, view.dispatch, view)).toBe(false);
  expect(canvas.getTree()).toEqual(rebound);
  view.setProps({ editable: () => false });
  expect(
    resetImageMedia(view.state.doc.firstChild!, "all", canvas)(view.state, view.dispatch),
  ).toBe(false);
  view.setProps({ editable: () => true });
  view.dispatch(view.state.tr.setNodeAttribute(0, "isDecorative", true));
  const decorated = view.state.doc.firstChild!;
  expect(
    resetImageMedia(view.state.doc.firstChild!, "decorative", canvas)(
      view.state,
      view.dispatch,
      view,
    ),
  ).toBe(true);
  expect(view.state.doc.firstChild!.attrs).toEqual({
    ...decorated.attrs,
    isDecorative: null,
  });
  expect(view.state.doc.firstChild!.content.eq(decorated.content)).toBe(true);
  expect(field("binding_alt").value).toBe("来源替代文本");
  expect(field("binding_url").value).toBe("/source.png");
});

it.each([null, "sample/write", "sample/denied", "sample/readonly"])(
  "%s替代文本装饰操作使用正常编辑权限；关闭只改标记，开启按正文再字段撤销",
  async (source) => {
    const { canvas, field } = await setup(null, source, {
      width: 400,
      height: 100,
      size: "full",
      link: "/target",
      linkDestination: "custom",
      linkTarget: "_blank",
      rel: "external",
    });
    const { view } = canvas;
    const before = canvas.getTree();
    const allowed = source === null || source === "sample/write";
    expect(setImageDecorative(true, canvas)(view.state, view.dispatch, view)).toBe(allowed);
    if (!allowed) {
      expect(canvas.getTree()).toEqual(before);
      expect(field("binding_alt").value).toBe("来源替代文本");
      expect(undoDepth(view.state)).toBe(0);
      return;
    }
    const decorated = canvas.getTree();
    expect(decorated.blocks[0]!.attrs).toMatchObject({
      src: "/fallback.png",
      width: 400,
      height: 100,
      isDecorative: true,
    });
    expect(view.state.doc.firstChild!.attrs.size).toBe("full");
    for (const name of ["caption", "link", "linkDestination", "linkTarget", "rel"])
      expect(decorated.blocks[0]!.attrs).not.toHaveProperty(name);
    expect(decorated.blocks[0]!.bindings).toEqual(before.blocks[0]!.bindings);
    expect(decorated.blocks[0]!.attrs?.alt).toBe(source ? "作者回退" : undefined);
    expect(field("binding_alt").value).toBe(source ? "" : "来源替代文本");
    expect(field("binding_alt").hasAttribute("data-np-binding-omitted")).toBe(false);
    expect(setImageDecorative(false, canvas)(view.state, view.dispatch, view)).toBe(true);
    expect(canvas.getTree().blocks[0]!.attrs?.isDecorative).toBeUndefined();
    expect(field("binding_alt").value).toBe(source ? "" : "来源替代文本");
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree()).toEqual(decorated);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(canvas.getTree()).toEqual(before);
    if (source) {
      expect(field("binding_alt").value).toBe("");
      expect(undo(view.state, view.dispatch)).toBe(true);
    }
    expect(field("binding_alt").value).toBe("来源替代文本");
    expect(undoDepth(view.state)).toBe(0);
    canvas.setTree(decorated);
    expect(canvas.getTree()).toEqual(decorated);
    expect(view.state.doc.firstChild!.attrs.alt).toBe(source ? "作者回退" : "");
  },
);

it("重置或明确空串显示占位，保存重开后可添加图片，未加载模块不冒充清空", async () => {
  const { canvas, field } = await setup();
  expect(
    replaceImage("image", { kind: "reset" }, canvas)(canvas.view.state, canvas.view.dispatch),
  ).toBe(true);
  expect(canvas.view.dom.querySelector('[data-binding-image-empty="true"]')).not.toBeNull();
  field("binding_url").value = "/restored.png";
  field("binding_url").dispatchEvent(new Event("input", { bubbles: true }));
  await vi.waitFor(() =>
    expect(canvas.view.dom.querySelector('img[src="/restored.png"]')).not.toBeNull(),
  );
  expect(canvas.view.dom.querySelector('[data-binding-image-empty="true"]')).toBeNull();
  const unknown = await setup("sample/pending", null);
  const before = unknown.canvas.getTree();
  expect(
    replaceImage(
      "image",
      { kind: "reset" },
      unknown.canvas,
    )(unknown.canvas.view.state, unknown.canvas.view.dispatch),
  ).toBe(false);
  expect(unknown.canvas.getTree()).toEqual(before);
  expect(unknown.canvas.view.dom.querySelector('[data-binding-image-empty="true"]')).toBeNull();
  const legacy = await setup("sample/legacy", null);
  expect(
    replaceImage(
      "image",
      { kind: "reset" },
      legacy.canvas,
    )(legacy.canvas.view.state, legacy.canvas.view.dispatch),
  ).toBe(true);
  expect(legacy.field("binding_url").value).toBe("");
  expect(legacy.field("binding_url").hasAttribute("data-np-binding-omitted")).toBe(false);
  expect(legacy.field("binding_url").hasAttribute("data-np-binding-empty")).toBe(true);
  expect(legacy.canvas.view.dom.querySelector('[data-binding-image-empty="true"]')).not.toBeNull();
  const reopened = await setup("sample/write", null, {
    width: 123, height: 77, className: "bound-empty-photo", anchor: "bound-photo",
    customMarginTop: "27px", borderRadius: { all: "14px" },
  }, { binding_url: "" });
  const raw = reopened.canvas.getTree();
  expect(reopened.canvas.view.dom.querySelector("img")).toBeNull();
  const empty = reopened.canvas.view.dom.querySelector<HTMLElement>('figure[data-binding-image-empty="true"]')!;
  expect(empty.id).toBe("bound-photo");
  expect(empty.classList.contains("bound-empty-photo")).toBe(true);
  expect(empty.style.marginTop).toBe("27px");
  expect(empty.querySelector("svg")?.getAttribute("style")).toContain("border-radius:14px");
  expect(empty.querySelector("figcaption")?.hidden).toBe(true);
  expect(reopened.ui.querySelector('.npe-image-add-control button')?.getAttribute("aria-label")).toBe(__("ImageReplace.AddImage"));
  expect(raw.blocks[0]!.attrs?.src).toBe("/fallback.png");
  expect(replaceImage("image", { kind: "url", url: "/new-after-empty.png", size: "large" }, reopened.canvas)(reopened.canvas.view.state, reopened.canvas.view.dispatch)).toBe(true);
  await vi.waitFor(() => expect(reopened.canvas.view.dom.querySelector('img[src="/new-after-empty.png"]')).not.toBeNull());
  expect(reopened.canvas.view.dom.querySelector("figure")).toBe(empty);
  expect(empty.querySelector("figcaption")?.hidden).toBe(false);
  expect(undo(reopened.canvas.view.state, reopened.canvas.view.dispatch)).toBe(true);
  if (reopened.field("binding_url").value !== "") expect(undo(reopened.canvas.view.state, reopened.canvas.view.dispatch)).toBe(true);
  expect(reopened.field("binding_url").hasAttribute("data-np-binding-empty")).toBe(true);
  expect(reopened.canvas.getTree()).toEqual(raw);
  expect(reopened.canvas.view.dom.querySelector("img")).toBeNull();
  const altOnly = await setup(null, "sample/write", { width: 400, height: 77 });
  expect(resetImageMedia(altOnly.canvas.view.state.doc.firstChild!, "all", altOnly.canvas)(altOnly.canvas.view.state, altOnly.canvas.view.dispatch)).toBe(true);
  const resetTree = altOnly.canvas.getTree();
  altOnly.canvas.setTree(resetTree);
  await flush();
  expect(altOnly.canvas.view.dom.querySelector("img")).toBeNull();
  const card = altOnly.canvas.view.dom.querySelector(".npe-image-empty-card")!;
  click(card, __("ImagePlaceholder.InsertURL"));
  const address = card.querySelector<HTMLInputElement>('[role="combobox"]')!;
  address.value = "/alt-only-added.png";
  click(card, __("ImageReplace.Submit"));
  expect(altOnly.canvas.getTree().blocks[0]!.attrs?.src).toBe("/alt-only-added.png");
  expect(altOnly.canvas.getTree().blocks[0]!.bindings).toEqual(resetTree.blocks[0]!.bindings);
});

it("共享已省略字段的无setter图片镜像同步占位，新建节点视图、撤销和手动恢复均跟随来源", async () => {
  const { canvas, store, field } = await setup("sample/write", null);
  const first = canvas.getTree().blocks[0]!;
  const tree = {
    v: 1 as const,
    blocks: [
      first,
      {
        ...first,
        id: "mirror",
        bindings: { src: { source: "sample/readonly", args: { key: "binding_url" } } },
      },
    ],
  };
  canvas.setTree(tree);
  store.notify();
  await flush();
  await flush();
  expect(
    replaceImage("mirror", { kind: "reset" }, canvas)(canvas.view.state, canvas.view.dispatch),
  ).toBe(false);
  expect(
    replaceImage("image", { kind: "reset" }, canvas)(canvas.view.state, canvas.view.dispatch),
  ).toBe(true);
  expect(canvas.view.dom.querySelectorAll('[data-binding-image-empty="true"]')).toHaveLength(2);
  expect(canvas.view.dom.querySelector("img")).toBeNull();
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(canvas.getTree()).toEqual(tree);
  expect(bindingFieldValue(canvas.bindingForm!, "binding_url")).toBeUndefined();
  expect(canvas.view.dom.querySelectorAll('[data-binding-image-empty="true"]')).toHaveLength(2);
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  await vi.waitFor(() => expect(canvas.view.dom.querySelectorAll("img")).toHaveLength(2));
  expect(field("binding_url").value).toBe("/source.png");
  expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(canvas.getTree()).toEqual(tree);
  expect(canvas.view.dom.querySelectorAll('[data-binding-image-empty="true"]')).toHaveLength(2);
  expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  const omittedTree = canvas.getTree();
  canvas.setTree(omittedTree);
  store.notify();
  await flush();
  expect(canvas.view.dom.querySelectorAll('[data-binding-image-empty="true"]')).toHaveLength(2);
  field("binding_url").value = "/reconciled.png";
  field("binding_url").dispatchEvent(new Event("input", { bubbles: true }));
  await vi.waitFor(() =>
    expect(
      [...canvas.view.dom.querySelectorAll("img")].map((img) => img.getAttribute("src")),
    ).toEqual(["/reconciled.png", "/reconciled.png"]),
  );
  canvas.setTree(canvas.getTree());
  store.notify();
  await flush();
  await vi.waitFor(() =>
    expect(canvas.view.dom.querySelectorAll('img[src="/reconciled.png"]')).toHaveLength(2),
  );
  expect(canvas.view.dom.querySelector('[data-binding-image-empty="true"]')).toBeNull();
});

it("重置字段或正文被过滤器拒绝时不发布部分修改或留下半次撤销，媒体替换仍一次撤销", async () => {
  const { canvas, field } = await setup();
  let reject: "field" | "body" | null = null;
  const seen: string[] = [];
  const filter = new Plugin({
    filterTransaction(tr) {
      const fields = tr.steps.some((step) => step instanceof FieldEdit);
      if (tr.docChanged) seen.push(fields ? "field" : "body");
      return reject === "field" ? !fields : reject === "body" ? !tr.docChanged || fields : true;
    },
  });
  canvas.view.updateState(
    canvas.view.state.reconfigure({ plugins: [...canvas.view.state.plugins, filter] }),
  );
  const before = canvas.getTree();
  for (const phase of ["field", "body"] as const) {
    reject = phase;
    seen.length = 0;
    const previous = canvas.view.state;
    expect(replaceImage("image", { kind: "reset" }, canvas)(previous, canvas.view.dispatch)).toBe(
      true,
    );
    expect(seen).toEqual(phase === "field" ? ["field"] : ["field", "body"]);
    expect(canvas.view.state).toBe(previous);
    expect(canvas.getTree()).toEqual(before);
    expect(field("binding_url").value).toBe("/source.png");
    expect(field("binding_alt").value).toBe("来源替代文本");
    expect(bindingFieldValue(canvas.bindingForm!, "binding_url")).toBe("/source.png");
    expect(field("binding_url").hasAttribute("data-np-binding-omitted")).toBe(false);
    expect(field("binding_alt").hasAttribute("data-np-binding-omitted")).toBe(false);
    expect(undoDepth(canvas.view.state)).toBe(0);
    expect(redoDepth(canvas.view.state)).toBe(0);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(false);
  }
  reject = null;
  expect(
    replaceImage(
      "image",
      { kind: "media", item: mediaInfo(44) },
      canvas,
    )(canvas.view.state, canvas.view.dispatch),
  ).toBe(true);
  expect(undoDepth(canvas.view.state)).toBe(1);
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(canvas.getTree()).toEqual(before);
  expect(field("binding_url").value).toBe("/source.png");
  expect(field("binding_alt").value).toBe("来源替代文本");
  expect(undoDepth(canvas.view.state)).toBe(0);
});

it("图片alt侧栏textarea读写同值来源并可撤销，readonly保留可见且图注仍能编辑", async () => {
  const { canvas, ui, field, store } = await setup(null);
  render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, ui);
  await flush();
  expect(ui.querySelector('[id$="-image-tab-content"]')!.getAttribute("aria-selected")).toBe(
    "true",
  );
  expect(ui.querySelector(".npe-image-resolution")).toBeNull();
  const original = canvas.getTree();
  let alt = ui.querySelector<HTMLTextAreaElement>('textarea[id$="-alt"]')!;
  expect(alt.value).toBe("来源替代文本");
  expect(alt.readOnly).toBe(false);
  alt.value = "编辑来源🚀";
  alt.dispatchEvent(new Event("input", { bubbles: true }));
  expect(field("binding_alt").value).toBe("编辑来源🚀");
  expect(canvas.getTree()).toEqual(original);
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  await flush();
  expect(field("binding_alt").value).toBe("来源替代文本");
  ui.querySelector<HTMLButtonElement>('[id$="-image-tab-settings"]')!.click();
  await flush();
  expect(ui.querySelector('textarea[id$="-alt"]')).toBeNull();
  expect(ui.textContent).toContain(__("QueryPanel.Advanced"));
  ui.querySelector<HTMLButtonElement>('[id$="-image-tab-content"]')!.click();
  await flush();
  expect(ui.querySelector<HTMLTextAreaElement>('textarea[id$="-alt"]')!.value).toBe("来源替代文本");
  const node = canvas.view.state.doc.firstChild!;
  canvas.view.dispatch(
    canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
      alt: { source: "sample/readonly", args: { key: "binding_alt" } },
    }),
  );
  await flush();
  await flush();
  alt = ui.querySelector<HTMLTextAreaElement>('textarea[id$="-alt"]')!;
  expect(alt.value).toBe("来源替代文本");
  expect(alt.readOnly).toBe(true);
  expect(alt.disabled).toBe(false);
  alt.value = "不准写";
  alt.dispatchEvent(new Event("input", { bubbles: true }));
  expect(field("binding_alt").value).toBe("来源替代文本");
  canvas.view.dispatch(
    closeHistory(canvas.view.state.tr)
      .setSelection(TextSelection.create(canvas.view.state.doc, 2))
      .insertText("新"),
  );
  expect(canvas.getTree().blocks[0]!.attrs?.caption).toContain("新");
  expect(canvas.getTree().blocks[0]!.attrs?.alt).toBe(node.attrs.alt);
  expect(
    replaceImage(
      "image",
      { kind: "media", item: mediaInfo(15, { alt: "媒体文案" }) },
      canvas,
    )(canvas.view.state, canvas.view.dispatch),
  ).toBe(true);
  expect(canvas.getTree().blocks[0]!.attrs?.src).toBe("/media/15.png");
  expect(canvas.getTree().blocks[0]!.attrs?.alt).toBe("作者回退");
  expect(field("binding_alt").value).toBe("来源替代文本");
});

it("绑定src媒体替换仅写来源，独立ID尺寸档及未绑定alt一次更新，反复替换撤销保留所有回退", async () => {
  const { canvas, ui, field, media } = await setup("sample/write", null);
  const before = canvas.getTree();
  click(ui, "替换");
  await flush();
  expect(document.querySelector('.npe-image-replace input[type="text"]')).toBeNull();
  expect(
    [...document.querySelectorAll('.npe-image-replace [role="menuitem"]')].map((node) =>
      node.textContent?.trim(),
    ),
  ).toEqual(["打开媒体库", "上传", "重置"]);
  const pick = vi.spyOn(media, "pick").mockResolvedValue(null);
  click(document.querySelector(".npe-image-replace")!, "打开媒体库");
  await flush();
  expect(canvas.getTree()).toEqual(before);
  expect(field("binding_url").value).toBe("/source.png");
  click(ui, "替换");
  await flush();
  pick.mockResolvedValue([
    mediaInfo(17, { url: "/chosen.png", alt: "媒体替代文本", width: 600, height: 400 }),
  ]);
  click(document.querySelector(".npe-image-replace")!, "打开媒体库");
  await flush();
  const attrs = () => canvas.getTree().blocks[0]!.attrs!;
  expect(field("binding_url").value).toBe("/chosen.png");
  expect(attrs()).toMatchObject({
    src: "/fallback.png",
    url: "/legacy-fallback.png",
    media: 17,
    alt: "媒体替代文本",
    caption: "作者说明",
  });
  expect(canvas.view.state.doc.firstChild!.attrs.size).toBe("full");
  expect(attrs()).not.toHaveProperty("width");
  expect(attrs()).not.toHaveProperty("height");
  expect(
    replaceImage(
      "image",
      { kind: "media", item: mediaInfo(18, { url: "/second.png", alt: "二" }) },
      canvas,
    )(canvas.view.state, canvas.view.dispatch),
  ).toBe(true);
  expect(field("binding_url").value).toBe("/second.png");
  expect(attrs().media).toBe(18);
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(field("binding_url").value).toBe("/chosen.png");
  expect(attrs().media).toBe(17);
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(field("binding_url").value).toBe("/source.png");
  expect(canvas.getTree()).toEqual(before);
  expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(field("binding_url").value).toBe("/chosen.png");
  expect(attrs().media).toBe(17);
});

it("图片来源只读、来源拒绝整批和选择器期间换绑都不留下字段或媒体属性的半次修改", async () => {
  for (const source of ["sample/readonly", "sample/reject"]) {
    const { canvas, ui, field } = await setup(source);
    const before = canvas.getTree();
    expect(
      replaceImage(
        "image",
        { kind: "media", item: mediaInfo(21) },
        canvas,
      )(canvas.view.state, canvas.view.dispatch),
    ).toBe(false);
    expect(canvas.getTree()).toEqual(before);
    expect(field("binding_url").value).toBe("/source.png");
    if (source === "sample/readonly")
      expect(
        [...ui.querySelectorAll("button")].some((button) => button.textContent === "替换"),
      ).toBe(false);
  }
  const { canvas, ui, field, media } = await setup();
  let finish!: (value: readonly ReturnType<typeof mediaInfo>[] | null) => void;
  vi.spyOn(media, "pick").mockReturnValue(
    new Promise((resolve) => {
      finish = resolve;
    }),
  );
  click(ui, "替换");
  await flush();
  click(document.querySelector(".npe-image-replace")!, "打开媒体库");
  const node = findById(canvas.view.state.doc, "image")!.node;
  canvas.view.dispatch(
    canvas.view.state.tr.setNodeAttribute(0, BINDINGS_ATTR, {
      ...node.attrs[BINDINGS_ATTR],
      src: { source: "sample/readonly", args: { key: "binding_url" } },
    }),
  );
  const changed = canvas.getTree();
  finish([mediaInfo(22)]);
  await flush();
  await flush();
  expect(canvas.getTree()).toEqual(changed);
  expect(field("binding_url").value).toBe("/source.png");
  canvas.view.dispatch(
    canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, 0)),
  );
  // 侧栏重置代表作者更新后的意图，先前已打开的媒体选择器不能把它覆盖回去。
  const canceled = await setup();
  let complete!: (value: readonly ReturnType<typeof mediaInfo>[] | null) => void;
  vi.spyOn(canceled.media, "pick").mockReturnValue(
    new Promise((resolve) => {
      complete = resolve;
    }),
  );
  click(canceled.ui, __("ImageReplace.Replace"));
  await flush();
  click(document.querySelector(".npe-image-replace")!, __("ImageReplace.OpenLibrary"));
  click(canceled.ui.querySelector(".npe-image-add-control")!, __("ImageReplace.Reset"));
  const reset = canceled.canvas.getTree();
  complete([mediaInfo(23)]);
  await flush();
  await flush();
  expect(canceled.canvas.getTree()).toEqual(reset);
  expect(bindingFieldValue(canceled.form, "binding_url")).toBeUndefined();
});

it("可写src与只读alt组合按WP替换alt回退，来源alt和绑定保持只读且DOM继续显示来源值", async () => {
  const { canvas, ui, field } = await setup("sample/write", "sample/readonly");
  const before = canvas.getTree();
  expect(ui.querySelector<HTMLTextAreaElement>('textarea[id$="-alt"]')!.readOnly).toBe(true);
  expect(
    replaceImage(
      "image",
      { kind: "media", item: mediaInfo(25, { url: "/combo.png", alt: "" }) },
      canvas,
    )(canvas.view.state, canvas.view.dispatch),
  ).toBe(true);
  expect(field("binding_url").value).toBe("/combo.png");
  expect(field("binding_alt").value).toBe("来源替代文本");
  expect(canvas.getTree().blocks[0]!.bindings).toEqual(before.blocks[0]!.bindings);
  expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({
    src: "/fallback.png",
    url: "/legacy-fallback.png",
    alt: "",
    media: 25,
    caption: "作者说明",
  });
  await vi.waitFor(() =>
    expect(canvas.view.dom.querySelector("img")?.getAttribute("alt")).toBe("来源替代文本"),
  );
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(canvas.getTree()).toEqual(before);
  expect(field("binding_url").value).toBe("/source.png");
});

it("可写src与alt组合一次更新两个来源并保留rawalt，权限拒绝与未加载来源不产生半次修改", async () => {
  const { canvas, field } = await setup();
  const before = canvas.getTree();
  expect(
    replaceImage(
      "image",
      { kind: "media", item: mediaInfo(26, { url: "/writable.png", alt: "媒体非空替代文本" }) },
      canvas,
    )(canvas.view.state, canvas.view.dispatch),
  ).toBe(true);
  expect(field("binding_url").value).toBe("/writable.png");
  expect(field("binding_alt").value).toBe("媒体非空替代文本");
  expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({
    src: "/fallback.png",
    url: "/legacy-fallback.png",
    alt: "作者回退",
    media: 26,
  });
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(canvas.getTree()).toEqual(before);
  expect(field("binding_url").value).toBe("/source.png");
  expect(field("binding_alt").value).toBe("来源替代文本");
  expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  expect(field("binding_url").value).toBe("/writable.png");
  expect(field("binding_alt").value).toBe("媒体非空替代文本");
  for (const alt of ["sample/denied", "sample/pending", "sample/reject"]) {
    const blocked = await setup("sample/write", alt);
    const original = blocked.canvas.getTree();
    expect(
      replaceImage(
        "image",
        { kind: "media", item: mediaInfo(27) },
        blocked.canvas,
      )(blocked.canvas.view.state, blocked.canvas.view.dispatch),
    ).toBe(false);
    expect(blocked.canvas.getTree()).toEqual(original);
    expect(blocked.field("binding_url").value).toBe("/source.png");
    expect(blocked.field("binding_alt").value).toBe("来源替代文本");
  }
});

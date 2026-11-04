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
import { findById } from "../serialize/ids";
import { fakeMediaService, mediaInfo } from "../media/testing";
import { BlockTools } from "../toolbar/BlockTools";
import { createStore } from "../ui/store";
import { createCanvas, type Canvas } from "./create";
import { replaceImage } from "./image-replace";
import { FieldEdit, bindingFieldValue } from "../bindings/field-edits";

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
) {
  const form = document.createElement("form");
  form.innerHTML =
    '<input name="field.binding_url" data-np-binding-text="true" value="/source.png"><textarea name="field.binding_alt" data-np-binding-text="true">来源替代文本</textarea>';
  const field = (key: string) => form.elements.namedItem("field." + key) as HTMLInputElement;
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
            : { resetValues: (ctx) => ({ [String(ctx.binding.args?.key)]: undefined }) }),
        }),
  });
  const bindings: Record<string, BlockBinding> = {};
  if (src) bindings.src = { source: src, args: { key: "binding_url" } };
  if (alt) bindings.alt = { source: alt, args: { key: "binding_alt" } };
  const media = fakeMediaService();
  const preview = createPreviewClient({
    apiBase: "/api/v1",
    csrf: { header: "X-CSRF", token: "t" },
    fetcher: async () =>
      Response.json({
        html: `<figure><img src="${field("binding_url").value}" alt="${field("binding_alt").value}"><figcaption>作者说明</figcaption></figure>`,
        cacheTags: [],
        styles: [],
      }),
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
  if (alt === "sample/write") {
    expect(block.attrs?.alt).toBe("作者回退");
    expect(field("binding_alt").hasAttribute("data-np-binding-omitted")).toBe(true);
  } else {
    expect(block.attrs).not.toHaveProperty("alt");
    expect(field("binding_alt").value).toBe("来源替代文本");
  }
  expect(
    [...ui.querySelectorAll("button")].some((button) => button.textContent?.trim() === "替换"),
  ).toBe(false);
  expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  await flush();
  expect(canvas.getTree()).toEqual(before);
  if (src) {
    expect(bindingFieldValue(canvas.bindingForm!, "binding_url")).toBeUndefined();
    expect(bindingFieldValue(canvas.bindingForm!, "binding_alt")).toBe(
      alt === "sample/write" ? undefined : "来源替代文本",
    );
    expect(canvas.view.dom.querySelector('[data-binding-image-empty="true"]')).not.toBeNull();
    expect(undoDepth(canvas.view.state)).toBe(1);
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  }
  expect(field("binding_url").value).toBe("/source.png");
  expect(field("binding_alt").value).toBe("来源替代文本");
  expect(undoDepth(canvas.view.state)).toBe(0);
  if (src) await vi.waitFor(() => expect(canvas.view.dom.querySelector("img")).not.toBeNull());
  expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true);
  if (src) {
    expect(canvas.getTree()).toEqual(before);
    expect(bindingFieldValue(canvas.bindingForm!, "binding_url")).toBeUndefined();
    expect(bindingFieldValue(canvas.bindingForm!, "binding_alt")).toBe(
      alt === "sample/write" ? undefined : "来源替代文本",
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

it("重置占位在来源字段恢复后刷新，普通空值和未加载模块不冒充省略状态", async () => {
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
  expect(legacy.canvas.view.dom.querySelector('[data-binding-image-empty="true"]')).toBeNull();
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
  const { canvas, ui, field } = await setup(null);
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

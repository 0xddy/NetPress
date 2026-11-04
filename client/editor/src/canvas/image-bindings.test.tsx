import { createPreviewClient, type BindingEditor, type BlockBinding } from "@netpress/editor-sdk";
import { render } from "preact";
import { closeHistory, redo, undo } from "prosemirror-history";
import { NodeSelection, TextSelection } from "prosemirror-state";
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

async function setup(src: string | null = "sample/write", alt: string | null = "sample/write") {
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

import { EditorState, NodeSelection } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { afterEach, describe, expect, it, vi } from "vitest";
import { undo, redo } from "prosemirror-history";
import { createCanvas } from "../create";
import { attachedGalleryMedia, gallerySourceCommand } from "../../inspector/gallery-settings";
import type { MediaInfo, MediaService, PickOptions } from "../../media/service";
import { CORE_BLOCKS, indexDefinitions } from "../../schema/definitions";
import { buildSchema } from "../../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../../serialize/json";
import { createNodeViews } from "./index";
import { addGalleryImages } from "./gallery";
import { GALLERY_CAPTION } from "../../schema/canvas";
import { createModuleRegistry } from "../../plugins/modules";
import { queryPreviewKey } from "../query";
import { findById } from "../../serialize/ids";
import { __, type PreviewResult } from "@netpress/editor-sdk";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));

function info(id: number, extra: Partial<MediaInfo> = {}): MediaInfo {
  return {
    id,
    url: `/m/${id}.png`,
    mimeType: "image/png",
    title: `图 ${id}`,
    alt: `替代 ${id}`,
    fileName: `${id}.png`,
    ...extra,
  };
}

interface Fake {
  readonly media: MediaService;
  readonly said: string[];
  picked: readonly MediaInfo[] | null;
  uploaded: MediaInfo | Error;
}

/** 假媒体服务：get 按表、pick / upload 按预设。 */
function fakeMedia(
  table: ReadonlyMap<number, MediaInfo | null>,
  options: { canPick?: boolean; canUpload?: boolean } = {},
): Fake {
  const fake: Fake = {
    said: [],
    picked: null,
    uploaded: info(99),
    media: {
      canPick: options.canPick ?? true,
      canUpload: options.canUpload ?? true,
      get: (id: number) => Promise.resolve(table.get(id) ?? null),
      upload: () =>
        fake.uploaded instanceof Error
          ? Promise.reject(fake.uploaded)
          : Promise.resolve(fake.uploaded),
      resolveEmbed: () => Promise.resolve(null),
      pick: (_options?: PickOptions) => Promise.resolve(fake.picked),
    },
  };
  return fake;
}

const views: EditorView[] = [];

function open(
  attrs: Record<string, unknown>,
  fake: Fake,
  children?: ReturnType<typeof docToTree>["blocks"],
): { view: EditorView; dom: HTMLElement } {
  const element = document.createElement("div");
  document.body.appendChild(element);
  const doc = treeToDoc(codec, {
    v: 1,
    blocks: [{ id: "g1", type: "core/gallery", attrs, ...(children ? { children } : {}) }],
  });
  const view = new EditorView(element, {
    state: EditorState.create({ doc }),
    nodeViews: createNodeViews({
      media: fake.media,
      announce: (text) => fake.said.push(text),
      events: new EventTarget(),
    }),
  });
  views.push(view);
  const dom = element.querySelector(".npe-gallery");
  if (!(dom instanceof HTMLElement)) throw new Error("没有图集节点视图");
  return { view, dom };
}

/** 等几轮微任务（节点视图里的 media.get / upload 都是 Promise）。 */
async function flush(times = 3): Promise<void> {
  for (let i = 0; i < times; i++) await Promise.resolve();
}

function items(view: EditorView): unknown {
  return docToTree(codec, view.state.doc).blocks[0]?.attrs?.items;
}

function cells(dom: HTMLElement): HTMLElement[] {
  return [...dom.querySelectorAll<HTMLElement>(".npe-gallery__item")];
}

function libraryButton(dom: HTMLElement): HTMLButtonElement {
  return [...dom.querySelectorAll<HTMLButtonElement>(".npe-ph__actions button")].find(
    item => item.textContent === __("Mediapicker.MediaLibrary"),
  )!;
}

function act(dom: HTMLElement, index: number, label: string): HTMLButtonElement {
  const cell = cells(dom)[index];
  const node = cell?.querySelector<HTMLButtonElement>(`button[aria-label="${label}"]`);
  if (!node) throw new Error(`第 ${index} 格没有「${label}」`);
  return node;
}

afterEach(() => {
  while (views.length > 0) views.pop()!.destroy();
  document.body.innerHTML = "";
});

describe("图集节点视图", () => {
  it("空态按标题、提示、上传、媒体库排列", async () => {
    const fake = fakeMedia(new Map());
    const { dom } = open({ items: [], columns: 3 }, fake);
    expect(dom.dataset.state).toBe("empty");
    const box = dom.querySelector(".npe-ph--media");
    expect(box).not.toBeNull();
    expect(box?.querySelector(".npe-ph__title")?.textContent).toBe("图库");
    expect([...dom.querySelectorAll(".npe-ph__actions button")].map((b) => b.textContent)).toEqual([
      "上传",
      "媒体库",
    ]);
    expect(box?.querySelector(".npe-ph__head + .npe-ph__hint + .npe-ph__actions")).not.toBeNull();
    expect(dom.querySelector(".npe-ph__hint")?.textContent).toBe(__("Gallery.DropImages"));
    await attachedMediaScenario();
  });

  it("空态且不能选也不能传：提示去检查器", () => {
    const fake = fakeMedia(new Map(), { canPick: false, canUpload: false });
    const { dom } = open({ items: [], columns: 3 }, fake);
    expect(dom.querySelectorAll(".npe-ph__actions button")).toHaveLength(0);
    expect(dom.querySelector(".npe-ph__hint")?.textContent).toBe("在右侧检查器里加图片。");
  });

  it("总说明是最后一个独立富文本节点", () => {
    const fake = fakeMedia(new Map([[1, info(1)]]));
    const { dom } = open({ items: [1], columns: 2, caption: "一句说明" }, fake);
    expect(dom.querySelector(".npe-gallery__caption")?.textContent).toBe("一句说明");
    expect(dom.dataset.columns).toBe("2");
  });

  it("正常态：每个媒体一个格子，查到了画 img，查不到画「找不到」", async () => {
    const fake = fakeMedia(
      new Map<number, MediaInfo | null>([
        [1, info(1)],
        [2, null],
      ]),
    );
    const { dom } = open({ items: [1, 2], columns: 3 }, fake);
    expect(dom.dataset.state).toBe("ready");
    await flush();
    const list = cells(dom);
    expect(list).toHaveLength(2);
    expect(list[0]?.querySelector("img")?.getAttribute("src")).toBe("/m/1.png");
    expect(list[0]?.querySelector("img")?.getAttribute("alt")).toBe("替代 1");
    expect(list[1]?.dataset.state).toBe("missing");
    expect(list[1]?.querySelector(".npe-notice__text")?.textContent).toBe(
      "图片找不到了，媒体库里已经删除。",
    );
    // 最后一格是添加
    expect(dom.querySelector(".npe-gallery__add")).not.toBeNull();
  });

  it("列数越界夹到 1–8", () => {
    const fake = fakeMedia(new Map());
    expect(open({ items: [1], columns: 99 }, fake).dom.dataset.columns).toBe("8");
  });

  it("右移 / 左移 / 移除改 items 并播报", async () => {
    const fake = fakeMedia(
      new Map([
        [1, info(1)],
        [2, info(2)],
        [3, info(3)],
      ]),
    );
    const { view, dom } = open({ items: [1, 2, 3], columns: 3 }, fake);
    await flush();
    act(dom, 0, "右移").click();
    expect(items(view)).toEqual([2, 1, 3]);
    expect(fake.said).toContain("已右移");
    act(dom, 2, "左移").click();
    expect(items(view)).toEqual([2, 3, 1]);
    expect(fake.said).toContain("已左移");
    act(dom, 1, "移除").click();
    expect(items(view)).toEqual([2, 1]);
    expect(fake.said).toContain("已移除");
  });

  it("两头的移动按钮是禁用的", async () => {
    const fake = fakeMedia(
      new Map([
        [1, info(1)],
        [2, info(2)],
      ]),
    );
    const { dom } = open({ items: [1, 2], columns: 3 }, fake);
    await flush();
    expect(act(dom, 0, "左移").disabled).toBe(true);
    expect(act(dom, 0, "右移").disabled).toBe(false);
    expect(act(dom, 1, "右移").disabled).toBe(true);
  });

  it("从选择器加图：ID 追加进 items", async () => {
    const fake = fakeMedia(new Map([[1, info(1)]]));
    fake.picked = [info(7), info(8)];
    const { view, dom } = open({ items: [1], columns: 3 }, fake);
    await flush();
    const add = dom.querySelector<HTMLButtonElement>(".npe-gallery__add button");
    expect(add?.textContent).toContain("添加");
    add?.click();
    await flush();
    expect(items(view)).toEqual([1, 7, 8]);
    expect(fake.said).toContain("已加 2 张");
  });

  it("上传：先出「上传中」格子，成功后把 ID 追加进 items", async () => {
    const fake = fakeMedia(new Map([[1, info(1)]]));
    fake.uploaded = info(5);
    const { view, dom } = open({ items: [1], columns: 3 }, fake);
    await flush();
    const input = dom.querySelector<HTMLInputElement>(":scope > input.npe-file");
    if (!input) throw new Error("没有文件框");
    Object.defineProperty(input, "files", {
      value: [new File(["x"], "a.png", { type: "image/png" })],
    });
    input.dispatchEvent(new Event("change"));
    expect(cells(dom).some((cell) => cell.dataset.state === "uploading")).toBe(true);
    await flush();
    expect(items(view)).toEqual([1, 5]);
    expect(cells(dom).some((cell) => cell.dataset.state === "uploading")).toBe(false);
    expect(fake.said).toContain("已上传 5.png");
  });

  it("上传失败：格子去掉并播报原因，items 不变", async () => {
    const fake = fakeMedia(new Map([[1, info(1)]]));
    fake.uploaded = new Error("文件太大");
    const { view, dom } = open({ items: [1], columns: 3 }, fake);
    await flush();
    const input = dom.querySelector<HTMLInputElement>(":scope > input.npe-file");
    if (!input) throw new Error("没有文件框");
    Object.defineProperty(input, "files", {
      value: [new File(["x"], "a.png", { type: "image/png" })],
    });
    input.dispatchEvent(new Event("change"));
    await flush();
    expect(items(view)).toEqual([1]);
    expect(cells(dom).some((cell) => cell.dataset.state === "uploading")).toBe(false);
    expect(fake.said).toContain("文件太大");
  });

  it("编辑真实子图与富文本说明、排序和移除后保留稳定 ID 及整体说明", async () => {
    const fake = fakeMedia(
      new Map([
        [1, info(1)],
        [2, info(2)],
      ]),
    );
    const { view, dom } = open({ caption: "<strong>整组说明</strong>" }, fake, [
      {
        id: "image-one",
        type: "core/image",
        attrs: { media: 1, src: "/one.png", alt: "第一张", caption: "<em>图一说明</em>" },
      },
      {
        id: "image-two",
        type: "core/image",
        attrs: { media: 2, src: "/two.png", alt: "第二张", caption: "图二说明" },
      },
    ]);
    await flush();
    expect(dom.querySelector(".npe-gallery__grid")?.hasAttribute("contenteditable")).toBe(false);
    expect(view.state.doc.firstChild?.lastChild?.type.name).toBe(GALLERY_CAPTION);
    const first = view.state.doc.nodeAt(1)!;
    view.dispatch(
      view.state.tr.setNodeMarkup(1, undefined, {
        ...first.attrs,
        src: "/edited.png",
        alt: "已编辑",
      }),
    );
    view.dispatch(view.state.tr.insertText("补充", 2));
    const body = cells(dom)[0]?.querySelector(".npe-image__body");
    body?.dispatchEvent(new MouseEvent("mousedown", { button: 0, bubbles: true }));
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect((view.state.selection as NodeSelection).node.attrs.id).toBe("image-one");
    act(dom, 0, "右移").click();
    let tree = docToTree(codec, view.state.doc).blocks[0]!;
    expect(tree.children?.map((child) => child.id)).toEqual(["image-two", "image-one"]);
    expect(tree.children?.[1]?.attrs).toMatchObject({
      src: "/edited.png",
      alt: "已编辑",
      caption: "<em>补充图一说明</em>",
    });
    expect(tree.attrs?.caption).toBe("<strong>整组说明</strong>");
    act(dom, 0, "移除").click();
    tree = docToTree(codec, view.state.doc).blocks[0]!;
    expect(tree.children?.map((child) => child.id)).toEqual(["image-one"]);
    expect(tree.attrs?.caption).toBe("<strong>整组说明</strong>");
    act(dom, 0, "移除").click();
    expect(view.state.doc.firstChild?.childCount).toBe(1);
    expect(dom.dataset.state).toBe("empty");
    expect(dom.querySelector(".npe-gallery__caption")?.textContent).toBe("整组说明");
    expect(dom.querySelector(".npe-ph__actions button")).not.toBeNull();
  });

  it("多选追加真实子图并继承父链接，取消选择与锁定图库不会更改内容", async () => {
    const fake = fakeMedia(new Map());
    fake.picked = [info(7, { caption: "<strong>媒体说明</strong>" }), info(8)];
    const { view, dom } = open({ items: [], linkTo: "lightbox" }, fake);
    libraryButton(dom).click();
    await flush();
    const tree = docToTree(codec, view.state.doc).blocks[0]!;
    expect(tree.children).toHaveLength(2);
    expect(new Set(tree.children?.map((child) => child.id)).size).toBe(2);
    expect(tree.children?.[0]?.attrs).toMatchObject({
      media: 7,
      alt: "替代 7",
      caption: "<strong>媒体说明</strong>",
      lightbox: { enabled: true },
    });
    fake.picked = null;
    dom.querySelector<HTMLButtonElement>(".npe-gallery__add button")?.click();
    await flush();
    expect(docToTree(codec, view.state.doc).blocks[0]?.children).toHaveLength(2);
    const gallery = view.state.doc.firstChild!;
    view.dispatch(
      view.state.tr.setNodeMarkup(0, undefined, { ...gallery.attrs, templateLock: "all" }),
    );
    expect(addGalleryImages("g1", [info(9)])(view.state, view.dispatch)).toBe(false);
    await flush();
    expect(act(dom, 0, "右移").disabled).toBe(true);
    expect(act(dom, 0, "移除").disabled).toBe(true);
  });

  it("媒体窗口旧响应与删除图库后的上传回包不会写回文档", async () => {
    const fake = fakeMedia(new Map());
    const picks: ((value: readonly MediaInfo[] | null) => void)[] = [];
    fake.media.pick = () => new Promise((resolve) => picks.push(resolve));
    const { view, dom } = open({ items: [] }, fake);
    const choose = libraryButton(dom);
    choose.click();
    choose.click();
    picks[1]?.([info(8)]);
    await flush();
    picks[0]?.([info(7)]);
    await flush();
    expect(items(view)).toEqual([8]);
    let finish: ((value: MediaInfo) => void) | undefined;
    fake.media.upload = () =>
      new Promise((resolve) => {
        finish = resolve;
      });
    const input = dom.querySelector<HTMLInputElement>(":scope > input.npe-file")!;
    Object.defineProperty(input, "files", {
      value: [new File(["x"], "a.png", { type: "image/png" })],
    });
    input.dispatchEvent(new Event("change"));
    view.dispatch(view.state.tr.delete(0, view.state.doc.firstChild!.nodeSize));
    finish?.(info(99));
    await flush();
    expect(view.state.doc.textContent).toBe("");
    expect(view.state.doc.firstChild?.type.name).not.toBe("core_gallery");
  });

  it("新建空图库保留空总说明，粘贴多图追加图库而不创建顶层图片", async () => {
    const fake = fakeMedia(new Map());
    const { view, dom } = open({ items: [] }, fake);
    const empty = schema.nodes.core_gallery!.createAndFill({ id: "new-gallery" })!;
    view.dispatch(view.state.tr.replaceWith(0, view.state.doc.content.size, empty));
    const current = view.dom.querySelector<HTMLElement>(".npe-gallery")!;
    expect(current.querySelector(".npe-gallery__caption")).not.toBeNull();
    expect(current.querySelector(".npe-ph__actions button")).not.toBeNull();
    const event = new Event("paste", { bubbles: true, cancelable: true });
    Object.defineProperty(event, "clipboardData", {
      value: {
        files: [
          new File(["a"], "one.png", { type: "image/png" }),
          new File(["b"], "two.png", { type: "image/png" }),
        ],
      },
    });
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    view.dom.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    await flush();
    expect(view.state.doc.childCount).toBe(1);
    expect(view.state.doc.firstChild?.childCount).toBe(3);
    expect(docToTree(codec, view.state.doc).blocks[0]?.children).toHaveLength(2);
    expect(dom.isConnected).toBe(true);
  });

  it("媒体查询尊重子图显式留空的替代文本与装饰图片", async () => {
    const fake = fakeMedia(
      new Map([
        [1, info(1)],
        [2, info(2)],
      ]),
    );
    const { view } = open({}, fake, [
      { id: "empty-alt", type: "core/image", attrs: { media: 1, alt: "" } },
      { id: "decorative", type: "core/image", attrs: { media: 2, isDecorative: true } },
    ]);
    await flush();
    const children = docToTree(codec, view.state.doc).blocks[0]?.children;
    expect(children?.[0]?.attrs?.alt).toBe("");
    expect(children?.[1]?.attrs?.alt ?? "").toBe("");
  });

  it("编辑器根粘贴只交给当前选中的图库，销毁图库注销监听", async () => {
    const fake = fakeMedia(new Map());
    const { view } = open({ items: [] }, fake);
    const second = schema.nodes.core_gallery!.createAndFill({ id: "second" })!;
    const at = view.state.doc.content.size;
    const tr = view.state.tr.insert(at, second);
    view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, at)));
    const paste = () => {
      const event = new Event("paste", { bubbles: true, cancelable: true });
      Object.defineProperty(event, "clipboardData", {
        value: { files: [new File(["x"], "a.png", { type: "image/png" })] },
      });
      view.dom.dispatchEvent(event);
      return event;
    };
    expect(paste().defaultPrevented).toBe(true);
    await flush();
    expect(view.state.doc.firstChild?.childCount).toBe(1);
    expect(view.state.doc.child(1).childCount).toBe(2);
    view.dispatch(view.state.tr.delete(at, at + view.state.doc.child(1).nodeSize));
    const root = view.dom;
    view.destroy();
    const event = new Event("paste", { bubbles: true, cancelable: true });
    Object.defineProperty(event, "clipboardData", {
      value: { files: [new File(["x"], "a.png", { type: "image/png" })] },
    });
    root.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(false);
    views.splice(views.indexOf(view), 1);
  });
});

/** 附加媒体只在转换时生成实体子块，整次转换由共同历史恢复。 */
async function attachedMediaScenario() {
  const host = document.body.appendChild(document.createElement("div"));
  const canvas = createCanvas(host, { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [{ id: "dynamic-gallery", type: "core/gallery", attrs: { caption: "总说明", sizeSlug: "large", aspectRatio: "4/3", linkTo: "media" }, children: [{ id: "original-image", type: "core/image", attrs: { src: "/original.png" } }] }] } });
  const view = canvas.view;
  const source = { source: "core/attached-media", args: { orderBy: "title", order: "asc" } };
  try {
    expect(gallerySourceCommand("dynamic-gallery", source)(view.state, view.dispatch, view)).toBe(true);
    expect(canvas.getTree().blocks[0]?.children ?? []).toHaveLength(0);
    expect(canvas.getTree().blocks[0]?.attrs).toMatchObject({ dynamicContent: source, caption: "总说明" });
    undo(view.state, view.dispatch); expect(canvas.getTree().blocks[0]?.children?.[0]?.id).toBe("original-image");
    redo(view.state, view.dispatch);
    const dynamic = view.state.doc.firstChild!;
    const media = info(19, { caption: "媒体说明", variants: { large: { url: "/large.png", width: 800, height: 600 } } });
    const fetcher = vi.fn(async (_input: RequestInfo | URL, _init?: RequestInit) => Response.json({ items: [media] }));
    vi.stubGlobal("fetch", fetcher);
    const rows = await attachedGalleryMedia("/api", 73, dynamic);
    const url = new URL(String(fetcher.mock.calls[0]?.[0]), "https://example.test");
    expect(Object.fromEntries(url.searchParams)).toMatchObject({ attachedTo: "73", mime: "image/", orderBy: "title", order: "asc", pageSize: "100" });
    view.setProps({ editable: () => false });
    expect(gallerySourceCommand("dynamic-gallery", null, rows, dynamic)(view.state, view.dispatch, view)).toBe(false);
    view.setProps({ editable: () => true });
    expect(gallerySourceCommand("dynamic-gallery", null, rows, dynamic)(view.state, view.dispatch, view)).toBe(true);
    const image = canvas.getTree().blocks[0]?.children?.[0];
    expect(image?.attrs).toMatchObject({ media: 19, src: "/large.png", alt: "替代 19", caption: "媒体说明", aspectRatio: "4/3", scale: "cover" });
    expect(JSON.stringify(canvas.getTree())).not.toContain("<figure");
    undo(view.state, view.dispatch); expect(canvas.getTree().blocks[0]?.attrs?.dynamicContent).toEqual(source); expect(canvas.getTree().blocks[0]?.children ?? []).toHaveLength(0);
    vi.stubGlobal("fetch", vi.fn(async () => new Response("", { status: 403 })));
    await expect(attachedGalleryMedia("/api", 73, view.state.doc.firstChild!)).rejects.toThrow();
    expect(canvas.getTree().blocks[0]?.attrs?.dynamicContent).toEqual(source);
    await attachedPreviewScenario();
  } finally { canvas.destroy(); host.remove(); vi.unstubAllGlobals(); }
}

async function attachedPreviewScenario() {
  const host = document.body.appendChild(document.createElement("div"));
  const changes = new EventTarget();
  const media = { ...fakeMedia(new Map()).media, changes };
  let deferred = false;
  const requests: { resolve: (value: PreviewResult) => void; signal: AbortSignal | undefined }[] = [];
  const output = (prefix: string): PreviewResult => ({ html: `<ul class="np-post-template"><li><figure class="np-gallery" data-np-post-id="71"><figure><a href="javascript:alert(1)"><img src="/${prefix}-a.png" onerror="alert(1)"></a></figure></figure></li><li><figure class="np-gallery" data-np-post-id="72"><figure><img src="/${prefix}-b.png"></figure></figure></li></ul>`, cacheTags: [] });
  const canvas = createCanvas(host, { definitions: CORE_BLOCKS, media,
    tree: { v: 1, blocks: [{ id: "query-owner", type: "core/query", children: [{ id: "query-template", type: "core/post-template", children: [{ id: "query-gallery", type: "core/gallery", attrs: { dynamicContent: { source: "core/attached-media" } } }] }] }] },
    plugins: { preview: { render: async (block, signal) => {
      if (block.children?.[0]?.id !== "query-preview-template") return { html: '<ul class="np-post-template"><li></li><li></li></ul>', cacheTags: [] };
      if (deferred) return new Promise(resolve => requests.push({ resolve, signal }));
      return output("first");
    }, getContext: () => ({ contentId: 3, contentType: "post" }) }, modules: createModuleRegistry(), host: { apiBase: "/api", csrf: { header: "X", token: "t" }, locale: "zh-CN", user: { id: 1, name: "作者", capabilities: [] }, contentId: 3, contentType: "post" } } });
  const root = () => canvas.view.nodeDOM(findById(canvas.view.state.doc, "query-gallery")!.pos) as HTMLElement;
  try {
    await flush(8); expect(root().dataset.npPostId).toBe("71");
    expect(root().querySelector(".npe-gallery__dynamic img")?.getAttribute("src")).toBe("/first-a.png");
    expect(root().querySelector("[onerror],a[href^='javascript:']")).toBeNull();
    canvas.view.dispatch(canvas.view.state.tr.setMeta(queryPreviewKey, { pos: findById(canvas.view.state.doc, "query-owner")!.pos, index: 1 }));
    await flush(8); expect(root().dataset.npPostId).toBe("72");
    expect(JSON.stringify(canvas.getTree())).not.toContain("first-b.png");
    deferred = true; changes.dispatchEvent(new Event("change")); const old = requests.at(-1)!;
    changes.dispatchEvent(new Event("change")); expect(old.signal?.aborted).toBe(true);
    requests.at(-1)!.resolve(output("new")); await flush(8);
    old.resolve(output("old")); await flush(8); expect(root().querySelector("img")?.getAttribute("src")).toBe("/new-b.png");
    changes.dispatchEvent(new Event("change")); const late = requests.at(-1)!;
    canvas.destroy(); expect(late.signal?.aborted).toBe(true); late.resolve(output("late")); await flush(8);
  } finally { canvas.destroy(); host.remove(); }
}

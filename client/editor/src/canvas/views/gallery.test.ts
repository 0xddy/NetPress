import { EditorState } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { afterEach, describe, expect, it } from "vitest";
import type { MediaInfo, MediaService, PickOptions } from "../../media/service";
import { CORE_BLOCKS, indexDefinitions } from "../../schema/definitions";
import { buildSchema } from "../../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../../serialize/json";
import { createNodeViews } from "./index";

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

function open(attrs: Record<string, unknown>, fake: Fake): { view: EditorView; dom: HTMLElement } {
  const element = document.createElement("div");
  document.body.appendChild(element);
  const doc = treeToDoc(codec, {
    v: 1,
    blocks: [{ id: "g1", type: "core/gallery", attrs }],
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
  it("空态：虚线框 + 选择图片 / 上传", () => {
    const fake = fakeMedia(new Map());
    const { dom } = open({ items: [], columns: 3 }, fake);
    expect(dom.dataset.state).toBe("empty");
    const box = dom.querySelector(".npe-ph");
    expect(box).not.toBeNull();
    expect(box?.querySelector(".npe-ph__title")?.textContent).toBe("图集");
    expect([...dom.querySelectorAll(".npe-ph__actions button")].map((b) => b.textContent)).toEqual([
      "选择图片",
      "上传",
    ]);
    expect(dom.querySelector(".npe-ph__hint")?.textContent).toBe("也可以把几张图一起拖进来。");
  });

  it("空态且不能选也不能传：提示去检查器", () => {
    const fake = fakeMedia(new Map(), { canPick: false, canUpload: false });
    const { dom } = open({ items: [], columns: 3 }, fake);
    expect(dom.querySelectorAll(".npe-ph__actions button")).toHaveLength(0);
    expect(dom.querySelector(".npe-ph__hint")?.textContent).toBe("在右侧检查器里加图片。");
  });

  it("说明是节点内容：figcaption 就是 contentDOM", () => {
    const fake = fakeMedia(new Map([[1, info(1)]]));
    const { dom } = open({ items: [1], columns: 2, caption: "一句说明" }, fake);
    expect(dom.querySelector(".npe-caption")?.textContent).toBe("一句说明");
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
    expect(list[1]?.querySelector(".npe-gallery__miss-text")?.textContent).toBe("找不到");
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
    const input = dom.querySelector<HTMLInputElement>("input.npe-file");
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
    const input = dom.querySelector<HTMLInputElement>("input.npe-file");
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
});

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

function info(id: number): MediaInfo {
  return {
    id,
    url: `/m/${id}.mp4`,
    mimeType: "video/mp4",
    title: `片子 ${id}`,
    alt: "",
    fileName: `${id}.mp4`,
  };
}

interface Fake {
  readonly media: MediaService;
  readonly said: string[];
  picked: readonly MediaInfo[] | null;
}

function fakeMedia(
  table: ReadonlyMap<number, MediaInfo | null>,
  options: { canPick?: boolean; canUpload?: boolean } = {},
): Fake {
  const fake: Fake = {
    said: [],
    picked: null,
    media: {
      canPick: options.canPick ?? true,
      canUpload: options.canUpload ?? true,
      get: (id: number) => Promise.resolve(table.get(id) ?? null),
      upload: () => Promise.resolve(info(9)),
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
  const doc = treeToDoc(codec, { v: 1, blocks: [{ id: "v1", type: "core/video", attrs }] });
  const view = new EditorView(element, {
    state: EditorState.create({ doc }),
    nodeViews: createNodeViews({
      media: fake.media,
      announce: (text) => fake.said.push(text),
      events: new EventTarget(),
    }),
  });
  views.push(view);
  const dom = element.querySelector(".npe-video");
  if (!(dom instanceof HTMLElement)) throw new Error("没有视频节点视图");
  return { view, dom };
}

async function flush(times = 3): Promise<void> {
  for (let i = 0; i < times; i++) await Promise.resolve();
}

function attrs(view: EditorView): Record<string, unknown> {
  return docToTree(codec, view.state.doc).blocks[0]?.attrs ?? {};
}

afterEach(() => {
  while (views.length > 0) views.pop()!.destroy();
  document.body.innerHTML = "";
});

describe("视频节点视图", () => {
  it("空态：虚线框 + 选择视频 / 上传", () => {
    const fake = fakeMedia(new Map());
    const { dom } = open({ src: "", media: null }, fake);
    expect(dom.dataset.state).toBe("empty");
    expect(dom.querySelector(".npe-ph__title")?.textContent).toBe("视频");
    expect([...dom.querySelectorAll(".npe-ph__actions button")].map((b) => b.textContent)).toEqual([
      "选择视频",
      "上传",
    ]);
    expect(dom.querySelector(".npe-ph__hint")?.textContent).toBe(
      "mp4 / webm；也可以把视频拖进来。",
    );
  });

  it("空态且不能上传：只能从媒体库选", () => {
    const fake = fakeMedia(new Map(), { canUpload: false });
    const { dom } = open({ src: "", media: null }, fake);
    expect(dom.querySelector(".npe-ph__hint")?.textContent).toBe("从媒体库里选一个。");
  });

  it("空态且什么都不能：提示去检查器", () => {
    const fake = fakeMedia(new Map(), { canPick: false, canUpload: false });
    const { dom } = open({ src: "", media: null }, fake);
    expect(dom.querySelector(".npe-ph__hint")?.textContent).toBe("在右侧检查器里填视频地址。");
  });

  it("正常态：一帧静止预览（不带 controls、不自动播放）+ 播放三角", () => {
    const fake = fakeMedia(new Map());
    const { dom } = open({ src: "/m/1.mp4", poster: "/m/1.png", media: null }, fake);
    expect(dom.dataset.state).toBe("ready");
    const video = dom.querySelector("video");
    expect(video?.getAttribute("src")).toBe("/m/1.mp4");
    expect(video?.getAttribute("poster")).toBe("/m/1.png");
    expect(video?.getAttribute("preload")).toBe("metadata");
    expect(video?.hasAttribute("controls")).toBe(false);
    expect(video?.hasAttribute("autoplay")).toBe(false);
    expect(dom.querySelector(".npe-video__play")?.getAttribute("aria-hidden")).toBe("true");
  });

  it("上传中（blob: 预览）：预览 + 上传中遮罩", () => {
    const fake = fakeMedia(new Map());
    const { dom } = open({ src: "blob:xyz", media: null }, fake);
    expect(dom.dataset.state).toBe("uploading");
    expect(dom.querySelector(".npe-uploading__text")?.textContent).toBe("上传中…");
  });

  it("有媒体 ID 但媒体库查不到：出提示条 + 更换 / 删除区块", async () => {
    const fake = fakeMedia(new Map<number, MediaInfo | null>([[4, null]]));
    const { dom } = open({ src: "", media: 4 }, fake);
    await flush();
    expect(dom.dataset.state).toBe("missing");
    const bar = dom.querySelector(".npe-notice");
    expect(bar?.getAttribute("role")).toBe("alert");
    expect(bar?.querySelector(".npe-notice__text")?.textContent).toBe(
      "视频找不到了，媒体库里已经删除。",
    );
    expect([...(bar?.querySelectorAll("button") ?? [])].map((b) => b.textContent)).toEqual([
      "更换",
      "删除区块",
    ]);
  });

  it("有媒体 ID、地址为空：查到了把地址补上", async () => {
    const fake = fakeMedia(new Map([[4, info(4)]]));
    const { view, dom } = open({ src: "", media: 4 }, fake);
    await flush();
    expect(attrs(view).src).toBe("/m/4.mp4");
    expect(dom.querySelector("video")?.getAttribute("src")).toBe("/m/4.mp4");
  });

  it("「找不到」里点更换：选到的写进 media / src", async () => {
    const fake = fakeMedia(new Map<number, MediaInfo | null>([[4, null]]));
    fake.picked = [info(6)];
    const { view, dom } = open({ src: "", media: 4 }, fake);
    await flush();
    dom.querySelector<HTMLButtonElement>(".npe-notice button")?.click();
    await flush();
    expect(attrs(view).media).toBe(6);
    expect(attrs(view).src).toBe("/m/6.mp4");
    expect(fake.said).toContain("已选择 片子 6");
  });

  it("「找不到」里点删除区块：这一块从文档里消失", async () => {
    const fake = fakeMedia(new Map<number, MediaInfo | null>([[4, null]]));
    const { view, dom } = open({ src: "", media: 4 }, fake);
    await flush();
    const buttons = [...dom.querySelectorAll<HTMLButtonElement>(".npe-notice button")];
    buttons[1]?.click();
    expect(docToTree(codec, view.state.doc).blocks.some((b) => b.type === "core/video")).toBe(
      false,
    );
    expect(fake.said).toContain("已删除视频");
  });
});

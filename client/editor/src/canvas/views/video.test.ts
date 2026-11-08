import { EditorState, NodeSelection } from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { afterEach, describe, expect, it } from "vitest";
import type { MediaInfo, MediaService, PickOptions } from "../../media/service";
import { CORE_BLOCKS, indexDefinitions } from "../../schema/definitions";
import { BINDINGS_ATTR, buildSchema } from "../../schema/schema";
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
  it("编辑播放器不强加前台自动播放等策略，模型设置仍原样保存", () => {
    const fake = fakeMedia(new Map());
    const settings = {
      src: "/v.mp4",
      preload: "auto",
      playsInline: true,
      autoplay: true,
      loop: true,
      muted: true,
    };
    const { dom, view } = open(settings, fake);
    const video = dom.querySelector("video")!;
    for (const name of ["autoplay", "preload", "playsinline", "loop", "muted"])
      expect(video.hasAttribute(name)).toBe(false);
    expect(video.getAttribute("preload")).toBe(null);
    expect(video.muted).toBe(false);
    expect(attrs(view)).toMatchObject({
      src: "/v.mp4",
      preload: "auto",
      autoplay: true,
      loop: true,
      muted: true,
    });
    expect(
      open({ src: "/off.mp4", controls: false }, fake).dom.querySelector("video")!.controls,
    ).toBe(false);
  });

  it("原生媒体点击同步选块且不取消默认操作，说明编辑保留同一播放器", () => {
    const fake = fakeMedia(new Map());
    const { view, dom } = open({ src: "/v.mp4" }, fake);
    const video = dom.querySelector("video")!;
    const other = document.body.appendChild(document.createElement("input"));
    other.focus();
    const event = new MouseEvent("mousedown", { bubbles: true, cancelable: true, button: 0 });
    video.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(false);
    expect(document.activeElement).toBe(other);
    expect(view.state.selection instanceof NodeSelection).toBe(true);
    expect(dom.draggable).toBe(false);
    const key = new KeyboardEvent("keydown", { key: " ", bubbles: true, cancelable: true });
    video.dispatchEvent(key);
    expect(key.defaultPrevented).toBe(false);
    view.dispatch(view.state.tr.insertText("说明", 1));
    expect(dom.querySelector("video")).toBe(video);
    expect(dom.querySelector("figcaption")!.textContent).toBe("说明");
  });

  it("空态：上传、媒体库、从 URL 插入", () => {
    const fake = fakeMedia(new Map());
    const { dom } = open({ src: "", media: null }, fake);
    expect(dom.dataset.state).toBe("empty");
    expect(dom.querySelector(".npe-ph__title")?.textContent).toBe("视频");
    expect(dom.querySelector(".npe-ph--media .npe-ph__head + .npe-ph__hint + .npe-ph__actions")).not.toBeNull();
    expect([...dom.querySelectorAll(".npe-ph__actions button")].map((b) => b.textContent)).toEqual([
      "上传",
      "媒体库",
      "从 URL 插入",
    ]);
    expect(dom.querySelector(".npe-ph__hint")?.textContent).toBe(
      "拖放视频、上传或从媒体库中选择。",
    );
  });

  it("空态且不能上传：只能从媒体库选", () => {
    const fake = fakeMedia(new Map(), { canUpload: false });
    const { dom } = open({ src: "", media: null }, fake);
    expect([...dom.querySelectorAll(".npe-ph__actions button")].map((b) => b.textContent)).toEqual([
      "媒体库",
      "从 URL 插入",
    ]);
  });

  it("无选库或上传能力时仍可从 URL 插入", () => {
    const fake = fakeMedia(new Map(), { canPick: false, canUpload: false });
    const { dom } = open({ src: "", media: null }, fake);
    expect(dom.querySelector(".npe-ph__actions")?.textContent).toBe("从 URL 插入");
  });

  it("正常态：使用原生控件且不自动播放，没有覆盖的播放徽章", () => {
    const fake = fakeMedia(new Map());
    const { dom } = open({ src: "/m/1.mp4", poster: "/m/1.png", media: null }, fake);
    expect(dom.dataset.state).toBe("ready");
    const video = dom.querySelector("video");
    expect(video?.getAttribute("src")).toBe("/m/1.mp4");
    expect(video?.getAttribute("poster")).toBe("/m/1.png");
    expect(video?.getAttribute("preload")).toBe(null);
    expect(video?.hasAttribute("controls")).toBe(true);
    expect(video?.hasAttribute("autoplay")).toBe(false);
    expect(dom.querySelector(".npe-video__play")).toBe(null);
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

  it("缺失媒体删除服从区块锁，异步选库不能覆盖新地址或绑定", async () => {
    const fake = fakeMedia(new Map<number, MediaInfo | null>([[4, null]]));
    let finish: (value: readonly MediaInfo[] | null) => void = () => {};
    fake.media.pick = () =>
      new Promise((resolve) => {
        finish = resolve;
      });
    const { view, dom } = open({ src: "", media: 4 }, fake);
    await flush();
    const buttons = [...dom.querySelectorAll<HTMLButtonElement>(".npe-notice button")];
    buttons[0]!.click();
    view.dispatch(
      view.state.tr.setNodeMarkup(0, undefined, {
        ...view.state.doc.firstChild!.attrs,
        src: "/new.mp4",
        media: null,
        lock: { remove: true },
      }),
    );
    finish([info(6)]);
    await flush();
    expect(attrs(view).src).toBe("/new.mp4");
    expect(attrs(view).media).toBeUndefined();
    buttons[1]!.click();
    expect(attrs(view).src).toBe("/new.mp4");
    expect(fake.said).not.toContain("已删除视频");
    const locked = open({ media: 4, lock: { remove: true } }, fake).dom;
    await flush();
    expect([...locked.querySelectorAll(".npe-notice button")].map((b) => b.textContent)).toEqual([
      "更换",
    ]);
    const bound = open({ media: 4 }, fake);
    await flush();
    bound.dom.querySelector<HTMLButtonElement>(".npe-notice button")!.click();
    bound.view.dispatch(
      bound.view.state.tr.setNodeMarkup(0, undefined, {
        ...bound.view.state.doc.firstChild!.attrs,
        [BINDINGS_ATTR]: { src: { source: "test" } },
      }),
    );
    finish([info(6)]);
    await flush();
    expect(attrs(bound.view).media).toBe(4);
    expect(attrs(bound.view).src).toBeUndefined();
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

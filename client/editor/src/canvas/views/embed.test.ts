import { readFileSync } from "node:fs";
import { runInNewContext } from "node:vm";
import { EditorState, NodeSelection, TextSelection, type Plugin } from "prosemirror-state";
import { Slice, type Node } from "prosemirror-model";
import { EditorView } from "prosemirror-view";
import { history, undo } from "prosemirror-history";
import { afterEach, describe, expect, it, vi } from "vitest";
import { BINDINGS_ATTR, NAME_ATTR, VISIBILITY_ATTR, EXTRA_ATTRS } from "../../schema/schema";
import type { EmbedInfo, MediaService } from "../../media/service";
import { CORE_BLOCKS, indexDefinitions } from "../../schema/definitions";
import { buildSchema } from "../../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../../serialize/json";
import { createPastePlugin } from "../../paste";
import { idsPlugin } from "../create";
import { imageCaptionPlugin, toggleEmbedCaption, editingImageCaption } from "../image-caption";
import { EmbedView } from "./embed";
import { EMBED_EDIT_EVENT, createNodeViews } from "./index";
import { EMBED_STATE_EVENT } from "./types";

const schema = buildSchema(CORE_BLOCKS);
const codec = createCodec(schema, indexDefinitions(CORE_BLOCKS));

const BILI = "https://www.bilibili.com/video/BV1xx411c7mD";
const VIMEO = "https://vimeo.com/76979871";

const EMBEDS: ReadonlyMap<string, EmbedInfo> = new Map([
  [
    BILI,
    {
      provider: "bilibili",
      title: "一个片子",
      url: BILI,
      html: `<iframe src="https://player.bilibili.com/player.html?bvid=BV1xx411c7mD"></iframe>`,
    },
  ],
  [
    VIMEO,
    {
      provider: "vimeo",
      title: "Vimeo",
      url: VIMEO,
      html: '<iframe src="https://player.vimeo.com/video/76979871" width="500" height="281"></iframe>',
    },
  ],
]);

interface Fake {
  readonly media: MediaService;
  readonly said: string[];
  readonly events: EventTarget;
  /** 解析时抛错（装网络不通）。 */
  throws: boolean;
}

function fakeMedia(): Fake {
  const fake: Fake = {
    said: [],
    events: new EventTarget(),
    throws: false,
    media: {
      canPick: true,
      canUpload: true,
      get: () => Promise.resolve(null),
      upload: () => Promise.reject(new Error("不支持")),
      resolveEmbed: (url: string) =>
        fake.throws
          ? Promise.reject(new Error("网络不通"))
          : Promise.resolve(EMBEDS.get(url.trim()) ?? null),
      pick: () => Promise.resolve(null),
    },
  };
  return fake;
}

const views: EditorView[] = [];

function open(attrs: Record<string, unknown>, fake: Fake): { view: EditorView; dom: HTMLElement } {
  const doc = treeToDoc(codec, { v: 1, blocks: [{ id: "e1", type: "core/embed", attrs }] });
  return openDoc(doc, fake);
}

function openDoc(doc: Node, fake: Fake): { view: EditorView; dom: HTMLElement } {
  const view = mount(doc, fake);
  const dom = view.dom.querySelector(".npe-embed");
  if (!(dom instanceof HTMLElement)) throw new Error("没有嵌入节点视图");
  return { view, dom };
}

function mount(doc: Node, fake: Fake, plugins: readonly Plugin[] = []): EditorView {
  const element = document.createElement("div");
  document.body.appendChild(element);
  const view = new EditorView(element, {
    state: EditorState.create({ doc, plugins: [history(), imageCaptionPlugin(), ...plugins] }),
    nodeViews: createNodeViews({
      media: fake.media,
      announce: (text) => fake.said.push(text),
      events: fake.events,
    }),
  });
  views.push(view);
  return view;
}

async function flush(times = 4): Promise<void> {
  for (let i = 0; i < times; i++) await Promise.resolve();
}

function attrs(view: EditorView): Record<string, unknown> {
  return docToTree(codec, view.state.doc).blocks[0]?.attrs ?? {};
}

function input(dom: HTMLElement): HTMLInputElement {
  const node = dom.querySelector<HTMLInputElement>("input.np-input");
  if (!node) throw new Error("没有地址输入框");
  return node;
}

function press(node: HTMLInputElement, key: string): void {
  node.dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true, cancelable: true }));
}

function type(dom: HTMLElement, value: string): HTMLInputElement {
  const node = input(dom);
  node.value = value;
  node.dispatchEvent(new Event("input"));
  return node;
}

function clickButton(dom: HTMLElement, label: string): void {
  const node = [...dom.querySelectorAll<HTMLButtonElement>("button")].find(
    (b) => b.textContent === label,
  );
  if (!node) throw new Error(`没有「${label}」按钮`);
  node.click();
}

afterEach(() => {
  while (views.length > 0) views.pop()!.destroy();
  document.body.innerHTML = "";
});

describe("嵌入节点视图", () => {
  it("空态：标签、说明、地址表单和真实帮助链接与参考站一致", () => {
    const fake = fakeMedia();
    const { dom } = open({ url: "", provider: "" }, fake);
    expect(dom.dataset.state).toBe("empty");
    const box = input(dom);
    expect(box.placeholder).toBe("键入要在此嵌入的 URL…");
    expect(box.getAttribute("aria-label")).toBe("嵌入URL");
    expect(dom.querySelector(".npe-embed__description")?.textContent).toBe(
      "粘贴至您希望显示的站点内容的链接。",
    );
    const help = dom.querySelector<HTMLAnchorElement>(".npe-embed__help")!;
    expect(help.href).toBe("https://wordpress.org/documentation/article/embeds/");
    expect(help.target).toBe("_blank");
    expect(help.rel).toBe("noopener");
    expect([...dom.querySelectorAll("button")].map((b) => b.textContent)).toEqual(["嵌入"]);
  });

  it("填地址点嵌入：url 与 provider 写进属性，出预览", async () => {
    const fake = fakeMedia();
    const { view, dom } = open({ url: "", provider: "" }, fake);
    type(dom, BILI);
    clickButton(dom, "嵌入");
    await flush();
    expect(attrs(view).url).toBe(BILI);
    expect(attrs(view).provider).toBe("bilibili");
    expect(dom.dataset.state).toBe("ready");
    expect(dom.dataset.provider).toBe("bilibili");
    expect(dom.dataset.embedResizable).toBeUndefined();
    expect(dom.querySelector(".npe-embed__body")?.textContent).toBe("");
    expect(dom.querySelector(".npe-embed__frame iframe")).not.toBeNull();
    expect(fake.said).toContain("已嵌入 哔哩哔哩");
  });

  it("回车也能嵌入", async () => {
    const fake = fakeMedia();
    const { view, dom } = open({ url: "", provider: "" }, fake);
    press(type(dom, BILI), "Enter");
    await flush();
    expect(attrs(view).url).toBe(BILI);
  });

  it("不支持的地址：输入框下出错误，表单不关", async () => {
    const fake = fakeMedia();
    const { view, dom } = open({ url: "", provider: "" }, fake);
    const box = type(dom, "https://example.com/x");
    clickButton(dom, "嵌入");
    await flush();
    expect(attrs(view).url ?? "").toBe("");
    expect(dom.dataset.state).toBe("unsupported");
    const error = dom.querySelector(".np-field-error");
    expect(error?.textContent).toBe("抱歉，此内容不能被嵌入。");
    expect(box.getAttribute("aria-invalid")).toBe("true");
    expect(box.getAttribute("aria-describedby")).toContain(
      dom.querySelector(".npe-embed__error")?.id ?? "",
    );
    expect(box.value).toBe("https://example.com/x");
  });

  it("空地址提交：保持原表单，不解析也不显示额外错误", async () => {
    const fake = fakeMedia();
    const { dom } = open({ url: "", provider: "" }, fake);
    clickButton(dom, "嵌入");
    await flush();
    expect(dom.dataset.state).toBe("empty");
    expect(dom.querySelector(".np-field-error")).toBeNull();
  });

  it("解析抛错：提示稍后再试", async () => {
    const fake = fakeMedia();
    fake.throws = true;
    const { dom } = open({ url: "", provider: "" }, fake);
    type(dom, BILI);
    clickButton(dom, "嵌入");
    expect(dom.dataset.state).toBe("loading");
    expect(dom.querySelector(".npe-embed__placeholder[hidden]")).not.toBeNull();
    expect(dom.querySelector(".npe-embed__loading .np-spinner")).not.toBeNull();
    await flush();
    expect(dom.querySelector(".np-field-error")?.textContent).toBe("抱歉，此内容不能被嵌入。");
  });

  it("已有地址：先「正在加载预览…」，解析回来换成 iframe", async () => {
    const fake = fakeMedia();
    const resolver = vi.spyOn(fake.media, "resolveEmbed");
    const { view, dom } = open({ url: VIMEO, provider: "vimeo", caption: "<strong>说明</strong>" }, fake);
    const states: [string | undefined, string | undefined][] = [];
    fake.events.addEventListener(EMBED_STATE_EVENT, () => {
      states.push([dom.dataset.state, dom.dataset.embedResizable]);
    });
    const caption = dom.querySelector("figcaption")!;
    expect(caption.querySelector("strong")?.textContent).toBe("说明");
    expect(dom.dataset.state).toBe("loading");
    expect(dom.dataset.embedResizable).toBeUndefined();
    expect(dom.querySelector(".npe-embed__loading")?.textContent).toBe("正在加载预览…");
    await flush();
    expect(states).toEqual([["ready", "true"]]);
    const iframe = dom.querySelector<HTMLIFrameElement>(".npe-embed__frame iframe")!;
    expect(iframe.width).toBe("500");
    expect(iframe.height).toBe("281");
    expect(dom.classList.contains("np-embed--fixed")).toBe(false);
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    const preview = iframe.parentElement!;
    expect(preview.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true }))).toBe(false);
    expect(view.state.selection).toBeInstanceOf(TextSelection);
    preview.dispatchEvent(new MouseEvent("click", { bubbles: true }));
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    const setResponsive = (allowResponsive: boolean) => view.dispatch(
      view.state.tr.setNodeMarkup(0, undefined, { ...view.state.doc.firstChild!.attrs, allowResponsive }),
    );
    for (const responsive of [false, true, false]) {
      setResponsive(responsive);
      expect(dom.classList.contains("np-embed--fixed")).toBe(!responsive);
      expect(dom.querySelector("iframe")).toBe(iframe);
    }
    expect(dom.querySelector("figcaption")).toBe(caption);
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    view.dispatch(view.state.tr.insertText("新", 1));
    expect(dom.querySelector("figcaption")).toBe(caption);
    expect(resolver.mock.calls).toEqual([[VIMEO, true]]);
    expect(attrs(view).caption).toContain("新");
    expect(attrs(view).allowResponsive).toBe(false);
    expect(docToTree(codec, view.state.doc).blocks[0]?.children).toBeUndefined();
    const saved = view.state.doc.firstChild!.content;
    expect(toggleEmbedCaption("e1")(view.state, view.dispatch, view)).toBe(true);
    expect(view.state.doc.firstChild!.content.size).toBe(0);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.firstChild!.content.eq(saved)).toBe(true);
    toggleEmbedCaption("e1")(view.state, view.dispatch, view);
    const empty = docToTree(codec, view.state.doc);
    toggleEmbedCaption("e1")(view.state, view.dispatch, view);
    expect(editingImageCaption(view.state, view.state.doc.firstChild!)).toBe(true);
    expect(view.state.selection).toBeInstanceOf(TextSelection);
    expect(docToTree(codec, view.state.doc)).toEqual(empty);
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    expect(editingImageCaption(view.state, view.state.doc.firstChild!)).toBe(true);
    toggleEmbedCaption("e1")(view.state, view.dispatch, view);
    expect(editingImageCaption(view.state, view.state.doc.firstChild!)).toBe(false);
    view.setProps({ editable: () => false });
    expect(toggleEmbedCaption("e1")(view.state, view.dispatch, view)).toBe(false);
    view.setProps({ editable: () => true });
    view.dispatch(view.state.tr.setNodeMarkup(0, undefined, {
      ...view.state.doc.firstChild!.attrs,
      [BINDINGS_ATTR]: { caption: { source: "test", args: {} } },
    }));
    expect(toggleEmbedCaption("e1")(view.state, view.dispatch, view)).toBe(false);

    fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 0 } }));
    expect(states.at(-1)).toEqual(["editing", undefined]);
    press(type(dom, "https://example.com/edited"), "Escape");
    expect(states.at(-1)).toEqual(["ready", "true"]);
    expect(dom.classList.contains("np-embed--fixed")).toBe(true);
    view.dispatch(view.state.tr.setNodeMarkup(0, undefined, {
      ...view.state.doc.firstChild!.attrs,
      url: "https://example.com/unsupported",
    }));
    expect(states.at(-1)).toEqual(["loading", undefined]);
    expect(dom.classList.contains("np-embed--fixed")).toBe(false);
    await flush();
    expect(states.at(-1)).toEqual(["unsupported", undefined]);
    // 同一综合场景检查本站协议和访客实际脚本，避免拆散门禁。
    await ownEmbedProtocol();
  });

  it("演示、照片与相册按服务端尺寸预览，缩放可切换，照片只选中区块", async () => {
    const deck = "https://speakerdeck.com/jnunemaker/atom";
    const flickr = "https://www.flickr.com/photos/nasacommons/9458245263/";
    const album = "https://www.flickr.com/photos/nasacommons/albums/72157634969316957/";
    const cloudup = "https://cloudup.com/cI2ukH00HZ8";
    const albumPlayer = "https://www.flickr.com/photos/nasacommons/sets/72157634969316957/player";
    const fixtures: readonly EmbedInfo[] = [
      {
        url: deck, provider: "speaker-deck", title: "Atom",
        html: '<iframe src="https://speakerdeck.com/player/abcdef0123456789abcdef0123456789" width="500" height="281"></iframe>',
        playback: { url: deck, width: 600, height: 337, kind: "rich" },
      },
      {
        url: flickr, provider: "flickr", title: "NASA",
        html: `<a href="${flickr}"><img src="https://live.staticflickr.com/123/nasa.jpg" alt="NASA" width="600" height="402"></a>`,
      },
      {
        url: cloudup, provider: "cloudup", title: "Demo GIF",
        html: `<a href="${cloudup}"><img src="https://i.cloudup.com/example.gif" alt="Demo GIF" width="580" height="326"></a>`,
      },
      {
        url: album, provider: "flickr", title: "Album",
        html: `<iframe class="np-flickr-album" src="${albumPlayer}" width="600" height="400" style="aspect-ratio:600/400"></iframe>`,
      },
    ];
    const fake = fakeMedia();
    const resolve = vi.spyOn(fake.media, "resolveEmbed");
    for (const fixture of fixtures) {
      resolve.mockResolvedValueOnce(fixture);
      const { view, dom } = open({ provider: fixture.provider }, fake);
      press(type(dom, fixture.url), "Enter");
      await flush();
      expect(resolve.mock.lastCall).toEqual(fixture.playback ? [fixture.url, true] : [fixture.url]);
      expect(attrs(view)).toMatchObject({ url: fixture.url, provider: fixture.provider });
      expect(dom.dataset.embedResizable).toBe("true");
      expect(dom.classList.contains("np-embed--rich")).toBe(false);
      const frame = dom.querySelector(".npe-embed__frame")!;
      const media = frame.querySelector("img, iframe")!;
      expect(frame.classList.contains("npe-embed__frame--intrinsic")).toBe(!fixture.playback);
      for (const allowResponsive of [false, true]) {
        view.dispatch(view.state.tr.setNodeMarkup(0, undefined, { ...view.state.doc.firstChild!.attrs, allowResponsive }));
        expect(attrs(view).allowResponsive ?? true).toBe(allowResponsive);
        expect(dom.classList.contains("np-embed--fixed")).toBe(!!fixture.playback && !allowResponsive);
        expect(frame.querySelector("img, iframe")).toBe(media);
      }
      if (fixture.playback) {
        expect(attrs(view).playback).toEqual(fixture.playback);
        expect(dom.style.getPropertyValue("--np-embed-ratio")).toBe("16 / 9");
        expect(dom.style.getPropertyValue("--np-embed-width")).toBe("600px");
        expect(dom.style.getPropertyValue("--np-embed-height")).toBe("337px");
      } else {
        expect(dom.style.getPropertyValue("--np-embed-ratio")).toBe("");
      }
      if (media instanceof HTMLImageElement) {
        const link = media.closest("a")!;
        expect(link.href).toBe(fixture.url);
        expect(link.tabIndex).toBe(-1);
        expect(media.alt).toBe(fixture.title);
        expect([media.width, media.height]).toEqual(fixture.url === flickr ? [600, 402] : [580, 326]);
        view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
        expect(link.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }))).toBe(false);
        expect(view.state.selection).toBeInstanceOf(NodeSelection);
        expect(link.dispatchEvent(new MouseEvent("auxclick", { button: 1, bubbles: true, cancelable: true }))).toBe(false);
      } else if (fixture.url === album && media instanceof HTMLIFrameElement) {
        expect(media.src).toBe(albumPlayer);
        expect([media.width, media.height, media.style.aspectRatio]).toEqual(["600", "400", "600/400"]);
      }
      resolve.mockResolvedValueOnce(fixture);
      const reopened = open(attrs(view), fake);
      await flush();
      expect(resolve.mock.lastCall).toEqual([fixture.url]);
      expect(reopened.dom.dataset.state).toBe("ready");
    }
  });

  it("发现型 oEmbed 在画布中切换备用引用并预览视频、照片和链接", async () => {
    const fake = fakeMedia();
    const richUrl = "https://example.test/post";
    const videoUrl = "https://example.test/video";
    const photoUrl = "https://example.test/photo";
    const linkUrl = "https://example.test/link";
    const secret = "discovered123";
    const richPlayback = { url: richUrl, width: 500, height: 300, kind: "rich" } as const;
    const videoPlayback = { url: videoUrl, width: 480, height: 360, kind: "video" } as const;
    const resolve = vi.spyOn(fake.media, "resolveEmbed").mockResolvedValueOnce({
      url: richUrl, provider: "oembed", title: "文章", playback: richPlayback,
      html: `<blockquote class="wp-embedded-content" data-secret="${secret}"><a href="${richUrl}">文章引用</a></blockquote>` +
        `<iframe class="wp-embedded-content" data-secret="${secret}" src="${richUrl}/embed#?secret=${secret}" ` +
        'width="500" height="300" sandbox="allow-scripts" data-np-embed-fallback="true" style="position:absolute;visibility:hidden"></iframe>',
    }).mockResolvedValueOnce({
      url: videoUrl, provider: "oembed", title: "视频", playback: videoPlayback,
      html: `<iframe class="wp-embedded-content" data-secret="video123" src="${videoUrl}/embed#?secret=video123" ` +
        'width="480" height="360" sandbox="allow-scripts"></iframe>',
    }).mockResolvedValueOnce({
      url: photoUrl, provider: "oembed", title: "照片",
      html: `<a href="${photoUrl}"><img src="${photoUrl}.jpg" alt="照片" width="600" height="400"></a>`,
    }).mockResolvedValueOnce({
      url: linkUrl, provider: "oembed", title: "链接", html: `<a href="${linkUrl}">链接</a>`,
    });
    const { view, dom } = open({}, fake);
    const submit = async (url: string, replace = true) => {
      if (replace) fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 0 } }));
      press(type(dom, url), "Enter");
      await flush();
      expect(resolve.mock.lastCall).toEqual([url, true]);
      expect(attrs(view)).toMatchObject({ url, provider: "oembed" });
      expect(dom.dataset.state).toBe("ready");
    };
    const selectViaLink = (link: HTMLAnchorElement) => {
      expect(link.tabIndex).toBe(-1);
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
      expect(link.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }))).toBe(false);
      expect(view.state.selection).toBeInstanceOf(NodeSelection);
      expect(link.dispatchEvent(new MouseEvent("auxclick", { button: 1, bubbles: true, cancelable: true }))).toBe(false);
    };

    await submit(richUrl, false);
    expect(attrs(view).playback).toEqual(richPlayback);
    expect(dom.classList.contains("np-embed--rich")).toBe(true);
    const iframe = dom.querySelector("iframe")!;
    const quote = dom.querySelector("blockquote")!;
    const ready = vi.spyOn(iframe.contentWindow!, "postMessage");
    iframe.dispatchEvent(new Event("load"));
    expect(ready).toHaveBeenCalledWith({ message: "ready", secret }, "*");
    expect(iframe.getAttribute("sandbox")).toBe("allow-scripts");
    selectViaLink(quote.querySelector("a")!);
    const send = (value: unknown, token = secret, source: Window | null = iframe.contentWindow, message = "height") =>
      window.dispatchEvent(new MessageEvent("message", { source, data: { secret: token, message, value } }));
    send(450, "wrong");
    send(450, secret, window);
    send(Infinity);
    send("https://example.test/leave", secret, iframe.contentWindow, "link");
    expect(iframe.style.getPropertyValue("--npe-embed-frame-height")).toBe("");
    expect(iframe.style.visibility).toBe("hidden");
    expect(quote.hidden).toBe(false);
    send(450);
    expect(iframe.style.getPropertyValue("--npe-embed-frame-height")).toBe("450px");
    expect(iframe.parentElement?.classList.contains("npe-embed__frame--reported-height")).toBe(true);
    expect(iframe.style.position).toBe("");
    expect(iframe.style.visibility).toBe("");
    expect(quote.hidden).toBe(true);

    await submit(videoUrl);
    expect(attrs(view).playback).toEqual(videoPlayback);
    expect(dom.style.getPropertyValue("--np-embed-ratio")).toBe("4 / 3");
    expect(dom.querySelector("iframe")?.height).toBe("360");

    await submit(photoUrl);
    expect(attrs(view).playback).toBeUndefined();
    expect(dom.dataset.embedResizable).toBe("true");
    const photo = dom.querySelector(".npe-embed__frame--intrinsic img") as HTMLImageElement;
    expect([photo.width, photo.height]).toEqual([600, 400]);
    selectViaLink(photo.closest("a")!);

    await submit(linkUrl);
    expect(attrs(view).playback).toBeUndefined();
    expect(dom.dataset.embedResizable).toBeUndefined();
    const link = dom.querySelector<HTMLAnchorElement>(".npe-embed__frame a")!;
    expect(link.href).toBe(linkUrl);
    selectViaLink(link);
  });

  it("作者提交原子保存同源尺寸，重开、换址和媒体设置使用当前播放器数据", async () => {
    const fake = fakeMedia();
    const spotify = "https://open.spotify.com/album/4aawyAB9vmqN3uQ7FjRGTy";
    const alias = "https://player.vimeo.com/video/76979871";
    const portrait = { url: VIMEO, width: 422, height: 750, kind: "video" } as const;
    const vimeo = EMBEDS.get(VIMEO)!;
    const album = {
      provider: "spotify", title: "Spotify", url: spotify,
      html: '<iframe src="https://open.spotify.com/embed/album/4aawyAB9vmqN3uQ7FjRGTy" width="100%" height="352"></iframe>',
    };
    const resolver = vi.spyOn(fake.media, "resolveEmbed")
      .mockResolvedValueOnce({ ...vimeo, playback: { ...portrait, aspect: "9-16" } })
      .mockResolvedValueOnce(vimeo)
      .mockResolvedValueOnce({ ...album, playback: portrait })
      .mockResolvedValueOnce({ ...album, playback: { url: spotify, width: 456, height: 352, kind: "rich" } })
      .mockResolvedValueOnce(album);
    const { view, dom } = open({ provider: "vimeo" }, fake);
    const vimeoTitle = CORE_BLOCKS.find(({ name }) => name === "core/embed")!
      .variations!.find(({ name }) => name === "vimeo")!.title;
    expect(dom.querySelector(".npe-embed__label strong")?.textContent).toBe(vimeoTitle);
    const submit = async (url: string, replace = true) => {
      if (replace) fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 0 } }));
      press(type(dom, url), "Enter");
      await flush();
      expect(dom.dataset.state).toBe("ready");
    };
    await submit(alias, false);
    expect(resolver.mock.calls).toEqual([[alias, true]]);
    expect(attrs(view)).toMatchObject({ url: VIMEO, provider: "vimeo", playback: portrait });
    expect(dom.classList.contains("np-embed--has-size")).toBe(true);
    expect(dom.style.getPropertyValue("--np-embed-ratio")).toBe("9 / 16");
    const update = (patch: Record<string, unknown>) => view.dispatch(view.state.tr.setNodeMarkup(
      0, undefined, { ...view.state.doc.firstChild!.attrs, ...patch },
    ));
    update({ allowResponsive: false, className: "wp-has-aspect-ratio wp-embed-aspect-9-16 example" });
    expect(dom.classList.contains("np-embed--fixed")).toBe(true);
    expect(dom.style.getPropertyValue("--np-embed-width")).toBe("422px");
    expect(dom.style.getPropertyValue("--np-embed-height")).toBe("750px");
    await submit(VIMEO);
    expect(attrs(view).playback).toEqual(portrait);
    await submit(spotify);
    expect(attrs(view).playback ?? null).toBeNull();
    expect(attrs(view).className).toBe("example");
    expect(attrs(view).allowResponsive).toBe(false);
    expect(dom.classList.contains("np-embed--rich")).toBe(true);
    expect(dom.classList.contains("np-embed--fixed")).toBe(false);
    expect(dom.style.getPropertyValue("--np-embed-width")).toBe("");
    expect(dom.dataset.embedResizable).toBe("true");
    await submit(spotify);
    const stored = docToTree(codec, view.state.doc);
    const reopened = open(attrs(view), fake);
    await flush();
    expect(resolver.mock.calls.at(-1)).toEqual([spotify]);
    expect(docToTree(codec, reopened.view.state.doc)).toEqual(stored);
    expect(reopened.dom.classList.contains("np-embed--rich")).toBe(true);
    expect(reopened.dom.style.getPropertyValue("--np-embed-height")).toBe("352px");
    expect(reopened.dom.style.getPropertyValue("--np-embed-ratio")).toBe("");
    reopened.view.dispatch(reopened.view.state.tr.setNodeMarkup(0, undefined, {
      ...reopened.view.state.doc.firstChild!.attrs, allowResponsive: true,
    }));
    expect(reopened.dom.classList.contains("np-embed--spotify-responsive")).toBe(true);
    expect(reopened.dom.classList.contains("np-embed--rich")).toBe(false);
  });

  it("粘贴 TikTok 和三种 YouTube 视频地址时，同源尺寸随原地址保存，缩放切换后仍可一次撤销粘贴", async () => {
    const tiktok = CORE_BLOCKS.find(({ name }) => name === "core/embed")!
      .variations!.find(({ name }) => name === "tiktok")!;
    expect(tiktok).toMatchObject({ attributes: { provider: "tiktok" }, icon: "social:tiktok" });
    const fixtures = [
      ["tiktok", "https://www.tiktok.com/@scout2015/video/6718335390845095173", 325, 578, "9 / 16"],
      ["youtube", "https://www.youtube.com/shorts/k5Z7sFwFF7Q", 422, 750, "9 / 16"],
      ["youtube", "https://www.youtube.com/live/jfKfPfyJRdk", 500, 375, "4 / 3"],
      ["youtube", "https://www.youtube.com/playlist?list=PL2aBZuCeDwlRaF6AIey7ulmW1X0SHI1mQ", 500, 281, "16 / 9"],
    ] as const;
    for (const [provider, canonical, width, height, ratio] of fixtures) {
      const url = canonical + (canonical.includes("?") ? "&" : "?") + "share=1";
      const playback = { url: canonical, width, height, kind: "video" } as const;
      const player = provider === "tiktok" ? "https://www.tiktok.com/player/v1/6718335390845095173"
        : "https://www.youtube-nocookie.com/embed/example";
      const fake = fakeMedia();
      const resolve = vi.spyOn(fake.media, "resolveEmbed").mockResolvedValue({
        provider, url: canonical, playback, title: null,
        html: `<iframe src="${player}" width="${width}" height="${height}"></iframe>`,
      });
      const view = mount(treeToDoc(codec, null), fake, [idsPlugin(), createPastePlugin(codec)]);
      const event = {
        clipboardData: { getData: (type: string) => (type === "text/plain" ? url : "") },
      } as unknown as ClipboardEvent;
      expect(view.someProp("handlePaste", (handler) => handler(view, event, Slice.empty))).toBe(true);
      const selection = view.state.selection;
      const id = view.state.doc.firstChild!.attrs.id;
      await flush();
      expect(resolve.mock.calls).toEqual([[url, true]]);
      expect(view.state.selection.eq(selection)).toBe(true);
      expect(view.state.doc.firstChild!.attrs.id).toBe(id);
      expect(attrs(view)).toMatchObject({ provider, url, playback: { ...playback, url } });
      const dom = view.dom.querySelector<HTMLElement>(".npe-embed")!;
      expect(dom.dataset.embedResizable).toBe("true");
      expect(dom.style.getPropertyValue("--np-embed-ratio")).toBe(ratio);
      for (const allowResponsive of [false, true]) {
        view.dispatch(view.state.tr.setNodeAttribute(0, "allowResponsive", allowResponsive).setMeta("addToHistory", false));
        expect(dom.classList.contains("np-embed--fixed")).toBe(!allowResponsive);
      }
      if (provider === "tiktok") {
        expect(dom.style.getPropertyValue("--np-embed-width")).toBe("325px");
        expect(dom.style.getPropertyValue("--np-embed-height")).toBe("578px");
      }
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(docToTree(codec, view.state.doc).blocks.map(({ type }) => type)).toEqual(["core/paragraph"]);
    }
  });

  it.each([
    {
      provider: "reddit", canonical: "https://www.reddit.com/r/reddit/comments/135shj5/example/",
      src: "https://embed.reddit.com/r/reddit/comments/135shj5/example/", width: 640, initialHeight: 150,
      size: { type: "resize.embed", data: 470 },
    },
    {
      provider: "bluesky", canonical: "https://bsky.app/profile/bsky.app/post/3mzyk34ho4c27",
      src: "https://embed.bsky.app/embed/did:plc:abcdefghijklmnopqrstuvwx/app.bsky.feed.post/3mzyk34ho4c27?id=netpress",
      width: 600, initialHeight: 150, size: { id: "netpress", height: 470 },
    },
    {
      provider: "tumblr", canonical: "https://changes.tumblr.com/post/831928147406635008/october-2026",
      src: "https://embed.tumblr.com/embed/post/t:sample/831928147406635008/v2", width: 542, initialHeight: 200,
      size: { method: "tumblr-post:sizeChange", args: ["470"] },
    },
    {
      provider: "twitter", canonical: "https://twitter.com/Interior/status/463440424141459456",
      src: "https://platform.twitter.com/embed/Tweet.html?embedId=netpress-463440424141459456",
      width: 500, initialHeight: 180,
      size: { "twttr.embed": { method: "twttr.private.resize", id: "netpress-463440424141459456", params: [{ height: 470 }] } },
    },
  ])("$provider 粘贴后保留原地址与区块选区，只接受对应卡片的尺寸消息", async ({ provider, canonical, src, width, initialHeight, size }) => {
    const url = (provider === "twitter" ? canonical.replace("twitter.com", "x.com") : canonical) + "?share=1";
    const origin = new URL(src).origin;
    const fake = fakeMedia();
    const resolver = vi.spyOn(fake.media, "resolveEmbed").mockResolvedValue({
      provider, url: canonical, title: null,
      html: `<iframe data-np-social-embed="${provider}" src="${src}" width="${width}" height="${initialHeight}"></iframe>` +
        `<a class="np-social-embed-source" href="${canonical}" target="_blank" rel="noopener noreferrer">原帖</a>`,
    });
    const view = mount(treeToDoc(codec, null), fake, [idsPlugin(), createPastePlugin(codec)]);
    const event = {
      clipboardData: { getData: (type: string) => (type === "text/plain" ? url : "") },
    } as unknown as ClipboardEvent;
    expect(view.someProp("handlePaste", (handler) => handler(view, event, Slice.empty))).toBe(true);
    const selection = view.state.selection;
    await flush();
    expect(resolver.mock.calls).toEqual([[url]]);
    expect(view.state.selection.eq(selection)).toBe(true);
    expect(attrs(view)).toMatchObject({ url, provider });
    expect(attrs(view).playback ?? null).toBeNull();
    const dom = view.dom.querySelector<HTMLElement>(".npe-embed")!;
    const frame = dom.querySelector<HTMLIFrameElement>(".npe-embed__frame--social iframe")!;
    const link = frame.nextElementSibling as HTMLAnchorElement;
    expect(frame.width).toBe(String(width));
    expect(frame.tabIndex).toBe(-1);
    expect(link).toMatchObject({ href: canonical, target: "_blank", hidden: false });
    expect(link.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true }))).toBe(false);
    const send = (source: Window | null, messageOrigin: string, data: unknown) =>
      window.dispatchEvent(new MessageEvent("message", { source, origin: messageOrigin, data }));
    send(frame.contentWindow, "https://embed.reddit.com.example.test", size);
    send(frame.contentWindow, provider === "reddit" ? "https://embed.bsky.app" : "https://embed.reddit.com", size);
    send(window, origin, size);
    send(frame.contentWindow, origin, { height: 470 });
    expect(frame.height).toBe(String(initialHeight));
    expect(link.hidden).toBe(false);
    send(frame.contentWindow, origin, JSON.stringify(size));
    expect(frame.height).toBe("470");
    expect(link.hidden).toBe(true);
    expect(dom.style.getPropertyValue("--np-embed-ratio")).toBe("");
    expect(dom.dataset.embedResizable).toBe(provider === "bluesky" ? undefined : "true");
    if (provider !== "bluesky") {
      for (const allowResponsive of [false, true]) {
        view.dispatch(view.state.tr.setNodeAttribute(0, "allowResponsive", allowResponsive).setMeta("addToHistory", false));
        expect(view.state.doc.firstChild!.attrs.allowResponsive).toBe(allowResponsive);
        expect(dom.querySelector("iframe")).toBe(frame);
        expect(frame.height).toBe("470");
      }
    }
    frame.parentElement!.click();
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect(document.activeElement).toBe(view.dom);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(docToTree(codec, view.state.doc).blocks.map(({ type }) => type)).toEqual(["core/paragraph"]);
  });

  it.each([
    ["canva", "https://www.canva.com/design/DAExample/view", "rich", 600, 338, 500, 281, false],
    ["canva", "https://www.canva.com/design/DAPortrait/view", "video", 422, 750, 422, 750, false],
    ["issuu", "https://issuu.com/publisher/docs/summer", "rich", 600, 460, 500, 383, true],
    ["scribd", "https://www.scribd.com/document/12345/Example", "rich", 600, 750, 500, 750, true],
    ["pinterest", "https://www.pinterest.com/pin/12345/", "rich", 450, 436, 450, 436, false],
    ["amazon-kindle", "https://www.amazon.com/dp/B012345678", "rich", 600, 550, 500, 550, false],
  ] as const)("%s 粘贴保存原生尺寸，保持固定预览和对应的媒体设置", async (
    provider, canonical, kind, width, height, guestWidth, guestHeight, canResize,
  ) => {
    const url = `${canonical}?share=1`;
    const fake = fakeMedia();
    const info = {
      provider, url: canonical, title: null,
      html: `<iframe width="${guestWidth}" height="${guestHeight}"></iframe>`,
    };
    const playback = { url: canonical, width, height, kind };
    const resolver = vi.spyOn(fake.media, "resolveEmbed").mockImplementation(async (_, includePlayback) =>
      includePlayback ? { ...info, playback } : info);
    const view = mount(treeToDoc(codec, null), fake, [idsPlugin(), createPastePlugin(codec)]);
    const event = { clipboardData: { getData: (type: string) => type === "text/plain" ? url : "" } } as ClipboardEvent;
    expect(view.someProp("handlePaste", (handler) => handler(view, event, Slice.empty))).toBe(true);
    const selection = view.state.selection;
    expect(attrs(view)).toMatchObject({ provider, url });
    await flush();
    expect(resolver.mock.calls).toEqual([[url, true]]);
    expect(view.state.selection.eq(selection)).toBe(true);
    expect(attrs(view)).toMatchObject({ provider, url, playback: { ...playback, url } });
    const dom = view.dom.querySelector<HTMLElement>(".npe-embed")!;
    const frame = dom.querySelector(".npe-embed__frame--publication iframe");
    expect(frame).not.toBeNull();
    expect(dom.dataset.embedResizable).toBe(canResize ? "true" : undefined);
    expect(view.state.doc.firstChild!.attrs.allowResponsive).toBe(true);
    if (canResize) view.dispatch(view.state.tr.setNodeAttribute(0, "allowResponsive", false).setMeta("addToHistory", false));
    expect(dom.classList.contains("np-embed--fixed")).toBe(true);
    expect(dom.style.getPropertyValue("--np-embed-width")).toBe(`${width}px`);
    expect(dom.style.getPropertyValue("--np-embed-height")).toBe(`${height}px`);
    expect(dom.style.getPropertyValue("--np-embed-ratio")).toBe("");
    expect(dom.querySelector("iframe")).toBe(frame);

    const reopened = openDoc(treeToDoc(codec, docToTree(codec, view.state.doc)), fake);
    await flush();
    expect(resolver.mock.calls).toEqual([[url, true], [url]]);
    expect(reopened.dom.style.getPropertyValue("--np-embed-height")).toBe(`${height}px`);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(docToTree(codec, view.state.doc).blocks.map(({ type }) => type)).toEqual(["core/paragraph"]);
  });

  it("Canva 通过通用嵌入表单添加，换成竖版时更新类型和尺寸", async () => {
    const variations = CORE_BLOCKS.find(({ name }) => name === "core/embed")!.variations!;
    expect(variations.filter(({ name }) => name === "canva")).toHaveLength(0);
    const fake = fakeMedia();
    const landscape = "https://www.canva.com/design/DAExample/view";
    const portrait = "https://www.canva.com/design/DAPortrait/view";
    const resolver = vi.spyOn(fake.media, "resolveEmbed").mockImplementation(async (url) => ({
      provider: "canva", url, title: null, html: '<iframe width="500" height="281"></iframe>',
      playback: url === landscape ? { url, width: 600, height: 338, kind: "rich" } :
        { url, width: 422, height: 750, kind: "video" },
    }));
    const { view, dom } = open({}, fake);
    type(dom, landscape);
    clickButton(dom, "嵌入");
    await flush();
    expect(attrs(view)).toMatchObject({ provider: "canva", playback: { url: landscape, kind: "rich" } });
    fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 0 } }));
    type(dom, portrait);
    clickButton(dom, "嵌入");
    await flush();
    expect(resolver.mock.calls).toEqual([[landscape, true], [portrait, true]]);
    expect(attrs(view)).toMatchObject({
      provider: "canva", url: portrait, playback: { url: portrait, width: 422, height: 750, kind: "video" },
    });
    expect(dom.style.getPropertyValue("--np-embed-width")).toBe("422px");
    expect(dom.style.getPropertyValue("--np-embed-height")).toBe("750px");
    expect(dom.dataset.embedResizable).toBeUndefined();
  });

  it("社交预览的回包不能覆盖已指定来源、绑定字段、改址或其他原帖", async () => {
    const url = "https://x.com/Interior/status/463440424141459456";
    const result = { provider: "twitter", url: "https://twitter.com/Interior/status/463440424141459456", title: null, html: "" };
    const fake = fakeMedia();
    const waiting: ((info: EmbedInfo) => void)[] = [];
    vi.spyOn(fake.media, "resolveEmbed").mockImplementation((address) => address === url
      ? new Promise((resolve) => waiting.push(resolve))
      : Promise.resolve(null));
    const authored = open({ url, provider: "vimeo" }, fake).view;
    const bound = open({ url }, fake).view;
    const changed = open({ url }, fake).view;
    const readOnly = open({ url }, fake).view;
    const unrelated = open({ url }, fake).view;
    bound.dispatch(bound.state.tr.setNodeAttribute(0, BINDINGS_ATTR, { provider: { source: "core/post-meta" } }));
    changed.dispatch(changed.state.tr.setNodeAttribute(0, "url", VIMEO));
    readOnly.setProps({ editable: () => false });
    waiting.at(-1)!({ ...result, url: "https://twitter.com/Interior/status/1" });
    for (const resolve of waiting.slice(0, -1)) resolve(result);
    await flush();
    expect(attrs(authored)).toMatchObject({ url, provider: "vimeo" });
    expect(attrs(changed).url).toBe(VIMEO);
    for (const view of [bound, changed, readOnly, unrelated]) expect(attrs(view).provider ?? "").toBe("");
  });

  it("自动粘贴解析完成时保留已写入的尺寸，也不把旧地址的尺寸写入新地址", async () => {
    const url = "https://www.youtube.com/shorts/k5Z7sFwFF7Q";
    const source: EmbedInfo = {
      url, provider: "youtube", title: null,
      playback: { url, width: 422, height: 750, kind: "video" },
      html: '<iframe width="500" height="281"></iframe>',
    };
    const fake = fakeMedia();
    const waiting: ((info: EmbedInfo) => void)[] = [];
    vi.spyOn(fake.media, "resolveEmbed").mockImplementationOnce(() => new Promise((resolve) => waiting.push(resolve)))
      .mockImplementationOnce(() => new Promise((resolve) => waiting.push(resolve)));
    const authored = open({ url }, fake).view;
    const changed = open({ url }, fake).view;
    const playback = { url, width: 320, height: 240, kind: "video" };
    authored.dispatch(authored.state.tr.setNodeAttribute(0, "playback", playback));
    changed.dispatch(changed.state.tr.setNodeAttribute(0, "url", VIMEO));
    for (const resolve of waiting) resolve(source);
    await flush();
    expect(attrs(authored)).toMatchObject({ url, playback });
    expect(attrs(changed).url).toBe(VIMEO);
    expect(attrs(changed).playback ?? null).toBeNull();
  });

  it("地址不再支持：保留原地址表单、重试与转换为链接", async () => {
    const fake = fakeMedia();
    const { dom } = open({ url: "https://example.com/old", provider: "bilibili" }, fake);
    await flush();
    expect(dom.dataset.state).toBe("unsupported");
    expect(dom.querySelector(".np-field-error")?.textContent).toBe("抱歉，此内容不能被嵌入。");
    expect([...dom.querySelectorAll("button")].map((b) => b.textContent)).toEqual([
      "嵌入",
      "重试",
      "转换为链接",
    ]);
    expect(input(dom).value).toBe("https://example.com/old");
  });

  it("解析出错（网络）：提示加载不出来", async () => {
    const fake = fakeMedia();
    fake.throws = true;
    const { dom } = open({ url: BILI, provider: "bilibili" }, fake);
    await flush();
    expect(dom.dataset.state).toBe("error");
    expect(dom.querySelector(".np-field-error")?.textContent).toBe("抱歉，此内容不能被嵌入。");
  });

  it("失败后重试重新请求解析；转换使用当前输入并可撤销，保留身份和元数据", async () => {
    const fake = fakeMedia();
    const resolver = vi.spyOn(fake.media, "resolveEmbed");
    const { view, dom } = open({ url: "https://example.com/watch", caption: "<em>保留说明</em>" }, fake);
    await flush();
    clickButton(dom, "重试");
    await flush();
    expect(resolver).toHaveBeenCalledTimes(2);
    const metadata = {
      [NAME_ATTR]: "我的嵌入",
      [VISIBILITY_ATTR]: { hidden: true },
      [EXTRA_ATTRS]: { future: "保留" },
      lock: { move: true, remove: false },
    };
    view.dispatch(
      view.state.tr.setNodeMarkup(0, undefined, {
        ...view.state.doc.firstChild!.attrs,
        ...metadata,
      }),
    );
    type(dom, "https://example.com/new?a=1&b=2");
    clickButton(dom, "嵌入");
    await flush();
    clickButton(dom, "转换为链接");
    const paragraph = view.state.doc.firstChild!;
    expect(paragraph.type.name).toBe("core_paragraph");
    expect(paragraph.attrs).toMatchObject({ id: "e1", ...metadata });
    expect(paragraph.textContent).toBe("https://example.com/new?a=1&b=2");
    expect(paragraph.firstChild!.marks[0]?.attrs.href).toBe(paragraph.textContent);
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.firstChild!.type.name).toBe("core_embed");
    expect(attrs(view).caption).toBe("<em>保留说明</em>");
  });

  it("锁定、绑定和危险地址不能通过失败面板改写正文", async () => {
    const fake = fakeMedia();
    const resolver = vi.spyOn(fake.media, "resolveEmbed");
    const { view, dom } = open({ url: "https://example.com/watch", lock: { remove: true } }, fake);
    await flush();
    const convert = () =>
      [...dom.querySelectorAll<HTMLButtonElement>("button")].find(
        (b) => b.textContent === "转换为链接",
      )!;
    expect(convert().disabled).toBe(true);
    convert().click();
    expect(view.state.doc.firstChild!.type.name).toBe("core_embed");
    view.dispatch(
      view.state.tr.setNodeMarkup(0, undefined, {
        ...view.state.doc.firstChild!.attrs,
        lock: null,
        [BINDINGS_ATTR]: { url: { source: "test", args: {} } },
      }),
    );
    type(dom, BILI);
    clickButton(dom, "嵌入");
    await flush();
    expect(resolver).toHaveBeenCalledTimes(1);
    expect(attrs(view).url).toBe("https://example.com/watch");
    type(dom, "javascript:alert(1)");
    clickButton(dom, "嵌入");
    await flush();
    expect(resolver).toHaveBeenCalledTimes(1);
    expect(convert().disabled).toBe(true);
    expect(input(dom).value).toBe("javascript:alert(1)");
  });

  it("并发解析与外部改址不覆盖最新输入；移动区块后结果仍写原 ID", async () => {
    const fake = fakeMedia();
    const waiting: ((info: EmbedInfo | null) => void)[] = [];
    vi.spyOn(fake.media, "resolveEmbed").mockImplementation(
      () => new Promise((resolve) => waiting.push(resolve)),
    );
    const { view, dom } = open({ url: "" }, fake);
    type(dom, BILI);
    clickButton(dom, "嵌入");
    type(dom, "https://example.com/new");
    clickButton(dom, "嵌入");
    waiting[0]!(EMBEDS.get(BILI)!);
    await flush();
    expect(input(dom).value).toBe("https://example.com/new");
    expect(attrs(view).url ?? "").toBe("");
    view.dispatch(
      view.state.tr.setNodeMarkup(0, undefined, { ...view.state.doc.firstChild!.attrs, url: BILI }),
    );
    waiting[1]!(null);
    await flush();
    expect(dom.dataset.state).toBe("loading");
    waiting[2]!(EMBEDS.get(BILI)!);
    await flush();
    expect(dom.dataset.state).toBe("ready");
    fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 0 } }));
    type(dom, BILI);
    clickButton(dom, "嵌入");
    const paragraph = schema.nodes.core_paragraph!.create({ id: "before" });
    view.dispatch(view.state.tr.insert(0, paragraph));
    waiting[3]!(EMBEDS.get(BILI)!);
    await flush();
    expect(view.state.doc.child(0).attrs.id).toBe("before");
    expect(view.state.doc.child(1).attrs.id).toBe("e1");
    expect(view.state.doc.child(1).attrs.url).toBe(BILI);
    expect(dom.dataset.state).toBe("ready");
  });

  it("父槽不接受段落或继承模板锁时，不允许转换链接", async () => {
    const group = CORE_BLOCKS.find((definition) => definition.name === "core/group")!;
    const definitions = [
      ...CORE_BLOCKS,
      {
        ...group,
        name: "test/embed-slot",
        content: { kind: "blocks" as const, allowed: ["core/embed"] },
      },
    ];
    const localSchema = buildSchema(definitions);
    const localCodec = createCodec(localSchema, indexDefinitions(definitions));
    for (const [type, attributes] of [
      ["test/embed-slot", {}],
      ["core/group", { templateLock: "insert" }],
    ] as const) {
      const doc = treeToDoc(localCodec, {
        v: 1,
        blocks: [
          {
            id: "parent",
            type,
            attrs: attributes,
            children: [
              { id: "e1", type: "core/embed", attrs: { url: "https://example.com/watch" } },
            ],
          },
        ],
      });
      const { view, dom } = openDoc(doc, fakeMedia());
      await flush();
      const convert = [...dom.querySelectorAll<HTMLButtonElement>("button")].find(
        (b) => b.textContent === "转换为链接",
      )!;
      expect(convert.disabled).toBe(true);
      convert.click();
      expect(view.state.doc.firstChild!.firstChild!.type.name).toBe("core_embed");
    }
  });

  it("工具栏的「更换地址」事件：打开表单并预填当前地址", async () => {
    const fake = fakeMedia();
    const { dom } = open({ url: BILI, provider: "bilibili" }, fake);
    await flush();
    expect(dom.dataset.state).toBe("ready");
    fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 0 } }));
    expect(dom.dataset.state).toBe("editing");
    expect(input(dom).value).toBe(BILI);
    expect([...dom.querySelectorAll("button")].map((b) => b.textContent)).toEqual(["嵌入"]);
  });

  it("别的位置的事件不理", async () => {
    const fake = fakeMedia();
    const { dom } = open({ url: BILI, provider: "bilibili" }, fake);
    await flush();
    fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 99 } }));
    expect(dom.dataset.state).toBe("ready");
  });

  it("编辑态：Esc 回到原地址的预览", async () => {
    const fake = fakeMedia();
    const { dom } = open({ url: BILI, provider: "bilibili" }, fake);
    await flush();
    fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 0 } }));
    press(type(dom, "https://example.com/edited"), "Escape");
    expect(dom.dataset.state).toBe("ready");
  });

  it("表单里的按键归表单，不交给 ProseMirror", () => {
    const fake = fakeMedia();
    const { view } = open({ url: "", provider: "" }, fake);
    const node = view.state.doc.firstChild;
    if (!node) throw new Error("文档是空的");
    const nodeView = new EmbedView(node, view, () => 0, {
      media: fake.media,
      announce: (text) => fake.said.push(text),
      events: fake.events,
    });
    const box = nodeView.dom.querySelector("input.np-input");
    if (!box) throw new Error("没有地址输入框");
    const event = new KeyboardEvent("keydown", { key: "a" });
    Object.defineProperty(event, "target", { value: box });
    expect(nodeView.stopEvent(event)).toBe(true);
    // 画布上别处的事件不拦
    const outside = new KeyboardEvent("keydown", { key: "a" });
    Object.defineProperty(outside, "target", { value: document.body });
    expect(nodeView.stopEvent(outside)).toBe(false);
    nodeView.destroy();
  });
});

/** 本站预览保留说明 DOM，只允许匹配窗口和 secret 的有限高度消息。 */
async function ownEmbedProtocol(): Promise<void> {
  const fake = fakeMedia();
  const url = "https://example.test/blog/post";
  vi.spyOn(fake.media, "resolveEmbed").mockResolvedValue({ provider: "wordpress", title: "本站文章", url,
    html: '<iframe class="wp-embedded-content" data-secret="abc123" sandbox="allow-scripts" width="500" height="281" src="/blog/api/v1/embeds/1#?secret=abc123"></iframe>' });
  const { view, dom } = open({ url, provider: "wordpress", allowResponsive: false }, fake);
  await flush();
  expect(dom.dataset.state).toBe("ready");
  expect(dom.dataset.embedResizable).toBe("true");
  expect(dom.classList.contains("np-embed--fixed")).toBe(true);
  const frame = dom.querySelector<HTMLIFrameElement>("iframe")!;
  const ready = vi.spyOn(frame.contentWindow!, "postMessage");
  frame.dispatchEvent(new Event("load"));
  expect(ready).toHaveBeenCalledWith({ message: "ready", secret: "abc123" }, "*");
  expect(frame.getAttribute("sandbox")).toBe("allow-scripts");
  const message = (value: unknown, secret = "abc123", source: Window | null = frame.contentWindow, kind = "height") =>
    window.dispatchEvent(new MessageEvent("message", { source, data: { secret, message: kind, value } }));
  const height = (iframe: HTMLIFrameElement) => iframe.style.getPropertyValue("--npe-embed-frame-height");
  message(600, "wrong"); message(600, "abc123", window); message(Infinity); message("600");
  expect(height(frame)).toBe("");
  message(5); expect(height(frame)).toBe("200px");
  message(2000); expect(height(frame)).toBe("1000px");
  message(450); expect(height(frame)).toBe("450px");
  view.dispatch(view.state.tr.setNodeMarkup(0, undefined, { ...view.state.doc.firstChild!.attrs, allowResponsive: true }));
  expect(dom.classList.contains("np-embed--fixed")).toBe(false);
  expect(dom.querySelector("iframe")).toBe(frame);
  expect(height(frame)).toBe("450px");
  message("https://example.test/leave", "abc123", frame.contentWindow, "link");
  expect(view.state.doc.firstChild!.attrs.url).toBe(url);
  fake.events.dispatchEvent(new CustomEvent(EMBED_EDIT_EVENT, { detail: { pos: 0 } }));
  message(700); expect(height(frame)).toBe("450px");
  ready.mockClear(); frame.dispatchEvent(new Event("load")); expect(ready).not.toHaveBeenCalled();
  press(input(dom), "Escape");
  const fresh = dom.querySelector<HTMLIFrameElement>("iframe")!;
  view.destroy(); views.splice(views.indexOf(view), 1);
  window.dispatchEvent(new MessageEvent("message", { source: fresh.contentWindow, data: { secret: "abc123", message: "height", value: 700 } }));
  expect(height(fresh)).toBe("");

  const host = document.body.appendChild(document.createElement("div"));
  host.innerHTML = '<iframe class="wp-embedded-content" data-secret="visitor1" src="https://example.test/api/v1/embeds/1"></iframe>';
  const visitor = host.querySelector<HTMLIFrameElement>("iframe")!;
  const post = vi.spyOn(visitor.contentWindow!, "postMessage");
  const runtime = new EventTarget();
  const page = Object.assign(new EventTarget(), { readyState: "complete", querySelectorAll: () => host.querySelectorAll("iframe"), activeElement: null });
  const location = { href: "https://example.test/", assign: vi.fn() };
  const source = readFileSync("../shared/content-embed.js", "utf8");
  const sandbox = { window: runtime, document: page, location, URL };
  runInNewContext(source, sandbox);
  expect(post).toHaveBeenCalledWith({ message: "ready", secret: "visitor1" }, "*");
  const send = (value: unknown, secret = "visitor1", sender: Window | null = visitor.contentWindow) =>
    runtime.dispatchEvent(new MessageEvent("message", { source: sender, data: { secret, message: "height", value } }));
  send(600, "wrong"); send(600, "visitor1", window); send(Infinity);
  expect(visitor.height).toBe("");
  send(5); expect(visitor.height).toBe("200");
  send(2000); expect(visitor.height).toBe("1000");
  send(450); expect(visitor.height).toBe("450");
  host.insertAdjacentHTML("beforeend", '<iframe class="wp-embedded-content" data-secret="visitor2"></iframe>');
  const second = host.querySelectorAll("iframe")[1]!;
  const secondPost = vi.spyOn(second.contentWindow!, "postMessage");
  page.dispatchEvent(new Event("netpress:content-updated"));
  expect(secondPost).toHaveBeenCalledWith({ message: "ready", secret: "visitor2" }, "*");
  post.mockClear(); runInNewContext(source, sandbox);
  expect(post).not.toHaveBeenCalled();
  host.remove();
}

import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { expect, it, vi } from "vitest";

import { createMediaPreview, disposeMediaPreviews, mountMediaPreviews } from "./preview";

const native = vi.hoisted(() => {
  let release!: () => void;
  const ready = new Promise<void>((done) => { release = done; });
  return { ready, release, create: vi.fn(() => ({ pause: vi.fn(), remove: vi.fn() })) };
});
vi.mock("./native-player", async () => {
  await native.ready;
  return { createNativeMediaPlayer: native.create };
});

it("共享预览保留原生回退，忽略关闭后的加载，DOM移动保留实例，移除与显式销毁只清理一次", async () => {
  const pause = vi.spyOn(HTMLMediaElement.prototype, "pause").mockImplementation(() => {});
  const load = vi.spyOn(HTMLMediaElement.prototype, "load").mockImplementation(() => {});
  document.body.replaceChildren();
  const item = { url: "/media/song.mp3", mimeType: "audio/mpeg", title: "歌曲" };
  expect(createMediaPreview({ ...item, mimeType: "image/png" })).toBeNull();
  expect(createMediaPreview({ ...item, url: "javascript:alert(1)" })).toBeNull();
  const closed = createMediaPreview(item)!;
  document.body.append(closed);
  mountMediaPreviews(closed);
  const closedMedia = closed.querySelector("audio")!;
  expect(closedMedia.controls).toBe(true);
  expect(native.create).not.toHaveBeenCalled();
  disposeMediaPreviews(closed);
  closed.remove();
  // 先完成关闭分支，避免 Vitest 将同一挂起 mock 工厂的并发导入误判为循环依赖。
  native.release();
  await vi.dynamicImportSettled();
  expect(native.create).not.toHaveBeenCalled();
  const live = createMediaPreview({ ...item, url: "/clip.mp4", mimeType: "video/mp4" })!;
  document.body.append(live);
  mountMediaPreviews(live);
  mountMediaPreviews(live);
  await vi.dynamicImportSettled();
  const media = live.querySelector("video")!;
  await vi.waitFor(() => expect(native.create).toHaveBeenCalledTimes(1));
  expect(native.create).toHaveBeenCalledWith(media);
  expect(closedMedia.querySelector("source")!.hasAttribute("src")).toBe(false);
  const handle = native.create.mock.results[0]!.value;
  // 原生播放器销毁时以克隆节点恢复标签，原始节点仍需释放资源。
  media.src = "/clip.mp4";
  const restored = media.cloneNode(true) as HTMLMediaElement;
  const playerContainer = document.createElement("div");
  media.replaceWith(playerContainer);
  playerContainer.append(media);
  handle.remove.mockImplementation(() => {
    // 与原生 remove 一样，在构造时的播放器容器前恢复标签，而非媒体迁移后的父级。
    playerContainer.before(restored);
    media.remove();
    playerContainer.remove();
  });
  const destination = document.createElement("section");
  document.body.append(destination);
  destination.append(live);
  await Promise.resolve();
  expect(handle.remove).not.toHaveBeenCalled();
  mountMediaPreviews(destination);
  expect(native.create).toHaveBeenCalledTimes(1);
  const relocated = document.createElement("div");
  relocated.className = "wp-media-wrapper";
  destination.append(relocated);
  relocated.append(media);
  live.remove();
  await Promise.resolve();
  expect(handle.remove).not.toHaveBeenCalled();
  mountMediaPreviews(relocated);
  expect(native.create).toHaveBeenCalledTimes(1);
  destination.remove();
  await Promise.resolve();
  expect(handle.pause).toHaveBeenCalledTimes(1);
  expect(handle.remove).toHaveBeenCalledTimes(1);
  disposeMediaPreviews(destination);
  expect(handle.remove).toHaveBeenCalledTimes(1);
  expect(restored.parentElement).toBe(live);
  expect(restored.hasAttribute("src")).toBe(false);
  expect(restored.querySelector("source")!.hasAttribute("src")).toBe(false);
  expect(media.hasAttribute("src")).toBe(false);
  expect(media.querySelector("source")!.hasAttribute("src")).toBe(false);
  expect(pause).toHaveBeenCalledTimes(3);
  expect(load).toHaveBeenCalledTimes(3);
  native.create.mockImplementationOnce(() => { throw new Error("资源被拒绝"); });
  const fallback = createMediaPreview(item)!;
  document.body.append(fallback);
  mountMediaPreviews(fallback);
  await vi.waitFor(() => expect(native.create).toHaveBeenCalledTimes(2));
  expect(fallback.querySelector("audio")!.controls).toBe(true);
  expect(fallback.querySelector("source")!.getAttribute("src")).toBe(item.url);
  disposeMediaPreviews(fallback);
  fallback.remove();
  // 服务端标签可能共用父级；销毁一个预览不能清理已存在的兄弟媒体。
  const shared = document.createElement("section");
  document.body.append(shared);
  const first = createMediaPreview(item)!.querySelector("audio")!;
  first.src = item.url;
  shared.append(first);
  mountMediaPreviews(shared);
  await vi.dynamicImportSettled();
  const firstHandle = native.create.mock.results[2]!.value;
  const secondItem = { ...item, url: "/media/second.mp3" };
  const second = createMediaPreview(secondItem)!.querySelector("audio")!;
  second.src = secondItem.url;
  shared.append(second);
  mountMediaPreviews(shared);
  await vi.dynamicImportSettled();
  expect(native.create).toHaveBeenCalledTimes(4);
  const secondHandle = native.create.mock.results[3]!.value;
  disposeMediaPreviews(first);
  expect(firstHandle.pause).toHaveBeenCalledTimes(1);
  expect(firstHandle.remove).toHaveBeenCalledTimes(1);
  expect(first.hasAttribute("src")).toBe(false);
  expect(first.querySelector("source")!.hasAttribute("src")).toBe(false);
  expect(secondHandle.pause).not.toHaveBeenCalled();
  expect(secondHandle.remove).not.toHaveBeenCalled();
  expect(second.getAttribute("src")).toBe(secondItem.url);
  expect(second.querySelector("source")!.getAttribute("src")).toBe(secondItem.url);
  disposeMediaPreviews(shared);
  disposeMediaPreviews(shared);
  expect(firstHandle.remove).toHaveBeenCalledTimes(1);
  expect(secondHandle.pause).toHaveBeenCalledTimes(1);
  expect(secondHandle.remove).toHaveBeenCalledTimes(1);
  expect(second.hasAttribute("src")).toBe(false);
  expect(second.querySelector("source")!.hasAttribute("src")).toBe(false);
  shared.remove();
  vi.restoreAllMocks();
  await verifyLegacyShortcodePlayers();
});


/** 执行服务端实际交付的适配脚本；只替换外部 MediaElement 接口。 */
async function verifyLegacyShortcodePlayers(): Promise<void> {
  const source = readFileSync(resolve(process.cwd(), "../../src/NetPress.Blocks/Shortcodes/legacy-media.js"), "utf8");
  const execute = () => new Function(source)();
  const key = Symbol.for("netpress.legacyMedia");
  interface Api {
    addEventListener: EventTarget["addEventListener"];
    removeEventListener: EventTarget["removeEventListener"];
    setSrc: ReturnType<typeof vi.fn>;
    load: ReturnType<typeof vi.fn>;
    play: ReturnType<typeof vi.fn>;
    pause: ReturnType<typeof vi.fn>;
  }
  const handles: { node: HTMLMediaElement; api: Api; ended: () => void; pause: ReturnType<typeof vi.fn>; remove: ReturnType<typeof vi.fn>; options: Record<string, unknown> }[] = [];
  const language = vi.fn();
  const host = window as unknown as Record<PropertyKey, unknown>;
  const previous = { player: host.MediaElementPlayer, mejs: host.mejs, settings: host._wpmejsSettings };
  const observers: MutationObserver[] = [];
  const OriginalObserver = window.MutationObserver;
  const observerSpy = vi.spyOn(window, "MutationObserver").mockImplementation(function (callback) {
    const observer = new OriginalObserver(callback);
    observers.push(observer);
    return observer;
  });
  const flush = async () => { await Promise.resolve(); await Promise.resolve(); };
  class PlayerStub {
    pause: ReturnType<typeof vi.fn>;
    remove: ReturnType<typeof vi.fn>;
    constructor(node: HTMLMediaElement, options: Record<string, unknown>) {
      if (node.getAttribute("src") === "/undecodable.mp3") throw new Error("解码器不可用");
      const container = document.createElement("div");
      container.className = "mejs-container";
      node.before(container);
      container.append(node);
      const controls = document.createElement("div");
      controls.className = "mejs-controls";
      const playpause = document.createElement("div");
      playpause.className = "mejs-playpause-button";
      playpause.append(document.createElement("button"));
      controls.append(playpause);
      container.append(controls);
      const events = new EventTarget();
      const api: Api = {
        addEventListener: events.addEventListener.bind(events), removeEventListener: events.removeEventListener.bind(events),
        setSrc: vi.fn(), load: vi.fn(), play: vi.fn(() => Promise.resolve()), pause: vi.fn(),
      };
      this.pause = vi.fn();
      this.remove = vi.fn(() => {
        // 原生 remove 恢复克隆标签，控制器必须重新定位，不能继续操作旧标签。
        container.before(node.cloneNode(true));
        container.remove();
      });
      handles.push({ node, api, options, pause: this.pause, remove: this.remove, ended: () => events.dispatchEvent(new Event("ended")) });
      (options.success as (media: Api) => void)(api);
    }
  }
  type Track = { src: string; type: string; title: string; artist?: string; album?: string; image?: string; length?: string };
  function playlist(kind: "audio" | "video", tracks: Track[], flags: Record<string, boolean> = {}) {
    const root = document.createElement("div");
    root.dataset.npLegacyMedia = "playlist";
    root.className = `wp-playlist wp-${kind}-playlist wp-playlist-dark`;
    const media = document.createElement(kind);
    media.controls = true;
    media.preload = "none";
    media.src = tracks[0]!.src;
    const data = document.createElement("script");
    data.className = "wp-playlist-script";
    data.type = "application/json";
    data.textContent = JSON.stringify({ type: kind, tracklist: true, tracknumbers: true, images: true, artists: true, ...flags, tracks });
    root.append(media, data);
    return root;
  }
  host.MediaElementPlayer = PlayerStub;
  host.mejs = { i18n: { language } };
  // 站点配置不能重新启用跨实例暂停或外部 renderer。
  host._wpmejsSettings = { pauseOtherPlayers: true, renderers: ["youtube_iframe"] };
  const oldLang = document.documentElement.lang;
  document.documentElement.lang = "zh-CN";
  document.body.replaceChildren();
  try {
    const tracks: Track[] = [
      { src: "/first.mp3", type: "audio/mpeg", title: "第一首", artist: "歌手", album: "专辑", image: "/cover.jpg", length: "1:20" },
      { src: "/second.mp3", type: "audio/mpeg", title: '<img src=x onerror="alert(1)">', artist: "第二位", image: "javascript:alert(1)" },
      { src: "/third.ogg", type: "audio/ogg", title: "第三首" },
    ];
    const audio = playlist("audio", tracks, { artists: false });
    const video = playlist("video", [
      { src: "/first.mp4", type: "video/mp4", title: "片段一", image: "/poster.jpg" },
      { src: "/second.webm", type: "video/webm", title: "片段二" },
    ]);
    const hidden = playlist("audio", tracks, { tracklist: false, tracknumbers: false, images: false });
    const single = document.createElement("div");
    single.dataset.npLegacyMedia = "audio";
    const nativeAudio = document.createElement("audio");
    nativeAudio.src = "/single.mp3";
    nativeAudio.controls = nativeAudio.autoplay = nativeAudio.loop = true;
    nativeAudio.preload = "metadata";
    single.append(nativeAudio);
    const invalid = playlist("audio", [{ src: "javascript:alert(1)", type: "audio/mpeg", title: "拒绝" }]);
    const malformed = playlist("audio", tracks);
    malformed.querySelector("script")!.textContent = "{broken";
    document.body.append(audio, video, hidden, single, invalid, malformed);
    execute();
    document.dispatchEvent(new Event("DOMContentLoaded"));
    await flush();
    expect(handles).toHaveLength(4);
    execute();
    document.dispatchEvent(new Event("netpress:content-updated"));
    await flush();
    expect(handles).toHaveLength(4);
    expect(language).toHaveBeenCalledWith("zh-CN");
    for (const handle of handles) {
      expect(handle.api.play).not.toHaveBeenCalled();
      expect(handle.options.renderers).toEqual(["html5"]);
      expect(handle.options.pauseOtherPlayers).toBe(false);
      expect(handle.options.ignorePauseOtherPlayersOption).toBe(true);
    }
    expect(nativeAudio.autoplay && nativeAudio.loop && nativeAudio.controls).toBe(true);
    expect(nativeAudio.preload).toBe("metadata");
    expect(audio.querySelectorAll(".wp-playlist-item")).toHaveLength(3);
    expect(audio.querySelector(".wp-playlist-item-number")!.textContent).toBe("1. ");
    expect(audio.querySelector(".wp-playlist-item .wp-playlist-item-artist")).toBeNull();
    expect(audio.querySelector(".wp-playlist-current-item .wp-playlist-item-artist")!.textContent).toBe("歌手");
    expect(audio.querySelector(".wp-playlist-item-album")!.textContent).toBe("专辑");
    expect(audio.querySelectorAll("img")).toHaveLength(1);
    expect(hidden.querySelector(".wp-playlist-tracks")).toBeNull();
    expect(hidden.querySelector("img")).toBeNull();
    expect(video.querySelector(".wp-playlist-current-item")).toBeNull();
    expect(video.querySelector("video")!.getAttribute("poster")).toBe("/poster.jpg");
    const json = audio.querySelector("script")!.textContent;
    const click = (root: Element, index: number) => (root.querySelectorAll(".wp-playlist-caption")[index] as HTMLElement).click();
    // 当前项同样重播；列表链接都在安全 URL 与文本节点上构建。
    (audio.querySelector(".wp-playlist-item a") as HTMLElement).click();
    expect(handles[0]!.api.play).toHaveBeenCalledTimes(1);
    (audio.querySelectorAll(".wp-playlist-item a")[1] as HTMLElement).click();
    expect(handles[0]!.api.setSrc).toHaveBeenLastCalledWith([{ src: "/second.mp3", type: "audio/mpeg" }]);
    expect(audio.querySelector(".wp-playlist-current-item")!.textContent).toContain(tracks[1]!.title);
    expect(audio.querySelector("img")).toBeNull();
    expect(audio.querySelector("[onerror]")).toBeNull();
    expect(audio.querySelector(".wp-playlist-playing a")!.getAttribute("aria-current")).toBe("true");
    expect(handles[1]!.pause).not.toHaveBeenCalled();
    const controlsButton = audio.querySelector("button")!;
    controlsButton.focus();
    handles[0]!.ended();
    expect(handles).toHaveLength(5);
    expect(handles[0]!.remove).toHaveBeenCalledTimes(1);
    expect(handles[4]!.api.play).toHaveBeenCalledTimes(1);
    expect(audio.querySelectorAll("audio")).toHaveLength(1);
    expect(document.activeElement).toBe(audio.querySelector("button"));
    handles[4]!.ended();
    expect(handles).toHaveLength(6);
    expect(handles[5]!.api.setSrc).toHaveBeenLastCalledWith([{ src: "/first.mp3", type: "audio/mpeg" }]);
    expect(handles[5]!.api.play).toHaveBeenCalledTimes(1);
    expect(audio.querySelector("script")!.textContent).toBe(json);
    // 视频也复用一个实际播放器，格式变化重建且不生成音频当前项。
    click(video, 1);
    expect(handles).toHaveLength(7);
    expect(video.querySelectorAll("video")).toHaveLength(1);
    expect(video.querySelector("video")!.hasAttribute("poster")).toBe(false);
    expect(handles[6]!.api.play).toHaveBeenCalledTimes(1);
    const previousHandle = handles[5]!;
    audio.remove();
    await flush();
    expect(previousHandle.remove).toHaveBeenCalledTimes(1);
    previousHandle.ended();
    expect(handles).toHaveLength(7);
    expect(handles[6]!.remove).not.toHaveBeenCalled();
    document.body.append(audio);
    await flush();
    expect(handles).toHaveLength(8);
    expect(audio.querySelectorAll(".wp-playlist-tracks")).toHaveLength(1);
    expect(handles[7]!.api.play).not.toHaveBeenCalled();
    // 同一父容器替换内容，以及稍后插入，均只释放/初始化相应媒体。
    const replacement = playlist("audio", tracks, { images: false, tracknumbers: false });
    audio.replaceChildren(...replacement.childNodes);
    await flush();
    expect(handles[7]!.remove).toHaveBeenCalledTimes(1);
    expect(handles).toHaveLength(9);
    expect(audio.querySelector(".wp-playlist-item-number")).toBeNull();
    expect(audio.querySelector("img")).toBeNull();
    const failure = playlist("audio", [{ src: "/undecodable.mp3", type: "audio/mpeg", title: "无解码" }]);
    document.body.append(failure);
    await flush();
    expect(handles).toHaveLength(9);
    expect(failure.querySelector("audio")!.controls).toBe(true);
    expect(failure.querySelector("audio")!.getAttribute("src")).toBe("/undecodable.mp3");
    const dynamic = playlist("video", [{ src: "/dynamic.mp4", type: "video/mp4", title: "动态" }]);
    document.body.append(dynamic);
    document.dispatchEvent(new Event("netpress:content-updated"));
    await flush();
    expect(handles).toHaveLength(10);
    dynamic.remove();
    await flush();
    expect(handles[9]!.remove).toHaveBeenCalledTimes(1);
    expect(handles[9]!.pause).toHaveBeenCalledTimes(1);
    document.body.replaceChildren();
    await flush();
    for (const handle of handles) expect(handle.remove).toHaveBeenCalledTimes(1);
  } finally {
    const initialize = host[key] as EventListener;
    document.removeEventListener("netpress:content-updated", initialize);
    document.removeEventListener("DOMContentLoaded", initialize);
    observers.forEach((observer) => observer.disconnect());
    observerSpy.mockRestore();
    delete host[key];
    host.MediaElementPlayer = previous.player;
    host.mejs = previous.mejs;
    host._wpmejsSettings = previous.settings;
    document.documentElement.lang = oldLang;
    document.body.replaceChildren();
  }
}

import { __ } from "@netpress/editor-sdk";
import { h, render } from "preact";
import { act } from "preact/test-utils";
import { closeHistory, undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../../inspector/BlockPanel";
import { nullMediaService, type MediaInfo } from "../../media/service";
import { CORE_BLOCKS } from "../../schema/definitions";
import { BINDINGS_ATTR } from "../../schema/schema";
import { findById } from "../../serialize/ids";
import { BlockTools } from "../../toolbar/BlockTools";
import { createStore } from "../../ui/store";
import { createCanvas } from "../create";
import { applyAudioURL, audioUpdate } from "./audio";

it("音频单文档：空态选库、说明、播放设置与撤销、替换重置、绑定锁只读和迟到隔离", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const panel = document.body.appendChild(document.createElement("div"));
  const info: MediaInfo = {
    id: 7,
    url: "/m/song.mp3",
    mimeType: "audio/mpeg",
    title: "歌曲",
    fileName: "song.mp3",
    alt: "",
    caption: "<strong>歌曲说明</strong>",
  };
  let release: ((value: readonly MediaInfo[] | null) => void) | undefined;
  let deferred = false;
  const media = {
    ...nullMediaService,
    canPick: true,
    canUpload: true,
    get: vi.fn(async () => info),
    upload: vi.fn(async () => info),
    pick: vi.fn(() =>
      deferred
        ? new Promise<readonly MediaInfo[] | null>((resolve) => {
            release = resolve;
          })
        : Promise.resolve([info]),
    ),
    resolveEmbed: vi.fn(async (url: string) =>
      url.includes("youtube") ? { provider: "youtube", url, html: "", title: null } : null,
    ),
  };
  const canvas = createCanvas(mount, {
    definitions: CORE_BLOCKS,
    media,
    tree: {
      v: 1,
      blocks: [
        { id: "audio", type: "core/audio", attrs: {} },
        { id: "other", type: "core/paragraph", attrs: { text: "后文" } },
      ],
    },
  });
  const { view } = canvas;
  const store = createStore(canvas, null, media);
  const found = () => findById(view.state.doc, "audio")!;
  const root = () => view.nodeDOM(found().pos) as HTMLElement;
  const paint = () => {
    render(h(BlockTools, { store, container: mount, announce: () => {} }), toolbar);
    render(h(BlockPanel, { store, announce: () => {}, variant: "sidebar" }), panel);
  };
  const originalDispatch = view.props.dispatchTransaction!;
  view.setProps({
    dispatchTransaction(tr) {
      originalDispatch.call(view, tr);
      store.notify(tr);
    },
  });
  const flush = async () => {
    await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
  };
  const select = (id = "audio") =>
    act(() => {
      view.dispatch(
        view.state.tr.setSelection(
          NodeSelection.create(view.state.doc, findById(view.state.doc, id)!.pos),
        ),
      );
      paint();
    });
  const click = async (host: ParentNode, label: string) => {
    const button = [...host.querySelectorAll<HTMLButtonElement>("button")].find(
      (item) => item.getAttribute("aria-label") === label || item.textContent?.trim() === label,
    );
    expect(button, label).toBeTruthy();
    await act(() => button!.click());
    await flush();
  };
  const resetSetting = async (label: string) => {
    await click(panel, __("GallerySettings.Options"));
    await click(document, label);
  };
  const serialized = () => canvas.getTree().blocks.find((block) => block.id === "audio")!.attrs!;
  try {
    select();
    expect(root().dataset.state).toBe("empty");
    expect(panel.querySelector('[id$="-autoplay"]')).toBeNull();
    expect(root().querySelector(".npe-ph--media .npe-ph__head + .npe-ph__hint + .npe-ph__actions")).not.toBeNull();
    expect([...root().querySelectorAll(".npe-ph__actions button")].map(item => item.textContent)).toEqual([
      __("Gallery.Upload"),
      __("Mediapicker.MediaLibrary"),
      __("Audio.InsertURL"),
    ]);
    expect(root().querySelector<HTMLInputElement>("input[type=file]")!.accept).toBe("audio/*");
    await click(root(), __("Mediapicker.MediaLibrary"));
    expect(media.pick).toHaveBeenCalledWith({ mime: "audio/" });
    expect(serialized()).toMatchObject({
      media: 7,
      src: info.url,
      caption: "<strong>歌曲说明</strong>",
    });
    const audio = root().querySelector("audio")!;
    expect(audio.controls).toBe(true);
    expect(audio.hasAttribute("inert")).toBe(false);
    select("other");
    expect(audio.hasAttribute("inert")).toBe(true);
    select();
    await act(() => view.dispatch(view.state.tr.insertText("!", found().pos + 1)));
    expect(root().querySelector("audio")).toBe(audio);
    await click(toolbar, __("VideoControls.RemoveCaption"));
    expect(found().node.content.size).toBe(0);
    expect(root().dataset.captionEmpty).toBe("true");
    await act(() => {
      undo(view.state, view.dispatch);
    });
    expect(found().node.textContent).toContain("歌曲说明");
    await click(toolbar, __("VideoControls.RemoveCaption"));
    await click(toolbar, __("VideoControls.AddCaption"));
    expect(root().classList.contains("npe-audio-caption-open")).toBe(true);
    expect(view.state.selection.$from.parent).toBe(found().node);
    select();
    const autoplay = panel.querySelector<HTMLInputElement>('[id$="-autoplay"]')!;
    await act(() => autoplay.click());
    expect(serialized().autoplay).toBe(true);
    expect(root().querySelector("audio")!.hasAttribute("autoplay")).toBe(false);
    const preload = panel.querySelector<HTMLSelectElement>('[id$="-preload"]')!;
    expect(preload.value).toBe("");
    await act(() => {
      preload.value = "auto";
      preload.dispatchEvent(new Event("change", { bubbles: true }));
    });
    expect(serialized().preload).toBe("auto");
    await resetSetting(__("AudioSettings.ResetPreload"));
    expect(serialized().preload).toBeUndefined();
    await resetSetting(__("AudioSettings.ResetAll"));
    expect(found().node.attrs.autoplay).toBe(false);
    await click(toolbar, __("AudioControls.Replace"));
    await click(document.querySelector(".npe-audio-replace")!, __("ColorRow.Reset"));
    expect(found().node.attrs.src).toBe("");
    expect(found().node.content.size).toBe(0);
    expect(root().dataset.state).toBe("empty");
    await click(root(), __("Gallery.Upload"));
    const fileInput = root().querySelector<HTMLInputElement>("input[type=file]")!;
    const file = new File(["audio"], "new.mp3", { type: "audio/mpeg" });
    Object.defineProperty(fileInput, "files", { configurable: true, value: [file] });
    await act(() => {
      fileInput.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await flush();
    expect(media.upload).toHaveBeenCalled();
    expect(serialized()).toMatchObject({ src: info.url, media: 7, caption: info.caption });
    await click(toolbar, __("AudioControls.Replace"));
    const urlEdit = document.querySelector<HTMLButtonElement>(".npe-audio-replace__url button")!;
    await act(() => urlEdit.click());
    await flush();
    const urlInput = document.querySelector<HTMLInputElement>(".npe-audio-replace__current input")!;
    await act(() => {
      urlInput.value = "/plain.mp3";
      urlInput.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await click(document.querySelector(".npe-audio-replace")!, __("Linktoolbar.Apply"));
    expect(serialized().src).toBe("/plain.mp3");
    expect(serialized().media).toBeUndefined();
    deferred = true;
    await click(toolbar, __("AudioControls.Replace"));
    await click(document, __("InserterLibrary.OpenMediaLibrary"));
    select("other");
    await act(() => release!([info]));
    expect(serialized().src).toBe("/plain.mp3");
    select();
    await click(toolbar, __("AudioControls.Replace"));
    await click(document, __("InserterLibrary.OpenMediaLibrary"));
    await act(() => {
      const original = found();
      view.dispatch(
        closeHistory(view.state.tr).delete(original.pos, original.pos + original.node.nodeSize),
      );
    });
    await act(() => release!([info]));
    expect(findById(view.state.doc, "audio")).toBeNull();
    expect(canvas.getTree().blocks[0]?.attrs?.text).toBe("后文");
    await act(() => {
      undo(view.state, view.dispatch);
    });
    select();
    expect(serialized().src).toBe("/plain.mp3");
    await act(() => {
      view.dispatch(
        view.state.tr.setNodeMarkup(found().pos, undefined, {
          ...found().node.attrs,
          loop: true,
          autoplay: true,
          preload: "auto",
          [BINDINGS_ATTR]: { loop: { source: "core/post-meta", args: { key: "loop" } } },
        }),
      );
    });
    await resetSetting(__("AudioSettings.ResetAll"));
    expect(found().node.attrs).toMatchObject({ loop: true, autoplay: false });
    expect(serialized().preload).toBeUndefined();
    select();
    await act(() =>
      view.dispatch(
        view.state.tr.setNodeMarkup(found().pos, undefined, {
          ...found().node.attrs,
          [BINDINGS_ATTR]: { src: { source: "core/post-meta", args: { key: "audio" } } },
        }),
      ),
    );
    expect(audioUpdate("audio", { src: "/blocked.mp3" })(view.state, view.dispatch, view)).toBe(
      false,
    );
    await act(() =>
      view.dispatch(
        view.state.tr.setNodeMarkup(found().pos, undefined, {
          ...found().node.attrs,
          [BINDINGS_ATTR]: null,
          lock: { remove: true },
        }),
      ),
    );
    await applyAudioURL(
      view,
      found().node,
      "https://youtube.com/watch?v=abcdefghi",
      media,
      () => true,
    );
    expect(found().node.type.name).toBe("core_audio");
    view.setProps({ editable: () => false });
    expect(audioUpdate("audio", { loop: true })(view.state, view.dispatch, view)).toBe(false);
    view.setProps({ editable: () => true });
    await act(() =>
      view.dispatch(
        view.state.tr.setNodeMarkup(found().pos, undefined, { ...found().node.attrs, lock: null }),
      ),
    );
    const contributorMedia = { ...media, canUpload: false, resolveEmbed: vi.fn(async () => null) };
    await applyAudioURL(view, found().node, "/media/public.wav", contributorMedia, () => true);
    expect(found().node.attrs.src).toBe("/media/public.wav");
    expect(contributorMedia.resolveEmbed).not.toHaveBeenCalled();
    await applyAudioURL(
      view,
      found().node,
      "https://youtube.com/watch?v=abcdefghi",
      media,
      () => true,
    );
    expect(found().node.type.name).toBe("core_embed");
    expect(canvas.getTree().blocks.find((block) => block.id === "other")?.attrs?.text).toBe("后文");
  } finally {
    render(null, toolbar);
    render(null, panel);
    canvas.destroy();
    mount.remove();
    toolbar.remove();
    panel.remove();
  }
});

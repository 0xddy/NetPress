import { __, sprintf } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo, redo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { CORE_BLOCKS } from "../schema/definitions";
import { nodeName } from "../schema/schema";
import { findById } from "../serialize/ids";
import { BlockPanel } from "../inspector/BlockPanel";
import { BlockTools } from "../toolbar/BlockTools";
import { createStore } from "../ui/store";
import { nullMediaService, type MediaInfo } from "../media/service";
import { sortPlaylist } from "../media/playlist";
import { transformBlock } from "./blocks";
import { SiblingSelection } from "./block-selection";
import { createCanvas } from "./create";
import { PLAYLIST_MEDIA_EVENT } from "./views/playlist";

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

const players = vi.hoisted(
  () =>
    [] as { options: { onEnded?: () => void; src: string }; destroy: ReturnType<typeof vi.fn> }[],
);
vi.mock("../media/native-waveform/player.js", () => ({
  initWaveformPlayer: (_element: HTMLElement, options: { onEnded?: () => void; src: string }) => {
    const player = { options, destroy: vi.fn() };
    players.push(player);
    return { destroy: player.destroy, instance: { pause: vi.fn(), play: vi.fn() } };
  },
}));

it("播放列表集中场景：真实父子视图、媒体快照、设置和文字、排序/历史、说明保存重开、迟到媒体与播放器销毁", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const panel = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const announce = vi.fn();
  const audio = (id: number, title: string): MediaInfo => ({
    id,
    title,
    mimeType: "audio/mpeg",
    url: `/media/${id}.mp3`,
    alt: "",
    fileName: `${id}.mp3`,
    durationSeconds: 125,
    artist: "",
    album: "",
    artwork: { id: 30, url: "/cover.png", alt: "封面" },
  });
  const pick = vi.fn().mockResolvedValue([audio(1, "Zulu"), audio(2, "Alpha")]);
  const pendingFirst = deferred<MediaInfo>();
  const pendingSecond = deferred<MediaInfo>();
  const upload = vi
    .fn()
    .mockReturnValueOnce(pendingFirst.promise)
    .mockReturnValueOnce(pendingSecond.promise);
  const media = { ...nullMediaService, canPick: true, canUpload: true, pick, upload };
  const canvas = createCanvas(mount, {
    definitions: CORE_BLOCKS,
    media,
    announce,
    tree: {
      v: 1,
      blocks: [{ id: "playlist", type: "core/playlist", attrs: { caption: "原说明" } }],
    },
  });
  const view = canvas.view;
  const store = createStore(canvas, null, media);
  const found = (id = "playlist") => findById(view.state.doc, id)!;
  const paint = () => {
    render(<BlockPanel store={store} announce={announce} variant="sidebar" />, panel);
    render(<BlockTools store={store} container={mount} announce={announce} />, toolbar);
  };
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(view, tr);
      store.notify(tr);
      paint();
    },
  });
  const flush = async () => {
    await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
  };
  const select = async (id = "playlist") => {
    act(() =>
      view.dispatch(
        view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)),
      ),
    );
    await flush();
  };
  const request = async () => {
    act(() => {
      canvas.events.dispatchEvent(
        new CustomEvent(PLAYLIST_MEDIA_EVENT, { detail: { id: "playlist", action: "pick" } }),
      );
    });
    await flush();
  };
  const alignment = async (id: string, width: "wide" | "full") => {
    const choose = async (value: "wide" | "full" | "none") => {
      const trigger = toolbar.querySelector<HTMLButtonElement>(
        `[aria-label="${__("Announce.Alignment")}"], [aria-label="${__("BlockTools.ChangeAlignment")}"]`,
      );
      expect(trigger).toBeTruthy();
      act(() => trigger!.click());
      await flush();
      const labels =
        value === "none"
          ? [__("BlockToolbar.AlignNone")]
          : value === "wide"
            ? [__("LayoutPanel.WideWidth")]
            : [__("ButtonGroupLayout.FullWidth"), __("BlockTools.FullWidth")];
      const option = [
        ...document.querySelectorAll<HTMLButtonElement>('[role="menuitemradio"]'),
      ].find((item) => labels.some((label) => item.textContent?.includes(label)));
      expect(option, `alignment ${value}`).toBeTruthy();
      act(() => option!.click());
      await flush();
    };
    await choose(width);
    expect(found(id).node.attrs.align).toBe(width);
    expect(canvas.getTree().blocks[0]!.attrs?.align).toBe(width);
    await choose("none");
    expect(found(id).node.attrs.align).toBeNull();
    const saved = canvas.getTree();
    expect(saved.blocks[0]!.attrs?.align ?? null).toBeNull();
    expect(JSON.stringify(saved)).not.toContain('"align":"none"');
  };
  try {
    await select();
    expect(mount.querySelector(".npe-playlist .npe-ph")).toBeTruthy();
    expect(toolbar.querySelector(`[aria-label="${__("Playlist.AddTrack")}"]`)).toBeTruthy();
    act(() =>
      toolbar
        .querySelector<HTMLButtonElement>(`[aria-label="${__("Playlist.AddTrack")}"]`)!
        .click(),
    );
    await flush();
    const library = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(
      (item) => item.textContent?.includes(__("Mediapicker.MediaLibrary")),
    );
    expect(library).toBeTruthy();
    act(() => library!.click());
    await flush();
    expect(pick).toHaveBeenCalledWith({ mime: "audio/", multiple: true });
    expect(mount.querySelectorAll(".wp-block-playlist-track")).toHaveLength(2);
    const first = found().node.firstChild!;
    const id = first.attrs.id as string;
    expect(first.attrs).toMatchObject({
      media: 1,
      title: "Zulu",
      artist: __("Playlist.UnknownArtist"),
      album: __("Playlist.UnknownAlbum"),
      length: "2:05",
      image: "/cover.png",
      imageAlt: "封面",
    });
    expect(canvas.getTree().blocks[0]!.children).toHaveLength(2);
    await select();
    const artists = panel.querySelector<HTMLInputElement>('[id$="-showArtists"]')!;
    expect(artists).toBeTruthy();
    act(() => artists.click());
    await flush();
    expect(found().node.attrs.showArtists).toBe(false);
    expect(mount.querySelector<HTMLElement>(".npe-playlist")!.dataset.showArtists).toBe("false");
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.showArtists).toBe(true);
    act(() => {
      redo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.showArtists).toBe(false);
    await select(id);
    const title = panel.querySelector<HTMLInputElement>('[id$="-title"]')!;
    act(() => {
      title.value = "Edited";
      title.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await flush();
    expect(found(id).node.attrs.title).toBe("Edited");
    expect(pick).toHaveBeenCalledTimes(1);
    await select();
    const styles = [...panel.querySelectorAll<HTMLButtonElement>("[role=tab]")].find((item) =>
      item.textContent?.includes(__("Cover.Styles")),
    )!;
    act(() => styles.click());
    await flush();
    const shape = panel.querySelector<HTMLSelectElement>('[id$="-waveformStyle"]')!;
    act(() => {
      shape.value = "mirror";
      shape.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await flush();
    expect(found().node.attrs.waveformStyle).toBe("mirror");
    expect(players.at(-2)!.destroy).toHaveBeenCalled();
    act(() => {
      sortPlaylist("playlist", "desc")(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.order).toBe("desc");
    expect(found().node.firstChild!.attrs.title).toBe("Edited");
    const caption = found().node.lastChild!;
    act(() =>
      view.dispatch(
        view.state.tr.insertText("新增", found().pos + found().node.nodeSize - caption.nodeSize),
      ),
    );
    await flush();
    const tree = canvas.getTree();
    expect(tree.blocks[0]!.attrs?.caption).toContain("新增");
    const oldPlayer = players.at(-1)!;
    const late = deferred<readonly MediaInfo[]>();
    pick.mockReturnValueOnce(late.promise);
    await request();
    act(() =>
      view.dispatch(view.state.tr.delete(found().pos, found().pos + found().node.nodeSize)),
    );
    await flush();
    expect(oldPlayer.destroy).toHaveBeenCalled();
    late.resolve([audio(3, "Late")]);
    await flush();
    expect(findById(view.state.doc, "playlist")).toBeNull();
    const beforeEnded = view.state.doc;
    oldPlayer.options.onEnded?.();
    expect(view.state.doc).toBe(beforeEnded);
    act(() => canvas.setTree(tree));
    await flush();
    expect(canvas.getTree()).toEqual(tree);
    expect(found().node.lastChild!.textContent).toContain("新增");
    await select();
    const readonly = deferred<readonly MediaInfo[]>();
    pick.mockReturnValueOnce(readonly.promise);
    await request();
    view.setProps({ editable: () => false });
    readonly.resolve([audio(4, "Readonly")]);
    await flush();
    expect(found().node.childCount).toBe(3);

    // 共用工具栏使用正式默认视图；先经真实类型菜单执行单音频变换。
    view.setProps({ editable: () => true });
    act(() =>
      canvas.setTree({
        v: 1,
        blocks: [
          {
            id: "single-audio",
            type: "core/audio",
            attrs: { media: 71, src: "/first.mp3", caption: "首音频说明" },
          },
        ],
      }),
    );
    await select("single-audio");
    await alignment("single-audio", "wide");
    const switcher = toolbar.querySelector<HTMLButtonElement>(
      `[aria-label="${sprintf(__("BlockTools.ChangeBlockTypeOrStyle"), __("Audio.Title"))}"]`,
    )!;
    expect(switcher).toBeTruthy();
    act(() => switcher.click());
    await flush();
    const playlistOption = [
      ...document.querySelectorAll<HTMLButtonElement>('[role="menuitemradio"], [role="menuitem"]'),
    ].find((item) => item.textContent?.trim() === __("Playlist.Title"));
    expect(playlistOption).toBeTruthy();
    act(() => playlistOption!.click());
    await flush();
    expect(found("single-audio").node.type.name).toBe(nodeName("core/playlist"));
    expect(mount.querySelector(".npe-playlist")).toBeTruthy();
    expect(found("single-audio").node.firstChild!.attrs).toMatchObject({
      media: 71,
      src: "/first.mp3",
    });
    expect(found("single-audio").node.lastChild!.textContent).toBe("首音频说明");
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found("single-audio").node.type.name).toBe(nodeName("core/audio"));
    act(() => {
      redo(view.state, view.dispatch);
    });
    await flush();
    expect(found("single-audio").node.type.name).toBe(nodeName("core/playlist"));
    await alignment("single-audio", "full");

    // 多选变换保留媒体顺序及首说明，多轨反向必须拒绝。
    act(() =>
      canvas.setTree({
        v: 1,
        blocks: [
          {
            id: "audio-a",
            type: "core/audio",
            attrs: { media: 72, src: "/alpha.mp3", caption: "第一条说明" },
          },
          {
            id: "audio-b",
            type: "core/audio",
            attrs: { media: 73, src: "/beta.mp3", caption: "第二条说明" },
          },
        ],
      }),
    );
    act(() =>
      view.dispatch(
        view.state.tr.setSelection(
          SiblingSelection.betweenBlocks(
            view.state.doc,
            found("audio-a").pos,
            found("audio-b").pos,
          ),
        ),
      ),
    );
    expect(view.state.selection).toBeInstanceOf(SiblingSelection);
    expect(transformBlock(canvas.codec, "core/playlist")(view.state)).toBe(true);
    act(() => {
      expect(transformBlock(canvas.codec, "core/playlist")(view.state, view.dispatch, view)).toBe(
        true,
      );
    });
    await flush();
    const multi = canvas.getTree().blocks[0]!;
    expect(multi.children?.map((track) => track.attrs?.src)).toEqual(["/alpha.mp3", "/beta.mp3"]);
    expect(multi.children?.map((track) => track.attrs?.media)).toEqual([72, 73]);
    expect(multi.attrs?.caption).toBe("第一条说明");
    expect(transformBlock(canvas.codec, "core/audio")(view.state)).toBe(false);
    const unchanged = view.state.doc;
    expect(transformBlock(canvas.codec, "core/audio")(view.state, view.dispatch, view)).toBe(false);
    expect(view.state.doc).toBe(unchanged);
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(canvas.getTree().blocks.map((block) => block.type)).toEqual([
      "core/audio",
      "core/audio",
    ]);
    act(() => {
      redo(view.state, view.dispatch);
    });
    await flush();
    expect(canvas.getTree().blocks[0]!.children).toHaveLength(2);

    // 单轨反向只带公共属性与间距，不携带播放列表颜色、字型和边框。
    act(() =>
      canvas.setTree({
        v: 1,
        blocks: [
          {
            id: "reverse",
            type: "core/playlist",
            attrs: {
              caption: "反向说明",
              anchor: "kept-anchor",
              align: "wide",
              className: "kept-class",
              customPaddingTop: "12px",
              customMarginBottom: "17px",
              customTextColor: "#123456",
              customBackgroundColor: "#abcdef",
              fontSize: "large",
              customFontSize: "40px",
              border: { width: "5px", style: "solid", color: "#123456" },
            },
            children: [
              {
                id: "reverse-track",
                type: "core/playlist-track",
                attrs: { media: 74, src: "/reverse.mp3" },
              },
            ],
          },
        ],
      }),
    );
    await select("reverse");
    expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({
      customTextColor: "#123456",
      customBackgroundColor: "#abcdef",
      fontSize: "large",
      customFontSize: "40px",
      border: { width: "5px", style: "solid", color: "#123456" },
    });
    expect(transformBlock(canvas.codec, "core/audio")(view.state)).toBe(true);
    act(() => {
      expect(transformBlock(canvas.codec, "core/audio")(view.state, view.dispatch, view)).toBe(
        true,
      );
    });
    await flush();
    const reversed = canvas.getTree().blocks[0]!;
    expect(reversed.type).toBe("core/audio");
    expect(reversed.attrs).toMatchObject({
      media: 74,
      src: "/reverse.mp3",
      caption: "反向说明",
      anchor: "kept-anchor",
      align: "wide",
      className: "kept-class",
      customPaddingTop: "12px",
      customMarginBottom: "17px",
    });
    for (const key of [
      "customTextColor",
      "customBackgroundColor",
      "fontSize",
      "customFontSize",
      "border",
    ])
      expect(reversed.attrs?.[key] ?? null, key).toBeNull();
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found("reverse").node.type.name).toBe(nodeName("core/playlist"));
    act(() => {
      redo(view.state, view.dispatch);
    });
    await flush();
    expect(found("reverse").node.type.name).toBe(nodeName("core/audio"));

    // 文件插件处理真实多文件拖放；上传乱序完成仍回填各自曲目快照。
    act(() =>
      canvas.setTree({
        v: 1,
        blocks: [{ id: "drop-anchor", type: "core/paragraph", attrs: { text: "拖放落点" } }],
      }),
    );
    await select("drop-anchor");
    const createObjectURL = vi.fn((file: Blob) => `blob:playlist-${(file as File).name}`);
    const revokeObjectURL = vi.fn();
    const previousCreate = Object.getOwnPropertyDescriptor(URL, "createObjectURL");
    const previousRevoke = Object.getOwnPropertyDescriptor(URL, "revokeObjectURL");
    Object.defineProperty(URL, "createObjectURL", { configurable: true, value: createObjectURL });
    Object.defineProperty(URL, "revokeObjectURL", { configurable: true, value: revokeObjectURL });
    const coordinates = vi.spyOn(view, "posAtCoords").mockReturnValue({ pos: 1, inside: -1 });
    try {
      const files = [
        new File(["a"], "dropped-a.mp3", { type: "audio/mpeg" }),
        new File(["b"], "dropped-b.mp3", { type: "audio/mpeg" }),
      ];
      const drop = new Event("drop", { bubbles: true, cancelable: true });
      Object.defineProperties(drop, {
        dataTransfer: { value: { files, types: ["Files"], getData: () => "" } },
        clientX: { value: 0 },
        clientY: { value: 0 },
      });
      act(() => {
        view.dom.dispatchEvent(drop);
      });
      await flush();
      expect(drop.defaultPrevented).toBe(true);
      expect(upload).toHaveBeenCalledTimes(2);
      expect(upload.mock.calls.map((call) => (call[0] as File).name)).toEqual([
        "dropped-a.mp3",
        "dropped-b.mp3",
      ]);
      const pending = canvas.getTree().blocks.find((block) => block.type === "core/playlist")!;
      expect(pending.children?.map((track) => track.attrs?.src)).toEqual([
        "blob:playlist-dropped-a.mp3",
        "blob:playlist-dropped-b.mp3",
      ]);
      pendingSecond.resolve(audio(82, "Second saved"));
      await flush();
      pendingFirst.resolve(audio(81, "First saved"));
      await flush();
      const saved = canvas.getTree();
      const playlist = saved.blocks.find((block) => block.type === "core/playlist")!;
      expect(playlist.children?.map((track) => track.attrs?.media)).toEqual([81, 82]);
      expect(playlist.children?.map((track) => track.attrs?.title)).toEqual([
        "First saved",
        "Second saved",
      ]);
      expect(
        playlist.children?.every(
          (track) =>
            track.attrs?.length === "2:05" &&
            track.attrs?.image === "/cover.png" &&
            track.attrs?.artist === __("Playlist.UnknownArtist"),
        ),
      ).toBe(true);
      expect(JSON.stringify(saved)).not.toContain("blob:");
      expect(revokeObjectURL).toHaveBeenCalledTimes(2);
      act(() => canvas.setTree(saved));
      await flush();
      expect(canvas.getTree()).toEqual(saved);
      expect(mount.querySelectorAll(".wp-block-playlist-track")).toHaveLength(2);
    } finally {
      coordinates.mockRestore();
      if (previousCreate) Object.defineProperty(URL, "createObjectURL", previousCreate);
      else Reflect.deleteProperty(URL, "createObjectURL");
      if (previousRevoke) Object.defineProperty(URL, "revokeObjectURL", previousRevoke);
      else Reflect.deleteProperty(URL, "revokeObjectURL");
    }
  } finally {
    act(() => {
      render(null, panel);
      render(null, toolbar);
      canvas.destroy();
    });
    mount.remove();
    panel.remove();
    toolbar.remove();
  }
});

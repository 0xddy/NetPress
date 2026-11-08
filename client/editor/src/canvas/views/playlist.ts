/** 原生波形播放器与真实曲目子树；播放器状态不写入文档。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type {
  EditorView,
  NodeView,
  NodeViewConstructor,
  ViewMutationRecord,
} from "prosemirror-view";
import { CORE_BLOCKS } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { nodeName } from "../../schema/schema";
import { findById } from "../../serialize/ids";
import { playlistMedia } from "../../media/playlist";
import { bindingsOf } from "../../bindings/service";
import { initWaveformPlayer, type WaveformHandle } from "../../media/native-waveform/player.js";
import { canInsertChildren, canMoveBlock, canRemoveBlock } from "../locks";
import { button, el, fileInput, inChrome, placeholderBox } from "./chrome";
import type { ViewContext } from "./types";
import "../../media/native-waveform/player.css";
import "./playlist.css";

const activeEvent = "npe:playlist-active";
export const PLAYLIST_MEDIA_EVENT = "npe:playlist-media";
export interface PlaylistMediaRequest {
  readonly id: string;
  readonly action: "pick" | "upload" | "replace";
}

class PlaylistView implements NodeView {
  readonly dom = el("figure", "wp-block-playlist npe-playlist");
  readonly contentDOM = el("div", "wp-block-playlist__tracklist");
  private readonly chrome = el("div", "npe-playlist__chrome");
  private readonly player = el("div");
  private readonly input: HTMLInputElement;
  private handle: WaveformHandle | undefined;
  private signature = "";
  private active = "";
  private destroyed = false;
  private version = 0;
  private generation = 0;
  private readonly uploads = new Set<AbortController>();
  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly context: ViewContext,
  ) {
    this.chrome.contentEditable = "false";
    this.player.contentEditable = "false";
    this.player.addEventListener(
      "click",
      (event) => {
        if (!this.view.editable || this.destroyed) {
          event.preventDefault();
          event.stopImmediatePropagation();
          this.handle?.instance.pause();
        }
      },
      true,
    );
    this.input = fileInput("audio/*", true, (files) => void this.upload(files));
    this.dom.append(this.chrome, this.player, this.contentDOM, this.input);
    context.events.addEventListener(PLAYLIST_MEDIA_EVENT, this.request);
    context.events.addEventListener(activeEvent, this.activate);
    this.paint();
    // 已保存的播放列表先于 ProseMirror 文档视图挂载，完成挂载后再同步作者入口。
    if (view.isDestroyed) queueMicrotask(this.refreshEmptyActions);
  }
  update(node: Node) {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.paint();
    return true;
  }
  selectNode() {
    this.dom.classList.add("ProseMirror-selectednode");
    this.signature = "";
    this.paint();
  }
  deselectNode() {
    this.dom.classList.remove("ProseMirror-selectednode");
    this.signature = "";
    this.paint();
  }
  stopEvent(event: Event) {
    return (
      event.target === this.input || inChrome(event, this.chrome) || inChrome(event, this.player)
    );
  }
  ignoreMutation(record: ViewMutationRecord) {
    return record.type !== "selection" && !this.contentDOM.contains(record.target);
  }
  destroy() {
    this.destroyed = true;
    this.version++;
    this.generation++;
    this.handle?.destroy();
    for (const controller of this.uploads) controller.abort();
    this.context.events.removeEventListener(PLAYLIST_MEDIA_EVENT, this.request);
    this.context.events.removeEventListener(activeEvent, this.activate);
  }
  private live() {
    return !this.destroyed && !this.view.isDestroyed && this.view.editable
      ? findById(this.view.state.doc, this.node.attrs.id)
      : null;
  }
  private canAdd() {
    const live = this.live();
    return !!live && canInsertChildren(this.view.state, live.pos);
  }
  private readonly refreshEmptyActions = () => {
    const disabled = !this.canAdd();
    this.chrome.querySelectorAll("button").forEach((button) => { button.disabled = disabled; });
  };
  private readonly request = (event: Event) => {
    const detail = (event as CustomEvent<PlaylistMediaRequest>).detail;
    if (detail.id !== this.node.attrs.id || !this.canAdd()) return;
    if (detail.action === "upload") this.input.click();
    else void this.pick(detail.action === "replace");
  };
  private readonly activate = (event: Event) => {
    const id = (event as CustomEvent<string>).detail;
    let found = false;
    this.node.forEach((child) => {
      if (child.attrs.id === id) found = true;
    });
    if (found) {
      this.active = id;
      this.signature = "";
      this.paint();
    }
  };
  private paint() {
    const definition = CORE_BLOCKS.find((item) => item.name === "core/playlist")!;
    const attrs = wrapperAttrs(definition, this.node.attrs);
    this.dom.style.cssText = attrs.style ?? "";
    this.dom.id = attrs.id ?? "";
    this.dom.className = `wp-block-playlist npe-playlist ${attrs.class ?? ""}${this.dom.classList.contains("ProseMirror-selectednode") ? " ProseMirror-selectednode" : ""}`;
    const a = this.node.attrs;
    this.dom.dataset.block = "core/playlist";
    for (const key of [
      "showTracklist",
      "showImages",
      "showArtists",
      "showNumbers",
      "showTrackLength",
    ])
      this.dom.dataset[key] = String(a[key] !== false);
    const tracks: Node[] = [];
    this.node.forEach((child) => {
      if (child.type.name === nodeName("core/playlist-track") && child.attrs.src)
        tracks.push(child);
    });
    const selected =
      this.view.state.selection instanceof NodeSelection ? this.view.state.selection.node : null;
    const current =
      tracks.find((track) => track.attrs.id === this.active) ??
      tracks.find((track) => track.attrs.id === selected?.attrs.id) ??
      tracks[0];
    this.active = current?.attrs.id ?? "";
    this.chrome.replaceChildren();
    if (!tracks.length)
      this.chrome.append(
        placeholderBox({
          icon: "playlist",
          title: __("Playlist.Title"),
          media: true,
          hint: __("Playlist.UploadHelp"),
          actions: [
            ...(this.context.media.canUpload
              ? [{ label: __("Gallery.Upload"), primary: true, onClick: () => this.input.click() }]
              : []),
            ...(this.context.media.canPick
              ? [{ label: __("Mediapicker.MediaLibrary"), onClick: () => void this.pick() }]
              : []),
          ],
        }),
      );
    this.refreshEmptyActions();
    const location = findById(this.view.state.doc, this.node.attrs.id);
    const enabled =
      !!location &&
      this.view.editable &&
      this.view.state.selection.from >= location.pos &&
      this.view.state.selection.to <= location.pos + location.node.nodeSize;
    this.player.inert = !enabled;
    const signature = JSON.stringify([current?.attrs, a, enabled]);
    if (signature === this.signature) return;
    this.signature = signature;
    const generation = ++this.generation;
    this.handle?.destroy();
    this.handle = undefined;
    this.player.replaceChildren();
    if (!current) return;
    this.handle = initWaveformPlayer(this.player, {
      src: String(current.attrs.src),
      title: String(current.attrs.title ?? ""),
      artist: String(current.attrs.artist ?? ""),
      image: String(current.attrs.image ?? ""),
      imageAlt: String(current.attrs.imageAlt ?? ""),
      waveformStyle: a.waveformStyle,
      waveformColor: a.waveformColor ?? undefined,
      waveformGradient: a.waveformGradient ?? undefined,
      backgroundColor: a.waveformBackgroundColor ?? undefined,
      backgroundGradient: a.waveformBackgroundGradient ?? undefined,
      showPlayButtonArtwork: a.showPlayButtonArtwork === true,
      labels: { play: __("Playlist.Play"), pause: __("Playlist.Pause"), seek: __("Playlist.Seek") },
      onEnded: () => {
        if (this.destroyed || generation !== this.generation || !this.live() || !enabled) return;
        const next = tracks[(tracks.indexOf(current) + 1) % tracks.length];
        if (next) {
          this.active = next.attrs.id;
          this.paint();
        }
      },
    });
    if (!enabled) this.handle.instance.pause();
  }
  private async pick(replace = false) {
    if (!this.canAdd() || !this.context.media.canPick) return;
    const version = ++this.version;
    try {
      const chosen = await this.context.media.pick({ mime: "audio/", multiple: true });
      if (version === this.version && chosen && this.canAdd())
        playlistMedia(this.node.attrs.id, chosen, replace)(this.view.state, this.view.dispatch);
    } catch (error) {
      if (this.live())
        this.context.announce(error instanceof Error ? error.message : __("Files.UploadFailed"));
    }
  }
  private async upload(files: readonly File[]) {
    if (!this.canAdd() || !this.context.media.canUpload) return;
    const controller = new AbortController();
    this.uploads.add(controller);
    this.chrome.setAttribute("aria-busy", "true");
    try {
      const chosen = [];
      for (const file of files) {
        if (!(
          file.type.startsWith("audio/") ||
          (!file.type &&
            /\.(aac|aif|aiff|flac|m4a|m4b|mp3|oga|ogg|opus|wav|weba)$/i.test(file.name))
        ))
          continue;
        chosen.push(
          await this.context.media.upload(file, undefined, { signal: controller.signal }),
        );
      }
      if (!controller.signal.aborted && this.canAdd())
        playlistMedia(this.node.attrs.id, chosen)(this.view.state, this.view.dispatch);
    } catch (error) {
      if (this.live())
        this.context.announce(error instanceof Error ? error.message : __("Files.UploadFailed"));
    } finally {
      this.uploads.delete(controller);
      if (!this.destroyed) this.chrome.removeAttribute("aria-busy");
    }
  }
}

class PlaylistTrackView implements NodeView {
  readonly dom = el("div", "wp-block-playlist-track");
  private destroyed = false;
  private version = 0;
  private readonly input: HTMLInputElement;
  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly context: ViewContext,
  ) {
    this.dom.contentEditable = "false";
    this.input = fileInput("audio/*", false, (files) => void this.replace(files[0]));
    context.events.addEventListener(PLAYLIST_MEDIA_EVENT, this.request);
    this.paint();
  }
  update(node: Node) {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.paint();
    return true;
  }
  selectNode() {
    this.dom.classList.add("ProseMirror-selectednode");
    this.dom.querySelector("button")?.setAttribute("aria-current", "true");
    this.context.events.dispatchEvent(new CustomEvent(activeEvent, { detail: this.node.attrs.id }));
  }
  deselectNode() {
    this.dom.classList.remove("ProseMirror-selectednode");
    this.dom.querySelector("button")?.setAttribute("aria-current", "false");
  }
  stopEvent() {
    return true;
  }
  ignoreMutation() {
    return true;
  }
  destroy() {
    this.destroyed = true;
    this.version++;
    this.context.events.removeEventListener(PLAYLIST_MEDIA_EVENT, this.request);
  }
  private readonly request = (event: Event) => {
    const detail = (event as CustomEvent<PlaylistMediaRequest>).detail;
    if (detail.id !== this.node.attrs.id || !this.live()) return;
    if (detail.action === "upload") this.input.click();
  };
  private async replace(file?: File) {
    if (!this.live() || !this.context.media.canUpload || !file) return;
    const version = ++this.version;
    try {
      const info = await this.context.media.upload(file);
      if (version === this.version && this.live())
        playlistMedia(this.node.attrs.id, [info])(this.view.state, this.view.dispatch);
    } catch (error) {
      if (this.live())
        this.context.announce(error instanceof Error ? error.message : __("Files.UploadFailed"));
    }
  }
  private live() {
    return !this.destroyed && !this.view.isDestroyed && this.view.editable
      ? findById(this.view.state.doc, this.node.attrs.id)
      : null;
  }
  private field(key: string) {
    const input = el("input", `wp-block-playlist-track__${key}`);
    input.value = String(this.node.attrs[key] ?? "");
    input.maxLength = 4096;
    input.setAttribute(
      "aria-label",
      (key === "title" ? __("Playlist.TrackName") : __("Playlist.Artist")),
    );
    input.disabled = !this.view.editable || !!bindingsOf(this.node)[key];
    input.addEventListener("focus", () => this.select());
    input.addEventListener("input", () => {
      const live = this.live();
      if (live && !bindingsOf(live.node)[key])
        this.view.dispatch(this.view.state.tr.setNodeAttribute(live.pos, key, input.value));
    });
    return input;
  }
  private select() {
    const live = this.live();
    if (live)
      this.view.dispatch(
        this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, live.pos)),
      );
  }
  private paint() {
    const focused =
      document.activeElement instanceof HTMLInputElement &&
      this.dom.contains(document.activeElement)
        ? document.activeElement
        : null;
    if (
      focused &&
      focused.value ===
        this.node.attrs[
          focused.classList.contains("wp-block-playlist-track__title") ? "title" : "artist"
        ]
    )
      return;
    this.dom.replaceChildren(this.input);
    if (!this.node.attrs.src) {
      this.dom.append(
        placeholderBox({
          icon: "audio",
          title: __("Playlist.TrackTitle"),
          hint: __("Playlist.UploadHelp"),
          actions: [
            ...(this.context.media.canUpload
              ? [
                  {
                    label: __("Gallery.Upload"),
                    onClick: () => {
                      if (this.live()) this.input.click();
                    },
                  },
                ]
              : []),
            ...(this.context.media.canPick
              ? [{ label: __("Mediapicker.MediaLibrary"), onClick: () => void this.pickEmpty() }]
              : []),
          ],
        }),
      );
      return;
    }
    const row = el("div", "wp-block-playlist-track__button");
    const select = button({
      label: __("Playlist.SelectTrack"),
      icon: "audio",
      onClick: () => this.select(),
    });
    select.disabled = !this.view.editable;
    row.append(select);
    if (this.node.attrs.image) {
      const image = el("img", "wp-block-playlist-track__image");
      image.src = this.node.attrs.image;
      image.alt = this.node.attrs.imageAlt ?? "";
      row.append(image);
    }
    const text = el("div", "wp-block-playlist-track__content");
    text.append(this.field("title"), this.field("artist"));
    row.append(text);
    row.append(el("span", "wp-block-playlist-track__length", String(this.node.attrs.length ?? "")));
    this.dom.append(row);
    const actions = el("div", "npe-playlist__actions");
    for (const dir of [-1, 1] as const) {
      const move = button({
        label: (dir < 0 ? __("Playlist.MoveUp") : __("Playlist.MoveDown")),
        onClick: () => this.move(dir),
      });
      const live = this.live();
      const parent = live ? this.view.state.doc.resolve(live.pos).parent : null;
      const index = live ? this.view.state.doc.resolve(live.pos).index() : 0;
      move.disabled =
        !live ||
        !canMoveBlock(this.view.state, live.pos) ||
        !parent?.maybeChild(index + dir) ||
        parent.child(index + dir).type !== this.node.type;
      actions.append(move);
    }
    const remove = button({
      label: __("MediaControl.Remove"),
      onClick: () => {
        const live = this.live();
        if (live && canRemoveBlock(this.view.state, live.pos))
          this.view.dispatch(this.view.state.tr.delete(live.pos, live.pos + live.node.nodeSize));
      },
    });
    const live = this.live();
    remove.disabled = !live || !canRemoveBlock(this.view.state, live.pos);
    actions.append(remove);
    this.dom.append(actions);
  }
  private async pickEmpty() {
    if (!this.live() || !this.context.media.canPick) return;
    const version = ++this.version;
    try {
      const chosen = await this.context.media.pick({ mime: "audio/", multiple: false });
      if (version === this.version && this.live() && chosen)
        playlistMedia(this.node.attrs.id, chosen)(this.view.state, this.view.dispatch);
    } catch (error) {
      if (this.live())
        this.context.announce(error instanceof Error ? error.message : __("Files.UploadFailed"));
    }
  }
  private move(dir: -1 | 1) {
    const live = this.live();
    if (!live || !canMoveBlock(this.view.state, live.pos)) return;
    const $pos = this.view.state.doc.resolve(live.pos);
    const adjacent = $pos.parent.maybeChild($pos.index() + dir);
    if (!adjacent || adjacent.type !== this.node.type) return;
    const from = dir < 0 ? live.pos - adjacent.nodeSize : live.pos;
    if (!canMoveBlock(this.view.state, dir < 0 ? from : live.pos + live.node.nodeSize)) return;
    const tr = this.view.state.tr.replaceWith(
      from,
      from + live.node.nodeSize + adjacent.nodeSize,
      dir < 0 ? [live.node, adjacent] : [adjacent, live.node],
    );
    tr.setSelection(NodeSelection.create(tr.doc, dir < 0 ? from : from + adjacent.nodeSize));
    this.view.dispatch(tr);
  }
}

export const playlistView =
  (context: ViewContext): NodeViewConstructor =>
  (node, view) =>
    new PlaylistView(node, view, context);
export const playlistTrackView =
  (context: ViewContext): NodeViewConstructor =>
  (node, view) =>
    new PlaylistTrackView(node, view, context);

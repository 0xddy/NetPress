import { h, render } from "preact";
import { bindingsOf } from "../../bindings/service";
import { AudioUrlButton } from "./AudioUrlButton";
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection, type Command } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { blockTarget } from "../blocks";
import { findById } from "../../serialize/ids";
import { parseInline } from "../../serialize/inline";
import { safeAddress } from "../figure-html";
import type { MediaService } from "../../media/service";
import "./audio.css";
import type { EditorView, NodeView, NodeViewConstructor } from "prosemirror-view";
import { isUploading, uploadInto } from "../files";
import { canRemoveBlock } from "../locks";
import {
  alignMediaView,
  el,
  fileInput,
  inChrome,
  notice,
  placeholderBox,
  selectOnMouseDown,
  uploadingOverlay,
} from "./chrome";
import type { ViewContext } from "./types";

type AudioState = "empty" | "uploading" | "missing" | "ready";

/** 音频节点视图。 */
export class AudioView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement | null;
  private readonly chrome: HTMLElement;
  private readonly input: HTMLInputElement;
  private urlHost: HTMLElement | null = null;
  private node: Node;
  private destroyed = false;
  private selected = false;
  private generation = 0;
  private uploadOriginal: Node | null = null;
  /** 媒体库查过的那个 ID 与结果。 */
  private checked: { id: number; found: boolean } | null = null;

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
  ) {
    this.node = node;
    this.dom = el("figure", "npe-audio np-audio");
    this.chrome = el("div", "npe-audio__body");
    selectOnMouseDown(this.chrome, view, getPos);
    this.chrome.setAttribute("contenteditable", "false");
    this.input = fileInput("audio/*", false, (files) => {
      const pos = this.getPos();
      const file = files[0];
      if (
        pos !== undefined &&
        file &&
        this.writable() &&
        this.context.media.canUpload &&
        blockTarget(this.view.state)?.node.attrs.id === this.node.attrs.id &&
        this.uploadOriginal?.attrs.src === this.node.attrs.src &&
        this.uploadOriginal?.attrs.media === this.node.attrs.media &&
        file.type.startsWith("audio/")
      )
        uploadInto(this.view, pos, file, this.context);
    });
    this.dom.appendChild(this.chrome);
    this.contentDOM = node.inlineContent ? el("figcaption", "npe-caption") : null;
    if (this.contentDOM) {
      this.contentDOM.dataset.placeholder = __("VideoControls.AddCaption");
      this.dom.appendChild(this.contentDOM);
    }
    this.dom.appendChild(this.input);
    this.render();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    const changed = node.attrs !== this.node.attrs && !sameAttrs(node.attrs, this.node.attrs);
    this.node = node;
    if (changed) this.render();
    this.dom.dataset.captionEmpty = String(!node.content.size);
    return true;
  }

  selectNode(): void {
    this.selected = true;
    this.dom.classList.add("ProseMirror-selectednode");
    this.chrome.querySelector("audio")?.removeAttribute("inert");
    // 默认 NodeView 会令有说明的选中外壳可拖动，原生进度滑块因此被浏览器当成拖区块。
    // 区块移动仍由工具栏拖动把手负责，播放器内部只处理媒体控件。
    this.dom.draggable = false;
  }

  deselectNode(): void {
    this.selected = false;
    this.dom.classList.remove("ProseMirror-selectednode");
    this.chrome.querySelector("audio")?.setAttribute("inert", "");
    this.dom.removeAttribute("draggable");
  }

  stopEvent(event: Event): boolean {
    if (event.target === this.input) return true;
    return (
      inChrome(event, this.chrome) &&
      event.target instanceof Element &&
      event.target.closest("button, input, a, audio") !== null
    );
  }

  ignoreMutation(mutation: Parameters<NonNullable<NodeView["ignoreMutation"]>>[0]): boolean {
    return mutation.type !== "selection" && !this.contentDOM?.contains(mutation.target);
  }

  destroy(): void {
    if (this.urlHost) render(null, this.urlHost);
    this.destroyed = true;
  }

  private writable(): boolean {
    const binding = bindingsOf(this.node);
    const pos = this.getPos();
    return (
      pos !== undefined &&
      !this.destroyed &&
      this.view.editable &&
      !binding.src &&
      !binding.media &&
      this.view.state.doc.nodeAt(pos) === this.node
    );
  }

  private state(): AudioState {
    const { src, media } = this.node.attrs;
    if (isUploading(this.node)) return "uploading";
    if (typeof media === "number" && media > 0) {
      if (this.checked?.id === media && !this.checked.found) return "missing";
      if (!src && this.checked?.id !== media) return "ready";
    }
    if (!src && !(typeof media === "number" && media > 0)) return "empty";
    return "ready";
  }

  private render(): void {
    alignMediaView(this.dom, this.node.attrs.align);
    if (this.urlHost) render(null, this.urlHost);
    this.urlHost = null;
    const state = this.state();
    this.dom.dataset.state = state;
    this.dom.dataset.captionEmpty = String(!this.node.content.size);
    this.chrome.replaceChildren();
    switch (state) {
      case "empty":
        this.chrome.appendChild(this.emptyBox());
        break;
      case "uploading":
        this.chrome.appendChild(this.audio());
        this.chrome.appendChild(uploadingOverlay());
        break;
      case "missing":
        this.chrome.appendChild(
          notice({
            tone: "warning",
            text: __("Audio.ThisAudioCouldNotBeFoundItHasBeenDeleted"),
            actions: [
              ...(this.writable() && this.context.media.canPick
                ? [{ label: __("MediaControl.Replace"), onClick: () => void this.pick() }]
                : []),
              ...(this.view.editable &&
              this.getPos() !== undefined &&
              canRemoveBlock(this.view.state, this.getPos()!)
                ? [{ label: __("Image.RemoveBlock"), onClick: () => this.remove() }]
                : []),
            ],
          }),
        );
        break;
      case "ready":
        this.chrome.appendChild(this.audio());
        this.verify();
        break;
    }
  }

  private audio(): HTMLAudioElement {
    const audio = el("audio");
    const { src } = this.node.attrs;
    if (typeof src === "string" && src) audio.setAttribute("src", src);
    audio.setAttribute("controls", "");
    if (!this.selected) audio.setAttribute("inert", "");
    audio.addEventListener("mousedown", (event) => {
      // 原生控件事件会重定向到 audio：只同步区块选择，不取消默认行为或抢走播放器焦点。
      event.stopPropagation();
      if (event.button !== 0) return;
      const pos = this.getPos();
      if (pos === undefined) return;
      const selection = this.view.state.selection;
      if (!(selection instanceof NodeSelection) || selection.from !== pos)
        this.view.dispatch(
          this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos)),
        );
    });
    return audio;
  }

  private emptyBox(): HTMLElement {
    const { media } = this.context;
    const actions = [];
    const bindings = bindingsOf(this.node);
    const writable = this.view.editable && !bindings.src && !bindings.media;
    if (writable && media.canUpload)
      actions.push({
        label: __("Gallery.Upload"),
        primary: true,
        onClick: () => {
          this.uploadOriginal = this.node;
          this.input.click();
        },
      });
    if (writable && media.canPick)
      actions.push({ label: __("Mediapicker.MediaLibrary"), onClick: () => void this.pick() });
    const box = placeholderBox({
      icon: "audio",
      title: __("Audio.Audio"),
      media: true,
      hint: __("Audio.DropAudio"),
      actions,
    });
    if (writable) {
      const row =
        box.querySelector(".npe-ph__actions") ?? box.appendChild(el("div", "npe-ph__actions"));
      this.urlHost = row.appendChild(el("span"));
      render(
        h(AudioUrlButton, {
          onApply: (url: string) => {
            const original = this.node;
            const generation = ++this.generation;
            void applyAudioURL(
              this.view,
              original,
              url,
              this.context.media,
              () => !this.destroyed && generation === this.generation,
            ).catch(() => this.context.announce(__("Service.CouldNotResolveThisURL")));
          },
        }),
        this.urlHost,
      );
    }
    return box;
  }

  /** 有媒体 ID 的音频：查一次媒体库，查不到进「找不到」态；地址为空的顺手补上。 */
  private verify(): void {
    const media = this.node.attrs.media;
    if (typeof media !== "number" || media <= 0 || this.checked?.id === media) return;
    void this.context.media
      .get(media)
      .then((info) => {
        if (this.destroyed || !this.view.editable) return;
        if (this.node.attrs.media !== media) return;
        this.checked = { id: media, found: info !== null && info.mimeType.startsWith("audio/") };
        if (info?.mimeType.startsWith("audio/") && !this.node.attrs.src) {
          this.setAttrs({ src: info.url });
          return;
        }
        this.render();
      })
      .catch(() => {
        if (!this.destroyed) this.context.announce(__("MediaControl.CouldNotOpenThePicker"));
      });
  }

  private async pick(): Promise<void> {
    const original = this.node;
    if (!this.writable() || !this.context.media.canPick) return;
    const generation = ++this.generation;
    let chosen;
    try {
      chosen = await this.context.media.pick({ mime: "audio/" });
    } catch {
      this.context.announce(__("MediaControl.CouldNotOpenThePicker"));
      return;
    }
    const info = chosen?.[0];
    if (
      !info ||
      !info.mimeType.startsWith("audio/") ||
      !safeAddress(info.url) ||
      generation !== this.generation ||
      !this.writable() ||
      blockTarget(this.view.state)?.node.attrs.id !== original.attrs.id ||
      this.destroyed ||
      this.node.attrs.id !== original.attrs.id ||
      this.node.attrs.src !== original.attrs.src ||
      this.node.attrs.media !== original.attrs.media ||
      bindingsOf(this.node).src ||
      bindingsOf(this.node).media
    )
      return;
    this.checked = { id: info.id, found: true };
    audioUpdate(
      original.attrs.id,
      { media: info.id, src: info.url },
      bindingsOf(this.node).caption ? undefined : (info.caption ?? ""),
    )(this.view.state, this.view.dispatch, this.view);
    this.context.announce(sprintf(__("Image.Selected"), info.title || info.fileName));
  }

  private setAttrs(patch: Record<string, unknown>): void {
    const pos = this.getPos();
    if (pos === undefined || !this.view.editable || this.destroyed) return;
    const node = this.view.state.doc.nodeAt(pos);
    if (!node || node !== this.node || Object.keys(patch).some((key) => bindingsOf(node)[key]))
      return;
    this.view.dispatch(
      this.view.state.tr.setNodeMarkup(pos, undefined, { ...node.attrs, ...patch }),
    );
  }

  private remove(): void {
    const pos = this.getPos();
    if (pos === undefined) return;
    const node = this.view.state.doc.nodeAt(pos);
    if (
      !this.view.editable ||
      !node ||
      node !== this.node ||
      !canRemoveBlock(this.view.state, pos)
    )
      return;
    this.view.dispatch(this.view.state.tr.delete(pos, pos + node.nodeSize).scrollIntoView());
    this.context.announce(__("Audio.AudioDeleted"));
    this.view.focus();
  }
}

function sameAttrs(a: Record<string, unknown>, b: Record<string, unknown>): boolean {
  const keys = Object.keys(a);
  if (keys.length !== Object.keys(b).length) return false;
  return keys.every((key) => a[key] === b[key]);
}

/** 工厂（给 nodeViews 表）。 */
export function audioView(context: ViewContext): NodeViewConstructor {
  return (node: Node, view: EditorView, getPos: () => number | undefined) =>
    new AudioView(node, view, getPos, context);
}

/** 音频叶子控件统一重定位并复核当前选区、只读和绑定，异步结果不能写入邻块。 */
export function audioUpdate(
  id: unknown,
  values: Record<string, unknown>,
  caption?: string,
): Command {
  return (state, dispatch, view) => {
    const found = typeof id === "string" ? findById(state.doc, id) : null;
    if (
      !view?.editable ||
      !found ||
      found.node.type.name !== "core_audio" ||
      blockTarget(state)?.node.attrs.id !== id
    )
      return false;
    const binding = bindingsOf(found.node);
    if (
      Object.keys(values).some((name) => binding[name]) ||
      (caption !== undefined && binding.caption)
    )
      return false;
    if (dispatch) {
      const tr = closeHistory(state.tr).setNodeMarkup(found.pos, undefined, {
        ...found.node.attrs,
        ...values,
      });
      if (caption !== undefined)
        tr.replaceWith(
          found.pos + 1,
          found.pos + found.node.nodeSize - 1,
          parseInline(state.schema, caption, found.node),
        );
      if (state.selection instanceof NodeSelection)
        tr.setSelection(NodeSelection.create(tr.doc, found.pos));
      dispatch(tr);
    }
    return true;
  };
}

/** URL 由媒体服务识别嵌入；普通音频地址保留说明并清除媒体 ID。 */
export async function applyAudioURL(
  view: EditorView,
  original: Node,
  url: string,
  media: MediaService,
  alive: () => boolean,
): Promise<void> {
  url = url.trim();
  if (!safeAddress(url)) return;
  const info = media.canUpload ? await media.resolveEmbed(url) : null;
  const id = original.attrs.id;
  const found = typeof id === "string" ? findById(view.state.doc, id) : null;
  if (
    !alive() ||
    !found ||
    found.node.type !== original.type ||
    found.node.attrs.src !== original.attrs.src ||
    found.node.attrs.media !== original.attrs.media ||
    !audioUpdate(id, { src: url, media: null })(view.state, undefined, view)
  )
    return;
  const embed = view.state.schema.nodes.core_embed;
  if (info && embed) {
    if (!canRemoveBlock(view.state, found.pos)) return;
    const $pos = view.state.doc.resolve(found.pos);
    if (!$pos.parent.canReplaceWith($pos.index(), $pos.index() + 1, embed)) return;
    const tr = closeHistory(view.state.tr).replaceWith(
      found.pos,
      found.pos + found.node.nodeSize,
      embed.create({ id, url: info.url, provider: info.provider }),
    );
    tr.setSelection(NodeSelection.create(tr.doc, found.pos));
    view.dispatch(tr);
  } else audioUpdate(id, { src: url, media: null })(view.state, view.dispatch, view);
  view.focus();
}

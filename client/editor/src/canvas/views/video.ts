/**
 * 视频的节点视图（第 7 周）。说明在 figcaption 中就地编辑。
 * 四个状态按属性算出来，不另存：
 * - 空态：没有地址也没有媒体 → 虚线框，「选择视频 / 上传」；
 * - 上传中：地址是 blob: 预览 → 预览 + 「上传中…」遮罩；
 * - 找不到：有媒体 ID 但媒体库查不到 → 提示条 + 更换 / 删除区块；
 * - 正常：原生播放器供作者播放、暂停及拖动进度，说明在播放器外就地编辑。
 *   普通视频使用原生控件；GIF 变体在编辑时也静音循环播放。
 */
import { h, render } from "preact";
import { bindingsOf } from "../../bindings/service";
import { VideoUrlButton } from "./VideoUrlButton";
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView } from "prosemirror-view";
import { isUploading, uploadInto } from "../files";
import { canRemoveBlock } from "../locks";
import { isGifVideo } from "../gif-video";
import {
  el,
  fileInput,
  inChrome,
  notice,
  placeholderBox,
  selectOnMouseDown,
  uploadingOverlay,
} from "./chrome";
import type { ViewContext } from "./types";

type VideoState = "empty" | "uploading" | "missing" | "ready";

/** 视频节点视图。 */
export class VideoView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement | null;
  private readonly chrome: HTMLElement;
  private readonly input: HTMLInputElement;
  private urlHost: HTMLElement | null = null;
  private node: Node;
  private destroyed = false;
  /** 媒体库查过的那个 ID 与结果。 */
  private checked: { id: number; found: boolean } | null = null;

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
    private readonly definition: BlockDefinition = CORE_BLOCKS.find((item) => item.name === "core/video")!,
  ) {
    this.node = node;
    this.dom = el("figure", "npe-video np-video");
    this.chrome = el("div", "npe-video__body");
    selectOnMouseDown(this.chrome, view, getPos);
    this.chrome.setAttribute("contenteditable", "false");
    this.input = fileInput("video/*", false, (files) => {
      const pos = this.getPos();
      const file = files[0];
      if (pos !== undefined && file) uploadInto(this.view, pos, file, this.context);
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
    if (node.type !== this.node.type) return false;
    const changed = node.attrs !== this.node.attrs && !sameAttrs(node.attrs, this.node.attrs);
    this.node = node;
    if (changed) this.render();
    return true;
  }

  selectNode(): void {
    this.dom.classList.add("ProseMirror-selectednode");
    // 默认 NodeView 会令有说明的选中外壳可拖动，原生进度滑块因此被浏览器当成拖区块。
    // 区块移动仍由工具栏拖动把手负责，播放器内部只处理媒体控件。
    this.dom.draggable = false;
  }

  deselectNode(): void {
    this.dom.classList.remove("ProseMirror-selectednode");
    this.dom.removeAttribute("draggable");
  }

  stopEvent(event: Event): boolean {
    if (event.target === this.input) return true;
    return (
      inChrome(event, this.chrome) &&
      event.target instanceof Element &&
      event.target.closest("button, input, a, video") !== null
    );
  }

  ignoreMutation(mutation: Parameters<NonNullable<NodeView["ignoreMutation"]>>[0]): boolean {
    return mutation.type !== "selection" && !this.contentDOM?.contains(mutation.target);
  }

  destroy(): void {
    if (this.urlHost) render(null, this.urlHost);
    this.destroyed = true;
  }

  private state(): VideoState {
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
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    const selected = this.dom.classList.contains("ProseMirror-selectednode");
    this.dom.className = `npe-video np-video ${attrs.class ?? ""}${selected ? " ProseMirror-selectednode" : ""}`;
    this.dom.style.cssText = attrs.style ?? "";
    this.dom.id = attrs.id ?? "";
    this.dom.dataset.block = this.definition.name;
    if (this.urlHost) render(null, this.urlHost);
    this.urlHost = null;
    const state = this.state();
    this.dom.dataset.state = state;
    this.chrome.replaceChildren();
    switch (state) {
      case "empty":
        this.chrome.appendChild(this.emptyBox());
        break;
      case "uploading":
        this.chrome.appendChild(this.video());
        this.chrome.appendChild(uploadingOverlay());
        break;
      case "missing":
        this.chrome.appendChild(
          notice({
            tone: "warning",
            text: __("Video.ThisVideoCouldNotBeFoundItHasBeenDeleted"),
            actions: [
              { label: __("MediaControl.Replace"), onClick: () => void this.pick() },
              ...(this.getPos() !== undefined && canRemoveBlock(this.view.state, this.getPos()!)
                ? [{ label: __("Image.RemoveBlock"), onClick: () => this.remove() }]
                : []),
            ],
          }),
        );
        break;
      case "ready":
        this.chrome.appendChild(this.video());
        this.verify();
        break;
    }
  }

  private video(): HTMLVideoElement {
    const video = el("video");
    const { src, poster, width, height } = this.node.attrs;
    if (typeof src === "string" && src) video.setAttribute("src", src);
    if (typeof poster === "string" && poster) video.setAttribute("poster", poster);
    if (this.node.attrs.controls !== false) video.setAttribute("controls", "");
    if (Number.isSafeInteger(width) && width > 0 && Number.isSafeInteger(height) && height > 0) {
      video.width = width;
      video.height = height;
      video.style.aspectRatio = `${width} / ${height}`;
    }
    if (isGifVideo(this.node.attrs)) {
      video.autoplay = true;
      video.loop = true;
      video.defaultMuted = true;
      video.muted = true;
      video.playsInline = true;
    }
    video.addEventListener("mousedown", (event) => {
      // 原生控件事件会重定向到 video：只同步区块选择，不取消默认行为或抢走播放器焦点。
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
    return video;
  }

  private emptyBox(): HTMLElement {
    const { media } = this.context;
    const actions = [];
    const bindings = bindingsOf(this.node);
    const writable = !bindings.src && !bindings.media;
    if (writable && media.canUpload)
      actions.push({
        label: __("Gallery.Upload"),
        primary: true,
        onClick: () => this.input.click(),
      });
    if (writable && media.canPick)
      actions.push({ label: __("Mediapicker.MediaLibrary"), onClick: () => void this.pick() });
    const box = placeholderBox({
      icon: "video",
      title: __("Video.Video"),
      media: true,
      hint: __("Video.DropVideo"),
      actions,
    });
    if (writable) {
      const row =
        box.querySelector(".npe-ph__actions") ?? box.appendChild(el("div", "npe-ph__actions"));
      this.urlHost = row.appendChild(el("span"));
      render(
        h(VideoUrlButton, {
          onApply: (url: string) => {
            this.setAttrs({ src: url, media: null });
            this.view.focus();
          },
        }),
        this.urlHost,
      );
    }
    return box;
  }

  /** 有媒体 ID 的视频：查一次媒体库，查不到进「找不到」态；地址为空的顺手补上。 */
  private verify(): void {
    const media = this.node.attrs.media;
    if (typeof media !== "number" || media <= 0 || this.checked?.id === media) return;
    void this.context.media.get(media).then((info) => {
      if (this.destroyed) return;
      if (this.node.attrs.media !== media) return;
      this.checked = { id: media, found: info !== null };
      if (info && !this.node.attrs.src) this.setAttrs({ src: info.animatedVideoUrl ?? info.url });
      if (!info) this.render();
    });
  }

  private async pick(): Promise<void> {
    const original = this.node;
    const chosen = await this.context.media.pick({ mime: "video/" });
    const info = chosen?.[0];
    if (
      !info ||
      this.destroyed ||
      this.node.attrs.id !== original.attrs.id ||
      this.node.attrs.src !== original.attrs.src ||
      this.node.attrs.media !== original.attrs.media ||
      bindingsOf(this.node).src ||
      bindingsOf(this.node).media
    )
      return;
    this.checked = { id: info.id, found: true };
    this.setAttrs({ media: info.id, src: info.url });
    this.context.announce(sprintf(__("Image.Selected"), info.title || info.fileName));
  }

  private setAttrs(patch: Record<string, unknown>): void {
    const pos = this.getPos();
    if (pos === undefined) return;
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
    if (!node || node !== this.node || !canRemoveBlock(this.view.state, pos)) return;
    this.view.dispatch(this.view.state.tr.delete(pos, pos + node.nodeSize).scrollIntoView());
    this.context.announce(__("Video.VideoDeleted"));
    this.view.focus();
  }
}

function sameAttrs(a: Record<string, unknown>, b: Record<string, unknown>): boolean {
  const keys = Object.keys(a);
  if (keys.length !== Object.keys(b).length) return false;
  return keys.every((key) => a[key] === b[key]);
}

/** 工厂（给 nodeViews 表）。 */
export function videoView(context: ViewContext, definition?: BlockDefinition) {
  return (node: Node, view: EditorView, getPos: () => number | undefined) =>
    new VideoView(node, view, getPos, context, definition);
}

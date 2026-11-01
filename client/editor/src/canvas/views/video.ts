/**
 * 视频的节点视图（第 7 周）。原子区块，没有 contentDOM（视频没有说明属性）。
 * 四个状态按属性算出来，不另存：
 * - 空态：没有地址也没有媒体 → 虚线框，「选择视频 / 上传」；
 * - 上传中：地址是 blob: 预览 → 预览 + 「上传中…」遮罩；
 * - 找不到：有媒体 ID 但媒体库查不到 → 提示条 + 更换 / 删除区块；
 * - 正常：一帧静止的预览（preload=metadata，不带 controls、不自动播放、不接鼠标），中间盖一个播放三角。
 *   画布里不放视频：点一下就是选中这一块，播放是前台的事。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { EditorView, NodeView } from "prosemirror-view";
import { isUploading, uploadInto } from "../files";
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
  private readonly chrome: HTMLElement;
  private readonly input: HTMLInputElement;
  private node: Node;
  private destroyed = false;
  /** 媒体库查过的那个 ID 与结果。 */
  private checked: { id: number; found: boolean } | null = null;

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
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

  stopEvent(event: Event): boolean {
    if (event.target === this.input) return true;
    return (
      inChrome(event, this.chrome) &&
      event.target instanceof Element &&
      event.target.closest("button, input, a") !== null
    );
  }

  ignoreMutation(): boolean {
    // 原子节点：外壳全是自己画的，ProseMirror 不用管
    return true;
  }

  destroy(): void {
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
              { label: __("Image.RemoveBlock"), onClick: () => this.remove() },
            ],
          }),
        );
        break;
      case "ready":
        this.chrome.appendChild(this.video());
        this.chrome.appendChild(playBadge());
        this.verify();
        break;
    }
  }

  private video(): HTMLVideoElement {
    const video = el("video");
    const { src, poster } = this.node.attrs;
    if (typeof src === "string" && src) video.setAttribute("src", src);
    if (typeof poster === "string" && poster) video.setAttribute("poster", poster);
    video.setAttribute("preload", "metadata");
    // 画布里只要一帧：静音、不自动播、不接鼠标（点一下落到区块上）
    video.setAttribute("muted", "");
    video.setAttribute("playsinline", "");
    return video;
  }

  private emptyBox(): HTMLElement {
    const { media } = this.context;
    const actions = [];
    if (media.canPick)
      actions.push({
        label: __("Video.SelectVideo"),
        primary: true,
        onClick: () => void this.pick(),
      });
    if (media.canUpload)
      actions.push({ label: __("Gallery.Upload"), onClick: () => this.input.click() });
    let hint = __("Video.MP4WebMYouCanAlsoDragAndDropAVideo");
    if (actions.length === 0) hint = __("Video.EnterTheVideoURLInTheInspectorOnTheRight");
    else if (!media.canUpload) hint = __("Video.ChooseAVideoFromTheMediaLibrary");
    return placeholderBox({ icon: "video", title: __("Video.Video"), hint, actions });
  }

  /** 有媒体 ID 的视频：查一次媒体库，查不到进「找不到」态；地址为空的顺手补上。 */
  private verify(): void {
    const media = this.node.attrs.media;
    if (typeof media !== "number" || media <= 0 || this.checked?.id === media) return;
    void this.context.media.get(media).then((info) => {
      if (this.destroyed) return;
      if (this.node.attrs.media !== media) return;
      this.checked = { id: media, found: info !== null };
      if (info && !this.node.attrs.src) {
        this.setAttrs({ src: info.url });
        return;
      }
      this.render();
    });
  }

  private async pick(): Promise<void> {
    const chosen = await this.context.media.pick({ mime: "video/" });
    const info = chosen?.[0];
    if (!info || this.destroyed) return;
    this.checked = { id: info.id, found: true };
    this.setAttrs({ media: info.id, src: info.url });
    this.context.announce(sprintf(__("Image.Selected"), info.title || info.fileName));
  }

  private setAttrs(patch: Record<string, unknown>): void {
    const pos = this.getPos();
    if (pos === undefined) return;
    const node = this.view.state.doc.nodeAt(pos);
    if (!node) return;
    this.view.dispatch(
      this.view.state.tr.setNodeMarkup(pos, undefined, { ...node.attrs, ...patch }),
    );
  }

  private remove(): void {
    const pos = this.getPos();
    if (pos === undefined) return;
    const node = this.view.state.doc.nodeAt(pos);
    if (!node) return;
    this.view.dispatch(this.view.state.tr.delete(pos, pos + node.nodeSize).scrollIntoView());
    this.context.announce(__("Video.VideoDeleted"));
    this.view.focus();
  }
}

/** 中间的播放三角（纯装饰，三角形是 CSS 画的）。 */
function playBadge(): HTMLElement {
  const badge = el("span", "npe-video__play");
  badge.setAttribute("aria-hidden", "true");
  badge.appendChild(el("span", "npe-video__play-tri"));
  return badge;
}

function sameAttrs(a: Record<string, unknown>, b: Record<string, unknown>): boolean {
  const keys = Object.keys(a);
  if (keys.length !== Object.keys(b).length) return false;
  return keys.every((key) => a[key] === b[key]);
}

/** 工厂（给 nodeViews 表）。 */
export function videoView(context: ViewContext) {
  return (node: Node, view: EditorView, getPos: () => number | undefined) =>
    new VideoView(node, view, getPos, context);
}

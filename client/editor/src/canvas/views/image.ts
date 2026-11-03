/**
 * 图片的节点视图（E1 / E3 + 第 7 周补的空态与上传态）。四个状态按属性算出来，不另存：
 * - 空态：没有地址也没有媒体 → 虚线框，「选择图片 / 上传」，提示能拖能粘贴；
 * - 上传中：地址是 blob: 预览 → 预览图 + 「上传中…」遮罩；
 * - 找不到：有媒体 ID 但媒体库查不到 → 提示条「图片找不到了，媒体库里已经删除。」+ 更换 / 删除区块；
 * - 正常：图 + 说明（figcaption 就地编辑，是节点内容）；有链接时右上角一个链接角标。
 * 其他节点视图（图集 / 视频 / 嵌入）按这个文件的结构写：dom / chrome / contentDOM 三段，stopEvent 与 ignoreMutation 一样。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { EditorView, NodeView } from "prosemirror-view";
import { iconSvg } from "../../ui/icon";
import { imageAttrsFrom } from "../../media/service";
import { duotonePaletteChanged, imageDuotone } from "./image-duotone";
import { setBlockMarkup } from "../blocks";
import { isUploading, uploadInto } from "../files";
import {
  button,
  el,
  fileInput,
  inChrome,
  notice,
  placeholderBox,
  selectOnMouseDown,
  uploadingOverlay,
} from "./chrome";
import { imageSource } from "../../schema/schema";
import { imageAspectRatio } from "../../schema/dimensions";
import { bindingsOf } from "../../bindings/service";
import type { ViewContext } from "./types";

type ImageState = "empty" | "uploading" | "missing" | "ready";

/** 图片节点视图。 */
export class ImageView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement;
  private readonly chrome: HTMLElement;
  private node: Node;
  private destroyed = false;
  /** 媒体库查过的那个 ID 与结果（undefined = 还没查 / 在查）。 */
  private checked: { id: number; found: boolean } | null = null;
  private readonly input: HTMLInputElement;

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
  ) {
    this.node = node;
    this.dom = el("figure", "npe-image np-image");
    this.chrome = el("div", "npe-image__body");
    this.chrome.setAttribute("contenteditable", "false");
    selectOnMouseDown(this.chrome, view, getPos);
    this.contentDOM = el("figcaption", "npe-caption");
    this.input = fileInput("image/*", false, (files) => {
      const pos = this.getPos();
      const file = files[0];
      if (pos !== undefined && file && this.canReplace())
        uploadInto(this.view, pos, file, this.context);
    });
    this.dom.appendChild(this.chrome);
    this.dom.appendChild(this.contentDOM);
    this.dom.appendChild(this.input);
    this.context.events.addEventListener(duotonePaletteChanged, this.refreshDuotone);
    this.updateCaption();
    this.render();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type) return false;
    const changed = node.attrs !== this.node.attrs && !sameAttrs(node.attrs, this.node.attrs);
    this.node = node;
    this.updateCaption();
    if (changed) this.render();
    return true;
  }

  stopEvent(event: Event): boolean {
    // 外壳里的按钮与文件框自己处理；图本身交给 ProseMirror（点一下选中、能拖）
    if (event.target === this.input) return true;
    return (
      inChrome(event, this.chrome) &&
      event.target instanceof Element &&
      event.target.closest("button, input, a") !== null
    );
  }

  ignoreMutation(mutation: { type: string; target: globalThis.Node }): boolean {
    if (mutation.type === "selection") return false;
    if (mutation.type === "attributes" && mutation.target === this.contentDOM) return true;
    return !this.contentDOM.contains(mutation.target);
  }

  destroy(): void {
    this.destroyed = true;
    this.context.events.removeEventListener(duotonePaletteChanged, this.refreshDuotone);
  }

  private state(): ImageState {
    const { media } = this.node.attrs;
    const src = imageSource(this.node.attrs);
    if (isUploading(this.node)) return "uploading";
    if (typeof media === "number" && media > 0) {
      if (this.checked?.id === media && !this.checked.found) return "missing";
      if (!src && this.checked?.id !== media) return "ready";
    }
    if (!src && !(typeof media === "number" && media > 0)) return "empty";
    return "ready";
  }

  private updateCaption(): void {
    this.dom.dataset.captionEmpty = String(
      !this.node.content.size && !bindingsOf(this.node).caption,
    );
  }

  private render(): void {
    const state = this.state();
    this.dom.dataset.state = state;

    this.contentDOM.hidden = this.node.attrs.isDecorative === true;
    if (this.node.attrs.isDecorative === true) this.contentDOM.contentEditable = "false";
    else this.contentDOM.removeAttribute("contenteditable");
    this.dom.dataset.align = alignOf(this.node.attrs.align);
    this.chrome.replaceChildren();
    switch (state) {
      case "empty":
        this.chrome.appendChild(this.emptyBox());
        break;
      case "uploading": {
        this.chrome.appendChild(this.image());
        this.chrome.appendChild(uploadingOverlay());
        break;
      }
      case "missing":
        this.chrome.appendChild(
          notice({
            tone: "warning",
            text: __("Image.ImageNotFoundItHasBeenDeletedFromTheMedia"),
            actions: [
              { label: __("MediaControl.Replace"), onClick: () => void this.pick() },
              { label: __("Image.RemoveBlock"), onClick: () => this.remove() },
            ],
          }),
        );
        break;
      case "ready": {
        this.chrome.appendChild(this.image());
        if (
          this.node.attrs.isDecorative !== true &&
          typeof this.node.attrs.link === "string" &&
          this.node.attrs.link
        ) {
          const badge = el("span", "npe-image__link");
          badge.title = this.node.attrs.link;
          badge.appendChild(iconSvg("link", 14));
          this.chrome.appendChild(badge);
        }
        this.verify();
        break;
      }
    }
  }

  private readonly refreshDuotone = () => {
    if (!this.node.attrs.duotonePreset) return;
    const img = this.chrome.querySelector("img");
    if (img) {
      this.chrome.querySelector("svg.npe-image__duotone")?.remove();
      img.style.removeProperty("filter");
      this.applyDuotone(img);
    }
  };

  private applyDuotone(img: HTMLImageElement): void {
    const svg = imageDuotone(img, this.node.attrs, this.context.events);
    if (svg) {
      svg.classList.add("npe-image__duotone");
      this.chrome.appendChild(svg);
    }
  }

  private image(): HTMLImageElement {
    const img = el("img");
    const { alt } = this.node.attrs;
    const src = imageSource(this.node.attrs);
    if (src) img.src = src;
    const ratio = imageAspectRatio(this.node.attrs.aspectRatio);
    if (ratio) img.style.aspectRatio = ratio;
    img.alt = this.node.attrs.isDecorative === true ? "" : typeof alt === "string" ? alt : "";
    if (this.node.attrs.isDecorative === true) img.setAttribute("role", "none");
    if (typeof this.node.attrs.title === "string") img.title = this.node.attrs.title;
    img.draggable = false;
    this.applyDuotone(img);
    // 地址失效（媒体文件被删、外链挂了）：按找不到处理
    img.addEventListener("error", () => {
      if (this.destroyed || isUploading(this.node)) return;
      const media = this.node.attrs.media;
      if (typeof media === "number" && media > 0 && this.checked?.id !== media) return;
      this.dom.dataset.broken = "";
    });
    return img;
  }

  private emptyBox(): HTMLElement {
    const { media } = this.context;
    const actions = [];
    if (media.canPick)
      actions.push({
        label: __("Gallery.SelectImage"),
        primary: true,
        onClick: () => void this.pick(),
      });
    if (media.canUpload)
      actions.push({ label: __("Gallery.Upload"), onClick: () => this.input.click() });
    let hint = __("Image.YouCanAlsoDragAndDropAnImageHereOr");
    if (actions.length === 0) hint = __("Image.EnterTheImageURLInTheInspectorOnTheRight");
    else if (!media.canUpload) hint = __("Image.ChooseAnImageFromTheMediaLibrary");
    return placeholderBox({ icon: "media", title: __("Image.Image"), hint, actions });
  }

  /** 有媒体 ID 的图：查一次媒体库，查不到就进「找不到」态；地址为空的顺手补上。 */
  private verify(): void {
    const media = this.node.attrs.media;
    if (typeof media !== "number" || media <= 0 || this.checked?.id === media) return;
    void this.context.media.get(media).then((info) => {
      if (this.destroyed) return;
      const current = this.node.attrs.media;
      if (current !== media) return;
      this.checked = { id: media, found: info !== null };
      if (info && !imageSource(this.node.attrs)) {
        this.setAttrs({ src: info.url, width: info.width ?? null, height: info.height ?? null });
        return;
      }
      this.render();
    });
  }

  /** 选择器返回时再次检查绑定，避免异步替换覆盖绑定原文。 */
  private canReplace(): boolean {
    const bindings = bindingsOf(this.node);
    return this.view.editable && !bindings.src && !bindings.media;
  }

  private async pick(): Promise<void> {
    if (!this.canReplace()) return;
    const chosen = await this.context.media.pick({ mime: "image/" });
    const info = chosen?.[0];
    if (!info || this.destroyed || !this.canReplace()) return;
    this.checked = { id: info.id, found: true };
    // 媒体窗口「附件显示设置」选的尺寸 / 对齐 / 链接到一起写进属性
    this.setAttrs({
      ...imageAttrsFrom(info),
      alt: this.node.attrs.isDecorative === true ? "" : this.node.attrs.alt || info.alt,
      ...(this.node.attrs.isDecorative === true ? { link: "" } : {}),
    });
    this.context.announce(sprintf(__("Image.Selected"), info.title || info.fileName));
  }

  private setAttrs(patch: Record<string, unknown>): void {
    const pos = this.getPos();
    if (pos === undefined) return;
    const node = this.view.state.doc.nodeAt(pos);
    if (!node) return;
    this.view.dispatch(setBlockMarkup(this.view.state.tr, pos, { ...node.attrs, ...patch }));
  }

  private remove(): void {
    const pos = this.getPos();
    if (pos === undefined) return;
    const node = this.view.state.doc.nodeAt(pos);
    if (!node) return;
    this.view.dispatch(this.view.state.tr.delete(pos, pos + node.nodeSize).scrollIntoView());
    this.context.announce(__("Image.ImageDeleted"));
    this.view.focus();
  }
}

function alignOf(value: unknown): string {
  return typeof value === "string" && value ? value : "none";
}

function sameAttrs(a: Record<string, unknown>, b: Record<string, unknown>): boolean {
  const keys = Object.keys(a);
  if (keys.length !== Object.keys(b).length) return false;
  return keys.every((key) => a[key] === b[key]);
}

/** 工厂（给 nodeViews 表）。 */
export function imageView(context: ViewContext) {
  return (node: Node, view: EditorView, getPos: () => number | undefined) =>
    new ImageView(node, view, getPos, context);
}

export { button };

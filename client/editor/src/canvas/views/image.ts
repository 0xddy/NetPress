/**
 * 图片的节点视图（E1 / E3 + 第 7 周补的空态与上传态）。四个状态按属性算出来，不另存：
 * - 空态：没有地址也没有媒体 → 虚线框，「选择图片 / 上传」，提示能拖能粘贴；
 * - 上传中：地址是 blob: 预览 → 预览图 + 「上传中…」遮罩；
 * - 找不到：有媒体 ID 但媒体库查不到 → 提示条「图片找不到了，媒体库里已经删除。」+ 更换 / 删除区块；
 * - 正常：图 + 说明（figcaption 就地编辑，是节点内容）；链接只在画布中预览。
 * 其他节点视图（图集 / 视频 / 嵌入）按这个文件的结构写：dom / chrome / contentDOM 三段，stopEvent 与 ignoreMutation 一样。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { EditorView, NodeView } from "prosemirror-view";
import { replaceImage } from "../image-replace";
import { focalPreviewEvent, type FocalPreview } from "../focal-point";
import { duotonePaletteChanged, imageDuotone } from "./image-duotone";
import { setBlockMarkup } from "../blocks";
import { isUploading, uploadInto } from "../files";
import {
  button,
  el,
  fileInput,
  inChrome,
  notice,
  selectOnMouseDown,
  uploadingOverlay,
} from "./chrome";
import { imageSource } from "../../schema/schema";
import { focalPosition, imageDimension, imageDimensionStyle, imageFocalPosition, type FocalPoint } from "../../schema/dimensions";
import { imageEffects } from "../../schema/image-effects";
import { imageAnchor } from "../../schema/image-link";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { bindingsOf } from "../../bindings/service";
import type { ViewContext } from "./types";
import { imagePlaceholder, imageEmptyCard } from "./image-placeholder";
import { attachImageResize } from "./image-resize";
import { blockEditingMode, type BlockEditingMode } from "../editing-mode";
import { finiteBlocked } from "../finite";
import type { MediaInfo } from "../../media/service";

type ImageState = "empty" | "uploading" | "missing" | "ready";

/** 载入已有媒体时补齐的地址属于画布初始状态。 */
export const imageSourceProjection = "netpress:image-source-projection";

/** 图片节点视图。 */
export class ImageView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement;
  private readonly chrome: HTMLElement;
  private node: Node;
  private wrapperClasses: string[] = [];
  private destroyed = false;
  private readonly emptySizeObserver?: ResizeObserver;
  private emptyUploadTarget: { id: string; signature: string } | undefined;
  /** 媒体库查过的那个 ID 与结果（undefined = 还没查 / 在查）。 */
  private checked: { id: number; found: boolean; info: MediaInfo | null } | null = null;
  private readonly input: HTMLInputElement;
  private stopResize: (() => void) | undefined;
  private focalPreview: FocalPoint | null = null;
  private mode: BlockEditingMode = "default";
  private currentMode(): BlockEditingMode {
    const pos = this.getPos();
    return pos === undefined ? "disabled" : blockEditingMode(this.view.state, pos);
  }

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
    private readonly definition?: BlockDefinition,
  ) {
    this.node = node;
    this.dom = el("figure", "npe-image np-image");
    this.chrome = el("div", "npe-image__body");
    this.chrome.setAttribute("contenteditable", "false");
    selectOnMouseDown(this.chrome, view, getPos);
    this.contentDOM = el("figcaption", "npe-caption");
    this.contentDOM.dataset.placeholder = __("VideoControls.AddCaption");
    this.input = fileInput("image/*", false, (files) => {
      const pos = this.getPos();
      const file = files[0];
      const expected = this.emptyUploadTarget;
      this.emptyUploadTarget = undefined;
      if (
        expected &&
        (this.destroyed ||
          this.node.attrs.id !== expected.id ||
          JSON.stringify(bindingsOf(this.node)) !== expected.signature ||
          imageSource(this.node.attrs) ||
          this.node.attrs.media)
      )
        return;
      if (expected && file) {
        void this.uploadEmpty(file, expected);
        return;
      }
      if (pos !== undefined && file && this.canReplace())
        uploadInto(this.view, pos, file, this.context);
    });
    this.dom.appendChild(this.chrome);
    this.dom.appendChild(this.contentDOM);
    this.dom.appendChild(this.input);
    this.context.events.addEventListener(duotonePaletteChanged, this.refreshDuotone);
    this.context.events.addEventListener(focalPreviewEvent, this.previewFocalPoint);
    this.updateCaption();
    this.render();
    if (typeof ResizeObserver !== "undefined") {
      this.emptySizeObserver = new ResizeObserver(() => this.resizeEmpty());
      this.emptySizeObserver.observe(this.chrome);
    }
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type) return false;
    const changed = node.attrs !== this.node.attrs && !sameAttrs(node.attrs, this.node.attrs) || this.currentMode() !== this.mode;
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
    this.stopResize?.();
    this.destroyed = true;
    this.emptySizeObserver?.disconnect();
    this.context.events.removeEventListener(duotonePaletteChanged, this.refreshDuotone);
    this.context.events.removeEventListener(focalPreviewEvent, this.previewFocalPoint);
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
    this.mode = this.currentMode();
    const width = imageDimension(this.node.attrs.width);
    if (this.definition) {
      const wrapper = wrapperAttrs(this.definition, this.node.attrs);
      this.dom.classList.remove(...this.wrapperClasses);
      this.wrapperClasses = wrapper.class?.split(/\s+/).filter((name) => name && name !== "npe-image" && name !== "np-image") ?? [];
      if (width || imageDimension(this.node.attrs.height)) this.wrapperClasses.push("is-resized");
      this.dom.classList.add(...this.wrapperClasses);
      if (wrapper.id) this.dom.id = wrapper.id;
      else this.dom.removeAttribute("id");
      if (wrapper.style) this.dom.style.cssText = wrapper.style;
      else this.dom.removeAttribute("style");
    }
    this.stopResize?.();
    this.stopResize = undefined;
    const state = this.state();
    this.dom.dataset.state = state;
    const pixels = width && width !== "auto" ? Number.parseFloat(width) : null;
    this.chrome.style.width = state === "empty" ? (width ?? "") : "";
    this.chrome.style.maxWidth = state === "empty" ? "100%" : "";
    const compact = state === "empty" && pixels !== null && pixels < 160;
    this.dom.toggleAttribute("data-empty-compact", compact);
    this.dom.dataset.emptySize = compact
      ? "small"
      : pixels !== null && pixels < 480
        ? "medium"
        : "large";

    this.contentDOM.hidden = this.node.attrs.isDecorative === true;
    if (this.node.attrs.isDecorative === true) this.contentDOM.contentEditable = "false";
    else this.contentDOM.removeAttribute("contenteditable");
    this.dom.dataset.align = alignOf(this.node.attrs.align);
    this.chrome.replaceChildren();
    switch (state) {
      case "empty":
        this.chrome.appendChild(
          compact
            ? imagePlaceholder(this.node.attrs.width, this.node.attrs.height)
            : this.emptyBox(),
        );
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
        const img = this.image();
        const href = imageAnchor(this.node.attrs)?.href;
        if (href) {
          const preview = el("a");
          preview.href = href;
          preview.tabIndex = -1;
          preview.setAttribute("aria-disabled", "true");
          preview.addEventListener("click", (event) => event.preventDefault());
          preview.appendChild(img);
          this.chrome.appendChild(preview);
        } else this.chrome.appendChild(img);
        this.stopResize = attachImageResize(this.view, this.node, this.chrome, img);
        this.verify();
        break;
      }
    }
  }

  private readonly refreshDuotone = () => {
    const img = this.chrome.querySelector("img");
    if (img) this.applyDuotone(img);
  };

  private readonly previewFocalPoint = (event: Event) => {
    const preview = (event as CustomEvent<FocalPreview>).detail;
    if (!preview || preview.id !== this.node.attrs.id) return;
    this.focalPreview = preview.point;
    const image = this.chrome.querySelector("img");
    if (!image) return;
    const { scale, focalPoint } = this.node.attrs;
    image.style.objectPosition = scale === "cover" || scale === "contain"
      ? (this.focalPreview ? focalPosition(this.focalPreview) : imageFocalPosition(focalPoint) ?? "")
      : "";
  };

  private applyDuotone(img: HTMLImageElement): void {
    const svg = imageDuotone(img, "core/image", this.node.attrs, this.context.events, this.chrome);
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
    const effects = imageEffects(this.node.attrs, this.definition);
    if (effects.className) img.className = effects.className;
    const dimensions = [effects.style, imageDimensionStyle(this.node.attrs)].filter(Boolean).join(";");
    if (dimensions) img.style.cssText = dimensions;
    if (this.focalPreview && (this.node.attrs.scale === "cover" || this.node.attrs.scale === "contain"))
      img.style.objectPosition = focalPosition(this.focalPreview);
    // 同服务端图片：HTML 尺寸以作者整数像素优先，其余回退到媒体档位。
    // 负宽高被 CSSOM 忽略时仍保留固有尺寸，不把回退写进作者属性。
    const item =
      this.checked && this.checked.id === this.node.attrs.media ? this.checked.info : null;
    const variant =
      this.node.attrs.size !== "full" && typeof this.node.attrs.size === "string"
        ? item?.variants?.[this.node.attrs.size]
        : undefined;
    for (const axis of ["width", "height"] as const) {
      const pixels = /^(\d+)px$/i.exec(imageDimension(this.node.attrs[axis]) ?? "");
      const authored = pixels ? Number(pixels[1]) : null;
      const size =
        authored !== null && Number.isSafeInteger(authored) && authored <= 2_147_483_647
          ? authored
          : (variant?.[axis] ?? item?.[axis]);
      if (size != null && Number.isSafeInteger(size) && size >= 0 && size <= 2_147_483_647)
        img.setAttribute(axis, String(size));
    }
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
    return imageEmptyCard({
      height: this.node.attrs.height,
      pick:
        this.view.editable && this.context.media.canPick ? () => void this.pick(true) : undefined,
      upload:
        this.view.editable && this.context.media.canUpload
          ? () => {
              this.emptyUploadTarget = {
                id: String(this.node.attrs.id),
                signature: JSON.stringify(bindingsOf(this.node)),
              };
              this.input.click();
            }
          : undefined,
      url: !this.view.editable
        ? undefined
        : (value) => {
            if (this.destroyed) return false;
            const pos = this.getPos(),
              id = pos === undefined ? undefined : this.view.state.doc.nodeAt(pos)?.attrs.id;
            return (
              typeof id === "string" &&
              this.view.editable &&
              replaceImage(id, {
                kind: "url",
                url: value,
                size: this.context.media.defaultImageSize ?? "large",
              })(this.view.state, this.view.dispatch)
            );
          },
    });
  }

  private resizeEmpty(): void {
    if (this.destroyed || this.state() !== "empty") return;
    const width = this.chrome.getBoundingClientRect().width;
    if (!width) return;
    const compact = width < 160;
    this.dom.dataset.emptySize = compact ? "small" : width < 480 ? "medium" : "large";
    if (compact === this.dom.hasAttribute("data-empty-compact")) return;
    this.dom.toggleAttribute("data-empty-compact", compact);
    this.chrome.replaceChildren(
      compact ? imagePlaceholder(width, this.node.attrs.height) : this.emptyBox(),
    );
  }

  /** 有媒体 ID 的图：查一次媒体库，查不到就进「找不到」态；地址为空的顺手补上。 */
  private verify(): void {
    const media = this.node.attrs.media;
    if (typeof media !== "number" || media <= 0 || this.checked?.id === media) return;
    void this.context.media.get(media).then((info) => {
      if (this.destroyed) return;
      const current = this.node.attrs.media;
      if (current !== media) return;
      this.checked = { id: media, found: info !== null, info };
      if (info && !imageSource(this.node.attrs) && !bindingsOf(this.node).src) {
        const variant =
          typeof this.node.attrs.size === "string"
            ? info.variants?.[this.node.attrs.size]
            : undefined;
        this.setAttrs({ src: variant?.url ?? info.url });
        return;
      }
      this.render();
    });
  }

  /** 选择器返回时再次检查绑定，避免异步替换覆盖绑定原文。 */
  private canReplace(): boolean {
    const bindings = bindingsOf(this.node);
    const pos = this.getPos();
    return pos !== undefined && this.view.editable && !finiteBlocked(this.view.state, pos) && !bindings.src && !bindings.media;
  }

  private async pick(emptyOnly = false): Promise<void> {
    if (!this.canReplace()) return;
    const id = String(this.node.attrs.id),
      signature = JSON.stringify(bindingsOf(this.node));
    try {
      const chosen = await this.context.media.pick({ mime: "image/" });
      const info = chosen?.[0];
      if (
        !info ||
        this.destroyed ||
        !this.canReplace() ||
        this.node.attrs.id !== id ||
        JSON.stringify(bindingsOf(this.node)) !== signature ||
        (emptyOnly && (imageSource(this.node.attrs) || this.node.attrs.media))
      )
        return;
      const command = replaceImage(id, { kind: "media", item: info });
      if (!command(this.view.state)) return;
      this.checked = { id: info.id, found: true, info };
      command(this.view.state, this.view.dispatch);
      this.context.announce(sprintf(__("Image.Selected"), info.title || info.fileName));
    } catch (reason) {
      if (!this.destroyed)
        this.context.announce(reason instanceof Error ? reason.message : __("ImageReplace.Failed"));
    }
  }

  private async uploadEmpty(
    file: File,
    expected: { id: string; signature: string },
  ): Promise<void> {
    const valid = () =>
      !this.destroyed &&
      this.canReplace() &&
      this.node.attrs.id === expected.id &&
      JSON.stringify(bindingsOf(this.node)) === expected.signature &&
      !imageSource(this.node.attrs) &&
      !this.node.attrs.media;
    if (!valid() || !this.context.media.canUpload) return;
    try {
      if (file.type && !file.type.startsWith("image/"))
        throw new Error(__("ImageReplace.Unavailable"));
      const item = await this.context.media.upload(file, undefined, { blockId: expected.id });
      if (!valid()) return;
      if (!item.mimeType.startsWith("image/")) throw new Error(__("ImageReplace.Unavailable"));
      replaceImage(expected.id, { kind: "media", item })(
        this.view.state,
        this.view.dispatch,
        this.view,
      );
    } catch (reason) {
      if (!this.destroyed)
        this.context.announce(reason instanceof Error ? reason.message : __("ImageReplace.Failed"));
    }
  }

  private setAttrs(patch: Record<string, unknown>): void {
    const pos = this.getPos();
    if (pos === undefined) return;
    const node = this.view.state.doc.nodeAt(pos);
    if (!node) return;
    const transaction = setBlockMarkup(this.view.state.tr, pos, { ...node.attrs, ...patch });
    this.view.dispatch(transaction.setMeta(imageSourceProjection, true).setMeta("addToHistory", false));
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
export function imageView(context: ViewContext, definition?: BlockDefinition) {
  return (node: Node, view: EditorView, getPos: () => number | undefined) =>
    new ImageView(node, view, getPos, context, definition);
}

export { button };

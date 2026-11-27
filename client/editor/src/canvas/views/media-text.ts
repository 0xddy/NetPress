import { __ } from "@netpress/editor-sdk";
import { DOMSerializer, type Node } from "prosemirror-model";
import { NodeSelection } from "prosemirror-state";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import { bindingsOf } from "../../bindings/service";
import type { MediaInfo } from "../../media/service";
import type { BlockDefinition } from "../../schema/definitions";
import { focalPosition, type FocalPoint } from "../../schema/dimensions";
import { mediaTextDOM, mediaTextLayout } from "../../schema/media-text";
import { wrapperAttrs } from "../../schema/supports";
import { focalPreviewEvent, type FocalPreview } from "../focal-point";
import { mediaTextWidthPreviewEvent, setMediaTextAttrs, setMediaTextMedia, toggleMediaTextFeatured, type MediaTextWidthPreview } from "../media-text";
import { el, fileInput, placeholderBox } from "./chrome";
import type { ViewContext } from "./types";
import "./media-text.css";

/** 媒体区独立管理，正文始终交给同一个 ProseMirror 内容容器。 */
export class MediaTextView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement;
  private readonly media: HTMLElement;
  private readonly input: HTMLInputElement;
  private readonly handle = el("button", "npe-media-text__resize");
  private asset: MediaInfo | null = null;
  private assetKey = "";
  private assetGeneration = 0;
  private rendered = "";
  private generation = 0;
  private destroyed = false;
  private wrapperClasses: string[] = [];
  private cancelDrag: (() => void) | undefined;
  private focalPreview: FocalPoint | null = null;
  private uploadExpected: { node: Node; generation: number } | undefined;

  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
    private readonly definition: BlockDefinition,
  ) {
    const output = DOMSerializer.renderSpec(document, mediaTextDOM(node.attrs));
    this.dom = output.dom as HTMLElement;
    this.contentDOM = output.contentDOM!;
    this.media = this.dom.querySelector("figure")!;
    this.input = fileInput("image/*,video/*", false, (files) => {
      const expected = this.uploadExpected;
      this.uploadExpected = undefined;
      if (
        files[0] &&
        expected &&
        expected.generation === this.generation &&
        this.sameSource(expected.node)
      )
        void this.choose(files[0], expected.node);
    });
    this.input.contentEditable = "false";
    this.dom.append(this.input);
    this.handle.type = "button";
    this.handle.setAttribute("role", "slider");
    this.handle.setAttribute("aria-label", __("MediaText.Width"));
    this.handle.setAttribute("aria-valuemin", "15");
    this.handle.setAttribute("aria-valuemax", "85");
    this.handle.addEventListener("pointerdown", this.startResize);
    this.handle.addEventListener("keydown", this.resizeKey);
    this.media.addEventListener("mousedown", (event) => {
      if (event.button !== 0 || (event.target as Element).closest("button,input")) return;
      const pos = this.getPos();
      if (pos === undefined) return;
      this.view.dispatch(
        this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos)),
      );
      if ((event.target as Element).closest("video")) return;
      event.preventDefault();
      this.view.focus();
    });
    this.media.addEventListener("click", (event) => {
      if ((event.target as Element).closest("a")) event.preventDefault();
    });
    this.media.addEventListener("dragover", (event) => {
      if (
        this.empty &&
        this.view.editable &&
        this.context.media.canUpload &&
        event.dataTransfer?.types.includes("Files")
      )
        event.preventDefault();
    });
    this.media.addEventListener("drop", (event) => {
      if (
        !this.empty ||
        !this.view.editable ||
        !this.context.media.canUpload ||
        !event.dataTransfer?.files[0]
      )
        return;
      event.preventDefault();
      event.stopPropagation();
      void this.choose(event.dataTransfer.files[0]);
    });
    context.events.addEventListener("npe:featured-media", this.featuredChanged);
    context.events.addEventListener(focalPreviewEvent, this.previewFocalPoint);
    this.refresh();
  }

  private get empty(): boolean {
    const a = this.node.attrs;
    return !a.mediaId && !a.mediaUrl && !a.useFeaturedImage;
  }

  private sameSource(expected: Node): boolean {
    return (
      !this.destroyed &&
      expected.attrs.id === this.node.attrs.id &&
      ["mediaId", "mediaUrl", "mediaType", "useFeaturedImage"].every(
        (key) => expected.attrs[key] === this.node.attrs[key],
      ) &&
      JSON.stringify(bindingsOf(expected)) === JSON.stringify(bindingsOf(this.node))
    );
  }

  private readonly featuredChanged = () => {
    if (this.node.attrs.useFeaturedImage) this.refresh();
  };

  private readonly previewFocalPoint = (event: Event) => {
    const preview = (event as CustomEvent<FocalPreview>).detail;
    if (!preview || preview.id !== this.node.attrs.id) return;
    this.focalPreview = preview.point;
    this.paintFocalPoint();
  };

  private paintFocalPoint(): void {
    const img = this.media.querySelector("img");
    const { focalPoint, imageFill } = this.node.attrs;
    if (img)
      img.style.objectPosition = imageFill === true ? focalPosition(this.focalPreview ?? focalPoint) : "";
  }

  private refresh(): void {
    if (this.destroyed) return;
    const a = this.node.attrs;
    const featured = a.useFeaturedImage === true;
    const featuredState = featured ? this.context.featuredImage?.() : undefined;
    const id = Number(featured ? (featuredState ? featuredState.mediaId : this.context.featuredMediaId?.()) : a.mediaId) || 0;
    const key = `${featured}:${id}`;
    if (key !== this.assetKey) {
      this.assetKey = key;
      this.asset = null;
      const request = ++this.assetGeneration;
      if (id > 0)
        void this.context.media
          .get(id)
          .then((item) => {
            if (this.destroyed || key !== this.assetKey || request !== this.assetGeneration) return;
            this.asset = item;
            this.refresh();
          })
          .catch(() => {
            /* 保存的媒体地址仍可继续显示。 */
          });
    }
    const layout = mediaTextLayout(a);
    const wrapper = wrapperAttrs(this.definition, a);
    this.dom.classList.remove(...this.wrapperClasses);
    this.wrapperClasses = `${layout.classes} ${wrapper.class ?? ""}`.split(/\s+/).filter(Boolean);
    this.dom.classList.add("npe-media-text", ...this.wrapperClasses);
    if (wrapper.id) this.dom.id = wrapper.id;
    else this.dom.removeAttribute("id");
    this.dom.style.cssText = wrapper.style ?? "";
    this.dom.style.gridTemplateColumns = layout.columns;
    if (layout.right && this.media.previousElementSibling !== this.contentDOM)
      this.contentDOM.after(this.media);
    if (!layout.right && this.media.nextElementSibling !== this.contentDOM)
      this.contentDOM.before(this.media);
    const variant = this.asset?.variants?.[a.mediaSizeSlug]?.url;
    const source =
      (featured ? variant || this.asset?.url || featuredState?.url : a.mediaUrl || variant || this.asset?.url) || "";
    const display = {
      ...a,
      useFeaturedImage: false,
      mediaType: featured ? "image" : a.mediaType,
      mediaUrl: source,
      mediaAlt: featured ? (this.asset?.alt ?? featuredState?.alt ?? "") : a.mediaAlt,
    };
    const signature = JSON.stringify([
      display,
      this.empty,
      this.view.editable,
      this.context.media.canPick,
      this.context.media.canUpload,
      !!this.context.featuredMediaId,
    ]);
    if (signature !== this.rendered) {
      this.rendered = signature;
      if (this.empty) {
        const canChoose = this.canChoose();
        const actions = [];
        if (canChoose && this.context.media.canUpload)
          actions.push({
            label: __("Gallery.Upload"),
            primary: true,
            onClick: () => {
              this.uploadExpected = { node: this.node, generation: this.generation };
              this.input.click();
            },
          });
        if (canChoose && this.context.media.canPick)
          actions.push({ label: __("Cover.Library"), onClick: () => void this.choose() });
        if (canChoose && this.context.featuredMediaId)
          actions.push({
            label: __("Cover.UseFeatured"),
            onClick: () => {
              if (this.view.editable)
                toggleMediaTextFeatured(String(this.node.attrs.id))(
                  this.view.state,
                  this.view.dispatch,
                  this.view,
                );
            },
          });
        this.media.replaceChildren(
          placeholderBox({ icon: "image", title: __("MediaText.MediaArea"), media: true, actions }),
        );
      } else if (featured && !source) {
        this.media.replaceChildren(
          placeholderBox({ icon: "image", title: __("MediaText.MediaArea"), media: true, actions: [] }),
        );
      } else {
        const rendered = DOMSerializer.renderSpec(document, mediaTextDOM(display))
          .dom as HTMLElement;
        const next = rendered.querySelector("figure")!;
        // 宽度、对齐和正文编辑不应重建正在播放或聚焦的媒体。
        const currentMedia = this.media.querySelector("img,video");
        const nextMedia = next.querySelector("img,video");
        let reused = false;
        if (
          currentMedia &&
          nextMedia &&
          currentMedia.localName === nextMedia.localName &&
          currentMedia.getAttribute("src") === nextMedia.getAttribute("src")
        ) {
          for (const attr of [...currentMedia.attributes])
            if (!nextMedia.hasAttribute(attr.name)) currentMedia.removeAttribute(attr.name);
          for (const attr of [...nextMedia.attributes])
            currentMedia.setAttribute(attr.name, attr.value);
          const currentLink = currentMedia.closest("a"),
            nextLink = nextMedia.closest("a");
          if (!!currentLink === !!nextLink) {
            if (currentLink && nextLink) {
              for (const attr of [...currentLink.attributes])
                if (!nextLink.hasAttribute(attr.name)) currentLink.removeAttribute(attr.name);
              for (const attr of [...nextLink.attributes])
                currentLink.setAttribute(attr.name, attr.value);
            }
            reused = true;
          } else nextMedia.replaceWith(currentMedia);
        }
        if (!reused) this.media.replaceChildren(...next.childNodes);
        const image = this.media.querySelector("img");
        if (image) image.draggable = false;
      }
      if (this.handle.parentElement !== this.media) this.media.append(this.handle);
    }
    if (this.focalPreview) this.paintFocalPoint();
    this.handle.hidden = this.empty || !this.canResize();
    this.handle.dataset.side = layout.right ? "left" : "right";
    this.handle.setAttribute("aria-valuenow", String(layout.width));
    this.handle.setAttribute("aria-orientation", "horizontal");
  }

  private canChoose(): boolean {
    return (
      this.view.editable &&
      ![
        "mediaId",
        "mediaUrl",
        "mediaType",
        "mediaAlt",
        "useFeaturedImage",
        "mediaSizeSlug",
        "mediaLink",
        "focalPoint",
        "linkDestination",
        "href",
      ].some((key) => bindingsOf(this.node)[key])
    );
  }

  private async choose(file?: File, expected = this.node): Promise<void> {
    if (
      !this.empty ||
      !this.canChoose() ||
      (file ? !this.context.media.canUpload : !this.context.media.canPick)
    )
      return;
    if (file?.type && !/^(image|video)\//.test(file.type)) {
      this.context.announce(__("Cover.UnsupportedMedia"));
      return;
    }
    const request = ++this.generation;
    try {
      const item = file
        ? await this.context.media.upload(file)
        : (await this.context.media.pick({ mimePrefixes: ["image/", "video/"] }))?.[0];
      if (
        !item ||
        request !== this.generation ||
        !this.sameSource(expected) ||
        !this.empty ||
        !this.canChoose()
      )
        return;
      if (!/^(image|video)\//.test(item.mimeType)) {
        this.context.announce(__("Cover.UnsupportedMedia"));
        return;
      }
      setMediaTextMedia(String(expected.attrs.id), item, expected)(
        this.view.state,
        this.view.dispatch,
        this.view,
      );
    } catch (error) {
      if (!this.destroyed && request === this.generation)
        this.context.announce(error instanceof Error ? error.message : __("Files.UploadFailed"));
    }
  }

  private canResize(): boolean {
    return (
      !this.destroyed &&
      this.view.editable &&
      setMediaTextAttrs(String(this.node.attrs.id), { mediaWidth: this.node.attrs.mediaWidth })(
        this.view.state,
        undefined,
        this.view,
      )
    );
  }

  private preview(width: number): void {
    this.dom.style.gridTemplateColumns =
      this.node.attrs.mediaPosition === "right" ? `auto ${width}%` : `${width}% auto`;
    this.handle.setAttribute("aria-valuenow", String(width));
    this.publishWidth(width);
  }

  private publishWidth(width: number | null): void {
    this.context.events.dispatchEvent(new CustomEvent<MediaTextWidthPreview>(mediaTextWidthPreviewEvent, {
      detail: { id: String(this.node.attrs.id), width },
    }));
  }

  private readonly startResize = (event: PointerEvent) => {
    if (event.button !== 0 || !this.canResize()) return;
    event.preventDefault();
    this.cancelDrag?.();
    const bounds = this.dom.getBoundingClientRect();
    if (!bounds.width) return;
    const expected = this.node;
    let width = mediaTextLayout(expected.attrs).width;
    const initial = width;
    const move = (e: PointerEvent) => {
      if (e.pointerId !== event.pointerId) return;
      width = Math.max(
        15,
        Math.min(
          85,
          Math.round(
            ((expected.attrs.mediaPosition === "right"
              ? bounds.right - e.clientX
              : e.clientX - bounds.left) /
              bounds.width) *
              100,
          ),
        ),
      );
      this.preview(width);
    };
    const cancel = () => {
      cleanup();
      this.refresh();
    };
    const key = (e: KeyboardEvent) => {
      if (e.key === "Escape") {
        e.preventDefault();
        cancel();
      }
    };
    const finish = (e: PointerEvent) => {
      if (e.pointerId !== event.pointerId) return;
      move(e);
      cleanup();
      if (width !== initial && this.sameSource(expected) && this.canResize())
        setMediaTextAttrs(String(expected.attrs.id), { mediaWidth: width }, expected)(
          this.view.state,
          this.view.dispatch,
          this.view,
        );
      this.refresh();
    };
    const cleanup = () => {
      document.removeEventListener("pointermove", move);
      document.removeEventListener("pointerup", finish);
      document.removeEventListener("pointercancel", cancel);
      document.removeEventListener("keydown", key);
      window.removeEventListener("blur", cancel);
      this.cancelDrag = undefined;
      this.publishWidth(null);
    };
    document.addEventListener("pointermove", move);
    document.addEventListener("pointerup", finish);
    document.addEventListener("pointercancel", cancel);
    document.addEventListener("keydown", key);
    window.addEventListener("blur", cancel);
    this.cancelDrag = cancel;
  };

  private readonly resizeKey = (event: KeyboardEvent) => {
    if (!this.canResize() || !["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key))
      return;
    event.preventDefault();
    const direction =
      (event.key === "ArrowRight" ? 1 : -1) * (this.node.attrs.mediaPosition === "right" ? -1 : 1);
    const width =
      event.key === "Home"
        ? 15
        : event.key === "End"
          ? 85
          : Math.max(
              15,
              Math.min(
                85,
                mediaTextLayout(this.node.attrs).width + direction * (event.shiftKey ? 10 : 1),
              ),
            );
    setMediaTextAttrs(String(this.node.attrs.id), { mediaWidth: width })(
      this.view.state,
      this.view.dispatch,
      this.view,
    );
  };

  update(next: Node): boolean {
    if (next.type !== this.node.type || next.attrs.id !== this.node.attrs.id) return false;
    if (!this.sameSource(next)) this.generation++;
    if (next.attrs !== this.node.attrs) this.cancelDrag?.();
    this.node = next;
    this.refresh();
    return true;
  }

  selectNode(): void {
    this.dom.classList.add("ProseMirror-selectednode");
    this.dom.draggable = false;
  }
  deselectNode(): void {
    this.dom.classList.remove("ProseMirror-selectednode");
  }
  stopEvent(event: Event): boolean {
    return event.target === this.input || this.media.contains(event.target as globalThis.Node);
  }
  ignoreMutation(m: ViewMutationRecord): boolean {
    return (
      m.type !== "selection" &&
      (m.target === this.contentDOM ? m.type === "attributes" : !this.contentDOM.contains(m.target))
    );
  }
  destroy(): void {
    this.destroyed = true;
    this.generation++;
    this.cancelDrag?.();
    this.context.events.removeEventListener("npe:featured-media", this.featuredChanged);
    this.context.events.removeEventListener(focalPreviewEvent, this.previewFocalPoint);
  }
}

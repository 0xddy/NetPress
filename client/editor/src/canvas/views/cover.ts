import { __ } from "@netpress/editor-sdk";
import { colord } from "colord";
import { DOMSerializer, type Node } from "prosemirror-model";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import { bindingsOf } from "../../bindings/service";
import type { MediaInfo } from "../../media/service";
import { normalizeBackgroundImage } from "../../schema/background";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { layoutStyle } from "../../schema/layout";
import { coverBackground, coverOverlay, coverPosition, coverSolid, coverTag } from "../../schema/cover";
import { containerAspectRatio, focalPosition, type FocalPoint } from "../../schema/dimensions";
import { findById } from "../../serialize/ids";
import { blockTarget } from "../blocks";
import { setCoverBackground, setCoverFeaturedImage } from "../cover";
import { blockEditingMode } from "../editing-mode";
import { focalPreviewEvent, type FocalPreview } from "../focal-point";
import { coverColorProjection, coverIsDark, coverOverlayIsManual, sampleCoverColor } from "../cover-color";
import { el, fileInput, placeholderBox } from "./chrome";
import { canvasPalette, duotonePaletteChanged, imageDuotone } from "./image-duotone";
import type { ViewContext } from "./types";

const MINIMUM_DRAG_HEIGHT = 50;

/** 背景与按钮由节点视图管理，内部区块始终由同一个 ProseMirror 内容容器管理。 */
export class CoverView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM = el("div", "np-cover__inner");
  private readonly surface = el("div", "npe-cover__surface");
  private readonly resizeHandle = el("div", "npe-cover__resize");
  private readonly resizeValue = el("span", "npe-cover__resize-value");
  private readonly input: HTMLInputElement;
  private resize: {
    pointer: number;
    start: number;
    height: number;
    next: number;
    inlineHeight: string;
  } | null = null;
  private asset: MediaInfo | null = null;
  private mediaId = 0;
  private mediaRequest = 0;
  private mediaPending = false;
  private colorSource: string | null = null;
  private colorRequest = 0;
  private sampledColor: string | null = null;
  private directColor = false;
  private directAutoColor = false;
  private embedSource = "";
  private frame: HTMLIFrameElement | null = null;
  private background: HTMLElement | null = null;
  private focalPreview: FocalPoint | null = null;
  private wrapperClasses: string[] = [];
  private innerLayoutClasses: string[] = [];
  private generation = 0;
  private destroyed = false;

  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
    private readonly definition: BlockDefinition,
  ) {
    this.dom = document.createElement(coverTag(node.attrs));
    this.dom.className = "npe-cover np-cover";
    this.surface.contentEditable = "false";
    this.input = fileInput("image/*,video/*", false, (files) => {
      if (files[0]) void this.choose(files[0]);
    });
    this.resizeHandle.contentEditable = "false";
    this.resizeHandle.tabIndex = 0;
    this.resizeHandle.setAttribute("role", "separator");
    this.resizeHandle.setAttribute("aria-label", __("DimensionsPanel.MinimumHeight"));
    this.resizeHandle.setAttribute("aria-valuemin", String(MINIMUM_DRAG_HEIGHT));
    this.resizeValue.setAttribute("aria-hidden", "true");
    this.resizeValue.hidden = true;
    this.resizeHandle.append(this.resizeValue);
    this.resizeHandle.addEventListener("pointerdown", this.startResize);
    this.resizeHandle.addEventListener("pointermove", this.moveResize);
    this.resizeHandle.addEventListener("pointerup", this.finishResize);
    this.resizeHandle.addEventListener("pointercancel", this.cancelResize);
    this.resizeHandle.addEventListener("lostpointercapture", this.cancelResize);
    this.resizeHandle.addEventListener("keydown", this.resizeKey);
    this.dom.append(this.surface, this.contentDOM, this.input, this.resizeHandle);
    this.surface.addEventListener("dragover", (e) => {
      if (
        this.empty &&
        this.context.media.canUpload &&
        this.view.editable &&
        e.dataTransfer?.types.includes("Files")
      )
        e.preventDefault();
    });
    this.surface.addEventListener("drop", (e) => {
      if (
        !this.empty ||
        !this.context.media.canUpload ||
        !this.view.editable ||
        !e.dataTransfer?.files.length
      )
        return;
      e.preventDefault();
      e.stopPropagation();
      void this.choose(e.dataTransfer.files[0]);
    });
    context.events.addEventListener(duotonePaletteChanged, this.refresh);
    context.events.addEventListener("npe:featured-media", this.featuredChanged);
    context.events.addEventListener(focalPreviewEvent, this.previewFocalPoint);
    this.refresh();
  }

  private get empty(): boolean {
    const a = this.node.attrs;
    return (
      !a.media &&
      !a.src &&
      !a.useFeaturedImage &&
      !a.overlayColor &&
      !a.customOverlayColor &&
      !a.overlayGradient &&
      !a.customOverlayGradient &&
      !this.node.childCount
    );
  }

  private canResize(): boolean {
    if (this.destroyed || !this.view.editable) return false;
    const pos = this.getPos();
    if (pos === undefined || blockTarget(this.view.state)?.pos !== pos) return false;
    const ratio = containerAspectRatio(this.node.attrs.aspectRatio);
    const bindings = bindingsOf(this.node);
    return (ratio === null || ratio === "auto") &&
      !bindings.minHeight && !bindings.aspectRatio &&
      blockEditingMode(this.view.state, pos) === "default";
  }

  private syncResizeHandle(): void {
    const enabled = this.canResize();
    if (!enabled && this.resize) this.resetResize();
    this.resizeHandle.hidden = !enabled;
    if (enabled)
      this.resizeHandle.setAttribute("aria-valuenow", String(this.dom.clientHeight));
  }

  private readonly startResize = (event: PointerEvent) => {
    if (event.button !== 0 || !event.isPrimary || this.resize || !this.canResize()) return;
    event.preventDefault();
    const height = this.dom.clientHeight;
    this.resize = {
      pointer: event.pointerId,
      start: event.clientY,
      height,
      next: height,
      inlineHeight: this.dom.style.minHeight,
    };
    this.resizeHandle.setPointerCapture(event.pointerId);
    this.dom.ownerDocument.addEventListener("keydown", this.escapeResize, true);
  };

  private readonly moveResize = (event: PointerEvent) => {
    const resize = this.resize;
    if (!resize || resize.pointer !== event.pointerId) return;
    if (!this.canResize()) {
      this.resetResize();
      return;
    }
    resize.next = Math.max(MINIMUM_DRAG_HEIGHT, Math.round(resize.height + event.clientY - resize.start));
    this.dom.style.minHeight = `${resize.next}px`;
    this.resizeHandle.setAttribute("aria-valuenow", String(resize.next));
    this.resizeValue.textContent = `${resize.next} px`;
    this.resizeValue.hidden = false;
  };

  private readonly finishResize = (event: PointerEvent) => {
    if (this.resize?.pointer !== event.pointerId) return;
    if (this.resize.next !== this.resize.height || event.clientY !== this.resize.start)
      this.moveResize(event);
    const resize = this.resize;
    this.resetResize();
    if (resize && resize.next !== resize.height && this.canResize()) this.commitHeight(resize.next);
  };

  private readonly cancelResize = (event: PointerEvent) => {
    if (event.pointerId === this.resize?.pointer) this.resetResize();
  };

  private readonly escapeResize = (event: KeyboardEvent) => {
    if (event.key !== "Escape" || !this.resize) return;
    event.preventDefault();
    event.stopPropagation();
    this.resetResize();
  };

  private resetResize(): void {
    const resize = this.resize;
    if (!resize) return;
    this.resize = null;
    this.dom.style.minHeight = resize.inlineHeight;
    this.resizeHandle.setAttribute("aria-valuenow", String(this.dom.clientHeight));
    this.resizeValue.hidden = true;
    this.dom.ownerDocument.removeEventListener("keydown", this.escapeResize, true);
    if (this.resizeHandle.hasPointerCapture(resize.pointer))
      this.resizeHandle.releasePointerCapture(resize.pointer);
  }

  private readonly resizeKey = (event: KeyboardEvent) => {
    if (this.resize || !["ArrowUp", "ArrowDown"].includes(event.key) || !this.canResize()) return;
    event.preventDefault();
    const step = (event.key === "ArrowDown" ? 1 : -1) * (event.shiftKey ? 10 : 1);
    const height = this.dom.clientHeight;
    const next = Math.max(MINIMUM_DRAG_HEIGHT, height + step);
    if (next !== height) this.commitHeight(next);
  };

  private commitHeight(height: number): void {
    setCoverBackground(String(this.node.attrs.id), { minHeight: `${height}px` })(
      this.view.state, this.view.dispatch, this.view,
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
    if (!this.background) return;
    const property = this.background.tagName === "DIV" ? "backgroundPosition" : "objectPosition";
    this.background.style[property] = focalPosition(this.focalPreview ?? this.node.attrs.focalPoint);
  }

  private syncColor(source: string | null): void {
    if (source !== this.colorSource) {
      this.colorSource = source;
      this.sampledColor = null;
      const request = ++this.colorRequest;
      if (source !== null)
        void sampleCoverColor(this.dom.ownerDocument, source).then((color) => {
          if (this.destroyed || request !== this.colorRequest) return;
          this.sampledColor = color;
          this.applyColor();
        });
    } else if (source !== null && this.sampledColor) {
      queueMicrotask(() => this.applyColor());
    }
  }

  private applyColor(): void {
    const background = this.sampledColor;
    if (!background || this.destroyed || !this.view.editable) return;
    const target = findById(this.view.state.doc, String(this.node.attrs.id));
    if (!target || target.node !== this.node) return;
    const { attrs } = this.node;
    const bindings = bindingsOf(this.node);
    const palette = canvasPalette(this.context.events);
    const manual = coverOverlayIsManual(attrs);
    const automatic = !manual && (attrs.useFeaturedImage || this.directAutoColor);
    const canSetColor = automatic && !bindings.overlayColor && !bindings.customOverlayColor && !bindings.isUserOverlayColor;
    const solid = canSetColor ? background : coverSolid(attrs, palette);
    const preset = canSetColor ? palette?.colors.find(({ value }) => value === background) : undefined;
    const patch: Record<string, unknown> = {
      ...(canSetColor ? { overlayColor: preset?.slug ?? null, customOverlayColor: preset ? null : background } : {}),
      ...(attrs.useFeaturedImage && !bindings.isUserOverlayColor ? { isUserOverlayColor: manual } : {}),
      ...(bindings.isDark ? {} : { isDark: coverIsDark(attrs.dimRatio, solid, background) }),
    };
    const tr = this.view.state.tr;
    for (const [key, value] of Object.entries(patch))
      if (attrs[key] !== value) tr.setNodeAttribute(target.pos, key, value);
    if (tr.docChanged)
      this.view.dispatch(tr.setMeta("addToHistory", false).setMeta(coverColorProjection, true));
  }

  private syncEmbed(source: string): void {
    if (this.embedSource === source) return;
    this.embedSource = source;
    this.frame?.remove();
    this.frame = null;
    if (!/^https?:\/\//i.test(source)) return;
    void this.context.media
      .resolveEmbed(source)
      .then((embed) => {
        if (
          this.destroyed ||
          this.embedSource !== source ||
          this.frame ||
          !embed?.backgroundPlayerUrl
        )
          return;
        const player = new URL(embed.backgroundPlayerUrl);
        if (player.protocol !== "https:" || player.username || player.password) return;
        const frame = this.dom.ownerDocument.createElement("iframe");
        frame.className = "np-cover__media np-cover__embed";
        frame.setAttribute("aria-hidden", "true");
        frame.tabIndex = -1;
        frame.title = embed.title ?? "";
        frame.allow = "autoplay; fullscreen";
        frame.loading = "lazy";
        frame.src = player.href;
        this.frame = frame;
        this.surface.prepend(frame);
      })
      .catch(() => {
        // 解析失败仍可编辑封面内的文字和区块。
        if (this.embedSource === source) this.embedSource = "";
      });
  }

  private readonly refresh = () => {
    if (this.destroyed) return;
    const a = this.node.attrs,
      featured = a.useFeaturedImage === true;
    const featuredState = featured ? this.context.featuredImage?.() : undefined;
    const id = Number(featured ? (featuredState ? featuredState.mediaId : this.context.featuredMediaId?.()) : a.media) || 0;
    if (this.mediaId !== id) {
      this.mediaId = id;
      this.asset = null;
      this.mediaPending = id > 0;
      const request = ++this.mediaRequest;
      if (id > 0)
        void this.context.media
          .get(id)
          .catch(() => null)
          .then((item) => {
            if (!this.destroyed && this.mediaRequest === request) {
              this.asset = item;
              this.mediaPending = false;
              this.refresh();
            }
          });
    }
    const wrapper = wrapperAttrs(this.definition, a);
    this.dom.classList.remove(...this.wrapperClasses);
    this.wrapperClasses = wrapper.class?.split(/\s+/).filter(Boolean) ?? [];
    this.dom.classList.add(...this.wrapperClasses);
    if (wrapper.id) this.dom.id = wrapper.id;
    else this.dom.removeAttribute("id");
    if (wrapper.style) this.dom.style.cssText = wrapper.style;
    else this.dom.removeAttribute("style");
    const minHeight = this.dom.style.minHeight;
    if (minHeight.endsWith("vh"))
      this.dom.style.minHeight = `calc(${parseFloat(minHeight)} * var(--npe-cover-viewport-height-unit, 1vh))`;
    if (this.resize) {
      this.resize.inlineHeight = this.dom.style.minHeight;
      this.dom.style.minHeight = `${this.resize.next}px`;
    }
    const layout = layoutStyle(this.definition, a);
    this.contentDOM.classList.remove(...this.innerLayoutClasses);
    this.innerLayoutClasses = layout ? [`is-layout-${layout.mode}`, layout.className] : [];
    this.contentDOM.classList.add(...this.innerLayoutClasses);
    const sizes = canvasPalette(this.context.events)?.fontSizes;
    const hasSize =
      sizes?.some((preset) => preset.slug === a.fontSize) ||
      wrapper.style?.split(";").some((declaration) => declaration.startsWith("font-size:"));
    this.dom.classList.toggle(
      "has-default-cover-font",
      !sizes?.some((p) => p.slug === "large") && !hasSize,
    );
    this.dom.classList.toggle("is-empty-cover", this.empty);
    this.dom.classList.toggle("is-dark", a.isDark !== false);
    this.dom.classList.toggle("is-light", a.isDark === false);
    const position = coverPosition(a);
    const nextPosition = "has-position-" + position.replace(" ", "-");
    for (const cls of [...this.dom.classList])
      if (cls.startsWith("has-position-") && cls !== nextPosition) this.dom.classList.remove(cls);
    this.dom.classList.add(nextPosition);
    this.contentDOM.hidden = this.empty;
    this.syncResizeHandle();
    this.syncEmbed(
      !featured && a.backgroundType === "embed-video" && typeof a.src === "string" ? a.src : "",
    );
    this.background = null;
    for (const child of Array.from(this.surface.children)) if (child !== this.frame) child.remove();
    const palette = canvasPalette(this.context.events);
    const source = (!featured && a.src) || this.asset?.variants?.[a.size]?.url || this.asset?.url || (featured ? featuredState?.url ?? undefined : undefined);
    const needsColor = featured ? !!(this.context.featuredImage || this.context.featuredMediaId) : this.directColor;
    this.syncColor(
      needsColor && (source || !this.mediaPending)
        ? ((featured || a.backgroundType === "image") && normalizeBackgroundImage({ url: source })?.url) || ""
        : null,
    );
    if (this.empty) {
      const actions = [];
      if (this.context.media.canUpload)
        actions.push({
          label: __("Gallery.Upload"),
          primary: true,
          onClick: () => this.input.click(),
        });
      if (this.context.media.canPick)
        actions.push({ label: __("Cover.Library"), onClick: () => void this.choose() });
      if (this.context.featuredMediaId)
        actions.push({
          label: __("Cover.UseFeatured"),
          onClick: () => {
            const command = setCoverFeaturedImage(String(this.node.attrs.id), true);
            if (command(this.view.state, this.view.dispatch, this.view)) this.view.focus();
          },
        });
      const box = placeholderBox({
        icon: "cover",
        title: __("Cover.Title"),
        media: true,
        hint: __("Cover.Placeholder"),
        actions,
      });
      for (const action of box.querySelectorAll("button")) action.disabled = !this.view.editable;
      const colors = el("div", "npe-cover__swatches");
      colors.setAttribute("role", "group");
      colors.setAttribute("aria-label", __("Cover.Overlay"));
      for (const preset of palette?.colors ?? []) {
        const color = colord(preset.value);
        if (!color.isValid()) continue;
        const swatch = el("button");
        swatch.type = "button";
        swatch.title = preset.name;
        swatch.setAttribute("aria-label", preset.name);
        swatch.style.backgroundColor = preset.value;
        swatch.onclick = () =>
          this.apply({
            overlayColor: preset.slug,
            customOverlayColor: null,
            isUserOverlayColor: true,
            dimRatio: 100,
            isDark: color.isDark(),
          });
        colors.appendChild(swatch);
      }
      if (colors.childElementCount) box.appendChild(colors);
      this.surface.appendChild(box);
      return;
    }
    const spec = coverBackground(a, source, featured ? (this.asset?.alt ?? "") : (a.alt ?? ""));
    if (spec) {
      const background = DOMSerializer.renderSpec(this.dom.ownerDocument, spec).dom as HTMLElement;
      this.background = background;
      if (this.focalPreview) this.paintFocalPoint();
      if (background instanceof HTMLImageElement) background.draggable = false;
      if (background instanceof HTMLVideoElement) background.muted = true;
      else {
        const filter = imageDuotone(background, "core/cover", a, this.context.events);
        if (filter) this.surface.appendChild(filter);
      }
      this.surface.appendChild(background);
    }
    const overlay = el("span", "np-cover__overlay");
    overlay.setAttribute("aria-hidden", "true");
    overlay.style.cssText = coverOverlay(a, palette);
    this.surface.appendChild(overlay);
  };

  private apply(patch: Record<string, unknown>): void {
    if (this.destroyed || !this.view.editable) return;
    const command = setCoverBackground(String(this.node.attrs.id), patch);
    if (command(this.view.state, this.view.dispatch, this.view)) this.view.focus();
  }
  private async choose(file?: File): Promise<void> {
    if (!this.view.editable || (file ? !this.context.media.canUpload : !this.context.media.canPick))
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
      if (!item || this.destroyed || request !== this.generation || !this.empty) return;
      if (!/^(image|video)\//.test(item.mimeType)) {
        this.context.announce(__("Cover.UnsupportedMedia"));
        return;
      }
      this.apply({
        media: item.id,
        src: item.url,
        alt: item.alt,
        backgroundType: item.mimeType.startsWith("video/") ? "video" : "image",
        useFeaturedImage: false,
        isUserOverlayColor: coverOverlayIsManual(this.node.attrs),
        dimRatio: this.node.attrs.dimRatio === 100 ? 50 : this.node.attrs.dimRatio,
      });
    } catch (error) {
      if (!this.destroyed && request === this.generation)
        this.context.announce(error instanceof Error ? error.message : __("Files.UploadFailed"));
    }
  }
  update(next: Node): boolean {
    if (next.type !== this.node.type || next.attrs.id !== this.node.attrs.id ||
      next.attrs.tagName !== this.node.attrs.tagName)
      return false;
    const before = this.empty,
      changed = next.attrs !== this.node.attrs;
    const previous = this.node.attrs;
    const attrs = next.attrs;
    if (attrs.minHeight !== previous.minHeight || attrs.aspectRatio !== previous.aspectRatio)
      this.resetResize();
    const mediaChanged = previous.useFeaturedImage !== attrs.useFeaturedImage ||
      previous.backgroundType !== attrs.backgroundType || previous.src !== attrs.src ||
      previous.media !== attrs.media;
    if (attrs.useFeaturedImage) {
      this.directColor = false;
      this.directAutoColor = false;
    } else {
      if (mediaChanged || (attrs.isUserOverlayColor === false && previous.isUserOverlayColor !== false)) {
        this.directAutoColor = attrs.isUserOverlayColor === false &&
          attrs.backgroundType !== "embed-video" && !!(attrs.src || attrs.media);
        this.directColor = this.directAutoColor || attrs.isUserOverlayColor === true;
      }
      if (previous.dimRatio !== attrs.dimRatio ||
        (attrs.isUserOverlayColor === true && (
          previous.isUserOverlayColor !== true || previous.overlayColor !== attrs.overlayColor ||
          previous.customOverlayColor !== attrs.customOverlayColor
        )))
        this.directColor = true;
      if (previous.useFeaturedImage && !attrs.src && !attrs.media && !coverOverlayIsManual(attrs))
        this.directColor = false;
    }
    this.node = next;
    if (before !== this.empty) this.generation++;
    if (changed || before !== this.empty) this.refresh();
    else this.syncResizeHandle();
    return true;
  }
  stopEvent(event: Event): boolean {
    return (
      event.target === this.input ||
      this.resizeHandle.contains(event.target as globalThis.Node) ||
      (this.surface.contains(event.target as globalThis.Node) &&
        (event.target as Element).closest?.("button,input") != null)
    );
  }
  ignoreMutation(m: ViewMutationRecord): boolean {
    return (
      m.type !== "selection" &&
      (m.target === this.contentDOM ? m.type === "attributes" : !this.contentDOM.contains(m.target))
    );
  }
  destroy(): void {
    this.destroyed = true;
    this.resetResize();
    this.generation++;
    this.context.events.removeEventListener(duotonePaletteChanged, this.refresh);
    this.context.events.removeEventListener("npe:featured-media", this.featuredChanged);
    this.context.events.removeEventListener(focalPreviewEvent, this.previewFocalPoint);
  }
}

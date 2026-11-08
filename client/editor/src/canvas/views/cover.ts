import { __, WpIcon } from "@netpress/editor-sdk";
import { h, render } from "preact";
import { colord } from "colord";
import { DOMSerializer, type Node } from "prosemirror-model";
import type { EditorView, NodeView, ViewMutationRecord } from "prosemirror-view";
import type { MediaInfo } from "../../media/service";
import type { BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { layoutStyle } from "../../schema/layout";
import { coverBackground, coverOverlay, coverPosition, coverTag } from "../../schema/cover";
import { setCoverBackground } from "../cover";
import { el, fileInput, placeholderBox } from "./chrome";
import { canvasPalette, duotonePaletteChanged, imageDuotone } from "./image-duotone";
import type { ViewContext } from "./types";

/** 背景与按钮由节点视图管理，内部区块始终由同一个 ProseMirror 内容容器管理。 */
export class CoverView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM = el("div", "np-cover__inner");
  private readonly surface = el("div", "npe-cover__surface");
  private readonly input: HTMLInputElement;
  private asset: MediaInfo | null = null;
  private mediaId = 0;
  private embedSource = "";
  private frame: HTMLIFrameElement | null = null;
  private wrapperClasses: string[] = [];
  private innerLayoutClasses: string[] = [];
  private generation = 0;
  private destroyed = false;

  constructor(
    private node: Node,
    private readonly view: EditorView,
    private readonly context: ViewContext,
    private readonly definition: BlockDefinition,
  ) {
    this.dom = document.createElement(coverTag(node.attrs));
    this.dom.className = "npe-cover np-cover";
    this.surface.contentEditable = "false";
    this.input = fileInput("image/*,video/*", false, (files) => {
      if (files[0]) void this.choose(files[0]);
    });
    this.dom.append(this.surface, this.contentDOM, this.input);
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
      !this.node.childCount
    );
  }

  private readonly featuredChanged = () => {
    if (this.node.attrs.useFeaturedImage) this.refresh();
  };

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
    const id = Number(featured ? this.context.featuredMediaId?.() : a.media) || 0;
    if (this.mediaId !== id) {
      this.mediaId = id;
      this.asset = null;
      if (id > 0)
        void this.context.media
          .get(id)
          .then((item) => {
            if (!this.destroyed && this.mediaId === id) {
              this.asset = item;
              this.refresh();
            }
          })
          .catch(() => {
            /* 媒体地址如仍有效，继续展示已保存的背景。 */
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
    this.syncEmbed(
      !featured && a.backgroundType === "embed-video" && typeof a.src === "string" ? a.src : "",
    );
    for (const child of Array.from(this.surface.children)) if (child !== this.frame) child.remove();
    const palette = canvasPalette(this.context.events);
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
          onClick: () =>
            this.apply({
              useFeaturedImage: true,
              src: "",
              media: null,
              backgroundType: "image",
              dimRatio: 50,
            }),
        });
      const box = placeholderBox({
        icon: "cover",
        title: __("Cover.Title"),
        hint: __("Cover.Placeholder"),
        actions,
      });
      const icon = box.querySelector(".npe-ph__icon");
      if (icon) {
        icon.replaceChildren();
        render(h(WpIcon, { name: "cover", size: 24 }), icon);
      }
      const hint = box.querySelector(".npe-ph__hint"),
        row = box.querySelector(".npe-ph__actions");
      if (hint && row) box.insertBefore(hint, row);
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
            dimRatio: 100,
            isDark: color.isDark(),
          });
        colors.appendChild(swatch);
      }
      if (colors.childElementCount) box.appendChild(colors);
      this.surface.appendChild(box);
      return;
    }
    const stored = featured ? "" : a.src;
    const spec = coverBackground(
      a,
      stored || this.asset?.variants?.[a.size]?.url || this.asset?.url,
      featured ? (this.asset?.alt ?? "") : (a.alt ?? ""),
    );
    if (spec) {
      const background = DOMSerializer.renderSpec(this.dom.ownerDocument, spec).dom as HTMLElement;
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
        dimRatio: 50,
      });
    } catch (error) {
      if (!this.destroyed && request === this.generation)
        this.context.announce(error instanceof Error ? error.message : __("Files.UploadFailed"));
    }
  }
  update(next: Node): boolean {
    if (next.type !== this.node.type || next.attrs.tagName !== this.node.attrs.tagName)
      return false;
    const before = this.empty,
      changed = next.attrs !== this.node.attrs;
    this.node = next;
    if (before !== this.empty) this.generation++;
    if (changed || before !== this.empty) this.refresh();
    return true;
  }
  stopEvent(event: Event): boolean {
    return (
      event.target === this.input ||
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
    this.generation++;
    this.context.events.removeEventListener(duotonePaletteChanged, this.refresh);
    this.context.events.removeEventListener("npe:featured-media", this.featuredChanged);
  }
}

/** 站点 Logo 使用共享媒体，图片地址不写入文章区块。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { EditorView, NodeView } from "prosemirror-view";
import { closeHistory } from "prosemirror-history";
import { changeSiteLogo, siteLogoMediaUpdated } from "../site-logo";
import { setBlockMarkup } from "../blocks";
import { el, fileInput, placeholderBox, selectOnMouseDown } from "./chrome";
import { duotonePaletteChanged, imageDuotone } from "./image-duotone";
import type { ViewContext } from "./types";
import "./site-logo.css";

export class SiteLogoView implements NodeView {
  readonly dom = el("div", "npe-site-logo np-site-logo");
  private readonly input: HTMLInputElement;
  private readonly unsubscribe: () => void;
  private checked = -1;
  private info: { url: string; alt: string } | null = null;
  private destroyed = false;
  private loading = false;
  private busy = false;
  private error = "";
  private stopResize: (() => void) | null = null;
  constructor(private node: Node, private readonly view: EditorView,
    private readonly getPos: () => number | undefined, private readonly context: ViewContext) {
    this.dom.contentEditable = "false";
    selectOnMouseDown(this.dom, view, getPos);
    this.input = fileInput("image/*", false, (files) => { if (files[0]) void this.choose(files[0]); });
    this.unsubscribe = context.siteIdentity?.subscribe(this.render) ?? (() => {});
    context.events.addEventListener(duotonePaletteChanged, this.render);
    context.events.addEventListener(siteLogoMediaUpdated, this.mediaUpdated);
    this.dom.addEventListener("dragover", (event) => { if (this.editable()) event.preventDefault(); });
    this.dom.addEventListener("drop", (event) => {
      if (!this.editable() || !context.media.canUpload || !event.dataTransfer?.files.length) return;
      event.preventDefault(); event.stopPropagation(); void this.choose(event.dataTransfer.files[0]);
    });
    this.render();
    void context.siteIdentity?.load().catch((error: unknown) => {
      if (!this.destroyed) { this.error = error instanceof Error ? error.message : __("ImageReplace.Failed"); this.render(); }
    });
  }
  private readonly mediaUpdated = (event: Event) => {
    const info = (event as CustomEvent<{ id: number; url: string; alt: string }>).detail;
    if (info.id !== this.context.siteIdentity?.get().logoId) return;
    this.info = info; this.checked = info.id; this.render();
  };
  private editable() { return this.view.editable && this.context.siteIdentity?.get().editable === true; }
  private async choose(file?: File) {
    if (!this.editable() || this.busy || (file ? !this.context.media.canUpload : !this.context.media.canPick)) return;
    const id = String(this.node.attrs.id);
    const before = this.context.siteIdentity!.get().logoId;
    this.busy = true; this.error = ""; this.render();
    try {
      if (file && !file.type.startsWith("image/")) throw new Error(__("ImageReplace.Unavailable"));
      const info = file ? await this.context.media.upload(file) : (await this.context.media.pick({ mime: "image/" }))?.[0];
      if (!info || this.destroyed || !this.editable() || this.context.siteIdentity!.get().logoId !== before) return;
      if (!info.mimeType.startsWith("image/")) throw new Error(__("ImageReplace.Unavailable"));
      this.info = info; this.checked = info.id;
      changeSiteLogo(this.context.siteIdentity, id, info.id, true)(this.view.state, this.view.dispatch, this.view);
    } catch (reason) { if (!this.destroyed) this.error = reason instanceof Error ? reason.message : __("ImageReplace.Failed"); }
    finally { if (!this.destroyed) { this.busy = false; this.render(); } }
  }
  private readonly render = () => {
    if (this.destroyed) return;
    const snapshot = this.context.siteIdentity?.get();
    const logo = snapshot?.logoId ?? 0;
    this.dom.id = typeof this.node.attrs.anchor === "string" ? this.node.attrs.anchor : "";
    this.dom.dataset.align = String(this.node.attrs.align || "none");
    this.dom.classList.toggle("is-style-rounded", this.node.attrs.style === "rounded" || String(this.node.attrs.className ?? "").split(/\s+/).includes("is-style-rounded"));
    this.dom.replaceChildren();
    if (logo && this.checked !== logo) {
      this.checked = logo; this.info = null; this.loading = true;
      void this.context.media.get(logo).then((info) => {
        if (this.destroyed || this.context.siteIdentity?.get().logoId !== logo) return;
        this.loading = false; this.info = info; this.render();
      }).catch(() => { if (!this.destroyed && this.checked === logo) { this.loading = false; this.error = __("ImageReplace.Failed"); this.render(); } });
    }
    if (logo && this.info) {
      const frame = el("span", "npe-site-logo__image"); this.dom.append(frame);
      const img = el("img", "custom-logo"); img.src = this.info.url; img.alt = this.info.alt; img.draggable = false;
      img.style.width = `${Number(this.node.attrs.width) > 0 ? this.node.attrs.width : 120}px`;
      const svg = imageDuotone(img, this.node.attrs, this.context.events);
      if (this.node.attrs.isLink !== false) {
        const link = el("a"); link.href = snapshot?.url || "/"; link.target = String(this.node.attrs.linkTarget || "_self");
        link.addEventListener("click", (event) => event.preventDefault()); link.append(img); frame.append(link);
      } else frame.append(img);
      if (svg) this.dom.append(svg);
      if (this.view.editable) {
        const resize = el("button", "npe-site-logo__resize"); resize.type = "button";
        resize.setAttribute("aria-label", __("SiteLogo.Width")); resize.setAttribute("role", "slider");
        resize.setAttribute("aria-valuemin", "20"); resize.setAttribute("aria-valuemax", "1000");
        resize.setAttribute("aria-valuenow", String(this.node.attrs.width || 120));
        const commit = (width: number) => {
          const pos = this.getPos(); if (pos === undefined || !this.view.editable || this.destroyed) return;
          this.view.dispatch(setBlockMarkup(closeHistory(this.view.state.tr), pos, { ...this.node.attrs, width }));
        };
        resize.addEventListener("pointerdown", (event) => {
          if (!this.view.editable || event.button !== 0) return;
          event.preventDefault(); event.stopPropagation(); this.stopResize?.();
          const start = event.clientX; const initial = Number(this.node.attrs.width) || 120; let width = initial;
          const move = (next: PointerEvent) => {
            width = Math.min(1000, Math.max(20, Math.round(initial + next.clientX - start)));
            img.style.width = `${width}px`; resize.setAttribute("aria-valuenow", String(width));
          };
          const stop = () => {
            window.removeEventListener("pointermove", move); window.removeEventListener("pointerup", up);
            window.removeEventListener("pointercancel", cancel); window.removeEventListener("keydown", escape);
            this.stopResize = null;
          };
          const cancel = () => { stop(); img.style.width = `${initial}px`; };
          const escape = (key: KeyboardEvent) => { if (key.key === "Escape") { key.preventDefault(); cancel(); } };
          const up = () => { stop(); if (width !== initial) commit(width); };
          this.stopResize = cancel; window.addEventListener("pointermove", move); window.addEventListener("pointerup", up);
          window.addEventListener("pointercancel", cancel); window.addEventListener("keydown", escape);
        });
        resize.addEventListener("keydown", (event) => {
          if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
          event.preventDefault(); const width = Number(this.node.attrs.width) || 120;
          commit(event.key === "Home" ? 20 : event.key === "End" ? 1000 : Math.max(20, Math.min(1000, width + (event.key === "ArrowLeft" ? -1 : 1) * (event.shiftKey ? 10 : 1))));
        }); frame.append(resize);
      }
    } else {
      const actions = this.editable() && !this.busy ? [
        ...(this.context.media.canUpload ? [{ label: __("Gallery.Upload"), onClick: () => this.input.click() }] : []),
        ...(this.context.media.canPick ? [{ label: __("ImageReplace.OpenLibrary"), onClick: () => void this.choose() }] : []),
      ] : [];
      this.dom.append(placeholderBox({ icon: "image", title: __("SiteLogo.Title"), actions,
        ...(logo && this.checked === logo && !this.info && !this.loading ? { hint: __("Image.ImageNotFoundItHasBeenDeletedFromTheMedia") } : {}) }));
    }
    if (this.busy || this.loading || snapshot && !snapshot.loaded) { const status = el("p", "", __("Chrome.Uploading")); status.setAttribute("role", "status"); this.dom.append(status); }
    if (this.error) { const alert = el("p", "", this.error); alert.setAttribute("role", "alert"); this.dom.append(alert); }
    this.dom.append(this.input);
  };
  update(node: Node) { if (node.type !== this.node.type) return false; this.node = node; this.render(); return true; }
  stopEvent(event: Event) { return event.target instanceof Element && !!event.target.closest("button, input, a"); }
  ignoreMutation() { return true; }
  destroy() { this.stopResize?.(); this.destroyed = true; this.unsubscribe(); this.context.events.removeEventListener(duotonePaletteChanged, this.render); this.context.events.removeEventListener(siteLogoMediaUpdated, this.mediaUpdated); }
}

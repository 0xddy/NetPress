/** 站点 Logo 使用共享媒体，图片地址不写入文章区块。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { EditorView, NodeView } from "prosemirror-view";
import { NodeSelection } from "prosemirror-state";
import { changeSiteLogo, siteLogoDefaultWidth, siteLogoMediaUpdated } from "../site-logo";
import { el, fileInput, selectOnMouseDown } from "./chrome";
import { duotonePaletteChanged, imageDuotone } from "./image-duotone";
import { attachSiteLogoResize } from "./site-logo-resize";
import type { ViewContext } from "./types";
import "./site-logo.css";

export class SiteLogoView implements NodeView {
  readonly dom = el("div", "npe-site-logo np-site-logo");
  private readonly chooseButton = el("button", "npe-site-logo__placeholder");
  private readonly staticPlaceholder = el("span", "npe-site-logo__placeholder");
  private readonly input: HTMLInputElement;
  private readonly unsubscribe: () => void;
  private checked = -1;
  private info: { url: string; alt: string } | null = null;
  private destroyed = false;
  private loading = false;
  private operation: "upload" | "pick" | null = null;
  private error = "";
  private stopResize: (() => void) | null = null;
  constructor(private node: Node, private readonly view: EditorView,
    private readonly getPos: () => number | undefined, private readonly context: ViewContext) {
    this.dom.contentEditable = "false";
    selectOnMouseDown(this.dom, view, getPos);
    this.chooseButton.type = "button";
    this.chooseButton.addEventListener("click", () => this.openChooser());
    this.staticPlaceholder.setAttribute("aria-hidden", "true");
    this.input = fileInput("image/*", false, (files) => { if (files[0]) void this.choose(files[0]); });
    this.dom.append(this.input);
    this.unsubscribe = context.siteIdentity?.subscribe(this.render) ?? (() => {});
    context.events.addEventListener(duotonePaletteChanged, this.render);
    context.events.addEventListener(siteLogoMediaUpdated, this.mediaUpdated);
    this.dom.addEventListener("dragover", (event) => { if (this.editable() && context.media.canUpload) event.preventDefault(); });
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
  private openChooser() {
    const { media } = this.context;
    if (this.destroyed || !this.editable() || this.operation || !(media.canPick || media.canUpload)) return;
    const pos = this.getPos();
    if (pos === undefined) return;
    const { state } = this.view;
    if (!(state.selection instanceof NodeSelection && state.selection.from === pos))
      this.view.dispatch(state.tr.setSelection(NodeSelection.create(state.doc, pos)));
    this.chooseButton.focus({ preventScroll: true });
    if (media.canPick) void this.choose();
    else if (!this.destroyed && this.editable() && media.canUpload) this.input.click();
  }
  private async choose(file?: File) {
    if (this.destroyed || !this.editable() || this.operation || (file ? !this.context.media.canUpload : !this.context.media.canPick)) return;
    const id = String(this.node.attrs.id);
    const before = this.context.siteIdentity!.get().logoId;
    this.operation = file ? "upload" : "pick"; this.error = ""; this.render();
    try {
      if (file && !file.type.startsWith("image/")) throw new Error(__("ImageReplace.Unavailable"));
      const info = file ? await this.context.media.upload(file) : (await this.context.media.pick({ mime: "image/" }))?.[0];
      if (!info || this.destroyed || !this.editable() || this.context.siteIdentity!.get().logoId !== before) return;
      if (!info.mimeType.startsWith("image/")) throw new Error(__("ImageReplace.Unavailable"));
      this.info = info; this.checked = info.id; this.loading = false;
      changeSiteLogo(this.context.siteIdentity, id, info.id, true)(this.view.state, this.view.dispatch, this.view);
    } catch (reason) { if (!this.destroyed) this.error = reason instanceof Error ? reason.message : __("ImageReplace.Failed"); }
    finally {
      if (!this.destroyed) {
        this.operation = null; this.render();
        if (!file && this.chooseButton.isConnected && this.view.root.activeElement === this.dom.ownerDocument.body)
          this.chooseButton.focus({ preventScroll: true });
      }
    }
  }
  private readonly render = () => {
    if (this.destroyed) return;
    const active = this.dom.ownerDocument.activeElement;
    const resizeSide = active instanceof HTMLButtonElement && this.dom.contains(active) &&
      active.classList.contains("npe-site-logo-resize__handle") ? active.dataset.side : null;
    this.stopResize?.();
    this.stopResize = null;
    const snapshot = this.context.siteIdentity?.get();
    const logo = snapshot?.logoId ?? 0;
    this.dom.id = typeof this.node.attrs.anchor === "string" ? this.node.attrs.anchor : "";
    this.dom.dataset.align = String(this.node.attrs.align || "none");
    this.dom.classList.toggle("is-style-rounded", this.node.attrs.style === "rounded" || String(this.node.attrs.className ?? "").split(/\s+/).includes("is-style-rounded"));
    if (!logo) this.loading = false;
    if (logo && this.checked !== logo) {
      this.checked = logo; this.info = null; this.loading = true;
      void this.context.media.get(logo).then((info) => {
        if (this.destroyed || this.context.siteIdentity?.get().logoId !== logo) return;
        this.loading = false; this.info = info; this.render();
      }).catch(() => { if (!this.destroyed && this.context.siteIdentity?.get().logoId === logo) { this.loading = false; this.error = __("ImageReplace.Failed"); this.render(); } });
    }
    const info = logo ? this.info : null;
    const { canPick, canUpload } = this.context.media;
    const placeholder = this.editable() && (canPick || canUpload) ? this.chooseButton : this.staticPlaceholder;
    // 保留选择按钮和文件输入框，让媒体窗口关闭时能回到原先的入口。
    for (const child of [...this.dom.children]) if (child !== this.input && (info || child !== placeholder)) child.remove();
    if (info) {
      const frame = el("span", "npe-site-logo__image"); this.dom.prepend(frame);
      const img = el("img", "custom-logo"); img.src = info.url; img.alt = info.alt; img.draggable = false;
      img.style.width = `${Number(this.node.attrs.width) > 0 ? this.node.attrs.width : siteLogoDefaultWidth}px`;
      const svg = imageDuotone(img, "core/site-logo", this.node.attrs, this.context.events);
      if (this.node.attrs.isLink !== false) {
        const link = el("a"); link.href = snapshot?.url || "/"; link.target = String(this.node.attrs.linkTarget || "_self");
        link.addEventListener("click", (event) => event.preventDefault()); link.append(img); frame.append(link);
      } else frame.append(img);
      if (svg) this.dom.insertBefore(svg, this.input);
      if (this.view.editable) this.stopResize = attachSiteLogoResize(this.view, this.node, frame, img);
      if (resizeSide)
        queueMicrotask(() => frame.querySelector<HTMLButtonElement>(`.npe-site-logo-resize__handle[data-side="${resizeSide}"]`)
          ?.focus({ preventScroll: true }));
    } else {
      if (placeholder === this.chooseButton) {
        this.chooseButton.setAttribute("aria-label", __("SiteLogo.Choose"));
        if (canPick) this.chooseButton.setAttribute("aria-haspopup", "dialog");
        else this.chooseButton.removeAttribute("aria-haspopup");
        if (this.operation) this.chooseButton.setAttribute("aria-disabled", "true");
        else this.chooseButton.removeAttribute("aria-disabled");
      }
      if (placeholder.parentNode !== this.dom) this.dom.prepend(placeholder);
      if (logo && this.checked === logo && !this.loading)
        this.dom.append(el("p", "npe-ph__hint", __("Image.ImageNotFoundItHasBeenDeletedFromTheMedia")));
    }
    if (this.operation === "upload" || this.loading || snapshot && !snapshot.loaded) { const status = el("p", "", __("Chrome.Uploading")); status.setAttribute("role", "status"); this.dom.append(status); }
    if (this.error) { const alert = el("p", "", this.error); alert.setAttribute("role", "alert"); this.dom.append(alert); }
  };
  update(node: Node) { if (node.type !== this.node.type) return false; this.node = node; this.render(); return true; }
  stopEvent(event: Event) { return event.target instanceof Element && !!event.target.closest("button, input, a"); }
  ignoreMutation() { return true; }
  destroy() { this.stopResize?.(); this.destroyed = true; this.unsubscribe(); this.context.events.removeEventListener(duotonePaletteChanged, this.render); this.context.events.removeEventListener(siteLogoMediaUpdated, this.mediaUpdated); }
}

/** 文件正文外壳：双标签由 ProseMirror 管理，预览和选择器是普通界面。 */
import { __ } from "@netpress/editor-sdk";
import type { BlockDefinition } from "../../schema/definitions";
import { NodeSelection } from "prosemirror-state";
import type { Node } from "prosemirror-model";
import type { EditorView, NodeView } from "prosemirror-view";
import { chooseFile, FILE_REPLACE_KEYS, fileWritable, fileUpdate, rememberFileMedia } from "../file";
import { safeAddress } from "../figure-html";
import { wrapperAttrs } from "../../schema/supports";
import type { ViewContext } from "./types";
import { alignMediaView, el, fileInput, placeholderBox, notice, selectOnMouseDown, uploadingOverlay } from "./chrome";
import "./file.css";

const RESIZE_KEYS = ["previewHeight"] as const;

export class FileView implements NodeView {
  readonly dom = el("div", "wp-block-file npe-file");
  readonly contentDOM = el("div", "npe-file__labels");
  private chrome = el("div", "npe-file__chrome");
  private input: HTMLInputElement;
  private original: Node | null = null;
  private checked: number | null = null;
  private missing = false;
  private dead = false;
  private resizeAbort: AbortController | null = null;
  private controls = { upload: false, pick: false, resize: false };
  private readonly editabilityObserver = new MutationObserver(() => this.refreshControls());

  constructor(private node: Node, private view: EditorView, private getPos: () => number | undefined, private context: ViewContext, private definition?: BlockDefinition) {
    this.chrome.contentEditable = "false";
    selectOnMouseDown(this.chrome, view, getPos);
    this.input = fileInput("*", false, files => { if (files[0] && this.original) void chooseFile(view, this.original, context.media, context.announce, files[0]); });
    this.dom.append(this.chrome, this.contentDOM, this.input);
    this.dom.addEventListener("click", event => { if (event.target instanceof Element && event.target.closest("a")) event.preventDefault(); });
    this.refreshAppearance();
    this.refresh();
    // 首次构造尚未挂载 ProseMirror 文档视图。挂载后重新检查入口。
    if (view.isDestroyed) queueMicrotask(this.refreshControls);
    // 整体切换只读不会改文件节点，因此 ProseMirror 可能跳过节点更新。
    this.editabilityObserver.observe(view.dom, { attributes: true, attributeFilter: ["contenteditable"] });
    context.media.changes?.addEventListener("change", this.refreshControls);
  }
  update(node: Node): boolean {
    if (node.type !== this.node.type || node.attrs.id !== this.node.attrs.id) return false;
    const changed = node.attrs !== this.node.attrs;
    if (node.attrs.media !== this.node.attrs.media) this.missing = false;
    this.node = node;
    if (changed) {
      this.refreshAppearance();
      this.refresh();
    } else {
      this.refreshControls();
      this.chrome.querySelector("object")?.setAttribute("aria-label", node.firstChild?.textContent || "PDF embed");
    }
    return true;
  }
  private select(): void {
    const pos = this.getPos();
    if (pos !== undefined) this.view.dispatch(this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos)));
  }
  private availableControls() {
    const href = this.node.attrs.href;
    const replace = !href && fileWritable(this.view, this.node, FILE_REPLACE_KEYS, true);
    return {
      upload: replace && this.context.media.canUpload,
      pick: replace && this.context.media.canPick,
      resize: !!href && this.node.attrs.displayPreview === true && fileWritable(this.view, this.node, RESIZE_KEYS, true),
    };
  }
  private readonly refreshControls = (): void => {
    if (this.dead || this.view.isDestroyed) return;
    const next = this.availableControls();
    if (next.upload !== this.controls.upload || next.pick !== this.controls.pick || next.resize !== this.controls.resize)
      this.refresh(next);
  };
  private refreshAppearance(): void {
    alignMediaView(this.dom, this.node.attrs.align);
    const definition = this.definition;
    if (definition) {
      const attrs = wrapperAttrs(definition, this.node.attrs);
      this.dom.className = `wp-block-file npe-file ${attrs.class ?? ""}`;
      this.dom.style.cssText = attrs.style ?? "";
    }
  }
  private refresh(controls = this.availableControls()): void {
    this.controls = controls;
    this.resizeAbort?.abort();
    this.resizeAbort = null;
    this.chrome.replaceChildren();
    const href = this.node.attrs.href;
    this.contentDOM.hidden = !href;
    if (!href) this.chrome.append(placeholderBox({
      icon: "file",
      title: __("FileBlock.Title"),
      media: true,
      hint: __("FileBlock.DropFile"),
      actions: [
        ...(controls.upload ? [{ label: __("Gallery.Upload"), primary: true, onClick: () => {
          if (!this.availableControls().upload) return;
          this.select();
          this.original = this.node;
          this.input.click();
        } }] : []),
        ...(controls.pick ? [{ label: __("Mediapicker.MediaLibrary"), onClick: () => {
          if (!this.availableControls().pick) return;
          this.select();
          void chooseFile(this.view, this.node, this.context.media, this.context.announce);
        } }] : []),
      ],
    }));
    else if (typeof href === "string" && href.startsWith("blob:")) this.chrome.append(uploadingOverlay());
    else if (this.missing) this.chrome.append(notice({ tone: "warning", text: __("FileBlock.Missing"), actions: [] }));
    else if (this.node.attrs.displayPreview === true && supportsPdf() && safeAddress(href)) {
      const preview = el("object", "wp-block-file__embed");
      preview.type = "application/pdf"; preview.data = href;
      preview.style.width = "100%"; preview.style.height = `${this.node.attrs.previewHeight ?? 600}px`;
      preview.setAttribute("aria-label", this.node.firstChild?.textContent || "PDF embed");
      preview.setAttribute("inert", "");
      this.chrome.append(preview);
      if (controls.resize) {
        const handle = el("button", "npe-file__resize");
        handle.type = "button"; handle.setAttribute("aria-label", __("FileBlock.Height"));
        handle.addEventListener("pointerdown", event => {
          if (event.button !== 0 || !fileWritable(this.view, this.node, RESIZE_KEYS, true)) return;
          event.preventDefault();
          this.select();
          this.resizeAbort?.abort(); const controller = new AbortController(); this.resizeAbort = controller;
          const start = event.clientY; const original = this.node;
          const height = original.attrs.previewHeight ?? 600; let next = height;
          window.addEventListener("pointermove", move => {
            const snapped = Math.round((height + move.clientY - start) / 10) * 10;
            next = Math.max(200, Math.min(2000, snapped));
            preview.style.height = `${next}px`;
          }, { signal: controller.signal });
          window.addEventListener("pointerup", () => {
            controller.abort();
            if (!this.dead && this.node.attrs.href === original.attrs.href && this.node.attrs.previewHeight === original.attrs.previewHeight) fileUpdate(original.attrs.id, { previewHeight: next })(this.view.state, this.view.dispatch, this.view);
            this.refresh();
          }, { once: true, signal: controller.signal });
          window.addEventListener("pointercancel", () => { controller.abort(); if (!this.dead) this.refresh(); }, { once: true, signal: controller.signal });
        });
        this.chrome.append(handle);
      }
    }
    const media = this.node.attrs.media;
    if (typeof media === "number" && media > 0 && this.checked !== media) {
      this.checked = media;
      const identity = this.node.attrs.id; const requestedHref = this.node.attrs.href;
      void this.context.media.get(media).then(info => {
        if (this.dead || this.node.attrs.id !== identity || this.node.attrs.media !== media || this.node.attrs.href !== requestedHref) return;
        this.missing = info === null;
        if (info) {
          rememberFileMedia(this.context.media, info);
          this.view.dispatch(this.view.state.tr.setMeta("fileMediaReady", media).setMeta("addToHistory", false));
          if (!this.node.attrs.href && safeAddress(info.url) && fileWritable(this.view, this.node, ["href"])) {
            const pos = this.getPos();
            if (pos !== undefined) this.view.dispatch(this.view.state.tr.setNodeMarkup(pos, undefined, { ...this.node.attrs, href: info.url }).setMeta("addToHistory", false));
          }
        }
        this.refresh();
      }).catch(() => { /* 媒体服务失败不抹除已有链接。 */ });
    }
  }
  stopEvent(event: Event): boolean { return event.target === this.input || (event.target instanceof Element && !!this.chrome.contains(event.target) && !!event.target.closest("button, input, object")); }
  ignoreMutation(mutation: Parameters<NonNullable<NodeView["ignoreMutation"]>>[0]): boolean { return mutation.type !== "selection" && !this.contentDOM.contains(mutation.target); }
  destroy(): void {
    this.dead = true;
    this.editabilityObserver.disconnect();
    this.context.media.changes?.removeEventListener("change", this.refreshControls);
    this.resizeAbort?.abort();
  }
}
/** 与公开文件预览采用相同的移动设备检测。 */
function supportsPdf(): boolean {
  const browser = navigator;
  if (browser.pdfViewerEnabled) return true;
  return !(browser.userAgent.includes("Mobi") || browser.userAgent.includes("Android") || (browser.userAgent.includes("Macintosh") && browser.maxTouchPoints > 2));
}

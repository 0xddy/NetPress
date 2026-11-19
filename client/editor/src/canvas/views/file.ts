/** 文件正文外壳：双标签由 ProseMirror 管理，预览和选择器是普通界面。 */
import { __ } from "@netpress/editor-sdk";
import type { BlockDefinition } from "../../schema/definitions";
import { NodeSelection } from "prosemirror-state";
import type { Node } from "prosemirror-model";
import type { EditorView, NodeView } from "prosemirror-view";
import {
  chooseFile, FILE_PREVIEW_HEIGHT, FILE_PREVIEW_MAX_HEIGHT, FILE_PREVIEW_MIN_HEIGHT, FILE_REPLACE_KEYS,
  fileWritable, fileUpdate, rememberFileMedia,
} from "../file";
import { blockTarget } from "../blocks";
import { safeAddress } from "../figure-html";
import { wrapperAttrs } from "../../schema/supports";
import type { ViewContext } from "./types";
import { alignMediaView, el, fileInput, placeholderBox, notice, selectOnMouseDown, uploadingOverlay } from "./chrome";
import "./file.css";
import "./image-resize.css";

const RESIZE_KEYS = ["previewHeight"] as const;
const PREVIEW_GRID = 10;

function visibleHeight(value: number): number {
  return Math.max(FILE_PREVIEW_MIN_HEIGHT, Math.min(FILE_PREVIEW_MAX_HEIGHT, value));
}

export class FileView implements NodeView {
  readonly dom = el("div", "wp-block-file npe-file");
  readonly contentDOM = el("div", "npe-file__labels");
  private chrome = el("div", "npe-file__chrome");
  private input: HTMLInputElement;
  private original: Node | null = null;
  private checked: number | null = null;
  private missing = false;
  private dead = false;
  private previewFrame: HTMLDivElement | null = null;
  private resizeHandle: HTMLButtonElement | null = null;
  private cancelResize: (() => void) | null = null;
  private wrapperClasses: string[] = [];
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
    const previous = this.node.attrs;
    const changed = node.attrs !== previous;
    const samePreview = this.previewFrame && node.attrs.media === previous.media &&
      node.attrs.href === previous.href && node.attrs.displayPreview === previous.displayPreview;
    if (node.attrs.media !== previous.media || node.attrs.href !== previous.href) this.missing = false;
    this.node = node;
    if (changed) this.refreshAppearance();
    if (changed && !samePreview) {
      this.refresh();
    } else {
      if (samePreview && node.attrs.previewHeight !== previous.previewHeight) {
        this.cancelResize?.();
        this.paintHeight(this.storedHeight);
      }
      this.refreshControls();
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
    this.dom.toggleAttribute("data-npe-file-editable", this.view.editable);
    const next = this.availableControls();
    if (next.upload === this.controls.upload && next.pick === this.controls.pick && next.resize === this.controls.resize) return;
    if (!this.previewFrame) { this.refresh(next); return; }
    this.controls = next;
    this.updateResizeHandle();
  };
  private refreshAppearance(): void {
    this.dom.toggleAttribute("data-npe-file-editable", this.view.editable);
    alignMediaView(this.dom, this.node.attrs.align);
    const definition = this.definition;
    if (definition) {
      const attrs = wrapperAttrs(definition, this.node.attrs);
      this.dom.classList.remove(...this.wrapperClasses);
      this.wrapperClasses = attrs.class?.split(/\s+/).filter(Boolean) ?? [];
      this.dom.classList.add(...this.wrapperClasses);
      this.dom.style.cssText = attrs.style ?? "";
    }
  }
  private get storedHeight(): number {
    return this.node.attrs.previewHeight ?? FILE_PREVIEW_HEIGHT;
  }
  private paintHeight(height: number): void {
    const bounded = visibleHeight(height);
    if (this.previewFrame) this.previewFrame.style.height = `${bounded}px`;
    this.resizeHandle?.setAttribute("aria-valuenow", String(bounded));
  }
  private updateResizeHandle(): void {
    const frame = this.previewFrame;
    if (!frame) return;
    if (!this.controls.resize) {
      this.cancelResize?.();
      this.resizeHandle?.remove();
      this.resizeHandle = null;
      return;
    }
    if (this.resizeHandle) return;
    const handle = el("button", "npe-file__resize npe-image-resize__handle npe-image-resize__handle--bottom");
    this.resizeHandle = handle;
    handle.type = "button";
    handle.setAttribute("role", "slider");
    handle.setAttribute("aria-label", __("FileBlock.Height"));
    handle.setAttribute("aria-orientation", "vertical");
    handle.setAttribute("aria-valuemin", String(FILE_PREVIEW_MIN_HEIGHT));
    handle.setAttribute("aria-valuemax", String(FILE_PREVIEW_MAX_HEIGHT));
    frame.append(handle);
    this.paintHeight(this.storedHeight);
    const writable = () => frame === this.previewFrame && this.resizeHandle === handle && !this.dead &&
      blockTarget(this.view.state)?.node.attrs.id === this.node.attrs.id &&
      fileWritable(this.view, this.node, RESIZE_KEYS, true);
    const commit = (height: number) => {
      if (!writable() || height === this.storedHeight) return;
      fileUpdate(this.node.attrs.id, { previewHeight: height })(this.view.state, this.view.dispatch, this.view);
    };
    handle.addEventListener("pointerdown", event => {
      if (event.button !== 0 || event.isPrimary === false || !writable()) return;
      event.preventDefault();
      event.stopPropagation();
      this.cancelResize?.();
      const { pointerId, clientY } = event;
      const initial = this.storedHeight;
      const displayed = visibleHeight(initial);
      const controller = new AbortController();
      const options = { signal: controller.signal };
      const win = frame.ownerDocument.defaultView;
      handle.setPointerCapture(pointerId);
      const projected = (next: PointerEvent) => next.clientY === clientY ? displayed :
        visibleHeight(Math.round((displayed + next.clientY - clientY) / PREVIEW_GRID) * PREVIEW_GRID);
      const stop = () => {
        this.cancelResize = null;
        controller.abort();
        if (handle.hasPointerCapture(pointerId)) handle.releasePointerCapture(pointerId);
        this.paintHeight(this.storedHeight);
      };
      const cancel = (next: PointerEvent) => { if (next.pointerId === pointerId) stop(); };
      this.cancelResize = stop;
      handle.addEventListener("pointermove", next => {
        if (next.pointerId !== pointerId) return;
        if (!writable()) { stop(); return; }
        this.paintHeight(projected(next));
      }, options);
      handle.addEventListener("pointerup", next => {
        if (next.pointerId !== pointerId) return;
        const height = projected(next);
        stop();
        // 旧文档的值可超出画布限高，原版提交实际拖动产生的差量。
        if (height !== displayed) commit(Math.trunc(initial + height - displayed));
      }, options);
      handle.addEventListener("pointercancel", cancel, options);
      handle.addEventListener("lostpointercapture", cancel, options);
      win?.addEventListener("blur", stop, options);
      win?.addEventListener("keydown", key => {
        if (key.key !== "Escape") return;
        key.preventDefault();
        key.stopPropagation();
        stop();
      }, { ...options, capture: true });
    });
    handle.addEventListener("keydown", event => {
      if (!writable() || this.cancelResize || !["ArrowUp", "ArrowDown", "Home", "End"].includes(event.key)) return;
      event.preventDefault();
      event.stopPropagation();
      const delta = (event.key === "ArrowUp" ? -1 : 1) * PREVIEW_GRID * (event.shiftKey ? 10 : 1);
      commit(event.key === "Home" ? FILE_PREVIEW_MIN_HEIGHT : event.key === "End" ? FILE_PREVIEW_MAX_HEIGHT :
        visibleHeight(visibleHeight(this.storedHeight) + delta));
    });
  }
  private refresh(controls = this.availableControls()): void {
    this.controls = controls;
    this.cancelResize?.();
    this.previewFrame = null;
    this.resizeHandle = null;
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
      this.previewFrame = el("div", "npe-file__preview-frame");
      const preview = el("object", "wp-block-file__embed");
      preview.type = "application/pdf"; preview.data = href;
      preview.setAttribute("aria-label", __("FileBlock.PreviewLabel"));
      this.previewFrame.append(preview, el("div", "npe-file__preview-mask"));
      this.chrome.append(this.previewFrame);
      this.paintHeight(this.storedHeight);
      this.updateResizeHandle();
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
        if (this.missing) this.refresh();
      }).catch(() => { /* 媒体服务失败不抹除已有链接。 */ });
    }
  }
  stopEvent(event: Event): boolean { return event.target === this.input || (event.target instanceof Element && !!this.chrome.contains(event.target) && !!event.target.closest("button, input, object")); }
  ignoreMutation(mutation: Parameters<NonNullable<NodeView["ignoreMutation"]>>[0]): boolean { return mutation.type !== "selection" && !this.contentDOM.contains(mutation.target); }
  destroy(): void {
    this.dead = true;
    this.editabilityObserver.disconnect();
    this.context.media.changes?.removeEventListener("change", this.refreshControls);
    this.cancelResize?.();
  }
}
/** 与公开文件预览采用相同的移动设备检测。 */
function supportsPdf(): boolean {
  const browser = navigator;
  if (browser.pdfViewerEnabled) return true;
  return !(browser.userAgent.includes("Mobi") || browser.userAgent.includes("Android") || (browser.userAgent.includes("Macintosh") && browser.maxTouchPoints > 2));
}

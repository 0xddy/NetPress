/** 图库以真正的图片子区块编辑；总说明始终是最后一个富文本节点。 */
import { __, sprintf, previewKey } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection, type Command } from "prosemirror-state";
import type { EditorView, NodeView } from "prosemirror-view";
import { imageAttrsFrom, type MediaInfo } from "../../media/service";
import { nodeName, clampColumns } from "../../schema/schema";
import { findById, newId } from "../../serialize/ids";
import { galleryImageLinkAttrs } from "../../toolbar/gallery-links";
import { attachedGallery, gallerySourceCommand, galleryImageSettingsAttrs } from "../../inspector/gallery-settings";
import { blockOf, type Codec } from "../../serialize/json";
import { queryContext, queryContextItems, queryPreviewBlock } from "../query";
import { safeAddress } from "../figure-html";
import "./gallery.css";
import { parseInline } from "../../serialize/inline";
import { canInsertChildren, canMoveBlock, canRemoveBlock } from "../locks";
import { ImageView } from "./image";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { wrapperAttrs } from "../../schema/supports";
import { canvasPalette } from "./image-duotone";
import {
  button,
  el,
  fileInput,
  iconButton,
  inChrome,
  placeholderBox,
  uploadingOverlay,
} from "./chrome";
import type { ViewContext } from "./types";

const changedEvent = "npe:gallery-children-changed";
interface Pending {
  readonly key: number;
  readonly name: string;
  readonly controller: AbortController;
}
let pendingSeq = 0;

/** 按父图库稳定 ID 追加媒体，供媒体入口和工具栏共用。 */
export function addGalleryImages(
  id: string,
  chosen: readonly MediaInfo[],
  themeLightboxEnabled = false,
): Command {
  return (state, dispatch) => {
    const live = findById(state.doc, id);
    const type = state.schema.nodes[nodeName("core/image")];
    if (
      !live ||
      live.node.type.name !== nodeName("core/gallery") ||
      !type ||
      attachedGallery(live.node) ||
      !canInsertChildren(state, live.pos)
    )
      return false;
    const images = chosen
      .filter((info) => info.mimeType.startsWith("image/"))
      .map((info) => {
        const base = { ...imageAttrsFrom(info), id: newId(), alt: info.alt };
        const attrs = {
          ...base,
          ...galleryImageLinkAttrs(live.node.attrs.linkTo, base, info, themeLightboxEnabled),
          ...galleryImageSettingsAttrs(
            {
              sizeSlug: live.node.attrs.sizeSlug,
              aspectRatio: live.node.attrs.aspectRatio,
              linkTarget: live.node.attrs.linkTarget,
            },
            info,
          ),
        };
        const shell = type.create(attrs);
        return type.create(attrs, parseInline(type.schema, info.caption ?? "", shell));
      });
    if (!images.length) return false;
    const at = live.pos + live.node.nodeSize - 1 - (live.node.lastChild?.nodeSize ?? 0);
    dispatch?.(state.tr.insert(at, images));
    return true;
  };
}

/** 图库外壳只管理媒体入口；ProseMirror 自己管理整个子树。 */
export class GalleryView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement;
  private readonly chrome: HTMLElement;
  private readonly input: HTMLInputElement;
  private node: Node;
  private destroyed = false;
  private pickVersion = 0;
  private pending: Pending[] = [];
  private readonly preview = el("div", "npe-gallery__dynamic");
  private previewKey = "";
  private previewController?: AbortController;
  private readonly unsubscribe: (() => void) | undefined;

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
    private readonly definition: BlockDefinition = CORE_BLOCKS.find((item) => item.name === "core/gallery")!,
    private readonly codec?: Codec,
  ) {
    this.node = node;
    this.dom = el("figure", "npe-gallery np-gallery");
    this.contentDOM = el("div", "npe-gallery__grid");
    this.chrome = el("div", "npe-gallery__media");
    this.chrome.contentEditable = "false";
    this.input = fileInput("image/*", true, (files) => this.upload(files));
    this.preview.contentEditable = "false";
    this.preview.addEventListener("click", event => event.preventDefault());
    this.preview.addEventListener("mousedown", event => { event.preventDefault(); const pos = this.getPos(); if (pos !== undefined && !this.destroyed) this.view.dispatch(this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos))); });
    this.dom.append(this.preview, this.contentDOM, this.chrome, this.input);
    this.unsubscribe = context.plugins?.preview.subscribe?.(this.refreshPreview);
    context.media.changes?.addEventListener("change", this.mediaChanged);
    view.dom.addEventListener("npe:layout", this.refreshPreview);
    // 先于画布的通用文件插件处理，避免把图库粘贴变成顶层图片。
    this.view.dom.addEventListener("paste", this.pasteFiles, true);
    this.dom.addEventListener("drop", this.receiveFiles, true);
    this.dom.addEventListener("dragover", this.dragOver);
    this.render();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.render();
    return true;
  }

  stopEvent(event: Event): boolean {
    return event.target === this.input || inChrome(event, this.chrome);
  }

  ignoreMutation(mutation: { type: string; target: globalThis.Node }): boolean {
    if (mutation.type === "selection") return false;
    return !this.contentDOM.contains(mutation.target);
  }

  destroy(): void {
    this.destroyed = true;
    this.pickVersion++;
    this.previewController?.abort(); this.unsubscribe?.();
    this.context.media.changes?.removeEventListener("change", this.mediaChanged);
    this.view.dom.removeEventListener("npe:layout", this.refreshPreview);
    for (const entry of this.pending) entry.controller.abort();
    this.view.dom.removeEventListener("paste", this.pasteFiles, true);
    this.dom.removeEventListener("drop", this.receiveFiles, true);
    this.dom.removeEventListener("dragover", this.dragOver);
  }

  private live(): { node: Node; pos: number } | null {
    if (this.destroyed || !this.view.editable) return null;
    const pos = this.getPos();
    if (pos === undefined) return null;
    const node = this.view.state.doc.nodeAt(pos);
    return node?.type === this.node.type && node.attrs.id === this.node.attrs.id
      ? { node, pos }
      : null;
  }

  private canAdd(): boolean {
    const live = this.live();
    return !!live && !attachedGallery(live.node) && canInsertChildren(this.view.state, live.pos);
  }

  private render(): void {
    const attrs = wrapperAttrs(this.definition, this.node.attrs);
    const selected = this.dom.classList.contains("ProseMirror-selectednode");
    this.dom.className = `npe-gallery np-gallery ${attrs.class ?? ""}${selected ? " ProseMirror-selectednode" : ""}`;
    this.dom.style.cssText = attrs.style ?? "";
    this.dom.id = attrs.id ?? "";
    this.dom.dataset.block = this.definition.name;
    const empty = this.node.childCount <= 1 && this.pending.length === 0;
    this.dom.dataset.state = empty ? "empty" : "ready";
    this.dom.dataset.columns = String(
      clampColumns(this.node.attrs.columns, this.node.childCount - 1),
    );
    this.dom.classList.toggle("is-cropped", this.node.attrs.imageCrop !== false);
    this.chrome.replaceChildren();
    const dynamic = attachedGallery(this.node);
    this.dom.dataset.dynamic = String(dynamic);
    this.preview.hidden = !dynamic;
    if (dynamic) { this.refreshPreview(); return; }
    this.previewController?.abort(); this.previewKey = ""; this.preview.replaceChildren();
    if (empty) this.chrome.appendChild(this.emptyBox());
    else {
      for (const entry of this.pending) {
        const cell = el("figure", "npe-gallery__item");
        cell.dataset.state = "uploading";
        cell.dataset.pending = String(entry.key);
        cell.title = entry.name;
        cell.appendChild(uploadingOverlay());
        this.chrome.appendChild(cell);
      }
      const add = this.addCell();
      if (add) this.chrome.appendChild(add);
    }
    for (const item of this.chrome.querySelectorAll<HTMLButtonElement>("button"))
      item.disabled = !this.canAdd();
    queueMicrotask(() => {
      if (!this.destroyed) this.context.events.dispatchEvent(new Event(changedEvent));
    });
  }

  private emptyBox(): HTMLElement {
    const { media } = this.context;
    const actions = [];
    const host = this.context.plugins?.preview.getContext?.() ?? this.context.plugins?.host;
    if (host?.contentType) actions.push({ label: __("Gallery.UseAttachedImages"), onClick: () => {
      const live = this.live();
      if (live) gallerySourceCommand(String(live.node.attrs.id), { source: "core/attached-media" })(this.view.state, this.view.dispatch, this.view);
    } });
    if (media.canPick)
      actions.push({
        label: __("Gallery.SelectImage"),
        primary: true,
        onClick: () => void this.pick(),
      });
    if (media.canUpload)
      actions.push({ label: __("Gallery.Upload"), onClick: () => this.input.click() });
    return placeholderBox({
      icon: "gallery",
      title: __("Gallery.Gallery"),
      hint:
        actions.length === 0
          ? __("Gallery.AddImagesInTheInspectorOnTheRight")
          : __("Gallery.YouCanAlsoDragInSeveralImagesAtOnce"),
      actions,
    });
  }

  private readonly refreshPreview = () => {
    if (this.destroyed || !attachedGallery(this.node) || !this.codec) return;
    const client = this.context.plugins?.preview;
    const ctx = client?.getContext?.() ?? this.context.plugins?.host;
    const query = queryContext(this.view.state, this.getPos());
    const raw = blockOf(this.codec, this.node), block = query ? queryPreviewBlock(this.codec, query, raw) : raw;
    const indices: number[] = []; for (let item = query; item; item = item.parent) indices.push(item.index);
    const key = JSON.stringify([previewKey(block), indices, ctx]);
    if (key === this.previewKey) return;
    this.previewKey = key; this.previewController?.abort();
    this.preview.replaceChildren(); delete this.dom.dataset.npPostId;
    if (!client) return;
    const controller = new AbortController(); this.previewController = controller;
    const valid = () => { const pos = this.getPos(); return !controller.signal.aborted && !this.destroyed && !this.view.isDestroyed && pos !== undefined && key === this.previewKey && this.view.state.doc.nodeAt(pos)?.attrs.id === this.node.attrs.id; };
    void client.render(block, controller.signal).then(result => {
      if (!valid()) return;
      let html = result.html;
      if (query) { const items = queryContextItems(html, query); html = items[Math.min(query.index, items.length - 1)]?.innerHTML ?? ""; }
      const template = document.createElement("template"); template.innerHTML = html;
      const gallery = template.content.querySelector<HTMLElement>(".np-gallery");
      if (!gallery) return;
      this.dom.dataset.npPostId = gallery.dataset.npPostId ?? "";
      // 动态媒体只保留图片与说明，不安装服务端事件/交互。
      for (const element of Array.from(gallery.querySelectorAll("*"))) {
        if (!["FIGURE", "IMG", "A", "FIGCAPTION", "P", "SPAN", "STRONG", "EM", "BR"].includes(element.tagName)) { element.remove(); continue; }
        for (const attr of Array.from(element.attributes)) if (attr.name.startsWith("on") || ["srcdoc", "srcset", "contenteditable", "target", "ping"].includes(attr.name) || (["href", "src"].includes(attr.name) && !safeAddress(attr.value, attr.name === "href"))) element.removeAttribute(attr.name);
      }
      gallery.querySelector(":scope > figcaption")?.remove();
      this.preview.style.gridTemplateColumns = `repeat(${clampColumns(this.node.attrs.columns, gallery.querySelectorAll("img").length)}, minmax(0, 1fr))`;
      const styles = document.createElement("style"); styles.textContent = result.styles?.join("\n") ?? "";
      this.preview.replaceChildren(styles, ...Array.from(gallery.childNodes));
    }, () => { if (valid()) this.preview.textContent = __("Gallery.AttachedImagesFailed"); });
  };
  private readonly mediaChanged = () => { this.previewKey = ""; this.refreshPreview(); };

  private addCell(): HTMLElement | null {
    const { media } = this.context;
    if (!media.canPick && !media.canUpload) return null;
    const cell = el("div", "npe-gallery__add");
    if (media.canPick)
      cell.appendChild(
        button({ label: __("Common.Add"), icon: "plus", onClick: () => void this.pick() }),
      );
    if (media.canUpload)
      cell.appendChild(button({ label: __("Gallery.Upload"), onClick: () => this.input.click() }));
    return cell;
  }

  /** 在总说明前插入完整图片节点，保留相邻子图和总说明的全部内容。 */
  private append(chosen: readonly MediaInfo[]): boolean {
    const live = this.live();
    if (!live || !this.canAdd()) return false;
    const palette = canvasPalette(this.context.events);
    const themeLightboxEnabled =
      !!palette && "imageLightboxEnabled" in palette && palette.imageLightboxEnabled === true;
    return addGalleryImages(
      live.node.attrs.id as string,
      chosen,
      themeLightboxEnabled,
    )(this.view.state, this.view.dispatch);
  }

  private async pick(): Promise<void> {
    if (!this.context.media.canPick || !this.canAdd()) return;
    const version = ++this.pickVersion;
    try {
      const chosen = await this.context.media.pick({ mime: "image/", multiple: true });
      if (version !== this.pickVersion || !chosen?.length || !this.append(chosen)) return;
      this.context.announce(
        chosen.length === 1
          ? __("Gallery.ImageAdded")
          : sprintf(__("Gallery.AddedImages"), chosen.length),
      );
    } catch (error: unknown) {
      if (!this.destroyed && version === this.pickVersion)
        this.context.announce(error instanceof Error ? error.message : __("Files.UploadFailed"));
    }
  }

  private readonly pasteFiles = (event: ClipboardEvent): void => {
    const live = this.live();
    const { selection } = this.view.state;
    if (!live || selection.from < live.pos || selection.to > live.pos + live.node.nodeSize) return;
    this.receiveFiles(event);
  };

  private readonly receiveFiles = (event: Event): void => {
    const transfer =
      event.type === "paste"
        ? (event as ClipboardEvent).clipboardData
        : (event as DragEvent).dataTransfer;
    const files = [...(transfer?.files ?? [])].filter((file) => file.type.startsWith("image/"));
    if (!files.length) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    this.upload(files);
  };

  private readonly dragOver = (event: DragEvent): void => {
    if ([...(event.dataTransfer?.types ?? [])].includes("Files")) event.preventDefault();
  };

  private upload(files: readonly File[]): void {
    if (!this.canAdd()) return;
    if (!this.context.media.canUpload) {
      this.context.announce(__("Files.YouDoNotHavePermissionToUploadMedia"));
      return;
    }
    for (const file of files.filter((item) => item.type.startsWith("image/"))) this.uploadOne(file);
  }

  private uploadOne(file: File): void {
    const entry: Pending = {
      key: ++pendingSeq,
      name: file.name,
      controller: new AbortController(),
    };
    this.pending = [...this.pending, entry];
    this.render();
    void this.context.media
      .upload(file, undefined, { signal: entry.controller.signal })
      .then((info) => {
        this.pending = this.pending.filter((item) => item !== entry);
        if (this.destroyed) return;
        if (this.append([info]))
          this.context.announce(sprintf(__("Files.Uploaded"), info.fileName || file.name));
        this.render();
      })
      .catch((error: unknown) => {
        this.pending = this.pending.filter((item) => item !== entry);
        if (this.destroyed) return;
        this.render();
        this.context.announce(error instanceof Error ? error.message : __("Files.UploadFailed"));
      });
  }
}

/** 复用单图的选择、说明、替换及媒体解析，只为图库加结构操作。 */
class GalleryImageView extends ImageView {
  private disposed = false;
  private readonly actions: HTMLElement;
  private readonly left: HTMLButtonElement;
  private readonly right: HTMLButtonElement;
  private readonly removeButton: HTMLButtonElement;
  constructor(
    node: Node,
    private readonly galleryView: EditorView,
    private readonly imagePos: () => number | undefined,
    private readonly galleryContext: ViewContext,
    definition?: BlockDefinition,
  ) {
    super(node, galleryView, imagePos, galleryContext, definition);
    this.dom.classList.add("npe-gallery__item");
    this.actions = el("span", "npe-gallery__acts");
    this.actions.contentEditable = "false";
    this.left = iconButton(__("Gallery.MoveLeft"), "chevron-left", () => this.move(-1));
    this.right = iconButton(__("Gallery.MoveRight"), "chevron-right", () => this.move(1));
    this.removeButton = iconButton(__("MediaControl.Remove"), "close", () => this.removeImage());
    this.actions.append(this.left, this.right, this.removeButton);
    this.dom.appendChild(this.actions);
    galleryContext.events.addEventListener(changedEvent, this.refreshControls);
    this.refreshControls();
    if (
      node.attrs.media &&
      !node.attrs.src &&
      !node.attrs.url &&
      node.attrs.alt == null &&
      node.attrs.isDecorative !== true
    ) {
      const id = node.attrs.id;
      const media = node.attrs.media;
      void galleryContext.media
        .get(media as number)
        .then((info) => {
          const location = this.location();
          if (
            !info ||
            !location ||
            location.node.attrs.id !== id ||
            location.node.attrs.media !== media ||
            location.node.attrs.alt != null ||
            location.node.attrs.isDecorative === true
          )
            return;
          galleryView.dispatch(
            galleryView.state.tr.setNodeMarkup(location.pos, undefined, {
              ...location.node.attrs,
              alt: info.alt,
            }),
          );
        })
        .catch(() => undefined);
    }
  }

  override update(node: Node): boolean {
    const result = super.update(node);
    if (result) this.refreshControls();
    return result;
  }

  override stopEvent(event: Event): boolean {
    return inChrome(event, this.actions) || super.stopEvent(event);
  }

  override destroy(): void {
    this.disposed = true;
    this.galleryContext.events.removeEventListener(changedEvent, this.refreshControls);
    super.destroy();
  }

  private location() {
    if (this.disposed) return null;
    const pos = this.imagePos();
    if (pos === undefined) return null;
    const { doc } = this.galleryView.state;
    const $pos = doc.resolve(pos);
    if ($pos.parent.type.name !== nodeName("core/gallery")) return null;
    const node = doc.nodeAt(pos);
    if (!node || node.type.name !== nodeName("core/image")) return null;
    return { pos, node, parent: $pos.parent, index: $pos.index() };
  }

  private readonly refreshControls = (): void => {
    const location = this.location();
    if (!location) return;
    const { pos, node, parent, index } = location;
    this.dom.dataset.media = String(node.attrs.media ?? "");
    const editable = this.galleryView.editable;
    const movable = editable && canMoveBlock(this.galleryView.state, pos);
    this.left.disabled =
      !movable ||
      index === 0 ||
      !canMoveBlock(this.galleryView.state, pos - (parent.maybeChild(index - 1)?.nodeSize ?? 0));
    this.right.disabled =
      !movable || index >= parent.childCount - 2 || !canMoveBlock(this.galleryView.state, pos + node.nodeSize);
    this.removeButton.disabled = !editable || !canRemoveBlock(this.galleryView.state, pos);
  };

  private move(dir: -1 | 1): void {
    this.refreshControls();
    if ((dir < 0 ? this.left : this.right).disabled) return;
    const location = this.location();
    if (!location) return;
    const { node, pos, parent, index } = location;
    const adjacent = parent.child(index + dir);
    const from = dir < 0 ? pos - adjacent.nodeSize : pos;
    const to = dir < 0 ? pos + node.nodeSize : pos + node.nodeSize + adjacent.nodeSize;
    const tr = this.galleryView.state.tr.replaceWith(
      from,
      to,
      dir < 0 ? [node, adjacent] : [adjacent, node],
    );
    tr.setSelection(NodeSelection.create(tr.doc, dir < 0 ? from : from + adjacent.nodeSize));
    this.galleryView.dispatch(tr);
    this.galleryContext.announce(dir < 0 ? __("Gallery.MovedLeft") : __("Gallery.MovedRight"));
  }

  private removeImage(): void {
    this.refreshControls();
    const location = this.location();
    if (!location || this.removeButton.disabled) return;
    this.galleryView.dispatch(
      this.galleryView.state.tr.delete(location.pos, location.pos + location.node.nodeSize),
    );
    this.galleryContext.announce(__("Gallery.Removed"));
  }
}

export function galleryView(context: ViewContext, definition?: BlockDefinition, codec?: Codec) {
  return (node: Node, view: EditorView, getPos: () => number | undefined) =>
    new GalleryView(node, view, getPos, context, definition, codec);
}

/** 同一图片节点在图库内也保留独立的 NodeView 和编辑选区。 */
export function galleryAwareImageView(context: ViewContext, definition?: BlockDefinition) {
  return (node: Node, view: EditorView, getPos: () => number | undefined) => {
    const pos = getPos();
    return pos !== undefined &&
      view.state.doc.resolve(pos).parent.type.name === nodeName("core/gallery")
      ? new GalleryImageView(node, view, getPos, context, definition)
      : new ImageView(node, view, getPos, context, definition);
  };
}

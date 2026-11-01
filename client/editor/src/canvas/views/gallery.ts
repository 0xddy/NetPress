/**
 * 图集的节点视图（第 7 周）。结构照 image.ts：dom / chrome（网格，contenteditable=false）/ contentDOM（说明）。
 * 两个状态按属性算出来，不另存：
 * - 空态：items 为空 → 虚线框，「选择图片 / 上传」，提示能一起拖进来；
 * - 正常：每个媒体 ID 一个方格（正方形裁切，与前台一致），格子上悬停 / 聚焦出「左移 / 右移 / 移除」，
 *   最后一格是虚线的「添加」。
 * 唯一的本地状态是「正在上传的那几个格子」——文件还没传完，没有媒体 ID 可以写进文档。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import type { EditorView, NodeView } from "prosemirror-view";
import type { MediaInfo } from "../../media/service";
import { clampColumns } from "../../schema/schema";
import { iconSvg } from "../../ui/icon";
import {
  button,
  el,
  fileInput,
  iconButton,
  inChrome,
  placeholderBox,
  uploadingOverlay,
  selectOnMouseDown,
} from "./chrome";
import type { ViewContext } from "./types";

/** 正在上传的一个格子（上传完就变成 items 里的一个 ID）。 */
interface Pending {
  readonly key: number;
  readonly name: string;
}

let pendingSeq = 0;

/** 图集节点视图。 */
export class GalleryView implements NodeView {
  readonly dom: HTMLElement;
  readonly contentDOM: HTMLElement;
  private readonly chrome: HTMLElement;
  private readonly input: HTMLInputElement;
  private node: Node;
  private destroyed = false;
  /** 查过的媒体：ID → 信息（null = 媒体库里没有）。 */
  private readonly found = new Map<number, MediaInfo | null>();
  /** 正在查的媒体 ID（别重复查）。 */
  private readonly loading = new Set<number>();
  private pending: Pending[] = [];

  constructor(
    node: Node,
    private readonly view: EditorView,
    private readonly getPos: () => number | undefined,
    private readonly context: ViewContext,
  ) {
    this.node = node;
    this.dom = el("figure", "npe-gallery np-gallery");
    this.chrome = el("div", "npe-gallery__grid");
    selectOnMouseDown(this.chrome, view, getPos);
    this.chrome.setAttribute("contenteditable", "false");
    this.contentDOM = el("figcaption", "npe-caption");
    this.input = fileInput("image/*", true, (files) => this.upload(files));
    this.dom.appendChild(this.chrome);
    this.dom.appendChild(this.contentDOM);
    this.dom.appendChild(this.input);
    this.render();
  }

  update(node: Node): boolean {
    if (node.type !== this.node.type) return false;
    const changed = node.attrs !== this.node.attrs && !sameAttrs(node.attrs, this.node.attrs);
    this.node = node;
    if (changed) this.render();
    return true;
  }

  stopEvent(event: Event): boolean {
    // 格子上的小按钮与文件框自己处理；格子本身交给 ProseMirror（点一下选中整块、能拖）
    if (event.target === this.input) return true;
    return (
      inChrome(event, this.chrome) &&
      event.target instanceof Element &&
      event.target.closest("button, input, a") !== null
    );
  }

  ignoreMutation(mutation: { type: string; target: globalThis.Node }): boolean {
    if (mutation.type === "selection") return false;
    return !this.contentDOM.contains(mutation.target);
  }

  destroy(): void {
    this.destroyed = true;
  }

  /** 媒体 ID 列表（不是数字的都丢掉）。 */
  private items(): number[] {
    const value = this.node.attrs.items;
    if (!Array.isArray(value)) return [];
    return value.filter((item): item is number => typeof item === "number" && item > 0);
  }

  private render(): void {
    const items = this.items();
    const empty = items.length === 0 && this.pending.length === 0;
    this.dom.dataset.state = empty ? "empty" : "ready";
    this.dom.dataset.columns = String(clampColumns(this.node.attrs.columns));
    this.chrome.replaceChildren();
    if (empty) {
      this.chrome.appendChild(this.emptyBox());
      return;
    }
    items.forEach((id, index) => this.chrome.appendChild(this.cell(id, index, items.length)));
    for (const entry of this.pending) this.chrome.appendChild(this.pendingCell(entry));
    const add = this.addCell();
    if (add) this.chrome.appendChild(add);
    this.fetchMissing(items);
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
    const hint =
      actions.length === 0
        ? __("Gallery.AddImagesInTheInspectorOnTheRight")
        : __("Gallery.YouCanAlsoDragInSeveralImagesAtOnce");
    return placeholderBox({ icon: "gallery", title: __("Gallery.Gallery"), hint, actions });
  }

  /** 一个媒体的格子。 */
  private cell(id: number, index: number, count: number): HTMLElement {
    const cell = el("figure", "npe-gallery__item");
    cell.dataset.media = String(id);
    const info = this.found.get(id);
    if (info === undefined) {
      // 还在查媒体库：先留一个空格子，查到了再画
      cell.dataset.state = "loading";
    } else if (info === null) {
      cell.dataset.state = "missing";
      const miss = el("span", "npe-gallery__miss");
      miss.appendChild(iconSvg("warning", 16));
      miss.appendChild(el("span", "npe-gallery__miss-text", __("Gallery.NotFound")));
      cell.appendChild(miss);
    } else {
      const img = el("img");
      img.src = info.url;
      img.alt = info.alt;
      img.draggable = false;
      cell.appendChild(img);
    }
    const actions = el("span", "npe-gallery__acts");
    const left = iconButton(__("Gallery.MoveLeft"), "chevron-left", () => this.move(index, -1));
    left.disabled = index === 0;
    const right = iconButton(__("Gallery.MoveRight"), "chevron-right", () => this.move(index, 1));
    right.disabled = index === count - 1;
    actions.appendChild(left);
    actions.appendChild(right);
    actions.appendChild(iconButton(__("MediaControl.Remove"), "close", () => this.remove(index)));
    cell.appendChild(actions);
    return cell;
  }

  /** 正在上传的格子。 */
  private pendingCell(entry: Pending): HTMLElement {
    const cell = el("figure", "npe-gallery__item");
    cell.dataset.state = "uploading";
    cell.dataset.pending = String(entry.key);
    cell.title = entry.name;
    cell.appendChild(uploadingOverlay());
    return cell;
  }

  /** 最后一格：添加 / 上传。两样都没有就不画。 */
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

  /** 格子里的图：没查过的查一次媒体库，查到了重画。 */
  private fetchMissing(items: readonly number[]): void {
    for (const id of items) {
      if (this.found.has(id) || this.loading.has(id)) continue;
      this.loading.add(id);
      void this.context.media.get(id).then((info) => {
        this.loading.delete(id);
        this.found.set(id, info);
        if (!this.destroyed) this.render();
      });
    }
  }

  private move(index: number, dir: -1 | 1): void {
    const items = this.items();
    const to = index + dir;
    const from = items[index];
    const swap = items[to];
    if (from === undefined || swap === undefined) return;
    const next = [...items];
    next[index] = swap;
    next[to] = from;
    this.setAttrs({ items: next });
    this.context.announce(dir < 0 ? __("Gallery.MovedLeft") : __("Gallery.MovedRight"));
  }

  private remove(index: number): void {
    const items = this.items();
    if (items[index] === undefined) return;
    this.setAttrs({ items: items.filter((_, i) => i !== index) });
    this.context.announce(__("Gallery.Removed"));
  }

  private async pick(): Promise<void> {
    const chosen = await this.context.media.pick({ mime: "image/", multiple: true });
    if (!chosen || chosen.length === 0 || this.destroyed) return;
    for (const info of chosen) this.found.set(info.id, info);
    this.setAttrs({ items: [...this.items(), ...chosen.map((info) => info.id)] });
    this.context.announce(
      chosen.length === 1
        ? __("Gallery.ImageAdded")
        : sprintf(__("Gallery.AddedImages"), chosen.length),
    );
  }

  /** 多文件上传：每个文件先占一个「上传中」格子，拿到媒体 ID 再追加进 items。 */
  private upload(files: readonly File[]): void {
    if (!this.context.media.canUpload) {
      this.context.announce(__("Files.YouDoNotHavePermissionToUploadMedia"));
      return;
    }
    for (const file of files) this.uploadOne(file);
  }

  private uploadOne(file: File): void {
    const entry: Pending = { key: ++pendingSeq, name: file.name };
    this.pending = [...this.pending, entry];
    this.render();
    void this.context.media
      .upload(file)
      .then((info) => {
        this.pending = this.pending.filter((item) => item !== entry);
        if (this.destroyed) return;
        this.found.set(info.id, info);
        this.setAttrs({ items: [...this.items(), info.id] });
        this.render();
        this.context.announce(sprintf(__("Files.Uploaded"), info.fileName || file.name));
      })
      .catch((error: unknown) => {
        this.pending = this.pending.filter((item) => item !== entry);
        if (this.destroyed) return;
        this.render();
        this.context.announce(error instanceof Error ? error.message : __("Files.UploadFailed"));
      });
  }

  private setAttrs(patch: Record<string, unknown>): void {
    const pos = this.getPos();
    if (pos === undefined) return;
    const node = this.view.state.doc.nodeAt(pos);
    if (!node) return;
    this.view.dispatch(
      this.view.state.tr.setNodeMarkup(pos, undefined, { ...node.attrs, ...patch }),
    );
  }
}

function sameAttrs(a: Record<string, unknown>, b: Record<string, unknown>): boolean {
  const keys = Object.keys(a);
  if (keys.length !== Object.keys(b).length) return false;
  return keys.every((key) => a[key] === b[key]);
}

/** 工厂（给 nodeViews 表）。 */
export function galleryView(context: ViewContext) {
  return (node: Node, view: EditorView, getPos: () => number | undefined) =>
    new GalleryView(node, view, getPos, context);
}

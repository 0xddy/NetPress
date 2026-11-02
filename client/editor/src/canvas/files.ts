/**
 * 文件拖入 / 粘贴上传（第 7 周）：图片与视频文件拖到画布、或从剪贴板粘贴，先用本地预览（blob:）占位，
 * 上传完换成媒体库里的地址与 ID；失败就把那块恢复成空态并播报原因。
 * 拖到一个空的图片 / 视频区块上，就填进那块；否则在落点所在区块后面插一块。
 */
import { sprintf, __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { NodeSelection, Plugin, type Transaction } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import type { MediaInfo, MediaService } from "../media/service";
import { nodeName } from "../schema/schema";
import { findById, newId } from "../serialize/ids";
import { canInsertAt } from "./blocks";

export interface FilesOptions {
  readonly media: MediaService;
  readonly announce?: ((text: string) => void) | undefined;
}

export type FileKind = "image" | "video";

/** 文件按 MIME 分成图片 / 视频；其余不管（交给浏览器默认行为）。 */
export function fileKind(file: File): FileKind | null {
  if (file.type.startsWith("image/")) return "image";
  if (file.type.startsWith("video/")) return "video";
  return null;
}

const NODE_OF: Readonly<Record<FileKind, string>> = {
  image: nodeName("core/image"),
  video: nodeName("core/video"),
};

/** 本地预览地址（jsdom 没有 createObjectURL，测试里给空串）。 */
function previewUrl(file: File): string {
  return typeof URL.createObjectURL === "function" ? URL.createObjectURL(file) : "";
}

function revoke(url: string): void {
  if (url.startsWith("blob:") && typeof URL.revokeObjectURL === "function")
    URL.revokeObjectURL(url);
}

/** 这个节点是不是正在上传（预览地址是 blob:）。 */
export function isUploading(node: Node): boolean {
  return typeof node.attrs.src === "string" && node.attrs.src.startsWith("blob:");
}

/** 空的图片 / 视频节点（没有地址也没有媒体）。 */
export function isEmptyMedia(node: Node): boolean {
  return (
    (node.type.name === NODE_OF.image || node.type.name === NODE_OF.video) &&
    !node.attrs.src &&
    !node.attrs.media
  );
}

/** 上传成功后要写进节点的属性。 */
export function uploadedAttrs(node: Node, info: MediaInfo): Record<string, unknown> {
  const patch: Record<string, unknown> = { ...node.attrs, media: info.id, src: info.url };
  if ("alt" in node.attrs && !node.attrs.alt && info.alt) patch.alt = info.alt;
  if ("width" in node.attrs && info.width) patch.width = info.width;
  if ("height" in node.attrs && info.height) patch.height = info.height;
  return patch;
}

/** 起一次上传：节点 id 在文档里找回来（上传期间用户可能移动了它），成功写地址，失败恢复空态。 */
function runUpload(
  view: EditorView,
  id: string,
  file: File,
  preview: string,
  options: FilesOptions,
): void {
  void options.media
    .upload(file)
    .then((info) => {
      const found = findById(view.state.doc, id);
      if (!found) return;
      view.dispatch(
        view.state.tr.setNodeMarkup(found.pos, undefined, uploadedAttrs(found.node, info)),
      );
      options.announce?.(sprintf(__("Files.Uploaded"), info.fileName || file.name));
    })
    .catch((error: unknown) => {
      const found = findById(view.state.doc, id);
      if (found)
        view.dispatch(
          view.state.tr.setNodeMarkup(found.pos, undefined, {
            ...found.node.attrs,
            src: "",
            media: null,
          }),
        );
      options.announce?.(error instanceof Error ? error.message : __("Files.UploadFailed"));
    })
    .finally(() => revoke(preview));
}

/** 把文件上传进 pos 上那个空的图片 / 视频节点（节点视图的「上传」按钮、拖到空块上）。 */
export function uploadInto(
  view: EditorView,
  pos: number,
  file: File,
  options: FilesOptions,
): boolean {
  const node = view.state.doc.nodeAt(pos);
  const kind = fileKind(file);
  if (!node || !kind || node.type.name !== NODE_OF[kind]) return false;
  if (!options.media.canUpload) {
    options.announce?.(__("Files.YouDoNotHavePermissionToUploadMedia"));
    return false;
  }
  const id = typeof node.attrs.id === "string" && node.attrs.id ? node.attrs.id : newId();
  const preview = previewUrl(file);
  view.dispatch(
    view.state.tr.setNodeMarkup(pos, undefined, { ...node.attrs, id, src: preview, media: null }),
  );
  runUpload(view, id, file, preview, options);
  return true;
}

/** 在 at（区块之间的位置；不给就是当前区块后面）插入这些文件对应的新区块并上传。 */
export function insertUploads(
  view: EditorView,
  files: readonly File[],
  at: number | undefined,
  options: FilesOptions,
): boolean {
  const accepted = files.filter((file) => fileKind(file) !== null);
  if (accepted.length === 0) return false;
  if (!options.media.canUpload) {
    options.announce?.(__("Files.YouDoNotHavePermissionToUploadMedia"));
    return true;
  }
  const { state } = view;
  const tr: Transaction = state.tr;
  let pos = at ?? afterCurrentBlock(state.doc, state.selection.from);
  // 先预检全部文件，禁止的落点不能启动上传或分配 blob 预览。
  if (
    accepted.some((file) => {
      const type = state.schema.nodes[NODE_OF[fileKind(file)!]];
      return type && !canInsertAt(state.doc, pos, type);
    })
  )
    return true;
  let last = pos;
  const uploads: { id: string; file: File; preview: string }[] = [];
  for (const file of accepted) {
    const type = state.schema.nodes[NODE_OF[fileKind(file)!]];
    if (!type) continue;
    const id = newId();
    const preview = previewUrl(file);
    const node = type.createAndFill({
      id,
      src: preview,
      ...(type.name === NODE_OF.video ? { playsInline: false } : {}),
    });
    if (!node) continue;
    last = pos;
    tr.insert(pos, node);
    pos += node.nodeSize;
    uploads.push({ id, file, preview });
  }
  if (uploads.length === 0) return false;
  // 选中最后插进来的那块（工具栏跟过去）
  const lastNode = tr.doc.nodeAt(last);
  if (lastNode && NodeSelection.isSelectable(lastNode))
    tr.setSelection(NodeSelection.create(tr.doc, last));
  view.dispatch(tr.scrollIntoView());
  for (const upload of uploads) runUpload(view, upload.id, upload.file, upload.preview, options);
  options.announce?.(
    uploads.length === 1
      ? __("Files.Uploading")
      : sprintf(__("Files.UploadingFiles"), uploads.length),
  );
  return true;
}

/** 位置所在顶层区块后面的位置。 */
export function afterCurrentBlock(doc: Node, pos: number): number {
  const $pos = doc.resolve(pos);
  return $pos.depth === 0 ? pos : $pos.after(1);
}

function filesOf(transfer: DataTransfer | null): File[] {
  if (!transfer) return [];
  return [...transfer.files].filter((file) => fileKind(file) !== null);
}

/** 拖入 / 粘贴文件的插件。 */
export function filesPlugin(options: FilesOptions): Plugin {
  return new Plugin({
    props: {
      handleDrop(view, event, _slice, moved) {
        if (moved) return false;
        const files = filesOf(event.dataTransfer);
        if (files.length === 0) return false;
        event.preventDefault();
        const coords = view.posAtCoords({ left: event.clientX, top: event.clientY });
        // 落在一个空的图片 / 视频块上：填进去
        if (coords && coords.inside >= 0) {
          const inside = view.state.doc.nodeAt(coords.inside);
          const first = files[0];
          if (
            inside &&
            first &&
            isEmptyMedia(inside) &&
            uploadInto(view, coords.inside, first, options)
          )
            return true;
        }
        const at = coords ? afterCurrentBlock(view.state.doc, coords.pos) : undefined;
        return insertUploads(view, files, at, options);
      },
      handlePaste(view, event) {
        const files = filesOf(event.clipboardData);
        if (files.length === 0) return false;
        event.preventDefault();
        // 光标在一个空的图片 / 视频块上（节点选区）：填进去
        const { selection } = view.state;
        const first = files[0];
        if (
          selection instanceof NodeSelection &&
          first &&
          isEmptyMedia(selection.node) &&
          uploadInto(view, selection.from, first, options)
        )
          return true;
        return insertUploads(view, files, undefined, options);
      },
    },
  });
}

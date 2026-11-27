/**
 * 文件拖入 / 粘贴上传（第 7 周）：图片与视频文件拖到画布、或从剪贴板粘贴，先用本地预览（blob:）占位，
 * 上传完换成媒体库里的地址与 ID；失败就把那块恢复成空态并播报原因。
 * 拖到一个空的图片 / 视频区块上，就填进那块；否则在落点所在区块后面插一块。
 */
import { fileWritable, FILE_REPLACE_KEYS, rememberFileMedia, isPdf } from "./file";
import { FILE_NAME, FILE_DOWNLOAD } from "../schema/canvas";
import { sprintf, __ } from "@netpress/editor-sdk";
import type { Node, NodeType } from "prosemirror-model";
import { NodeSelection, Plugin, PluginKey, type Transaction } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import type { MediaInfo, MediaService } from "../media/service";
import { playlistTrackAttrs } from "../media/audio";
import { bindingsOf } from "../bindings/service";
import { parseInline } from "../serialize/inline";
import { nodeName } from "../schema/schema";
import { findById, newId } from "../serialize/ids";
import { canInsertAt, setBlockMarkup } from "./blocks";

export interface FilesOptions {
  readonly media: MediaService;
  readonly announce?: ((text: string) => void) | undefined;
}

export type FileKind = "image" | "video" | "audio" | "file";

/** 文件按 MIME 分成图片 / 视频；其余不管（交给浏览器默认行为）。 */
export function fileKind(file: File): FileKind | null {
  if (file.type.startsWith("image/")) return "image";
  if (file.type.startsWith("video/")) return "video";
  if (file.type.startsWith("audio/")) return "audio";
  return "file";
}

const NODE_OF: Readonly<Record<FileKind, string>> = {
  image: nodeName("core/image"),
  video: nodeName("core/video"),
  audio: nodeName("core/audio"),
  file: nodeName("core/file"),
};

interface PastedFileResult {
  readonly id: string;
  readonly preview: string;
  readonly type: NodeType;
  readonly label: Node | null;
  readonly info: MediaInfo | null;
}

const pastedFilesKey = new PluginKey<ReadonlyMap<string, PastedFileResult>>("npe-pasted-files");

/** 本地预览地址（jsdom 没有 createObjectURL，测试里给空串）。 */
function previewUrl(file: File): string {
  return typeof URL.createObjectURL === "function" ? URL.createObjectURL(file) : "";
}

function revoke(url: string): void {
  if (url.startsWith("blob:") && typeof URL.revokeObjectURL === "function")
    URL.revokeObjectURL(url);
}

/** 列表按文件顺序准备区块，整段插入或替换成功后才上传。 */
export function preparePastedFiles(view: EditorView, files: readonly File[]) {
  if (!pastedFilesKey.getState(view.state)) return null;
  const types = files.map(file => view.state.schema.nodes[NODE_OF[fileKind(file)!]]);
  if (types.some(type => !type)) return null;
  const pending = files.map((file, index) => {
    const id = newId();
    const preview = previewUrl(file);
    return { file, id, preview, node: createUploadNode(types[index]!, file, id, preview) };
  });
  const discard = () => pending.forEach(({ preview }) => revoke(preview));
  if (pending.some(({ node }) => !node)) {
    discard();
    return null;
  }
  return {
    nodes: pending.map(({ node }) => node!),
    discard,
    start(options: FilesOptions) {
      options.announce?.(pending.length === 1 ? __("Files.Uploading") : sprintf(__("Files.UploadingFiles"), pending.length));
      for (const { file, id, preview, node } of pending) {
        const finish = (info: MediaInfo | null) => {
          if (view.isDestroyed || !view.editable) return false;
          const type = node!.type;
          if (info && type.name === NODE_OF.file) rememberFileMedia(options.media, info);
          const result: PastedFileResult = { id, preview, type, label: node!.firstChild, info };
          const found = findById(view.state.doc, id);
          const tr = view.state.tr.setMeta(pastedFilesKey, result).setMeta("addToHistory", false);
          const present = !!found && applyPastedFile(tr, found.node, found.pos, result);
          view.dispatch(tr);
          return present;
        };
        void options.media.upload(file, undefined, { blockId: id }).then(info => {
          if (finish(info)) options.announce?.(sprintf(__("Files.Uploaded"), info.fileName || file.name));
        }).catch((error: unknown) => {
          if (finish(null)) options.announce?.(error instanceof Error ? error.message : __("Files.UploadFailed"));
        }).finally(() => revoke(preview));
      }
    },
  };
}

function applyPastedFile(tr: Transaction, node: Node, pos: number, result: PastedFileResult): boolean {
  const file = node.type.name === NODE_OF.file;
  const source = file ? "href" : "src";
  const bindings = bindingsOf(node);
  if (node.type !== result.type || node.attrs[source] !== result.preview || node.attrs.media ||
      bindings.media || bindings[source] || (file && FILE_REPLACE_KEYS.some(key => bindings[key]))) return false;
  const attrs = result.info ? uploadedAttrs(node, result.info) : { [source]: file ? null : "", media: null };
  for (const [name, value] of Object.entries(attrs)) {
    if (node.attrs[name] !== value) tr.setNodeAttribute(pos, name, value);
  }
  if (result.info && file && result.label && node.firstChild?.eq(result.label))
    setUploadedLabel(tr, node, pos, result.info.title);
  if (result.info?.caption && node.type.name === NODE_OF.audio && node.content.size === 0 && !bindings.caption)
    setUploadedLabel(tr, node, pos, result.info.caption);
  return true;
}

function createUploadNode(type: NodeType, file: File, id: string, preview: string): Node | null {
  const schema = type.schema;
  const attrs = type.name === NODE_OF.file ? { id, href: preview } : { id, src: preview };
  if (type.name === NODE_OF.video) return type.createAndFill({ ...attrs, playsInline: false });
  if (type.name !== NODE_OF.file) return type.createAndFill(attrs);
  const name = schema.nodes[FILE_NAME]!;
  const download = schema.nodes[FILE_DOWNLOAD]!;
  return type.createAndFill(attrs, [
    name.create(null, file.name ? schema.text(file.name) : undefined),
    download.create(null, parseInline(schema, __("FileBlock.Download"), download.create())),
  ]);
}

function setUploadedLabel(tr: Transaction, node: Node, pos: number, text: string): void {
  if (node.type.name === NODE_OF.file) {
    const name = node.firstChild!;
    const label = name.type.create(null, parseInline(node.type.schema, text, name));
    if (!label.eq(name)) tr.replaceWith(pos + 1, pos + 1 + name.nodeSize, label);
  } else {
    tr.replaceWith(pos + 1, pos + node.nodeSize - 1, parseInline(node.type.schema, text, node));
  }
}

/** 这个节点是不是正在上传（预览地址是 blob:）。 */
export function isUploading(node: Node): boolean {
  return typeof node.attrs.src === "string" && node.attrs.src.startsWith("blob:");
}

/** 空的图片 / 视频节点（没有地址也没有媒体）。 */
export function isEmptyMedia(node: Node): boolean {
  return (
    Object.values(NODE_OF).includes(node.type.name) &&
    !node.attrs.src && !node.attrs.href &&
    !node.attrs.media
  );
}

/** 上传成功后要写进节点的属性。 */
export function uploadedAttrs(node: Node, info: MediaInfo, media?: MediaService): Record<string, unknown> {
  if (node.type.name === NODE_OF.file) {
    if (media) rememberFileMedia(media, info);
    const pdf = isPdf(info.url, info.mimeType);
    return { ...node.attrs, href: info.url, media: info.id, textLinkHref: info.url, fileId: `wp-block-file--media-${node.attrs.id}`, displayPreview: pdf ? node.attrs.displayPreview ?? true : null, previewHeight: pdf ? node.attrs.previewHeight ?? 600 : null };
  }
  if (node.type.name === nodeName("core/playlist-track"))
    return { ...node.attrs, ...playlistTrackAttrs(info) };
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
  const original = findById(view.state.doc, id)?.node;
  const locate = () => {
    if (view.isDestroyed || !view.editable || !original) return null;
    const found = findById(view.state.doc, id);
    return found && found.node.type === original.type && (found.node.type.name === NODE_OF.file ? found.node.attrs.href : found.node.attrs.src) === preview && !found.node.attrs.media
      && !bindingsOf(found.node).media && !bindingsOf(found.node).src && (found.node.type.name !== NODE_OF.file || fileWritable(view, found.node, FILE_REPLACE_KEYS, true)) ? found : null;
  };
  void options.media
    .upload(file, undefined, { blockId: id })
    .then((info) => {
      const found = locate();
      if (!found) return;
      const selected = view.state.selection instanceof NodeSelection && view.state.selection.from === found.pos;
      const tr = setBlockMarkup(view.state.tr, found.pos, uploadedAttrs(found.node, info, options.media));
      if (found.node.type.name === NODE_OF.file) {
        setUploadedLabel(tr, found.node, found.pos, info.title);
        if (selected) tr.setSelection(NodeSelection.create(tr.doc, found.pos));
      }
      if (found.node.type.name === NODE_OF.audio && found.node.inlineContent && !bindingsOf(found.node).caption) {
        setUploadedLabel(tr, found.node, found.pos, info.caption ?? "");
        if (selected) tr.setSelection(NodeSelection.create(tr.doc, found.pos));
      }
      view.dispatch(tr);
      options.announce?.(sprintf(__("Files.Uploaded"), info.fileName || file.name));
    })
    .catch((error: unknown) => {
      const found = locate();
      if (found)
        view.dispatch(
          setBlockMarkup(view.state.tr, found.pos, {
            ...found.node.attrs,
            ...(found.node.type.name === NODE_OF.file ? { href: null } : { src: "" }),
            media: null,
          }),
        );
      if (found) options.announce?.(error instanceof Error ? error.message : __("Files.UploadFailed"));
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
  if (view.isDestroyed || !view.editable || !node || !kind || (node.type.name !== NODE_OF[kind] && node.type.name !== NODE_OF.file)
    || bindingsOf(node).media || bindingsOf(node).src || (node.type.name === NODE_OF.file && !fileWritable(view, node, FILE_REPLACE_KEYS, true))) return false;
  if (!options.media.canUpload) {
    options.announce?.(__("Files.YouDoNotHavePermissionToUploadMedia"));
    return false;
  }
  const id = typeof node.attrs.id === "string" && node.attrs.id ? node.attrs.id : newId();
  const preview = previewUrl(file);
  view.dispatch(
    setBlockMarkup(view.state.tr, pos, { ...node.attrs, id, ...(node.type.name === NODE_OF.file ? { href: preview } : { src: preview }), media: null }),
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
  if (view.isDestroyed || !view.editable) return false;
  if (accepted.length === 0) return false;
  if (!options.media.canUpload) {
    options.announce?.(__("Files.YouDoNotHavePermissionToUploadMedia"));
    return true;
  }
  const { state } = view;
  const tr: Transaction = state.tr;
  let pos = at ?? (state.selection instanceof NodeSelection
    ? state.selection.to
    : afterCurrentBlock(state.doc, state.selection.from));
  if (accepted.length > 1 && accepted.every((file) => fileKind(file) === "audio")) {
    const parent = state.schema.nodes[nodeName("core/playlist")];
    const track = state.schema.nodes[nodeName("core/playlist-track")];
    if (!parent || !track || !canInsertAt(state, pos, parent)) return true;
    const pending = accepted.map((file) => ({ file, id: newId(), preview: previewUrl(file) }));
    const node = parent.createAndFill({ id: newId() }, pending.map(item => track.create({ id: item.id, src: item.preview, title: item.file.name, type: "audio" })));
    if (!node) { pending.forEach(item => revoke(item.preview)); return true; }
    view.dispatch(tr.insert(pos, node).setSelection(NodeSelection.create(tr.doc, pos)).scrollIntoView());
    pending.forEach(item => runUpload(view, item.id, item.file, item.preview, options));
    options.announce?.(sprintf(__("Files.UploadingFiles"), pending.length));
    return true;
  }
  // 先预检全部文件，禁止的落点不能启动上传或分配 blob 预览。
  if (
    accepted.some((file) => {
      const type = state.schema.nodes[NODE_OF[fileKind(file)!]];
      return type && !canInsertAt(state, pos, type);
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
    const node = createUploadNode(type, file, id, preview);
    if (!node) {
      revoke(preview);
      continue;
    }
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
    key: pastedFilesKey,
    state: {
      init: () => new Map<string, PastedFileResult>(),
      apply(tr, previous) {
        const result: PastedFileResult | undefined = tr.getMeta(pastedFilesKey);
        return result ? new Map(previous).set(result.id, result) : previous;
      },
    },
    appendTransaction(transactions, _old, state) {
      const results = pastedFilesKey.getState(state);
      if (!results?.size || !transactions.some(tr => tr.docChanged)) return null;
      const update = state.tr.setMeta("addToHistory", false);
      state.doc.descendants((node, pos) => {
        const result = results.get(node.attrs.id);
        if (result) {
          applyPastedFile(update, node, update.mapping.map(pos), result);
          return false;
        }
        return true;
      });
      return update.docChanged ? update : null;
    },
    props: {
      handleDrop(view, event, _slice, moved) {
        if (moved) return false;
        const files = filesOf(event.dataTransfer);
        if (files.length === 0) return false;
        event.preventDefault();
        const coords = view.posAtCoords({ left: event.clientX, top: event.clientY });
        // 落在一个空的图片 / 视频块上：首张填进当前块，其余按批量插入紧随其后。
        if (coords && coords.inside >= 0) {
          const inside = view.state.doc.nodeAt(coords.inside);
          const first = files[0];
          if (
            inside &&
            first &&
            isEmptyMedia(inside) &&
            uploadInto(view, coords.inside, first, options)
          ) {
            if (files.length > 1) {
              const filled = view.state.doc.nodeAt(coords.inside);
              const after = filled
                ? coords.inside + filled.nodeSize
                : afterCurrentBlock(view.state.doc, coords.inside);
              insertUploads(view, files.slice(1), after, options);
            }
            return true;
          }
        }
        const at = coords ? afterCurrentBlock(view.state.doc, coords.pos) : undefined;
        return insertUploads(view, files, at, options);
      },
      handlePaste(view, event) {
        const files = filesOf(event.clipboardData);
        if (files.length === 0) return false;
        event.preventDefault();
        // 光标在一个空的图片 / 视频块上（节点选区）：首张填进当前块，其余紧随其后。
        const { selection } = view.state;
        const first = files[0];
        if (
          selection instanceof NodeSelection &&
          first &&
          isEmptyMedia(selection.node) &&
          uploadInto(view, selection.from, first, options)
        ) {
          if (files.length > 1) {
            const filled = view.state.doc.nodeAt(selection.from);
            const after = filled
              ? selection.from + filled.nodeSize
              : afterCurrentBlock(view.state.doc, selection.from);
            insertUploads(view, files.slice(1), after, options);
          }
          return true;
        }
        return insertUploads(view, files, undefined, options);
      },
    },
  });
}

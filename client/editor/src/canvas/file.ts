/** 文件的双标签留在同一 PM 文档和历史中；辅助节点不成为存储子块。 */
import { __ } from "@netpress/editor-sdk";
import { Fragment, type Node } from "prosemirror-model";
import { closeHistory, isHistoryTransaction } from "prosemirror-history";
import { Plugin, NodeSelection, type Command } from "prosemirror-state";
import { Decoration, DecorationSet, type EditorView } from "prosemirror-view";
import { bindingsOf } from "../bindings/service";
import type { MediaInfo, MediaService } from "../media/service";
import { FILE_NAME, FILE_DOWNLOAD } from "../schema/canvas";
import { findById } from "../serialize/ids";
import { parseInline } from "../serialize/inline";
import { blockTarget } from "./blocks";
import { finiteBlocked } from "./finite";
import { safeAddress } from "./figure-html";
import { blockEditingMode } from "./editing-mode";

export const FILE_PREVIEW_HEIGHT = 600;
export const FILE_PREVIEW_MIN_HEIGHT = 200;
export const FILE_PREVIEW_MAX_HEIGHT = 2000;

/** 相同数字附件 ID 在不同媒体服务中不代表同一附件。 */
export const fileMedia = new WeakMap<MediaService, Map<number, MediaInfo>>();
export const fileMediaScopes = new WeakMap<object, MediaService>();
export function rememberFileMedia(service: MediaService, info: MediaInfo): void {
  const items = fileMedia.get(service) ?? new Map<number, MediaInfo>();
  fileMedia.set(service, items); items.set(info.id, info);
}
export const isPdf = (href: unknown, mime?: string) => mime === "application/pdf" || (typeof href === "string" && /\.pdf(?:[?#]|$)/i.test(href));
export function fileWritable(view: EditorView, node: Node, keys: readonly string[], settings = false): boolean {
  const found = typeof node.attrs.id === "string" ? findById(view.state.doc, node.attrs.id) : null;
  if (!found || found.node.type.name !== "core_file" || !view.editable || view.isDestroyed || finiteBlocked(view.state, found.pos)) return false;
  if (settings && blockEditingMode(view.state, found.pos) !== "default") return false;
  return !keys.some(key => bindingsOf(found.node)[key]);
}
export function fileUpdate(id: string, patch: Record<string, unknown>, label?: string): Command {
  return (state, dispatch, view) => {
    const found = findById(state.doc, id);
    if (!view || !found || blockTarget(state)?.node.attrs.id !== id || !fileWritable(view, found.node, [...Object.keys(patch), ...(label === undefined ? [] : ["fileName"])], true)) return false;
    if (dispatch) {
      const tr = closeHistory(state.tr).setNodeMarkup(found.pos, undefined, { ...found.node.attrs, ...patch });
      if (label !== undefined) {
        const helper = state.schema.nodes[FILE_NAME]!;
        tr.replaceWith(found.pos + 1, found.pos + 1 + found.node.firstChild!.nodeSize, helper.create(null, parseInline(state.schema, label, helper.create())));
      }
      if (state.selection instanceof NodeSelection) tr.setSelection(NodeSelection.create(tr.doc, found.pos));
      dispatch(tr);
    }
    return true;
  };
}
export const FILE_REPLACE_KEYS = ["href", "media", "fileId", "fileName", "textLinkHref", "displayPreview", "previewHeight"];
export function replaceFile(view: EditorView, original: Node, info: MediaInfo | null, media?: MediaService): boolean {
  const found = findById(view.state.doc, original.attrs.id);
  if (!found || found.node.attrs.href !== original.attrs.href || found.node.attrs.media !== original.attrs.media || !fileWritable(view, found.node, FILE_REPLACE_KEYS, true)) return false;
  if (info && !safeAddress(info.url)) return false;
  if (info && media) rememberFileMedia(media, info);
  const pdf = info && isPdf(info.url, info.mimeType);
  return fileUpdate(original.attrs.id, { href: info?.url ?? null, media: info?.id ?? null,
    fileId: info ? `wp-block-file--media-${found.node.attrs.id}` : null, textLinkHref: info?.url ?? null,
    displayPreview: pdf ? found.node.attrs.displayPreview ?? true : null,
    previewHeight: pdf ? found.node.attrs.previewHeight ?? FILE_PREVIEW_HEIGHT : null }, info?.title ?? "")(view.state, view.dispatch, view);
}
/** 上传期间不写临时地址；返回后重核身份、来源及选区。 */
const pendingChoices = new WeakMap<EditorView, Map<string, number>>();
export async function chooseFile(view: EditorView, original: Node, media: MediaService, announce: (message: string) => void, file?: File): Promise<void> {
  if (!fileWritable(view, original, FILE_REPLACE_KEYS, true) || (file ? !media.canUpload : !media.canPick)) return;
  const generations = pendingChoices.get(view) ?? new Map<string, number>();
  pendingChoices.set(view, generations);
  const id = String(original.attrs.id); const generation = (generations.get(id) ?? 0) + 1;
  generations.set(id, generation);
  try {
    const info = file ? await media.upload(file) : (await media.pick())?.[0];
    if (info && generations.get(id) === generation) replaceFile(view, original, info, media);
  } catch (error) { if (!view.isDestroyed) announce(error instanceof Error ? error.message : __("Files.UploadFailed")); }
}
export function filePlugin(): Plugin {
  return new Plugin({
    props: {
      decorations(state) {
        const items: Decoration[] = [];
        state.doc.descendants((node, pos) => {
          if (node.type.name !== "core_file") return;
          const binding = bindingsOf(node);
          node.forEach((child, offset, index) => items.push(Decoration.node(pos + offset + 1, pos + offset + 1 + child.nodeSize, {
            "data-placeholder": (index ? __("FileBlock.AddText") : __("FileBlock.WriteName")),
            ...(binding[index ? "downloadButtonText" : "fileName"] || finiteBlocked(state, pos) ? { contenteditable: "false" } : {}),
            ...(index ? { "aria-describedby": node.firstChild?.content.size ? node.attrs.fileId || "" : "", href: safeAddress(node.attrs.href) ? node.attrs.href : "", ...(node.attrs.showDownloadButton === false ? { hidden: "" } : {}) } : { id: node.attrs.fileId || "", ...(node.attrs.textLinkTarget === "_blank" ? { target: "_blank", rel: "noreferrer noopener" } : {}), href: safeAddress(node.attrs.textLinkHref || node.attrs.href) ? node.attrs.textLinkHref || node.attrs.href : "" }),
          })));
          return false;
        });
        return DecorationSet.create(state.doc, items);
      },
      handleKeyDown(view, event) {
        const parent = view.state.selection.$from.parent;
        if (![FILE_NAME, FILE_DOWNLOAD].includes(parent.type.name) || view.composing || event.isComposing) return false;
        return event.key === "Enter";
      },
    },
    filterTransaction(tr, state) {
      if (!tr.docChanged || isHistoryTransaction(tr)) return true;
      let allowed = true;
      state.doc.descendants((node, pos) => {
        if (node.type.name !== "core_file") return;
        const next = findById(tr.doc, node.attrs.id)?.node;
        if (!next || next.type !== node.type) return;
        node.forEach((child, _offset, index) => {
          if (!next.maybeChild(index)?.eq(child) && (finiteBlocked(state, pos) || bindingsOf(node)[index ? "downloadButtonText" : "fileName"])) allowed = false;
        });
        return false;
      });
      return allowed;
    },
    appendTransaction(transactions, _old, state) {
      if (!transactions.some(tr => tr.docChanged)) return null;
      const tr = state.tr;
      state.doc.descendants((node, pos) => {
        if (node.type.name !== "core_file") return;
        // 复制后的稳定 ID 由公共插件生成；派生的标签 ID 随它更新。
        if (typeof node.attrs.fileId === "string" && node.attrs.fileId.startsWith("wp-block-file--media-") && node.attrs.fileId !== `wp-block-file--media-${node.attrs.id}`)
          tr.setNodeMarkup(pos, undefined, { ...node.attrs, fileId: `wp-block-file--media-${node.attrs.id}` });
        node.forEach((child, offset) => {
          const clean: Node[] = []; let changed = false;
          child.forEach(inline => {
            if (inline.type.name === "hard_break") { clean.push(state.schema.text(" ")); changed = true; }
            else { const marks = inline.marks.filter(mark => mark.type.name !== "link"); clean.push(inline.mark(marks)); changed ||= marks.length !== inline.marks.length; }
          });
          if (changed) tr.replaceWith(tr.mapping.map(pos + offset + 2), tr.mapping.map(pos + offset + child.nodeSize), Fragment.fromArray(clean));
        });
        return false;
      });
      return tr.docChanged ? tr : null;
    },
  });
}

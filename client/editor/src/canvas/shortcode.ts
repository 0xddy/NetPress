/** 简码只有显式原生转换入口；媒体失败及迟到响应均不改原文。 */
import { Fragment } from "prosemirror-model";
import { closeHistory, isHistoryTransaction } from "prosemirror-history";
import { Plugin, NodeSelection, type Command } from "prosemirror-state";
import { Decoration, DecorationSet, type EditorView } from "prosemirror-view";
import { bindingsOf } from "../bindings/service";
import type { MediaService } from "../media/service";
import { imageAttrsFrom } from "../media/service";
import type { Codec } from "../serialize/json";
import { findById, newId } from "../serialize/ids";
import { parseInline } from "../serialize/inline";
import { GALLERY_CAPTION } from "../schema/canvas";
import { galleryImageLinkAttrs } from "../toolbar/gallery-links";
import { blockTarget } from "./blocks";
import { finiteBlocked } from "./finite";
import { canRemoveBlock } from "./locks";
import { safeAddress } from "./figure-html";

export const shortcodeMedia = new WeakMap<Codec, MediaService>();

/** 只接受完整的一个 gallery；转义、嵌套及未知标签保留简码身份。 */
export function galleryShortcode(text: string): Record<string, string> | null {
  const source = text.trim();
  if (!source.startsWith("[gallery") || !/[\s/\]]/.test(source[8] ?? "")) return null;
  let tail = source.slice(8);
  const attrs: Record<string, string> = {};
  while (true) {
    tail = tail.trimStart();
    if (/^\/?\](?:\[\/gallery\])?$/.test(tail)) break;
    const match = /^([\w-]+)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s\]"']+?)(?=\s|\/?\]|$))/.exec(tail);
    if (!match) return null;
    const name = match[1]!.toLowerCase();
    if (Object.hasOwn(attrs, name)) return null;
    attrs[name] = match[2] ?? match[3] ?? match[4] ?? "";
    tail = tail.slice(match[0].length);
  }
  // 原生 gallery 的 from-shortcode isMatch 要求 ids；无父附件查询端口时不猜数据。
  if (!attrs.ids || !/^\s*[1-9]\d*(?:\s*,\s*[1-9]\d*)*\s*$/.test(attrs.ids)) return null;
  if (!attrs.ids.split(",").every(id => Number.isSafeInteger(Number(id)))) return null;
  return attrs;
}

export function convertShortcodeGallery(codec: Codec): Command {
  return (state, dispatch, view) => {
    const target = blockTarget(state);
    const attrs = target?.node.type.name === "core_shortcode" ? galleryShortcode(target.node.textContent) : null;
    const media = shortcodeMedia.get(codec);
    const gallery = state.schema.nodes.core_gallery;
    const image = state.schema.nodes.core_image;
    if (!target || !attrs || !media || !gallery || !image || (view && (view.isDestroyed || !view.editable)) ||
      finiteBlocked(state.doc, target.pos, true) || !canRemoveBlock(state.doc, target.pos) ||
      Object.keys(bindingsOf(target.node)).length || !target.parent.canReplaceWith(target.index, target.index + 1, gallery)) return false;
    if (!dispatch) return true;
    if (!view) return false;
    const id = String(target.node.attrs.id);
    const source = target.node.textContent;
    const selection = state.selection.toJSON();
    const bindings = JSON.stringify(bindingsOf(target.node));
    void (async () => {
      try {
        const items = await Promise.all(attrs.ids!.split(",").map(value => media.get(Number(value))));
        if (view.isDestroyed || !view.editable || items.some(item => !item || !item.mimeType.startsWith("image/") || !safeAddress(item.url))) return;
        const found = findById(view.state.doc, id);
        if (!found || found.node.type !== target.node.type || found.node.textContent !== source ||
          JSON.stringify(bindingsOf(found.node)) !== bindings ||
          JSON.stringify(view.state.selection.toJSON()) !== JSON.stringify(selection) ||
          blockTarget(view.state)?.node.attrs.id !== id || finiteBlocked(view.state.doc, found.pos, true) ||
          !canRemoveBlock(view.state.doc, found.pos)) return;
        const linkTo = attrs.link === "file" ? "media" : attrs.link === "post" ? "attachment" : "none";
        const images = items.map(info => {
          const base = { ...imageAttrsFrom({ ...info!, display: { size: attrs.size || "large", align: "none", link: "none", linkUrl: "" } }), id: newId(), alt: info!.alt };
          const attributes = { ...base, ...galleryImageLinkAttrs(linkTo, base, info), size: attrs.size || "large" };
          return image.create(attributes, parseInline(state.schema, info!.caption ?? "", image.create(attributes)));
        });
        images.push(state.schema.nodes[GALLERY_CAPTION]!.create());
        const replacement = gallery.createChecked({ ...found.node.attrs, columns: Number.parseInt(attrs.columns || "3", 10) || 3,
          linkTo, randomOrder: attrs.orderby === "rand", sizeSlug: attrs.size || "large" }, images);
        const $pos = view.state.doc.resolve(found.pos);
        if (!$pos.parent.canReplace($pos.index(), $pos.index() + 1, Fragment.from(replacement))) return;
        const tr = closeHistory(view.state.tr).replaceWith(found.pos, found.pos + found.node.nodeSize, replacement);
        view.dispatch(tr.setSelection(NodeSelection.create(tr.doc, found.pos)));
        view.dispatch(closeHistory(view.state.tr));
      } catch { /* 媒体查找失败保留原简码。 */ }
    })();
    return true;
  };
}

export function shortcodePlugin(): Plugin {
  const active = (view: EditorView) => blockTarget(view.state)?.node.type.name === "core_shortcode";
  return new Plugin({
    filterTransaction(tr, state) {
      if (!tr.docChanged || isHistoryTransaction(tr)) return true;
      let allowed = true;
      state.doc.descendants((node, pos) => {
        if (node.type.name !== "core_shortcode" || !(finiteBlocked(state.doc, pos, true) || Object.keys(bindingsOf(node)).length)) return;
        const next = findById(tr.doc, node.attrs.id);
        if (!next || next.node.type !== node.type || !node.content.eq(next.node.content)) allowed = false;
      });
      return allowed;
    },
    props: {
      decorations(state) {
        const decorations: Decoration[] = [];
        state.doc.descendants((node, pos) => {
          if (node.type.name === "core_shortcode" && (finiteBlocked(state.doc, pos, true) || Object.keys(bindingsOf(node)).length))
            decorations.push(Decoration.node(pos, pos + node.nodeSize, { contenteditable: "false", "aria-readonly": "true" }));
        });
        return DecorationSet.create(state.doc, decorations);
      },
      handleKeyDown(view, event) {
        if (!active(view) || event.key !== "Enter" || event.ctrlKey || event.metaKey || event.altKey) return false;
        if (!view.editable || view.composing || event.isComposing) return true;
        view.dispatch(view.state.tr.insertText("\n"));
        return true;
      },
      handlePaste(view, event) {
        if (!active(view)) return false;
        if (view.editable && event.clipboardData) view.dispatch(view.state.tr.insertText(event.clipboardData.getData("text/plain")));
        return true;
      },
    },
  });
}

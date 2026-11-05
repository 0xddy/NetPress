/** 播放列表只保存附件快照；文字编辑绝不回写媒体资料。 */
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import type { Command } from "prosemirror-state";
import { canInsertChildren, canMoveBlock, canRemoveBlock } from "../canvas/locks";
import { nodeName } from "../schema/schema";
import { findById, newId } from "../serialize/ids";
import type { MediaInfo } from "./service";
import { playlistTrackAttrs } from "./audio";
import { bindingsOf } from "../bindings/service";

export function playlistMedia(id: string, chosen: readonly MediaInfo[], replace = false): Command {
  return (state, dispatch) => {
    const live = findById(state.doc, id);
    if (!live) return false;
    const audio = chosen.filter(
      (info) =>
        info.mimeType.startsWith("audio/") &&
        info.url &&
        Number.isSafeInteger(info.id) &&
        info.id > 0,
    );
    if (!audio.length) return false;
    if (live.node.type.name === nodeName("core/playlist-track")) {
      if (Object.keys(playlistTrackAttrs(audio[0]!)).some((key) => bindingsOf(live.node)[key]))
        return false;
      dispatch?.(
        closeHistory(
          state.tr.setNodeMarkup(live.pos, undefined, {
            ...live.node.attrs,
            ...playlistTrackAttrs(audio[0]!),
          }),
        ),
      );
      return true;
    }
    if (
      live.node.type.name !== nodeName("core/playlist") ||
      !canInsertChildren(state.doc, live.pos)
    )
      return false;
    const tracks: Node[] = [];
    live.node.forEach((child) => {
      if (child.type.name === nodeName("core/playlist-track")) tracks.push(child);
    });
    if (
      replace &&
      tracks.some((child) => !canRemoveBlock(state.doc, findById(state.doc, child.attrs.id)!.pos))
    )
      return false;
    const existing = new Set(replace ? [] : tracks.map((track) => track.attrs.media));
    const type = state.schema.nodes[nodeName("core/playlist-track")]!;
    const added = audio
      .filter((info) => {
        if (existing.has(info.id)) return false;
        existing.add(info.id);
        return true;
      })
      .map((info) => type.create({ id: newId(), ...playlistTrackAttrs(info) }));
    if (!added.length) return false;
    const start = live.pos + 1;
    const end = start + tracks.reduce((size, child) => size + child.nodeSize, 0);
    dispatch?.(closeHistory(state.tr.replaceWith(replace ? start : end, end, added)));
    return true;
  };
}

export function sortPlaylist(id: string, order: "asc" | "desc"): Command {
  return (state, dispatch) => {
    const live = findById(state.doc, id);
    if (!live || live.node.type.name !== nodeName("core/playlist")) return false;
    const tracks: Node[] = [];
    live.node.forEach((child, offset) => {
      if (
        child.type.name === nodeName("core/playlist-track") &&
        canMoveBlock(state.doc, live.pos + 1 + offset)
      )
        tracks.push(child);
    });
    if (tracks.length !== live.node.childCount - 1) return false;
    tracks.sort(
      (a, b) =>
        String(a.attrs.title ?? "").localeCompare(String(b.attrs.title ?? "")) *
        (order === "asc" ? 1 : -1),
    );
    const tr = state.tr.replaceWith(
      live.pos + 1,
      live.pos + live.node.nodeSize - 1 - live.node.lastChild!.nodeSize,
      tracks,
    );
    tr.setNodeAttribute(live.pos, "order", order);
    dispatch?.(closeHistory(tr));
    return true;
  };
}

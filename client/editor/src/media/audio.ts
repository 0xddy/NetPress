import { __ } from "@netpress/editor-sdk";
import type { MediaInfo } from "./service";

/** 媒体选择时生成可独立编辑的轨道快照，后续修改不回写附件。 */
export function playlistTrackAttrs(info: MediaInfo): Record<string, unknown> {
  const image = info.artwork?.url ?? "";
  const placeholder = image.endsWith("/images/media/audio.svg");
  return {
    media: info.id, src: info.url, type: "audio",
    title: info.title || __("Playlist.UnknownTitle"),
    artist: info.artist || __("Playlist.UnknownArtist"),
    album: info.album || __("Playlist.UnknownAlbum"),
    length: typeof info.durationSeconds === "number" && Number.isFinite(info.durationSeconds) && info.durationSeconds > 0
      ? audioLength(info.durationSeconds) : "",
    image: placeholder ? "" : image, imageAlt: placeholder ? "" : info.artwork?.alt ?? "",
  };
}

/** 媒体时长按原生分秒或时分秒表示。 */
export function audioLength(duration: number): string {
  const seconds = Math.max(0, Math.round(duration));
  return seconds >= 3600
    ? `${Math.floor(seconds / 3600)}:${String(Math.floor(seconds / 60) % 60).padStart(2, "0")}:${String(seconds % 60).padStart(2, "0")}`
    : `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")}`;
}

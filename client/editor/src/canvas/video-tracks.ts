/** WordPress 视频文字音轨的可编辑字段，附件 ID 与扩展属性保留在原记录里。 */
import { safeAddress } from "./figure-html";

export const VIDEO_TRACK_KINDS = [
  "subtitles",
  "captions",
  "descriptions",
  "chapters",
  "metadata",
] as const;
export type VideoTrackKind = (typeof VIDEO_TRACK_KINDS)[number];

export interface VideoTrack {
  readonly src: string;
  readonly label?: string;
  readonly srcLang?: string;
  readonly kind?: VideoTrackKind;
  readonly default?: boolean;
  readonly id?: number;
}

/** 无法表示的记录由调用方保留，不能随一次普通编辑消失。 */
export function readVideoTrack(value: unknown): VideoTrack | null {
  if (!value || typeof value !== "object" || Array.isArray(value)) return null;
  const track = value as Record<string, unknown>;
  if (typeof track.src !== "string" || !safeAddress(track.src)) return null;
  if (track.kind !== undefined && !VIDEO_TRACK_KINDS.some((kind) => kind === track.kind))
    return null;
  if (
    (track.label !== undefined && typeof track.label !== "string") ||
    (track.srcLang !== undefined && typeof track.srcLang !== "string") ||
    (track.default !== undefined && typeof track.default !== "boolean") ||
    (track.id !== undefined &&
      (typeof track.id !== "number" || !Number.isSafeInteger(track.id) || track.id < 0))
  )
    return null;
  return value as VideoTrack;
}

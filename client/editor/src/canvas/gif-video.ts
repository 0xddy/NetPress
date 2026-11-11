import type { MediaInfo } from "../media/service";
import { safeAddress } from "./figure-html";

export function isGifVideo(attrs: Readonly<Record<string, unknown>>): boolean {
  return attrs.controls === false && attrs.autoplay === true && attrs.loop === true &&
    attrs.muted === true && attrs.playsInline === true;
}

export function gifImageId(attrs: Readonly<Record<string, unknown>>): number | null {
  return typeof attrs.media === "number" && attrs.media > 0 && typeof attrs.src === "string" &&
    /\.gif(?:[?#]|$)/iu.test(attrs.src) ? attrs.media : null;
}

export function gifVideoSource(info: MediaInfo | null | undefined): string | null {
  const source = info?.animatedVideoUrl;
  return info?.mimeType === "image/gif" && source && safeAddress(source) ? source : null;
}

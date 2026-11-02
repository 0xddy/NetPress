import { Fragment, type Node as PmNode } from "prosemirror-model";
import { EXTRA_ATTRS } from "../schema/schema";
import { parseInline, serializeInline } from "../serialize/inline";
import type { Codec } from "../serialize/json";
import { onlyAttributes, safeAddress, structuralChildren, supportedInline } from "./figure-html";
import {
  VIDEO_TRACK_KINDS,
  readVideoTrack,
  type VideoTrack,
  type VideoTrackKind,
} from "./video-tracks";

const VIDEO_FLAGS = ["controls", "autoplay", "loop", "muted"] as const;

function text(value: unknown): string {
  return typeof value === "string" ? value : "";
}

/** 固定结构类仅供源码辨认；外观、对齐和自定义类仍由原区块属性保存。 */
function hasStructureClass(element: Element, expected: string): boolean {
  return (
    onlyAttributes(element, ["class"]) &&
    (!element.hasAttribute("class") || element.getAttribute("class") === expected)
  );
}

function flag(node: PmNode, name: (typeof VIDEO_FLAGS)[number]): boolean {
  return name === "controls" ? node.attrs[name] !== false : node.attrs[name] === true;
}

/** DOM 仅投影安全记录和首个默认音轨；历史坏记录始终留在原属性中。 */
function projectedTracks(value: unknown): VideoTrack[] {
  let hasDefault = false;
  return (Array.isArray(value) ? value : []).flatMap((item) => {
    const track = readVideoTrack(item);
    if (!track) return [];
    const selected = track.default === true && !hasDefault;
    if (selected) hasDefault = true;
    return [{ ...track, default: selected }];
  });
}

function sameTrack(left: VideoTrack, right: VideoTrack): boolean {
  return (
    left.src === right.src &&
    text(left.label) === text(right.label) &&
    text(left.srcLang) === text(right.srcLang) &&
    (left.kind ?? "subtitles") === (right.kind ?? "subtitles") &&
    (left.default === true) === (right.default === true)
  );
}

/** 严格解析文字音轨，不把脚本、回退正文或模型外属性吞进存储。 */
function parseTracks(elements: Element[]): VideoTrack[] | null {
  const tracks: VideoTrack[] = [];
  let hasDefault = false;
  for (const element of elements) {
    if (
      element.localName !== "track" ||
      element.childNodes.length ||
      !onlyAttributes(element, ["src", "label", "srclang", "kind", "default"])
    )
      return null;
    const src = element.getAttribute("src");
    const kind = element.getAttribute("kind");
    if (!safeAddress(src) || (kind !== null && !VIDEO_TRACK_KINDS.some((value) => value === kind)))
      return null;
    const track: {
      src: string;
      label?: string;
      srcLang?: string;
      kind?: VideoTrackKind;
      default?: boolean;
    } = { src: src! };
    if (kind !== null) track.kind = kind as VideoTrackKind;
    if (element.hasAttribute("label")) track.label = element.getAttribute("label")!;
    if (element.hasAttribute("srclang")) track.srcLang = element.getAttribute("srclang")!;
    if (element.hasAttribute("default")) {
      if (hasDefault) return null;
      hasDefault = true;
      track.default = true;
    }
    tracks.push(track);
  }
  return tracks;
}

/** 先匹配未使用的同源记录，再按稳定顺序匹配改址记录，防止重排后误绑附件。 */
function mergeTracks(value: unknown, tracks: VideoTrack[]): Record<string, unknown>[] | null {
  const old = Array.isArray(value) ? value : [];
  if (
    (value != null && !Array.isArray(value)) ||
    old.some((item) => !readVideoTrack(item)) ||
    old.filter((item) => readVideoTrack(item)?.default === true).length > 1
  )
    return null;
  const used = new Set<number>();
  const matches = tracks.map((track) => {
    const index = old.findIndex(
      (item, index) => !used.has(index) && readVideoTrack(item)?.src === track.src,
    );
    if (index >= 0) used.add(index);
    return index;
  });
  for (let index = 0; index < matches.length; index++) {
    if (matches[index]! >= 0) continue;
    const fallback =
      !used.has(index) && index < old.length
        ? index
        : old.findIndex((_, index) => !used.has(index));
    if (fallback >= 0) {
      matches[index] = fallback;
      used.add(fallback);
    }
  }
  return tracks.map((track, index) => {
    const previous = readVideoTrack(old[matches[index]!]);
    const merged: Record<string, unknown> = previous ? { ...previous } : { src: track.src };
    if (previous && track.src !== previous.src) {
      merged.src = track.src;
      delete merged.id;
    }
    for (const name of ["label", "srcLang"] as const) {
      if (text(track[name]) === text(previous?.[name])) continue;
      if (track[name] === undefined) delete merged[name];
      else merged[name] = track[name];
    }
    if ((track.kind ?? "subtitles") !== (previous?.kind ?? "subtitles")) {
      if (track.kind === undefined) delete merged.kind;
      else merged.kind = track.kind;
    }
    if ((track.default === true) !== (previous?.default === true)) {
      if (track.default === true) merged.default = true;
      else delete merged.default;
    }
    return merged;
  });
}

/** 惰性文档只生成源码，不加载视频或封面。 */
export function videoHtmlSource(codec: Codec, node: PmNode): string {
  const inert = document.createElement("template").content.ownerDocument;
  const figure = inert.createElement("figure");
  figure.className = "wp-block-video";
  const video = inert.createElement("video");
  for (const name of VIDEO_FLAGS) if (flag(node, name)) video.setAttribute(name, "");
  const src = text(node.attrs.src);
  if (src) video.setAttribute("src", src);
  const poster = text(node.attrs.poster);
  if (poster) video.setAttribute("poster", poster);
  if (node.attrs.playsInline !== false) video.setAttribute("playsinline", "");
  const preload = text(node.attrs.preload);
  if (["none", "metadata", "auto"].includes(preload)) video.setAttribute("preload", preload);
  const tracks = projectedTracks(node.attrs.tracks)
    .map((track) => {
      const element = inert.createElement("track");
      element.setAttribute("src", track.src);
      if (track.label !== undefined) element.setAttribute("label", track.label);
      if (track.srcLang !== undefined) element.setAttribute("srclang", track.srcLang);
      element.setAttribute("kind", track.kind ?? "subtitles");
      if (track.default === true) element.setAttribute("default", "");
      return element.outerHTML.replace(/ default=""/g, " default").replace(/>$/, "/>");
    })
    .join("");
  // WP 保存裸布尔属性；仅处理 video 标签，避免改到说明中的同名文本。
  const videoSource = video.outerHTML
    .replace(/ (controls|autoplay|loop|muted|playsinline)=""/g, " $1")
    .replace("</video>", () => `${tracks}</video>`);
  if (node.content.size) {
    const caption = inert.createElement("figcaption");
    caption.className = "wp-element-caption";
    caption.innerHTML = serializeInline(codec.schema, node.content);
    figure.appendChild(caption);
  }
  return `<figure class="wp-block-video">${videoSource}${figure.innerHTML}</figure>`;
}

/** 只接收模型可表达的视频、文字音轨和说明，拒绝脚本及任意样式。 */
export function parseVideoHtml(codec: Codec, node: PmNode, root: Element): PmNode | null {
  if (root.localName !== "figure" || !hasStructureClass(root, "wp-block-video")) return null;
  const children = structuralChildren(root);
  if (!children || children.length < 1 || children.length > 2) return null;
  const video = children[0]!;
  const videoChildren = structuralChildren(video);
  if (
    video.localName !== "video" ||
    !videoChildren ||
    !onlyAttributes(video, ["src", "poster", "playsinline", "preload", ...VIDEO_FLAGS])
  )
    return null;
  const tracks = parseTracks(videoChildren);
  if (!tracks) return null;
  const caption = children[1];
  if (
    caption &&
    (caption.localName !== "figcaption" ||
      !hasStructureClass(caption, "wp-element-caption") ||
      !Array.from(caption.childNodes).every(supportedInline))
  )
    return null;
  const attrs = { ...node.attrs };
  const inline = video.hasAttribute("playsinline");
  if (inline !== (node.attrs.playsInline !== false)) attrs.playsInline = inline;
  const preload = video.getAttribute("preload");
  if (preload !== null && !["none", "metadata", "auto"].includes(preload)) return null;
  const previousPreload = ["none", "metadata", "auto"].includes(text(node.attrs.preload))
    ? node.attrs.preload
    : null;
  if (preload !== previousPreload) attrs.preload = preload;
  const originalTracks = projectedTracks(node.attrs.tracks);
  if (
    tracks.length !== originalTracks.length ||
    tracks.some((track, index) => !sameTrack(track, originalTracks[index]!))
  ) {
    const merged = mergeTracks(node.attrs.tracks, tracks);
    if (!merged) return null;
    attrs.tracks = merged;
  }
  for (const name of ["src", "poster"] as const) {
    const value = video.getAttribute(name) ?? "";
    if (value && !safeAddress(value)) return null;
    if (value !== text(node.attrs[name])) {
      attrs[name] = value;
      // 前台优先媒体库地址，显式换源或清空时必须解除旧媒体，防止旧视频覆盖新地址。
      if (name === "src") attrs.media = null;
    }
  }
  for (const name of VIDEO_FLAGS) {
    const value = video.hasAttribute(name);
    if (value !== flag(node, name)) attrs[name] = value;
  }
  try {
    const content = caption
      ? parseInline(codec.schema, caption.innerHTML, node, true)
      : Fragment.empty;
    return node.type.createChecked(
      attrs,
      content.eq(node.content) ? node.content : content,
      node.marks,
    );
  } catch {
    return null;
  }
}

/** 嵌入源码只保存地址文本；真正的 iframe 仍由服务端白名单解析器生成。 */
export function embedHtmlSource(_codec: Codec, node: PmNode): string {
  const inert = document.createElement("template").content.ownerDocument;
  const figure = inert.createElement("figure");
  figure.className = "wp-block-embed";
  const wrapper = inert.createElement("div");
  wrapper.className = "wp-block-embed__wrapper";
  wrapper.textContent = `\n${text(node.attrs.url)}\n`;
  figure.appendChild(wrapper);
  return figure.outerHTML;
}

/** 换地址仅清理旧解析结果；其余未知存储字段继续原样保留。 */
function clearEmbedCache(attrs: Record<string, unknown>): void {
  attrs.provider = "";
  const stored: unknown = attrs[EXTRA_ATTRS];
  if (!stored || typeof stored !== "object" || Array.isArray(stored)) return;
  const extra = { ...stored } as Record<string, unknown>;
  for (const name of [
    "provider",
    "providerNameSlug",
    "providerName",
    "providerUrl",
    "provider_name",
    "provider_url",
    "type",
    "html",
    "embedHtml",
    "embedUrl",
    "title",
    "thumbnailUrl",
    "thumbnail_url",
    "thumbnailWidth",
    "thumbnailHeight",
    "thumbnail_width",
    "thumbnail_height",
    "width",
    "height",
    "responsive",
    "previewable",
    "allowResponsive",
    "aspectRatio",
  ])
    delete extra[name];
  attrs[EXTRA_ATTRS] = Object.keys(extra).length ? extra : null;
}

/** wrapper 中只能有 URL 文本，不接受 iframe、说明或其他未建模内容。 */
export function parseEmbedHtml(_codec: Codec, node: PmNode, root: Element): PmNode | null {
  if (root.localName !== "figure" || !hasStructureClass(root, "wp-block-embed")) return null;
  const children = structuralChildren(root);
  if (!children || children.length !== 1) return null;
  const wrapper = children[0]!;
  if (
    wrapper.localName !== "div" ||
    !hasStructureClass(wrapper, "wp-block-embed__wrapper") ||
    !Array.from(wrapper.childNodes).every((child) => child.nodeType === Node.TEXT_NODE)
  )
    return null;
  const url = (wrapper.textContent ?? "").trim();
  if (url && (!safeAddress(url) || /\s/u.test(url))) return null;
  const attrs = { ...node.attrs };
  if (url !== text(node.attrs.url)) {
    attrs.url = url;
    clearEmbedCache(attrs);
  }
  try {
    return node.type.createChecked(attrs, node.content, node.marks);
  } catch {
    return null;
  }
}

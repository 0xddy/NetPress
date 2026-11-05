import type { DOMOutputSpec } from "prosemirror-model";
import { normalizeBackgroundImage } from "./background";
import { imageAnchor, readImageAnchor } from "./image-link";

type Attrs = Readonly<Record<string, unknown>>;

/** 与服务端媒体与文字的网格、填充及断点属性保持一致。 */
export function mediaTextLayout(attrs: Attrs) {
  const width =
    typeof attrs.mediaWidth === "number" && Number.isFinite(attrs.mediaWidth)
      ? Math.max(0, Math.min(100, attrs.mediaWidth))
      : 50;
  const right = attrs.mediaPosition === "right";
  const video = attrs.useFeaturedImage !== true && attrs.mediaType === "video";
  const fill = attrs.imageFill === true;
  const point = attrs.focalPoint as { x?: unknown; y?: unknown } | null;
  const percent = (value: unknown) =>
    (typeof value === "number" && Number.isFinite(value)
      ? Math.max(0, Math.min(1, value)) * 100
      : 50) + "%";
  const alignment = ["top", "center", "bottom"].includes(String(attrs.verticalAlignment))
    ? " is-vertically-aligned-" + attrs.verticalAlignment
    : "";
  return {
    right,
    width,
    video,
    fill,
    columns: right ? `auto ${width}%` : `${width}% auto`,
    point: percent(point?.x) + " " + percent(point?.y),
    classes:
      "np-media-text" +
      (right ? " has-media-on-the-right" : "") +
      (attrs.isStackedOnMobile !== false ? " is-stacked-on-mobile" : "") +
      (fill ? " is-image-fill-element" : "") +
      alignment,
  };
}

/** 普通 DOM 序列化也保留完整媒体及唯一正文容器，不把媒体误当内部子块。 */
export function mediaTextDOM(attrs: Attrs): DOMOutputSpec {
  const layout = mediaTextLayout(attrs);
  const source = attrs.useFeaturedImage
    ? null
    : normalizeBackgroundImage({ url: attrs.mediaUrl })?.url;
  let media: DOMOutputSpec | null = source
    ? layout.video
      ? ["video", { src: source, controls: "" }]
      : [
          "img",
          {
            src: source,
            alt: attrs.mediaAlt ?? "",
            ...(typeof attrs.mediaId === "number" &&
            Number.isSafeInteger(attrs.mediaId) &&
            attrs.mediaId > 0
              ? {
                  class: `wp-image-${attrs.mediaId} size-${typeof attrs.mediaSizeSlug === "string" && /^[a-z0-9_-]+$/i.test(attrs.mediaSizeSlug) ? attrs.mediaSizeSlug : "full"}`,
                }
              : {}),
            ...(layout.fill ? { style: `object-position:${layout.point}` } : {}),
          },
        ]
    : null;
  if (media && !layout.video && typeof attrs.href === "string" && attrs.href) {
    const link = imageAnchor({ ...attrs, link: attrs.href });
    if (link) media = ["a", link, media];
  }
  const figure: DOMOutputSpec = [
    "figure",
    { class: "np-media-text__media", contenteditable: "false" },
    ...(media ? [media] : []),
  ];
  const content: DOMOutputSpec = ["div", { class: "np-media-text__content" }, 0];
  return [
    "div",
    { class: `npe-media-text ${layout.classes}`, style: `grid-template-columns:${layout.columns}` },
    ...(layout.right ? [content, figure] : [figure, content]),
  ];
}

/** 粘贴原生或本站保存 DOM 时，从媒体区提取属性，只让正文区进入子块模型。 */
export function mediaTextDomAttrs(element: HTMLElement): Record<string, unknown> {
  const media = element.querySelector<HTMLImageElement | HTMLVideoElement>(
    ":scope > figure img, :scope > figure video",
  );
  const anchor = media?.closest("a");
  const link = anchor ? readImageAnchor(anchor) : null;
  const columns = element.style.gridTemplateColumns.split(/\s+/);
  const right = element.classList.contains("has-media-on-the-right");
  const width = Number.parseFloat(columns[right ? 1 : 0] ?? "");
  const position = media?.style.objectPosition.split(/\s+/);
  const point = position?.map((value) =>
    value.endsWith("%") ? Number.parseFloat(value) / 100 : NaN,
  );
  return {
    mediaUrl: media?.getAttribute("src") ?? "",
    mediaAlt: media?.getAttribute("alt") ?? "",
    mediaType: media?.localName === "video" ? "video" : media ? "image" : null,
    mediaId: Number(/(?:^|\s)wp-image-(\d+)(?:\s|$)/.exec(media?.className ?? "")?.[1]) || null,
    mediaPosition: right ? "right" : "left",
    mediaWidth: Number.isFinite(width) ? Math.max(0, Math.min(100, width)) : 50,
    isStackedOnMobile: element.classList.contains("is-stacked-on-mobile"),
    imageFill:
      element.classList.contains("is-image-fill-element") ||
      element.classList.contains("is-image-fill"),
    verticalAlignment:
      ["top", "center", "bottom"].find((value) =>
        element.classList.contains(`is-vertically-aligned-${value}`),
      ) ?? null,
    ...(point?.length === 2 && point.every(Number.isFinite)
      ? { focalPoint: { x: point[0], y: point[1] } }
      : {}),
    ...(link
      ? { href: link.link, linkTarget: link.linkTarget, rel: link.rel, linkClass: link.linkClass }
      : {}),
  };
}

import { colord } from "colord";
import type { ThemePalette } from "@netpress/editor-sdk";
import type { DOMOutputSpec } from "prosemirror-model";
import { normalizeBackgroundImage } from "./background";
import { parseGradient } from "./gradient";

type Attrs = Readonly<Record<string, unknown>>;

export interface CoverFocalPoint {
  readonly x: number;
  readonly y: number;
}

export function readCoverFocalPoint(raw: unknown): CoverFocalPoint {
  const point = raw as Partial<CoverFocalPoint> | null;
  const clamp = (value: unknown) =>
    typeof value === "number" && Number.isFinite(value) ? Math.max(0, Math.min(1, value)) : 0.5;
  return { x: clamp(point?.x), y: clamp(point?.y) };
}

export function coverMediaPosition(raw: unknown): string {
  const { x, y } = readCoverFocalPoint(raw);
  return `${Math.round(x * 100)}% ${Math.round(y * 100)}%`;
}

export function coverSolid(attrs: Attrs, palette?: ThemePalette): unknown {
  return attrs.overlayColor
    ? palette?.colors.find((preset) => preset.slug === attrs.overlayColor)?.value
    : attrs.customOverlayColor;
}

export function coverTag(attrs: Attrs): string {
  const tag = attrs.tagName;
  return typeof tag === "string" &&
    ["header", "main", "section", "article", "aside", "footer"].includes(tag)
    ? tag
    : "div";
}

export function coverPosition(attrs: Attrs): string {
  return typeof attrs.contentPosition === "string" &&
    /^(top|center|bottom) (left|center|right)$/.test(attrs.contentPosition)
    ? attrs.contentPosition
    : "center center";
}

export function coverOverlay(attrs: Attrs, palette?: ThemePalette): string {
  const ratio = Math.min(100, Math.max(0, typeof attrs.dimRatio === "number" ? attrs.dimRatio : 100));
  const opacity = Math.round(ratio / 10) / 10;
  const color = coverSolid(attrs, palette);
  const gradient = typeof attrs.customOverlayGradient === "string" && parseGradient(attrs.customOverlayGradient)
    ? attrs.customOverlayGradient
    : palette?.gradients?.find((p) => p.slug === attrs.overlayGradient)?.value;
  const gradientValue = typeof gradient === "string" && parseGradient(gradient) ? gradient : null;
  const hasPresetGradient = typeof attrs.overlayGradient === "string" && attrs.overlayGradient.trim() !== "";
  const background = typeof color === "string" && colord(color).isValid()
    ? colord(color).toHex()
    : gradientValue || hasPresetGradient ? "transparent" : null;
  return (
    "opacity:" +
    opacity +
    (background ? ";background-color:" + background : "") +
    (gradientValue ? ";background-image:" + gradientValue : "")
  );
}

export function coverBackground(attrs: Attrs, url: unknown, alt: string): DOMOutputSpec | null {
  // 嵌入地址是视频页面；仅交互画布与前台可通过宿主解析受信任的播放器。
  if (attrs.backgroundType === "embed-video" && !attrs.useFeaturedImage) return null;
  const safe = normalizeBackgroundImage({ url })?.url;
  if (!safe) return null;
  const point = coverMediaPosition(attrs.focalPoint);
  const className = "np-cover__media";
  if (attrs.backgroundType === "video" && !attrs.useFeaturedImage) {
    const poster = normalizeBackgroundImage({ url: attrs.poster })?.url;
    return [
      "video",
      {
        class: className,
        src: safe,
        ...(poster ? { poster } : {}),
        autoplay: "",
        muted: "",
        loop: "",
        playsinline: "",
        "aria-hidden": "true",
        style: "object-position:" + point,
      },
    ];
  }
  if (attrs.isRepeated || attrs.hasParallax)
    return [
      "div",
      {
        class: className + (attrs.hasParallax ? " np-cover__media--fixed" : ""),
        ...(alt.trim() ? { role: "img", "aria-label": alt } : { "aria-hidden": "true" }),
        style:
          "background-image:url(" +
          JSON.stringify(safe) +
          ");background-position:" +
          point +
          ";background-size:" +
          (attrs.isRepeated ? "auto" : "cover") +
          ";background-repeat:" +
          (attrs.isRepeated ? "repeat" : "no-repeat"),
      },
    ];
  return ["img", { class: className, src: safe, alt, style: "object-position:" + point }];
}

export function coverDOM(attrs: Attrs, innerClasses = ""): DOMOutputSpec {
  const media = attrs.useFeaturedImage
    ? null
    : coverBackground(attrs, attrs.src, typeof attrs.alt === "string" ? attrs.alt : "");
  return [
    coverTag(attrs),
    {
      class:
        "npe-cover np-cover " +
        (attrs.isDark === false ? "is-light" : "is-dark") +
        " has-position-" +
        coverPosition(attrs).replace(" ", "-"),
    },
    ...(media ? [media] : []),
    ["span", { class: "np-cover__overlay", "aria-hidden": "true", style: coverOverlay(attrs) }],
    ["div", { class: "np-cover__inner" + (innerClasses ? ` ${innerClasses}` : "") }, 0],
  ];
}

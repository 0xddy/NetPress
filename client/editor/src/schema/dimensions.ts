/** 最小尺寸与前台共用属性名和 CSS 值范围。 */
import type { BlockDefinition } from "./definitions";
import { cssLength } from "./css-length";

export const MINIMUM_DIMENSIONS = ["minHeight", "minWidth"] as const;
export type MinimumDimension = (typeof MINIMUM_DIMENSIONS)[number];

export function dimensionAttributes(definition: BlockDefinition): MinimumDimension[] {
  return MINIMUM_DIMENSIONS.filter((name) => definition.supports?.[name]);
}

const LENGTH = /^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/;

export function dimensionStyle(
  definition: BlockDefinition,
  attrs: Readonly<Record<string, unknown>>,
): string | null {
  const declarations: string[] = [];
  const ratio = definition.supports?.aspectRatio ? containerAspectRatio(attrs.aspectRatio) : null;
  if (ratio !== null && ratio !== "auto")
    declarations.push(`aspect-ratio:${ratio}`, "min-height:unset", "height:unset");
  for (const name of dimensionAttributes(definition)) {
    if (name === "minHeight" && ratio !== null && ratio !== "auto") continue;
    const value = attrs[name];
    if (typeof value === "string" && value === value.trim() && LENGTH.test(value))
      declarations.push(`${name === "minHeight" ? "min-height" : "min-width"}:${value}`);
  }
  if (definition.supports?.aspectRatio && !(ratio !== null && ratio !== "auto")) {
    if (declarations.some((value) => value.startsWith("min-height:")))
      declarations.push("aspect-ratio:unset");
    else if (ratio === "auto") declarations.push("aspect-ratio:auto");
  }
  return declarations.join(";") || null;
}

/** 通用容器的显式自动比例与有效数值比例。 */
export function containerAspectRatio(value: unknown): string | null {
  if (typeof value !== "string" || value.length > 64) return null;
  return value.replace(/\s+/g, "") === "auto" ? "auto" : imageAspectRatio(value);
}
/** 图片区块接受的 WordPress 比例；不把未知样式值交给浏览器。 */
export const IMAGE_ASPECT_RATIOS: readonly string[] = [
  "1",
  "4/3",
  "3/4",
  "3/2",
  "2/3",
  "16/9",
  "9/16",
];

export function imageAspectRatio(value: unknown): string | null {
  const ratio = typeof value === "string" ? value.replace(/\s+/g, "") : "";
  return ratio.length <= 64 &&
    /^(?:\d+(?:\.\d+)?|\.\d+)(?:\/(?:\d+(?:\.\d+)?|\.\d+))?$/.test(ratio) &&
    ratio.split("/").every((part) => Number.isFinite(Number(part)) && Number(part) > 0)
    ? ratio
    : null;
}

/** 兼容旧数字像素，并保留 WordPress 尺寸控件的单位与计算表达式。 */
export function imageDimension(value: unknown): string | null {
  if (typeof value === "number") return Number.isFinite(value) && value >= 0 ? `${value}px` : null;
  return typeof value === "string" ? cssLength(value) : null;
}

export interface FocalPoint {
  readonly x: number;
  readonly y: number;
}

export function readFocalPoint(raw: unknown): FocalPoint {
  const point = raw as Partial<FocalPoint> | null;
  const clamp = (value: unknown) =>
    typeof value === "number" && Number.isFinite(value) ? Math.max(0, Math.min(1, value)) : 0.5;
  return { x: clamp(point?.x), y: clamp(point?.y) };
}

export function focalPosition(raw: unknown): string {
  const { x, y } = readFocalPoint(raw);
  return `${Math.round(x * 100)}% ${Math.round(y * 100)}%`;
}

export function imageFocalPoint(value: unknown): FocalPoint | null {
  if (!value || typeof value !== "object") return null;
  const { x, y } = value as Record<string, unknown>;
  return typeof x === "number" &&
    typeof y === "number" &&
    Number.isFinite(x) &&
    Number.isFinite(y) &&
    x >= 0 &&
    x <= 1 &&
    y >= 0 &&
    y <= 1
    ? { x, y }
    : null;
}

export function imageFocalPosition(value: unknown): string | null {
  const point = imageFocalPoint(value);
  return point
    ? `${Math.round(point.x * 1e6) / 1e4}% ${Math.round(point.y * 1e6) / 1e4}%`
    : null;
}

/** 画布、复制 HTML 与前台一致的显式显示尺寸；媒体自然尺寸不充当 CSS 覆盖。 */
export function imageDimensionStyle(attrs: Readonly<Record<string, unknown>>): string | null {
  const styles: string[] = [];
  const ratio = imageAspectRatio(attrs.aspectRatio);
  const width = imageDimension(attrs.width);
  const height = imageDimension(attrs.height);
  if (ratio) styles.push(`aspect-ratio:${ratio}`);
  if (width) styles.push(`width:${width}`);
  else if (height && height !== "auto") styles.push("width:auto");
  if (height) styles.push(`height:${height}`);
  if (attrs.scale === "cover" || attrs.scale === "contain") {
    styles.push(`object-fit:${attrs.scale}`);
    const position = imageFocalPosition(attrs.focalPoint);
    if (position) styles.push(`object-position:${position}`);
  }
  return styles.join(";") || null;
}

/** 只读入安全图片样式，避免复制粘贴带入任意 CSS 声明。 */
export function readImageDimensions(img: HTMLElement): Record<string, unknown> {
  const attrs: Record<string, unknown> = {};
  for (const name of ["width", "height"] as const) {
    // CSSOM 会丢弃负宽高并规范化单位；单个安全声明保留作者原文。
    // 重复声明仍按浏览器的级联结果读取，严格源码入口另行拒绝重复项。
    const declarations = (img.getAttribute("style") ?? "")
      .split(";")
      .map((part) => part.split(":"))
      .filter((parts) => parts.length === 2 && parts[0]!.trim().toLowerCase() === name);
    const authored = declarations.length === 1 ? imageDimension(declarations[0]![1]!.trim()) : null;
    const inline = authored ?? imageDimension(img.style[name]);
    const html = img.getAttribute(name);
    const value = inline ?? (html !== null && /^\d+$/.test(html) ? Number(html) : null);
    if (value !== null && imageDimension(value)) attrs[name] = value;
  }
  const ratio = imageAspectRatio(img.style.aspectRatio);
  if (ratio) attrs.aspectRatio = ratio;
  if (img.style.objectFit === "cover" || img.style.objectFit === "contain")
    attrs.scale = img.style.objectFit;
  const position = /^(\d+(?:\.\d+)?)% (\d+(?:\.\d+)?)%$/.exec(img.style.objectPosition);
  if (position) {
    const point = imageFocalPoint({ x: Number(position[1]) / 100, y: Number(position[2]) / 100 });
    if (point) attrs.focalPoint = point;
  }
  return attrs;
}

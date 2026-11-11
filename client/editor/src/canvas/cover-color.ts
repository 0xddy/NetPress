import { colord } from "colord";

export const emptyCoverColor = "#FFF";
export const coverColorProjection = "coverColorProjection";

/** 旧封面的实色由作者选定，除非正文明确标记了自动取色。 */
export function coverOverlayIsManual(attrs: Readonly<Record<string, unknown>>): boolean {
  return typeof attrs.isUserOverlayColor === "boolean"
    ? attrs.isUserOverlayColor
    : Boolean(attrs.overlayColor || attrs.customOverlayColor);
}

export function coverIsDark(dimRatio: number, overlay: unknown, background: string): boolean {
  const color = colord(typeof overlay === "string" ? overlay : "#000");
  if (overlay === background || dimRatio === 100) return color.isDark();
  const { r, g, b, a } = color.alpha(dimRatio / 100).toRgb();
  const behind = colord(background).toRgb();
  return colord({
    r: r * a + behind.r * (1 - a),
    g: g * a + behind.g * (1 - a),
    b: b * a + behind.b * (1 - a),
  }).isDark();
}

/** 与 WordPress 使用同一取样尺寸和按透明度加权的均方根颜色。 */
export async function sampleCoverColor(doc: Document, source: string): Promise<string> {
  if (!source) return emptyCoverColor;
  try {
    const image = doc.createElement("img");
    image.src = source;
    await image.decode();
    const { naturalWidth, naturalHeight } = image;
    if (!naturalWidth || !naturalHeight) return emptyCoverColor;
    const scale = Math.min(1, 100 / Math.max(naturalWidth, naturalHeight));
    let width = Math.max(1, Math.round(naturalWidth * scale));
    let height = Math.max(1, Math.round(naturalHeight * scale));
    if (Math.min(width, height) < 10 && naturalWidth * naturalHeight <= 1_000_000) {
      width = naturalWidth;
      height = naturalHeight;
    }
    const canvas = doc.createElement("canvas");
    canvas.width = width;
    canvas.height = height;
    const context = canvas.getContext("2d", { willReadFrequently: true });
    if (!context) return emptyCoverColor;
    context.drawImage(image, 0, 0, width, height);
    const { data } = context.getImageData(0, 0, width, height);
    let red = 0, green = 0, blue = 0, alpha = 0;
    for (let index = 0; index < data.length; index += 4) {
      const weight = data[index + 3]!;
      red += data[index]! ** 2 * weight;
      green += data[index + 1]! ** 2 * weight;
      blue += data[index + 2]! ** 2 * weight;
      alpha += weight;
    }
    return alpha
      ? colord({
          r: Math.round(Math.sqrt(red / alpha)),
          g: Math.round(Math.sqrt(green / alpha)),
          b: Math.round(Math.sqrt(blue / alpha)),
        }).toHex()
      : emptyCoverColor;
  } catch {
    return emptyCoverColor;
  }
}

import type { ThemePalette } from "@netpress/editor-sdk";
import { colord, extend } from "colord";
import names from "colord/plugins/names";
import { newId } from "../../serialize/ids";

extend([names]);
const palettes = new WeakMap<EventTarget, ThemePalette>();
export const duotonePaletteChanged = "npe:duotone-palette";

export function canvasPalette(events: EventTarget): ThemePalette | undefined {
  return palettes.get(events);
}

export function setCanvasPalette(events: EventTarget, palette: ThemePalette): void {
  palettes.set(events, palette);
  events.dispatchEvent(new Event(duotonePaletteChanged));
}

/** 与访客页使用同一亮度矩阵、sRGB 通道映射和原图透明蒙版。 */
export function imageDuotone(
  img: HTMLElement,
  attrs: Readonly<Record<string, unknown>>,
  events: EventTarget,
): SVGSVGElement | null {
  let pair = attrs.duotone;
  if (typeof attrs.duotonePreset === "string" && attrs.duotonePreset) {
    const preset = palettes
      .get(events)
      ?.duotones?.find((item) => item.slug === attrs.duotonePreset);
    pair = preset && [preset.shadow, preset.highlight];
  }
  if (
    !Array.isArray(pair) ||
    pair.length !== 2 ||
    typeof pair[0] !== "string" ||
    typeof pair[1] !== "string"
  )
    return null;
  const dark = colord(pair[0]),
    light = colord(pair[1]);
  if (!dark.isValid() || !light.isValid()) return null;
  const from = dark.toRgb(),
    to = light.toRgb();
  const id = "np-duotone-" + newId();
  const svg = img.ownerDocument.createElementNS("http://www.w3.org/2000/svg", "svg");
  svg.setAttribute("width", "0");
  svg.setAttribute("height", "0");
  svg.setAttribute("aria-hidden", "true");
  svg.setAttribute("focusable", "false");
  svg.style.position = "absolute";
  // 只有本地生成的 ID 与解析后的数值进入 SVG。
  const tables = (["r", "g", "b", "a"] as const)
    .map((channel) => {
      const max = channel === "a" ? 1 : 255;
      return `<feFunc${channel.toUpperCase()} type="table" tableValues="${from[channel] / max} ${to[channel] / max}"/>`;
    })
    .join("");
  svg.innerHTML = `<defs><filter id="${id}"><feColorMatrix color-interpolation-filters="sRGB" type="matrix" values=".299 .587 .114 0 0 .299 .587 .114 0 0 .299 .587 .114 0 0 .299 .587 .114 0 0"/><feComponentTransfer color-interpolation-filters="sRGB">${tables}</feComponentTransfer><feComposite in2="SourceGraphic" operator="in"/></filter></defs>`;
  img.style.filter = `url(#${id})`;
  return svg;
}

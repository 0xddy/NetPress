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

type Attributes = Readonly<Record<string, unknown>>;
type DuotonePair = readonly [string, string];

const svgNamespace = "http://www.w3.org/2000/svg";
const channels = ["r", "g", "b", "a"] as const;
const previous = new WeakMap<HTMLElement, { signature: string; resolved: boolean }>();

/** 先查作者附加的 CSS 变体（后者优先），再查样式选择器保存的变体。 */
function variants(attrs: Attributes): string[] {
  const classes = typeof attrs.className === "string" ? attrs.className.split(/\s+/) : [];
  const selected = classes
    .reverse()
    .filter((name) => name.startsWith("is-style-"))
    .map((name) => name.slice(9));
  if (typeof attrs.style === "string" && attrs.style) selected.push(attrs.style);
  return selected;
}

export function inheritedImageLightbox(attrs: Attributes, palette: ThemePalette): boolean {
  const settings = palette.imageLightboxVariants;
  if (settings) {
    for (const variant of variants(attrs)) {
      if (Object.hasOwn(settings, variant)) return settings[variant] === true;
    }
  }
  return palette.imageLightboxEnabled === true;
}

export function imageLightboxOverride(attrs: Attributes): boolean | undefined {
  const value = (attrs.lightbox as { enabled?: unknown } | null)?.enabled;
  return typeof value === "boolean" ? value : undefined;
}

export function imageLightboxEnabled(attrs: Attributes, palette: ThemePalette): boolean {
  return imageLightboxOverride(attrs) ?? inheritedImageLightbox(attrs, palette);
}

/** undefined 表示客户端无配置可用，null 表示明确关闭或无法使用作者值。 */
export function duotoneColors(
  block: string,
  attrs: Attributes,
  palette: ThemePalette | undefined,
): DuotonePair | null | undefined {
  if (attrs.duotonePreset === "unset") return null;
  if (typeof attrs.duotonePreset === "string" && attrs.duotonePreset) {
    if (!palette?.duotones) return undefined;
    const preset = palette.duotones.find((item) => item.slug === attrs.duotonePreset);
    return preset ? [preset.shadow, preset.highlight] : null;
  }
  const pair: unknown = attrs.duotone;
  if (
    Array.isArray(pair) &&
    pair.length === 2 &&
    typeof pair[0] === "string" &&
    typeof pair[1] === "string"
  )
    return [pair[0], pair[1]];
  const configured = palette?.blockDuotones;
  if (configured) {
    for (const variant of variants(attrs)) {
      const key = `${block}/${variant}`;
      if (Object.hasOwn(configured, key)) {
        const preset = configured[key];
        return preset ? [preset.shadow, preset.highlight] : null;
      }
    }
    const preset = configured[block];
    if (preset !== undefined) return preset ? [preset.shadow, preset.highlight] : null;
  }
  return undefined;
}

function filterId(img: HTMLElement): string | undefined {
  return /^url\(["']?#(np-duotone-[a-z0-9-]+)["']?\)$/i.exec(img.style.filter)?.[1];
}

function filterDefinition(img: HTMLElement, scope: ParentNode | null): SVGSVGElement | null {
  const id = filterId(img);
  return id ? (scope?.querySelector(`svg > defs > filter#${id}`)?.closest("svg") ?? null) : null;
}

// 文章动态区块的白名单过滤仅保留服务器生成的这一类 SVG。
const filterAttributes: Readonly<Record<string, readonly string[]>> = {
  svg: ["width", "height", "aria-hidden", "focusable"],
  defs: [],
  filter: ["id"],
  feColorMatrix: ["color-interpolation-filters", "type", "values"],
  feComponentTransfer: ["color-interpolation-filters"],
  feFuncR: ["type", "tableValues"],
  feFuncG: ["type", "tableValues"],
  feFuncB: ["type", "tableValues"],
  feFuncA: ["type", "tableValues"],
  feComposite: ["in2", "operator"],
};

export function safePreviewDuotone(img: HTMLElement): SVGSVGElement | null {
  const svg = filterDefinition(img, img.parentElement);
  if (!svg) return null;
  for (const element of [svg, ...svg.querySelectorAll("*")]) {
    const allowed = filterAttributes[element.localName];
    if (element.namespaceURI !== svgNamespace || !Array.isArray(allowed)) return null;
    for (const attribute of Array.from(element.attributes)) {
      if (!allowed.includes(attribute.name)) element.removeAttribute(attribute.name);
    }
  }
  svg.setAttribute("width", "0");
  svg.setAttribute("height", "0");
  svg.style.position = "absolute";
  return svg;
}

/** 与访客页使用同一亮度矩阵、sRGB 通道映射和原图透明蒙版。 */
export function imageDuotone(
  img: HTMLElement,
  block: string,
  attrs: Attributes,
  events: EventTarget,
  scope: ParentNode | null = img.parentElement,
): SVGSVGElement | null {
  const existing = filterDefinition(img, scope);
  const pair = duotoneColors(block, attrs, canvasPalette(events));
  const signature = JSON.stringify([
    attrs.duotonePreset,
    attrs.duotone,
    attrs.className,
    attrs.style,
  ]);
  const last = previous.get(img);
  if (pair === undefined && !last?.resolved && (!last || last.signature === signature)) {
    previous.set(img, { signature, resolved: false });
    return null;
  }
  const dark = colord(pair?.[0] ?? ""),
    light = colord(pair?.[1] ?? "");
  previous.set(img, { signature, resolved: true });
  if (!dark.isValid() || !light.isValid()) {
    existing?.remove();
    if (filterId(img)) img.style.removeProperty("filter");
    return null;
  }
  const from = dark.toRgb(),
    to = light.toRgb();
  const values = (channel: (typeof channels)[number]) => {
    const max = channel === "a" ? 1 : 255;
    return [from[channel] / max, to[channel] / max];
  };
  if (
    existing &&
    channels.every((channel) => {
      const transfer = existing.querySelector(`feFunc${channel.toUpperCase()}`);
      const table = transfer?.getAttribute("tableValues")?.trim().split(/\s+/);
      return (
        table?.length === 2 &&
        values(channel).every((value, index) => Math.abs(Number(table[index]) - value) < 1e-9)
      );
    })
  )
    return null;
  existing?.remove();
  const id = "np-duotone-" + newId();
  const svg = img.ownerDocument.createElementNS(svgNamespace, "svg");
  svg.setAttribute("width", "0");
  svg.setAttribute("height", "0");
  svg.setAttribute("aria-hidden", "true");
  svg.setAttribute("focusable", "false");
  svg.style.position = "absolute";
  // 只有本地生成的 ID 与解析后的数值进入 SVG。
  const tables = channels
    .map(
      (channel) =>
        `<feFunc${channel.toUpperCase()} type="table" tableValues="${values(channel).join(" ")}"/>`,
    )
    .join("");
  svg.innerHTML = `<defs><filter id="${id}"><feColorMatrix color-interpolation-filters="sRGB" type="matrix" values=".299 .587 .114 0 0 .299 .587 .114 0 0 .299 .587 .114 0 0 .299 .587 .114 0 0"/><feComponentTransfer color-interpolation-filters="sRGB">${tables}</feComponentTransfer><feComposite in2="SourceGraphic" operator="in"/></filter></defs>`;
  img.style.filter = `url(#${id})`;
  return svg;
}

/** 与 SDK BlockBackground 一致的背景校验；媒体描述只保留为元数据。 */
import type { BlockDefinition } from "./definitions";

export const BACKGROUND_ATTRIBUTES = [
  "backgroundImage",
  "backgroundSize",
  "backgroundPosition",
  "backgroundRepeat",
  "backgroundAttachment",
] as const;
export interface BackgroundImage {
  url: string;
  id?: number;
  source?: string;
  title?: string;
}

/** decimal 在 100 附近最多保留 26 位小数；避免 JS 浮点把略大于 100 的值舍入为 100。 */
function positionPercent(part: string): boolean {
  if (part === "0") return true;
  if (!/^(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)%$/.test(part)) return false;
  const [whole = "", fraction = ""] = part.slice(0, -1).split(".");
  const integer = whole.replace(/^0+/, "") || "0";
  if (integer.length < 3) return true;
  if (integer !== "100") return false;
  if (/[1-9]/.test(fraction.slice(0, 26))) return false;
  const rounding = fraction[26] ?? "0";
  return rounding < "5" || (rounding === "5" && !/[1-9]/.test(fraction.slice(27)));
}

export function normalizeBackgroundImage(raw: unknown): BackgroundImage | null {
  if (typeof raw === "string") {
    if (!raw.length || raw.length > 8192) return null;
    try {
      raw = JSON.parse(raw);
    } catch {
      return null;
    }
  }
  if (!raw || typeof raw !== "object" || Array.isArray(raw)) return null;
  const image = raw as Record<string, unknown>;
  const url = image.url;
  if (
    typeof url !== "string" ||
    !url.length ||
    url.length > 4096 ||
    /(?:^\p{White_Space}|\p{White_Space}$)/u.test(url) ||
    /[\p{Cc}\\"<>]/u.test(url)
  )
    return null;
  if (url.startsWith("/")) {
    if (url.startsWith("//")) return null;
  } else {
    if (!/^https?:\/\//i.test(url)) return null;
    try {
      const parsed = new URL(url);
      if (!parsed.hostname || parsed.username || parsed.password) return null;
    } catch {
      return null;
    }
  }
  const result: BackgroundImage = { url };
  if (typeof image.id === "number" && Number.isSafeInteger(image.id) && image.id > 0)
    result.id = image.id;
  if (
    typeof image.source === "string" &&
    /^[a-z][a-z0-9-]{0,31}$/.test(image.source) &&
    !image.source.endsWith("\n")
  )
    result.source = image.source;
  if (typeof image.title === "string" && image.title.length <= 1024) result.title = image.title;
  return result;
}

export function backgroundSetting(name: string, raw: unknown): string | null {
  if (name === "backgroundImage") {
    const image = normalizeBackgroundImage(raw);
    return image ? JSON.stringify(image) : null;
  }
  if (typeof raw !== "string" || !raw.length || raw.length > 64 || raw !== raw.trim()) return null;
  if (
    name === "backgroundSize" &&
    /^(?:cover|contain|auto|0|(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:px|%|em|rem|vw|vh))$/.test(raw)
  )
    return raw;
  if (name === "backgroundRepeat" && ["repeat", "no-repeat"].includes(raw)) return raw;
  if (name === "backgroundAttachment" && ["fixed", "scroll"].includes(raw)) return raw;
  if (name === "backgroundPosition") {
    const parts = raw.split(" ");
    if (
      parts.length === 2 &&
      ((["left", "center", "right"].includes(parts[0]!) &&
        ["top", "center", "bottom"].includes(parts[1]!)) ||
        parts.every(positionPercent))
    )
      return raw;
  }
  return null;
}

export function backgroundCssValue(name: string, raw: unknown): string | null {
  if (name !== "backgroundImage") {
    const value = backgroundSetting(name, raw);
    return name === "backgroundSize" &&
      value !== null &&
      !["cover", "contain", "auto"].includes(value)
      ? `${value} auto`
      : value;
  }
  const image = normalizeBackgroundImage(raw);
  return image ? `url("${image.url}")` : null;
}

export function backgroundAttributes(definition: BlockDefinition): string[] {
  return definition.attributes.backgroundImage ? [...BACKGROUND_ATTRIBUTES] : [];
}

export function backgroundStyle(
  definition: BlockDefinition,
  attrs: Readonly<Record<string, unknown>>,
): string | null {
  return (
    backgroundAttributes(definition)
      .flatMap((name) => {
        const value = backgroundCssValue(name, attrs[name]);
        return value === null
          ? []
          : [`${name.replace(/[A-Z]/g, (letter) => `-${letter.toLowerCase()}`)}:${value}`];
      })
      .join(";") || null
  );
}

// 行为层的公用小工具：localStorage 读写（隐私模式下静默失败）、事件委托取祖先、按规范图标集画 svg。
// 不挂任何 data-np-*；只被 behaviors/ 里的模块引用。

/** 规范图标集里行为层要用到的几条路径（与 NpIconPaths.g.cs 同源，改图标时一起改）。 */
const PATHS: Record<string, string> = {
  success: "M3 12a9 9 0 1 0 18 0a9 9 0 1 0 -18 0M8 12.3l2.8 2.8 5.4-5.4",
  info: "M3 12a9 9 0 1 0 18 0a9 9 0 1 0 -18 0M12 11v5.5M11.25 7.8a0.75 0.75 0 1 0 1.5 0a0.75 0.75 0 1 0 -1.5 0",
  warning:
    "M10.3 4.3a2 2 0 0 1 3.4 0l7.3 12.7a2 2 0 0 1-1.7 3H4.7a2 2 0 0 1-1.7-3zM12 9.5v4M11.25 16.6a0.75 0.75 0 1 0 1.5 0a0.75 0.75 0 1 0 -1.5 0",
  error: "M3 12a9 9 0 1 0 18 0a9 9 0 1 0 -18 0M9 9l6 6M15 9l-6 6",
  close: "M6 6l12 12M18 6L6 18",
};

const SVG_NS = "http://www.w3.org/2000/svg";

/** 画一个规范图标（装饰性，aria-hidden）。样式在 npui.css 的 svg[data-icon] 规则里。 */
export function icon(name: string, size: number): SVGSVGElement {
  const svg = document.createElementNS(SVG_NS, "svg");
  svg.setAttribute("data-icon", name);
  svg.setAttribute("width", String(size));
  svg.setAttribute("height", String(size));
  svg.setAttribute("viewBox", "0 0 24 24");
  svg.setAttribute("aria-hidden", "true");
  svg.setAttribute("focusable", "false");
  const path = document.createElementNS(SVG_NS, "path");
  path.setAttribute("d", PATHS[name] ?? "");
  svg.appendChild(path);
  return svg;
}

/** 建元素并顺手给类名与文字。 */
export function make<K extends keyof HTMLElementTagNameMap>(
  tag: K,
  className?: string,
  text?: string,
): HTMLElementTagNameMap[K] {
  const element = document.createElement(tag);
  if (className !== undefined) {
    element.className = className;
  }

  if (text !== undefined) {
    element.textContent = text;
  }

  return element;
}

/** 事件委托：从事件目标往上找匹配的元素。 */
export function closestFrom<E extends Element = HTMLElement>(
  target: EventTarget | null,
  selector: string,
): E | null {
  return target instanceof Element ? target.closest<E>(selector) : null;
}

/** 读一个字符串键；读不到（隐私模式、被禁用）给 null。 */
export function readString(key: string): string | null {
  try {
    return localStorage.getItem(key);
  } catch {
    // 存储不可用：当作没记过
    return null;
  }
}

/** 写一个字符串键；写不进去就算了。 */
export function writeString(key: string, value: string): void {
  try {
    localStorage.setItem(key, value);
  } catch {
    // 存储不可用：不记
  }
}

/** 读一个字符串数组键（JSON）；格式不对给空数组。 */
export function readList(key: string): string[] {
  const raw = readString(key);
  if (raw === null || raw.length === 0) {
    return [];
  }

  try {
    const parsed: unknown = JSON.parse(raw);
    return Array.isArray(parsed) ? parsed.filter((v): v is string => typeof v === "string") : [];
  } catch {
    // 不是合法 JSON：当作没记过
    return [];
  }
}

/** 写一个字符串数组键（JSON），只留最后 max 条。 */
export function writeList(key: string, values: readonly string[], max: number): void {
  writeString(key, JSON.stringify(values.slice(Math.max(0, values.length - max))));
}

/** 读一个 cookie 的值（已解码）；没有给 null。 */
export function readCookie(name: string): string | null {
  const prefix = `${name}=`;
  for (const part of document.cookie.split(";")) {
    const item = part.trim();
    if (item.startsWith(prefix)) {
      try {
        return decodeURIComponent(item.slice(prefix.length));
      } catch {
        // 编码坏了：当作没有
        return null;
      }
    }
  }

  return null;
}

/** 删一个 cookie（path=/）。 */
export function deleteCookie(name: string): void {
  document.cookie = `${name}=; path=/; max-age=0`;
}

/** 元素在页面上占位（没被 hidden、没被 display:none）。 */
export function isShown(element: HTMLElement): boolean {
  return element.offsetParent !== null || element.getClientRects().length > 0;
}

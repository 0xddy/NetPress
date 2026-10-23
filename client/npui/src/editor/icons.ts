// 编辑器用到的规范图标（与 src/NetPress.UI/Icons/NpIconPaths.g.cs 同源，改图标时一起改）。
// 和 behaviors/util.ts 的 icon() 一样画法；单放一张表，免得两边抢同一个文件。

const PATHS: Readonly<Record<string, string>> = {
  paragraph: "M13 4v16M17 4v16M19 4H9.5a4.5 4.5 0 0 0 0 9H13",
  heading: "M6 4.5v15M18 4.5v15M6 12h12",
  list: "M3.75 6a0.75 0.75 0 1 0 1.5 0a0.75 0.75 0 1 0 -1.5 0M3.75 12a0.75 0.75 0 1 0 1.5 0a0.75 0.75 0 1 0 -1.5 0M3.75 18a0.75 0.75 0 1 0 1.5 0a0.75 0.75 0 1 0 -1.5 0M9 6h11M9 12h11M9 18h11",
  quote:
    "M4 9.75a1.25 1.25 0 1 0 2.5 0a1.25 1.25 0 1 0 -2.5 0M4 9.75V8.5a3 3 0 0 1 3-3M9.5 9.75a1.25 1.25 0 1 0 2.5 0a1.25 1.25 0 1 0 -2.5 0M9.5 9.75V8.5a3 3 0 0 1 3-3M16 6.5h4.5M16 10h4.5M3.5 14.5h17M3.5 18.5h17",
  media: "M5.5 4h13a2.5 2.5 0 0 1 2.5 2.5v11a2.5 2.5 0 0 1 -2.5 2.5h-13a2.5 2.5 0 0 1 -2.5 -2.5v-11a2.5 2.5 0 0 1 2.5 -2.5zM7 9.5a1.5 1.5 0 1 0 3 0a1.5 1.5 0 1 0 -3 0M21 15l-4.9-4.9a1.5 1.5 0 0 0-2.1 0L6 20",
  divider:
    "M6.5 3.5h11a1.5 1.5 0 0 1 1.5 1.5v2a1.5 1.5 0 0 1 -1.5 1.5h-11a1.5 1.5 0 0 1 -1.5 -1.5v-2a1.5 1.5 0 0 1 1.5 -1.5zM3 12h18M6.5 15.5h11a1.5 1.5 0 0 1 1.5 1.5v2a1.5 1.5 0 0 1 -1.5 1.5h-11a1.5 1.5 0 0 1 -1.5 -1.5v-2a1.5 1.5 0 0 1 1.5 -1.5z",
  grip: "M8.25 6a0.75 0.75 0 1 0 1.5 0a0.75 0.75 0 1 0 -1.5 0M14.25 6a0.75 0.75 0 1 0 1.5 0a0.75 0.75 0 1 0 -1.5 0M8.25 12a0.75 0.75 0 1 0 1.5 0a0.75 0.75 0 1 0 -1.5 0M14.25 12a0.75 0.75 0 1 0 1.5 0a0.75 0.75 0 1 0 -1.5 0M8.25 18a0.75 0.75 0 1 0 1.5 0a0.75 0.75 0 1 0 -1.5 0M14.25 18a0.75 0.75 0 1 0 1.5 0a0.75 0.75 0 1 0 -1.5 0",
  "chevron-up": "M6 14.5l6-6 6 6",
  "chevron-down": "M6 9.5l6 6 6-6",
  trash: "M4 7h16M9.5 7V5a1 1 0 0 1 1-1h3a1 1 0 0 1 1 1v2M6 7l.8 12.2a2 2 0 0 0 2 1.8h6.4a2 2 0 0 0 2-1.8L18 7M10 11v6M14 11v6",
  code: "M8 7.5L3.5 12 8 16.5M16 7.5l4.5 4.5-4.5 4.5M13.5 5l-3 14",
};

const SVG_NS = "http://www.w3.org/2000/svg";

/** 画一个图标（装饰性，aria-hidden）。样式在 npui.css 的 svg[data-icon] 规则里。 */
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

/**
 * 规范图标：Preact 组件 `<Icon name size />` 与给 ProseMirror 装饰用的 DOM 版 `iconSvg`。
 * 路径表由 scripts/icons.mjs 从设计规范生成（与 Blazor 的 NpIcon 同源）；不认识的名字画成 code。
 */
import { h } from "preact";
import { ICON_PATHS, WP_ICONS } from "./icons.g.js";
import { SOCIAL_ICONS } from "./social-icons.g.js";

const FALLBACK = "code";

/** 图标路径（不认识的名字退回 code）。 */
export function iconPath(name: string): string {
  return ICON_PATHS[name] ?? ICON_PATHS[FALLBACK] ?? "";
}

/** 图标组件（装饰性，aria-hidden）。 */
export function Icon({ name, size = 16 }: { readonly name: string; readonly size?: number }) {
  return (
    <svg
      class="np-icon"
      width={size}
      height={size}
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      stroke-width="1.75"
      stroke-linecap="round"
      stroke-linejoin="round"
      aria-hidden="true"
      focusable="false"
    >
      <path d={iconPath(name)} />
    </svg>
  );
}

/** DOM 版（画布装饰里用，Preact 管不到的地方）。 */
export function iconSvg(name: string, size = 16): SVGSVGElement {
  const ns = "http://www.w3.org/2000/svg";
  const svg = document.createElementNS(ns, "svg");
  svg.setAttribute("class", "np-icon");
  svg.setAttribute("width", String(size));
  svg.setAttribute("height", String(size));
  svg.setAttribute("viewBox", "0 0 24 24");
  svg.setAttribute("fill", "none");
  svg.setAttribute("stroke", "currentColor");
  svg.setAttribute("stroke-width", "1.75");
  svg.setAttribute("stroke-linecap", "round");
  svg.setAttribute("stroke-linejoin", "round");
  svg.setAttribute("aria-hidden", "true");
  svg.setAttribute("focusable", "false");
  const path = document.createElementNS(ns, "path");
  path.setAttribute("d", iconPath(name));
  svg.appendChild(path);
  return svg;
}

/**
 * WordPress 区块编辑器的图标（@wordpress/icons，GPL，见 client/npui/icons/wp-icons/README.md）：24 网格、currentColor 填充。
 * 不认识的名字退回规范图标 <Icon>。
 */
export function WpIcon({ name, size = 24 }: { readonly name: string; readonly size?: number }) {
  const icon = name.startsWith("social:") ? SOCIAL_ICONS[name.slice(7)] : WP_ICONS[name];
  if (!icon) return <Icon name={name} size={size} />;
  return (
    <svg
      class="npe-wp-icon"
      width={size}
      height={size}
      viewBox={icon.viewBox}
      fill="currentColor"
      aria-hidden="true"
      focusable="false"
    >
      {icon.children.map((part, index) => {
        const { fillRule, clipRule, ...attrs } = part.attrs;
        return h(part.tag, { key: index, ...attrs, "fill-rule": fillRule, "clip-rule": clipRule });
      })}
    </svg>
  );
}

/** 有没有这个 WordPress 图标。 */
export function hasWpIcon(name: string): boolean {
  return name.startsWith("social:") ? name.slice(7) in SOCIAL_ICONS : name in WP_ICONS;
}

/**
 * 规范图标：Preact 组件 `<Icon name size />` 与给 ProseMirror 装饰用的 DOM 版 `iconSvg`。
 * 路径表由 scripts/icons.mjs 从设计规范生成（与 Blazor 的 NpIcon 同源）；不认识的名字画成 code。
 */
import { h } from "preact";
import { ICON_PATHS, WP_ICONS } from "./icons.g.js";
import { SOCIAL_ICONS } from "./social-icons.g.js";

const FALLBACK = "code";

// Dailymotion 标记取自 W36 的 WordPress 7.1.3 参考站。
// Gutenberg packages/block-library/src/embed/icons.js，版权归 WordPress 贡献者，GPL-2.0-or-later。
const EMBED_ICONS: typeof WP_ICONS = {
  "embed-dailymotion": {
    viewBox: "0 0 24 24",
    children: [{
      tag: "path",
      attrs: {
        d: "M11.903 16.568c-1.82 0-3.124-1.281-3.124-2.967a2.987 2.987 0 0 1 2.989-2.989c1.663 0 2.944 1.304 2.944 3.034 0 1.663-1.281 2.922-2.81 2.922ZM17.997 3l-3.308.73v5.107c-.809-1.034-2.045-1.37-3.505-1.37-1.529 0-2.9.561-4.023 1.662-1.259 1.214-1.933 2.764-1.933 4.495 0 1.888.72 3.506 2.113 4.742 1.056.944 2.314 1.415 3.775 1.415 1.438 0 2.517-.382 3.573-1.415v1.415h3.308V3Z",
        fill: "#333436",
      },
    }],
  },
};

function wpIcon(name: string) {
  if (name.startsWith("social:")) {
    const key = name.slice(7);
    return Object.hasOwn(SOCIAL_ICONS, key) ? SOCIAL_ICONS[key] : undefined;
  }
  if (Object.hasOwn(EMBED_ICONS, name)) return EMBED_ICONS[name];
  return Object.hasOwn(WP_ICONS, name) ? WP_ICONS[name] : undefined;
}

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
  const provider = name.startsWith("social:") || Object.hasOwn(EMBED_ICONS, name) ? wpIcon(name) : undefined;
  svg.setAttribute("class", provider ? "npe-wp-icon" : "np-icon");
  svg.setAttribute("width", String(size));
  svg.setAttribute("height", String(size));
  svg.setAttribute("viewBox", provider?.viewBox ?? "0 0 24 24");
  svg.setAttribute("aria-hidden", "true");
  svg.setAttribute("focusable", "false");
  if (provider) {
    svg.setAttribute("fill", "currentColor");
    for (const part of provider.children) {
      const element = document.createElementNS(ns, part.tag);
      for (const [key, value] of Object.entries(part.attrs)) {
        element.setAttribute(key === "fillRule" ? "fill-rule" : key === "clipRule" ? "clip-rule" : key, value);
      }
      svg.appendChild(element);
    }
    return svg;
  }
  svg.setAttribute("fill", "none");
  svg.setAttribute("stroke", "currentColor");
  svg.setAttribute("stroke-width", "1.75");
  svg.setAttribute("stroke-linecap", "round");
  svg.setAttribute("stroke-linejoin", "round");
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
  const icon = wpIcon(name);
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
  return wpIcon(name) !== undefined;
}

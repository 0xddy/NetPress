/** 与 SDK BlockShadow 一致；阴影不能引入资源请求或额外声明。 */
import type { ThemePreset } from "@netpress/editor-sdk";
import { blockCssDeclarations } from "./block-css";

export function shadowCss(value: unknown): string | null {
  if (
    typeof value !== "string" ||
    !value ||
    value.length > 2048 ||
    value !== value.trim() ||
    value.includes(";")
  )
    return null;
  const preset =
    /^(?:var:preset\|shadow\|([a-z0-9][a-z0-9-]*)|var\((?:--np-shadow-|--wp--preset--shadow--)([a-z0-9][a-z0-9-]*)\))$/.exec(
      value,
    );
  if (preset) return `var(--np-shadow-${preset[1] ?? preset[2]})`;
  return blockCssDeclarations(`box-shadow:${value}`) === `box-shadow:${value}` ? value : null;
}

export function storedShadow(value: unknown): string | null {
  const css = shadowCss(value);
  const preset = css && /^var\(--np-shadow-([a-z0-9][a-z0-9-]*)\)$/.exec(css);
  return preset ? `var:preset|shadow|${preset[1]}` : css;
}

const applied = new WeakMap<HTMLElement, readonly string[]>();
/** 只更新该画布的预设，不污染相邻编辑器或宿主页面。 */
export function setShadowPalette(
  root: HTMLElement,
  presets: readonly ThemePreset[] | undefined,
): void {
  for (const name of applied.get(root) ?? []) root.style.removeProperty(name);
  const names: string[] = [];
  for (const preset of presets ?? []) {
    const css = shadowCss(preset.value);
    if (!/^[a-z0-9][a-z0-9-]*$/.test(preset.slug) || !css) continue;
    const name = `--np-shadow-${preset.slug}`;
    root.style.setProperty(name, css);
    names.push(name);
  }
  applied.set(root, names);
}

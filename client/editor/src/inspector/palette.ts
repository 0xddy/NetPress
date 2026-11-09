/**
 * 当前主题的预设（调色板 / 字号 / 间距）：GET {apiBase}/blocks/palette。取不到就是空的（控件各自显示「主题没有调色板」）。
 */
import { EMPTY_PALETTE, type ThemePalette, type ThemePreset } from "./controls/types";
import type { ThemeDuotonePreset } from "@netpress/editor-sdk";
import { buttonWidthValue } from "../schema/layout";
import { viewportBreakpointLength, viewportBreakpointPixels } from "../schema/viewport-css";

interface PaletteResponse {
  readonly duotones?: ThemePalette["duotones"];
  readonly blockDuotones?: ThemePalette["blockDuotones"];
  readonly imageLightboxVariants?: ThemePalette["imageLightboxVariants"];
  readonly supportsCustomDuotone?: boolean;
  readonly gradients?: readonly ThemePreset[];
  readonly shadows?: readonly ThemePreset[];
  readonly colors?: readonly ThemePreset[];
  readonly fontSizes?: readonly ThemePreset[];
  readonly fontFamilies?: readonly ThemePreset[];
  readonly spacing?: readonly ThemePreset[];
  readonly spacingUnits?: readonly string[];
  readonly buttonWidths?: readonly ThemePreset[];
  readonly viewportBreakpoints?: unknown;
  readonly fluidTypography?: ThemePalette["fluidTypography"] | null;
  readonly supportsStickyPosition?: boolean;
  readonly imageLightboxEnabled?: boolean;
  readonly canEditImageLightbox?: boolean;
}

function presets(list: readonly ThemePreset[] | undefined): readonly ThemePreset[] {
  return (list ?? []).filter(
    (p) => typeof p.slug === "string" && typeof p.name === "string" && typeof p.value === "string",
  );
}

function isDuotone(preset: ThemeDuotonePreset | null): preset is ThemeDuotonePreset {
  return (
    !!preset &&
    [preset.slug, preset.name, preset.shadow, preset.highlight].every(
      (value) => typeof value === "string",
    )
  );
}

function viewportBreakpoints(value: unknown): ThemePalette["viewportBreakpoints"] {
  if (value === null || typeof value !== "object" || Array.isArray(value)) return undefined;
  const raw = value as Readonly<Record<string, unknown>>;
  const mobile = viewportBreakpointLength(raw.mobile);
  const tablet = viewportBreakpointLength(raw.tablet);
  const tabletEnabled = tablet !== null &&
    (mobile === null || viewportBreakpointPixels(mobile) < viewportBreakpointPixels(tablet));
  return {
    ...(mobile !== null && { mobile }),
    ...(tabletEnabled && { tablet }),
  };
}

/** 取主题预设。 */
export async function loadPalette(
  apiBase: string,
  fetcher: typeof fetch = fetch,
): Promise<ThemePalette> {
  try {
    const response = await fetcher(`${apiBase}/blocks/palette`, {
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    const body = (await response.json()) as PaletteResponse;
    const breakpoints = viewportBreakpoints(body.viewportBreakpoints);
    const fluid = body.fluidTypography;
    return {
      colors: presets(body.colors),
      ...(Array.isArray(body.duotones) ? { duotones: body.duotones.filter(isDuotone) } : {}),
      ...(body.blockDuotones && typeof body.blockDuotones === "object"
        ? {
            blockDuotones: Object.fromEntries(
              Object.entries(body.blockDuotones).filter(
                ([, preset]) => preset === null || isDuotone(preset),
              ),
            ),
          }
        : {}),
      ...(body.imageLightboxVariants && typeof body.imageLightboxVariants === "object"
        ? {
            imageLightboxVariants: Object.fromEntries(
              Object.entries(body.imageLightboxVariants).filter(
                ([, enabled]) => typeof enabled === "boolean",
              ),
            ),
          }
        : {}),
      ...(body.supportsCustomDuotone === false ? { supportsCustomDuotone: false } : {}),
      ...(body.supportsStickyPosition === true ? { supportsStickyPosition: true } : {}),
      ...(body.imageLightboxEnabled === true ? { imageLightboxEnabled: true } : {}),
      ...(body.canEditImageLightbox === false ? { canEditImageLightbox: false } : {}),
      ...(body.gradients ? { gradients: presets(body.gradients) } : {}),
      ...(body.shadows ? { shadows: presets(body.shadows) } : {}),
      fontSizes: presets(body.fontSizes),
      ...(fluid && Number.isFinite(fluid.minViewport) && fluid.minViewport > 0 &&
        Number.isFinite(fluid.maxViewport) && fluid.maxViewport > fluid.minViewport &&
        Number.isFinite(fluid.minFontSize) && fluid.minFontSize > 0 ? { fluidTypography: fluid } : {}),
      fontFamilies: presets(body.fontFamilies),
      spacing: presets(body.spacing),
      ...(breakpoints !== undefined && { viewportBreakpoints: breakpoints }),
      ...(Array.isArray(body.spacingUnits)
        ? {
            spacingUnits: body.spacingUnits.filter(
              (unit) => typeof unit === "string" && /^[a-z%]+$/i.test(unit),
            ),
          }
        : {}),
      ...(body.buttonWidths
        ? {
            buttonWidths: presets(body.buttonWidths).filter(
              (preset) =>
                buttonWidthValue(`var:preset|dimension|${preset.slug}`) !== null &&
                buttonWidthValue(preset.value) === preset.value &&
                !preset.value.startsWith("var:"),
            ),
          }
        : {}),
    };
  } catch (error) {
    console.warn("[editor] 取不到主题预设", error); // i18n: ignore — 开发诊断。
    return EMPTY_PALETTE;
  }
}

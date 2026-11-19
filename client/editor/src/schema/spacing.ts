/** 四边间距的存储、渲染与旧版整体内边距往返。 */
import type { BlockDefinition } from "./definitions";

export const SPACING_SIDES = ["top", "bottom", "left", "right"] as const;
export type SpacingSide = (typeof SPACING_SIDES)[number];
export type SpacingKind = "padding" | "margin";
export interface SpacingValue {
  readonly preset: string | null;
  readonly custom: string | null;
}

export function spacingNames(kind: SpacingKind, side: SpacingSide): readonly [string, string] {
  const suffix = side[0]!.toUpperCase() + side.slice(1);
  return [kind + suffix, "custom" + kind[0]!.toUpperCase() + kind.slice(1) + suffix];
}

export const PADDING_ATTRIBUTES = [
  "padding",
  ...SPACING_SIDES.flatMap((side) => spacingNames("padding", side)),
];
export const SPACING_ATTRIBUTES = [
  ...PADDING_ATTRIBUTES,
  ...SPACING_SIDES.flatMap((side) => spacingNames("margin", side)),
];

export function spacingAttributes(definition: BlockDefinition): string[] {
  return [
    ...(definition.supports?.padding ? PADDING_ATTRIBUTES : []),
    ...SPACING_SIDES.filter((side) => definition.supports?.margin?.includes(side)).flatMap((side) =>
      spacingNames("margin", side),
    ),
  ];
}

/** 旧整体内边距会影响全部四边，任一边已绑定时不能经整体设置覆盖它。 */
export function spacingBindingBlocked(
  name: string,
  bindings: Readonly<Record<string, unknown>>,
): boolean {
  if (PADDING_ATTRIBUTES.includes(name)) return PADDING_ATTRIBUTES.some((key) => !!bindings[key]);
  return SPACING_SIDES.some((side) => {
    const names = spacingNames("margin", side);
    return names.includes(name) && names.some((key) => !!bindings[key]);
  });
}

const SLUG = /^[a-z0-9][a-z0-9-]*$/;
const LENGTH = /^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/;
const SIGNED_LENGTH = /^(?:0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/;
function accepts(pattern: RegExp, value: unknown): value is string {
  return typeof value === "string" && value === value.trim() && pattern.test(value);
}

export function spacingAttrs(
  definition: BlockDefinition,
  attrs: Readonly<Record<string, unknown>>,
  inlinePresets = false,
): { readonly classes: readonly string[]; readonly style: string | null } {
  const classes: string[] = [];
  const declarations: string[] = [];
  if (definition.supports?.padding && accepts(SLUG, attrs.padding))
    classes.push(`has-padding-${attrs.padding}`);
  for (const kind of ["padding", "margin"] as const) {
    for (const side of SPACING_SIDES) {
      if (
        kind === "padding"
          ? !definition.supports?.padding
          : !definition.supports?.margin?.includes(side)
      )
        continue;
      const [name, customName] = spacingNames(kind, side);
      const preset = attrs[name],
        custom = attrs[customName];
      if (accepts(SLUG, preset)) {
        classes.push(`has-${kind}-${side}-${preset}`);
        if (inlinePresets) declarations.push(`${kind}-${side}:var(--np-spacing-${preset})`);
      } else if (accepts(kind === "padding" ? LENGTH : SIGNED_LENGTH, custom))
        declarations.push(`${kind}-${side}:${custom}`);
    }
  }
  return { classes, style: declarations.length ? declarations.join(";") : null };
}

/** 读取时不迁移；只有用户实际编辑旧整体内边距才展开四边。 */
export function spacingValues(
  kind: SpacingKind,
  attrs: Readonly<Record<string, unknown>>,
): Readonly<Record<SpacingSide, SpacingValue>> {
  const text = (name: string) => (typeof attrs[name] === "string" ? (attrs[name] as string) : null);
  return Object.fromEntries(
    SPACING_SIDES.map((side) => {
      const [name, customName] = spacingNames(kind, side);
      const custom = text(customName);
      const preset = text(name) ?? (!custom && kind === "padding" ? text("padding") : null);
      return [side, { preset, custom }];
    }),
  ) as Record<SpacingSide, SpacingValue>;
}

export function spacingPatch(
  kind: SpacingKind,
  attrs: Readonly<Record<string, unknown>>,
  sides: readonly SpacingSide[],
  value: SpacingValue,
): Readonly<Record<string, unknown>> {
  const patch: Record<string, unknown> = {};
  if (kind === "padding" && attrs.padding != null) {
    const current = spacingValues(kind, attrs);
    for (const side of SPACING_SIDES) {
      const [name, customName] = spacingNames(kind, side);
      patch[name] = current[side].preset;
      patch[customName] = current[side].custom;
    }
    patch.padding = null;
  }
  for (const side of sides) {
    const [name, customName] = spacingNames(kind, side);
    patch[name] = value.preset;
    patch[customName] = value.custom;
  }
  return patch;
}

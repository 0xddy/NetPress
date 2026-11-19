import type { ThemePreset } from "@netpress/editor-sdk";
import { backgroundAttributes, backgroundCssValue } from "./background";
import { blockCssScopeName } from "./block-css";
import { borderAttributes, borderDeclarations } from "./border";
import { colorAttrs } from "./colors";
import type { BlockDefinition } from "./definitions";
import { dimensionStyle } from "./dimensions";
import { scopedElements } from "./elements";
import {
  authoredFlowMargins,
  blockGapAxesStyle,
  blockGapValue,
  buttonGapStyle,
  buttonGapValue,
  buttonWidthStyle,
  buttonWidthValue,
  effectiveLayout,
  flexItemStyle,
  layoutStyle,
  readGridSpan,
} from "./layout";
import { LAYOUT_PREVIEW_CLASS, isPreviewLayoutProperty } from "./layout-preview";
import { shadowCss } from "./shadow";
import { SPACING_SIDES, spacingAttrs, spacingNames } from "./spacing";
import { typographyStyle, type FluidTypography } from "./typography";
import { canvasViewportCss } from "./canvas-css";
import {
  BUTTON_STYLE_STATES,
  DEFAULT_VIEWPORT_BREAKPOINTS,
  nativeBlockStyle,
  projectViewportStyles,
  type BlockStyleState,
  type StyleViewport,
  type ViewportBreakpoints,
} from "./viewport-styles";

type Attrs = Readonly<Record<string, unknown>>;
interface CssRule {
  readonly selector: string;
  readonly css?: string;
  readonly buttonWidth?: string;
  readonly scopedElements?: true;
  readonly fallback?: true;
}
interface RuleGroup {
  readonly viewport: StyleViewport | null;
  readonly rules: readonly CssRule[];
}
interface ViewportRules {
  readonly className: string;
  readonly groups: readonly RuleGroup[];
}
export interface ViewportCssSettings {
  readonly fluidTypography?: FluidTypography;
  readonly viewportBreakpoints?: ViewportBreakpoints;
  readonly buttonWidths?: readonly ThemePreset[];
  /** 同页的多个画布各用自己的主题配置。 */
  readonly scope?: number;
}

const root = ".$block";
const viewports: readonly StyleViewport[] = ["@mobile", "@tablet"];
const record = (value: unknown): Attrs =>
  value !== null && typeof value === "object" && !Array.isArray(value) ? value as Attrs : {};

export function viewportBreakpointLength(value: unknown): string | null {
  return typeof value === "string" && value === value.trim() &&
    /^(?:[0-9]+|[0-9]*\.[0-9]+)(?:px|em|rem)$/.test(value) &&
    Number.isFinite(viewportBreakpointPixels(value)) ? value : null;
}

/** 仅在比较已校验的主题断点时，将相对单位按 16px 换算。查询保留原单位。 */
export function viewportBreakpointPixels(length: string): number {
  return Number.parseFloat(length) * (length.endsWith("px") ? 1 : 16);
}

function declarations(css: string | null | undefined): Map<string, string> {
  return new Map(css?.split(";").filter(Boolean).map((entry) => {
    const colon = entry.indexOf(":");
    return [entry.slice(0, colon), entry.slice(colon + 1)];
  }));
}

function serialize(css: ReadonlyMap<string, string>): string {
  return [...css].map(([property, value]) => `${property}:${value}`).join(";");
}

function appearance(rules: CssRule[], definition: BlockDefinition, attrs: Attrs, state: BlockStyleState) {
  const button = definition.name === "core/button";
  const selector = state ? `${root}:is(${state},[data-npe-style-state="${state.slice(1)}"])` : root;
  const table = definition.name === "core/table";
  const contentSelector = table ? `${selector}>table` : selector;
  const featured = definition.name === "core/post-featured-image";
  const avatar = definition.name === "core/avatar";
  const preserveBorderStyle = table || featured || avatar || ["core/post-excerpt", "core/read-more", "core/post-author",
    "core/post-author-name", "core/post-author-biography", "core/post-terms"].includes(definition.name);
  const image = definition.name === "core/image" || featured || avatar;
  const effectsSelector = image ? `${selector} img` : contentSelector;
  const borderSelector = featured
    ? `${selector} :is(img,.np-post-featured-image__overlay,.npe-post-featured-placeholder)` : effectsSelector;
  if (borderAttributes(definition).length) {
    const border = borderDeclarations(attrs);
    const css = new Map<string, string>();
    const defaults = new Map<string, string>();
    for (const prefix of ["border", ...SPACING_SIDES.map((side) => `border-${side}`)]) {
      if (!border[`${prefix}-style`] && (border[`${prefix}-color`] || border[`${prefix}-width`])) {
        if (preserveBorderStyle) defaults.set(`${prefix}-style`, "solid");
        else if (prefix === "border") css.set("border-style", "solid");
        else border[`${prefix}-style`] = "solid";
      }
    }
    if (defaults.size) rules.push({ selector: borderSelector, css: serialize(defaults), fallback: true });
    for (const [property, value] of Object.entries(border)) css.set(property, value);
    if (css.size) rules.push({ selector: borderSelector, css: serialize(css) });
  }
  const shadow = definition.supports?.shadow && shadowCss(attrs.shadow);
  if (image && shadow) rules.push({ selector: effectsSelector, css: `box-shadow:${shadow}` });
  const background = backgroundAttributes(definition).flatMap((name) => {
    const value = backgroundCssValue(name, attrs[name]);
    if (value === null) return [];
    const property = name.replace(/[A-Z]/g, (letter) => `-${letter.toLowerCase()}`);
    // 合法的 URL 可含分号；CSS 转义保留原路径并避免被优先级处理切开。
    return [`${property}:${value.replaceAll(";", "\\3b ")}`];
  });
  const spacing = spacingAttrs(definition, attrs, true).style;
  if (table && spacing) rules.push({ selector, css: spacing });
  const typography = typographyStyle(definition, attrs);
  const colors = colorAttrs(definition, attrs, true).style;
  const css = [
    typography,
    colors,
    ...background,
    !table ? spacing : null,
    dimensionStyle(definition, attrs),
    !image && shadow ? `box-shadow:${shadow}` : null,
  ].filter(Boolean).join(";");
  if (css) rules.push({ selector: contentSelector, css });
  if (definition.name === "core/post-title") {
    // 画布的语义标题嵌在节点视图内，只有显式作用域值才覆盖标题级别的主题排版。
    const inherited = typography?.split(";").map(item => item.slice(0, item.indexOf(":")) + ":inherit") ?? [];
    if (colors?.split(";").some(item => item.startsWith("color:"))) inherited.push("color:inherit");
    if (inherited.length) rules.push({ selector: `${selector} > .npe-post-leaf__body > :first-child`, css: inherited.join(";") });
    const margins = declarations(spacing);
    const resets = ["top", "bottom"].filter(side => margins.has(`margin-${side}`))
      .map(side => `--npe-query-title-margin-${side}:0px`);
    if (resets.length) rules.push({ selector, css: resets.join(";") });
  }
  if (definition.attributes.elements || definition.supports?.elementColors?.length) {
    const elements = scopedElements(attrs.elements);
    if (elements) {
      // 元素编译器只产生经过校验的声明；每个逗号分隔的选择器都有自己的局部根。
      for (const [, targets, declarations] of elements.stylesheet.matchAll(/([^{}]+)\{([^{}]+)\}/g))
        rules.push({
          selector: targets!.replaceAll(`.${elements.className}`, selector),
          css: declarations!.replace(/var\(--np-gradient-([a-z0-9][a-z0-9-]*)\)/g, "var(--wp--preset--gradient--$1)"),
          scopedElements: true,
        });
    }
  }
  const width = button ? buttonWidthValue(attrs.buttonWidth) : null;
  if (width !== null) rules.push({ selector: `.np-button-box:has(>${selector})`, buttonWidth: width });
}

function firstLayoutRule(style: ReturnType<typeof layoutStyle>): Map<string, string> {
  return declarations(style?.css.split("{")[1]?.split("}")[0]);
}

/** 双轴间距和子项尺寸均可从原生 CSS 变量引用导入。 */
function spacingReference(value: unknown): unknown {
  if (typeof value !== "string") return value;
  const match = /^var\(--wp--preset--spacing--([a-z0-9][a-z0-9-]*)\)$/.exec(value);
  return match && match[0] === value ? `var:preset|spacing|${match[1]}` : value;
}

function containerLayout(rules: CssRule[], definition: BlockDefinition, attrs: Attrs, native: Attrs, projected: Attrs) {
  const supports = definition.supports;
  const gap = record(native.spacing).blockGap;
  const layout = record(projected.layout);
  const effective = effectiveLayout(definition, attrs);
  const navigation = definition.name === "core/navigation";
  const navigationOverlay = `${root}>.npe-region-navigation-panel[role="dialog"]>.np-navigation__list`;
  const container =
    definition.name === "core/cover" ? `${root}>.np-cover__inner` :
      navigation
        ? `:is(${root}>.np-navigation__list,${root}>.npe-region-navigation-panel:not([role="dialog"])>.np-navigation__list)`
        : root;
  if (supports?.layout && effective) {
    const patch: Record<string, unknown> = {};
    const gapChanged = supports.blockGap && (gap === null || blockGapValue(projected) !== null);
    if (gapChanged) {
      patch.blockGap = projected.blockGap ?? null;
      patch.customBlockGap = projected.customBlockGap ?? null;
    }
    // 受限布局将左右内边距传给直接子项；只合并已通过校验的对应边。
    if (supports.padding && effective.type === "constrained") {
      const padding = declarations(spacingAttrs(definition, projected, true).style);
      for (const side of ["left", "right"] as const) {
        if (!padding.has(`padding-${side}`)) continue;
        const [preset, custom] = spacingNames("padding", side);
        patch[preset] = projected[preset];
        patch[custom] = projected[custom];
      }
    }
    if (Object.keys(layout).length || Object.keys(patch).length) {
      const baseline = layoutStyle(definition, attrs);
      const changed = layoutStyle(definition, { ...attrs, ...patch, layout: { ...effective, ...layout } });
      if (changed) {
        const before = firstLayoutRule(baseline);
        const after = firstLayoutRule(changed);
        // 文章模板的手机默认单列可以由明确的作者列数覆盖，即使值与桌面相同。
        const explicitPostColumns = definition.name === "core/post-template" &&
          ["columnCount", "minimumColumnWidth", "autoFit"].some((key) => Object.hasOwn(layout, key));
        const differences = new Map([...after].filter(([key, value]) =>
          before.get(key) !== value || (key === "grid-template-columns" && explicitPostColumns)));
        if (before.has("grid-template-rows") && !after.has("grid-template-rows"))
          differences.set("grid-template-rows", "none");
        if (before.has("container-type") && !after.has("container-type"))
          differences.set("container-type", "normal");
        if (gap === null && gapChanged && !after.has("gap") &&
            (before.has("gap") || blockGapAxesStyle(attrs) || buttonGapStyle(attrs.buttonGap))) {
          const inherited = changed.css.match(/\{gap:([^{}]+)\}$/)?.[1];
          if (inherited) differences.set("gap", navigation ? "var(--np-style-block-gap,1.2rem)" : inherited);
        }
        if (differences.size) {
          const selector = changed.mode === "flow" || changed.mode === "constrained" ? `${container}>*` : container;
          rules.push({ selector, css: serialize(differences) });
        }
        if (navigation) {
          const overlay = new Map([...differences].filter(([property]) => property === "gap" || property === "flex-wrap"));
          if (Object.hasOwn(layout, "justifyContent")) {
            const justification = layout.justifyContent;
            const alignment = justification === "center" ? "center" : justification === "right" ? "flex-end" :
              justification === "space-between" ? "normal" : "flex-start";
            overlay.set("--np-navigation-overlay-align", alignment);
          }
          if (overlay.size) rules.push({ selector: navigationOverlay, css: serialize(overlay) });
        }
        if (definition.name === "core/buttons" && changed.mode === "flex" && differences.has("flex-direction")) {
          const width = after.get("flex-direction") === "column"
            ? "var(--np-button-vertical,var(--np-button-width,auto))" : "var(--np-button-width,auto)";
          rules.push({ selector: `${root}>.np-button-box`, css: `width:${width}` });
        }
      }
    }
  }
  if (!supports?.blockGap) return;
  if (gap && typeof gap === "object" && !Array.isArray(gap)) {
    const axes = record(gap);
    const top = spacingReference(axes.top);
    const left = spacingReference(axes.left);
    if (supports.layout && (effective?.type == null || effective.type === "default" || effective.type === "constrained")) {
      const row = buttonGapValue(top);
      if (row !== null) rules.push({ selector: `${container}>*`, css: `--np-parent-block-gap:${row};${authoredFlowMargins(true)}` });
    } else {
      const css = buttonGapStyle({ top, left }, definition.name === "core/gallery");
      if (css) rules.push({ selector: navigation ? `:is(${container},${navigationOverlay})` : container, css });
    }
  } else if (!supports.layout) {
    const value = blockGapValue(projected);
    if (value !== null) {
      const gapCss = `${supports.blockGapAxes ? "gap" : "--np-child-block-gap"}:${value}`;
      rules.push({ selector: root, css: definition.name === "core/gallery" ? `${gapCss};--np-gallery-column-gap:${value}` : gapCss });
    }
  }
}

function itemLayout(rules: CssRule[], definition: BlockDefinition, attrs: Attrs, projected: Attrs) {
  // 按钮的可编辑元素在盒内；Flex 或 Grid 的实际直接子项是盒。
  const selector = definition.name === "core/button" ? `.np-button-box:has(>${root})` : root;
  const flex = record(projected.flexItem);
  if (Object.keys(flex).length) {
    const base = record(attrs.flexItem);
    const next = { ...base, ...flex };
    if (Object.hasOwn(flex, "flexSize")) next.flexSize = spacingReference(next.flexSize);
    const before = flexItemStyle(base);
    const after = flexItemStyle(next);
    if (before !== after) {
      const css = new Map([["flex-grow", "0"], ["flex-basis", "auto"], ["flex-shrink", "1"]]);
      for (const [property, value] of declarations(after)) css.set(property, value);
      rules.push({ selector, css: serialize(css) });
    }
  }
  const span = record(projected.gridSpan);
  const position = record(projected.gridPosition);
  if (!Object.keys(span).length && !Object.keys(position).length) return;
  const before = readGridSpan(attrs.gridSpan, attrs.gridPosition);
  const after = readGridSpan({ ...record(attrs.gridSpan), ...span }, { ...record(attrs.gridPosition), ...position });
  const css: string[] = [];
  for (const [axis, start, size] of [["column", "columnStart", "columns"], ["row", "rowStart", "rows"]] as const) {
    if ((before?.[start] ?? 0) === (after?.[start] ?? 0) && (before?.[size] ?? 0) === (after?.[size] ?? 0)) continue;
    const track = [after?.[start], after?.[size] ? `span ${after[size]}` : null].filter(Boolean).join(" / ");
    css.push(`grid-${axis}:${track || "auto"}`);
  }
  if (css.length) rules.push({ selector, css: css.join(";") });
}

const cache = new WeakMap<BlockDefinition, WeakMap<Attrs, ViewportRules | null>>();

function viewportRules(definition: BlockDefinition, attrs: Attrs): ViewportRules | null {
  if (!attrs.viewportStyles) return null;
  let definitions = cache.get(definition);
  if (!definitions) cache.set(definition, definitions = new WeakMap());
  if (definitions.has(attrs)) return definitions.get(attrs)!;
  const groups: RuleGroup[] = [];
  for (const viewport of [null, ...viewports]) {
    const rules: CssRule[] = [];
    if (viewport) {
      const projected = projectViewportStyles(attrs, viewport);
      const native = nativeBlockStyle(attrs, viewport);
      appearance(rules, definition, projected, "");
      containerLayout(rules, definition, attrs, native, projected);
      itemLayout(rules, definition, attrs, projected);
    }
    if (definition.name === "core/button") {
      for (const state of BUTTON_STYLE_STATES)
        appearance(rules, definition, projectViewportStyles(attrs, viewport, state), state);
    }
    if (rules.length) groups.push({ viewport, rules });
  }
  // 只用经过校验的规则和按钮宽度原始值取签名，不包含当前主题或设备阈值。
  const result = groups.length
    ? { className: blockCssScopeName("viewport|" + JSON.stringify(groups)), groups }
    : null;
  definitions.set(attrs, result);
  return result;
}

export function viewportStyleClass(definition: BlockDefinition, attrs: Attrs): string | null {
  return viewportRules(definition, attrs)?.className ?? null;
}

export function viewportStyleCss(definition: BlockDefinition, attrs: Attrs, settings: ViewportCssSettings = {}):
  { className: string; stylesheet: string } | null {
  const result = viewportRules(definition, attrs);
  if (!result) return null;
  const { className, groups } = result;
  const breakpoints = settings.viewportBreakpoints ?? DEFAULT_VIEWPORT_BREAKPOINTS;
  const limit = (device: keyof ViewportBreakpoints) => {
    const value = Object.hasOwn(breakpoints, device) ? viewportBreakpointLength(breakpoints[device]) : null;
    // 容器查询的 em 使用容器字号；访客媒体查询使用浏览器初始字号。
    return value && !value.endsWith("rem") && value.endsWith("em") ? value.slice(0, -2) + "rem" : value;
  };
  const mobile = limit("mobile");
  const tablet = limit("tablet");
  const scope = typeof settings.scope === "number" && Number.isSafeInteger(settings.scope)
    ? `[data-npe-responsive-css="${settings.scope}"] ` : "";
  const prefix = `.npe-canvas ${scope}`;
  const stylesheet = groups.map(({ viewport, rules }) => {
    if ((viewport === "@mobile" && !mobile) || (viewport === "@tablet" && !tablet)) return "";
    const css = rules.map((rule) => {
      const value = rule.buttonWidth === undefined
        ? rule.css : buttonWidthStyle(rule.buttonWidth, settings.buttonWidths, true);
      if (!value) return "";
      // 设备和交互状态中的显式值由原版样式引擎直接输出，预设继续引用主题令牌。
      const declarations = canvasViewportCss(value, true);
      const body = rule.fallback ? declarations : declarations.split(";").map(entry => `${entry}!important`).join(";");
      const selector = rule.scopedElements
        ? rule.selector.replaceAll(root, `${prefix}.${className}`)
        : prefix + rule.selector.replaceAll(root, `.${className}`);
      const layout = LAYOUT_PREVIEW_CLASS[definition.name] && rule.selector === root
        ? body.split(";").filter(entry => isPreviewLayoutProperty(entry.split(":")[0]!)).join(";")
        : "";
      const preview = layout ? `${prefix}[data-npe-layout-preview="${className}"]{${layout}}` : "";
      return `${selector}{${body}}${preview}`;
    }).join("");
    if (!viewport || !css) return css;
    const condition = viewport === "@mobile" ? `width <= ${mobile}` :
      mobile ? `${mobile} < width <= ${tablet}` : `width <= ${tablet}`;
    return `@container npe-canvas-width (${condition}){${css}}`;
  }).join("");
  return stylesheet ? { className, stylesheet } : null;
}

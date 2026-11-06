import type { Node as PmNode } from "prosemirror-model";
import { hasBindings } from "../bindings/service";
import { isSupportedBlockCss, isBlockCssScopeClass } from "../schema/block-css";
import { borderDeclarations } from "../schema/border";
import { isColorSlug, isCustomColor } from "../schema/colors";
import type { BlockDefinition } from "../schema/definitions";
import { parseGradient } from "../schema/gradient";
import { SPACING_SIDES, spacingNames } from "../schema/spacing";
import { isAnchor, isClassName } from "../schema/supports";
import { typographyStyle } from "../schema/typography";
import { parseInline, serializeInline } from "../serialize/inline";
import type { Codec } from "../serialize/json";
import { onlyAttributes, supportedInline, inlineLiteralText } from "./figure-html";

const tokens = (value: unknown): string[] =>
  typeof value === "string"
    ? value
        .trim()
        .split(/\s+/)
        .filter((token) => token && !isBlockCssScopeClass(token))
    : [];
const LENGTH = /^(?:0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/;
// 不用 $ 结尾断言，避免把末尾换行当作合法语言令牌的一部分。
const isCodeLanguage = (value: unknown): value is string =>
  typeof value === "string" && value.length > 0 && !/[^a-zA-Z0-9_+#.-]/.test(value);
const typography = {
  fontFamily: "font-family",
  fontWeight: "font-weight",
  fontStyle: "font-style",
  lineHeight: "line-height",
  letterSpacing: "letter-spacing",
  textDecoration: "text-decoration",
  textTransform: "text-transform",
  textIndent: "text-indent",
  textColumns: "column-count",
  writingMode: "writing-mode",
} as const;
const pairs = [
  ["textColor", "customTextColor"],
  ["backgroundColor", "customBackgroundColor"],
  ["gradient", "customGradient"],
  ["fontSize", "customFontSize"],
  ...(["margin", "padding"] as const).flatMap((kind) =>
    SPACING_SIDES.map((side) => spacingNames(kind, side)),
  ),
] as const;
type Projection = Record<string, string | number | boolean | null>;
const borderFields = [
  ...["color", "style", "width"].map((field) => ["border", field, `border-${field}`] as const),
  ...["all", "topLeft", "topRight", "bottomLeft", "bottomRight"].map(
    (field) =>
      [
        "borderRadius",
        field,
        field === "all"
          ? "border-radius"
          : `border-${field.replace(/[A-Z]/g, (letter) => `-${letter.toLowerCase()}`)}-radius`,
      ] as const,
  ),
  ...["Top", "Right", "Bottom", "Left"].flatMap((side) =>
    ["color", "style", "width"].map(
      (field) => [`border${side}`, field, `border-${side.toLowerCase()}-${field}`] as const,
    ),
  ),
];
const borderKey = (record: string, field: string) => `${record}.${field}`;
const recordValue = (value: unknown): Record<string, unknown> =>
  value !== null && typeof value === "object" && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : {};
const wpBorderValue = (value: string) =>
  value.replace(/^var\(--np-color-([a-z0-9][a-z0-9-]*)\)$/, "var(--wp--preset--color--$1)");
const borderPreset = (value: string) => /^var\(--np-color-([a-z0-9][a-z0-9-]*)\)$/.exec(value)?.[1];

/** 源码使用 WP 的外观语法；额外 CSS 只显示标记，声明仍由原节点持有。 */
export function textHtmlSource(codec: Codec, node: PmNode, definition: BlockDefinition): string {
  const a = node.attrs;
  const code = definition.name === "core/code";
  const button = definition.name === "core/button";
  const root = document
    .createElement("template")
    .content.ownerDocument.createElement(
      code ? "pre" : definition.name === "core/heading" ? `h${a.level}` : "p",
    );
  const classes: string[] = code
    ? ["wp-block-code"]
    : definition.name === "core/heading"
      ? ["wp-block-heading"]
      : [];
  const align = button ? a.textAlign : a.align;
  if (!code && ["left", "center", "right"].includes(align)) classes.push(`has-text-align-${align}`);
  if (definition.supports?.fitText && a.fitText === true) classes.push("has-fit-text");
  if (definition.name === "core/paragraph" && a.dropCap) classes.push("has-drop-cap");
  const gradient = isColorSlug(a.gradient) ? a.gradient : null;
  const customGradient = !gradient && parseGradient(a.customGradient) ? a.customGradient : null;
  const border = borderDeclarations(a);
  const borderColor = border["border-color"];
  const borderColorPreset = borderColor ? borderPreset(borderColor) : null;
  const extraClasses = tokens(a.className);
  const isWidth = (name: string) => name === "alignwide" || (!code && name === "alignfull");
  // 新字段优先；旧文档只在自定义类记录宽度时，也将它放在 WP 的独立宽度位置。
  if (a.blockWidth === "wide" || (!code && a.blockWidth === "full"))
    classes.push(`align${a.blockWidth}`);
  else classes.push(...extraClasses.filter(isWidth));
  if (isClassName(typeof a.className === "string" ? a.className : ""))
    classes.push(
      ...extraClasses.filter(
        (name) =>
          name !== "has-custom-css" && name !== "has-fit-text" &&
          !isWidth(name) &&
          !(borderColor && (name === "has-border-color" || /^has-.+-border-color$/.test(name))) &&
          !((gradient || customGradient) && /^has-.+-gradient-background$/.test(name)) &&
          !(customGradient && /^has-.+-background-color$/.test(name)),
      ),
    );
  if (isColorSlug(a.style) && definition.styles?.some((style) => style.name === a.style))
    classes.push(`is-style-${a.style}`);
  if (borderColor) classes.push("has-border-color");
  if (borderColorPreset) classes.push(`has-${borderColorPreset}-border-color`);
  if (isSupportedBlockCss(a.customCss)) classes.push("has-custom-css");
  const css: string[] = borderFields.flatMap(([, , property]) => {
    const value = border[property];
    return value && !(property === "border-color" && borderColorPreset)
      ? [`${property}:${wpBorderValue(value)}`]
      : [];
  });
  const colorMarkers: string[] = [];
  if (gradient) classes.push(`has-${gradient}-gradient-background`);
  for (const [preset, custom, marker, property, suffix] of [
    ["textColor", "customTextColor", "has-text-color", "color", "color"],
    [
      "backgroundColor",
      "customBackgroundColor",
      "has-background",
      "background-color",
      "background-color",
    ],
  ] as const) {
    if (property === "background-color" && customGradient) css.push(`background:${customGradient}`);
    if (isColorSlug(a[preset])) {
      if (!(property === "background-color" && customGradient))
        classes.push(`has-${a[preset]}-${suffix}`);
      colorMarkers.push(marker);
    } else if (isCustomColor(a[custom])) {
      colorMarkers.push(marker);
      css.push(`${property}:${a[custom]}`);
    }
  }
  if ((gradient || customGradient) && !colorMarkers.includes("has-background"))
    colorMarkers.push("has-background");
  classes.push(...colorMarkers);
  if (isColorSlug(a.padding)) classes.push(`has-padding-${a.padding}`);
  for (const kind of ["margin", "padding"] as const) {
    for (const side of SPACING_SIDES) {
      if (code && kind === "margin" && (side === "left" || side === "right")) continue;
      const [preset, custom] = spacingNames(kind, side);
      if (isColorSlug(a[preset]))
        css.push(`${kind}-${side}:var(--wp--preset--spacing--${a[preset]})`);
      else if (
        typeof a[custom] === "string" &&
        LENGTH.test(a[custom]) &&
        (kind !== "padding" || !a[custom].startsWith("-"))
      )
        css.push(`${kind}-${side}:${a[custom]}`);
    }
  }
  const typeStyle = typographyStyle(definition, a);
  if (typeStyle) {
    if (button && typeStyle.includes("font-size:") && !isColorSlug(a.fontSize))
      classes.push("has-custom-font-size");
    if (isColorSlug(a.fontFamily)) classes.push(`has-${a.fontFamily}-font-family`);
    for (const declaration of typeStyle.split(";")) {
      if (declaration.startsWith("font-size:var(--np-font-size-"))
        classes.push(`has-${a.fontSize}-font-size`);
      else if (!declaration.startsWith("font-family:")) css.push(declaration);
    }
  }
  const anchor = isAnchor(typeof a.anchor === "string" ? a.anchor : "") ? a.anchor : null;
  if (definition.name === "core/heading" && anchor) root.setAttribute("id", anchor);
  if (classes.length) root.setAttribute("class", [...new Set(classes)].join(" "));
  if (definition.name !== "core/heading" && anchor) root.setAttribute("id", anchor);
  if (css.length) root.setAttribute("style", css.join(";"));
  if (code) {
    const content = root.ownerDocument.createElement("code");
    if (isCodeLanguage(a.language)) content.setAttribute("class", `language-${a.language}`);
    content.innerHTML = serializeInline(codec.schema, node.content);
    root.append(content);
  } else root.innerHTML = serializeInline(codec.schema, node.content);
  return root.outerHTML;
}

/** 检查原始声明和配套类，拒绝浏览器会静默丢弃的属性以及没有对应原值的 CSS 标记。 */
function read(root: Element, node: PmNode, definition: BlockDefinition): Projection | null {
  if (!onlyAttributes(root, ["class", "id", "style"])) return null;
  const names = tokens(root.getAttribute("class"));
  const code = definition.name === "core/code";
  const button = definition.name === "core/button";
  if (
    code &&
    names.some((name) =>
      /^(?:has-text-align-|has-drop-cap$|alignfull$|wp-block-heading$)/.test(name),
    )
  )
    return null;
  if (new Set(names).size !== names.length || !isClassName(names.join(" "))) return null;
  const remaining = new Set(names);
  const take = (name: string) => remaining.delete(name);
  take("wp-block-heading");
  if (code) take("wp-block-code");
  if (root.localName === "p" && names.includes("wp-block-heading")) return null;
  const next: Projection = {
    align: "left",
    anchor: root.getAttribute("id"),
    className: null,
    customCss: null,
    style: null,
  };
  next.fitText = definition.supports?.fitText && take("has-fit-text") ? true : null;
  if (next.anchor !== null && !isAnchor(next.anchor as string)) return null;
  const aligns = ["left", "center", "right"].filter((align) => take(`has-text-align-${align}`));
  if (aligns.length > 1) return null;
  if (button) {
    next.textAlign = aligns[0] ?? null;
    delete next.align;
  } else if (!code) next.align = aligns[0] ?? null;
  else delete next.align;
  const widths = ["wide", "full"].filter((width) => take(`align${width}`));
  if (widths.length > 1 || (button && widths.length)) return null;
  next.blockWidth = widths[0] ?? null;
  if (definition.name === "core/paragraph") next.dropCap = take("has-drop-cap");
  if (take("has-custom-css")) {
    if (!isSupportedBlockCss(node.attrs.customCss)) return null;
    next.customCss = node.attrs.customCss;
  }
  const declarations = new Map<string, string>();
  for (const entry of (root.getAttribute("style") ?? "").split(";")) {
    if (!entry.trim()) continue;
    const match = /^\s*([a-z-]+)\s*:\s*(.*?)\s*$/.exec(entry);
    if (!match || !match[2] || declarations.has(match[1]!)) return null;
    declarations.set(match[1]!, match[2]!);
  }
  const consume = (name: string): string | null => {
    const value = declarations.get(name) ?? null;
    declarations.delete(name);
    return value;
  };
  const borderClasses = [...remaining].filter((name) => /^has-.+-border-color$/.test(name));
  if (borderClasses.length > 1) return null;
  const presetBorder = borderClasses[0]?.slice(4, -13) ?? null;
  if (presetBorder && !isColorSlug(presetBorder)) return null;
  if (borderClasses[0]) take(borderClasses[0]);
  const hasBorderColor = take("has-border-color");
  for (const [record, field, property] of borderFields) {
    const raw = consume(property);
    if (property === "border-color" && presetBorder && raw) return null;
    const value =
      property === "border-color" && presetBorder
        ? `var:preset|color|${presetBorder}`
        : (raw?.replace(
            /^var\(--wp--preset--color--([a-z0-9][a-z0-9-]*)\)$/,
            "var:preset|color|$1",
          ) ?? null);
    if (value) {
      const canonical = borderDeclarations({ [record]: { [field]: value } })[property];
      if (!canonical || (raw && wpBorderValue(canonical) !== raw)) return null;
    }
    next[borderKey(record, field)] = value;
  }
  if (hasBorderColor !== !!next["border.color"]) return null;
  const hasCorners = borderFields.some(
    ([record, field]) =>
      record === "borderRadius" && field !== "all" && next[borderKey(record, field)],
  );
  if (next["borderRadius.all"] && hasCorners) {
    const existing = borderDeclarations(node.attrs);
    if (
      !existing["border-radius"] ||
      !borderFields.some(
        ([record, field, property]) =>
          record === "borderRadius" && field !== "all" && existing[property],
      )
    )
      return null;
  }
  const gradients = [...remaining].filter((name) => /^has-.+-gradient-background$/.test(name));
  if (gradients.length > 1) return null;
  const gradient = gradients[0]?.slice(4, -20) ?? null;
  const customGradient = consume("background");
  if (
    (gradient && (!isColorSlug(gradient) || customGradient)) ||
    (customGradient && !parseGradient(customGradient))
  )
    return null;
  if (gradients[0]) take(gradients[0]);
  next.gradient = gradient;
  next.customGradient = customGradient;
  for (const [preset, custom, marker, property, suffix] of [
    ["textColor", "customTextColor", "has-text-color", "color", "color"],
    [
      "backgroundColor",
      "customBackgroundColor",
      "has-background",
      "background-color",
      "background-color",
    ],
  ] as const) {
    const colorClasses = [...remaining].filter(
      (name) =>
        name !== "has-text-color" &&
        name.endsWith(`-${suffix}`) &&
        name.startsWith("has-") &&
        (suffix !== "color" || !name.endsWith("-background-color")),
    );
    if (colorClasses.length > 1) return null;
    const slug = colorClasses[0]?.slice(4, -suffix.length - 1) ?? null;
    const value = consume(property);
    if ((slug && (!isColorSlug(slug) || value)) || (value && !isCustomColor(value))) return null;
    if (property === "background-color" && customGradient && slug) return null;
    if (
      take(marker) !==
      !!(slug || value || (property === "background-color" && (gradient || customGradient)))
    )
      return null;
    if (slug) take(`has-${slug}-${suffix}`);
    next[preset] = slug;
    next[custom] = value;
  }
  const sizes = [...remaining].filter(
    (name) => /^has-.+-font-size$/.test(name) && !(button && name === "has-custom-font-size"),
  );
  if (sizes.length > 1) return null;
  next.fontSize = sizes[0]?.slice(4, -10) ?? null;
  if (next.fontSize && !isColorSlug(next.fontSize)) return null;
  if (sizes[0]) take(sizes[0]);
  const measuredSize = consume("font-size");
  const customSize = next.fitText ? null : measuredSize;
  if (button && take("has-custom-font-size") !== !!customSize) return null;
  if (
    customSize &&
    (next.fontSize ||
      typographyStyle(definition, { customFontSize: customSize }) !== `font-size:${customSize}`)
  )
    return null;
  next.customFontSize = customSize;
  const families = [...remaining].filter((name) => /^has-.+-font-family$/.test(name));
  if (families.length > 1) return null;
  const family = families[0]?.slice(4, -12) ?? null;
  if (family && !isColorSlug(family)) return null;
  if (families[0]) take(families[0]);
  for (const [name, property] of Object.entries(typography)) {
    const value = consume(property);
    next[name] = name === "fontFamily" ? family : name === "textColumns" && value ? Number(value) : value;
    if (!value) continue;
    if (name === "fontFamily") {
      const slug = /^var\(--wp--preset--font-family--([a-z0-9][a-z0-9-]*)\)$/.exec(value)?.[1];
      if (!slug || family) return null;
      next[name] = slug;
    } else if (typographyStyle(definition, { [name]: value }) !== `${property}:${value}`)
      return null;
  }
  const paddings = [...remaining].filter((name) => /^has-padding-/.test(name));
  if (paddings.length > 1) return null;
  next.padding = paddings[0]?.slice(12) ?? null;
  if (next.padding && !isColorSlug(next.padding)) return null;
  if (paddings[0]) take(paddings[0]);
  for (const kind of ["margin", "padding"] as const) {
    for (const side of SPACING_SIDES) {
      const [preset, custom] = spacingNames(kind, side);
      const value = consume(`${kind}-${side}`);
      if (button && kind === "margin") {
        if (value) return null;
        continue;
      }
      if (code && kind === "margin" && (side === "left" || side === "right")) {
        if (value) return null;
        continue;
      }
      const slug = value && /^var\(--wp--preset--spacing--([a-z0-9][a-z0-9-]*)\)$/.exec(value)?.[1];
      next[preset] = slug || null;
      next[custom] = value && !slug ? value : null;
      if (value && !slug && (!LENGTH.test(value) || (kind === "padding" && value.startsWith("-"))))
        return null;
    }
  }
  if (declarations.size) return null;
  const variants = (definition.styles ?? []).filter((style) => take(`is-style-${style.name}`));
  if (variants.length > 1) return null;
  next.style = variants[0]?.name ?? null;
  const existingClasses = new Set(tokens(node.attrs.className));
  if (
    [...remaining].some(
      (name) => /^(?:has-|align|wp-block-|is-style-)/.test(name) && !existingClasses.has(name),
    )
  )
    return null;
  next.className = [...remaining].join(" ") || null;
  return next;
}

/** 仅修改实际变化的投影；旧无属性标签继续只编辑正文和标题级别。 */
export function parseTextHtml(
  codec: Codec,
  node: PmNode,
  root: Element,
  definition: BlockDefinition,
): PmNode | null {
  if (hasBindings(node)) return null;
  const code = definition.name === "core/code";
  const content = code ? root.firstElementChild : null;
  if (code) {
    if (
      root.childNodes.length !== 1 ||
      content?.localName !== "code" ||
      !onlyAttributes(content, ["class"]) ||
      content.querySelector("br") ||
      !Array.from(content.childNodes).every(supportedInline)
    )
      return null;
    const language = content.getAttribute("class");
    if (
      language !== null &&
      (!language.startsWith("language-") || !isCodeLanguage(language.slice(9)))
    )
      return null;
  } else if (!Array.from(root.childNodes).every(supportedInline)) return null;
  const attrs = { ...node.attrs };
  // 编译作用域属于画布运行时，源码往返不能把它持久化成作者自定义类。
  if (
    typeof attrs.className === "string" &&
    attrs.className.split(/\s+/).some(isBlockCssScopeClass)
  )
    attrs.className = tokens(attrs.className).join(" ") || null;
  // 旧无属性 pre 的源码从未显示语言类，继续只改正文；WP 源码则可明确修改或移除语言。
  if (content?.hasAttribute("class")) attrs.language = content.getAttribute("class")!.slice(9);
  else if (code && root.attributes.length && isCodeLanguage(node.attrs.language))
    attrs.language = "";
  if (root.attributes.length) {
    const next = read(root, node, definition);
    const template = document.createElement("template");
    template.innerHTML = textHtmlSource(codec, node, definition);
    const previous = read(template.content.firstElementChild!, node, definition);
    if (!next || !previous) return null;
    // 自定义渐变会隐藏底色预设类；缺失的纯色投影不等于用户删除底色。
    if (
      next.customGradient &&
      !next.backgroundColor &&
      !next.customBackgroundColor &&
      previous.backgroundColor
    )
      next.backgroundColor = previous.backgroundColor;
    for (const name of Object.keys(next)) {
      if (name.includes(".")) continue;
      const same =
        name === "className"
          ? tokens(next[name]).sort().join(" ") === tokens(previous[name]).sort().join(" ")
          : next[name] === previous[name];
      if (!same) attrs[name] = next[name];
    }
    // 边框和圆角按实际变化的字段合并，保留同一记录中的未知键及未投影的旧值。
    for (const [record, field] of borderFields) {
      const key = borderKey(record, field);
      if (next[key] === previous[key]) continue;
      const value = { ...recordValue(attrs[record]) };
      if (next[key] === null) delete value[field];
      else value[field] = next[key];
      attrs[record] = Object.keys(value).length ? value : null;
    }
    for (const [preset, custom] of pairs) {
      if (next[preset] !== previous[preset] || next[custom] !== previous[custom]) {
        attrs[preset] = next[preset];
        attrs[custom] = next[custom];
      }
    }
    // 历史自定义类也可能承担已识别的外观；修改对应投影后清掉旧类，防止下一次生成时复活。
    const obsolete = new Set<string>();
    if (next["border.color"] !== previous["border.color"]) {
      obsolete.add("has-border-color");
      for (const name of tokens(attrs.className))
        if (/^has-.+-border-color$/.test(name)) obsolete.add(name);
    }
    if (next.blockWidth !== previous.blockWidth) {
      obsolete.add("alignwide");
      obsolete.add("alignfull");
    }
    if (next.style !== previous.style && previous.style) obsolete.add(`is-style-${previous.style}`);
    if (next.align !== previous.align) obsolete.add(`has-text-align-${previous.align}`);
    if (next.textAlign !== previous.textAlign) obsolete.add(`has-text-align-${previous.textAlign}`);
    if (next.dropCap !== previous.dropCap) obsolete.add("has-drop-cap");
    if (next.fontSize !== previous.fontSize && previous.fontSize)
      obsolete.add(`has-${previous.fontSize}-font-size`);
    if (next.fontFamily !== previous.fontFamily && previous.fontFamily)
      obsolete.add(`has-${previous.fontFamily}-font-family`);
    if (next.padding !== previous.padding && previous.padding)
      obsolete.add(`has-padding-${previous.padding}`);
    if (next.gradient !== previous.gradient && previous.gradient)
      obsolete.add(`has-${previous.gradient}-gradient-background`);
    for (const [name, marker, suffix] of [
      ["textColor", "has-text-color", "color"],
      ["backgroundColor", "has-background", "background-color"],
    ] as const) {
      if (next[name] !== previous[name]) {
        obsolete.add(marker);
        obsolete.add(`has-${previous[name]}-${suffix}`);
      }
    }
    if (tokens(attrs.className).some((name) => obsolete.has(name)))
      attrs.className =
        tokens(attrs.className)
          .filter((name) => !obsolete.has(name))
          .join(" ") || null;
  }
  if (definition.name === "core/heading") attrs.level = Number(root.localName[1]);
  try {
    // 只解析 code 内部，外层代码容器不产生行内 code 标记；所有缩进和换行逐字保留。
    const inline = parseInline(
      codec.schema,
      code ? content!.innerHTML : root.innerHTML,
      node,
      true,
    );
    if (code && inline.textBetween(0, inline.size) !== inlineLiteralText(content!)) return null;
    return node.type.createChecked(attrs, inline, node.marks);
  } catch {
    return null;
  }
}

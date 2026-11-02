import type { Node as PmNode } from "prosemirror-model";
import { isSupportedBlockCss, isBlockCssScopeClass } from "../schema/block-css";
import { isColorSlug, isCustomColor } from "../schema/colors";
import { parseGradient } from "../schema/gradient";
import { isAnchor, isClassName } from "../schema/supports";
import { onlyAttributes } from "./figure-html";

const ALIGN = ["left", "center", "right", "wide", "full"];
const LENGTH = /^(?:0|-?(?:\d+(?:\.\d+)?|\.\d+)(?:px|em|rem|vw|vh|%))$/;
const text = (value: unknown): string => (typeof value === "string" ? value : "");
const tokens = (value: string): string[] =>
  value
    .trim()
    .split(/\s+/)
    .filter((token) => token && !isBlockCssScopeClass(token));

/** WP 的分隔符使用背景色同时着色边线和点线；颜色和间距只投影当前模型支持的值。 */
export function separatorHtmlSource(node: PmNode): string {
  const attrs = node.attrs;
  const root = document
    .createElement("template")
    .content.ownerDocument.createElement(attrs.tagName === "div" ? "div" : "hr");
  const classes = ["wp-block-separator"];
  if (ALIGN.includes(attrs.align)) classes.push(`align${attrs.align}`);
  const preset = isColorSlug(attrs.backgroundColor) ? attrs.backgroundColor : "";
  const custom =
    !preset && isCustomColor(attrs.customBackgroundColor) ? attrs.customBackgroundColor : "";
  const gradient = isColorSlug(attrs.gradient) ? attrs.gradient : "";
  const customGradient =
    !gradient && parseGradient(attrs.customGradient) ? attrs.customGradient : "";
  if (preset || custom) classes.push("has-text-color");
  if (preset) classes.push(`has-${preset}-color`);
  classes.push(`has-${attrs.opacity === "css" ? "css" : "alpha-channel"}-opacity`);
  if (preset && !gradient && !customGradient) classes.push(`has-${preset}-background-color`);
  if (gradient) classes.push(`has-${gradient}-gradient-background`);
  if (preset || custom || gradient || customGradient) classes.push("has-background");
  const extra = text(attrs.className);
  if (isClassName(extra))
    classes.push(...tokens(extra).filter((name) => name !== "has-custom-css"));
  if (["wide", "dots"].includes(attrs.style)) classes.push(`is-style-${attrs.style}`);
  if (isSupportedBlockCss(attrs.customCss)) classes.push("has-custom-css");
  root.setAttribute("class", [...new Set(classes)].join(" "));
  if (isAnchor(text(attrs.anchor))) root.setAttribute("id", attrs.anchor);
  const declarations: string[] = [];
  if (custom) declarations.push(`background-color:${custom}`, `color:${custom}`);
  for (const side of ["Top", "Bottom"]) {
    const name = `margin${side}`;
    const value = attrs[name];
    const customValue = attrs[`customMargin${side}`];
    if (isColorSlug(value))
      declarations.push(`margin-${side.toLowerCase()}:var(--wp--preset--spacing--${value})`);
    else if (typeof customValue === "string" && LENGTH.test(customValue))
      declarations.push(`margin-${side.toLowerCase()}:${customValue}`);
  }
  if (declarations.length) root.setAttribute("style", declarations.join(";"));
  return root.localName === "hr" ? root.outerHTML.replace(/>$/, "/>") : root.outerHTML;
}

interface Projection {
  tagName: string;
  opacity: string;
  align: string | null;
  anchor: string | null;
  style: string | null;
  className: string | null;
  backgroundColor: string | null;
  customBackgroundColor: string | null;
  gradient: string | null;
  customGradient: string | null;
  customCss: string | null;
  marginTop: string | null;
  customMarginTop: string | null;
  marginBottom: string | null;
  customMarginBottom: string | null;
}

/** 先检查原始声明，避免浏览器丢弃非法 CSS 后把输入误判为合法。 */
function read(
  root: Element,
  existingClasses: ReadonlySet<string>,
  existingGradient: unknown,
  existingCss: unknown,
): Projection | null {
  if (
    !["hr", "div"].includes(root.localName) ||
    !onlyAttributes(root, ["class", "id", "style"]) ||
    root.childNodes.length
  )
    return null;
  const classes = tokens(root.getAttribute("class") ?? "");
  if (new Set(classes).size !== classes.length || !classes.includes("wp-block-separator"))
    return null;
  const remaining = new Set(classes);
  remaining.delete("wp-block-separator");
  const take = (name: string) => remaining.delete(name);
  const alpha = take("has-alpha-channel-opacity");
  const css = take("has-css-opacity");
  if (alpha === css) return null;
  const hasCustomCss = take("has-custom-css");
  if (hasCustomCss && !isSupportedBlockCss(existingCss)) return null;
  const aligns = ALIGN.filter((value) => take(`align${value}`));
  const variants = ["wide", "dots"].filter((value) => take(`is-style-${value}`));
  if (aligns.length > 1 || variants.length > 1) return null;
  const declarations = new Map<string, string>();
  for (const entry of (root.getAttribute("style") ?? "").split(";")) {
    if (!entry.trim()) continue;
    const match =
      /^\s*(background|background-color|color|margin-top|margin-bottom)\s*:\s*(.*?)\s*$/.exec(
        entry,
      );
    if (!match || !match[2] || declarations.has(match[1]!)) return null;
    declarations.set(match[1]!, match[2]!);
  }
  const backgroundClasses = [...remaining].filter((name) => /^has-.+-background-color$/.test(name));
  if (backgroundClasses.length > 1) return null;
  const textClasses = [...remaining].filter(
    (name) =>
      /^has-.+-color$/.test(name) && !["has-text-color", ...backgroundClasses].includes(name),
  );
  if (textClasses.length > 1) return null;
  const preset = backgroundClasses[0]?.slice(4, -17) ?? textClasses[0]?.slice(4, -6) ?? null;
  const custom = declarations.get("background-color") ?? null;
  const gradientClasses = [...remaining].filter((name) =>
    /^has-.+-gradient-background$/.test(name),
  );
  if (gradientClasses.length > 1) return null;
  const gradient = gradientClasses[0]?.slice(4, -20) ?? null;
  const declaredGradient = declarations.get("background") ?? null;
  if (gradient && (!isColorSlug(gradient) || declaredGradient)) return null;
  if (declaredGradient && !parseGradient(declaredGradient)) return null;
  // WordPress 的自定义渐变只写区块注释；源码保留已知值，不能凭一个空类创造渐变。
  const customGradient =
    declaredGradient ??
    (!gradient && remaining.has("has-background") && parseGradient(existingGradient)
      ? (existingGradient as string)
      : null);
  if (preset && (!isColorSlug(preset) || custom)) return null;
  if (
    custom &&
    (!isCustomColor(custom) || declarations.get("color")?.toLowerCase() !== custom.toLowerCase())
  )
    return null;
  if (preset || custom) {
    if (!take("has-text-color")) return null;
    if (preset) {
      const backgroundClass = take(`has-${preset}-background-color`);
      if ((!backgroundClass && !gradient && !customGradient) || !take(`has-${preset}-color`))
        return null;
    }
  }
  if (gradient && !take(`has-${gradient}-gradient-background`)) return null;
  if (preset || custom || gradient || customGradient) {
    if (!take("has-background")) return null;
  }
  if (declarations.has("color") && !custom) return null;
  const extra = [...remaining];
  // 保留扩展类，但不把无法表达的 WP 颜色、梯度或样式伪装为自定义类。
  if (
    extra.some(
      (name) => /^(?:has-|align|wp-block-|is-style-)/.test(name) && !existingClasses.has(name),
    ) ||
    !isClassName(extra.join(" "))
  )
    return null;
  const anchor = root.getAttribute("id");
  if (anchor !== null && !isAnchor(anchor)) return null;
  const result: Projection = {
    tagName: root.localName,
    opacity: css ? "css" : "alpha-channel",
    align: aligns[0] ?? null,
    anchor,
    style: variants[0] ?? null,
    className: extra.join(" ") || null,
    backgroundColor: preset,
    customBackgroundColor: custom,
    gradient,
    customGradient,
    customCss: hasCustomCss ? (existingCss as string) : null,
    marginTop: null,
    customMarginTop: null,
    marginBottom: null,
    customMarginBottom: null,
  };
  for (const side of ["Top", "Bottom"] as const) {
    const value = declarations.get(`margin-${side.toLowerCase()}`);
    if (!value) continue;
    const slug = /^var\(--wp--preset--spacing--([a-z0-9][a-z0-9-]*)\)$/.exec(value)?.[1];
    if (slug) result[`margin${side}`] = slug;
    else if (LENGTH.test(value)) result[`customMargin${side}`] = value;
    else return null;
  }
  return result;
}

/** 只写入发生变化的投影，身份、绑定、扩展元数据及未修改的历史值继续由原节点持有。 */
export function parseSeparatorHtml(node: PmNode, root: Element): PmNode | null {
  const existingClasses = new Set(tokens(text(node.attrs.className)));
  const existingGradient = isColorSlug(node.attrs.gradient) ? null : node.attrs.customGradient;
  const next = read(root, existingClasses, existingGradient, node.attrs.customCss);
  if (!next) return null;
  const template = document.createElement("template");
  template.innerHTML = separatorHtmlSource(node);
  const previous = read(
    template.content.firstElementChild!,
    existingClasses,
    existingGradient,
    node.attrs.customCss,
  );
  if (!previous) return null;
  const attrs = { ...node.attrs };
  // 编译作用域属于画布运行时，源码往返不能把它持久化成作者自定义类。
  if (
    typeof attrs.className === "string" &&
    attrs.className.split(/\s+/).some(isBlockCssScopeClass)
  )
    attrs.className = tokens(attrs.className).join(" ") || null;
  for (const name of Object.keys(next) as (keyof Projection)[]) {
    const same =
      name === "className"
        ? tokens(next[name] ?? "")
            .sort()
            .join(" ") ===
          tokens(previous[name] ?? "")
            .sort()
            .join(" ")
        : next[name] === previous[name];
    if (!same) attrs[name] = next[name];
  }
  // 成对字段同时清理，不能在移除预设后意外启用原先被遮蔽的历史自定义值。
  for (const [preset, custom] of [
    ["backgroundColor", "customBackgroundColor"],
    ["gradient", "customGradient"],
    ["marginTop", "customMarginTop"],
    ["marginBottom", "customMarginBottom"],
  ] as const) {
    if (next[preset] !== previous[preset] || next[custom] !== previous[custom]) {
      attrs[preset] = next[preset];
      attrs[custom] = next[custom];
    }
  }
  // 历史 className 也可能包含样式变体；编辑变体后将它迁移至独立字段，避免旧类重新出现。
  if (next.style !== previous.style) {
    attrs.className =
      tokens(text(attrs.className))
        .filter((name) => !["is-style-wide", "is-style-dots"].includes(name))
        .join(" ") || null;
  }
  try {
    return node.type.createChecked(attrs, node.content, node.marks);
  } catch {
    return null;
  }
}

import { Fragment, type Node as PmNode } from "prosemirror-model";
import { EXTRA_ATTRS, imageSource } from "../schema/schema";
import { imageAnchor, readImageAnchor } from "../schema/image-link";
import { parseInline, serializeInline } from "../serialize/inline";
import type { Codec } from "../serialize/json";
import { onlyAttributes, safeAddress, structuralChildren, supportedInline } from "./figure-html";
import { imageDimension, imageDimensionStyle, readImageDimensions } from "../schema/dimensions";
import { imageEffects, readImageEffects } from "../schema/image-effects";
import { BORDER_ATTRIBUTES, BORDER_CORNERS, borderRecord } from "../schema/border";
import { definitionOf } from "./blocks";

// HTML 数值属性保留旧整数写法；px/auto 通过安全的内联样式保存。
const MAX_DIMENSION = 2_147_483_647;

function text(value: unknown): string {
  return typeof value === "string" ? value : "";
}

/** 不把历史的非法尺寸改写为当前编辑器推测的值。 */
function dimensionSource(value: unknown): string | null {
  return typeof value === "number" &&
    Number.isSafeInteger(value) &&
    value >= 0 &&
    value <= MAX_DIMENSION
    ? String(value)
    : null;
}

/** 源码仅投影正文；惰性文档中的图片不会因打开源码而请求网络。 */
export function imageHtmlSource(codec: Codec, node: PmNode): string {
  const inert = document.createElement("template").content.ownerDocument;
  const figure = inert.createElement("figure");
  const img = inert.createElement("img");
  // 只使用显式地址和旧 url 回退，不固化媒体库按 size 生成的地址。
  img.setAttribute("src", imageSource(node.attrs));
  const decorative = node.attrs.isDecorative === true;
  img.setAttribute("alt", decorative ? "" : text(node.attrs.alt));
  if (typeof node.attrs.title === "string") img.setAttribute("title", node.attrs.title);
  if (decorative) img.setAttribute("role", "none");
  for (const name of ["width", "height"] as const) {
    const value = dimensionSource(node.attrs[name]);
    if (value !== null) img.setAttribute(name, value);
  }
  const style = imageDimensionStyle(node.attrs)
    ?.split(";")
    .filter(
      (part) =>
        !(
          part.startsWith("width:") &&
          (dimensionSource(node.attrs.width) !== null || imageDimension(node.attrs.width) === null)
        ) && !(part.startsWith("height:") && dimensionSource(node.attrs.height) !== null),
    )
    .join(";");
  const effects = imageEffects(node.attrs, definitionOf(codec, node.type));
  if (effects.className) img.setAttribute("class", effects.className);
  const combined = [style, effects.style].filter(Boolean).join(";");
  if (combined) img.setAttribute("style", combined);
  const link = imageAnchor(node.attrs);
  if (link) {
    const anchor = inert.createElement("a");
    for (const [key, value] of Object.entries(link)) anchor.setAttribute(key, value);
    anchor.appendChild(img);
    figure.appendChild(anchor);
  } else figure.appendChild(img);
  if (!decorative && node.content.size) {
    const caption = inert.createElement("figcaption");
    caption.innerHTML = serializeInline(codec.schema, node.content);
    figure.appendChild(caption);
  }
  return figure.outerHTML;
}

/** 只更新发生变化的正文字段，保留媒体、外观、锁及历史扩展属性。 */
export function parseImageHtml(codec: Codec, node: PmNode, root: Element): PmNode | null {
  if (root.localName !== "figure" || root.attributes.length) return null;
  const children = structuralChildren(root);
  if (!children || children.length < 1 || children.length > 2) return null;
  let img = children[0]!;
  let link = "";
  let linkAttrs: ReturnType<typeof readImageAnchor> = null;
  if (img.localName === "a") {
    if (
      !onlyAttributes(img, ["href", "target", "rel", "class"]) ||
      (img.hasAttribute("target") && img.getAttribute("target") !== "_blank")
    )
      return null;
    linkAttrs = readImageAnchor(img);
    if (!linkAttrs?.link) return null;
    link = linkAttrs.link;
    const linked = structuralChildren(img);
    if (!linked || linked.length !== 1) return null;
    img = linked[0]!;
  }
  if (
    img.localName !== "img" ||
    img.childNodes.length ||
    !onlyAttributes(img, ["src", "alt", "title", "width", "height", "role", "style", "class"])
  )
    return null;
  const caption = children[1];
  const effects = readImageEffects(img);
  if (!effects) return null;
  const expectedClasses = imageEffects(effects).className.split(" ").filter(Boolean);
  const classes = [...img.classList];
  if (classes.some((name) => !expectedClasses.includes(name))) return null;
  const dimensions = readImageDimensions(img as HTMLElement);
  const styles: Readonly<Record<string, string>> = {
    width: "width",
    height: "height",
    "aspect-ratio": "aspectRatio",
    "object-fit": "scale",
    "object-position": "focalPoint",
  };
  const declared = new Set<string>();
  for (const declaration of (img.getAttribute("style") ?? "")
    .split(";")
    .filter((part) => part.trim())) {
    const parts = declaration.split(":");
    const name = parts[0]?.trim().toLowerCase() ?? "";
    const key = styles[name];
    if (name === "box-shadow" || name.startsWith("border-")) continue;
    if (
      parts.length !== 2 ||
      !key ||
      dimensions[key] == null ||
      declared.has(name) ||
      /(?:!|\/\*|\*\/)/.test(parts[1]!) ||
      (name !== "width" && name !== "height" && /[()]/.test(parts[1]!))
    )
      return null;
    declared.add(name);
    if ((name === "width" || name === "height") && !imageDimension(parts[1]!.trim())) return null;
  }
  const decorative = img.getAttribute("role") === "none";
  if (
    (img.hasAttribute("role") && !decorative) ||
    (decorative && (link || caption || (img.getAttribute("alt") ?? "") !== ""))
  )
    return null;
  if (
    caption &&
    (caption.localName !== "figcaption" ||
      caption.attributes.length ||
      !Array.from(caption.childNodes).every(supportedInline))
  )
    return null;

  const src = img.getAttribute("src") ?? "";
  if (src !== "" && !safeAddress(src)) return null;
  const attrs = { ...node.attrs };
  // CSSOM 的空白、颜色格式变化不能把原有作者属性改写成浏览器的表示。
  const canonical = (values: Record<string, unknown>) => {
    const style = document
      .createElement("template")
      .content.ownerDocument.createElement("img").style;
    style.cssText = imageEffects(values).style ?? "";
    return style.cssText;
  };
  for (const name of [...BORDER_ATTRIBUTES, "shadow"]) {
    if (name === "shadow") {
      if (canonical({ shadow: effects.shadow }) !== canonical({ shadow: attrs.shadow }))
        attrs.shadow = effects.shadow ?? null;
      continue;
    }
    const next = { ...borderRecord(attrs[name]) };
    const incoming = borderRecord(effects[name]);
    for (const key of name === "borderRadius"
      ? ["all", ...BORDER_CORNERS]
      : ["color", "style", "width"]) {
      if (
        canonical({ [name]: { [key]: next[key] } }) ===
        canonical({ [name]: { [key]: incoming[key] } })
      )
        continue;
      if (incoming[key] === undefined) delete next[key];
      else next[key] = incoming[key];
    }
    if (JSON.stringify(next) !== JSON.stringify(borderRecord(attrs[name])))
      attrs[name] = Object.keys(next).length ? next : null;
  }
  if (decorative) attrs.isDecorative = true;
  else if (node.attrs.isDecorative === true) attrs.isDecorative = null;
  if (src !== imageSource(node.attrs)) {
    attrs.src = src;
    // 显式换地址（含清空）才移除旧回退，其他未知属性仍原样保留。
    const oldExtra: unknown = attrs[EXTRA_ATTRS];
    if (oldExtra && typeof oldExtra === "object" && !Array.isArray(oldExtra)) {
      const extra = { ...oldExtra } as Record<string, unknown>;
      delete extra.url;
      attrs[EXTRA_ATTRS] = Object.keys(extra).length ? extra : null;
    }
  }
  const alt = img.getAttribute("alt") ?? "";
  if (alt !== text(node.attrs.alt)) attrs.alt = alt;
  const title = img.getAttribute("title");
  if (title !== node.attrs.title) attrs.title = title;
  if (link !== text(node.attrs.link)) attrs.link = link;
  if (linkAttrs) Object.assign(attrs, linkAttrs);
  for (const name of ["width", "height"] as const) {
    if (declared.has(name)) {
      if (imageDimension(dimensions[name]) !== imageDimension(node.attrs[name]))
        attrs[name] = dimensions[name];
      continue;
    }
    const value = img.getAttribute(name);
    if (
      value === dimensionSource(node.attrs[name]) &&
      !(value === null && imageDimension(node.attrs[name]) !== null)
    )
      continue;
    if (value === null) attrs[name] = null;
    else {
      if (!/^\d+$/.test(value)) return null;
      const size = Number(value);
      if (!Number.isSafeInteger(size) || size < 0 || size > MAX_DIMENSION) return null;
      attrs[name] = size;
    }
  }
  for (const name of ["aspectRatio", "scale", "focalPoint"] as const) {
    if (JSON.stringify(dimensions[name] ?? null) !== JSON.stringify(node.attrs[name] ?? null))
      attrs[name] = dimensions[name] ?? null;
  }
  try {
    const content = caption
      ? parseInline(codec.schema, caption.innerHTML, node, true)
      : Fragment.empty;
    return node.type.createChecked(attrs, content, node.marks);
  } catch {
    return null;
  }
}

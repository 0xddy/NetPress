import { safeAddress } from "../canvas/figure-html";

// 图片链接的 rel 是作者内容；新窗口不能显式授予 opener。
function imageRel(value: unknown, target: unknown): string | null {
  if (typeof value !== "string" || !value.trim()) return null;
  if (target !== "_blank" || !value.split(/\s+/).some((token) => token.toLowerCase() === "opener"))
    return value;
  return (
    value
      .split(/\s+/)
      .filter((token) => token && token.toLowerCase() !== "opener")
      .join(" ") || null
  );
}

export function imageAnchor(
  attrs: Readonly<Record<string, unknown>>,
): Record<string, string> | null {
  if (
    attrs.isDecorative === true ||
    typeof attrs.link !== "string" ||
    !safeAddress(attrs.link, true)
  )
    return null;
  const result: Record<string, string> = { href: attrs.link };
  if (attrs.linkTarget === "_blank") result.target = "_blank";
  const rel = imageRel(attrs.rel, attrs.linkTarget);
  if (rel) result.rel = rel;
  if (typeof attrs.linkClass === "string" && attrs.linkClass) result.class = attrs.linkClass;
  return result;
}

export function readImageAnchor(anchor: Element) {
  const link = anchor.getAttribute("href");
  if (!safeAddress(link, true)) return null;
  const linkTarget = anchor.getAttribute("target") === "_blank" ? "_blank" : null;
  return {
    link,
    linkTarget,
    rel: imageRel(anchor.getAttribute("rel"), linkTarget),
    linkClass: anchor.getAttribute("class"),
  };
}

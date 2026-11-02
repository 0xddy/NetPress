/** 与服务端 BlockCss 共用的分隔符外观声明范围。 */
const property =
  /^(?:color|opacity|box-shadow|box-sizing|outline(?:-[a-z-]+)?|border(?:-[a-z-]+)?|background(?:-color|-image|-position|-size|-repeat)?|(?:min-|max-)?(?:width|height)|margin(?:-[a-z-]+)?|padding(?:-[a-z-]+)?|font(?:-[a-z-]+)?|text(?:-[a-z-]+)?|letter-spacing|line-height)$/;
const functions = new Set(
  "rgb rgba hsl hsla oklch oklab color color-mix linear-gradient radial-gradient repeating-linear-gradient repeating-radial-gradient calc min max clamp var".split(
    " ",
  ),
);

export function blockCssDeclarations(css: unknown): string | null {
  if (typeof css !== "string" || !css.trim() || css.length > 8192) return null;
  const declarations: string[] = [];
  for (const part of css
    .split(";")
    .map((entry) => entry.trim())
    .filter(Boolean)) {
    const colon = part.indexOf(":");
    if (colon < 1) return null;
    const name = part.slice(0, colon).trim().toLowerCase();
    const value = part.slice(colon + 1).trim();
    if (
      !property.test(name) ||
      !/^[a-zA-Z0-9#%.,()+*/! _\t\r\n-]+$/.test(value) ||
      value.includes("/*")
    )
      return null;
    for (const call of value.matchAll(/([a-zA-Z_-][a-zA-Z0-9_-]*)\(/g))
      if (!functions.has(call[1]!.toLowerCase())) return null;
    let depth = 0;
    for (const c of value) {
      if (c === "(") depth++;
      if (c === ")" && --depth < 0) return null;
    }
    if (depth !== 0) return null;
    declarations.push(`${name}:${value}`);
  }
  return declarations.length ? declarations.join(";") : null;
}

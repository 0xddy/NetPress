/** 与服务端 BlockCss 共用的分隔符外观声明范围。 */
const property =
  /^(?:color|opacity|box-shadow|box-sizing|outline(?:-[a-z-]+)?|border(?:-[a-z-]+)?|background(?:-color|-image|-position|-size|-repeat)?|(?:min-|max-)?(?:width|height)|margin(?:-[a-z-]+)?|padding(?:-[a-z-]+)?|font(?:-[a-z-]+)?|text(?:-[a-z-]+)?|letter-spacing|word-spacing|line-height)$/;
// 与 .NET Trim / 正则 \s 对齐；JS 的 \s 额外包含 BOM，却不包含 U+0085。
const whitespace =
  "[\\u0009-\\u000d\\u0020\\u0085\\u00a0\\u1680\\u2000-\\u200a\\u2028\\u2029\\u202f\\u205f\\u3000]";
const trim = (value: string) =>
  value.replace(new RegExp(`^${whitespace}+|${whitespace}+$`, "g"), "");
const complete = (pattern: RegExp, value: string) => pattern.exec(value)?.[0] === value;
const functions = new Set(
  "rgb rgba hsl hsla oklch oklab color color-mix linear-gradient radial-gradient repeating-linear-gradient repeating-radial-gradient calc min max clamp var".split(
    " ",
  ),
);

export function blockCssDeclarations(css: unknown): string | null {
  if (typeof css !== "string" || !trim(css) || css.length > 8192) return null;
  const declarations: string[] = [];
  for (const part of css.split(";").map(trim).filter(Boolean)) {
    const colon = part.indexOf(":");
    if (colon < 1) return null;
    const name = trim(part.slice(0, colon)).toLowerCase();
    const value = trim(part.slice(colon + 1));
    if (
      !complete(property, name) ||
      !complete(/^[a-zA-Z0-9#%.,()+*/! _\t\r\n-]+$/, value) ||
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

const selectorPart =
  /^(?:&|\*|[a-zA-Z][a-zA-Z0-9-]*)?(?:[.#][a-zA-Z_][a-zA-Z0-9_-]*|:(?:hover|focus|focus-visible|focus-within|active|first-child|last-child|only-child|empty|checked|disabled)|::(?:before|after|marker))*$/;
const mediaCondition = `\\(${whitespace}*(?:(?:min-|max-)(?:width|height)${whitespace}*:${whitespace}*(?:\\p{Nd}+(?:\\.\\p{Nd}+)?|\\.\\p{Nd}+)(?:px|em|rem)|orientation${whitespace}*:${whitespace}*(?:portrait|landscape)|prefers-reduced-motion${whitespace}*:${whitespace}*(?:reduce|no-preference)|prefers-color-scheme${whitespace}*:${whitespace}*(?:light|dark))${whitespace}*\\)`;
const mediaRule = new RegExp(
  `^@media${whitespace}+(?:(?:screen|print|all)(?:${whitespace}+and${whitespace}+${mediaCondition}){0,3}|${mediaCondition}(?:${whitespace}+and${whitespace}+${mediaCondition}){0,2})$`,
  "u",
);

function resolveSelectors(parents: readonly string[], input: string): string[] | null {
  if (!input.length || input.length > 256) return null;
  const branches = input.split(",");
  if (parents.length * branches.length > 16) return null;
  const selectors: string[] = [];
  for (const branch of branches) {
    const parts = branch
      .replaceAll(">", " > ")
      .split(/[ \t\r\n\f]+/)
      .filter(Boolean);
    if (!parts.length || parts.length > 12 || parts.at(-1) === ">") return null;
    for (let i = 0; i < parts.length; i++) {
      const part = parts[i]!;
      if (part === ">") {
        if (i > 0 && parts[i - 1] === ">") return null;
      } else if (!complete(selectorPart, part) || (i > 0 && part.includes("&"))) return null;
    }
    const relative = parts.join(" ");
    for (const parent of parents)
      selectors.push(
        relative.startsWith("&") ? parent + relative.slice(1) : `${parent} ${relative}`,
      );
  }
  return selectors;
}

/** 与服务端按 UTF-16 code unit 计算相同的 FNV-1a 64 位签名。 */
export function scopedBlockCss(
  css: unknown,
  canvasPrefix?: string,
): { className: string; stylesheet: string } | null {
  if (
    typeof css !== "string" ||
    !trim(css) ||
    css.length > 8192 ||
    !css.includes("{") ||
    (canvasPrefix !== undefined && canvasPrefix !== ".npe-canvas")
  )
    return null;
  const className = blockCssScopeName(css);
  let position = 0;
  let groups = 0;
  let hasDeclarations = false;
  let canonicalLength = 0;
  const output: string[] = [];
  const append = (value: string) => {
    canonicalLength += value.length;
    output.push(value);
  };
  const read = (selectors: readonly string[], depth: number): boolean => {
    const declarations: string[] = [];
    while (position <= css.length) {
      const relativeEnd = css.slice(position).search(/[;{}]/);
      const end = relativeEnd < 0 ? -1 : position + relativeEnd;
      const delimiter = end < 0 ? "" : css[end]!;
      const token = trim(css.slice(position, end < 0 ? css.length : end));
      position = end < 0 ? css.length + 1 : end + 1;
      if (delimiter !== "{" && token.length) {
        const declaration = blockCssDeclarations(token);
        if (!declaration) return false;
        declarations.push(declaration);
      }
      if (delimiter === ";") continue;
      if (declarations.length) {
        const rule = `{${declarations.join(";")}}`;
        // 规范输出的长度门禁与服务端一致，画布前缀只影响投影，不改变接受范围或签名。
        canonicalLength += selectors.join(",").length + rule.length;
        output.push(
          selectors
            .map((selector) => (canvasPrefix ? `${canvasPrefix} ${selector}` : selector))
            .join(",") + rule,
        );
        declarations.length = 0;
        hasDeclarations = true;
      }
      if (canonicalLength > 32768) return false;
      if (!delimiter) return depth === 0;
      if (delimiter === "}") return depth > 0;
      if (depth >= 4 || ++groups > 64) return false;
      if (token.startsWith("@")) {
        if (!complete(mediaRule, token)) return false;
        append(`${token}{`);
        if (!read(selectors, depth + 1)) return false;
        append("}");
      } else {
        const nested = resolveSelectors(selectors, token);
        if (!nested || !read(nested, depth + 1)) return false;
      }
    }
    return false;
  };
  return read([`.${className}`], 0) && hasDeclarations && canonicalLength <= 32768
    ? { className, stylesheet: output.join("") }
    : null;
}

export function isSupportedBlockCss(css: unknown): boolean {
  return blockCssDeclarations(css) !== null || scopedBlockCss(css) !== null;
}

/** 与 SDK 共用 UTF16 code unit 的 FNV-1a 64 位签名。 */
export function blockCssScopeName(css: string): string {
  let hash = 14695981039346656037n;
  for (let i = 0; i < css.length; i++)
    hash = BigInt.asUintN(64, (hash ^ BigInt(css.charCodeAt(i))) * 1099511628211n);
  return `np-custom-css-${hash.toString(16).padStart(16, "0")}`;
}

export function isBlockCssScopeClass(value: string): boolean {
  return complete(/^(?:np-custom-css-[0-9a-f]{16}|wp-custom-css-[0-9]+)$/, value);
}

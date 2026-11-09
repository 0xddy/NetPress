/** 将 CSS 长度映射到当前画布视口，保留字符串、链接和变量回退。 */
export function canvasViewportCss(css: string, fixedHeight = false): string {
  const units = /"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|(?<![\w-])url\((?:"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|\\.|[^)'"\\])*\)|var\(\s*--npe-preview-viewport(?:-height)?-unit\s*,\s*1v[wh]\s*\)|(?<![\w.#%-])([+-]?(?:[0-9]*\.[0-9]+|[0-9]+))(vw|vh)(?![\w-])/gi;
  return css.replace(units, (token: string, amount: string | undefined, length: string | undefined) => {
    const height = length?.toLowerCase() === "vh";
    if (amount === undefined || (height && !fixedHeight)) return token;
    const unit = height ? "var(--npe-preview-viewport-height-unit,1vh)" : "var(--npe-preview-viewport-unit,1vw)";
    return amount === "1" ? unit : `calc(${amount} * ${unit})`;
  });
}

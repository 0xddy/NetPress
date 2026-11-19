const BACKDROP_STOPS = ["base", "contrast", "accent-1", "accent-2"];
const PALETTE_SLUG = /^[a-z\d-]{1,64}$/i;

/** 以同一份站点预览的背景、文字、按钮及调色板更新总览样卡。 */
export function refreshOverviewSample(form: HTMLFormElement, preview: Document, styles: CSSStyleDeclaration, slugs: string): void {
  const sample = form.querySelector<HTMLElement>("[data-site-style-sample]");
  const view = preview.defaultView;
  if (!sample || !view) return;

  const surface = styles.backgroundColor;
  const text = styles.color;
  const gradient = sampleGradient(styles.backgroundImage);
  // 隐藏样例借用前台的元素规则及颜色令牌，浏览器负责把各类 CSS 色值转为可比较的计算值。
  const probe = preview.createElement("div");
  probe.hidden = true;
  const button = preview.createElement("button");
  button.type = "button";
  button.className = "np-button wp-element-button";
  const swatches = slugs.split(",").filter(slug => PALETTE_SLUG.test(slug)).map(slug => {
    const item = preview.createElement("span");
    item.style.setProperty("color", `var(--np-color-${slug})`, "important");
    return item;
  });
  probe.append(button, ...swatches);
  preview.body.append(probe);
  const buttonColor = view.getComputedStyle(button).backgroundColor;
  const palette = swatches.map(swatch => view.getComputedStyle(swatch).color);
  probe.remove();

  const highlights = [
    ...palette.filter(color => color === text),
    ...palette.filter(color => color === buttonColor),
    ...palette,
  ].filter(color => color && color !== surface);

  sample.style.setProperty("--pg-style-surface", surface);
  sample.style.setProperty("--pg-style-gradient", gradient);
  sample.style.setProperty("--pg-style-text", text);
  sample.style.setProperty("--pg-style-swatch-1", highlights[0] ?? text);
  sample.style.setProperty("--pg-style-swatch-2", highlights[1] ?? buttonColor);
  BACKDROP_STOPS.forEach((name, index) => sample.style.setProperty(`--pg-style-${name}`, palette[index] ?? ""));
  sample.setAttribute("data-site-style-sample-ready", "");
}

function sampleGradient(background: string): string {
  // 站点可叠加媒体图片，样卡只复用排在图片之前的渐变层。
  const first = background.split(/,\s*(?:url|image-set)\(/i, 1)[0] ?? "";
  return /^(?:repeating-)?(?:linear|radial|conic)-gradient\(/.test(first) && !/url\(/i.test(first) ? first : "none";
}

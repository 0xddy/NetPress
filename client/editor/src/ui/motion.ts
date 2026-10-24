/**
 * 减少动效（第 10 周的无障碍收尾）：CSS 那边在 editor.css / revisions.css 末尾关过渡与动画，
 * JS 这边用这两个小工具——滚动别平滑、要加动画先问一句。
 * 没有 matchMedia 的环境（jsdom）当成「不减少」。
 */

/** 系统里开了「减少动态效果」吗。 */
export function prefersReducedMotion(): boolean {
  if (typeof window === "undefined" || typeof window.matchMedia !== "function") return false;
  try {
    return window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  } catch {
    return false;
  }
}

/** scrollIntoView / scrollTo 的 behavior：减少动效时不平滑。 */
export function scrollBehavior(): ScrollBehavior {
  return prefersReducedMotion() ? "auto" : "smooth";
}

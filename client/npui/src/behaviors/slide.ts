// 展开 / 收起 / 淡入淡出的动画，照 WordPress 后台里 jQuery 的 slideDown / slideUp / fadeIn / fadeOut / fadeTo：
// - 展开、收起动的是高度、上下内边距、上下外边距（0 ↔ 原值），过程中 overflow: hidden；缓动是 jQuery 的 swing（0.5 − cos(πp)/2，
//   用 linear() 逐点表示），「fast」= 200ms、缺省 = 400ms。系统开了「减少动态效果」就不动，直接到终态。
// - 挂载：<details data-np-slide[="毫秒"]>——点 summary 时接管开合，展开 / 收起都有动画（缺省 200ms，即 post.js 的 slideDown('fast')）；
//   同名（name）的互斥组里打开一个时，其余的同时收起（WordPress accordion.js：兄弟 slideUp、自己 slideToggle）。
//   内容是 summary 后面的第一个元素。别的脚本要收起时用 closeDetails()：收起过程中 details 带 is-closing（「编辑」链接照 WordPress 立刻露出来）。
// - [data-np-slide-toggle="<目标 id>"]（链接，没有脚本时照常导航）：就地 slideDown / slideUp('fast') 目标，切自己的 aria-expanded 与
//   最近的 [data-np-slide-owner] 的 is-open；[data-np-slide-cancel="<目标 id>"]：把目标里的控件还原成页面加载时的值，直接藏起来，
//   并在目标上派发冒泡的 np-slide-cancel 事件（WordPress nav-menu.js 的菜单项「编辑」与「取消」）。
// - a[data-np-fade-leave="选择器"][data-np-fade-ms]：点了先把目标淡出（缺省 200ms），再照常跟链接走（WordPress 关主题详情 fadeOut(130)、
//   取消回复 fadeOut('fast')；NetPress 这些是服务端渲染的，所以淡出完再导航）。a[data-np-esc]：按 Esc 等于点它（主题详情的关闭）。

import { closestFrom } from "./util";

/** jQuery 的 'fast'。 */
export const FAST = 200;

/** jQuery 的缺省时长（'normal'）。 */
export const NORMAL = 400;

/** jQuery 的 swing 缓动（0.5 − cos(πp)/2）：取 21 个点的 linear()；不认 linear() 的浏览器退回近似的 cubic-bezier。 */
export const SWING = "linear(0, 0.0062, 0.0245, 0.0545, 0.0955, 0.1464, 0.2061, 0.273, 0.3455, 0.4218, 0.5, 0.5782, 0.6545, 0.727, 0.7939, 0.8536, 0.9045, 0.9455, 0.9755, 0.9938, 1)";
const SWING_FALLBACK = "cubic-bezier(0.37, 0, 0.63, 1)";

const SLIDE = "np-slide";
const FADE = "np-fade";

const ZERO: Keyframe = { height: "0px", paddingTop: "0px", paddingBottom: "0px", marginTop: "0px", marginBottom: "0px" };

let installed = false;

/** 正在跟链接走的点击（淡出完自己再点一次，这次放行）。 */
const passing = new WeakSet<Element>();

/** 装上（幂等；全靠事件委托）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("click", onClick);
  // 捕获阶段：赶在 Blazor 增强导航（document 上的冒泡监听）接管链接之前
  document.addEventListener("click", onLink, true);
  document.addEventListener("keydown", onKeyDown);
}

function onKeyDown(event: KeyboardEvent): void {
  if (event.key !== "Escape" || event.defaultPrevented || event.isComposing) {
    return;
  }

  const target = event.target instanceof Element ? event.target : null;
  if (target?.closest("input, textarea, select, [contenteditable], dialog") != null) {
    return;
  }

  const link = document.querySelector<HTMLAnchorElement>("a[data-np-esc]");
  if (link !== null) {
    event.preventDefault();
    link.click();
  }
}

/** 系统里开了「减少动态效果」吗（没有 matchMedia 的环境当成不减少）。 */
export function reducedMotion(): boolean {
  try {
    return typeof window.matchMedia === "function" && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  } catch {
    return false;
  }
}

function animatable(el: HTMLElement, duration: number): boolean {
  return duration > 0 && typeof el.animate === "function" && !reducedMotion();
}

function stop(el: Element, id: string): void {
  if (typeof el.getAnimations !== "function") {
    return;
  }

  for (const animation of el.getAnimations()) {
    if (animation.id === id) {
      animation.cancel();
    }
  }
}

function box(el: HTMLElement): Keyframe {
  const style = getComputedStyle(el);
  return {
    height: style.height,
    paddingTop: style.paddingTop,
    paddingBottom: style.paddingBottom,
    marginTop: style.marginTop,
    marginBottom: style.marginBottom,
  };
}

async function play(el: HTMLElement, frames: Keyframe[], duration: number, id: string): Promise<boolean> {
  let animation: Animation;
  try {
    animation = el.animate(frames, { duration, easing: SWING, fill: "forwards", id });
  } catch {
    animation = el.animate(frames, { duration, easing: SWING_FALLBACK, fill: "forwards", id });
  }

  try {
    await animation.finished;
    return true;
  } catch {
    // 被新的动画取消了：别做收尾
    return false;
  }
}

/** 展开：先显示（去掉 hidden），再从 0 动到原尺寸。 */
export async function slideDown(el: HTMLElement, duration = FAST): Promise<void> {
  stop(el, SLIDE);
  el.hidden = false;
  if (!animatable(el, duration)) {
    return;
  }

  const end = box(el);
  if (await play(el, [{ ...ZERO, overflow: "hidden" }, { ...end, overflow: "hidden" }], duration, SLIDE)) {
    stop(el, SLIDE);
  }
}

/** 收起：从现在的尺寸动到 0，然后 hide（缺省设 hidden）；收尾时把动画撤掉，元素回到自己的样式。 */
export async function slideUp(el: HTMLElement, duration = FAST, hide: (el: HTMLElement) => void = (e) => (e.hidden = true)): Promise<void> {
  stop(el, SLIDE);
  if (!animatable(el, duration)) {
    hide(el);
    return;
  }

  const start = box(el);
  if (await play(el, [{ ...start, overflow: "hidden" }, { ...ZERO, overflow: "hidden" }], duration, SLIDE)) {
    hide(el);
    stop(el, SLIDE);
  }
}

/** 淡到某个不透明度（jQuery fadeTo）；停在那里，直到 resetFade。 */
export async function fadeTo(el: HTMLElement, duration: number, opacity: number): Promise<void> {
  if (!animatable(el, duration)) {
    return;
  }

  const from = getComputedStyle(el).opacity;
  stop(el, FADE);
  await play(el, [{ opacity: from }, { opacity: String(opacity) }], duration, FADE);
}

/** 撤掉 fadeTo 留下的不透明度。 */
export function resetFade(el: HTMLElement): void {
  stop(el, FADE);
}

/** 淡出后 hide（jQuery fadeOut）。 */
export async function fadeOut(el: HTMLElement, duration = NORMAL, hide: (el: HTMLElement) => void = (e) => (e.hidden = true)): Promise<void> {
  await fadeTo(el, duration, 0);
  hide(el);
  resetFade(el);
}

/** 显示后从透明淡入（jQuery fadeIn）。 */
export async function fadeIn(el: HTMLElement, duration = NORMAL): Promise<void> {
  el.hidden = false;
  if (!animatable(el, duration)) {
    return;
  }

  stop(el, FADE);
  if (await play(el, [{ opacity: "0" }, { opacity: "1" }], duration, FADE)) {
    stop(el, FADE);
  }
}

function panelOf(details: HTMLDetailsElement): HTMLElement | null {
  const summary = details.querySelector(":scope > summary");
  const next = summary?.nextElementSibling ?? null;
  return next instanceof HTMLElement ? next : null;
}

function durationOf(details: HTMLElement): number {
  const value = Number(details.dataset["npSlide"]);
  return details.dataset["npSlide"] !== "" && Number.isFinite(value) && value >= 0 ? value : FAST;
}

/** 滚回页面顶部（jQuery 的 $('html, body').animate({ scrollTop: 0 })：400ms、swing）。 */
export function scrollToTop(duration = NORMAL): void {
  const start = window.scrollY;
  if (start <= 0 || duration <= 0 || reducedMotion()) {
    window.scrollTo(0, 0);
    return;
  }

  const t0 = performance.now();
  const step = (now: number): void => {
    const p = Math.min(1, (now - t0) / duration);
    window.scrollTo(0, Math.round(start * (1 - (0.5 - Math.cos(p * Math.PI) / 2))));
    if (p < 1) {
      requestAnimationFrame(step);
    }
  };
  requestAnimationFrame(step);
}

/** 带动画打开一个 details[data-np-slide]；同名组里开着的同时收起。 */
export function openDetails(details: HTMLDetailsElement): Promise<void> {
  details.classList.remove("is-closing");
  const duration = durationOf(details);
  const name = details.getAttribute("name");
  const closing: Array<Promise<void>> = [];
  if (name !== null && name !== "") {
    // 先摘掉 name，免得浏览器的互斥规则把别的立刻关掉（那样就没有收起动画了）；别的都收完再挂回去
    details.removeAttribute("name");
    for (const other of document.querySelectorAll<HTMLDetailsElement>(`details[name="${CSS.escape(name)}"]`)) {
      if (other !== details && other.open) {
        closing.push(closeDetails(other));
      }
    }
  }

  details.open = true;
  const panel = panelOf(details);
  const opening = panel === null ? Promise.resolve() : slideDown(panel, duration);
  return Promise.all([opening, ...closing]).then(() => {
    if (name !== null && name !== "") {
      details.setAttribute("name", name);
    }
  });
}

/** 带动画收起一个 details（收起过程中带 is-closing）。 */
export async function closeDetails(details: HTMLDetailsElement): Promise<void> {
  if (!details.open) {
    return;
  }

  const panel = panelOf(details);
  if (panel === null) {
    details.open = false;
    return;
  }

  details.classList.add("is-closing");
  await slideUp(panel, durationOf(details), () => {
    if (details.classList.contains("is-closing")) {
      details.open = false;
      details.classList.remove("is-closing");
    }
  });
}

function onClick(event: MouseEvent): void {
  if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) {
    return;
  }

  const summary = closestFrom(event.target, "details[data-np-slide] > summary");
  if (summary !== null) {
    const details = summary.parentElement as HTMLDetailsElement;
    event.preventDefault();
    if (details.open && !details.classList.contains("is-closing")) {
      void closeDetails(details);
    } else {
      void openDetails(details);
    }
  }
}

function setExpanded(toggle: Element, open: boolean): void {
  toggle.setAttribute("aria-expanded", open ? "true" : "false");
  toggle.closest("[data-np-slide-owner]")?.classList.toggle("is-open", open);
}

/** 把控件还原成页面加载时（HTML 里写的）值。 */
function resetControls(root: Element): void {
  for (const control of root.querySelectorAll<HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement>("input, select, textarea")) {
    if (control instanceof HTMLSelectElement) {
      for (const option of control.options) {
        option.selected = option.defaultSelected;
      }
    } else if (control instanceof HTMLInputElement && (control.type === "radio" || control.type === "checkbox")) {
      control.checked = control.defaultChecked;
    } else {
      control.value = control.defaultValue;
    }
  }
}

function onLink(event: MouseEvent): void {
  if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) {
    return;
  }

  const toggle = closestFrom(event.target, "[data-np-slide-toggle]");
  const toggleTarget = toggle === null ? null : document.getElementById(toggle.dataset["npSlideToggle"] ?? "");
  if (toggle !== null && toggleTarget !== null) {
    event.preventDefault();
    event.stopPropagation();
    const open = toggleTarget.hidden;
    setExpanded(toggle, open);
    void (open ? slideDown(toggleTarget) : slideUp(toggleTarget));
    return;
  }

  const cancel = closestFrom(event.target, "[data-np-slide-cancel]");
  const id = cancel?.dataset["npSlideCancel"] ?? "";
  const cancelTarget = cancel === null ? null : document.getElementById(id);
  if (cancel !== null && cancelTarget !== null) {
    event.preventDefault();
    event.stopPropagation();
    resetControls(cancelTarget);
    stop(cancelTarget, SLIDE);
    cancelTarget.hidden = true;
    // 还原控件不发 input / change：让页面行为（如菜单条上的标题）自己跟着还原
    cancelTarget.dispatchEvent(new CustomEvent("np-slide-cancel", { bubbles: true }));
    const owner = document.querySelector<HTMLElement>(`[data-np-slide-toggle="${CSS.escape(id)}"]`);
    if (owner !== null) {
      setExpanded(owner, false);
      owner.focus();
    }

    return;
  }

  const link = closestFrom(event.target, "a[data-np-fade-leave]");
  if (!(link instanceof HTMLAnchorElement)) {
    return;
  }

  if (passing.has(link)) {
    passing.delete(link);
    return;
  }

  const target = document.querySelector<HTMLElement>(link.dataset["npFadeLeave"] ?? "");
  const duration = Number(link.dataset["npFadeMs"] ?? FAST);
  if (target === null || !animatable(target, duration)) {
    return;
  }

  event.preventDefault();
  event.stopPropagation();
  void fadeTo(target, duration, 0).then(() => {
    // 再点一次，交给 Blazor 的增强导航（或浏览器）照常处理
    passing.add(link);
    link.click();
  });
}

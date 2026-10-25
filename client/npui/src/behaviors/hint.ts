// 按钮上的提示气泡（WordPress 7.1 的 wp-tooltip.js「is-tooltip」：编辑框的上移 / 下移 / 显示或隐藏面板）。
// 挂载：[data-np-hint="文字"]。指针移入或获得焦点 300ms 后在元素正上方出黑底小气泡（上面放不下翻到下面），移出、失焦或按 Esc 立刻收起。
// 全页只有一个气泡元素（role="tooltip"），按钮自己有 aria-label，所以不另挂 aria-describedby。

import { closestFrom, make } from "./util";

/** 出现前的延迟（wp-tooltip.js 的 setTimeout 300）。 */
export const HINT_DELAY = 300;

/** 气泡与元素的间距（wp-tooltip.css 的 is-tooltip：margin 0，紧贴）。 */
const GAP = 0;

let installed = false;
let timer = 0;
let owner: HTMLElement | null = null;

/** 装上提示气泡（幂等；全靠事件委托）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("mouseover", onEnter);
  document.addEventListener("focusin", onEnter);
  document.addEventListener("mouseout", onLeave);
  document.addEventListener("focusout", onLeave);
  document.addEventListener("keydown", (event) => {
    if (event.key === "Escape") {
      hide();
    }
  });
  // 换页（增强导航）时收起
  document.addEventListener("blazor:enhancedload", hide);
}

function bubble(): HTMLElement {
  const existing = document.getElementById("np-hint");
  if (existing !== null) {
    return existing;
  }

  const element = make("div", "np-scope np-hint");
  element.id = "np-hint";
  element.setAttribute("role", "tooltip");
  element.hidden = true;
  document.body.append(element);
  return element;
}

function onEnter(event: Event): void {
  const target = closestFrom(event.target, "[data-np-hint]");
  if (target === null || target === owner) {
    return;
  }

  hide();
  owner = target;
  timer = window.setTimeout(() => {
    show(target);
  }, HINT_DELAY);
}

function onLeave(event: Event): void {
  const target = closestFrom(event.target, "[data-np-hint]");
  if (target === null || target !== owner) {
    return;
  }

  // 在元素内部从一个子节点移到另一个子节点不算离开
  const related = (event as MouseEvent | FocusEvent).relatedTarget;
  if (related instanceof Node && target.contains(related)) {
    return;
  }

  hide();
}

function show(target: HTMLElement): void {
  if (!target.isConnected) {
    return;
  }

  const element = bubble();
  element.textContent = target.dataset["npHint"] ?? "";
  element.hidden = false;
  const rect = target.getBoundingClientRect();
  const width = element.offsetWidth;
  const height = element.offsetHeight;
  const left = Math.min(Math.max(4, rect.left + rect.width / 2 - width / 2), document.documentElement.clientWidth - width - 4);
  const above = rect.top - height - GAP;
  const top = above >= 0 ? above : rect.bottom + GAP;
  element.style.setProperty("left", `${String(left + window.scrollX)}px`);
  element.style.setProperty("top", `${String(top + window.scrollY)}px`);
}

/** 收起气泡。 */
export function hide(): void {
  window.clearTimeout(timer);
  owner = null;
  const element = document.getElementById("np-hint");
  if (element !== null) {
    element.hidden = true;
  }
}

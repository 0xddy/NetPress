// 离开确认。挂载：form[data-np-confirm-leave]（编辑页、设置页、菜单页；属性值非空时用它当提醒的话）。
// 别的行为改了页面却没有 input 事件（如菜单项拖动）时，直接给表单加 data-np-dirty。
// 表单里任一控件有 input 事件就把表单标脏（data-np-dirty，样式可以认它显示「有未保存的改动」）；提交时清掉。
// 脏的时候：关标签 / 刷新由 beforeunload 拦（浏览器自带文案）；点站内链接（增强导航不触发 beforeunload）由 confirm 拦。
// confirm 使用当前语言的缺省提示；表单上给了 data-np-leave-message 就用它（模板编辑器、主题设置用 WordPress 的原话）。

import { __ } from "@netpress/i18n";

import { closestFrom } from "./util";

const FORM = "form[data-np-confirm-leave]";
const DIRTY = "data-np-dirty";

let installed = false;

/** 装上离开确认（幂等；脏标记记在 DOM 上，增强导航换掉 DOM 就自动清了）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("input", onInput);
  document.addEventListener("submit", onSubmit);
  document.addEventListener("click", onClick);
  window.addEventListener("beforeunload", onBeforeUnload);
}

function isDirty(): boolean {
  return dirtyForm() !== null;
}

function dirtyForm(): HTMLElement | null {
  return document.querySelector<HTMLElement>(`${FORM}[${DIRTY}]:not([data-site-workspace-draft])`);
}

/** 提醒的话：脏表单的 data-np-leave-message 或 data-np-confirm-leave 写了就用它（模板编辑器、主题设置、菜单页用 WordPress 的原话），否则用缺省的。 */
function message(): string {
  const form = dirtyForm();
  const text = form?.dataset["npLeaveMessage"] ?? form?.getAttribute("data-np-confirm-leave") ?? "";
  return text.length > 0 ? text : __("Leave.YouHaveUnsavedChangesAreYouSureYouWantTo");
}

function onInput(event: Event): void {
  closestFrom(event.target, FORM)?.setAttribute(DIRTY, "");
}

function onSubmit(event: SubmitEvent): void {
  closestFrom(event.target, FORM)?.removeAttribute(DIRTY);
}

function onBeforeUnload(event: BeforeUnloadEvent): void {
  if (!isDirty()) {
    return;
  }

  event.preventDefault();
}

function onClick(event: MouseEvent): void {
  if (event.defaultPrevented || event.button !== 0) {
    return;
  }

  if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) {
    return;
  }

  const link = closestFrom<HTMLAnchorElement>(event.target, "a[href]");
  if (link === null || !isDirty()) {
    return;
  }

  if (link.target.length > 0 && link.target !== "_self") {
    return;
  }

  if (link.hasAttribute("download")) {
    return;
  }

  const href = link.getAttribute("href") ?? "";
  if (href.startsWith("#")) {
    return;
  }

  const url = new URL(link.href, location.href);
  if (url.origin !== location.origin) {
    return;
  }

  if (url.pathname === location.pathname && url.search === location.search && url.hash.length > 0) {
    return;
  }

  if (!confirm(message())) {
    event.preventDefault();
  }
}

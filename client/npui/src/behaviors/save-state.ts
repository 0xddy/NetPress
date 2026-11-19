// 保存按钮的状态（照 WordPress 定制器 customize-controls.js 的「发布 / 已发布」）：没改动时按钮写「已保存」并灰掉，
// 表单里一有改动就变回「保存更改」可点；提交后灰掉防止连点。没有脚本时按钮一直可点。
// 挂载：表单里的提交按钮 [data-np-save-state]（值为 "dirty" 表示页面带着没存上的值回来，一开始就可点）；
// 「已保存」的说法可用 data-np-saved-text 换。

import { __ } from "@netpress/i18n";

import { closestFrom } from "./util";

let installed = false;

/** 装上（幂等；新页面上的按钮各初始化一次）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("input", onChange);
    document.addEventListener("change", onChange);
    document.addEventListener("submit", onSubmit);
  }

  for (const button of document.querySelectorAll<HTMLButtonElement>("button[data-np-save-state]")) {
    if (button.hasAttribute("data-np-save-ready")) {
      continue;
    }

    button.setAttribute("data-np-save-ready", "");
    button.dataset["npDirtyText"] = button.textContent?.trim() ?? "";
    if (button.dataset["npSaveState"] !== "dirty") {
      setClean(button);
    }
  }
}

function setClean(button: HTMLButtonElement): void {
  button.disabled = true;
  button.textContent = button.dataset["npSavedText"] ?? __("SavedState.Saved");
}

function setDirty(button: HTMLButtonElement): void {
  button.disabled = false;
  button.textContent = button.dataset["npDirtyText"] ?? button.textContent;
}

function buttonsOf(form: HTMLFormElement): HTMLButtonElement[] {
  return [...form.querySelectorAll<HTMLButtonElement>("button[data-np-save-state]")];
}

function onChange(event: Event): void {
  const form = closestFrom<HTMLFormElement>(event.target, "form");
  if (form === null) {
    return;
  }

  for (const button of buttonsOf(form)) {
    if (button.disabled) {
      setDirty(button);
    }
  }
}

function onSubmit(event: SubmitEvent): void {
  const form = event.target;
  if (!(form instanceof HTMLFormElement) || event.defaultPrevented) {
    return;
  }

  // 提交出去以后灰掉，免得连点（表单已经在提交，禁用不影响已收集的字段）
  for (const button of buttonsOf(form)) {
    window.setTimeout(() => {
      button.disabled = true;
    }, 0);
  }
}

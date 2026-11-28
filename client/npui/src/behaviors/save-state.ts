// 保存按钮的状态（照 WordPress 定制器 customize-controls.js 的「发布 / 已发布」）：没改动时按钮写「已保存」并灰掉，
// 表单里一有改动就变回「保存更改」可点；提交时统一进入 loading 态（转圈 + aria-busy + 保持按钮宽度与品牌色）防连点。
// 同时覆盖所有含 .np-savebar 的原生 POST 表单提交按钮，避免每次保存先闪灰或无反馈。
// 挂载：表单里的提交按钮 [data-np-save-state]（值为 "dirty" 表示页面带着没存上的值回来，一开始就可点）；
// 「已保存」的说法可用 data-np-saved-text 换。

import { __ } from "@netpress/i18n";

import { closestFrom, make } from "./util";

let installed = false;

/** 装上（幂等；新页面上的按钮各初始化一次）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("input", onChange);
    document.addEventListener("change", onChange);
    document.addEventListener("submit", onSubmit);
    window.addEventListener("pageshow", resetAllLoading);
  }

  resetAllLoading();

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

function setSubmitting(button: HTMLButtonElement): void {
  if (button.dataset["npSubmitLoading"] === "1") {
    return;
  }

  const rect = button.getBoundingClientRect();
  if (rect.width > 0) {
    button.style.minWidth = `${Math.ceil(rect.width)}px`;
  }

  button.dataset["npSubmitLoading"] = "1";
  button.disabled = true;
  button.classList.add("is-loading");
  button.setAttribute("aria-busy", "true");
  if (button.querySelector(".np-spinner") === null) {
    const spinner = make("span", "np-spinner");
    spinner.setAttribute("aria-hidden", "true");
    spinner.setAttribute("data-np-submit-spinner", "");
    button.prepend(spinner);
  }
}

function resetAllLoading(): void {
  for (const button of document.querySelectorAll<HTMLButtonElement>("button[data-np-submit-loading='1']")) {
    delete button.dataset["npSubmitLoading"];
    button.classList.remove("is-loading");
    button.removeAttribute("aria-busy");
    button.style.minWidth = "";
    button.querySelector("[data-np-submit-spinner]")?.remove();
    button.disabled = false;
  }
}

function buttonsOf(form: HTMLFormElement): HTMLButtonElement[] {
  return [...form.querySelectorAll<HTMLButtonElement>("button[data-np-save-state]")];
}

function submitTargets(form: HTMLFormElement, submitter: HTMLElement | null): HTMLButtonElement[] {
  const targets = new Set<HTMLButtonElement>(buttonsOf(form));
  if (submitter instanceof HTMLButtonElement && submitter.matches(".np-btn") && submitter.closest(".np-savebar") !== null) {
    targets.add(submitter);
  } else if (submitter === null) {
    const primary = form.querySelector<HTMLButtonElement>(".np-savebar button.np-btn[type='submit']:not([disabled])");
    if (primary !== null) {
      targets.add(primary);
    }
  }

  return [...targets];
}

function onChange(event: Event): void {
  const form = closestFrom<HTMLFormElement>(event.target, "form");
  if (form === null) {
    return;
  }

  for (const button of buttonsOf(form)) {
    if (button.disabled && button.dataset["npSubmitLoading"] !== "1") {
      setDirty(button);
    }
  }
}

function onSubmit(event: SubmitEvent): void {
  const form = event.target;
  if (!(form instanceof HTMLFormElement) || event.defaultPrevented) {
    return;
  }

  const submitter = event.submitter;
  if (
    form.method.toLowerCase() === "get" ||
    form.target === "_blank" ||
    form.hasAttribute("data-np-long") ||
    form.hasAttribute("data-np-no-loading") ||
    (submitter !== null && submitter.hasAttribute("data-np-long"))
  ) {
    return;
  }

  const targets = submitTargets(form, submitter);
  if (targets.length === 0) {
    return;
  }

  // 延迟到当前事件栈末尾再进入加载态：表单与 Blazor 增强提交已同步采集字段，禁用按钮不影响提交数据
  for (const button of targets) {
    window.setTimeout(() => {
      if (button.isConnected) {
        setSubmitting(button);
      }
    }, 0);
  }
}

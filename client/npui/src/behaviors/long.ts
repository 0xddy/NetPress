// 长操作（35 G4）：重建站点运行时的提交（启停插件、安装并启用、更新 / 回滚 / 恢复、切换带程序集的主题）要几秒钟，
// 提交时弹一个阻塞的对话框「正在重建站点运行时…」，响应回来整页换掉它就自然消失。挂载：提交按钮或表单上的 data-np-long="文字"。
// 没有 JS 时就是普通提交；取消（data-np-confirm 被拒）时不弹。

import { __ } from "@netpress/i18n";

import { closestFrom, make } from "./util";

let installed = false;
let dialog: HTMLDialogElement | null = null;

/** 装上长操作行为（幂等）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  // submit 在 confirm 之后触发：被 confirm 拦掉的提交不会走到这里
  document.addEventListener("submit", onSubmit);
  window.addEventListener("pageshow", close);
}

function onSubmit(event: SubmitEvent): void {
  const form = event.target;
  if (!(form instanceof HTMLFormElement) || event.defaultPrevented) {
    return;
  }

  const submitter = event.submitter;
  const source =
    (submitter !== null && submitter !== undefined && submitter.hasAttribute("data-np-long")
      ? submitter
      : null) ??
    (form.hasAttribute("data-np-long") ? form : closestFrom(submitter, "[data-np-long]"));
  if (source === null) {
    return;
  }

  const text = source.getAttribute("data-np-long") ?? __("Long.RebuildingTheSiteRuntime");
  open(text);
  if (submitter instanceof HTMLButtonElement) {
    // 防止重复点击；表单已经在提交，禁用按钮不影响已收集的字段
    window.setTimeout(() => submitter.setAttribute("disabled", ""), 0);
  }
}

function open(text: string): void {
  close();
  // 挂在 body 上：np-scope 给它 NP/UI 的字体与字号
  dialog = make("dialog", "np-scope np-dialog np-dialog--sm np-dialog--busy");
  dialog.setAttribute("aria-busy", "true");
  dialog.setAttribute("aria-live", "assertive");
  const body = make("div", "np-dialog__body np-row");
  const spinner = make("span", "np-spinner");
  spinner.setAttribute("aria-hidden", "true");
  const label = make("span", "np-text");
  label.textContent = text;
  body.append(spinner, label);
  dialog.append(body);
  dialog.addEventListener("cancel", (event) => event.preventDefault());
  document.body.append(dialog);
  dialog.showModal();
}

function close(): void {
  if (dialog !== null) {
    dialog.close();
    dialog.remove();
    dialog = null;
  }
}

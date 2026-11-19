// 显示 / 隐藏密码。挂载：[data-np-reveal="<input 的 id>"]（登录页、安装向导、账户页的密码框旁的按钮）。
// 点击切该输入框的 type（password ↔ text），并切自己的 aria-pressed 与 aria-label（显示密码 / 隐藏密码）；
// 按钮里有 [data-np-reveal-text] 时把文字换成「显示 / 隐藏」（WordPress 安装页的 wp-hide-pw）。图标随 aria-pressed 由 CSS 换（visibility ↔ hidden）。
// 表单提交前把明文的密码框改回 password（WordPress user-profile.js 的 bindToggleButton），免得浏览器把明文记进表单历史。

import { __ } from "@netpress/i18n";

import { closestFrom } from "./util";

let installed = false;

/** 装上显示密码行为（幂等；全靠事件委托，DOM 换了不用重绑）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("click", onClick);
  document.addEventListener("submit", onSubmit, true);
}

function set(button: HTMLElement, field: HTMLInputElement, shown: boolean): void {
  field.type = shown ? "text" : "password";
  button.setAttribute("aria-pressed", shown ? "true" : "false");
  button.setAttribute(
    "aria-label",
    shown ? __("Passwordfield.HidePassword") : __("Passwordfield.ShowPassword"),
  );
  const text = button.querySelector("[data-np-reveal-text]");
  if (text !== null) {
    text.textContent = shown ? __("ListView.Hide") : __("QueryPanel.Show");
  }
}

function onClick(event: MouseEvent): void {
  const button = closestFrom(event.target, "[data-np-reveal]");
  if (button === null) {
    return;
  }

  const id = button.dataset["npReveal"];
  if (id === undefined || id.length === 0) {
    return;
  }

  const field = document.getElementById(id);
  if (!(field instanceof HTMLInputElement)) {
    return;
  }

  event.preventDefault();
  set(button, field, field.type === "password");
}

function onSubmit(event: Event): void {
  const form = event.target;
  if (!(form instanceof HTMLFormElement)) {
    return;
  }

  for (const button of form.querySelectorAll<HTMLElement>("[data-np-reveal]")) {
    const field = document.getElementById(button.dataset["npReveal"] ?? "");
    if (field instanceof HTMLInputElement && field.type === "text") {
      set(button, field, false);
    }
  }
}

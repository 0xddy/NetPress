// 显示 / 隐藏密码。挂载：[data-np-reveal="<input 的 id>"]（登录页、账户页的密码框末尾按钮）。
// 点击切该输入框的 type（password ↔ text），并切自己的 aria-pressed 与 aria-label。

import { closestFrom } from "./util";

let installed = false;

/** 装上显示密码行为（幂等；全靠事件委托，DOM 换了不用重绑）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("click", onClick);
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
  const shown = field.type === "password";
  field.type = shown ? "text" : "password";
  button.setAttribute("aria-pressed", shown ? "true" : "false");
  button.setAttribute("aria-label", shown ? "隐藏密码" : "显示密码");
}

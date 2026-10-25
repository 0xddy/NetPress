// 展开 / 收起一块区域。挂载：[data-np-toggle="<目标 id>"]（「显示选项」「帮助」标签、可折叠的说明）。
// 点击切目标的 hidden 与自己的 aria-expanded；同一组（data-np-toggle-group）里打开一个会收起其余的。

import { closestFrom } from "./util";

let installed = false;

/** 装上展开 / 收起行为（幂等；全靠事件委托）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("click", onClick);
}

function onClick(event: MouseEvent): void {
  const button = closestFrom(event.target, "[data-np-toggle]");
  if (button === null) {
    return;
  }

  const target = document.getElementById(button.dataset["npToggle"] ?? "");
  if (target === null) {
    return;
  }

  event.preventDefault();
  const open = target.hidden;
  const group = button.dataset["npToggleGroup"];
  if (open && group !== undefined) {
    for (const other of document.querySelectorAll<HTMLElement>(`[data-np-toggle-group="${CSS.escape(group)}"]`)) {
      if (other !== button) {
        setOpen(other, false);
      }
    }
  }

  setOpen(button, open);
  if (open) {
    target.querySelector<HTMLElement>("input, select, button, a[href]")?.focus();
  }
}

function setOpen(button: HTMLElement, open: boolean): void {
  const target = document.getElementById(button.dataset["npToggle"] ?? "");
  if (target !== null) {
    target.hidden = !open;
  }

  button.setAttribute("aria-expanded", open ? "true" : "false");
}

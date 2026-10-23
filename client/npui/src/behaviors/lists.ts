// 列表页（35 G2）的小行为，全部事件委托、幂等：
// - [data-np-autosubmit]：筛选下拉改了就提交它所在的 GET 表单（无 JS 时靠回车 / 表单按钮）。
// - [data-np-check-all="<表单 id>"]：表头的「全选本页」——勾 / 不勾挂在该表单上的全部 ids 复选框；部分选中时 aria-checked="mixed"。
// - [data-np-bulk-apply]：批量操作的「应用」——没选动作或一项都没勾时拦住并提示。
// - [data-np-confirm="一句话"]：提交前 confirm（彻底删除、危险操作）；取消就不提交。
// - [data-np-pager-size] / [data-np-seg]：每页条数、分段按钮改了立即提交（NpPagination / NpSegmented 输出的属性）。

import { closestFrom } from "./util";

let installed = false;

/** 装上列表行为。 */
export function init(): void {
  if (installed) {
    syncCheckAll();
    return;
  }

  installed = true;
  document.addEventListener("change", onChange);
  document.addEventListener("click", onClick, true);
  syncCheckAll();
}

function onChange(event: Event): void {
  const target = event.target;
  if (!(target instanceof HTMLSelectElement) && !(target instanceof HTMLInputElement)) {
    return;
  }

  if (target.hasAttribute("data-np-autosubmit") || target.hasAttribute("data-np-pager-size") || closestFrom(target, "[data-np-seg]") !== null) {
    target.form?.requestSubmit();
    return;
  }

  if (target instanceof HTMLInputElement && target.type === "checkbox") {
    const formId = target.dataset["npCheckAll"];
    if (formId !== undefined) {
      for (const box of boxesOf(formId)) {
        box.checked = target.checked;
      }

      target.removeAttribute("aria-checked");
      return;
    }

    if (target.name === "ids" && target.form !== null) {
      syncOne(target.form.id);
    }
  }
}

function onClick(event: MouseEvent): void {
  const control = closestFrom(event.target, "[data-np-confirm], [data-np-bulk-apply]");
  if (control === null) {
    return;
  }

  if (control.hasAttribute("data-np-bulk-apply")) {
    const form = (control as HTMLButtonElement).form;
    const select = form?.querySelector<HTMLSelectElement>("select[name='action']") ?? document.querySelector<HTMLSelectElement>(`select[name='action'][form='${form?.id ?? ""}']`);
    const checked = form === null ? 0 : boxesOf(form.id).filter((box) => box.checked).length;
    if (select !== null && select.value.length === 0) {
      event.preventDefault();
      event.stopPropagation();
      window.npui?.toast({ tone: "warning", text: "先选一个批量操作。" });
      select.focus();
      return;
    }

    if (checked === 0) {
      event.preventDefault();
      event.stopPropagation();
      window.npui?.toast({ tone: "warning", text: "先勾选要处理的项。" });
      return;
    }

    const danger = select?.selectedOptions[0]?.dataset["npDanger"];
    if (danger !== undefined && !window.confirm(`${select?.selectedOptions[0]?.textContent?.trim() ?? ""}：${danger}`)) {
      event.preventDefault();
      event.stopPropagation();
    }

    return;
  }

  const message = control.dataset["npConfirm"];
  if (message !== undefined && !window.confirm(message)) {
    event.preventDefault();
    event.stopPropagation();
  }
}

/** 某个表单（用 form 属性挂上来的）里的全部 ids 复选框。 */
function boxesOf(formId: string): HTMLInputElement[] {
  return [...document.querySelectorAll<HTMLInputElement>(`input[type='checkbox'][name='ids'][form='${formId}']`)];
}

function syncOne(formId: string): void {
  const all = document.querySelector<HTMLInputElement>(`[data-np-check-all='${formId}']`);
  if (all === null) {
    return;
  }

  const boxes = boxesOf(formId);
  const checked = boxes.filter((box) => box.checked).length;
  all.checked = boxes.length > 0 && checked === boxes.length;
  if (checked > 0 && checked < boxes.length) {
    all.setAttribute("aria-checked", "mixed");
  } else {
    all.removeAttribute("aria-checked");
  }
}

function syncCheckAll(): void {
  for (const all of document.querySelectorAll<HTMLInputElement>("[data-np-check-all]")) {
    const formId = all.dataset["npCheckAll"];
    if (formId !== undefined) {
      syncOne(formId);
    }
  }
}

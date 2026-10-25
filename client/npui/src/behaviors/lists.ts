// 列表页（35 G2）的小行为，全部事件委托、幂等：
// - [data-np-autosubmit]：筛选下拉改了就提交它所在的 GET 表单（无 JS 时靠回车 / 表单按钮）。
// - [data-np-check-all="<表单 id>"]：表头的「全选本页」——勾 / 不勾挂在该表单上的全部 ids 复选框；部分选中时 aria-checked="mixed"。
// - [data-np-bulk-apply]：批量操作的「应用」——没选动作或一项都没勾时拦住并提示；属性值给了下拉 id 时看那个下拉（用户列表的「更改」）。
// - [data-np-confirm="一句话"]：提交前 confirm（彻底删除、危险操作）；取消就不提交。
// - [data-np-pager-size] / [data-np-seg]：每页条数、分段按钮改了立即提交（NpPagination / NpSegmented 输出的属性）。
// - [data-np-bulk-mirror="<上面那个批量下拉的 id>"]：表格底下的批量下拉没有 name，改了就同步到上面那个（真正提交的）。
// - [data-np-page-template]：分页里的当前页框，回车跳到那一页（模板里的占位页码换成输入值，超出范围就夹到首 / 尾页）。

import { scrollToTop } from "./slide";
import { closestFrom, make } from "./util";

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
  document.addEventListener("keydown", onKeyDown);
  syncCheckAll();
}

/** 分页框里占位页码（同 NpPagination.PagePlaceholder）。 */
const PAGE_PLACEHOLDER = "987654321";

function onKeyDown(event: KeyboardEvent): void {
  if (event.key !== "Enter" || !(event.target instanceof HTMLInputElement)) {
    return;
  }

  const template = event.target.dataset["npPageTemplate"];
  if (template === undefined || template.length === 0) {
    return;
  }

  event.preventDefault();
  const max = Number(event.target.dataset["npPageMax"] ?? "1");
  const wanted = Math.min(Math.max(1, Math.trunc(Number(event.target.value)) || 1), Math.max(1, max));
  window.location.assign(template.replace(PAGE_PLACEHOLDER, String(wanted)));
}

function onChange(event: Event): void {
  const target = event.target;
  if (!(target instanceof HTMLSelectElement) && !(target instanceof HTMLInputElement)) {
    return;
  }

  const mirror = target.dataset["npBulkMirror"];
  if (mirror !== undefined) {
    const main = document.getElementById(mirror);
    if (main instanceof HTMLSelectElement) {
      main.value = target.value;
    }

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

/** 标题下面插一条可关闭的错误提示（WordPress 的 addAdminNotice），并滚回顶部。 */
function bulkNotice(id: string, text: string): void {
  const banner = make("div", "np-banner np-banner--danger");
  banner.id = id;
  banner.setAttribute("role", "alert");
  banner.setAttribute("data-np-dismiss", "");
  const body = make("div", "np-banner__body");
  body.append(make("span", "np-banner__text", text));
  const close = make("button", "np-icon-btn np-icon-btn--sm np-banner__close");
  close.type = "button";
  close.setAttribute("data-np-dismiss-button", "");
  close.setAttribute("aria-label", "忽略此通知。");
  close.innerHTML = '<svg data-icon="close" width="16" height="16" viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="M6 6l12 12M18 6L6 18"></path></svg>';
  banner.append(body, close);

  const existing = document.getElementById(id);
  const head = document.querySelector(".np-main > .np-page-head, .np-wrap > .np-page-head");
  if (existing !== null) {
    existing.replaceWith(banner);
  } else if (head !== null) {
    head.after(banner);
  } else {
    document.querySelector(".np-main")?.prepend(banner);
  }

  scrollToTop();
}

function onClick(event: MouseEvent): void {
  const control = closestFrom(event.target, "[data-np-confirm], [data-np-bulk-apply]");
  if (control === null) {
    return;
  }

  if (control.hasAttribute("data-np-bulk-apply")) {
    const form = (control as HTMLButtonElement).form;
    // data-np-bulk-apply="<下拉 id>"：不是批量操作下拉的那种（用户列表的「将角色变更为…」+「更改」，WordPress 也一样拦）
    const own = document.getElementById(control.dataset["npBulkApply"] ?? "");
    const select = own instanceof HTMLSelectElement
      ? own
      : form?.querySelector<HTMLSelectElement>("select[name='action']") ?? document.querySelector<HTMLSelectElement>(`select[name='action'][form='${form?.id ?? ""}']`);
    const checked = form === null ? 0 : boxesOf(form.id).filter((box) => box.checked).length;
    // 照 WordPress common.js：拦下提交，滚回顶部，标题下面出一条可关闭的错误提示（同一种只留一条）
    if (select !== null && select.value.length === 0) {
      event.preventDefault();
      event.stopPropagation();
      bulkNotice("np-no-bulk-action-selected", "请选择要执行的批量操作。");
      return;
    }

    if (checked === 0) {
      event.preventDefault();
      event.stopPropagation();
      bulkNotice("np-no-items-selected", "请为此操作选择至少一个项目。");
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

// 编辑评论页（照 WordPress comment.js）：挂在 form[data-np-comment-edit] 上。
// - 「提交于」「回复给」的「编辑」是 details[data-np-slide][data-np-cedit-date | data-np-cedit-parent]：点 summary 时（捕获阶段，抢在 slide.ts 之前）
//   slideDown('fast')，「编辑」随即藏起来（CSS：[open] > summary），展开完把焦点给第一个控件（年 / 上级评论下拉）。
// - [data-np-cedit-ok]：日期照 comment.js 用 new Date(年, 月 − 1, 日, 时, 分) 回读，比年、月、日、分（不比时）；对不上给 [data-np-cedit-wrap] 加 is-invalid
//   （五个框标红）、不收起；对上了去掉 is-invalid，那一行改写成「提交于： <b>2026 年 3 月 5 日 07:03</b> 」（月份取选项的 data-text，时分补两位）。
//   上级评论：那一行改写成「回复给：<b>作者</b>」（作者取选项的 data-author，选「无（顶级评论）」写「无」）。之后「编辑」露出来、拿到焦点，slideUp('fast')。
// - [data-np-cedit-cancel]：「编辑」露出来、拿到焦点，slideUp('fast')；控件还原成页面加载时的值，那一行还原（日期的红框照 comment.js 不去掉）。
// - 正文框上的快捷标签 [data-np-qt]：画按钮（quicktags.ts，只给评论存得下的行内标签）。
// 没有脚本时 details 照常展开，确定 / 取消不出现（np-hide-if-no-js），改了直接「更新」。

import { __, sprintf, currentLocale } from "@netpress/i18n";

import * as quicktags from "./quicktags";
import { closeDetails, openDetails } from "./slide";
import { closestFrom } from "./util";

const EDIT = "details[data-np-cedit-date], details[data-np-cedit-parent]";
const SUMMARY = "details[data-np-cedit-date] > summary, details[data-np-cedit-parent] > summary";

/** 那一行（「提交于：…」「回复给：…」）页面加载时的样子。 */
const original = new WeakMap<Element, string>();

let installed = false;

/** 装上（幂等；换页后重新记下那两行的原样、画快捷标签）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    // 捕获阶段：slide.ts 在冒泡阶段接管 summary，这里先拿下，展开完再聚焦
    document.addEventListener("click", onSummary, true);
    document.addEventListener("click", onClick);
  }

  for (const form of document.querySelectorAll<HTMLElement>("[data-np-comment-edit]")) {
    for (const label of form.querySelectorAll<HTMLElement>("[data-np-cedit-label]")) {
      if (!original.has(label)) {
        original.set(label, label.innerHTML);
      }
    }

    for (const bar of form.querySelectorAll<HTMLElement>("[data-np-qt]")) {
      quicktags.ensure(bar);
    }
  }
}

function onSummary(event: MouseEvent): void {
  if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) {
    return;
  }

  const summary = closestFrom(event.target, SUMMARY);
  const details = summary?.parentElement;
  if (
    !(details instanceof HTMLDetailsElement) ||
    (details.open && !details.classList.contains("is-closing"))
  ) {
    return;
  }

  // 同 comment.js：只在收着时展开（$timestampdiv.is(':hidden')），展开完聚焦第一个控件
  event.preventDefault();
  void openDetails(details).then(() => {
    if (details.open) {
      details.querySelector<HTMLElement>("input:not([type=hidden]), select")?.focus();
    }
  });
}

function onClick(event: MouseEvent): void {
  const ok = closestFrom(event.target, "[data-np-cedit-ok]");
  const cancel = ok === null ? closestFrom(event.target, "[data-np-cedit-cancel]") : null;
  const details = (ok ?? cancel)?.closest<HTMLDetailsElement>(EDIT) ?? null;
  if (details === null) {
    return;
  }

  event.preventDefault();
  const label = details.parentElement?.querySelector<HTMLElement>("[data-np-cedit-label]") ?? null;
  if (cancel !== null) {
    restore(details);
    if (label !== null && original.has(label)) {
      label.innerHTML = original.get(label)!;
    }

    close(details);
    return;
  }

  if (
    details.hasAttribute("data-np-cedit-date")
      ? saveDate(details, label)
      : saveParent(details, label)
  ) {
    close(details);
  }
}

/** 日期的「确定」：不合法标红、留着；合法改写那一行。 */
function saveDate(details: HTMLDetailsElement, label: HTMLElement | null): boolean {
  const value = (name: string): string =>
    details.querySelector<HTMLInputElement | HTMLSelectElement>(`[name=${name}]`)?.value ?? "";
  const [aa, mm, jj, hh, mn] = ["aa", "mm", "jj", "hh", "mn"].map(value) as [
    string,
    string,
    string,
    string,
    string,
  ];
  // 同 comment.js 的 != ：数字和字符串比较时字符串按 Number() 转（"05" 等于 5，空串等于 0）
  const at = new Date(Number(aa), Number(mm) - 1, Number(jj), Number(hh), Number(mn));
  const valid =
    at.getFullYear() === Number(aa) &&
    at.getMonth() + 1 === Number(mm) &&
    at.getDate() === Number(jj) &&
    at.getMinutes() === Number(mn);
  const wrap = details.querySelector<HTMLElement>("[data-np-cedit-wrap]");
  wrap?.classList.toggle("is-invalid", !valid);
  for (const field of wrap?.querySelectorAll<HTMLElement>("input, select") ?? []) {
    if (valid) {
      field.removeAttribute("aria-invalid");
    } else {
      field.setAttribute("aria-invalid", "true");
    }
  }

  if (!valid) {
    return false;
  }

  if (label !== null) {
    const month =
      details.querySelector<HTMLOptionElement>(`[name=mm] option[value="${CSS.escape(mm)}"]`)
        ?.dataset["text"] ?? mm;
    const b = document.createElement("b");
    b.textContent =
      currentLocale() === "zh-CN"
        ? sprintf(
            __("Commentedit.At"),
            aa,
            month,
            Number.parseInt(jj, 10),
            `00${hh}`.slice(-2),
            `00${mn}`.slice(-2),
          )
        : at.toLocaleString(currentLocale(), {
            year: "numeric",
            month: "long",
            day: "numeric",
            hour: "2-digit",
            minute: "2-digit",
          });
    label.replaceChildren(__("Commentedit.SubmittedOn"), b, " ");
  }

  return true;
}

/** 上级评论的「确定」：那一行写成「回复给：<b>作者</b>」。 */
function saveParent(details: HTMLDetailsElement, label: HTMLElement | null): boolean {
  const select = details.querySelector<HTMLSelectElement>("select");
  const selected = select === null ? null : (select.options[select.selectedIndex] ?? null);
  if (label !== null && selected !== null) {
    const b = document.createElement("b");
    b.textContent =
      selected.value === "0"
        ? __("ColorControl.None")
        : selected.dataset["author"] || selected.text;
    label.replaceChildren(__("Commentedit.InReplyTo"), b);
  }

  return true;
}

/** 收起：「编辑」立刻露出来并拿到焦点（is-closing），面板 slideUp('fast')。 */
function close(details: HTMLDetailsElement): void {
  void closeDetails(details);
  details.querySelector<HTMLElement>(":scope > summary")?.focus();
}

/** 控件还原成页面加载时（HTML 里写的）值（comment.js 回到 hidden_* 的值）。 */
function restore(details: HTMLDetailsElement): void {
  for (const control of details.querySelectorAll<HTMLInputElement | HTMLSelectElement>(
    "input, select",
  )) {
    if (control instanceof HTMLSelectElement) {
      for (const option of control.options) {
        option.selected = option.defaultSelected;
      }
    } else {
      control.value = control.defaultValue;
    }
  }
}

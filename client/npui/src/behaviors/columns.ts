// 「显示选项」里列的开关当场生效（WordPress common.js 的 columns）：
// - 勾选框 [data-np-col-toggle="<列表键>"]（ListScreenOptions 输出）：勾 / 不勾就把表格里 [data-np-col="<列 id>"] 的表头与单元格显示 / 藏起来，
//   跨整行的单元格（快速编辑、空态行，[data-np-colspan] 或独占一行的 td[colspan]）的 colspan 跟着加减；
//   然后把这一组勾选状态 POST 到所在表单（/admin/_actions/screen-options，ajax=1），成功后播报「屏幕选项已更新。」。
// - 页面没有把关掉的列也输出（找不到 [data-np-col]）时什么都不做，照旧点「应用」提交。

import { __ } from "@netpress/i18n";

import { speak } from "./speak";

let installed = false;

/** 装上（幂等；全靠事件委托）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("change", onChange);
}

function onChange(event: Event): void {
  const box = event.target;
  if (!(box instanceof HTMLInputElement) || box.dataset["npColToggle"] === undefined) {
    return;
  }

  const cells = document.querySelectorAll<HTMLElement>(`[data-np-col="${CSS.escape(box.value)}"]`);
  if (cells.length === 0) {
    return;
  }

  const wasShown = !cells[0]!.hidden;
  for (const cell of cells) {
    cell.hidden = !box.checked;
  }

  if (wasShown !== box.checked) {
    colspanChange(box.checked ? 1 : -1);
  }

  save(box);
}

/** 跨整行的单元格 colspan 加减（WordPress 的 .colspanchange）。 */
function colspanChange(diff: number): void {
  for (const table of document.querySelectorAll<HTMLTableElement>("table")) {
    if (table.querySelector("[data-np-col]") === null) {
      continue;
    }

    for (const cell of table.querySelectorAll<HTMLTableCellElement>(
      "td[data-np-colspan], tbody > tr > td[colspan]:only-child",
    )) {
      cell.colSpan = Math.max(1, cell.colSpan + diff);
    }
  }

  // 还没插进表格的快速编辑模板里也改，下次打开就对了
  for (const template of document.querySelectorAll<HTMLTemplateElement>("template")) {
    for (const cell of template.content.querySelectorAll<HTMLTableCellElement>(
      "td[data-np-colspan]",
    )) {
      cell.colSpan = Math.max(1, cell.colSpan + diff);
    }
  }
}

function save(box: HTMLInputElement): void {
  const form = box.form;
  if (form === null) {
    return;
  }

  const data = new FormData();
  data.append("list", box.dataset["npColToggle"] ?? "");
  data.append("ajax", "1");
  const perPage = form.querySelector<HTMLInputElement>("input[name='perPage']");
  if (perPage !== null && perPage.defaultValue.length > 0) {
    data.append("perPage", perPage.defaultValue);
  }

  for (const each of form.querySelectorAll<HTMLInputElement>("[data-np-col-toggle]")) {
    data.append("columns", each.value);
    if (each.checked) {
      data.append("show", each.value);
    }
  }

  const token = form.querySelector<HTMLInputElement>(
    "input[name='__RequestVerificationToken']",
  )?.value;
  if (token !== undefined) {
    data.append("__RequestVerificationToken", token);
  }

  void fetch(form.action, { method: "POST", body: data, credentials: "same-origin" })
    .then((response) => {
      if (response.ok) {
        speak(__("Columns.ScreenOptionsUpdated"));
      }
    })
    .catch(() => {
      // 存不上只影响下次打开，不打扰
    });
}

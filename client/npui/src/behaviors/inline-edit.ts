// 内容列表的快速编辑与批量编辑（WordPress inline-edit-post.js），以及动作结果提示后的地址清理。
// 快速编辑：行操作 [data-np-quick-edit] 把这一行藏起来，后面插一行空的（保住斑马纹）和 template[data-np-inline-template] 克隆出的编辑行，
//   用这一行的 [data-np-inline]（JSON）填好标题、别名、年月日时分、作者、密码、私密、置顶、允许评论、状态、父级（去掉自己和子孙）、排序、模板、术语，
//   焦点给标题；私密的（以及勾上「私密」时）密码框清空并禁用（两者互斥，同 WordPress）。
//   「更新」或在格子里回车：把 #np-inline-form 的控件 POST 到它的 action（转圈）；回来 { row } 就用新的一行换掉，新行从透明淡入（400ms），
//   淡入完焦点回到它的「快速编辑」并播报「更改已保存。」；回来 { error } 在编辑行里出一条错误提示并播报。「取消」或 Esc：收起，焦点回「快速编辑」。
// 批量编辑：批量下拉选「批量编辑」点「应用」（lists.ts 先校验选没选东西）时不提交，在表格最上面展开 template[data-np-bulk-template]：
//   左栏列出选中的标题（各带一个移除按钮，移除就取消那一行的勾选并播报），中栏分层分类法按选中的各行算：都有的勾上、部分有的半选
//   （另带一个 terms.{分类法}.indeterminate 隐藏字段，用户点过就去掉），焦点给整块并 200ms 滚回顶部；「更新」照常提交 np-actions。
// [data-np-clean-url]：动作结果提示（trashed=…&ids=…）出现后，把地址栏换成去掉这些参数的地址（WordPress 的 wp_removable_query_args）。

import { __, sprintf } from "@netpress/i18n";

import { fadeIn, FAST, scrollToTop } from "./slide";
import { speak } from "./speak";
import { closestFrom, icon, make } from "./util";

const QUICK_ROW = "tr[data-np-inline-row]";
const BULK_ROW = "tr[data-np-bulk-row]";
const SPACER = "data-np-inline-spacer";

/** 一行的快速编辑值（ContentListService.InlineData）。 */
interface InlineData {
  title?: string;
  slug?: string;
  status?: string;
  aa?: string;
  mm?: string;
  jj?: string;
  hh?: string;
  mn?: string;
  author?: string;
  password?: string;
  sticky?: boolean;
  commentsOpen?: boolean;
  parent?: string;
  order?: string;
  template?: string;
  version?: number;
  terms?: Record<string, string[] | string>;
}

let installed = false;

/** 打开批量编辑的那个「应用」按钮（收起时焦点回它）。 */
let bulkOpener: HTMLElement | null = null;

/** 装上（幂等；全靠事件委托）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("keyup", onKeyUp);
    document.addEventListener("change", onChange);
  }

  cleanUrl();
}

function cleanUrl(): void {
  const banner = document.querySelector<HTMLElement>("[data-np-clean-url]");
  const url = banner?.dataset["npCleanUrl"];
  if (url === undefined || url.length === 0) {
    return;
  }

  const target = new URL(url, location.href);
  if (target.href !== location.href) {
    history.replaceState(history.state, "", target.pathname + target.search + target.hash);
  }
}

/** 一行的快速编辑值。 */
export function readInline(row: Element): InlineData | null {
  const raw = row.querySelector<HTMLElement>("[data-np-inline]")?.dataset["npInline"];
  if (raw === undefined) {
    return null;
  }

  try {
    return JSON.parse(raw) as InlineData;
  } catch {
    return null;
  }
}

function onClick(event: MouseEvent): void {
  const quick = closestFrom(event.target, "[data-np-quick-edit]");
  if (quick !== null) {
    event.preventDefault();
    quick.setAttribute("aria-expanded", "true");
    edit(quick);
    return;
  }

  if (closestFrom(event.target, "[data-np-inline-save]") !== null) {
    event.preventDefault();
    void save();
    return;
  }

  if (closestFrom(event.target, "[data-np-inline-cancel]") !== null) {
    event.preventDefault();
    revert();
    return;
  }

  const remove = closestFrom(event.target, "[data-np-bulk-remove]");
  if (remove !== null) {
    event.preventDefault();
    removeFromBulk(remove);
    return;
  }

  // 批量「应用」：lists.ts 在捕获阶段已经拦下了「没选动作 / 没选项目」，走到这里说明可以执行
  const apply = closestFrom<HTMLButtonElement>(event.target, "[data-np-bulk-apply]");
  if (apply !== null && !event.defaultPrevented) {
    const select = document.querySelector<HTMLSelectElement>(
      `select[name='action'][form='${apply.getAttribute("form") ?? ""}']`,
    );
    if (
      select?.value === "edit" &&
      document.querySelector(BULK_ROW) === null &&
      document.querySelector("template[data-np-bulk-template]") !== null
    ) {
      event.preventDefault();
      bulkOpener = apply;
      setBulk();
    } else if (select?.value !== "edit") {
      revert();
    }
  }
}

function onKeyDown(event: KeyboardEvent): void {
  if (event.key !== "Enter" || event.isComposing || event.defaultPrevented) {
    return;
  }

  const target = event.target instanceof Element ? event.target : null;
  if (target === null) {
    return;
  }

  // 快速编辑：格子里回车 = 「更新」（「取消」按钮上回车照常取消）
  if (target.closest(QUICK_ROW) !== null && target.closest("[data-np-inline-cancel]") === null) {
    event.preventDefault();
    void save();
    return;
  }

  // 批量编辑：单行框里回车别触发 np-actions 的隐式提交（那会点到第一行的行操作）
  if (target.closest(BULK_ROW) !== null && target instanceof HTMLInputElement) {
    event.preventDefault();
  }
}

function onKeyUp(event: KeyboardEvent): void {
  if (event.key === "Escape" && closestFrom(event.target, `${QUICK_ROW}, ${BULK_ROW}`) !== null) {
    revert();
  }
}

function onChange(event: Event): void {
  const box = event.target;
  if (!(box instanceof HTMLInputElement)) {
    return;
  }

  // 批量编辑里半选的分类被点过：不再算「各自保留」
  if (box.type === "checkbox" && box.dataset["npIndeterminate"] !== undefined) {
    delete box.dataset["npIndeterminate"];
    box.removeAttribute("aria-label");
    box.parentElement?.querySelector("input[data-np-indeterminate-value]")?.remove();
    return;
  }

  // 快速编辑：勾「私密」就清空并禁用密码框（两者互斥，同 WordPress）
  if (box.dataset["npInlinePrivate"] !== undefined) {
    const password =
      box
        .closest(QUICK_ROW)
        ?.querySelector<HTMLInputElement>("[data-np-inline-field='password']") ?? null;
    if (password !== null) {
      if (box.checked) {
        password.value = "";
      }

      password.disabled = box.checked;
    }
  }
}

/** 表头里显示着的列数（编辑行跨整行）。 */
function visibleColumns(table: HTMLTableElement | null): number {
  const head = table?.tHead?.rows[0];
  return head === undefined ? 1 : [...head.cells].filter((cell) => !cell.hidden).length;
}

function clone(selector: string): HTMLTableRowElement | null {
  const template = document.querySelector<HTMLTemplateElement>(selector);
  const row = template?.content.firstElementChild?.cloneNode(true);
  return row instanceof HTMLTableRowElement ? row : null;
}

function spacer(): HTMLTableRowElement {
  const row = document.createElement("tr");
  row.hidden = true;
  row.setAttribute(SPACER, "");
  return row;
}

function setValue(root: ParentNode, selector: string, value: string | undefined): void {
  const control = root.querySelector<HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement>(
    selector,
  );
  if (control !== null && value !== undefined) {
    control.value = value;
  }
}

function edit(button: Element): void {
  revert();
  const row = button.closest<HTMLTableRowElement>("tr[data-np-row]");
  const data = row === null ? null : readInline(row);
  const editRow = clone("template[data-np-inline-template]");
  if (row === null || data === null || editRow === null) {
    return;
  }

  const id = row.dataset["npRow"] ?? "";
  editRow.id = `edit-${id}`;
  editRow.dataset["npInlineFor"] = id;
  editRow.dataset["npVersion"] = String(data.version ?? 0);
  const cell = editRow.querySelector<HTMLTableCellElement>("td[data-np-colspan]");
  if (cell !== null) {
    cell.colSpan = visibleColumns(row.closest("table"));
  }

  setValue(editRow, "[data-np-inline-field='title']", data.title);
  setValue(editRow, "[data-np-inline-field='slug']", data.slug);
  for (const part of ["aa", "mm", "jj", "hh", "mn"] as const) {
    setValue(editRow, `[data-np-inline-field='${part}']`, data[part]);
  }

  setValue(
    editRow,
    "[data-np-inline-orig-date]",
    `${data.aa}-${data.mm}-${data.jj}T${data.hh}:${data.mn}`,
  );
  setValue(editRow, "[data-np-inline-field='order']", data.order);

  // 模板：下拉里没有这一行的模板（换过主题）就补一项（同作者的做法，文字就用那个值）；空值选「默认模板」
  const template = editRow.querySelector<HTMLSelectElement>("[data-np-inline-field='template']");
  if (template !== null) {
    const name = data.template ?? "";
    if (name !== "" && ![...template.options].some((option) => option.value === name)) {
      template.prepend(new Option(name, name));
    }

    template.value = name === "" ? "default" : name;
  }

  // 作者：下拉里没有这一行的作者就补一项（同 WordPress）；只有一个人可选时照样显示（WordPress 的 hide_if_only_one_author 在快速编辑里是关的）
  const author = editRow.querySelector<HTMLSelectElement>("[data-np-inline-field='author']");
  if (author !== null && data.author !== undefined && data.author !== "") {
    if (![...author.options].some((option) => option.value === data.author)) {
      const name = row.querySelector("[data-np-col='author']")?.textContent?.trim() ?? data.author;
      author.prepend(new Option(name, data.author));
    }

    author.value = data.author;
  }

  // 状态：私密走勾选框；没有到期的定时去掉「已计划」，定时的去掉「已发布」（同 WordPress）
  const isPrivate = data.status === "private";
  const privateBox = editRow.querySelector<HTMLInputElement>("[data-np-inline-private]");
  if (privateBox !== null) {
    privateBox.checked = isPrivate;
  }

  // 密码与置顶：私密的清空并禁用密码框（WordPress 的 pw.val('').prop('disabled', true)）
  const password = editRow.querySelector<HTMLInputElement>("[data-np-inline-field='password']");
  if (password !== null) {
    password.value = isPrivate ? "" : (data.password ?? "");
    password.disabled = isPrivate;
  }

  const sticky = editRow.querySelector<HTMLInputElement>("[data-np-inline-sticky]");
  if (sticky !== null) {
    sticky.checked = data.sticky === true;
  }

  const comments = editRow.querySelector<HTMLInputElement>("[data-np-inline-comments]");
  if (comments !== null) {
    comments.checked = data.commentsOpen === true;
  }

  const status = editRow.querySelector<HTMLSelectElement>("[data-np-inline-status]");
  if (status !== null) {
    const when = new Date(
      Number(data.aa),
      Number(data.mm) - 1,
      Number(data.jj),
      Number(data.hh),
      Number(data.mn),
    );
    const future = data.status === "scheduled";
    status
      .querySelector(
        future || when.getTime() > Date.now()
          ? "option[value='publish']"
          : "option[value='future']",
      )
      ?.remove();
    const value =
      { published: "publish", scheduled: "future", private: "publish" }[data.status ?? ""] ??
      data.status ??
      "draft";
    status.value = [...status.options].some((option) => option.value === value)
      ? value
      : (status.options[0]?.value ?? "");
  }

  // 父级：去掉自己与子孙（下拉按树排，子孙是紧跟在后面、层级更深的那几项）
  const parents = editRow.querySelector<HTMLSelectElement>("[data-np-inline-parents]");
  if (parents !== null) {
    const self = [...parents.options].find((option) => option.value === id);
    if (self !== undefined) {
      const level = Number(self.dataset["level"] ?? "0");
      let next = self.nextElementSibling;
      while (next instanceof HTMLOptionElement && Number(next.dataset["level"] ?? "0") > level) {
        const after = next.nextElementSibling;
        next.remove();
        next = after;
      }

      self.remove();
    }

    parents.value = data.parent ?? "";
  }

  // 术语：分层的勾上，不分层的写进标签框
  for (const list of editRow.querySelectorAll<HTMLElement>("[data-np-inline-terms]")) {
    const ids = data.terms?.[list.dataset["npInlineTerms"] ?? ""];
    for (const box of list.querySelectorAll<HTMLInputElement>("input[type='checkbox']")) {
      box.checked = Array.isArray(ids) && ids.includes(box.value);
    }
  }

  for (const tags of editRow.querySelectorAll<HTMLTextAreaElement>("[data-np-inline-tags]")) {
    const names = data.terms?.[tags.dataset["npInlineTags"] ?? ""];
    tags.value = typeof names === "string" ? names : "";
  }

  row.hidden = true;
  const gap = spacer();
  row.after(gap);
  gap.after(editRow);
  editRow.querySelector<HTMLInputElement>("[data-np-inline-field='title']")?.focus();
}

async function save(): Promise<void> {
  const editRow = document.querySelector<HTMLTableRowElement>(QUICK_ROW);
  const form = document.querySelector<HTMLFormElement>("form[data-np-inline-form]");
  if (editRow === null || form === null) {
    return;
  }

  const id = editRow.dataset["npInlineFor"] ?? "";
  const spinner = editRow.querySelector<HTMLElement>("[data-np-inline-spinner]");
  const error = editRow.querySelector<HTMLElement>("[data-np-inline-error]");
  const data = new FormData(form);
  data.set("id", id);
  data.set("version", editRow.dataset["npVersion"] ?? "0");
  if (spinner !== null) {
    spinner.hidden = false;
  }

  let result: { row?: string; error?: string } = {};
  try {
    const response = await fetch(form.action, {
      method: "POST",
      body: data,
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    result = (await response.json()) as typeof result;
  } catch {
    result = {};
  }

  if (spinner !== null) {
    spinner.hidden = true;
  }

  if (typeof result.row === "string" && result.row.includes("<tr")) {
    const template = document.createElement("template");
    template.innerHTML = result.row.trim();
    const fresh = template.content.querySelector("tr");
    if (fresh !== null) {
      const oldRow = document.querySelector(`tr[data-np-row='${CSS.escape(id)}']`);
      const expanded = oldRow
        ?.querySelector("button[data-np-row-toggle]")
        ?.getAttribute("aria-expanded");
      if (expanded === "true" || expanded === "false") {
        fresh.querySelector("button[data-np-row-toggle]")?.setAttribute("aria-expanded", expanded);
      }

      oldRow?.remove();
      if (editRow.previousElementSibling?.hasAttribute(SPACER) === true) {
        editRow.previousElementSibling.remove();
      }

      editRow.before(fresh);
      editRow.remove();
      fresh.hidden = true;
      await fadeIn(fresh, 400);
      const button = fresh.querySelector<HTMLElement>("[data-np-quick-edit]");
      button?.setAttribute("aria-expanded", "false");
      button?.focus();
      speak(__("Inlineedit.ChangesSaved"));
      return;
    }
  }

  const message =
    typeof result.error === "string" && result.error.length > 0
      ? result.error
      : __("Inlineedit.AnErrorOccurredWhileSavingYourChanges");
  if (error !== null) {
    const text = error.querySelector<HTMLElement>("[data-np-inline-error-text]") ?? error;
    text.textContent = message;
    error.hidden = false;
  }

  speak(message);
}

/** 收起开着的快速编辑或批量编辑（WordPress inlineEditPost.revert）。 */
export function revert(): void {
  const bulk = document.querySelector<HTMLTableRowElement>(BULK_ROW);
  if (bulk !== null) {
    if (bulk.previousElementSibling?.hasAttribute(SPACER) === true) {
      bulk.previousElementSibling.remove();
    }

    bulk.remove();
    (bulkOpener ?? document.getElementById("np-bulk-apply"))?.focus();
    return;
  }

  const quick = document.querySelector<HTMLTableRowElement>(QUICK_ROW);
  if (quick === null) {
    return;
  }

  const id = quick.dataset["npInlineFor"] ?? "";
  if (quick.previousElementSibling?.hasAttribute(SPACER) === true) {
    quick.previousElementSibling.remove();
  }

  quick.remove();
  const row = document.querySelector<HTMLTableRowElement>(`tr[data-np-row='${CSS.escape(id)}']`);
  if (row !== null) {
    row.hidden = false;
    const button = row.querySelector<HTMLElement>("[data-np-quick-edit]");
    button?.setAttribute("aria-expanded", "false");
    button?.focus();
  }
}

function setBulk(): void {
  revert();
  const checked = [
    ...document.querySelectorAll<HTMLInputElement>(
      "tr[data-np-row] input[type='checkbox'][name='ids']:checked",
    ),
  ].filter((box) => box.closest("tr")?.hidden !== true);
  const bulkRow = clone("template[data-np-bulk-template]");
  const tbody = checked[0]?.closest("tbody");
  if (checked.length === 0 || bulkRow === null || tbody === null || tbody === undefined) {
    return;
  }

  const cell = bulkRow.querySelector<HTMLTableCellElement>("td[data-np-colspan]");
  if (cell !== null) {
    cell.colSpan = visibleColumns(tbody.closest("table"));
  }

  // 左栏：选中的标题
  const list = make("ul", "pg-inline__ntdel-list");
  list.id = "np-bulk-titles-list";
  list.setAttribute("role", "list");
  const datas: InlineData[] = [];
  for (const box of checked) {
    const row = box.closest("tr");
    const data = row === null ? null : readInline(row);
    if (data !== null) {
      datas.push(data);
    }

    const title =
      data?.title !== undefined && data.title.length > 0 ? data.title : __("PublishPanel.NoTitle");
    const item = make("li", "pg-inline__ntdel-item");
    const remove = make("button", "pg-inline__ntdel");
    remove.type = "button";
    remove.id = `_${box.value}`;
    remove.dataset["npBulkRemove"] = box.value;
    remove.append(
      icon("close", 16),
      make("span", "np-sr", sprintf(__("Inlineedit.RemoveFromBulkEditing"), title)),
    );
    const label = make("span", "pg-inline__ntdel-title", title);
    label.setAttribute("aria-hidden", "true");
    item.append(remove, label);
    list.append(item);
  }

  bulkRow.querySelector("[data-np-bulk-titles]")?.replaceChildren(list);

  // 中栏：分层分类法按选中的各行算勾选与半选
  for (const terms of bulkRow.querySelectorAll<HTMLElement>("[data-np-bulk-terms]")) {
    const taxonomy = terms.dataset["npBulkTerms"] ?? "";
    const counts = new Map<string, number>();
    for (const data of datas) {
      const ids = data.terms?.[taxonomy];
      for (const each of Array.isArray(ids) ? ids : []) {
        counts.set(each, (counts.get(each) ?? 0) + 1);
      }
    }

    for (const box of terms.querySelectorAll<HTMLInputElement>("input[type='checkbox']")) {
      const count = counts.get(box.value) ?? 0;
      if (count > 0 && count === datas.length) {
        box.checked = true;
      } else if (count > 0) {
        box.indeterminate = true;
        box.dataset["npIndeterminate"] = "";
        box.setAttribute(
          "aria-label",
          sprintf(
            __("Inlineedit.SomeSelectedPostsHaveThisCategory"),
            box.parentElement?.textContent?.trim() ?? "",
          ),
        );
        const keep = document.createElement("input");
        keep.type = "hidden";
        keep.name = `terms.${taxonomy}.indeterminate`;
        keep.value = box.value;
        keep.setAttribute("form", box.getAttribute("form") ?? "np-actions");
        keep.setAttribute("data-np-indeterminate-value", "");
        box.after(keep);
      }
    }
  }

  tbody.prepend(bulkRow);
  tbody.prepend(spacer());
  const wrap = bulkRow.querySelector<HTMLElement>("[data-np-bulk-wrap]");
  if (wrap !== null) {
    wrap.tabIndex = -1;
    wrap.focus();
  }

  scrollToTop(FAST);
}

function removeFromBulk(button: HTMLElement): void {
  const id = button.dataset["npBulkRemove"] ?? "";
  const item = button.closest("li");
  const prev =
    item?.previousElementSibling?.querySelector<HTMLElement>("[data-np-bulk-remove]") ?? null;
  const next =
    item?.nextElementSibling?.querySelector<HTMLElement>("[data-np-bulk-remove]") ?? null;
  for (const all of document.querySelectorAll<HTMLInputElement>("[data-np-check-all]")) {
    all.checked = false;
    all.removeAttribute("aria-checked");
  }

  const box = document.querySelector<HTMLInputElement>(
    `tr[data-np-row] input[name='ids'][value='${CSS.escape(id)}']`,
  );
  if (box !== null) {
    box.checked = false;
  }

  item?.remove();
  speak(__("Inlineedit.ItemRemoved"), "assertive");
  if (next !== null) {
    next.focus();
  } else if (prev !== null) {
    prev.focus();
  } else {
    revert();
    speak(__("Inlineedit.AllSelectedItemsHaveBeenRemovedPleaseSelectNewItems"));
  }
}

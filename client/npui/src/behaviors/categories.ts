// 经典编辑页的分类目录框 [data-np-tax]（照 WordPress post.js 的分类部分与 wp-lists.js 的添加）：
// 1) 标签页「所有分类 / 最多使用」[data-np-tax-tab]：点击、回车、空格切换，左右方向键在两个标签间挪焦点；
//    选了「最多使用」记在 localStorage（WordPress 记在用户设置 cats=pop），下次打开还停在那里。
// 2) 两个列表里同一分类的勾选同步（「最多使用」里的复选框没有 name，只是镜像）。
// 3) 「+ 添加分类」[data-np-tax-toggle]：展开 / 收起快速添加（没有动画，同 WordPress toggleClass），切回「所有分类」，焦点给名称框。
// 4) 「添加分类」[data-np-tax-add] 或名称框里回车：带上页面的防伪令牌 POST 到快速添加端点；名称为空不提交，请求期间按钮禁用。
//    成了：每棵子树先删掉列表里同 ID 的旧项，再放到列表最上面，新建的勾上；整棵子树底色 #ffff33 停 400ms 后直接去掉（wp-lists 的 addColor）；
//    父级下拉换成新的并回到「— 父级分类 —」；名称框清空、焦点留在那里。没建成的原因写在按钮下面。
// 没有脚本时「最多使用」与快速添加都不出，「+ 添加分类」是去分类目录页的链接（服务端渲染的 np-hide-if-js）。

import { __ } from "@netpress/i18n";

import { closestFrom, readString, writeString } from "./util";

/** 快速添加的端点（TermActionEndpoints.QuickAddPath）。 */
export const QUICK_ADD_PATH = "/admin/_actions/terms/quick-add";

/** 新加项高亮停留的时间（jQuery animate 的缺省 400ms；wp-lists 从黄色动画到黄色，到点才清掉底色）。 */
export const HIGHLIGHT_MS = 400;

interface QuickAddItem {
  id: number;
  name: string;
  parentId: number | null;
}

interface QuickAddTree {
  rootId: number;
  terms: QuickAddItem[];
}

interface QuickAddOption {
  id: number;
  label: string;
  depth: number;
}

/** 快速添加端点的响应（TermQuickAddResponse）。 */
export interface QuickAddResponse {
  trees: QuickAddTree[];
  added: number[];
  parents: QuickAddOption[];
  error?: string | null;
}

let installed = false;

/** 装上（幂等；每次换页后把记住的标签页恢复一次）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("keyup", onKeyUp);
    document.addEventListener("change", onChange);
  }

  for (const box of document.querySelectorAll<HTMLElement>(
    "[data-np-tax]:not([data-np-tax-ready])",
  )) {
    box.setAttribute("data-np-tax-ready", "");
    if (readString(tabKey(box)) === "pop") {
      const popular = tabs(box).find((tab) => !isAllTab(box, tab));
      if (popular !== undefined) {
        select(box, popular, false);
      }
    }
  }
}

function taxonomy(box: HTMLElement): string {
  return box.dataset["npTax"] ?? "";
}

function tabKey(box: HTMLElement): string {
  return `np-tax-tab:${taxonomy(box)}`;
}

function tabs(box: HTMLElement): HTMLAnchorElement[] {
  return Array.from(box.querySelectorAll<HTMLAnchorElement>("[data-np-tax-tab]"));
}

function isAllTab(box: HTMLElement, tab: HTMLElement): boolean {
  return tab.getAttribute("aria-controls") === `${taxonomy(box)}-all`;
}

/** 切到某个标签页（同 post.js：选中的去掉 tabindex，其余 -1；面板只显示对应的那个）。 */
function select(box: HTMLElement, tab: HTMLAnchorElement, remember = true): void {
  for (const each of tabs(box)) {
    const current = each === tab;
    if (current) {
      each.setAttribute("aria-selected", "true");
      each.removeAttribute("tabindex");
    } else {
      each.removeAttribute("aria-selected");
      each.setAttribute("tabindex", "-1");
    }

    each.parentElement?.classList.toggle("is-current", current);
    const panel = document.getElementById(each.getAttribute("aria-controls") ?? "");
    if (panel !== null) {
      panel.hidden = !current;
    }
  }

  if (remember) {
    writeString(tabKey(box), isAllTab(box, tab) ? "" : "pop");
  }
}

function onClick(event: MouseEvent): void {
  const tab = closestFrom<HTMLAnchorElement>(event.target, "[data-np-tax-tab]");
  const box =
    (tab ?? (event.target instanceof Element ? event.target : null))?.closest<HTMLElement>(
      "[data-np-tax]",
    ) ?? null;
  if (box === null) {
    return;
  }

  if (tab !== null) {
    event.preventDefault();
    select(box, tab);
    return;
  }

  const toggle = closestFrom<HTMLAnchorElement>(event.target, "[data-np-tax-toggle]");
  if (toggle !== null) {
    event.preventDefault();
    const adder = document.getElementById(toggle.getAttribute("aria-controls") ?? "");
    if (adder !== null) {
      adder.hidden = !adder.hidden;
      toggle.setAttribute("aria-expanded", String(!adder.hidden));
    }

    const all = tabs(box).find((each) => isAllTab(box, each));
    if (all !== undefined) {
      select(box, all);
    }

    box.querySelector<HTMLInputElement>("[data-np-tax-name]")?.focus();
    return;
  }

  if (closestFrom(event.target, "[data-np-tax-add]") !== null) {
    event.preventDefault();
    void add(box);
  }
}

function onKeyDown(event: KeyboardEvent): void {
  const target = event.target;
  if (!(target instanceof HTMLElement)) {
    return;
  }

  // 名称框里回车 = 「添加分类」，不提交整张编辑表单
  if (event.key === "Enter" && target.hasAttribute("data-np-tax-name")) {
    event.preventDefault();
    const box = target.closest<HTMLElement>("[data-np-tax]");
    if (box !== null) {
      void add(box);
    }

    return;
  }

  if (!target.hasAttribute("data-np-tax-tab")) {
    return;
  }

  // 标签：空格在 keyup 才切换（keydown 先拦下滚动），回车在 keydown 切换
  if (event.key === " ") {
    event.preventDefault();
  } else if (event.key === "Enter") {
    event.preventDefault();
    const box = target.closest<HTMLElement>("[data-np-tax]");
    if (box !== null) {
      select(box, target as HTMLAnchorElement);
    }
  }
}

function onKeyUp(event: KeyboardEvent): void {
  const tab =
    event.target instanceof HTMLElement && event.target.hasAttribute("data-np-tax-tab")
      ? (event.target as HTMLAnchorElement)
      : null;
  const box = tab?.closest<HTMLElement>("[data-np-tax]") ?? null;
  if (tab === null || box === null) {
    return;
  }

  if (event.key === " ") {
    select(box, tab);
    return;
  }

  // 左右方向键：焦点挪到另一个标签（只有两个，同 post.js：有下一个去下一个，否则去上一个）
  if (event.key === "ArrowRight" || event.key === "ArrowLeft") {
    const all = tabs(box);
    const index = all.indexOf(tab);
    const next = all[index + 1] ?? all[index - 1];
    if (next !== undefined) {
      tab.setAttribute("tabindex", "-1");
      next.removeAttribute("tabindex");
      next.focus();
    }
  }
}

/** 同一分类在「所有分类」与「最多使用」里的复选框一起勾、一起去掉。 */
function onChange(event: Event): void {
  const input = event.target;
  if (!(input instanceof HTMLInputElement) || input.type !== "checkbox") {
    return;
  }

  const box = input.closest<HTMLElement>("[data-np-tax]");
  if (box === null || input.value.length === 0) {
    return;
  }

  for (const other of box.querySelectorAll<HTMLInputElement>(
    `input[type='checkbox'][value='${CSS.escape(input.value)}']`,
  )) {
    if (other !== input) {
      other.checked = input.checked;
    }
  }
}

function token(box: HTMLElement): string | null {
  return (
    box.closest("form")?.querySelector<HTMLInputElement>("input[name='__RequestVerificationToken']")
      ?.value ??
    document.querySelector<HTMLInputElement>("input[name='__RequestVerificationToken']")?.value ??
    null
  );
}

/** 快速添加（同 wp-lists ajaxAdd + post.js 的 catAddBefore / catAddAfter）。 */
async function add(box: HTMLElement): Promise<void> {
  const input = box.querySelector<HTMLInputElement>("[data-np-tax-name]");
  const button = box.querySelector<HTMLButtonElement>("[data-np-tax-add]");
  const parent = box.querySelector<HTMLSelectElement>("[data-np-tax-parent]");
  const response = box.querySelector<HTMLElement>("[data-np-tax-response]");
  if (input === null || button === null) {
    return;
  }

  input.focus();
  const name = input.value.trim();
  if (name.length === 0 || button.disabled) {
    return;
  }

  const data = new FormData();
  data.append("taxonomy", taxonomy(box));
  data.append("name", name);
  data.append("parentId", parent?.value ?? "");
  const verification = token(box);
  if (verification !== null) {
    data.append("__RequestVerificationToken", verification);
  }

  button.disabled = true;
  try {
    const reply = await fetch(QUICK_ADD_PATH, {
      method: "POST",
      body: data,
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    const result = (await reply.json()) as QuickAddResponse;
    apply(box, result);
  } catch {
    if (response !== null) {
      response.textContent = __("Categories.CouldNotAddPleaseTryAgain");
    }
  } finally {
    button.disabled = false;
    input.focus();
  }
}

/** 把响应用到框里：插子树、勾选、高亮、刷新父级下拉、清空名称框、写原因。导出给单元测试。 */
export function apply(box: HTMLElement, result: QuickAddResponse): void {
  const list = box.querySelector<HTMLElement>("[data-np-tax-list]");
  const response = box.querySelector<HTMLElement>("[data-np-tax-response]");
  if (response !== null) {
    response.textContent = result.error ?? "";
  }

  if (list === null || result.added.length === 0) {
    return;
  }

  const checked = new Set<string>(
    Array.from(
      list.querySelectorAll<HTMLInputElement>("input[type='checkbox']:checked"),
      (each) => each.value,
    ),
  );
  for (const id of result.added) {
    checked.add(String(id));
  }

  const disabled = box.dataset["npTaxAssign"] === "false";
  // 先放的在下面：倒着放，第一棵最后放、排在最上面
  for (const tree of [...result.trees].reverse()) {
    for (const term of tree.terms) {
      for (const old of list.querySelectorAll(`li[data-np-term='${term.id}']`)) {
        old.remove();
      }
    }

    const items = new Map<number, HTMLLIElement>();
    let root: HTMLLIElement | null = null;
    for (const term of tree.terms) {
      const li = item(taxonomy(box), term, checked.has(String(term.id)), disabled);
      items.set(term.id, li);
      const holder = term.parentId === null ? undefined : items.get(term.parentId);
      if (holder === undefined) {
        root ??= li;
        continue;
      }

      let children = holder.querySelector<HTMLUListElement>(":scope > ul.pg-tax__children");
      if (children === null) {
        children = document.createElement("ul");
        children.className = "pg-tax__children";
        holder.append(children);
      }

      children.append(li);
    }

    if (root !== null) {
      list.prepend(root);
      highlight(root);
    }
  }

  refreshParents(box, result.parents);
  const input = box.querySelector<HTMLInputElement>("[data-np-tax-name]");
  if (input !== null) {
    input.value = "";
  }

  // 改了勾选：自动保存与离开确认照常
  list.dispatchEvent(new Event("input", { bubbles: true }));
}

/** 勾选列表的一项（同服务端渲染：li > label.np-check > 复选框 + 空格 + 名称）。 */
function item(
  name: string,
  term: QuickAddItem,
  checked: boolean,
  disabled: boolean,
): HTMLLIElement {
  const li = document.createElement("li");
  li.dataset["npTerm"] = String(term.id);
  const label = document.createElement("label");
  label.className = "np-check";
  const box = document.createElement("input");
  box.type = "checkbox";
  box.name = `terms.${name}`;
  box.value = String(term.id);
  box.checked = checked;
  box.defaultChecked = checked;
  box.disabled = disabled;
  label.append(box, document.createTextNode(` ${term.name}`));
  li.append(label);
  return li;
}

function highlight(li: HTMLLIElement): void {
  li.classList.add("is-added");
  window.setTimeout(() => li.classList.remove("is-added"), HIGHLIGHT_MS);
}

/** 父级下拉换成新的，留着第一项「— 父级分类 —」并选回它（同 catAddAfter 把整个下拉换掉）。 */
function refreshParents(box: HTMLElement, parents: QuickAddOption[]): void {
  const select = box.querySelector<HTMLSelectElement>("[data-np-tax-parent]");
  if (select === null) {
    return;
  }

  const none = select.options[0];
  select.replaceChildren(...(none === undefined ? [] : [none]));
  for (const option of parents) {
    const each = new Option(option.label, String(option.id));
    each.className = `level-${option.depth}`;
    select.add(each);
  }

  select.selectedIndex = 0;
}

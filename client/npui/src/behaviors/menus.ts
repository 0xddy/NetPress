// 菜单页（照 WordPress nav-menus.php 与 nav-menu.js）。挂载：form[data-np-menu-editor]（「菜单结构」那张表单）。
// 菜单项是一张扁平的 <ul>（[data-np-menu-list]），每项 li[data-np-menu-item] 带隐藏的 depth.{键}（深度，缩进 30 一层），子项紧跟在父项后面。
// 这里的改动都只动页面（同 WordPress：保存菜单时才提交），并把表单标脏（leave.ts 负责离开提醒）：
// - 拖动排序与缩进（jQuery UI sortable 的做法：条是把手，子项跟着走；虚线占位，按拖动条左边缘离菜单左边的距离定深度，夹在
//   [后一项的深度, 前一项的深度 + 1] 之间，往上拖过前一项时取最大；松手直接落位，不回弹）；
// - 「移动至」（上一位 / 下一位 / X 下 / X 之外 / 最顶）与编辑箭头上的方向键（照 moveMenuItem，连同子项挪），挪完焦点回到编辑箭头、播报；
// - 「菜单父级 / 菜单排序」两个下拉（WordPress 6.7）：改了就地挪；
// - 改「导航标签」时条上的标题跟着变，清空显示「（无标签）」；「取消」还原后标题也还原；
// - 「移除」：条变红、高度与不透明度 350ms 收到 0 后删掉，子项升一级留在原处；
// - 「批量选择」：条上出现复选框，下面列出待删项，「移除所选项目」逐个移除；
// - 「添加至菜单」：脚本请求 MenuActionEndpoints.ItemsPath 拿到新项的 HTML，追加到末尾后淡入（'slow' 600ms），转圈、播报；
//   面板里的搜索输入停 500ms 即时换结果（1 个字以下还原），类型下拉改了就换；「全选」；自定义链接网址先按 WordPress 的正则校验；
// - 菜单名称为空时标红；「删除菜单」确认后不再提醒未保存；底部操作条吸底时，聚焦到被它挡住的控件会把页面往上滚；
// - 「显示选项」里「显示高级菜单属性」的五个开关（[data-np-menu-column]）：改表单上的 data-np-menu-hidden（CSS 按它藏字段，
//   新加的项自动跟着），存到 ScreenOptionsEndpoints（list=menus、ajax=1），播报「屏幕选项已更新。」（common.js 的 columns）；
// - 「管理位置」页签（form[data-np-menu-locations]）：下拉选回原来的菜单（option[data-np-orig]）时才显示「编辑」链接（initManageLocations）。
// 没有脚本时这些控件照常提交表单（服务端按同样的规则做），见 MenuEditor.razor。

import { __, sprintf } from "@netpress/i18n";

import { apiFetch } from "../api";
import { SWING, fadeIn, reducedMotion } from "./slide";
import { speak } from "./speak";
import { toast } from "./toast";
import { closestFrom } from "./util";

/** WordPress 的 menuItemDepthPerLevel。 */
export const DEPTH_PX = 30;

/** WordPress 的 globalMaxDepth。 */
export const MAX_DEPTH = 11;

/** 「移除」的收起时长（nav-menu.js 的 animate(…, 350)）。 */
const REMOVE_MS = 350;

/** 新项淡入（fadeIn('slow')）。 */
const ADD_FADE_MS = 600;

/** 面板搜索的停顿（nav-menu.js 的 searchTimer）。 */
const SEARCH_DELAY = 500;

/** 菜单名称校验的停顿（_.debounce(…, 500)）。 */
const NAME_DELAY = 500;

/** 自定义链接网址（nav-menu.js 的 urlRegex）。 */
const URL_PATTERN = /^((\w+:)?\/\/\w.*|\w+:(?!\/\/$)|\/|\?|#)/;

/** 挪动后的播报（nav-menus.php 的 menus.moved*）。 */
const MOVED: Record<Direction, string> = {
  get up() {
    return __("Menus.MenuItemMovedUp");
  },
  get down() {
    return __("Menus.MenuItemMovedDown");
  },
  get top() {
    return __("Menus.MenuItemMovedToTheTop");
  },
  get left() {
    return __("Menus.MenuItemMovedOutOfTheSubmenu");
  },
  get right() {
    return __("Menus.TheMenuItemIsAlreadyASubItem");
  },
};

/** 挪法。 */
export type Direction = "up" | "down" | "top" | "left" | "right";

const ARROWS: Record<string, Direction> = {
  ArrowUp: "up",
  ArrowDown: "down",
  ArrowLeft: "left",
  ArrowRight: "right",
};

let installed = false;
let searchTimer = 0;
let nameTimer = 0;
let lastSearch = "";
let drag: Drag | null = null;
let swallowClick = false;

/** 装上（幂等；事件全部委托到 document，页面换了也不用重绑）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
    // window 的捕获阶段：赶在 slide.ts（document 捕获）展开 / 收起之前吞掉拖完松手的那一下点击
    window.addEventListener("click", onClickCapture, true);
    document.addEventListener("input", onInput);
    document.addEventListener("change", onChange);
    document.addEventListener("submit", onSubmit);
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("pointerdown", onPointerDown);
    document.addEventListener("focusin", onFocusIn);
    document.addEventListener("np-slide-cancel", onCancel);
  }

  // 「管理位置」：浏览器回退时可能留着改过的选择，按现值对一遍「编辑」链接
  for (const select of document.querySelectorAll<HTMLSelectElement>(
    "select[data-np-menu-assign]",
  )) {
    syncAssign(select);
  }

  const form = editorForm();
  if (form === null) {
    return;
  }

  // 只有脚本时能用的东西（WordPress 的 hide-if-no-js）
  for (const element of document.querySelectorAll<HTMLElement>(
    "[data-np-menu-select-all], [data-np-menu-combo]",
  )) {
    element.hidden = false;
  }

  for (const item of items()) {
    remember(item);
  }

  refresh();
}

// ───────── 结构：读写深度、子项、父项 ─────────

function editorForm(): HTMLFormElement | null {
  return document.querySelector<HTMLFormElement>("form[data-np-menu-editor]");
}

function list(): HTMLElement | null {
  return document.querySelector<HTMLElement>("[data-np-menu-list]");
}

/** 菜单项（按先后；不含拖动中的那一项）。 */
export function items(root: ParentNode | null = list()): HTMLLIElement[] {
  if (root === null) {
    return [];
  }

  return [...root.querySelectorAll<HTMLLIElement>(":scope > li[data-np-menu-item]")].filter(
    (li) => !li.classList.contains("is-dragging"),
  );
}

/** 一项的深度。 */
export function depthOf(item: Element): number {
  const input = item.querySelector<HTMLInputElement>(":scope > [data-np-menu-depth]");
  const value = Number.parseInt(input?.value ?? "0", 10);
  return Number.isNaN(value) ? 0 : value;
}

/** 改一项的深度：缩进类名、隐藏的 depth 字段、「子项目」字样。 */
export function setDepth(item: Element, depth: number): void {
  const value = Math.min(Math.max(depth, 0), MAX_DEPTH);
  for (const name of [...item.classList]) {
    if (/^pg-menus__item--d\d+$/.test(name)) {
      item.classList.remove(name);
    }
  }

  item.classList.add(`pg-menus__item--d${String(value)}`);
  const input = item.querySelector<HTMLInputElement>(":scope > [data-np-menu-depth]");
  if (input !== null) {
    input.value = String(value);
  }

  const sub = item.querySelector<HTMLElement>(":scope > .pg-menus__bar .pg-menus__sub");
  if (sub !== null) {
    sub.hidden = value === 0;
  }
}

/** 紧跟在后面、比它深的那些项（它的子孙）。 */
export function childrenOf(item: HTMLLIElement, all: HTMLLIElement[] = items()): HTMLLIElement[] {
  const depth = depthOf(item);
  const result: HTMLLIElement[] = [];
  for (let i = all.indexOf(item) + 1; i < all.length; i++) {
    const next = all[i];
    if (next === undefined || depthOf(next) <= depth) {
      break;
    }

    result.push(next);
  }

  return result;
}

/** 父项；顶层为 null。 */
export function parentOf(
  item: HTMLLIElement,
  all: HTMLLIElement[] = items(),
): HTMLLIElement | null {
  const depth = depthOf(item);
  for (let i = all.indexOf(item) - 1; i >= 0; i--) {
    const previous = all[i];
    if (previous !== undefined && depthOf(previous) < depth) {
      return previous;
    }
  }

  return null;
}

function shift(block: readonly HTMLLIElement[], delta: number): void {
  for (const item of block) {
    setDepth(item, depthOf(item) + delta);
  }
}

function titleOf(item: Element): string {
  return item.querySelector("[data-np-menu-title]")?.textContent ?? "";
}

function typeOf(item: Element): string {
  return item.querySelector("[data-np-menu-type]")?.textContent ?? "";
}

function keyOf(item: HTMLElement): string {
  return item.dataset["npMenuItem"] ?? "";
}

// ───────── 挪动（nav-menu.js 的 moveMenuItem） ─────────

/** 挪一项（连同子项）；挪动了给 true。 */
export function move(item: HTMLLIElement, direction: Direction): boolean {
  const all = items();
  const index = all.indexOf(item);
  if (index < 0) {
    return false;
  }

  const depth = depthOf(item);
  const block = [item, ...childrenOf(item, all)];
  switch (direction) {
    case "up": {
      const previous = all[index - 1];
      if (previous === undefined) {
        return false;
      }

      const previousDepth = depthOf(previous);
      if (index - 1 === 0 && depth !== 0) {
        // 挪到最前面的子项回到顶层
        shift(block, -depth);
      } else if (previousDepth !== 0) {
        // 前一项是子项：跟它同一层
        shift(block, previousDepth - depth);
      }

      previous.before(...block);
      return true;
    }

    case "down": {
      const next = all[index + block.length];
      if (next === undefined) {
        return false;
      }

      if (childrenOf(next, all).length > 0) {
        // 后一项有子项：成为它的第一个子项
        shift(block, depthOf(next) + 1 - depth);
      }

      next.after(...block);
      return true;
    }

    case "top": {
      const first = all[0];
      if (index === 0 || first === undefined) {
        return false;
      }

      first.before(...block);
      return true;
    }

    case "left":
      if (depth === 0) {
        return false;
      }

      shift(block, -1);
      return true;
    default: {
      const previous = all[index - 1];
      if (
        previous === undefined ||
        parentOf(item, all) === previous ||
        depthOf(previous) < depth ||
        depth + 1 > MAX_DEPTH
      ) {
        return false;
      }

      shift(block, 1);
      return true;
    }
  }
}

/** 挪一项并收尾：标脏、刷新、焦点回到它的编辑箭头、播报（WordPress 不管挪没挪成都念一句）。 */
function moveAndAnnounce(item: HTMLLIElement, direction: Direction): void {
  if (items().length <= 1) {
    return;
  }

  if (move(item, direction)) {
    changed();
    refresh();
  }

  item.querySelector<HTMLElement>("[data-np-menu-edit]")?.focus();
  speak(MOVED[direction]);
}

// ───────── 刷新：「移动至」、编辑箭头的说明、父级与排序下拉、提示与批量选择 ─────────

/** 按当前结构刷新每一项能用的挪法与说明（照 refreshAdvancedAccessibilityOfItem）。 */
export function refresh(): void {
  const all = items();
  const total = all.length;
  const primary = all.filter((item) => depthOf(item) === 0);
  for (const [index, item] of all.entries()) {
    const depth = depthOf(item);
    const parent = parentOf(item, all);
    const previous = all[index - 1];
    let sameDepthAfter = false;
    for (let j = index + 1; j < total && !sameDepthAfter; j++) {
      const later = all[j];
      sameDepthAfter = later !== undefined && depthOf(later) === depth;
    }

    let under: string | null = null;
    if (
      index !== 0 &&
      previous !== undefined &&
      parent !== previous &&
      depthOf(previous) >= depth &&
      depth < MAX_DEPTH
    ) {
      for (let j = index - 1; j >= 0; j--) {
        const candidate = all[j];
        if (candidate !== undefined && depthOf(candidate) === depth) {
          under = titleOf(candidate);
          break;
        }
      }
    }

    const outFrom = depth > 0 && parent !== null ? titleOf(parent) : null;
    const moves = item.querySelector<HTMLElement>("[data-np-menu-moves]");
    if (moves !== null) {
      moves.hidden = total <= 1;
      setMove(moves, "up", index !== 0);
      setMove(
        moves,
        "down",
        (index + 1 !== total && index !== 0) || (index === 0 && sameDepthAfter),
      );
      setMove(moves, "top", index !== 0 && depth === 0);
      setMove(
        moves,
        "left",
        outFrom !== null,
        outFrom === null
          ? undefined
          : [sprintf(__("Menus.Outside"), outFrom), sprintf(__("Menus.MoveOutFromUnder"), outFrom)],
      );
      setMove(
        moves,
        "right",
        under !== null,
        under === null
          ? undefined
          : [sprintf(__("Menus.Under"), under), sprintf(__("Menus.MoveUnder"), under)],
      );
    }

    // 编辑箭头的说明：「编辑 名字（类型，n 个中的第 m 个）」
    const edit = item.querySelector<HTMLElement>("[data-np-menu-edit]");
    if (edit !== null) {
      edit.setAttribute("aria-label", focusLabel(item, all, primary, depth, parent));
    }
  }

  refreshCombos(all);
  const empty = total === 0;
  for (const element of document.querySelectorAll<HTMLElement>("[data-np-menu-empty]")) {
    element.hidden = !empty;
  }

  for (const element of document.querySelectorAll<HTMLElement>(
    "[data-np-menu-instructions], [data-np-menu-bulk]",
  )) {
    element.hidden = empty;
  }
}

function setMove(
  moves: HTMLElement,
  direction: Direction,
  shown: boolean,
  text?: [string, string],
): void {
  const button = moves.querySelector<HTMLButtonElement>(`[data-np-menu-move="${direction}"]`);
  if (button === null) {
    return;
  }

  button.hidden = !shown;
  if (text !== undefined) {
    button.textContent = text[0];
    button.setAttribute("aria-label", text[1]);
  }
}

function focusLabel(
  item: HTMLLIElement,
  all: HTMLLIElement[],
  primary: HTMLLIElement[],
  depth: number,
  parent: HTMLLIElement | null,
): string {
  const name = titleOf(item);
  const type = typeOf(item);
  if (depth === 0 || parent === null) {
    return sprintf(
      __("Menus.EditOf"),
      name,
      type,
      String(primary.length),
      String(primary.indexOf(item) + 1),
    );
  }

  const siblings = all.filter(
    (other) => depthOf(other) === depth && parentOf(other, all) === parent,
  );
  const position = String(siblings.indexOf(item) + 1);
  return sprintf(
    depth < 2 ? __("Menus.EditOfSubItemsUnder") : __("Menus.EditSubItemOfUnderLevel"),
    name,
    type,
    titleOf(parent),
    String(siblings.length),
    position,
    String(depth),
  );
}

/** 「菜单父级」与「菜单排序」两个下拉（updateParentDropdown / updateOrderDropdown）。 */
function refreshCombos(all: HTMLLIElement[]): void {
  const primary = all.filter((item) => depthOf(item) === 0);
  for (const item of all) {
    const parentSelect = item.querySelector<HTMLSelectElement>("[data-np-menu-parent]");
    const orderSelect = item.querySelector<HTMLSelectElement>("[data-np-menu-order]");
    const parent = parentOf(item, all);
    if (parentSelect !== null) {
      const excluded = new Set<HTMLLIElement>([item, ...childrenOf(item, all)]);
      const options = [new Option(__("Menus.NoParent"), "", false, parent === null)];
      for (const other of all) {
        if (!excluded.has(other)) {
          options.push(new Option(titleOf(other), keyOf(other), false, other === parent));
        }
      }

      parentSelect.replaceChildren(...options);
    }

    if (orderSelect !== null) {
      const siblings =
        parent === null
          ? primary
          : all.filter(
              (other) => depthOf(other) === depthOf(item) && parentOf(other, all) === parent,
            );
      const position = siblings.indexOf(item) + 1;
      orderSelect.replaceChildren(
        ...siblings.map(
          (_, i) =>
            new Option(
              sprintf(__("Menus.Of"), String(i + 1), String(siblings.length)),
              String(i + 1),
              false,
              i + 1 === position,
            ),
        ),
      );
    }
  }
}

/** 改「菜单父级」（changeMenuParent）：挪到新父项的子项末尾；无父级时挪到最后。 */
function changeParent(select: HTMLSelectElement): void {
  const item = select.closest<HTMLLIElement>("li[data-np-menu-item]");
  if (item === null) {
    return;
  }

  const all = items();
  const block = [item, ...childrenOf(item, all)];
  const parent =
    select.value === "" ? null : (all.find((other) => keyOf(other) === select.value) ?? null);
  shift(block, (parent === null ? 0 : depthOf(parent) + 1) - depthOf(item));
  for (const element of block) {
    element.remove();
  }

  const rest = items();
  if (parent === null) {
    rest.at(-1)?.after(...block);
    if (rest.length === 0) {
      list()?.append(...block);
    }
  } else {
    (childrenOf(parent, rest).at(-1) ?? parent).after(...block);
  }

  changed();
  refresh();
  item.querySelector<HTMLSelectElement>("[data-np-menu-parent]")?.focus();
  speak(__("Menus.MenuParentUpdated"));
}

/** 改「菜单排序」（changeMenuOrder）：在同级里挪到第几个。 */
function changeOrder(select: HTMLSelectElement): void {
  const item = select.closest<HTMLLIElement>("li[data-np-menu-item]");
  if (item === null) {
    return;
  }

  const all = items();
  const parent = parentOf(item, all);
  const siblings =
    parent === null
      ? all.filter((other) => depthOf(other) === 0)
      : all.filter((other) => depthOf(other) === depthOf(item) && parentOf(other, all) === parent);
  const target = siblings[Number.parseInt(select.value, 10) - 1];
  if (target === undefined || target === item) {
    return;
  }

  const block = [item, ...childrenOf(item, all)];
  if (all.indexOf(item) > all.indexOf(target)) {
    target.before(...block);
  } else {
    (childrenOf(target, all).at(-1) ?? target).after(...block);
  }

  changed();
  refresh();
  item.querySelector<HTMLSelectElement>("[data-np-menu-order]")?.focus();
  speak(__("Menus.MenuOrderUpdated"));
}

// ───────── 标脏、标题、取消 ─────────

function changed(): void {
  editorForm()?.setAttribute("data-np-dirty", "");
}

/** 记下条上标题的初始值（「取消」时还原）。 */
function remember(item: HTMLElement): void {
  const title = item.querySelector<HTMLElement>("[data-np-menu-title]");
  if (title !== null && title.dataset["npInitial"] === undefined) {
    title.dataset["npInitial"] = title.textContent ?? "";
  }
}

function syncTitle(input: HTMLInputElement): void {
  const title = input
    .closest("li[data-np-menu-item]")
    ?.querySelector<HTMLElement>("[data-np-menu-title]");
  if (title === undefined || title === null) {
    return;
  }

  const value = input.value;
  title.textContent = value.length > 0 ? value : __("Menus.NoLabel");
  title.classList.toggle("is-empty", value.length === 0);
}

function onCancel(event: Event): void {
  const item = closestFrom<HTMLLIElement>(event.target, "li[data-np-menu-item]");
  const title = item?.querySelector<HTMLElement>("[data-np-menu-title]");
  if (title === undefined || title === null) {
    return;
  }

  title.textContent = title.dataset["npInitial"] ?? title.textContent;
  title.classList.remove("is-empty");
  refresh();
}

// ───────── 移除（removeMenuItem） ─────────

/** 移除一项：条变红，高度与不透明度 350ms 收到 0 后删掉；子项升一级留在原处。 */
export async function remove(item: HTMLLIElement): Promise<void> {
  const children = childrenOf(item);
  item.classList.add("is-deleting");
  if (!reducedMotion() && typeof item.animate === "function") {
    const height = `${String(item.offsetHeight)}px`;
    try {
      await item.animate(
        [
          { height, opacity: 1, overflow: "hidden" },
          { height: "0px", opacity: 0, overflow: "hidden" },
        ],
        {
          duration: REMOVE_MS,
          easing: SWING,
          fill: "forwards",
        },
      ).finished;
    } catch {
      // 被取消也照样删
    }
  }

  item.remove();
  shift(children, -1);
  changed();
  refresh();
  speak(__("Menus.MenuItemRemoved"));
}

// ───────── 批量选择 ─────────

function setBulk(on: boolean): void {
  for (const input of document.querySelectorAll<HTMLInputElement>("[data-np-menu-bulk-switch]")) {
    input.checked = on;
  }

  list()?.classList.toggle("is-bulk", on);
  for (const wrap of document.querySelectorAll<HTMLElement>("[data-np-menu-bulk]")) {
    wrap.classList.toggle("is-bulk", on);
  }

  for (const check of document.querySelectorAll<HTMLInputElement>("[data-np-menu-check]")) {
    check.disabled = !on;
    if (!on) {
      check.checked = false;
    }
  }

  const pending = document.querySelector<HTMLElement>("[data-np-menu-pending]");
  if (pending !== null) {
    pending.hidden = !on;
    pending.querySelector("ul")?.replaceChildren();
  }

  syncBulkRemove();
}

function syncBulkRemove(): void {
  const any = document.querySelector("[data-np-menu-check]:checked") !== null;
  const button = document.querySelector<HTMLElement>("[data-np-menu-bulk-remove]");
  if (button !== null) {
    button.hidden = !any;
  }
}

/** 下面那串「选择要删除的菜单项列表：名字 (类型), 名字 (类型).」。 */
function syncPending(): void {
  const host = document.querySelector<HTMLElement>("[data-np-menu-pending] ul");
  if (host === null) {
    return;
  }

  const entries: HTMLLIElement[] = [];
  for (const check of document.querySelectorAll<HTMLInputElement>("[data-np-menu-check]:checked")) {
    const item = check.closest<HTMLLIElement>("li[data-np-menu-item]");
    if (item === null) {
      continue;
    }

    const li = document.createElement("li");
    li.dataset["npMenuItem"] = keyOf(item);
    const name = document.createElement("span");
    name.className = "pg-menus__pending-name";
    name.textContent = titleOf(item);
    const type = document.createElement("span");
    type.textContent = `(${typeOf(item)})`;
    const separator = document.createElement("span");
    li.append(name, " ", type, separator);
    entries.push(li);
  }

  for (const [index, li] of entries.entries()) {
    const separator = li.lastElementChild;
    if (separator !== null) {
      separator.textContent = index === entries.length - 1 ? "." : ", ";
    }
  }

  host.replaceChildren(...entries);
}

function removeSelected(): void {
  const checked = [...document.querySelectorAll<HTMLInputElement>("[data-np-menu-check]:checked")]
    .map((check) => check.closest<HTMLLIElement>("li[data-np-menu-item]"))
    .filter((item): item is HTMLLIElement => item !== null);
  if (checked.length === 0) {
    return;
  }

  const names = checked.map((item) => sprintf(__("Menus.Item"), titleOf(item))).join(", ");
  for (const item of checked) {
    void remove(item);
  }

  setBulk(false);
  speak(sprintf(__("Menus.DeletedMenuItem"), names));
}

// ───────── 添加至菜单（addItemToMenu） ─────────

async function add(form: HTMLFormElement): Promise<void> {
  const kind = form.dataset["npMenuAdd"] ?? "";
  // 用 getAttribute：表单里有 name="id" 的控件时 form.id 是那个控件
  const formId = form.getAttribute("id") ?? "";
  const button = document.querySelector<HTMLButtonElement>(`button[form="${CSS.escape(formId)}"]`);
  const row = button?.closest(".pg-menus__controls-row") ?? null;
  const target = list();
  const endpoint =
    document.querySelector<HTMLElement>("[data-np-menu-page]")?.dataset["npMenuPage"];
  if (target === null || endpoint === undefined) {
    form.submit();
    return;
  }

  const boxes = [
    ...document.querySelectorAll<HTMLInputElement>(
      `input[name="target"][form="${CSS.escape(formId)}"]:checked`,
    ),
  ];
  if (kind !== "url" && boxes.length === 0) {
    return;
  }

  const custom = document.querySelector<HTMLElement>("[data-np-menu-custom]");
  const urlInput = document.querySelector<HTMLInputElement>(
    `input[name="url"][form="${CSS.escape(formId)}"]`,
  );
  const labelInput = document.querySelector<HTMLInputElement>(
    `input[name="label"][form="${CSS.escape(formId)}"]`,
  );
  if (kind === "url" && urlInput !== null && !validUrl(urlInput, custom)) {
    return;
  }

  const spinner = row?.querySelector<HTMLElement>("[data-np-menu-spinner]") ?? null;
  if (spinner !== null) {
    spinner.hidden = false;
  }

  const data = new FormData(form);
  data.set("kind", kind);
  data.set("start", String(nextKey()));
  try {
    const response = await apiFetch(endpoint, {
      method: "POST",
      body: data,
      headers: { Accept: "text/html" },
    });
    const text = await response.text();
    if (!response.ok) {
      throw new Error(
        text.length > 0 && text.length < 200 ? text : __("Menus.CouldNotAddPleaseTryAgainLater"),
      );
    }

    const template = document.createElement("template");
    template.innerHTML = text;
    const added = [...template.content.children].filter(
      (element): element is HTMLLIElement =>
        element instanceof HTMLLIElement && element.matches("li[data-np-menu-item]"),
    );
    target.append(...added);
    const bulk = target.classList.contains("is-bulk");
    for (const item of added) {
      remember(item);
      // 批量选择开着时，新项的复选框也能勾
      const check = item.querySelector<HTMLInputElement>("[data-np-menu-check]");
      if (check !== null) {
        check.disabled = !bulk;
      }

      for (const combo of item.querySelectorAll<HTMLElement>("[data-np-menu-combo]")) {
        combo.hidden = false;
      }

      item.hidden = true;
      void fadeIn(item, ADD_FADE_MS);
    }

    for (const box of boxes) {
      box.checked = false;
    }

    const all = row?.querySelector<HTMLInputElement>("[data-np-menu-select-all] input");
    if (all !== null && all !== undefined) {
      all.checked = false;
    }

    if (kind === "url") {
      if (labelInput !== null) {
        labelInput.value = "";
      }

      if (urlInput !== null) {
        urlInput.value = "";
      }
    }

    changed();
    refresh();
    speak(__("Menus.MenuItemAdded"));
  } catch (error) {
    toast({
      tone: "error",
      text: error instanceof Error ? error.message : __("Menus.CouldNotAddPleaseTryAgainLater"),
    });
  } finally {
    if (spinner !== null) {
      spinner.hidden = true;
    }
  }
}

/** 刚加进来的项用 n1、n2……编号，接着现有的最大号往下。 */
function nextKey(): number {
  let max = 0;
  for (const item of items()) {
    const match = /^n(\d+)$/.exec(keyOf(item));
    if (match?.[1] !== undefined) {
      max = Math.max(max, Number.parseInt(match[1], 10));
    }
  }

  return max + 1;
}

/** 自定义链接的网址（空的是 NetPress 的分组标题，放行）。不对就标红、提示并播报（assertive）。 */
function validUrl(input: HTMLInputElement, custom: HTMLElement | null): boolean {
  const value = input.value.trim();
  const ok = value.length === 0 || URL_PATTERN.test(value);
  custom?.classList.toggle("is-invalid", !ok);
  const error = document.getElementById("np-menu-url-error");
  if (error !== null) {
    error.hidden = ok;
  }

  if (ok) {
    input.removeAttribute("aria-invalid");
  } else {
    input.setAttribute("aria-invalid", "true");
    speak(error?.textContent ?? __("Menus.PleaseProvideAValidLink"), "assertive");
  }

  return ok;
}

// ───────── 面板里的即时搜索（updateQuickSearchResults） ─────────

async function search(form: HTMLFormElement, announce: boolean, text?: string): Promise<void> {
  const listId = form.dataset["npMenuFind"] ?? "";
  const host = document.getElementById(listId);
  if (host === null) {
    return;
  }

  const spinner = form.querySelector<HTMLElement>("[data-np-menu-spinner]");
  if (spinner !== null) {
    spinner.hidden = false;
  }

  const query = new URLSearchParams();
  const box = form.querySelector<HTMLInputElement>("input[type=search]");
  for (const [name, value] of new FormData(form)) {
    if (typeof value === "string") {
      query.append(name, text !== undefined && name === box?.name ? text : value);
    }
  }

  const url = new URL(form.action, location.href);
  url.search = query.toString();
  try {
    const response = await fetch(url, {
      credentials: "same-origin",
      headers: { Accept: "text/html" },
    });
    const doc = new DOMParser().parseFromString(await response.text(), "text/html");
    const fresh = doc.getElementById(listId);
    if (fresh === null) {
      return;
    }

    host.replaceChildren(...[...fresh.childNodes].map((node) => document.importNode(node, true)));
    const all = host.parentElement?.querySelector<HTMLInputElement>(
      "[data-np-menu-select-all] input",
    );
    if (all !== null && all !== undefined) {
      all.checked = false;
    }

    if (announce) {
      const count = host.querySelectorAll("input[type=checkbox]").length;
      speak(
        count === 0
          ? __("CommandPalette.NoResultsFound")
          : sprintf(__("Menus.FoundSearchResults"), String(count)),
        "assertive",
      );
    }
  } catch {
    // 网络不通：留着原来的结果
  } finally {
    if (spinner !== null) {
      spinner.hidden = true;
    }
  }
}

function queueSearch(input: HTMLInputElement): void {
  const form = input.form;
  if (form === null) {
    return;
  }

  window.clearTimeout(searchTimer);
  searchTimer = window.setTimeout(() => {
    const value = input.value;
    if (value === lastSearch) {
      return;
    }

    lastSearch = value;
    if (value.length <= 1) {
      // 1 个字以下：还原成不带搜索的列表
      void search(form, false, "").then(() => {
        speak(__("Menus.SearchResultsCleared"));
      });
      return;
    }

    void search(form, true);
  }, SEARCH_DELAY);
}

// ───────── 显示选项：显示高级菜单属性（columns.checked / unchecked） ─────────

/** 开关一项高级属性：改「保存菜单」表单上的 data-np-menu-hidden（CSS 按它藏 .pg-menus__field--{列}），再存下来。 */
export function toggleColumn(input: HTMLInputElement): void {
  const form = editorForm();
  if (form !== null) {
    const hidden = new Set(
      (form.dataset["npMenuHidden"] ?? "").split(" ").filter((name) => name.length > 0),
    );
    if (input.checked) {
      hidden.delete(input.value);
    } else {
      hidden.add(input.value);
    }

    form.dataset["npMenuHidden"] = [...hidden].join(" ");
  }

  saveColumns(input.closest<HTMLElement>("[data-np-menu-screen]"));
}

/** 存显示选项（ScreenOptionsEndpoints，ajax=1 回 204）；存上了播报一句，存不上只影响下次打开，不打扰。 */
function saveColumns(group: HTMLElement | null): void {
  const url = group?.dataset["npScreenSave"];
  if (group === null || url === undefined) {
    return;
  }

  const data = new FormData();
  data.append("list", group.dataset["npMenuScreen"] ?? "menus");
  data.append("ajax", "1");
  for (const each of group.querySelectorAll<HTMLInputElement>("[data-np-menu-column]")) {
    data.append("columns", each.value);
    if (each.checked) {
      data.append("show", each.value);
    }
  }

  const token = document.querySelector<HTMLInputElement>(
    "input[name='__RequestVerificationToken']",
  )?.value;
  if (token !== undefined) {
    data.append("__RequestVerificationToken", token);
  }

  void fetch(url, { method: "POST", body: data, credentials: "same-origin", keepalive: true })
    .then((response) => {
      if (response.ok) {
        speak(__("Columns.ScreenOptionsUpdated"));
      }
    })
    .catch(() => {
      // 存不上只影响下次打开
    });
}

// ───────── 管理位置（initManageLocations） ─────────

/** 位置下拉：选的是原来挂着的菜单（option[data-np-orig]）才显示「编辑」链接，否则藏起来。 */
export function syncAssign(select: HTMLSelectElement): void {
  const edit = document.querySelector<HTMLElement>(
    `[data-np-menu-assign-edit="${CSS.escape(select.id)}"]`,
  );
  if (edit === null) {
    return;
  }

  edit.hidden = select.selectedOptions[0]?.hasAttribute("data-np-orig") !== true;
}

// ───────── 事件 ─────────

function onClickCapture(event: MouseEvent): void {
  // 拖完松手时落在箭头上的那一下点击不算
  if (swallowClick) {
    swallowClick = false;
    event.preventDefault();
    event.stopPropagation();
  }
}

function onClick(event: MouseEvent): void {
  if (event.defaultPrevented || editorForm() === null) {
    return;
  }

  const moveButton = closestFrom<HTMLButtonElement>(event.target, "[data-np-menu-move]");
  const item = moveButton?.closest<HTMLLIElement>("li[data-np-menu-item]");
  if (moveButton !== null && item !== null && item !== undefined) {
    event.preventDefault();
    moveAndAnnounce(item, moveButton.dataset["npMenuMove"] as Direction);
    return;
  }

  const removeButton = closestFrom<HTMLButtonElement>(event.target, "[data-np-menu-remove]");
  const removed = removeButton?.closest<HTMLLIElement>("li[data-np-menu-item]");
  if (removeButton !== null && removed !== null && removed !== undefined) {
    event.preventDefault();
    void remove(removed);
    return;
  }

  if (closestFrom(event.target, "[data-np-menu-bulk-remove]") !== null) {
    event.preventDefault();
    removeSelected();
    return;
  }

  // 「删除菜单」已确认（lists.ts 在捕获阶段问过）：不再提醒未保存（WordPress 把 onbeforeunload 置空）
  if (closestFrom(event.target, "[data-np-menu-delete]") !== null) {
    editorForm()?.removeAttribute("data-np-dirty");
  }
}

function onInput(event: Event): void {
  const target = event.target;
  if (!(target instanceof HTMLInputElement)) {
    return;
  }

  if (target.matches("[data-np-menu-label]")) {
    syncTitle(target);
    return;
  }

  if (target.type === "search" && target.form?.matches("[data-np-menu-find]") === true) {
    queueSearch(target);
    return;
  }

  if (target.id === "np-menu-name") {
    window.clearTimeout(nameTimer);
    nameTimer = window.setTimeout(() => {
      target
        .closest(".pg-menus__head")
        ?.classList.toggle("is-invalid", target.value.trim().length === 0);
    }, NAME_DELAY);
    return;
  }

  if (target.form?.getAttribute("id") === "np-menu-add-url") {
    // 改了就撤掉网址的错误提示（nav-menu.js 的 keypress）
    const custom = document.querySelector<HTMLElement>("[data-np-menu-custom]");
    custom?.classList.remove("is-invalid");
    document.getElementById("np-menu-url")?.removeAttribute("aria-invalid");
    const error = document.getElementById("np-menu-url-error");
    if (error !== null) {
      error.hidden = true;
    }
  }
}

function onChange(event: Event): void {
  const target = event.target;
  if (target instanceof HTMLSelectElement && target.matches("[data-np-menu-assign]")) {
    syncAssign(target);
    return;
  }

  if (target instanceof HTMLInputElement && target.matches("[data-np-menu-column]")) {
    toggleColumn(target);
    return;
  }

  if (target instanceof HTMLSelectElement) {
    if (target.matches("[data-np-menu-parent]")) {
      changeParent(target);
    } else if (target.matches("[data-np-menu-order]")) {
      changeOrder(target);
    } else if (target.form?.matches("[data-np-menu-find]") === true) {
      lastSearch = "";
      void search(target.form, false);
    }

    return;
  }

  if (!(target instanceof HTMLInputElement) || target.type !== "checkbox") {
    return;
  }

  if (target.matches("[data-np-menu-bulk-switch]")) {
    setBulk(target.checked);
    return;
  }

  if (target.matches("[data-np-menu-check]")) {
    syncPending();
    syncBulkRemove();
    return;
  }

  const selectAll = target.closest<HTMLElement>("[data-np-menu-select-all]");
  if (selectAll !== null) {
    const host = document.getElementById(selectAll.dataset["npMenuSelectAll"] ?? "");
    const boxes = [...(host?.querySelectorAll<HTMLInputElement>("input[type=checkbox]") ?? [])];
    const allChecked = boxes.length > 0 && boxes.every((box) => box.checked);
    if (target.checked) {
      for (const box of boxes) {
        box.checked = true;
      }
    } else if (allChecked) {
      for (const box of boxes) {
        box.checked = false;
      }
    }

    return;
  }

  // 面板里勾一项：全勾上了「全选」也勾上，否则取消
  const listHost = target.closest<HTMLElement>(".pg-menus__list");
  if (listHost !== null) {
    const all = document.querySelector<HTMLInputElement>(
      `[data-np-menu-select-all="${CSS.escape(listHost.id)}"] input`,
    );
    if (all !== null) {
      const boxes = [...listHost.querySelectorAll<HTMLInputElement>("input[type=checkbox]")];
      all.checked = boxes.length > 0 && boxes.every((box) => box.checked);
    }
  }
}

function onSubmit(event: SubmitEvent): void {
  const form = event.target;
  if (!(form instanceof HTMLFormElement) || editorForm() === null) {
    return;
  }

  if (form.matches("[data-np-menu-add]")) {
    event.preventDefault();
    void add(form);
    return;
  }

  if (form.matches("[data-np-menu-find]")) {
    event.preventDefault();
    window.clearTimeout(searchTimer);
    lastSearch = form.querySelector<HTMLInputElement>("input[type=search]")?.value ?? "";
    void search(form, true);
    return;
  }

  if (form.matches("[data-np-menu-editor]")) {
    const name = form.querySelector<HTMLInputElement>("#np-menu-name");
    if (name !== null && name.value.trim().length === 0) {
      event.preventDefault();
      name.closest(".pg-menus__head")?.classList.add("is-invalid");
      name.focus();
    }
  }
}

function onKeyDown(event: KeyboardEvent): void {
  const direction = ARROWS[event.key];
  if (
    direction === undefined ||
    event.altKey ||
    event.ctrlKey ||
    event.metaKey ||
    event.shiftKey ||
    event.isComposing
  ) {
    return;
  }

  const edit = closestFrom<HTMLElement>(event.target, "[data-np-menu-edit]");
  const item = edit?.closest<HTMLLIElement>("li[data-np-menu-item]");
  if (edit === null || item === null || item === undefined || items().length <= 1) {
    return;
  }

  event.preventDefault();
  moveAndAnnounce(item, direction);
}

/** 吸底的操作条挡住了刚聚焦的控件：往上滚到露出来（WordPress nav-menus 的 focus 处理，宽 ≥ 783 才吸底）。 */
function onFocusIn(event: FocusEvent): void {
  const target = event.target;
  const form = editorForm();
  if (
    !(target instanceof HTMLElement) ||
    form === null ||
    !form.contains(target) ||
    window.innerWidth < 783
  ) {
    return;
  }

  const foot = form.querySelector<HTMLElement>(".pg-menus__foot");
  if (foot === null || foot.contains(target)) {
    return;
  }

  const rect = target.getBoundingClientRect();
  const covered = foot.offsetHeight + 20;
  const gap = window.innerHeight - rect.bottom;
  if (gap < covered && rect.bottom > 0) {
    window.scrollBy(0, covered - Math.max(gap, 0));
  }
}

// ───────── 拖动（jQuery UI sortable + nav-menu.js 的 initSortables） ─────────

interface Drag {
  item: HTMLLIElement;
  pointerId: number;
  startX: number;
  startY: number;
  grabX: number;
  grabY: number;
  started: boolean;
  transport: HTMLUListElement | null;
  placeholder: HTMLLIElement | null;
  originalDepth: number;
  currentDepth: number;
  minDepth: number;
  maxDepth: number;
  previousBottom: number;
  nextThreshold: number;
  next: HTMLLIElement | null;
  helperHeight: number;
  lastY: number;
}

function onPointerDown(event: PointerEvent): void {
  if (event.button !== 0 || event.pointerType === "touch" || drag !== null) {
    return;
  }

  const handle = closestFrom<HTMLElement>(event.target, "[data-np-menu-handle]");
  // jQuery UI sortable 的 cancel：在输入框、按钮、下拉上按下不开始拖
  if (
    handle === null ||
    closestFrom(event.target, "input, textarea, button, select, option") !== null
  ) {
    return;
  }

  const item = handle.closest<HTMLLIElement>("li[data-np-menu-item]");
  if (item === null || editorForm() === null) {
    return;
  }

  const rect = item.getBoundingClientRect();
  drag = {
    item,
    pointerId: event.pointerId,
    startX: event.clientX,
    startY: event.clientY,
    grabX: event.clientX - rect.left,
    grabY: event.clientY - rect.top,
    started: false,
    transport: null,
    placeholder: null,
    originalDepth: depthOf(item),
    currentDepth: depthOf(item),
    minDepth: 0,
    maxDepth: 0,
    previousBottom: 0,
    nextThreshold: 0,
    next: null,
    helperHeight: 0,
    lastY: event.clientY,
  };
  document.addEventListener("pointermove", onPointerMove);
  document.addEventListener("pointerup", onPointerUp);
  document.addEventListener("pointercancel", onPointerUp);
}

function begin(state: Drag): void {
  const { item } = state;
  const all = items();
  const children = childrenOf(item, all);
  const handle = item.querySelector<HTMLElement>("[data-np-menu-handle]");
  const width = item.getBoundingClientRect().width;
  // 子项装进这一项里的「运输」列表，跟着走
  const transport = document.createElement("ul");
  transport.className = "pg-menus__transport";
  transport.append(...children);
  item.append(transport);
  state.transport = transport;

  let maxChildDepth = state.originalDepth;
  for (const child of children) {
    maxChildDepth = Math.max(maxChildDepth, depthOf(child));
  }

  const placeholder = document.createElement("li");
  placeholder.className = "pg-menus__placeholder";
  placeholder.setAttribute("aria-hidden", "true");
  state.helperHeight = item.offsetHeight;
  placeholder.style.setProperty("height", `${String(Math.max(state.helperHeight - 2, 0))}px`);
  const handleWidth = handle?.offsetWidth ?? 0;
  placeholder.style.setProperty(
    "width",
    `${String(Math.max(handleWidth + (maxChildDepth - state.originalDepth) * DEPTH_PX - 2, 0))}px`,
  );
  setPlaceholderDepth(placeholder, state.originalDepth);
  item.after(placeholder);
  state.placeholder = placeholder;

  item.classList.add("is-dragging");
  item.style.setProperty("width", `${String(width)}px`);
  document.documentElement.classList.add("np-menu-dragging");
  state.started = true;
  position(state, state.startX, state.startY);
  updateShared(state);
}

function setPlaceholderDepth(placeholder: HTMLElement, depth: number): void {
  placeholder.style.setProperty("margin-left", `${String(depth * DEPTH_PX)}px`);
  placeholder.dataset["depth"] = String(depth);
}

function position(state: Drag, x: number, y: number): void {
  state.item.style.setProperty("left", `${String(x - state.grabX)}px`);
  state.item.style.setProperty("top", `${String(y - state.grabY)}px`);
}

/** 占位前后的项与深度范围（nav-menu.js 的 updateSharedVars）。 */
function updateShared(state: Drag): void {
  const placeholder = state.placeholder;
  if (placeholder === null) {
    return;
  }

  const previous = sibling(placeholder, "previous");
  const next = sibling(placeholder, "next");
  state.next = next;
  // 页面坐标（自动滚动时不变）
  state.previousBottom =
    previous === null ? 0 : previous.getBoundingClientRect().bottom + window.scrollY;
  state.nextThreshold =
    next === null
      ? 0
      : next.getBoundingClientRect().top + window.scrollY + next.getBoundingClientRect().height / 3;
  state.minDepth = next === null ? 0 : depthOf(next);
  state.maxDepth = previous === null ? 0 : Math.min(depthOf(previous) + 1, MAX_DEPTH);
}

function sibling(from: Element, direction: "previous" | "next"): HTMLLIElement | null {
  let node = direction === "previous" ? from.previousElementSibling : from.nextElementSibling;
  while (
    node !== null &&
    (!(node instanceof HTMLLIElement) ||
      !node.matches("li[data-np-menu-item]") ||
      node.classList.contains("is-dragging"))
  ) {
    node = direction === "previous" ? node.previousElementSibling : node.nextElementSibling;
  }

  return node instanceof HTMLLIElement ? node : null;
}

function onPointerMove(event: PointerEvent): void {
  const state = drag;
  if (state === null || event.pointerId !== state.pointerId) {
    return;
  }

  if (!state.started) {
    // jQuery UI mouse 的 distance：挪动 1px 以上才算开始拖
    if (Math.abs(event.clientX - state.startX) < 2 && Math.abs(event.clientY - state.startY) < 2) {
      return;
    }

    begin(state);
  }

  event.preventDefault();
  position(state, event.clientX, event.clientY);
  rearrange(state, event.clientX, event.clientY);
  sort(state);
  // 靠近视口上下边缘时滚动（jQuery UI 的 scrollSensitivity / scrollSpeed：20 / 20）
  if (event.clientY < 20) {
    window.scrollBy(0, -20);
  } else if (window.innerHeight - event.clientY < 20) {
    window.scrollBy(0, 20);
  }

  state.lastY = event.clientY;
}

/** 指针落在某一项上：往下拖过它的下半截时占位挪到它后面，往上拖过上半截时挪到它前面（jQuery UI 的 intersect）。 */
function rearrange(state: Drag, x: number, y: number): void {
  const placeholder = state.placeholder;
  if (placeholder === null) {
    return;
  }

  const direction = y > state.lastY ? "down" : y < state.lastY ? "up" : null;
  if (direction === null) {
    return;
  }

  for (const other of items().reverse()) {
    const rect = other.getBoundingClientRect();
    if (y < rect.top || y > rect.bottom || x < rect.left || x > rect.right) {
      continue;
    }

    const lowerHalf = y > rect.top + rect.height / 2;
    if (direction === "down" && lowerHalf && placeholder.previousElementSibling !== other) {
      other.after(placeholder);
      updateShared(state);
    } else if (direction === "up" && !lowerHalf && placeholder.nextElementSibling !== other) {
      other.before(placeholder);
      updateShared(state);
    }

    break;
  }
}

/** nav-menu.js 的 sort：按拖动条的左边缘定深度；盖住后一项三分之一时占位往下挪。 */
function sort(state: Drag): void {
  const placeholder = state.placeholder;
  const host = list();
  if (placeholder === null || host === null) {
    return;
  }

  const helper = state.item.getBoundingClientRect();
  const top = helper.top + window.scrollY;
  const edge = host.getBoundingClientRect().left;
  let depth = Math.floor((helper.left - edge) / DEPTH_PX);
  if (depth > state.maxDepth || top < state.previousBottom) {
    depth = state.maxDepth;
  } else if (depth < state.minDepth) {
    depth = state.minDepth;
  }

  if (depth !== state.currentDepth) {
    state.currentDepth = depth;
    setPlaceholderDepth(placeholder, depth);
  }

  if (
    state.next !== null &&
    state.nextThreshold > 0 &&
    top + state.helperHeight > state.nextThreshold
  ) {
    state.next.after(placeholder);
    updateShared(state);
  }
}

function onPointerUp(event: PointerEvent): void {
  const state = drag;
  if (state === null || event.pointerId !== state.pointerId) {
    return;
  }

  drag = null;
  document.removeEventListener("pointermove", onPointerMove);
  document.removeEventListener("pointerup", onPointerUp);
  document.removeEventListener("pointercancel", onPointerUp);
  if (!state.started) {
    return;
  }

  // 松手：落到占位处，不回弹（WordPress 的 sortable 没开 revert）
  swallowClick = event.type === "pointerup";
  window.setTimeout(() => {
    swallowClick = false;
  }, 0);
  const { item, transport, placeholder } = state;
  const children = transport === null ? [] : ([...transport.children] as HTMLLIElement[]);
  placeholder?.before(item);
  placeholder?.remove();
  item.after(...children);
  transport?.remove();
  item.classList.remove("is-dragging");
  for (const property of ["width", "left", "top"]) {
    item.style.removeProperty(property);
  }

  if (item.getAttribute("style") === "") {
    item.removeAttribute("style");
  }

  document.documentElement.classList.remove("np-menu-dragging");
  const change = state.currentDepth - state.originalDepth;
  setDepth(item, state.currentDepth);
  shift(children, change);
  changed();
  refresh();
}

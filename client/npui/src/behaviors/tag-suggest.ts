// 标签联想（WordPress tags-suggest.js，jQuery UI autocomplete）：挂在 [data-np-tag-suggest="<分类法>"] 的文本框 / 多行框上。
// - 最后一段（按 , ， 、 分开）至少 2 个字，停 300ms 去问 GET /admin/_actions/tag-search?taxonomy=&q=，在框下方 2px 弹一张列表（role=listbox）；
//   同一段再问直接用上次的结果。读屏播报「找到 N 结果。使用上下箭头键导航。」/「未找到结果。」。
// - ↑ / ↓ 移动当前项（aria-activedescendant），回车或点一项：把最后一段换成它，后面补「、 」（WordPress 中文的标签分隔符）；
//   回车选中时如果框在「标签」框里（[data-np-tags] 的 [data-np-tags-input]），顺手点「添加」；Tab 选中时播报「已选取标签项目。」并留在框里。
// - Esc 收起列表；失焦收起；重新聚焦时最后一段不空就再问一次。

import { __, _x, sprintf } from "@netpress/i18n";

import { speak } from "./speak";
import { make } from "./util";

const DELAY = 300;
const MIN_CHARS = 2;
const SEARCH_URL = "/admin/_actions/tag-search";

interface State {
  menu: HTMLUListElement;
  items: string[];
  active: number;
  timer: number | undefined;
  last: string | null;
  cache: string[];
  controller: AbortController | null;
}

const states = new WeakMap<HTMLElement, State>();
let installed = false;
let sequence = 0;

/** 装上（幂等；全靠事件委托）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("input", onInput);
  document.addEventListener("keydown", onKeyDown, true);
  document.addEventListener("focusin", onFocus);
  document.addEventListener("focusout", onBlur);
}

type Field = HTMLInputElement | HTMLTextAreaElement;

function fieldOf(target: EventTarget | null): Field | null {
  return (target instanceof HTMLInputElement || target instanceof HTMLTextAreaElement) &&
    target.dataset["npTagSuggest"] !== undefined
    ? target
    : null;
}

/** 按 , ， 、 分开的最后一段。 */
export function lastPiece(value: string): string {
  const parts = value.split(/[,，、]/); // i18n: ignore 兼容中英文标签分隔符的解析规则
  return (parts[parts.length - 1] ?? "").trim();
}

/** 把最后一段换成选中的名字，后面补当前语言的标签分隔符与空格。 */
export function replaceLast(value: string, name: string): string {
  const match = /^(.*[,，、])?\s*[^,，、]*$/s.exec(value); // i18n: ignore 兼容中英文标签分隔符的解析规则
  const head = match?.[1] ?? "";
  // translators: 标签补全后追加的分隔符，英文使用半角逗号。
  const separator = _x("标签分隔符", "Tagsuggest.Label");
  return `${head}${head.length > 0 ? " " : ""}${name}${separator} `;
}

function stateOf(field: Field): State {
  let state = states.get(field);
  if (state === undefined) {
    const menu = make("ul", "np-scope np-suggest");
    menu.id = `np-suggest-${++sequence}`;
    menu.setAttribute("role", "listbox");
    menu.hidden = true;
    menu.addEventListener("mousedown", (event) => event.preventDefault());
    menu.addEventListener("click", (event) => {
      const item = (event.target as Element | null)?.closest<HTMLElement>("[data-index]");
      if (item !== null && item !== undefined) {
        choose(field, Number(item.dataset["index"]), "click");
      }
    });
    menu.addEventListener("mousemove", (event) => {
      const item = (event.target as Element | null)?.closest<HTMLElement>("[data-index]");
      if (item !== null && item !== undefined) {
        focusItem(field, Number(item.dataset["index"]));
      }
    });
    document.body.append(menu);
    state = {
      menu,
      items: [],
      active: -1,
      timer: undefined,
      last: null,
      cache: [],
      controller: null,
    };
    states.set(field, state);
    field.setAttribute("role", "combobox");
    field.setAttribute("aria-autocomplete", "list");
    field.setAttribute("aria-expanded", "false");
    field.setAttribute("aria-controls", menu.id);
    field.setAttribute("autocomplete", "off");
  }

  return state;
}

function onFocus(event: FocusEvent): void {
  const field = fieldOf(event.target);
  if (field === null) {
    return;
  }

  stateOf(field);
  if (lastPiece(field.value).length >= MIN_CHARS) {
    schedule(field, 0);
  }
}

function onBlur(event: FocusEvent): void {
  const field = fieldOf(event.target);
  if (field !== null) {
    close(field);
  }
}

function onInput(event: Event): void {
  const field = fieldOf(event.target);
  if (field !== null) {
    field.removeAttribute("aria-activedescendant");
    schedule(field, DELAY);
  }
}

function schedule(field: Field, delay: number): void {
  const state = stateOf(field);
  window.clearTimeout(state.timer);
  state.timer = window.setTimeout(() => void search(field), delay);
}

async function search(field: Field): Promise<void> {
  const state = stateOf(field);
  const term = lastPiece(field.value);
  if (term.length < MIN_CHARS) {
    close(field);
    return;
  }

  if (state.last === field.value) {
    show(field, state.cache);
    return;
  }

  state.controller?.abort();
  const controller = new AbortController();
  state.controller = controller;
  const taxonomy = field.dataset["npTagSuggest"] ?? "";
  try {
    const response = await fetch(
      `${SEARCH_URL}?taxonomy=${encodeURIComponent(taxonomy)}&q=${encodeURIComponent(term)}`,
      {
        credentials: "same-origin",
        headers: { Accept: "application/json" },
        signal: controller.signal,
      },
    );
    const names = response.ok ? ((await response.json()) as unknown) : [];
    state.cache = Array.isArray(names)
      ? names.filter((n): n is string => typeof n === "string")
      : [];
    state.last = field.value;
    if (document.activeElement === field) {
      show(field, state.cache);
    }
  } catch {
    // 取消或断网：不弹
  }
}

function show(field: Field, names: string[]): void {
  const state = stateOf(field);
  state.items = names;
  state.active = -1;
  if (names.length === 0) {
    close(field);
    speak(__("CommandPalette.NoResultsFound"));
    return;
  }

  state.menu.replaceChildren(
    ...names.map((name, index) => {
      const li = make("li", "np-suggest__item", name);
      li.id = `${state.menu.id}-${index}`;
      li.setAttribute("role", "option");
      li.dataset["index"] = String(index);
      return li;
    }),
  );
  // 照 jQuery UI：my "left top+2" at "left bottom"，宽度不小于输入框
  const rect = field.getBoundingClientRect();
  state.menu.style.left = `${Math.round(rect.left + window.scrollX)}px`;
  state.menu.style.top = `${Math.round(rect.bottom + window.scrollY + 2)}px`;
  state.menu.style.minWidth = `${Math.round(rect.width)}px`;
  state.menu.hidden = false;
  field.setAttribute("aria-expanded", "true");
  speak(sprintf(__("Tagsuggest.ResultsFoundUseTheUpAndDownArrowKeysTo"), names.length));
}

function close(field: Field): void {
  const state = states.get(field);
  if (state === undefined) {
    return;
  }

  window.clearTimeout(state.timer);
  state.menu.hidden = true;
  state.active = -1;
  field.setAttribute("aria-expanded", "false");
  field.removeAttribute("aria-activedescendant");
}

function focusItem(field: Field, index: number): void {
  const state = stateOf(field);
  state.active = index;
  for (const item of state.menu.children) {
    const on = item instanceof HTMLElement && Number(item.dataset["index"]) === index;
    item.classList.toggle("is-active", on);
    item.setAttribute("aria-selected", on ? "true" : "false");
  }

  if (index >= 0) {
    field.setAttribute("aria-activedescendant", `${state.menu.id}-${index}`);
  } else {
    field.removeAttribute("aria-activedescendant");
  }
}

function choose(field: Field, index: number, how: "enter" | "tab" | "click"): void {
  const state = stateOf(field);
  const name = state.items[index];
  if (name === undefined) {
    return;
  }

  field.value = replaceLast(field.value, name);
  state.last = null;
  close(field);
  field.dispatchEvent(new Event("input", { bubbles: true }));
  window.clearTimeout(state.timer);
  if (how === "tab") {
    speak(__("Tagsuggest.TagSelected"), "assertive");
  }

  if (how === "enter" && field.hasAttribute("data-np-tags-input")) {
    field
      .closest("[data-np-tags]")
      ?.querySelector<HTMLButtonElement>("[data-np-tags-add]")
      ?.click();
  }

  field.focus();
}

function onKeyDown(event: KeyboardEvent): void {
  const field = fieldOf(event.target);
  if (field === null || event.isComposing) {
    return;
  }

  const state = states.get(field);
  const open = state !== undefined && !state.menu.hidden;
  switch (event.key) {
    case "ArrowDown":
    case "ArrowUp":
      if (!open) {
        if (
          state !== undefined &&
          state.items.length > 0 &&
          lastPiece(field.value).length >= MIN_CHARS
        ) {
          event.preventDefault();
          show(field, state.items);
        }

        return;
      }

      event.preventDefault();
      {
        const count = state.items.length;
        const step = event.key === "ArrowDown" ? 1 : -1;
        const next =
          state.active < 0 ? (step > 0 ? 0 : count - 1) : (state.active + step + count) % count;
        focusItem(field, next);
      }

      return;
    case "Enter":
      if (open && state.active >= 0) {
        event.preventDefault();
        event.stopPropagation();
        choose(field, state.active, "enter");
      }

      return;
    case "Tab":
      if (open && state.active >= 0) {
        event.preventDefault();
        choose(field, state.active, "tab");
      }

      return;
    case "Escape":
      if (open) {
        event.preventDefault();
        close(field);
      }

      return;
    default:
  }
}

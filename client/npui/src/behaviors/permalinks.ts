// 设置 → 固定链接（照 WordPress common.js 里 permalinkStructure 那一段）。挂载：form[data-np-permalinks]。
// - 选常用结构的单选（[data-np-permalink-choice]）：自定义框 #permalink_structure 填成它的值，标签按钮的状态跟着变；
// - 点或输入自定义框：选中「自定义结构」#custom_selection；
// - 「可用标签」按钮（[data-np-permalink-tag]）：已在结构里的按下去（aria-pressed、aria-label 换成 data-used），点它把「标签/」移出；
//   没在的插到光标处（输入框没聚焦过就插到末尾），前后不是斜杠就补上，并选中「自定义结构」；改动写进 #custom_selection_updated 播报。

import { closestFrom } from "./util";

let installed = false;

/** 输入框是否聚焦过（WordPress：没聚焦过时插到末尾）。 */
const focused = new WeakSet<HTMLInputElement>();

/** 装上（幂等；按钮初始状态每次换页后重算）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("change", onChange);
    document.addEventListener("click", onClick);
    document.addEventListener("input", onInput);
    document.addEventListener("focusin", onFocus);
  }

  for (const form of document.querySelectorAll<HTMLFormElement>("form[data-np-permalinks]")) {
    syncButtons(form);
  }
}

function structureOf(form: Element): HTMLInputElement | null {
  return form.querySelector<HTMLInputElement>("#permalink_structure");
}

function selectCustom(form: Element): void {
  const custom = form.querySelector<HTMLInputElement>("#custom_selection");
  if (custom !== null) {
    custom.checked = true;
  }
}

function syncButtons(form: Element): void {
  const structure = structureOf(form);
  if (structure === null) {
    return;
  }

  for (const button of form.querySelectorAll<HTMLButtonElement>("[data-np-permalink-tag]")) {
    syncButton(button, structure.value);
  }
}

/** 按钮状态（WordPress changeStructureTagButtonState）。 */
function syncButton(button: HTMLButtonElement, value: string): void {
  const tag = button.textContent?.trim() ?? "";
  if (value.includes(tag)) {
    if (!button.classList.contains("is-active")) {
      button.dataset["label"] = button.getAttribute("aria-label") ?? "";
    }

    button.setAttribute("aria-label", button.dataset["used"] ?? "");
    button.setAttribute("aria-pressed", "true");
    button.classList.add("is-active");
  } else if (button.dataset["label"] !== undefined) {
    button.setAttribute("aria-label", button.dataset["label"]);
    button.setAttribute("aria-pressed", "false");
    button.classList.remove("is-active");
  }
}

function onChange(event: Event): void {
  const radio = event.target;
  if (!(radio instanceof HTMLInputElement) || !radio.hasAttribute("data-np-permalink-choice")) {
    return;
  }

  const form = radio.closest("form[data-np-permalinks]");
  const structure = form === null ? null : structureOf(form);
  if (form === null || structure === null) {
    return;
  }

  structure.value = radio.value;
  syncButtons(form);
}

function onInput(event: Event): void {
  const input = event.target;
  if (input instanceof HTMLInputElement && input.id === "permalink_structure") {
    const form = input.closest("form[data-np-permalinks]");
    if (form !== null) {
      selectCustom(form);
      syncButtons(form);
    }
  }
}

function onFocus(event: FocusEvent): void {
  const input = event.target;
  if (input instanceof HTMLInputElement && input.id === "permalink_structure") {
    focused.add(input);
  }
}

function onClick(event: MouseEvent): void {
  const target = event.target;
  if (target instanceof HTMLInputElement && target.id === "permalink_structure") {
    const form = target.closest("form[data-np-permalinks]");
    if (form !== null) {
      selectCustom(form);
    }

    return;
  }

  const button = closestFrom(event.target, "[data-np-permalink-tag]");
  const form = button?.closest("form[data-np-permalinks]") ?? null;
  const structure = form === null ? null : structureOf(form);
  if (!(button instanceof HTMLButtonElement) || form === null || structure === null) {
    return;
  }

  event.preventDefault();
  const announce = form.querySelector<HTMLElement>("#custom_selection_updated");
  const value = structure.value;
  let text = button.textContent?.trim() ?? "";
  const message = button.classList.contains("is-active") ? button.dataset["removed"] : button.dataset["added"];

  // 已在结构里：移出（连同后面的斜杠）
  if (value.includes(text)) {
    const next = value.replace(text + "/", "");
    structure.value = next === "/" ? "" : next;
    if (announce !== null) {
      announce.textContent = message ?? "";
    }

    syncButton(button, structure.value);
    structure.dispatchEvent(new Event("input", { bubbles: true }));
    return;
  }

  let start = structure.selectionStart ?? value.length;
  let end = structure.selectionEnd ?? value.length;
  if (!focused.has(structure) && start === 0 && end === 0) {
    start = end = value.length;
  }

  selectCustom(form);
  if (!value.slice(0, start).endsWith("/")) {
    text = "/" + text;
  }

  if (value.slice(end, end + 1) !== "/") {
    text += "/";
  }

  structure.value = value.slice(0, start) + text + value.slice(end);
  if (announce !== null) {
    announce.textContent = message ?? "";
  }

  syncButton(button, structure.value);
  if (focused.has(structure)) {
    const caret = (value.slice(0, start) + text).length;
    structure.setSelectionRange(caret, caret);
    structure.focus();
  }

  structure.dispatchEvent(new Event("input", { bubbles: true }));
}

// 内容编辑页（35 P05 / P06）的增强。挂载：form[data-np-editor]。整页是一张静态表单，没有 JS 也能保存；这里只补：
// - 自动保存：停止输入 10 秒后把整张表单 POST 到 data-np-autosave 的地址（只有已存在的内容才有这个属性），
//   回来的 JSON { savedAt } 写进 [data-np-autosave-status]；失败只在控制台记，不打扰。
//   区块编辑器挂上后在表单上标 data-np-autosave-owner="editor" 并自己只发区块树（阶段 7 第 9 周），这里就不发了；
//   切到「纯文本」模式时编辑器把标记拿掉，整表单自动保存恢复。
// - 正文模式切换：name=mode 的单选从「区块」切到「纯文本」时，纯文本框为空就用区块压成的文字填上（显示 / 隐藏由 CSS :has 处理）。
// - 永久链接行内编辑（[data-np-slug]，WordPress 式）：「编辑」把显示态 [data-np-slug-view] 换成编辑态 [data-np-slug-field]；
//   「确定」或回车把别名写回显示态的 [data-np-slug-text]（留空显示它的 data-np-slug-empty），「取消」或 Esc 还原。
//   别名输入框一直在表单里，保存时随表单提交。
// - [data-np-dialog-close]：关掉最近的 <dialog>（服务端渲染的冲突对话框「取消」）。

import { toText } from "../editor/model";
import { closestFrom } from "./util";

const FORM = "form[data-np-editor]";
const SLUG = "[data-np-slug]";
const DELAY = 10_000;

let installed = false;
let timer: number | undefined;

/** 装上编辑页行为（幂等；全靠事件委托）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("input", onInput);
  document.addEventListener("change", onChange);
  document.addEventListener("click", onClick);
  document.addEventListener("keydown", onKeyDown);
  document.addEventListener("submit", onSubmit);
}

function onInput(event: Event): void {
  const form = closestFrom(event.target, FORM) as HTMLFormElement | null;
  if (form === null || !form.hasAttribute("data-np-autosave")) {
    return;
  }

  // 区块编辑器挂上后自己管自动保存（只发区块树与标题、摘要），这里的整表单自动保存让位
  if (form.dataset["npAutosaveOwner"] === "editor") {
    return;
  }

  window.clearTimeout(timer);
  timer = window.setTimeout(() => void autosave(form), DELAY);
}

function onSubmit(event: SubmitEvent): void {
  if (closestFrom(event.target, FORM) !== null) {
    window.clearTimeout(timer);
  }
}

async function autosave(form: HTMLFormElement): Promise<void> {
  const url = form.getAttribute("data-np-autosave");
  if (url === null || url.length === 0) {
    return;
  }

  try {
    const response = await fetch(url, {
      method: "POST",
      body: new FormData(form),
      headers: { Accept: "application/json" },
      credentials: "same-origin",
    });
    if (!response.ok) {
      console.warn("自动保存失败", response.status);
      return;
    }

    const result = (await response.json()) as { savedAt?: string };
    const status = form.querySelector<HTMLElement>("[data-np-autosave-status]");
    if (status !== null && typeof result.savedAt === "string") {
      status.textContent = `已自动保存 ${result.savedAt}`;
      status.hidden = false;
    }
  } catch (error) {
    console.warn("自动保存失败", error);
  }
}

function onChange(event: Event): void {
  const target = event.target;
  if (
    !(target instanceof HTMLInputElement) ||
    target.name !== "mode" ||
    target.value !== "text" ||
    !target.checked
  ) {
    return;
  }

  const form = closestFrom(target, FORM) as HTMLFormElement | null;
  if (form === null) {
    return;
  }

  const text = form.querySelector<HTMLTextAreaElement>("textarea[name='text']");
  const body = form.querySelector<HTMLTextAreaElement>("textarea[name='body']");
  if (
    text !== null &&
    body !== null &&
    text.value.trim().length === 0 &&
    body.value.trim().length > 0
  ) {
    text.value = toText(body.value);
  }

  text?.focus();
}

function onClick(event: MouseEvent): void {
  const slugEdit = closestFrom(event.target, "[data-np-slug-edit]");
  if (slugEdit !== null) {
    event.preventDefault();
    openSlug(slugEdit);
    return;
  }

  const slugOk = closestFrom(event.target, "[data-np-slug-ok]");
  if (slugOk !== null) {
    event.preventDefault();
    closeSlug(slugOk, true);
    return;
  }

  const slugCancel = closestFrom(event.target, "[data-np-slug-cancel]");
  if (slugCancel !== null) {
    event.preventDefault();
    closeSlug(slugCancel, false);
    return;
  }

  const close = closestFrom(event.target, "[data-np-dialog-close]");
  if (close !== null) {
    const dialog = closestFrom(close, "dialog") as HTMLDialogElement | null;
    if (dialog !== null) {
      event.preventDefault();
      dialog.open = false;
      (dialog.parentElement?.matches("[data-np-scrim]")
        ? dialog.parentElement
        : null
      )?.setAttribute("hidden", "");
    }
  }
}

function onKeyDown(event: KeyboardEvent): void {
  if (event.isComposing || (event.key !== "Enter" && event.key !== "Escape")) {
    return;
  }

  const input = closestFrom(event.target, "[data-np-slug-field] input");
  if (input === null) {
    return;
  }

  // 回车别提交整张表单：等同「确定」；Esc 等同「取消」
  event.preventDefault();
  closeSlug(input, event.key === "Enter");
}

/** 永久链接行里的几块。 */
interface SlugParts {
  row: HTMLElement;
  view: HTMLElement;
  field: HTMLElement;
  input: HTMLInputElement;
}

function slugParts(from: Element): SlugParts | null {
  const row = from.closest<HTMLElement>(SLUG);
  const view = row?.querySelector<HTMLElement>("[data-np-slug-view]") ?? null;
  const field = row?.querySelector<HTMLElement>("[data-np-slug-field]") ?? null;
  const input = field?.querySelector<HTMLInputElement>("input") ?? null;
  return row && view && field && input ? { row, view, field, input } : null;
}

function openSlug(from: Element): void {
  const parts = slugParts(from);
  if (parts === null) {
    return;
  }

  parts.input.dataset["npSlugWas"] = parts.input.value;
  parts.view.hidden = true;
  parts.field.hidden = false;
  parts.input.focus();
  parts.input.select();
}

function closeSlug(from: Element, keep: boolean): void {
  const parts = slugParts(from);
  if (parts === null) {
    return;
  }

  const { row, view, field, input } = parts;
  const was = input.dataset["npSlugWas"] ?? input.value;
  const value = keep ? input.value.trim() : was;
  if (input.value !== value) {
    input.value = value;
    input.dispatchEvent(new Event("input", { bubbles: true }));
  }

  const text = row.querySelector<HTMLElement>("[data-np-slug-text]");
  if (text !== null) {
    text.textContent = value.length > 0 ? value : (text.dataset["npSlugEmpty"] ?? "");
  }

  field.hidden = true;
  view.hidden = false;
  row.querySelector<HTMLElement>("[data-np-slug-edit]")?.focus();
}

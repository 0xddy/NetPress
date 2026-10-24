// 内容编辑页（35 P05 / P06）的增强。挂载：form[data-np-editor]。整页是一张静态表单，没有 JS 也能保存；这里只补：
// - 自动保存：停止输入 10 秒后把整张表单 POST 到 data-np-autosave 的地址（只有已存在的内容才有这个属性），
//   回来的 JSON { savedAt } 写进 [data-np-autosave-status]；失败只在控制台记，不打扰。
//   区块编辑器挂上后在表单上标 data-np-autosave-owner="editor" 并自己只发区块树（阶段 7 第 9 周），这里就不发了；
//   切到「纯文本」模式时编辑器把标记拿掉，整表单自动保存恢复。
// - 正文模式切换：name=mode 的单选从「区块」切到「纯文本」时，纯文本框为空就用区块压成的文字填上（显示 / 隐藏由 CSS :has 处理）。
// - 永久链接「编辑」：[data-np-slug-edit] 显示 [data-np-slug-field] 并聚焦。
// - [data-np-dialog-close]：关掉最近的 <dialog>（服务端渲染的冲突对话框「取消」）。

import { toText } from "../editor/model";
import { closestFrom } from "./util";

const FORM = "form[data-np-editor]";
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
    const form = closestFrom(slugEdit, FORM);
    const field = form?.querySelector<HTMLElement>("[data-np-slug-field]") ?? null;
    if (field !== null) {
      field.hidden = false;
      slugEdit.setAttribute("hidden", "");
      field.querySelector<HTMLInputElement>("input")?.focus();
    }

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

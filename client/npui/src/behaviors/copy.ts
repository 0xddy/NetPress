// 复制到剪贴板。挂载：[data-np-copy]（属性值就是要复制的文本），
// 或配 data-np-copy-target="<元素 id>"（取那个元素的 value 或 textContent，用于令牌、地址、诊断信息）。
// 成功后：按钮在 .np-copy 里、旁边有 .np-copy__success（WordPress 的 .copy-to-clipboard-container .success「已复制！」）时，
// 就地显示它 3 秒（再点一次重新计时，别处先显示着的先藏起来），并念 data-np-copy-speak（有的话）；
// 也可以用 data-np-copy-success="<元素 id>" 直接指定那个「已复制！」（站点健康「复制站点信息到剪贴板」）；都没有就弹一条「已复制」。

import { __ } from "@netpress/i18n";

import { speak } from "./speak";
import { toast } from "./toast";
import { closestFrom } from "./util";

/** 「已复制！」显示多久（WordPress 的 successTimeout）。 */
const SUCCESS_MS = 3000;

let installed = false;
let shown: HTMLElement | null = null;
let timer = 0;

/** 装上复制行为（幂等）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("click", onClick);
}

function textOf(button: HTMLElement): string {
  const id = button.dataset["npCopyTarget"];
  if (id !== undefined && id.length > 0) {
    const target = document.getElementById(id);
    if (target === null) {
      return "";
    }

    if (
      target instanceof HTMLInputElement ||
      target instanceof HTMLTextAreaElement ||
      target instanceof HTMLSelectElement
    ) {
      return target.value;
    }

    return target.textContent ?? "";
  }

  return button.dataset["npCopy"] ?? "";
}

/** 就地显示「已复制！」；找不到就给 false。 */
function showSuccess(button: HTMLElement): boolean {
  const byId = button.dataset["npCopySuccess"];
  const success =
    (byId !== undefined && byId.length > 0 ? document.getElementById(byId) : null) ??
    button.closest(".np-copy")?.querySelector<HTMLElement>(".np-copy__success") ??
    null;
  if (success === null) {
    return false;
  }

  window.clearTimeout(timer);
  if (shown !== null && shown !== success) {
    shown.hidden = true;
  }

  shown = success;
  success.hidden = false;
  timer = window.setTimeout(() => {
    success.hidden = true;
    shown = null;
  }, SUCCESS_MS);
  return true;
}

function onClick(event: MouseEvent): void {
  const button = closestFrom(event.target, "[data-np-copy]");
  if (button === null) {
    return;
  }

  const text = textOf(button);
  if (text.length === 0) {
    return;
  }

  event.preventDefault();
  void navigator.clipboard.writeText(text).then(
    () => {
      if (showSuccess(button)) {
        const words = button.dataset["npCopySpeak"] ?? shown?.textContent ?? "";
        if (words.length > 0) {
          speak(words);
        }

        return;
      }

      toast({ tone: "success", text: __("BlockToolbar.Copied") });
    },
    () => {
      toast({ tone: "error", text: __("Copy.CouldNotCopyPleaseSelectTheTextAndCopyIt") });
    },
  );
}

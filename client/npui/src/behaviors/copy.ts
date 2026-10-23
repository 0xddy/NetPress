// 复制到剪贴板。挂载：[data-np-copy]（属性值就是要复制的文本），
// 或配 data-np-copy-target="<元素 id>"（取那个元素的 value 或 textContent，用于令牌、地址、诊断信息）。
// 成功后弹一条「已复制」。

import { toast } from "./toast";
import { closestFrom } from "./util";

let installed = false;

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
      toast({ tone: "success", text: "已复制" });
    },
    () => {
      toast({ tone: "error", text: "没有复制成功，请手动选中复制。" });
    },
  );
}

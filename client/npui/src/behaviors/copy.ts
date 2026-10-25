// 复制到剪贴板。挂载：[data-np-copy]（属性值就是要复制的文本），
// 或配 data-np-copy-target="<元素 id>"（取那个元素的 value 或 textContent，用于令牌、地址、诊断信息）。
// 成功后弹一条「已复制」；给了 data-np-copy-success="<元素 id>" 时改成把那个元素（「已复制！」）显示 3 秒，
// 并播报 data-np-copy-speak 的那句话（WordPress 站点健康「复制站点信息到剪贴板」）。

import { speak } from "./speak";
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
      // 按钮旁边自带「已复制！」的（站点健康「信息」，WordPress site-health.js）：显示 3 秒（再点从头计时）并播报，不弹轻提示
      const done = document.getElementById(button.dataset["npCopySuccess"] ?? "");
      if (done !== null) {
        window.clearTimeout(Number(done.dataset["npCopyTimer"] ?? "0"));
        done.hidden = false;
        done.dataset["npCopyTimer"] = String(
          window.setTimeout(() => {
            done.hidden = true;
          }, 3000),
        );
        speak(button.dataset["npCopySpeak"] ?? done.textContent ?? "");
        return;
      }

      toast({ tone: "success", text: "已复制" });
    },
    () => {
      toast({ tone: "error", text: "没有复制成功，请手动选中复制。" });
    },
  );
}

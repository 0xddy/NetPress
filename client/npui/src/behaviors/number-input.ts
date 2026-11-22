// 数字控件的步进按钮使用事件委托，增强导航替换页面后仍有效。
import { speak } from "./speak";
import { closestFrom } from "./util";

let installed = false;

/** 连接 NpNumberInput 上声明的步进按钮。 */
export function init(): void {
  if (installed) return;
  installed = true;
  document.addEventListener("click", (event) => {
    const button = closestFrom<HTMLButtonElement>(event.target, "button[data-np-step]");
    if (!button || button.matches(":disabled")) return;
    const field = document.getElementById(button.getAttribute("aria-controls") ?? "");
    if (!(field instanceof HTMLInputElement) || field.type !== "number" || field.matches(":disabled") || field.readOnly) return;
    const direction = Number(button.dataset.npStep);
    if (!Number.isFinite(direction) || direction === 0) return;
    const previous = field.value;

    // step=any 没有原生步进。用当前值作步长起点，保留小数部分，再钳到字段的上下限。
    const stepper = field.step === "any" ? document.createElement("input") : field;
    if (stepper !== field) {
      stepper.type = "number";
      stepper.defaultValue = field.value;
      stepper.step = String(Math.abs(direction));
    }
    if (direction > 0) stepper.stepUp();
    else stepper.stepDown();
    if (stepper !== field) {
      const min = field.min === "" ? -Infinity : Number(field.min);
      const max = field.max === "" ? Infinity : Number(field.max);
      field.valueAsNumber = Math.max(min, Math.min(max, stepper.valueAsNumber));
    }
    if (previous === field.value) return;
    field.dispatchEvent(new Event("input", { bubbles: true }));
    field.dispatchEvent(new Event("change", { bubbles: true }));
    speak(field.value);
  });
}

import "./theme-gradient-angle.css";

type Drag = { pointer: number; initial: number; inputValue: string; previewed: boolean };

/** 共享的渐变转盘：拖动只预览，松手后提交。 */
export function initGradientAngle(input: HTMLInputElement, dial: HTMLButtonElement, callbacks: {
  preview: (angle: number) => void;
  commit: (angle: number) => void;
  cancel: () => void;
}): { setValue: (angle: number) => void } {
  const view = dial.ownerDocument.defaultView;
  let value = 0;
  let drag: Drag | undefined;

  dial.setAttribute("role", "slider");
  dial.setAttribute("aria-valuemin", "0");
  dial.setAttribute("aria-valuemax", "360");

  function update(angle: number): void {
    value = Math.min(360, Math.max(0, angle));
    const text = String(value);
    input.value = text;
    dial.style.setProperty("--np-gradient-angle", `${text}deg`);
    dial.setAttribute("aria-valuenow", text);
    dial.setAttribute("aria-valuetext", `${text}°`);
  }

  function endDrag(pointer: number): void {
    drag = undefined;
    view?.removeEventListener("blur", cancelDrag);
    if (dial.hasPointerCapture(pointer)) dial.releasePointerCapture(pointer);
  }

  function cancelDrag(): void {
    if (!drag) return;
    const { pointer, initial, inputValue } = drag;
    endDrag(pointer);
    update(initial);
    input.value = inputValue;
    callbacks.cancel();
  }

  function move(event: PointerEvent, active: Drag): void {
    const rect = dial.getBoundingClientRect();
    const x = event.clientX - rect.left - rect.width / 2;
    const y = event.clientY - rect.top - rect.height / 2;
    if (!rect.width || !rect.height || x === 0 && y === 0) return;
    const degrees = (Math.round(Math.atan2(x, -y) * 180 / Math.PI) + 360) % 360;
    const angle = degrees === 0 && active.initial === 360 ? 360 : degrees;
    if (angle === value) return;
    active.previewed = true;
    update(angle);
    callbacks.preview(value);
  }

  function setValue(angle: number): void {
    if (!Number.isFinite(angle)) return;
    // 调用方更换渐变源时会重绘预览，旧手势随来源结束。
    if (drag) endDrag(drag.pointer);
    const degrees = angle % 360;
    update(angle === 360 ? angle : degrees < 0 ? degrees + 360 : degrees);
    input.value = String(angle);
  }

  dial.addEventListener("pointerdown", (event) => {
    if (!event.isPrimary || event.button !== 0 || drag) return;
    event.preventDefault();
    // 聚焦时先完成数字输入尚未提交的编辑，再读取拖动起点。
    dial.focus({ preventScroll: true });
    drag = { pointer: event.pointerId, initial: value, inputValue: input.value, previewed: false };
    dial.setPointerCapture(event.pointerId);
    view?.addEventListener("blur", cancelDrag);
    move(event, drag);
  });
  dial.addEventListener("pointermove", (event) => {
    if (drag?.pointer === event.pointerId) move(event, drag);
  });
  dial.addEventListener("pointerup", (event) => {
    if (drag?.pointer !== event.pointerId) return;
    const active = drag;
    move(event, active);
    if (drag !== active) return;
    if (value === active.initial && active.previewed) {
      cancelDrag();
      return;
    }
    endDrag(active.pointer);
    if (value !== active.initial) callbacks.commit(value);
  });
  const cancel = (event: PointerEvent) => {
    if (drag?.pointer === event.pointerId) cancelDrag();
  };
  dial.addEventListener("pointercancel", cancel);
  dial.addEventListener("lostpointercapture", cancel);

  dial.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && drag) {
      event.preventDefault();
      event.stopPropagation();
      cancelDrag();
      return;
    }
    const step = event.shiftKey ? 10 : 1;
    const next = { ArrowLeft: value - step, ArrowDown: value - step, ArrowRight: value + step,
      ArrowUp: value + step, Home: 0, End: 360 }[event.key];
    if (drag || typeof next !== "number") return;
    event.preventDefault();
    event.stopPropagation();
    const previous = value;
    update(Number(next.toFixed(6)));
    if (value !== previous) callbacks.commit(value);
  });

  setValue(Number.isFinite(input.valueAsNumber) ? input.valueAsNumber : 0);
  return { setValue };
}

export type BackgroundPoint = { x: number; y: number };

/** 背景图片的焦点手势在松手时才写入样式历史。 */
export function initBackgroundFocal(guide: HTMLButtonElement, description: HTMLElement, callbacks: {
  preview: (point: BackgroundPoint | undefined) => void;
  commit: (point: BackgroundPoint) => void;
}): { setPoint: (point: BackgroundPoint) => void; cancel: () => void } {
  const view = guide.ownerDocument.defaultView;
  let point: BackgroundPoint = { x: 50, y: 50 };
  let drag: { pointer: number } | undefined;

  function paint(current: BackgroundPoint): void {
    guide.style.setProperty("--np-bg-focal-x", `${current.x}%`);
    guide.style.setProperty("--np-bg-focal-y", `${current.y}%`);
    guide.toggleAttribute("data-dragging", Boolean(drag));
    description.textContent = `${description.dataset["left"] ?? ""} ${current.x}%, ${description.dataset["top"] ?? ""} ${current.y}%`;
  }

  function clear(pointer: number): void {
    drag = undefined;
    view?.removeEventListener("blur", cancel);
    if (guide.hasPointerCapture(pointer)) guide.releasePointerCapture(pointer);
  }

  function cancel(): void {
    if (!drag) return;
    clear(drag.pointer);
    paint(point);
    callbacks.preview(undefined);
  }

  function setPoint(next: BackgroundPoint): void {
    if (samePoint(point, next)) return;
    cancel();
    point = next;
    paint(point);
  }

  function locate(event: PointerEvent): BackgroundPoint {
    const rect = guide.getBoundingClientRect();
    if (!rect.width || !rect.height) return point;
    const step = event.shiftKey ? 10 : .01;
    return {
      x: round(100 * (event.clientX - rect.left) / rect.width, step),
      y: round(100 * (event.clientY - rect.top) / rect.height, step),
    };
  }

  function move(event: PointerEvent): void {
    const next = locate(event);
    paint(next);
    callbacks.preview(next);
  }

  function commit(next: BackgroundPoint): void {
    if (samePoint(point, next)) return;
    point = next;
    paint(point);
    callbacks.commit(point);
  }

  guide.addEventListener("pointerdown", (event) => {
    if (!event.isPrimary || event.button !== 0 || drag) return;
    event.preventDefault();
    guide.focus({ preventScroll: true });
    guide.setPointerCapture(event.pointerId);
    drag = { pointer: event.pointerId };
    view?.addEventListener("blur", cancel);
    move(event);
  });
  guide.addEventListener("pointermove", (event) => {
    if (drag?.pointer === event.pointerId) move(event);
  });
  guide.addEventListener("pointerup", (event) => {
    if (drag?.pointer !== event.pointerId) return;
    const next = locate(event);
    clear(event.pointerId);
    paint(point);
    callbacks.preview(undefined);
    commit(next);
  });
  const onCancel = (event: PointerEvent) => {
    if (drag?.pointer === event.pointerId) cancel();
  };
  guide.addEventListener("pointercancel", onCancel);
  guide.addEventListener("lostpointercapture", onCancel);
  guide.addEventListener("blur", cancel);

  guide.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && drag) {
      event.preventDefault();
      event.stopPropagation();
      cancel();
      return;
    }
    if (drag) return;
    const step = event.shiftKey ? 10 : 1;
    const x = event.key === "ArrowLeft" ? -step : event.key === "ArrowRight" ? step : 0;
    const y = event.key === "ArrowUp" ? -step : event.key === "ArrowDown" ? step : 0;
    if (!x && !y) return;
    event.preventDefault();
    event.stopPropagation();
    commit({ x: round(point.x + x, .01), y: round(point.y + y, .01) });
  });
  paint(point);
  return { setPoint, cancel };
}

function round(value: number, step: number): number {
  const precision = 1 / step;
  return Math.round(Math.max(0, Math.min(100, value)) * precision) / precision;
}

function samePoint(a: BackgroundPoint, b: BackgroundPoint): boolean {
  return a.x === b.x && a.y === b.y;
}

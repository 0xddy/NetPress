import { expect, it, onTestFinished, vi } from "vitest";

import { initThemeBackground } from "./theme-design-background";

function mount() {
  const form = document.createElement("form");
  form.innerHTML = `
    <div data-np-style-background>
      <input type="hidden" name="styleBackgroundPatch">
      <div data-np-gradient-track></div>
      <button type="button" data-np-bg-focal><img alt="" data-np-bg-focal-image></button>
      <span data-np-bg-focal-description data-left="左侧" data-top="顶部"></span>
      <input type="number" data-np-bg-field="positionLeft">
      <input type="number" data-np-bg-field="positionTop">
      <input type="number" data-np-bg-field="backgroundWidth">
      <select data-np-bg-field="backgroundWidthUnit"><option value="em">em</option></select>
    </div>
    <iframe data-np-theme-frame></iframe>`;
  document.body.append(form);
  onTestFinished(() => form.remove());

  const guide = form.querySelector<HTMLButtonElement>("[data-np-bg-focal]")!;
  guide.getBoundingClientRect = () => new DOMRect(10, 20, 200, 100);
  let captured: number | undefined;
  guide.setPointerCapture = (id) => { captured = id; };
  guide.hasPointerCapture = (id) => captured === id;
  guide.releasePointerCapture = () => { captured = undefined; };

  const patch = form.querySelector<HTMLInputElement>('[name="styleBackgroundPatch"]')!;
  const left = form.querySelector<HTMLInputElement>('[data-np-bg-field="positionLeft"]')!;
  const top = form.querySelector<HTMLInputElement>('[data-np-bg-field="positionTop"]')!;
  const description = form.querySelector("[data-np-bg-focal-description]")!;
  const frame = form.querySelector("iframe")!;
  const body = frame.contentDocument!.body;
  const width = form.querySelector<HTMLInputElement>('[data-np-bg-field="backgroundWidth"]')!;
  const change = vi.fn();
  patch.addEventListener("change", change);
  initThemeBackground(form);

  function sync(backgroundPosition: string, url = "/background.jpg"): void {
    form.dispatchEvent(new CustomEvent("np:theme-style-sync", {
      detail: { styles: { styles: { backgroundImage: { id: 1, url }, backgroundPosition } } },
    }));
  }

  function expectPoint(x: string, y: string): void {
    expect([left.value, top.value]).toEqual([x, y]);
    expect(guide.style.getPropertyValue("--np-bg-focal-x")).toBe(`${x}%`);
    expect(guide.style.getPropertyValue("--np-bg-focal-y")).toBe(`${y}%`);
    expect(description.textContent).toBe(`左侧 ${x}%, 顶部 ${y}%`);
  }

  return { guide, patch, body, change, sync, expectPoint, frame, width };
}

function pointer(guide: HTMLButtonElement, type: string, pointerType: "mouse" | "touch", x: number, y: number): void {
  guide.dispatchEvent(new PointerEvent(type, {
    bubbles: true, cancelable: true, button: 0, isPrimary: true, pointerType,
    pointerId: pointerType === "mouse" ? 1 : 2, clientX: 10 + x, clientY: 20 + y,
  }));
}

function press(guide: HTMLButtonElement, key: string, shiftKey = false): boolean {
  return guide.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, cancelable: true, key, shiftKey }));
}

it("背景焦点支持鼠标和触摸预览，取消恢复原点，松手只写入一次草稿", () => {
  const { guide, patch, body, change, sync, expectPoint } = mount();
  sync("24.25% 62.5%");
  body.style.setProperty("background-position", "24.25% 62.5%", "important");
  expectPoint("24.25", "62.5");

  pointer(guide, "pointerdown", "mouse", 50, 70);
  pointer(guide, "pointermove", "mouse", 100, 20);
  expectPoint("50", "20");
  expect(body.style.backgroundPosition).toBe("50% 20%");
  expect(guide.hasPointerCapture(1)).toBe(true);
  expect(guide.hasAttribute("data-dragging")).toBe(true);
  expect(document.activeElement).toBe(guide);
  expect(patch.value).toBe("");
  expect(press(guide, "Escape")).toBe(false);
  pointer(guide, "pointerup", "mouse", 100, 20);
  expect(guide.hasPointerCapture(1)).toBe(false);
  expect(guide.hasAttribute("data-dragging")).toBe(false);
  expectPoint("24.25", "62.5");
  expect(body.style.backgroundPosition).toBe("24.25% 62.5%");

  pointer(guide, "pointerdown", "touch", 40, 30);
  pointer(guide, "pointermove", "touch", 60, 40);
  expectPoint("30", "40");
  expect(body.style.backgroundPosition).toBe("30% 40%");
  expect(guide.hasPointerCapture(2)).toBe(true);
  pointer(guide, "pointercancel", "touch", 60, 40);
  expect(guide.hasPointerCapture(2)).toBe(false);
  expectPoint("24.25", "62.5");
  expect(body.style.backgroundPosition).toBe("24.25% 62.5%");
  expect(body.style.getPropertyPriority("background-position")).toBe("important");
  expect(patch.value).toBe("");
  expect(change).not.toHaveBeenCalled();

  pointer(guide, "pointerdown", "touch", 60, 40);
  pointer(guide, "pointerup", "touch", 80.5, 60.5);
  expectPoint("40.25", "60.5");
  expect(JSON.parse(patch.value)).toEqual({ backgroundPosition: "40.25% 60.5%" });
  expect(change).toHaveBeenCalledTimes(1);

  pointer(guide, "pointerdown", "mouse", 50, 50);
  pointer(guide, "pointermove", "mouse", 150, 20);
  expect(JSON.parse(patch.value)).toEqual({ backgroundPosition: "40.25% 60.5%" });
  pointer(guide, "pointerup", "mouse", 210, -5);
  expectPoint("100", "0");
  expect(JSON.parse(patch.value)).toEqual({ backgroundPosition: "100% 0%" });
  expect(change).toHaveBeenCalledTimes(2);
});

it("同步焦点或图片时取消旧手势，方向键和 Shift 在边界内提交", () => {
  const { guide, patch, change, sync, expectPoint } = mount();
  sync("20% 30%");

  pointer(guide, "pointerdown", "mouse", 80, 70);
  sync("1.25% 95.75%");
  expect(guide.hasPointerCapture(1)).toBe(false);
  pointer(guide, "pointerup", "mouse", 80, 70);
  expectPoint("1.25", "95.75");

  pointer(guide, "pointerdown", "touch", 100, 40);
  sync("1.25% 95.75%", "/replacement.jpg");
  expect(guide.hasPointerCapture(2)).toBe(false);
  pointer(guide, "pointerup", "touch", 100, 40);
  expectPoint("1.25", "95.75");
  expect(patch.value).toBe("");
  expect(change).not.toHaveBeenCalled();

  expect(press(guide, "ArrowRight")).toBe(false);
  expectPoint("2.25", "95.75");
  press(guide, "ArrowLeft", true);
  expectPoint("0", "95.75");
  press(guide, "ArrowUp", true);
  expectPoint("0", "85.75");
  press(guide, "ArrowDown", true);
  expectPoint("0", "95.75");
  press(guide, "ArrowDown", true);
  expectPoint("0", "100");
  expect(JSON.parse(patch.value)).toEqual({ backgroundPosition: "0% 100%" });
  expect(change).toHaveBeenCalledTimes(5);
  press(guide, "ArrowDown");
  press(guide, "ArrowLeft", true);
  expect(change).toHaveBeenCalledTimes(5);
});

it("预览框刷新时保留还没提交的背景宽度", () => {
  const { patch, change, sync, frame, width } = mount();
  sync("50% 0");
  width.focus();
  width.value = "12";
  width.dispatchEvent(new Event("input", { bubbles: true }));
  frame.dispatchEvent(new Event("load"));
  expect(width.value).toBe("12");
  expect(change).not.toHaveBeenCalled();
  width.dispatchEvent(new Event("change", { bubbles: true }));
  expect(JSON.parse(patch.value)).toEqual({ backgroundSize: "12em" });
  expect(change).toHaveBeenCalledTimes(1);
});

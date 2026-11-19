import { expect, it, onTestFinished, vi } from "vitest";

import { initGradientTrack } from "./theme-gradient-track";

const gradient = (position: number) =>
  `linear-gradient(135deg,#000 0%,#f00 ${position}%,#00f 60%,#fff 100%)`;
const trackLeft = 20;
const trackWidth = 400;

function pointer(handle: HTMLElement, type: string, position: number, options: PointerEventInit = {}): void {
  handle.dispatchEvent(new PointerEvent(type, {
    bubbles: true, button: 0, isPrimary: true, pointerType: "mouse", pointerId: 1,
    clientX: trackLeft + trackWidth * position / 100, ...options,
  }));
}

function press(handle: HTMLElement, key: string): boolean {
  return handle.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, cancelable: true, key }));
}

function mountTrack(css: string) {
  // jsdom 缺少 CSS.supports 和指针捕获，本用例模拟这两个浏览器接口。
  vi.stubGlobal("CSS", { supports: () => true });
  const editor = document.createElement("dialog");
  editor.open = true;
  const host = document.createElement("div");
  host.id = "test-gradient";
  editor.append(host);
  document.body.append(editor);

  const preview = vi.fn();
  const commit = vi.fn();
  const { setValue } = initGradientTrack(host, { preview, commit });
  onTestFinished(() => {
    setValue("", true);
    editor.remove();
    vi.unstubAllGlobals();
  });
  setValue(css);

  const rail = host.querySelector<HTMLElement>("[data-gradient-rail]")!;
  const panel = host.querySelector<HTMLElement>("[data-gradient-stop-panel]")!;
  // jsdom 有关闭时的 UA 样式，没有控制顶层弹出的 DOM 接口。
  panel.showPopover = vi.fn(() => { panel.style.display = "block"; });
  panel.hidePopover = vi.fn(() => { panel.style.display = "none"; });
  rail.getBoundingClientRect = () => new DOMRect(trackLeft, 0, trackWidth, 16);
  const handle = rail.querySelector<HTMLButtonElement>('[data-gradient-stop="1"]')!;
  const neighbor = rail.querySelector<HTMLButtonElement>('[data-gradient-stop="2"]')!;
  let captured: number | undefined;
  handle.setPointerCapture = (id) => { captured = id; };
  handle.hasPointerCapture = (id) => captured === id;
  handle.releasePointerCapture = () => { captured = undefined; };

  return { editor, rail, handle, neighbor, panel, setValue, preview, commit };
}

it("鼠标与键盘越过相邻色标时保留最近的合法位置，明确对齐仍可制作硬边", () => {
  const { handle, neighbor, setValue, preview, commit } = mountTrack(gradient(24.25));
  pointer(handle, "pointerdown", 24.25);
  pointer(handle, "pointermove", 40);
  pointer(handle, "pointermove", 78);
  expect(preview.mock.calls).toEqual([[gradient(40)]]);
  expect(commit).not.toHaveBeenCalled();
  pointer(handle, "pointerup", 78);
  expect(handle.getAttribute("aria-valuenow")).toBe("40");
  expect(neighbor.getAttribute("aria-valuenow")).toBe("60");
  expect(commit.mock.calls).toEqual([[gradient(40)]]);

  pointer(handle, "pointerdown", 40);
  pointer(handle, "pointermove", 60);
  pointer(handle, "pointerup", 60);
  expect(commit.mock.calls).toEqual([[gradient(40)], [gradient(60)]]);

  setValue(gradient(54.25));
  commit.mockClear();
  press(handle, "ArrowRight");
  expect(handle.getAttribute("aria-valuenow")).toBe("54.25");
  expect(commit).not.toHaveBeenCalled();
  press(handle, "ArrowLeft");
  expect(handle.getAttribute("aria-valuenow")).toBe("44.25");
  press(handle, "End");
  expect(handle.getAttribute("aria-valuenow")).toBe("60");
  press(handle, "Home");
  expect(handle.getAttribute("aria-valuenow")).toBe("0");
  expect(commit.mock.calls).toEqual([[gradient(44.25)], [gradient(60)], [gradient(0)]]);
});

it("拖动时按 Escape 恢复渐变并保留焦点，再按一次由编辑器处理", () => {
  const initial = gradient(24.25);
  const { editor, rail, handle, preview, commit } = mountTrack(initial);
  editor.addEventListener("keydown", (event) => {
    if (event.key === "Escape") editor.open = false;
  });
  const railCss = () => rail.style.getPropertyValue("--np-gradient-rail");
  const initialRail = railCss();
  pointer(handle, "pointerdown", 24.25);
  pointer(handle, "pointermove", 40);
  expect(preview.mock.calls).toEqual([[gradient(40)]]);
  expect(railCss()).not.toBe(initialRail);
  expect(handle.hasPointerCapture(1)).toBe(true);

  expect(press(handle, "Escape")).toBe(false);
  expect(editor.open).toBe(true);
  expect(document.activeElement).toBe(handle);
  expect(handle.hasPointerCapture(1)).toBe(false);
  expect(handle.getAttribute("aria-valuenow")).toBe("24.25");
  expect(railCss()).toBe(initialRail);
  pointer(handle, "pointerup", 50);
  expect(preview.mock.calls).toEqual([[gradient(40)], [initial]]);
  expect(commit).not.toHaveBeenCalled();

  pointer(handle, "pointerdown", 24.25);
  expect(press(handle, "Escape")).toBe(false);
  const releaseClick = new MouseEvent("click", {
    bubbles: true, cancelable: true, detail: 1, clientX: trackLeft + trackWidth * 0.48,
  });
  expect(rail.dispatchEvent(releaseClick)).toBe(false);
  expect(commit).not.toHaveBeenCalled();

  expect(press(handle, "Escape")).toBe(true);
  expect(editor.open).toBe(false);
});

it("色标弹层独立提交 Hex 和透明度，移除后聚焦相邻色标", () => {
  const { editor, rail, panel, setValue, commit } = mountTrack(gradient(24.25));
  const last = rail.querySelector<HTMLButtonElement>('[data-gradient-stop="3"]')!;
  const hex = panel.querySelector<HTMLInputElement>("[data-gradient-color-text]")!;
  const color = panel.querySelector<HTMLInputElement>("[data-gradient-color]")!;
  const opacity = panel.querySelector<HTMLInputElement>("[data-gradient-opacity]")!;
  const remove = panel.querySelector<HTMLButtonElement>("[data-gradient-remove]")!;
  const editEvent = vi.fn();
  for (const event of ["input", "change", "keydown"]) editor.addEventListener(event, editEvent);
  last.focus();
  last.click();
  expect(panel.dataset["npAnchor"]).toBe(last.id);
  expect(panel.showPopover).toHaveBeenCalledTimes(1);
  expect(document.activeElement).toBe(hex);

  hex.value = "#12";
  hex.dispatchEvent(new Event("input", { bubbles: true }));
  expect(press(hex, "Enter")).toBe(false);
  expect(hex.getAttribute("aria-invalid")).toBe("true");
  expect(commit).not.toHaveBeenCalled();
  for (const css of ["#123", "#1234", "#112233", "#11223380"]) {
    hex.value = css;
    expect(press(hex, "Enter")).toBe(false);
    expect(commit).toHaveBeenLastCalledWith(gradient(24.25).replace("#fff", css));
  }
  expect(color.value).toBe("#112233");
  expect(opacity.valueAsNumber).toBeCloseTo(128 / 255 * 100);

  color.value = "#abcdef";
  color.dispatchEvent(new Event("change", { bubbles: true }));
  expect(hex.value).toBe("#abcdef80");
  expect(commit).toHaveBeenLastCalledWith(gradient(24.25).replace("#fff", "#abcdef80"));
  opacity.value = "25";
  expect(press(opacity, "Enter")).toBe(false);
  expect(commit).toHaveBeenLastCalledWith(gradient(24.25).replace("#fff", "rgba(171,205,239,0.25)"));
  expect(editEvent).not.toHaveBeenCalled();

  remove.click();
  expect(panel.hidePopover).toHaveBeenCalledTimes(1);
  expect(document.activeElement).toBe(rail.querySelector('[data-gradient-stop="2"]'));
  expect(commit).toHaveBeenLastCalledWith(gradient(24.25).replace(",#fff 100%", ""));
  setValue("linear-gradient(#000,#fff)");
  rail.querySelector<HTMLButtonElement>('[data-gradient-stop="0"]')!.click();
  expect(remove.disabled).toBe(true);
});

it("色标弹层拦截首个 Escape，拖过与触屏补发 click 均不会误开", () => {
  const initial = gradient(24.25);
  const { editor, handle, panel, setValue } = mountTrack(initial);
  const hex = panel.querySelector<HTMLInputElement>("[data-gradient-color-text]")!;
  const outside = document.createElement("button");
  editor.append(outside);
  const escape = vi.fn();
  editor.addEventListener("keydown", escape);

  pointer(handle, "pointerdown", 24.25);
  pointer(handle, "pointerup", 24.25, { clientY: 15 });
  handle.dispatchEvent(new MouseEvent("click", { bubbles: true, detail: 1 }));
  expect(panel.showPopover).not.toHaveBeenCalled();

  pointer(handle, "pointerdown", 24.25, { pointerType: "touch" });
  pointer(handle, "pointerup", 24.25, { pointerType: "touch" });
  handle.dispatchEvent(new MouseEvent("click", { bubbles: true, detail: 1 }));
  expect(panel.showPopover).toHaveBeenCalledTimes(1);
  expect(press(hex, "Escape")).toBe(false);
  expect(escape).not.toHaveBeenCalled();
  expect(document.activeElement).toBe(handle);
  expect(press(handle, "Escape")).toBe(true);
  expect(escape).toHaveBeenCalledTimes(1);

  handle.click();
  outside.focus();
  pointer(outside, "pointerdown", 50);
  expect(panel.hidePopover).toHaveBeenCalledTimes(2);
  expect(document.activeElement).toBe(outside);
  handle.click();
  setValue(initial, true);
  expect(panel.hidePopover).toHaveBeenCalledTimes(3);
});

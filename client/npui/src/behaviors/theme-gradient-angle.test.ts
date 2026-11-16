import { expect, it, onTestFinished, vi } from "vitest";

import { initThemeBackground } from "./theme-design-background";
import { initGradientAngle } from "./theme-gradient-angle";

function mount(markup: string): HTMLFormElement {
  const form = document.createElement("form");
  form.innerHTML = markup;
  document.body.append(form);
  onTestFinished(() => form.remove());
  return form;
}

function captureDial(form: HTMLFormElement): HTMLButtonElement {
  const dial = form.querySelector<HTMLButtonElement>("[data-gradient-angle-dial]")!;
  dial.getBoundingClientRect = () => new DOMRect(10, 20, 44, 44);
  let captured: number | undefined;
  dial.setPointerCapture = (id) => { captured = id; };
  dial.hasPointerCapture = (id) => captured === id;
  dial.releasePointerCapture = () => { captured = undefined; };
  return dial;
}

function point(dial: HTMLButtonElement, type: string, x: number, y: number): void {
  dial.dispatchEvent(new PointerEvent(type, {
    bubbles: true, cancelable: true, button: 0, isPrimary: true, pointerType: "touch", pointerId: 1,
    clientX: 32 + x, clientY: 42 + y,
  }));
}

function press(dial: HTMLButtonElement, key: string, shiftKey = false): boolean {
  return dial.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, cancelable: true, key, shiftKey }));
}

it("渐变转盘保留小数键盘步长，取消触摸拖动时恢复输入和指针", () => {
  const form = mount('<input type="number" value="30.25"><button type="button" data-gradient-angle-dial></button>');
  const input = form.querySelector("input")!;
  const dial = captureDial(form);
  const preview = vi.fn();
  const commit = vi.fn();
  const cancel = vi.fn();
  const { setValue } = initGradientAngle(input, dial, { preview, commit, cancel });

  press(dial, "ArrowRight");
  press(dial, "ArrowUp", true);
  expect(input.value).toBe("41.25");
  press(dial, "End");
  press(dial, "Home");
  expect(commit.mock.calls).toEqual([[31.25], [41.25], [360], [0]]);
  commit.mockClear();

  setValue(30.25);
  point(dial, "pointerdown", 0, -17);
  point(dial, "pointermove", 17, 0);
  expect(dial.hasPointerCapture(1)).toBe(true);
  expect(dial.style.getPropertyValue("--np-gradient-angle")).toBe("90deg");
  expect(preview.mock.calls).toEqual([[0], [90]]);
  expect(input.value).toBe("90");
  expect(press(dial, "Escape")).toBe(false);
  expect(dial.hasPointerCapture(1)).toBe(false);
  expect(dial.getAttribute("aria-valuenow")).toBe("30.25");
  expect(input.value).toBe("30.25");
  expect(document.activeElement).toBe(dial);
  expect(cancel).toHaveBeenCalledTimes(1);

  setValue(-30);
  expect(dial.getAttribute("aria-valuenow")).toBe("330");
  expect(input.value).toBe("-30");
  point(dial, "pointerdown", 0, 17);
  point(dial, "pointerup", -10, -17);
  expect(dial.hasPointerCapture(1)).toBe(false);
  expect(input.value).toBe("-30");
  expect(cancel).toHaveBeenCalledTimes(2);

  setValue(360);
  point(dial, "pointerdown", 17, 0);
  point(dial, "pointerup", 0, -17);
  expect(input.value).toBe("360");
  expect(cancel).toHaveBeenCalledTimes(3);

  point(dial, "pointerdown", 0, 17);
  setValue(275.5);
  point(dial, "pointerup", -17, 0);
  expect(dial.hasPointerCapture(1)).toBe(false);
  expect(dial.getAttribute("aria-valuetext")).toBe("275.5°");
  expect(commit).not.toHaveBeenCalled();
  expect(cancel).toHaveBeenCalledTimes(3);
});

it("全局背景仅在松手时写入一次草稿，类型切换保留数字角度", () => {
  vi.stubGlobal("CSS", { supports: () => true });
  onTestFinished(() => { vi.unstubAllGlobals(); });
  const form = mount(`
    <div data-np-style-background>
      <input type="hidden" name="styleBackgroundPatch">
      <span data-np-bg-gradient-sample></span>
      <div data-np-bg-gradient-editor>
        <div data-np-gradient-track></div>
        <select data-np-bg-field="gradientType"><option>linear</option><option>radial</option></select>
        <div data-np-bg-gradient-angle>
          <input type="number" min="0" max="360" step="any" data-np-bg-field="gradientAngle">
          <button type="button" data-gradient-angle-dial></button>
        </div>
      </div>
    </div>`);
  const input = form.querySelector<HTMLInputElement>('[data-np-bg-field="gradientAngle"]')!;
  const patch = form.querySelector<HTMLInputElement>('input[name="styleBackgroundPatch"]')!;
  const sample = form.querySelector<HTMLElement>("[data-np-bg-gradient-sample]")!;
  const type = form.querySelector("select")!;
  const dial = captureDial(form);
  const changes = vi.fn();
  patch.addEventListener("change", changes);
  initThemeBackground(form);
  form.dispatchEvent(new CustomEvent("np:theme-style-sync", {
    detail: { styles: { styles: { color: { gradient: "linear-gradient(135deg,#000 0%,#fff 100%)" } } } },
  }));

  point(dial, "pointerdown", 0, -17);
  point(dial, "pointermove", 17, 0);
  expect(sample.style.backgroundImage).toContain("90deg");
  expect(patch.value).toBe("");
  expect(changes).not.toHaveBeenCalled();
  point(dial, "pointercancel", 17, 0);
  expect(sample.style.backgroundImage).toContain("135deg");
  expect(input.value).toBe("135");

  point(dial, "pointerdown", 17, 0);
  point(dial, "pointermove", 0, 17);
  point(dial, "pointerup", 0, 17);
  expect(JSON.parse(patch.value)).toEqual({ gradient: "linear-gradient(180deg,#000 0%,#fff 100%)" });
  expect(changes).toHaveBeenCalledTimes(1);

  function change(control: HTMLInputElement | HTMLSelectElement, value: string): void {
    control.value = value;
    control.dispatchEvent(new Event("change", { bubbles: true }));
  }

  change(input, "27.125");
  expect(dial.getAttribute("aria-valuenow")).toBe("27.125");
  change(type, "radial");
  expect(dial.parentElement?.hidden).toBe(true);
  change(type, "linear");
  expect(dial.parentElement?.hidden).toBe(false);
  expect(JSON.parse(patch.value)).toEqual({ gradient: "linear-gradient(27.125deg,#000 0%,#fff 100%)" });
  expect(input.value).toBe("27.125");
});

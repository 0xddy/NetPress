import { render } from "preact";
import { act } from "preact/test-utils";
import { expect, it, vi } from "vitest";
import { ColorPicker } from "./ColorPicker";

it("纯色编辑从空值到透明色，支持格式、潜在色相、捕获拖动和可信复制反馈", async () => {
  const host = document.createElement("div");
  document.body.append(host);
  const change = vi.fn();
  const interactions = vi.fn();
  const clipboard = { writeText: vi.fn().mockResolvedValue(undefined) };
  const originalClipboard = Object.getOwnPropertyDescriptor(navigator, "clipboard");
  Object.defineProperty(navigator, "clipboard", { configurable: true, value: clipboard });
  const show = async (value?: string) => {
    await act(() => render(<ColorPicker value={value} onChange={change} onPointerInteraction={interactions} />, host));
  };
  const field = (label: string) =>
    host.querySelector<HTMLInputElement>(`input[aria-label="${label}"]:not([type="range"])`)!;
  const slider = (label: string) =>
    host.querySelector<HTMLDivElement>(`div[role="slider"][aria-label="${label}"]`)!;
  const format = async (value: string) => {
    await act(() => {
      const select = host.querySelector("select")!;
      select.value = value;
      select.dispatchEvent(new Event("change", { bubbles: true }));
    });
  };
  const input = async (label: string, value: string) => {
    await act(() => {
      field(label).value = value;
      field(label).dispatchEvent(new Event("input", { bubbles: true }));
    });
  };
  const key = async (element: Element, key: string, shiftKey = false) => {
    await act(() => {
      element.dispatchEvent(
        new KeyboardEvent("keydown", { key, shiftKey, bubbles: true, cancelable: true }),
      );
    });
  };
  const paste = async (text: string) => {
    const event = new Event("paste", { bubbles: true, cancelable: true });
    Object.defineProperty(event, "clipboardData", { value: { getData: () => text } });
    await act(() => {
      host.firstElementChild!.dispatchEvent(event);
    });
    return event.defaultPrevented;
  };
  const pointer = async (element: Element, type: string, x: number, y: number) => {
    const event = new MouseEvent(type, {
      bubbles: true,
      cancelable: true,
      clientX: x,
      clientY: y,
      button: 0,
    });
    Object.defineProperty(event, "pointerId", { value: 1 });
    await act(() => {
      element.dispatchEvent(event);
    });
  };
  try {
    await show();
    expect(field("十六进制颜色").value).toBe("FFFFFF");
    await format("rgb");
    await format("hsl");
    await format("hex");
    expect(change).not.toHaveBeenCalled();
    await show("var(--unknown-color)");
    expect(field("十六进制颜色").value).toBe("FFFFFF");
    expect(change).not.toHaveBeenCalled();

    await format("rgb");
    await input("Red", "32");
    await input("Alpha", "50");
    expect(change).toHaveBeenLastCalledWith("#20ffff80");
    await show("#20ffff80");
    await format("hex");
    expect(field("十六进制颜色").value).toBe("20FFFF80");
    change.mockClear();
    await input("十六进制颜色", "20FFZ");
    expect(field("十六进制颜色").value).toBe("20FFZ");
    expect(change).not.toHaveBeenCalled();
    await input("十六进制颜色", "12");
    expect(field("十六进制颜色").value).toBe("12");
    expect(change).not.toHaveBeenCalled();
    await input("十六进制颜色", "#0f08");
    expect(change).toHaveBeenLastCalledWith("#00ff0088");
    await input("十六进制颜色", "88336601");
    expect(change).toHaveBeenLastCalledWith("#88336601");
    await show("#88336688");
    expect(field("十六进制颜色").value).toBe("88336688");

    expect(await paste(" rgba(32, 255, 255, 0.5) ")).toBe(true);
    expect(host.querySelector("select")!.value).toBe("rgb");
    expect(field("Red").value).toBe("32");
    await key(field("Red"), "ArrowUp", true);
    expect(field("Red").value).toBe("40");
    await key(field("Red"), "ArrowDown");
    expect(field("Red").value).toBe("39");
    const redRange = host.querySelector<HTMLInputElement>('input[type="range"][aria-label="Red"]')!;
    expect([redRange.min, redRange.max, redRange.step]).toEqual(["0", "255", "1"]);
    await act(() => {
      redRange.value = "64";
      redRange.dispatchEvent(new Event("input", { bubbles: true }));
    });
    expect(field("Red").value).toBe("64");
    redRange.setPointerCapture = vi.fn();
    redRange.hasPointerCapture = () => false;
    await pointer(redRange, "pointerdown", 0, 0);
    await pointer(redRange, "pointercancel", 0, 0);
    await pointer(redRange, "lostpointercapture", 0, 0);
    expect(interactions.mock.calls).toEqual([[true], [false]]);
    expect(await paste("rebeccapurple")).toBe(true);
    expect(host.querySelector("select")!.value).toBe("rgb");
    expect(change).toHaveBeenLastCalledWith("#663399");
    change.mockClear();
    expect(await paste("invalid-color")).toBe(false);
    expect(change).not.toHaveBeenCalled();

    await paste("hsl(210, 80%, 50%)");
    expect(host.querySelector("select")!.value).toBe("hsl");
    await input("Lightness", "0");
    expect(field("Hue").value).toBe("210");
    expect(field("Saturation").value).toBe("80");
    await key(slider("Hue"), "ArrowRight");
    expect(field("Hue").value).toBe("228");
    await input("Lightness", "50");
    expect(field("Hue").value).toBe("228");
    expect(field("Saturation").value).toBe("80");
    await input("Lightness", "100");
    await key(slider("Hue"), "ArrowLeft");
    await input("Lightness", "50");
    expect(field("Hue").value).toBe("210");
    expect(field("Saturation").value).toBe("80");
    await paste("#ff0000");
    await key(slider("Color"), "ArrowLeft");
    expect(slider("Color").getAttribute("aria-valuetext")).toBe("Saturation 95%, Brightness 100%");
    await key(slider("Alpha"), "ArrowLeft");
    expect(slider("Alpha").getAttribute("aria-valuenow")).toBe("95");
    await key(slider("Alpha"), "ArrowUp");
    expect(slider("Alpha").getAttribute("aria-valuenow")).toBe("95");
    await key(slider("Alpha"), "ArrowLeft");
    await format("rgb");
    expect(field("Alpha").value).toBe("90");
    await paste("#33669966");
    await key(slider("Alpha"), "ArrowRight");
    expect(change).toHaveBeenLastCalledWith("#33669973");
    await paste("#ff0000");

    const plane = slider("Color");
    let captured = false;
    plane.setPointerCapture = vi.fn(() => {
      captured = true;
    });
    plane.hasPointerCapture = () => captured;
    plane.releasePointerCapture = vi.fn(() => {
      captured = false;
    });
    plane.getBoundingClientRect = () => new DOMRect(4, 0, 208, 216);
    await pointer(plane, "pointerdown", 108, 108);
    expect(captured).toBe(true);
    expect(document.activeElement).toBe(plane);
    await show("#0000ff");
    expect(slider("Hue").getAttribute("aria-valuenow")).toBe("0");
    await pointer(plane, "pointermove", 300, -50);
    expect(plane.getAttribute("aria-valuetext")).toBe("Saturation 100%, Brightness 100%");
    await pointer(plane, "pointermove", 108, 300);
    expect(plane.getAttribute("aria-valuetext")).toBe("Saturation 50%, Brightness 0%");
    await pointer(plane, "pointercancel", 108, 300);
    expect(captured).toBe(false);
    const calls = change.mock.calls.length;
    await pointer(plane, "pointermove", 300, 0);
    expect(change).toHaveBeenCalledTimes(calls);
    await key(plane, "ArrowUp");
    expect(plane.getAttribute("aria-valuetext")).toBe("Saturation 50%, Brightness 5%");
    await show("#00ff00");
    expect(slider("Hue").getAttribute("aria-valuenow")).toBe("120");

    await paste("#20ffff80");
    await format("rgb");
    vi.useFakeTimers();
    const copy = host.querySelector<HTMLButtonElement>("button")!;
    clipboard.writeText.mockRejectedValueOnce(new Error("denied"));
    await act(async () => {
      copy.click();
      await Promise.resolve();
    });
    expect(copy.getAttribute("aria-label")).toBe("复制");
    await act(async () => {
      copy.click();
      await Promise.resolve();
    });
    expect(clipboard.writeText).toHaveBeenLastCalledWith("rgba(32, 255, 255, 0.502)");
    expect(copy.getAttribute("aria-label")).toBe("已复制！");
    await act(() => {
      vi.advanceTimersByTime(2999);
    });
    expect(copy.getAttribute("aria-label")).toBe("已复制！");
    await act(() => {
      vi.advanceTimersByTime(1);
    });
    expect(copy.getAttribute("aria-label")).toBe("复制");
    expect(host.querySelector("[aria-live]")).toBeNull();
  } finally {
    render(null, host);
    host.remove();
    vi.useRealTimers();
    if (originalClipboard) Object.defineProperty(navigator, "clipboard", originalClipboard);
    else Reflect.deleteProperty(navigator, "clipboard");
  }
});

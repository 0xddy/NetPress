import { render } from "preact";
import { act } from "preact/test-utils";
import { expect, it, vi } from "vitest";
import { ImageCropStage } from "./ImageCropStage";
import { initialCrop, type CropAsset, type CropState } from "./image-editor";

it("同一裁剪场景支持指针连续调整、键盘比例约束、缩放与禁用", () => {
  const host = document.createElement("div");
  document.body.append(host);
  const measurement = vi
    .spyOn(HTMLElement.prototype, "getBoundingClientRect")
    .mockReturnValue({ width: 648, height: 496 } as DOMRect);
  const asset: CropAsset = {
    id: 1,
    url: "/lake.png",
    mimeType: "image/png",
    title: "湖",
    alt: "",
    fileName: "lake.png",
    width: 1200,
    height: 800,
    size: 100,
    createdAt: "2026-11-03T00:00:00Z",
    attachedTo: null,
  };
  let state: CropState = {
    ...initialCrop,
    aspect: "1:1",
    rect: { x: 0.2, y: 0.2, width: 0.4, height: 0.6 },
  };
  let disabled = false;
  const onChange = vi.fn((next: CropState) => {
    state = next;
    paint();
  });
  const paint = () =>
    render(
      <ImageCropStage asset={asset} state={state} disabled={disabled} onChange={onChange} />,
      host,
    );
  const pointer = (element: HTMLElement, type: string, x: number, y: number) => {
    const event = new MouseEvent(type, {
      bubbles: true,
      cancelable: true,
      button: 0,
      clientX: x,
      clientY: y,
    });
    Object.defineProperty(event, "pointerId", { value: 1 });
    act(() => {
      element.dispatchEvent(event);
    });
  };
  try {
    act(paint);
    const frame = host.querySelector<HTMLElement>(".npe-image-stage__frame")!;
    // Preact 11 不替数值 style 补 px；必须核对有效 CSS 尺寸，不能只依赖布局桩。
    expect(frame.style.width).toBe("600px");
    expect(frame.style.height).toBe("400px");
    const image = host.querySelector<HTMLImageElement>(".npe-image-stage__preview img")!;
    expect(image.style.width).toBe("600px");
    expect(image.style.height).toBe("400px");
    expect(Number.parseFloat(getComputedStyle(frame).width)).toBeGreaterThan(24);
    expect(Number.parseFloat(getComputedStyle(frame).height)).toBeGreaterThan(24);
    frame.getBoundingClientRect = () => ({ width: 600, height: 400 }) as DOMRect;
    const handle = host.querySelector<HTMLButtonElement>(".npe-image-stage__handle--se")!;
    handle.setPointerCapture = vi.fn();
    handle.hasPointerCapture = () => false;
    pointer(handle, "pointerdown", 0, 0);
    pointer(handle, "pointermove", 30, 20);
    pointer(handle, "pointermove", 60, 40);
    pointer(handle, "pointerup", 60, 40);
    expect(onChange.mock.calls).toHaveLength(2);
    expect(onChange.mock.calls[0]).toHaveLength(2);
    expect((onChange.mock.calls[0] as unknown[])[1]).toBe(false);
    expect((onChange.mock.calls[1] as unknown[])[1]).toBe(true);
    expect((state.rect.width * asset.width) / (state.rect.height * asset.height)).toBeCloseTo(1);
    const priorWidth = state.rect.width;
    act(() => {
      handle.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowLeft", bubbles: true }));
    });
    expect(state.rect.width).toBeLessThan(priorWidth);
    expect((state.rect.width * asset.width) / (state.rect.height * asset.height)).toBeCloseTo(1);
    const crop = host.querySelector<HTMLElement>(".npe-image-stage__crop")!;
    act(() => {
      crop.dispatchEvent(new KeyboardEvent("keydown", { key: "+", bubbles: true }));
    });
    expect(state.zoom).toBeCloseTo(1.1);
    expect(host.querySelector('input[type="number"]')).toBeNull();
    const range = host.querySelector<HTMLInputElement>('input[type="range"]')!;
    expect([range.min, range.max, range.step]).toEqual(["-45", "45", "0.1"]);
    expect(range.getAttribute("aria-valuetext")).toBe("0°");
    expect(host.querySelectorAll(".npe-image-stage__tick")).toHaveLength(91);
    expect(host.querySelectorAll(".npe-image-stage__tick--major")).toHaveLength(7);
    const ruler = host.querySelector<HTMLElement>(".npe-image-stage__ruler")!;
    ruler.setPointerCapture = vi.fn();
    ruler.hasPointerCapture = () => false;
    pointer(ruler, "pointerdown", 100, 0);
    pointer(ruler, "pointermove", 70, 0);
    pointer(ruler, "pointerup", 70, 0);
    expect(state.straighten).toBe(5);
    expect(range.getAttribute("aria-valuetext")).toBe("5°");
    expect(host.querySelector<SVGElement>(".npe-image-stage__ticks")!.style.transform).toContain("30px");
    const rulerKey = new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true, cancelable: true });
    act(() => { range.dispatchEvent(rulerKey); });
    expect(rulerKey.defaultPrevented).toBe(true);
    expect(state.straighten).toBe(5.1);
    expect(range.getAttribute("aria-valuetext")).toBe("5.1°");
    act(() => { range.value = "-45"; range.dispatchEvent(new Event("input", { bubbles: true })); });
    expect(state.straighten).toBe(-45);
    act(() => { range.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowLeft", bubbles: true, cancelable: true })); });
    expect(state.straighten).toBe(-45);
    const escape = new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true });
    act(() => {
      crop.dispatchEvent(escape);
    });
    expect(escape.defaultPrevented).toBe(false);
    disabled = true;
    act(paint);
    const calls = onChange.mock.calls.length;
    act(() => {
      crop.dispatchEvent(new KeyboardEvent("keydown", { key: "+", bubbles: true }));
    });
    pointer(handle, "pointerdown", 0, 0);
    pointer(handle, "pointermove", 80, 80);
    expect(onChange.mock.calls).toHaveLength(calls);
    expect(handle.disabled).toBe(true);
    expect(range.disabled).toBe(true);
    pointer(ruler, "pointerdown", 0, 0);
    pointer(ruler, "pointermove", 60, 0);
    act(() => { range.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true, cancelable: true })); });
    expect(onChange.mock.calls).toHaveLength(calls);
  } finally {
    act(() => render(null, host));
    host.remove();
    measurement.mockRestore();
  }
});

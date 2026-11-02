import { render } from "preact";
import { act } from "preact/test-utils";
import { expect, it, vi } from "vitest";
import { GradientRow } from "./GradientRow";
import { parseGradient } from "../../schema/gradient";
import { setTranslations } from "@netpress/editor-sdk";

it("梯度侧栏只在编辑时写入，完整支持色标、透明度、类型、角度、预设和绑定禁用", async () => {
  const host = document.createElement("div");
  const canvas = document.createElement("div");
  canvas.className = "npe-doc";
  canvas.style.setProperty(
    "--wp--preset--gradient--old",
    "linear-gradient(45deg,#fff 0%,#000 100%)",
  );
  document.body.append(host, canvas);
  const changes = vi.fn();
  let preset: string | null = null,
    custom: string | null = null,
    disabled = false;
  const palette = [
    { slug: "sunset", name: "Sunset", value: "linear-gradient(30deg,#f00 0%,#00f 100%)" },
  ];
  const show = () =>
    render(
      <GradientRow
        id="gradient"
        preset={preset}
        custom={custom}
        palette={palette}
        disabled={disabled}
        onChange={(p, c) => {
          changes(p, c);
          preset = p;
          custom = c;
          show();
        }}
      />,
      host,
    );
  const click = async (element: HTMLElement) => act(() => element.click());
  const key = async (element: Element, key: string) =>
    act(() => {
      element.dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true, cancelable: true }));
    });
  const track = () => document.querySelector<HTMLElement>(".npe-gradient__track")!;
  const stops = () => [...document.querySelectorAll<HTMLButtonElement>(".npe-gradient__stop")];
  const anchor = () => host.querySelector<HTMLButtonElement>("#gradient")!;
  const hex = () =>
    document.querySelector<HTMLInputElement>('.npe-gradient__picker input[type="text"]')!;
  const input = async (element: HTMLInputElement, value: string) =>
    act(() => {
      element.value = value;
      element.dispatchEvent(new Event("input", { bubbles: true }));
    });
  const pointer = async (element: Element, type: string, x: number) => {
    const event = new MouseEvent(type, { bubbles: true, clientX: x, button: 0 });
    Object.defineProperty(event, "pointerId", { value: 1 });
    await act(() => {
      element.dispatchEvent(event);
    });
  };
  try {
    setTranslations({
      locale: "zh-CN",
      domains: {
        netpress: { messages: { "GradientRow.Stop": "渐变控制点位于位置 {0}%，颜色代码为 {1}。" } },
      },
    });
    await act(show);
    await click(anchor());
    expect(stops()).toHaveLength(2);
    expect(document.activeElement).toBe(stops()[0]);
    expect(document.querySelector(".npe-gradient__dial")!.getAttribute("aria-valuenow")).toBe("0");
    expect(stops()[0]!.getAttribute("aria-label")).toBe(
      "渐变控制点位于位置 0%，颜色代码为 rgba(6,147,227,1)。",
    );
    expect(document.querySelector<HTMLInputElement>(".npe-gradient__angle input")!.value).toBe("");
    expect(changes).not.toHaveBeenCalled();
    await click(document.querySelector<HTMLButtonElement>(".npe-gradient__add")!);
    expect(hex()).toBeTruthy();
    expect(stops()).toHaveLength(2);
    expect(changes).not.toHaveBeenCalled();
    await key(hex(), "Escape");
    expect(document.querySelector(".npe-gradient__picker")).toBeNull();
    expect(document.activeElement).toBe(document.querySelector(".npe-gradient__add"));
    await click(document.querySelector<HTMLButtonElement>(".npe-gradient__add")!);
    await input(hex(), "ff000080");
    expect(stops()).toHaveLength(3);
    expect(parseGradient(custom)?.stops[1]?.color).toBe("rgba(255,0,0,0.502)");
    await key(hex(), "Escape");
    await key(stops()[1]!, "ArrowRight");
    expect(parseGradient(custom)?.stops[1]?.position).toBe(60);
    await key(stops()[1]!, "Delete");
    expect(stops()).toHaveLength(2);
    const first = stops()[0]!;
    Object.assign(first, { setPointerCapture: vi.fn() });
    vi.spyOn(track(), "getBoundingClientRect").mockReturnValue({ left: 0, width: 200 } as DOMRect);
    await pointer(first, "pointerdown", 20);
    await pointer(first, "pointermove", 60);
    await pointer(first, "pointerup", 60);
    expect(parseGradient(custom)?.stops[0]?.position).toBe(25);
    const type = document.querySelector<HTMLSelectElement>(".npe-gradient__type select")!;
    await act(() => {
      type.value = "radial";
      type.dispatchEvent(new Event("change", { bubbles: true }));
    });
    expect(parseGradient(custom)?.type).toBe("radial");
    expect(document.querySelector(".npe-gradient__angle")).toBeNull();
    await act(() => {
      type.value = "linear";
      type.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await input(document.querySelector<HTMLInputElement>(".npe-gradient__angle input")!, "210");
    expect(parseGradient(custom)?.angle).toBe(210);
    await key(document.querySelector(".npe-gradient__dial")!, "ArrowRight");
    expect(parseGradient(custom)?.angle).toBe(211);
    await click(document.querySelector<HTMLButtonElement>(".npe-gradient__preset")!);
    expect(changes).toHaveBeenLastCalledWith("sunset", null);
    await key(document.querySelector(".npe-gradient__dial")!, "ArrowRight");
    expect(changes.mock.lastCall?.[0]).toBeNull();
    expect(parseGradient(custom)?.angle).toBe(31);
    await key(document.querySelector(".npe-gradient__dial")!, "Escape");
    expect(document.activeElement).toBe(anchor());
    await click(host.querySelector<HTMLButtonElement>(".npe-color-row__reset")!);
    expect(changes).toHaveBeenLastCalledWith(null, null);
    preset = "old";
    await act(show);
    await click(anchor());
    expect(document.querySelector<HTMLInputElement>(".npe-gradient__angle input")!.value).toBe(
      "45",
    );
    const count = changes.mock.calls.length;
    disabled = true;
    await act(show);
    expect(anchor().disabled).toBe(true);
    expect(document.querySelector(".npe-gradient")).toBeNull();
    expect(changes).toHaveBeenCalledTimes(count);
    disabled = false;
    preset = null;
    custom = 'url("https://invalid.test/side-channel")';
    await act(show);
    expect(
      host.querySelector<HTMLElement>(".npe-color-row__swatch")!.style.background,
    ).not.toContain("url");
  } finally {
    setTranslations(undefined);
    await act(() => render(null, host));
    host.remove();
    canvas.remove();
  }
});

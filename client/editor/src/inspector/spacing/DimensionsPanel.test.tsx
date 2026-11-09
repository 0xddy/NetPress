import { render } from "preact";
import { act } from "preact/test-utils";
import { expect, it, vi } from "vitest";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { BINDINGS_ATTR, buildSchema, nodeName } from "../../schema/schema";
import { DimensionsPanel } from "./DimensionsPanel";
import type { ThemePalette } from "../controls/types";

it("同一编辑场景中视图切换不写值，实际编辑单补丁迁移，未知值和绑定保留", async () => {
  const host = document.createElement("div");
  document.body.append(host);
  const group: BlockDefinition = {
    ...CORE_BLOCKS.find((item) => item.name === "core/group")!,
    supports: { padding: true, margin: ["top", "bottom"], layout: true, blockGap: true },
  };
  const paragraph: BlockDefinition = {
    ...CORE_BLOCKS.find((item) => item.name === "core/paragraph")!,
    supports: { padding: true, margin: ["top", "bottom", "left", "right"] },
  };
  const buttons = CORE_BLOCKS.find((item) => item.name === "core/buttons")!;
  const childButton = CORE_BLOCKS.find((item) => item.name === "core/button")!;
  const cover = CORE_BLOCKS.find((item) => item.name === "core/cover")!;
  const image = CORE_BLOCKS.find((item) => item.name === "core/image")!;
  const schema = buildSchema([group, paragraph, buttons, childButton, cover, image]);
  const palette: ThemePalette = {
    colors: [],
    fontSizes: [],
    spacing: [
      { slug: "20", name: "小", value: "2em" },
      { slug: "30", name: "中", value: "24px" },
    ],
  };
  let attrs: Record<string, unknown> = { id: "group", padding: "20" };
  let definition = group;
  let currentPalette = palette;
  let disabled = false;
  const announce = vi.fn();
  const change = vi.fn((patch: Readonly<Record<string, unknown>>, _separateHistory?: boolean) => {
    attrs = { ...attrs, ...patch };
  });
  const show = async () => {
    await act(() =>
      render(
        <DimensionsPanel
          definition={definition}
          node={schema.nodes[nodeName(definition.name)]!.create(attrs)}
          palette={currentPalette}
          prefix="test"
          disabled={disabled}
          announce={announce}
          onChange={change}
        />,
        host,
      ),
    );
  };
  const button = (label: string) =>
    document.querySelector<HTMLButtonElement>(`button[aria-label="${label}"]`)!;
  const click = async (element: HTMLElement) => {
    await act(() => element.click());
  };
  const row = (label: string) =>
    host
      .querySelector<HTMLInputElement>(`input[type="range"][aria-label="${label}"]`)!
      .closest<HTMLElement>(".npe-spacing-row")!;
  const input = async (element: HTMLInputElement, value: string) => {
    await act(() => {
      element.value = value;
      element.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await show();
  };
  const key = async (element: HTMLElement, key: string) => {
    await act(() => {
      element.dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true, cancelable: true }));
    });
    await show();
  };
  const menu = (label: string) => button(label);
  try {
    await show();
    expect(host.querySelector("section.npe-dimensions h2")?.textContent).toBe("尺寸");
    expect([...host.querySelectorAll("fieldset legend")].map((item) => item.textContent)).toEqual([
      "内边距",
      "外边距",
      "区块间距",
    ]);
    expect(host.querySelectorAll(".npe-spacing-row")).toHaveLength(4);
    expect(row("区块间距").querySelector(".npe-spacing-row__icon")).toBeNull();
    expect(row("区块间距").querySelector("input")!.name).toBe("区块间距");
    await click(button("尺寸 选项"));
    expect(menu("区块间距").getAttribute("aria-disabled")).toBe("true");
    expect(menu("区块间距").getAttribute("aria-checked")).toBe("true");
    await click(button("尺寸 选项"));
    await key(row("区块间距").querySelector("input")!, "End");
    expect(change.mock.lastCall![0]).toEqual({ blockGap: "30", customBlockGap: null });
    await click(row("区块间距").querySelector("button")!);
    await input(row("区块间距").querySelector<HTMLInputElement>('input[type="number"]')!, "0");
    expect(change.mock.lastCall![0]).toEqual({ blockGap: null, customBlockGap: "0" });
    await input(row("区块间距").querySelector<HTMLInputElement>('input[type="number"]')!, "");
    expect(change.mock.lastCall![0]).toEqual({ blockGap: null, customBlockGap: null });
    await key(row("区块间距").querySelector<HTMLInputElement>('input[type="number"]')!, "ArrowUp");
    await click(button("尺寸 选项"));
    await click(menu("重置 区块间距"));
    await show();
    expect(attrs.customBlockGap).toBeNull();
    await click(button("尺寸 选项"));
    change.mockClear();
    await click(button("各边分别调整"));
    await click(button("各边统一调整"));
    await click(row("垂直 内边距").querySelector("button")!);
    expect(row("垂直 内边距").querySelector<HTMLInputElement>('input[type="number"]')!.value).toBe(
      "2",
    );
    expect(change).not.toHaveBeenCalled();
    const unit = row("垂直 内边距").querySelector("select")!;
    await act(() => {
      unit.value = "px";
      unit.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await show();
    expect(change).toHaveBeenCalledTimes(1);
    expect(change.mock.lastCall![0]).toEqual({
      padding: null,
      paddingTop: null,
      customPaddingTop: "2px",
      paddingBottom: null,
      customPaddingBottom: "2px",
      paddingLeft: "20",
      customPaddingLeft: null,
      paddingRight: "20",
      customPaddingRight: null,
    });
    await key(row("水平 内边距").querySelector("input")!, "Home");
    expect(change.mock.lastCall![0]).toEqual({
      paddingLeft: null,
      customPaddingLeft: "0",
      paddingRight: null,
      customPaddingRight: "0",
    });
    expect(row("水平 内边距").querySelector('input[type="number"]')).toBeNull();
    await click(row("垂直 外边距").querySelector("button")!);
    const margin = row("垂直 外边距").querySelector<HTMLInputElement>('input[type="number"]')!;
    const range = row("垂直 外边距").querySelector<HTMLInputElement>('input[type="range"]')!;
    expect(margin.getAttribute("min")).toBeNull();
    expect([range.min, range.max, range.step]).toEqual(["0", "300", "1"]);
    await input(margin, "-24");
    expect(change.mock.lastCall![0]).toEqual({
      marginTop: null,
      customMarginTop: "-24px",
      marginBottom: null,
      customMarginBottom: "-24px",
    });
    await input(row("垂直 外边距").querySelector<HTMLInputElement>('input[type="number"]')!, "");
    expect(change.mock.lastCall![0]).toEqual({
      marginTop: null,
      customMarginTop: null,
      marginBottom: null,
      customMarginBottom: null,
    });
    await input(row("垂直 内边距").querySelector<HTMLInputElement>('input[type="number"]')!, "450");
    expect(attrs.customPaddingTop).toBe("450px");
    const paddingUnit = row("垂直 内边距").querySelector("select")!;
    await act(() => {
      paddingUnit.value = "em";
      paddingUnit.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await show();
    expect(attrs.customPaddingTop).toBe("450em");
    await click(button("尺寸 选项"));
    await click(menu("重置 内边距"));
    await show();
    expect(document.querySelector('[role="menu"]')).not.toBeNull();
    expect(menu("内边距").getAttribute("aria-disabled")).toBe("true");
    expect(host.querySelectorAll("fieldset")).toHaveLength(3);
    expect(
      Object.entries(attrs).some(
        ([key, value]) => key.startsWith("customPadding") && value != null,
      ),
    ).toBe(false);
    await click(menu("尺寸 选项"));

    attrs = {
      id: "bound",
      customPaddingTop: "17px",
      marginTop: "unknown",
      customMarginBottom: "-3px",
      [BINDINGS_ATTR]: {
        customPaddingLeft: { source: "test" },
        marginTop: { source: "test" },
        customBlockGap: { source: "test" },
      },
      blockGap: "20",
    };
    await show();
    expect(
      [...host.querySelectorAll<HTMLInputElement>('fieldset[aria-label="内边距"] input')].every(
        (item) => item.disabled,
      ),
    ).toBe(true);
    expect(
      [
        ...row("区块间距").querySelectorAll<HTMLInputElement | HTMLButtonElement>("input, button"),
      ].every((item) => item.disabled),
    ).toBe(true);
    const boundMargin = host.querySelector('fieldset[aria-label="外边距"]')!;
    expect(
      boundMargin.querySelector<HTMLInputElement>('input[aria-label="顶部 外边距"]')!.disabled,
    ).toBe(true);
    expect(
      boundMargin.querySelector<HTMLInputElement>('input[aria-label="底部 外边距"]')!.disabled,
    ).toBe(false);
    change.mockClear();
    await click(button("尺寸 选项"));
    await click(
      [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(
        (item) => item.textContent === "重置全部",
      )!,
    );
    await show();
    expect(change.mock.lastCall![0]).toEqual({ marginBottom: null, customMarginBottom: null });
    expect(attrs.customPaddingTop).toBe("17px");
    expect(attrs.marginTop).toBe("unknown");
    expect(attrs.blockGap).toBe("20");
    expect(host.querySelectorAll("fieldset")).toHaveLength(3);
    expect(announce).toHaveBeenLastCalledWith("全部选项已重置");
    await click(button("尺寸 选项"));

    attrs = { id: "unknown", paddingTop: "unknown", customPaddingBottom: "calc(1em + 2px)" };
    await show();
    change.mockClear();
    expect(row("顶部 内边距").querySelector("input")!.getAttribute("aria-valuetext")).toBe(
      "unknown",
    );
    expect(row("顶部 内边距").querySelector(".npe-spacing-row__unresolved")?.textContent).toBe(
      "unknown",
    );
    await click(row("顶部 内边距").querySelector("button")!);
    expect(row("顶部 内边距").querySelector<HTMLInputElement>('input[type="text"]')!.value).toBe(
      "unknown",
    );
    expect(row("底部 内边距").querySelector<HTMLInputElement>('input[type="text"]')!.value).toBe(
      "calc(1em + 2px)",
    );
    expect(change).not.toHaveBeenCalled();
    await click(row("顶部 内边距").querySelector("button")!);
    expect(attrs.paddingTop).toBe("unknown");
    expect(change).not.toHaveBeenCalled();
    await act(() => {
      row("顶部 内边距").querySelector("input")!.dispatchEvent(
        new PointerEvent("pointerup", { bubbles: true, isPrimary: true, pointerType: "touch" }),
      );
    });
    await show();
    expect(attrs.customPaddingTop).toBe("0");
    change.mockClear();

    attrs = { id: "many" };
    currentPalette = {
      ...palette,
      spacing: Array.from({ length: 8 }, (_, index) => ({
        slug: `size-${index}`,
        name: `尺寸 ${index}`,
        value: `${index + 1}px`,
      })),
    };
    await show();
    const presetRow = row("垂直 内边距");
    const presetRange = presetRow.querySelector<HTMLInputElement>('input[type="range"]')!;
    expect(presetRow.querySelectorAll(".npe-spacing-row__marks i")).toHaveLength(9);
    expect([presetRange.min, presetRange.max, presetRange.step, presetRange.value]).toEqual([
      "0", "8", "1", "0",
    ]);
    expect(presetRange.getAttribute("aria-valuetext")).toBe("无");
    expect(change).not.toHaveBeenCalled();
    await key(presetRange, "End");
    expect(presetRange.getAttribute("aria-valuetext")).toBe("尺寸 7");
    await input(presetRange, "1");
    expect(change.mock.lastCall![0]).toEqual({
      paddingTop: "size-0",
      customPaddingTop: null,
      paddingBottom: "size-0",
      customPaddingBottom: null,
    });
    await key(presetRange, "Home");
    expect(presetRange.getAttribute("aria-valuetext")).toBe("无");
    expect(attrs.customPaddingTop).toBe("0");

    definition = cover;
    attrs = { id: "cover", minHeight: "180px" };
    change.mockClear();
    await show();
    const ratio = host.querySelector<HTMLSelectElement>("#test-container-ratio")!;
    const minimumHeight = () =>
      row("最小高度").querySelector<HTMLInputElement>('input[type="number"]')!;
    expect(ratio.value).toBe("auto");
    expect(minimumHeight().value).toBe("180");
    expect(change).not.toHaveBeenCalled();
    await act(() => {
      ratio.value = "16/9";
      ratio.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await show();
    expect(change).toHaveBeenLastCalledWith({ aspectRatio: "16/9" }, true);
    await click(button("尺寸 选项"));
    await click(menu("重置 纵横比"));
    await show();
    expect(change).toHaveBeenLastCalledWith({ aspectRatio: null }, true);
    expect(ratio.value).toBe("auto");
    expect(minimumHeight().value).toBe("180");
    await click(button("尺寸 选项"));

    definition = paragraph;
    attrs = { id: "text" };
    currentPalette = { ...palette, spacing: [] };
    await show();
    expect(host.querySelector("fieldset")).toBeNull();
    const describedBy = button("尺寸 选项").getAttribute("aria-describedby");
    expect(document.getElementById(describedBy!)?.textContent).toBe("当前全部选项已隐藏");
    expect(
      document.getElementById(describedBy!)?.classList.contains("npe-sb-visually-hidden"),
    ).toBe(true);
    expect(button("尺寸 选项").querySelector("path")?.getAttribute("d")).toBe(
      "M11 12.5V17.5H12.5V12.5H17.5V11H12.5V6H11V11H6V12.5H11Z",
    );
    await click(button("尺寸 选项"));
    await click(menu("显示 内边距"));
    expect(button("尺寸 选项").getAttribute("aria-describedby")).toBeNull();
    expect(row("垂直 内边距").querySelector('input[type="number"]')).not.toBeNull();
    expect(row("垂直 内边距").querySelector("button")).toBeNull();

    definition = buttons;
    attrs = { id: "buttons", buttonGap: { top: "var:preset|spacing|20", left: "16px" } };
    currentPalette = palette;
    await show();
    expect([...host.querySelectorAll("fieldset legend")].map((item) => item.textContent))
      .toEqual(["内边距", "外边距", "区块间距"]);
    expect(row("垂直 区块间距").querySelector("input")!.getAttribute("aria-valuetext")).toBe("小");
    await key(row("垂直 区块间距").querySelector("input")!, "End");
    expect(attrs.buttonGap).toEqual({ top: "var:preset|spacing|30", left: "16px" });
    await input(row("水平 区块间距").querySelector<HTMLInputElement>('input[type="number"]')!, "0");
    expect(attrs.buttonGap).toEqual({ top: "var:preset|spacing|30", left: "0" });
    await input(row("水平 区块间距").querySelector<HTMLInputElement>('input[type="number"]')!, "");
    expect(attrs.buttonGap).toEqual({ top: "var:preset|spacing|30" });
    await click(row("垂直 区块间距").querySelector("button")!);
    await input(row("垂直 区块间距").querySelector<HTMLInputElement>('input[type="number"]')!, "");
    expect(attrs.buttonGap).toBeNull();
    attrs = {
      id: "buttons",
      buttonGap: { top: "12px", left: "var:preset|spacing|unknown" },
      [BINDINGS_ATTR]: { buttonGap: { source: "test" } },
    };
    await show();
    change.mockClear();
    expect(
      [...row("垂直 区块间距").closest("fieldset")!.querySelectorAll<HTMLInputElement>("input")].every(
        (item) => item.disabled,
      ),
    ).toBe(true);
    await key(row("垂直 区块间距").querySelector("input")!, "End");
    expect(change).not.toHaveBeenCalled();

    definition = childButton;
    attrs = { id: "button", buttonWidth: "var:preset|dimension|25" };
    await show();
    expect(row("宽度").querySelector("input")!.getAttribute("aria-valuetext")).toBe("25");
    await key(row("宽度").querySelector("input")!, "End");
    expect(attrs.buttonWidth).toBe("var:preset|dimension|100");
    change.mockClear();
    await click(row("宽度").querySelector("button")!);
    expect(change).not.toHaveBeenCalled();
    expect(row("宽度").querySelector<HTMLInputElement>('input[type="number"]')!.value).toBe("100");
    await input(row("宽度").querySelector<HTMLInputElement>('input[type="number"]')!, "40");
    expect(attrs.buttonWidth).toBe("40%");
    const widthUnit = row("宽度").querySelector("select")!;
    await act(() => {
      widthUnit.value = "px";
      widthUnit.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await show();
    await input(row("宽度").querySelector<HTMLInputElement>('input[type="number"]')!, "180");
    expect(attrs.buttonWidth).toBe("180px");
    await input(row("宽度").querySelector<HTMLInputElement>('input[type="number"]')!, "0");
    expect(attrs.buttonWidth).toBe("0px");
    await act(() => {
      widthUnit.value = "%";
      widthUnit.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await show();
    expect(attrs.buttonWidth).toBe("0%");
    await input(row("宽度").querySelector<HTMLInputElement>('input[type="number"]')!, "");
    expect(attrs.buttonWidth).toBeNull();
    await click(row("宽度").querySelector("button")!);
    await key(row("宽度").querySelector("input")!, "Home");
    expect(attrs.buttonWidth).toBe("0");
    attrs = { ...attrs, [BINDINGS_ATTR]: { buttonWidth: { source: "test" } } };
    await show();
    expect(row("宽度").querySelector<HTMLInputElement>("input")!.disabled).toBe(true);
    attrs = { id: "button", buttonWidth: "40%" };
    disabled = true;
    await show();
    change.mockClear();
    await key(row("宽度").querySelector("input")!, "End");
    expect(change).not.toHaveBeenCalled();

    // 保持展开的重置菜单在变为不可用后仍保留焦点，Escape 才能退出并返回开关。
    definition = group;
    attrs = { id: "reset-focus", customPaddingTop: "17px" };
    disabled = false;
    await show();
    const resetToggle = button("尺寸 选项");
    await click(resetToggle);
    const resetItem = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')]
      .find((item) => item.textContent === "重置全部")!;
    resetItem.focus();
    await click(resetItem);
    await show();
    expect(resetItem.disabled).toBe(false);
    expect(resetItem.getAttribute("aria-disabled")).toBe("true");
    expect(document.activeElement).toBe(resetItem);
    await key(resetItem, "Escape");
    expect(document.querySelector(".npe-c-popover")).toBeNull();
    expect(document.activeElement).toBe(resetToggle);

    // 图片菜单在窗口切换时重定位；普通区块继续使用原有弹层尺寸和位置。
    const media = Object.assign(new EventTarget(), { matches: false });
    vi.stubGlobal(
      "matchMedia",
      vi.fn(() => media),
    );
    vi.stubGlobal("innerWidth", 1440);
    const rect = vi
      .spyOn(HTMLElement.prototype, "getBoundingClientRect")
      .mockImplementation(function (this: HTMLElement) {
        return this.classList.contains("npe-c-popover")
          ? new DOMRect(0, 0, 240, 200)
          : new DOMRect(window.innerWidth - 40, 300, 24, 24);
      });
    try {
      definition = image;
      attrs = { id: "image-menu", customMarginTop: "17px" };
      disabled = false;
      await show();
      change.mockClear();
      const toggle = button("尺寸 选项");
      await click(toggle);
      const popover = () => document.querySelector<HTMLElement>(".npe-c-popover")!;
      expect(popover().classList.contains("npe-image-media-menu")).toBe(true);
      expect(popover().querySelector<HTMLElement>(".npe-c-popover__content")!.style.width).toBe(
        "240px",
      );
      expect([popover().style.left, popover().style.top]).toEqual(["901px", "300px"]);
      await act(() => {
        vi.stubGlobal("innerWidth", 390);
        media.matches = true;
        media.dispatchEvent(new Event("change"));
      });
      expect([popover().style.left, popover().style.top]).toEqual(["134px", "337px"]);
      expect(change).not.toHaveBeenCalled();
      await key(popover(), "Escape");
      expect(document.querySelector(".npe-c-popover")).toBeNull();
      expect(document.activeElement).toBe(toggle);

      definition = paragraph;
      attrs = { id: "ordinary-menu" };
      await show();
      await click(button("尺寸 选项"));
      expect(popover().classList.contains("npe-image-media-menu")).toBe(false);
      expect(popover().querySelector<HTMLElement>(".npe-c-popover__content")!.style.width).toBe("");
      expect(popover().classList.contains("is-from-bottom")).toBe(true);
    } finally {
      rect.mockRestore();
      vi.unstubAllGlobals();
    }
  } finally {
    await act(() => render(null, host));
    host.remove();
  }
});

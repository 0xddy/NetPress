import { render } from "preact";
import { act } from "preact/test-utils";
import { expect, it, vi } from "vitest";
import { CORE_BLOCKS, type BlockDefinition } from "../../schema/definitions";
import { BINDINGS_ATTR, EXTRA_ATTRS, buildSchema, nodeName } from "../../schema/schema";
import type { ThemePalette } from "../controls/types";
import { DimensionsPanel } from "./DimensionsPanel";

it("同一画布中最小尺寸独立显隐、六单位编辑和重置保留绑定与未来元数据", async () => {
  const host = document.createElement("div");
  document.body.append(host);
  const group = CORE_BLOCKS.find((item) => item.name === "core/group")!;
  const plugin: BlockDefinition = { ...group, name: "test/minimum", supports: { minHeight: true } };
  const schema = buildSchema([group, plugin]);
  const palette: ThemePalette = { colors: [], fontSizes: [], spacing: [] };
  let definition = group;
  let attrs: Record<string, unknown> = {
    id: "group",
    [EXTRA_ATTRS]: { aspectRatio: "16/9", future: "keep" },
  };
  const change = vi.fn((patch: Readonly<Record<string, unknown>>, _separateHistory?: boolean) => {
    attrs = { ...attrs, ...patch };
  });
  const show = async () => {
    await act(() =>
      render(
        <DimensionsPanel
          definition={definition}
          node={schema.nodes[nodeName(definition.name)]!.create(attrs)}
          palette={palette}
          prefix="minimum"
          announce={() => {}}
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
    await show();
  };
  const field = (label: string) =>
    host.querySelector<HTMLFieldSetElement>(`fieldset[aria-label="${label}"]`)!;
  const number = (label: string) =>
    field(label).querySelector<HTMLInputElement>('input[type="number"]')!;
  const range = (label: string) =>
    field(label).querySelector<HTMLInputElement>('input[type="range"]')!;
  const input = async (element: HTMLInputElement, value: string) => {
    await act(() => {
      element.value = value;
      element.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await show();
  };
  const unit = async (label: string, value: string) => {
    const select = field(label).querySelector("select")!;
    await act(() => {
      select.value = value;
      select.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await show();
  };
  const resetAll = () =>
    [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(
      (item) => item.textContent === "重置全部",
    )!;
  try {
    await show();
    expect(field("最小高度")).toBeNull();
    expect(field("最小宽度")).toBeNull();
    await click(button("尺寸 选项"));
    await click(button("显示 最小高度"));
    await click(button("显示 最小宽度"));
    expect(document.querySelector('[role="menu"]')).not.toBeNull();
    expect([...host.querySelectorAll("legend")].map((item) => item.textContent)).toEqual([
      "内边距",
      "外边距",
      "区块间距",
      "最小高度",
      "最小宽度",
    ]);
    expect(
      field("最小高度").querySelector(".npe-spacing-row__icon, button, .npe-spacing-row__marks"),
    ).toBeNull();
    expect([...field("最小高度").querySelectorAll("option")].map((item) => item.value)).toEqual([
      "px",
      "%",
      "em",
      "rem",
      "vw",
      "vh",
    ]);
    await unit("最小高度", "em");
    expect(change).not.toHaveBeenCalled();
    expect([range("最小高度").max, range("最小高度").step]).toEqual(["50", "0.01"]);
    await input(number("最小高度"), "12");
    expect(change).toHaveBeenLastCalledWith({ minHeight: "12em" });
    await input(number("最小宽度"), "1320");
    expect(number("最小宽度").max).toBe("");
    expect(number("最小宽度").min).toBe("0");
    expect(range("最小宽度").max).toBe("1000");
    expect(range("最小宽度").value).toBe("1000");
    expect(attrs.minWidth).toBe("1320px");
    expect(range("最小宽度").parentElement!.style.getPropertyValue("--npe-spacing-progress")).toBe(
      "100%",
    );
    expect(field("最小宽度").querySelector(".npe-spacing-row__tooltip")?.textContent).toBe("1000");
    const count = change.mock.calls.length;
    await input(number("最小高度"), "-1");
    expect(change).toHaveBeenCalledTimes(count);
    await act(() => {
      number("最小高度").dispatchEvent(
        new KeyboardEvent("keydown", {
          key: "ArrowUp",
          shiftKey: true,
          bubbles: true,
          cancelable: true,
        }),
      );
    });
    await show();
    expect(attrs.minHeight).toBe("12.1em");
    for (const value of ["px", "%", "em", "rem", "vw", "vh"]) {
      await unit("最小高度", value);
      expect(attrs.minHeight).toBe(`12.1${value}`);
      expect([range("最小高度").min, range("最小高度").max, range("最小高度").step]).toEqual([
        "0",
        value === "px" ? "1000" : ["em", "rem"].includes(value) ? "50" : "100",
        ["em", "rem"].includes(value) ? "0.01" : "1",
      ]);
    }
    await input(range("最小高度"), "22");
    expect(change).toHaveBeenLastCalledWith({ minHeight: "22vh" });
    await input(number("最小高度"), "");
    expect(change).toHaveBeenLastCalledWith({ minHeight: null });
    await click(button("隐藏并重置 最小高度"));
    expect(change).toHaveBeenLastCalledWith({ minHeight: null }, true);
    expect(field("最小高度")).toBeNull();
    expect(attrs.minWidth).toBe("1320px");
    await click(button("显示 最小高度"));
    await click(resetAll());
    expect(change.mock.lastCall![1]).toBe(true);
    expect(attrs.minWidth).toBeNull();
    expect(host.querySelectorAll("fieldset")).toHaveLength(3);
    expect(attrs[EXTRA_ATTRS]).toEqual({ aspectRatio: "16/9", future: "keep" });
    await click(button("尺寸 选项"));

    // 已保存的未来语法原样显示，绑定字段的所有输入与重置均不得覆盖它。
    attrs = {
      ...attrs,
      id: "bound",
      minHeight: "calc(100vh - 2rem)",
      minWidth: "320px",
      [BINDINGS_ATTR]: { minWidth: { source: "test" } },
    };
    change.mockClear();
    await show();
    expect(field("最小高度").querySelector<HTMLInputElement>('input[type="text"]')!.value).toBe(
      "calc(100vh - 2rem)",
    );
    expect(
      [
        ...field("最小宽度").querySelectorAll<HTMLInputElement | HTMLSelectElement>(
          "input, select",
        ),
      ].every((item) => item.disabled),
    ).toBe(true);
    await unit("最小高度", "rem");
    expect(change).not.toHaveBeenCalled();
    await click(button("尺寸 选项"));
    await click(button("隐藏并重置 最小宽度"));
    expect(change).not.toHaveBeenCalled();
    expect(attrs.minWidth).toBe("320px");
    await click(resetAll());
    expect(change.mock.lastCall![0]).toHaveProperty("minHeight", null);
    expect(change.mock.lastCall![0]).not.toHaveProperty("minWidth");
    expect(attrs.minWidth).toBe("320px");
    expect(host.querySelectorAll("fieldset")).toHaveLength(3);
    await click(button("尺寸 选项"));

    definition = plugin;
    attrs = { id: "plugin", minHeight: "42px" };
    change.mockClear();
    await show();
    expect(host.querySelector("h2")?.textContent).toBe("尺寸");
    expect(host.querySelectorAll("fieldset")).toHaveLength(1);
    expect(number("最小高度").value).toBe("42");
    expect(change).not.toHaveBeenCalled();
    // 数值垂直拖动沿用十像素启动阈值，Shift 放大十倍，并在抬起时释放捕获。
    const dragInput = number("最小高度");
    const release = vi.fn();
    Object.assign(dragInput, {
      setPointerCapture: vi.fn(),
      hasPointerCapture: () => true,
      releasePointerCapture: release,
    });
    const pointer = async (type: string, y: number, shiftKey = false) => {
      await act(() => {
        const event = new MouseEvent(type, {
          clientY: y,
          button: 0,
          shiftKey,
          bubbles: true,
          cancelable: true,
        });
        Object.defineProperties(event, { pointerId: { value: 1 }, isPrimary: { value: true } });
        dragInput.dispatchEvent(event);
      });
      await show();
    };
    await pointer("pointerdown", 100);
    await pointer("pointermove", 95);
    expect(change).not.toHaveBeenCalled();
    await pointer("pointermove", 80);
    expect(attrs.minHeight).toBe("52px");
    await pointer("pointermove", 60, true);
    expect(attrs.minHeight).toBe("252px");
    await pointer("pointerup", 60);
    expect(release).toHaveBeenCalledWith(1);
    await click(button("尺寸 选项"));
    expect(button("显示 最小宽度")).toBeNull();
    await click(resetAll());
    expect(change).toHaveBeenLastCalledWith({ minHeight: null }, true);
    expect(host.querySelector("fieldset")).toBeNull();
    await click(button("显示 最小高度"));
    expect(number("最小高度").value).toBe("");
  } finally {
    await act(() => render(null, host));
    host.remove();
  }
});

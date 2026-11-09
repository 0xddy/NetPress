import { __, sprintf } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { expect, it, vi } from "vitest";
import { CORE_BLOCKS } from "../../schema/definitions";
import { BINDINGS_ATTR, buildSchema, nodeName } from "../../schema/schema";
import { LayoutPanel } from "./LayoutPanel";

const transformTo = (label: string) => sprintf(__("GroupLayout.TransformOption"), label);

it("组布局在同一场景中显隐、切换、六单位编辑与独立重置，保留未知字段并保护绑定", async () => {
  const host = document.createElement("div");
  document.body.append(host);
  const definition = CORE_BLOCKS.find((item) => item.name === "core/group")!;
  const schema = buildSchema([definition]);
  let attrs: Record<string, unknown> = { id: "layout", layout: { extension: "keep" } };
  const change = vi.fn((patch: Readonly<Record<string, unknown>>, _separateHistory?: boolean) => {
    attrs = { ...attrs, ...patch };
  });
  const announce = vi.fn();
  const show = async () => {
    await act(() =>
      render(
        <LayoutPanel
          definition={definition}
          node={schema.nodes[nodeName(definition.name)]!.create(attrs)}
          prefix="test"
          onChange={change}
          announce={announce}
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
  const number = (label: string) =>
    host.querySelector<HTMLInputElement>(`input[aria-label="${label}"]`)!;
  const layout = () => attrs.layout as Record<string, unknown>;
  const input = async (label: string, value: string) => {
    await act(() => {
      const element = number(label);
      element.value = value;
      element.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await show();
  };
  const unit = async (label: string, value: string) => {
    await act(() => {
      const select = number(label).parentElement!.querySelector("select")!;
      select.value = value;
      select.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await show();
  };
  const reset = () =>
    [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(
      (item) => item.textContent === "重置全部",
    )!;
  try {
    await show();
    expect(host.querySelector('input[type="number"]')).toBeNull();
    await click(button("布局 选项"));
    expect(button("使用内容宽度").disabled).toBe(true);
    for (const label of ["内容宽度", "宽幅", "对齐"]) await click(button(`显示 ${label}`));
    expect(change).not.toHaveBeenCalled();
    await unit("内容宽度", "em");
    expect(change).not.toHaveBeenCalled();
    expect(number("内容宽度").step).toBe("0.01");
    expect(number("内容宽度").max).toBe("");
    await input("内容宽度", "2400");
    expect(layout()).toEqual({ extension: "keep", contentSize: "2400em" });
    for (const value of ["px", "%", "em", "rem", "vw", "vh"]) {
      await unit("内容宽度", value);
      expect(layout().contentSize).toBe(`2400${value}`);
    }
    await act(() => {
      number("内容宽度").dispatchEvent(
        new KeyboardEvent("keydown", {
          key: "ArrowUp",
          shiftKey: true,
          bubbles: true,
          cancelable: true,
        }),
      );
    });
    await show();
    expect(layout().contentSize).toBe("2410vh");
    await click(button("右对齐项"));
    expect(layout().justifyContent).toBe("right");
    await click(host.querySelector<HTMLInputElement>('[role="switch"]')!);
    expect(layout()).toEqual({ extension: "keep", type: "constrained" });
    await input("宽幅", "960");
    await click(button("隐藏并重置 宽幅"));
    expect(change.mock.lastCall![1]).toBe(true);
    expect(layout()).toEqual({ extension: "keep", type: "constrained" });
    await click(button("重置 使用内容宽度"));
    expect(change.mock.lastCall![1]).toBe(true);
    expect(layout()).toEqual({ extension: "keep", type: "default" });
    await click(reset());
    expect(host.querySelector('input[type="number"]')).toBeNull();
    await click(button("布局 选项"));
    attrs = {
      id: "bound",
      layout: {
        type: "constrained",
        contentSize: "640px",
        wideSize: "960px",
        justifyContent: "left",
        extension: "keep",
      },
      [BINDINGS_ATTR]: { layout: { source: "test" } },
    };
    change.mockClear();
    await show();
    expect(
      [
        ...host.querySelectorAll<HTMLInputElement | HTMLSelectElement | HTMLButtonElement>(
          'input,select,[role="radio"]',
        ),
      ].every((item) => item.disabled),
    ).toBe(true);
    // 绑定锁定后关闭旧菜单并禁用入口；不能再尝试点击不存在的重置项。
    expect(button("布局 选项").disabled).toBe(true);
    await click(button("布局 选项"));
    expect(document.querySelector('[role^="menuitem"]')).toBeNull();
    expect(change).not.toHaveBeenCalled();
  } finally {
    await act(() => render(null, host));
    host.remove();
  }
});

it("行布局可选项先显示再编辑，换向保留可用对齐并重置不兼容轴，绑定禁用全部写入", async () => {
  const host = document.createElement("div");
  document.body.append(host);
  const definition = CORE_BLOCKS.find((item) => item.name === "core/group")!;
  const schema = buildSchema(CORE_BLOCKS);
  let activeDefinition = definition;
  let attrs: Record<string, unknown> = {
    id: "flex",
    layout: { type: "flex", flexWrap: "nowrap", extension: "keep" },
  };
  const change = vi.fn((patch: Readonly<Record<string, unknown>>, _history?: boolean) => {
    attrs = { ...attrs, ...patch };
  });
  const show = async () =>
    act(() =>
      render(
        <LayoutPanel
          definition={activeDefinition}
          node={schema.nodes[nodeName(activeDefinition.name)]!.create(attrs)}
          prefix="flex"
          onChange={change}
          announce={() => {}}
        />,
        host,
      ),
    );
  const button = (label: string) =>
    document.querySelector<HTMLButtonElement>(`button[aria-label="${label}"]`)!;
  const click = async (label: string) => {
    await act(() => button(label).click());
    await show();
  };
  const layout = () => attrs.layout as Record<string, unknown>;
  try {
    await show();
    expect(host.querySelector('[role="switch"]')).toBeNull();
    await click("布局 选项");
    await click(`显示 ${__("GroupLayout.Wrap")}`);
    expect(change).not.toHaveBeenCalled();
    await click("布局 选项");
    await act(() => host.querySelector<HTMLInputElement>('[role="switch"]')!.click());
    await show();
    expect(layout().flexWrap).toBe("wrap");
    await click("居中对齐项");
    await click(__("GroupLayout.Vertical"));
    expect(layout()).toMatchObject({
      orientation: "vertical",
      justifyContent: "center",
      flexWrap: "wrap",
      extension: "keep",
    });
    await click(__("GroupLayout.StretchItems"));
    await click(__("GroupLayout.Horizontal"));
    expect(layout().justifyContent).toBe("left");
    await click("布局 选项");
    const reset = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(
      (item) => item.textContent === "重置全部",
    )!;
    await act(() => reset.click());
    await show();
    expect(layout()).toEqual({ type: "flex", flexWrap: "nowrap", extension: "keep" });
    expect(change.mock.lastCall![1]).toBe(true);
    expect(host.querySelector('[role="switch"]')).toBeNull();
    await click("布局 选项");
    const row = button(__("GroupLayout.Row"));
    expect(row.getAttribute("aria-checked")).toBe("true");
    expect(button(transformTo(__("GroupLayout.Stack"))).tabIndex).toBe(-1);
    await act(() => {
      row.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true, cancelable: true }));
    });
    await show();
    expect(document.activeElement).toBe(button(__("GroupLayout.Stack")));
    expect(layout()).toMatchObject({ type: "flex", orientation: "vertical", extension: "keep" });
    attrs = { ...attrs, [BINDINGS_ATTR]: { layout: { source: "test" } } };
    change.mockClear();
    await show();
    expect(
      [
        ...host.querySelectorAll<HTMLButtonElement>(
          '[role="radio"],.npe-layout__variations button',
        ),
      ].every((item) => item.disabled),
    ).toBe(true);
    await click(transformTo(__("GroupLayout.Row")));
    expect(change).not.toHaveBeenCalled();
    activeDefinition = CORE_BLOCKS.find(item => item.name === "core/buttons")!;
    attrs = { id: "buttons", layout: null };
    change.mockClear();
    await show();
    expect(button(__("GroupLayout.Vertical"))).not.toBeNull();
    expect(host.querySelector('[role="switch"]')).toBeNull();
    expect(change).not.toHaveBeenCalled();
    await click(__("GroupLayout.Vertical"));
    expect(layout()).toMatchObject({ type: "flex", orientation: "vertical" });
    await click("布局 选项");
    await click(`显示 ${__("GroupLayout.Wrap")}`);
    await click("布局 选项");
    await act(() => host.querySelector<HTMLInputElement>('[role="switch"]')!.click());
    await show();
    expect(layout().flexWrap).toBe("nowrap");
    await click("布局 选项");
    const buttonsReset = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(item => item.textContent === "重置全部")!;
    await act(() => buttonsReset.click());
    await show();
    expect(layout()).toMatchObject({ type: "flex", orientation: "vertical" });
    expect(host.querySelector('[role="switch"]')).toBeNull();
  } finally {
    await act(() => render(null, host));
    host.remove();
  }
});

it("网格父布局同步自动列宽和旧手动列行，重置及转换回退原生默认并保护扩展与绑定", async () => {
  const host = document.createElement("div");
  document.body.append(host);
  const definition = CORE_BLOCKS.find((item) => item.name === "core/group")!;
  const schema = buildSchema([definition]);
  let attrs: Record<string, unknown> = {
    id: "grid",
    layout: { type: "grid", extension: "keep" },
  };
  const change = vi.fn((patch: Readonly<Record<string, unknown>>, _history?: boolean) => {
    attrs = { ...attrs, ...patch };
  });
  const show = async () =>
    act(() =>
      render(
        <LayoutPanel
          definition={definition}
          node={schema.nodes[nodeName("core/group")]!.create(attrs)}
          prefix="grid"
          onChange={change}
          announce={() => {}}
        />,
        host,
      ),
    );
  const click = async (label: string) => {
    await act(() =>
      document.querySelector<HTMLButtonElement>(`button[aria-label="${label}"]`)!.click(),
    );
    await show();
  };
  const number = (label: string) =>
    host.querySelector<HTMLInputElement>(`input[type="number"][aria-label="${label}"]`)!;
  const layout = () => attrs.layout as Record<string, unknown>;
  const input = async (element: HTMLInputElement, value: string) => {
    await act(() => {
      element.value = value;
      element.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await show();
  };
  try {
    await show();
    expect(number(__("GridLayout.Columns")).value).toBe("");
    expect(number(__("GridLayout.MinimumColumnWidth")).value).toBe("12");
    expect(host.querySelector('[role="switch"]')).toBeNull();
    await input(number(__("GridLayout.Columns")), "4");
    expect(layout().columnCount).toBe(4);
    expect(number(__("GridLayout.MinimumColumnWidth")).value).toBe("");
    const slider = host.querySelector<HTMLInputElement>(
      'input[type="range"][aria-label="' + __("GridLayout.Columns") + '"]',
    )!;
    await input(slider, "3");
    expect(number(__("GridLayout.Columns")).value).toBe("3");
    await input(number(__("GridLayout.MinimumColumnWidth")), "15");
    const unit = host.querySelector<HTMLSelectElement>("select")!;
    await act(() => {
      unit.value = "px";
      unit.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await show();
    expect(layout().minimumColumnWidth).toBe("240px");
    await act(() => {
      unit.value = "em";
      unit.dispatchEvent(new Event("change", { bubbles: true }));
    });
    await show();
    expect(layout().minimumColumnWidth).toBe("15em");
    await click("布局 选项");
    const beforeShow = change.mock.calls.length;
    await click(`显示 ${__("GridLayout.FillAvailableSpace")}`);
    expect(change.mock.calls.length).toBe(beforeShow);
    await click("布局 选项");
    await act(() => host.querySelector<HTMLInputElement>('[role="switch"]')!.click());
    await show();
    expect(layout().autoFit).toBe(true);
    await click("布局 选项");
    await click(`隐藏并重置 ${__("GridLayout.FillAvailableSpace")}`);
    expect(layout().autoFit).toBeUndefined();
    expect(change.mock.lastCall![1]).toBe(true);
    await click(sprintf(__("GridLayout.ResetOption"), __("GridLayout.ColumnsAndRows")));
    expect(layout().columnCount).toBeUndefined();
    expect(layout().minimumColumnWidth).toBe("15em");
    await click(sprintf(__("GridLayout.ResetOption"), __("GridLayout.MinimumColumnWidth")));
    expect(layout().minimumColumnWidth).toBeUndefined();
    expect(change.mock.lastCall![1]).toBe(true);
    await click("布局 选项");
    await input(number(__("GridLayout.MinimumColumnWidth")), "15");
    await click("布局 选项");
    const reset = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(
      (item) => item.textContent === "重置全部",
    )!;
    await act(() => reset.click());
    await show();
    expect(layout()).toEqual({ type: "grid", extension: "keep" });
    expect(change.mock.lastCall![1]).toBe(true);
    await click("布局 选项");
    attrs = {
      ...attrs,
      layout: {
        type: "grid",
        columnCount: 4,
        rowCount: 3,
        isManualPlacement: true,
        minimumColumnWidth: "15rem",
        autoFit: true,
        extension: "keep",
      },
    };
    await show();
    expect(number(__("GridLayout.Columns")).value).toBe("4");
    expect(number(__("Common.Rows")).value).toBe("3");
    expect(number(__("GridLayout.MinimumColumnWidth"))).toBeNull();
    expect(host.querySelector('input[type="range"]')).toBeNull();
    expect(host.querySelector('[role="switch"]')).toBeNull();
    await input(number(__("GridLayout.Columns")), "5");
    await input(number(__("Common.Rows")), "4");
    expect(layout()).toMatchObject({ columnCount: 5, rowCount: 4 });
    await input(number(__("GridLayout.Columns")), "");
    await input(number(__("Common.Rows")), "0");
    expect(layout()).toMatchObject({ columnCount: 1, rowCount: 1 });
    await click("布局 选项");
    expect(
      document.querySelector(`button[aria-label="显示 ${__("GridLayout.FillAvailableSpace")}"]`),
    ).toBeNull();
    expect(
      document.querySelector(
        `button[aria-label="${sprintf(__("GridLayout.ResetOption"), __("GridLayout.MinimumColumnWidth"))}"]`,
      ),
    ).toBeNull();
    await click(sprintf(__("GridLayout.ResetOption"), __("GridLayout.ColumnsAndRows")));
    expect(layout()).toEqual({
      type: "grid",
      columnCount: 3,
      rowCount: 1,
      isManualPlacement: true,
      minimumColumnWidth: "15rem",
      autoFit: true,
      extension: "keep",
    });
    expect(change.mock.lastCall![1]).toBe(true);
    const manual = { ...layout() };
    const resetManual = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(
      (item) => item.textContent === "重置全部",
    )!;
    await act(() => resetManual.click());
    await show();
    expect(layout()).toEqual({ type: "grid", extension: "keep" });
    expect(number(__("GridLayout.MinimumColumnWidth")).value).toBe("12");
    await click("布局 选项");
    attrs = { ...attrs, layout: manual };
    await show();
    await click(transformTo(__("GroupLayout.Row")));
    expect(layout()).toEqual({ type: "flex", flexWrap: "nowrap", extension: "keep" });
    await click(transformTo(__("GroupLayout.Grid")));
    expect(layout()).toEqual({ type: "grid", extension: "keep" });
    attrs = { ...attrs, layout: manual };
    attrs = { ...attrs, [BINDINGS_ATTR]: { layout: { source: "test" } } };
    change.mockClear();
    await show();
    expect(
      [...host.querySelectorAll<HTMLInputElement | HTMLSelectElement>("input,select")].every(
        (item) => item.disabled,
      ),
    ).toBe(true);
    await click(transformTo(__("GroupLayout.Row")));
    expect(change).not.toHaveBeenCalled();
  } finally {
    await act(() => render(null, host));
    host.remove();
  }
});

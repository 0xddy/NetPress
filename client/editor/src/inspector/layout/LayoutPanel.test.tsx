import { render } from "preact";
import { act } from "preact/test-utils";
import { expect, it, vi } from "vitest";
import { CORE_BLOCKS } from "../../schema/definitions";
import { BINDINGS_ATTR, buildSchema, nodeName } from "../../schema/schema";
import { LayoutPanel } from "./LayoutPanel";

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
    await click(button("布局 选项"));
    expect(
      [...document.querySelectorAll<HTMLButtonElement>('[role^="menuitem"]')].every(
        (item) => item.disabled,
      ),
    ).toBe(true);
    await click(reset());
    expect(change).not.toHaveBeenCalled();
  } finally {
    await act(() => render(null, host));
    host.remove();
  }
});

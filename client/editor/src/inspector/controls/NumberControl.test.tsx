import type { VNode } from "preact";
import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it } from "vitest";
import { NumberControl, type NumberControlProps } from "@netpress/editor-sdk";

const hosts: HTMLElement[] = [];

function mount(ui: VNode): HTMLElement {
  const host = document.createElement("div");
  document.body.append(host);
  hosts.push(host);
  act(() => {
    render(ui, host);
  });
  return host;
}

function input(host: HTMLElement): HTMLInputElement {
  const element = host.querySelector<HTMLInputElement>("input");
  if (!element) throw new Error("没有输入框");
  return element;
}

function type(element: HTMLInputElement, text: string): void {
  act(() => {
    element.value = text;
    element.dispatchEvent(new Event("input", { bubbles: true }));
  });
}

afterEach(() => {
  while (hosts.length > 0) render(null, hosts.pop()!);
  document.body.innerHTML = "";
});

describe("数字控件", () => {
  it("画出标签与值、min / max / step", () => {
    const host = mount(
      <NumberControl
        id="c-cols"
        label="列数"
        value={3}
        min={1}
        max={6}
        step={1}
        onChange={() => {}}
      />,
    );
    expect(host.querySelector(".np-label")?.textContent).toBe("列数");
    const element = input(host);
    expect(element.type).toBe("number");
    expect(element.value).toBe("3");
    expect(element.min).toBe("1");
    expect(element.max).toBe("6");
    expect(element.step).toBe("1");
  });

  it("填数字就提交", () => {
    const seen: (number | null)[] = [];
    const host = mount(
      <NumberControl id="c-cols" label="列数" value={null} onChange={(v) => seen.push(v)} />,
    );
    type(input(host), "4");
    expect(seen).toEqual([4]);
  });

  it("清空给 null", () => {
    const seen: (number | null)[] = [];
    const host = mount(
      <NumberControl id="c-cols" label="列数" value={4} onChange={(v) => seen.push(v)} />,
    );
    type(input(host), "");
    expect(seen).toEqual([null]);
  });

  it("越界报错、不提交", () => {
    const seen: (number | null)[] = [];
    const host = mount(
      <NumberControl
        id="c-cols"
        label="列数"
        value={3}
        min={1}
        max={6}
        onChange={(v) => seen.push(v)}
      />,
    );
    type(input(host), "9");
    expect(seen).toEqual([]);
    expect(host.querySelector(".np-field-error")?.textContent).toBe("不能大于 6");
    type(input(host), "0");
    expect(seen).toEqual([]);
    expect(host.querySelector(".np-field-error")?.textContent).toBe("不能小于 1");
    type(input(host), "5");
    expect(seen).toEqual([5]);
    expect(host.querySelector(".np-field-error")).toBeNull();
  });

  it("受控草稿提交、可空与必填、步长和拖动共用原生规则，关闭或禁用后不留活动手势", () => {
    const controlled = (
      options: Omit<NumberControlProps, "id" | "label" | "onChange">,
      accept: (value: number | null) => boolean = () => true,
    ) => {
      let value = options.value;
      let disabled = false;
      const seen: (number | null)[] = [];
      const ui = () => (
        <NumberControl
          {...options}
          id={`number-${hosts.length}`}
          label="数值"
          value={value}
          disabled={disabled}
          onChange={(next) => {
            seen.push(next);
            if (accept(next)) {
              value = next;
              render(ui(), host);
            }
          }}
        />
      );
      const host = mount(ui());
      return {
        host,
        seen,
        field: input(host),
        value: () => value,
        disable: () =>
          act(() => {
            disabled = true;
            render(ui(), host);
          }),
      };
    };
    const key = (field: HTMLInputElement, name: string, shift = false, composing = false) =>
      act(() => {
        field.dispatchEvent(
          new KeyboardEvent("keydown", {
            key: name,
            shiftKey: shift,
            isComposing: composing,
            bubbles: true,
            cancelable: true,
          }),
        );
      });
    const blur = (field: HTMLInputElement) =>
      act(() => {
        field.focus();
        field.blur();
      });
    const pointer = (
      target: EventTarget,
      name: string,
      x: number,
      y: number,
      shift = false,
      id = 1,
    ) =>
      act(() => {
        const event = new MouseEvent(name, {
          clientX: x,
          clientY: y,
          button: 0,
          shiftKey: shift,
          bubbles: true,
          cancelable: true,
        });
        Object.defineProperties(event, { pointerId: { value: id }, isPrimary: { value: true } });
        target.dispatchEvent(event);
      });

    const optional = controlled({ value: 4, min: 1, max: 6 });
    type(optional.field, "9");
    expect(optional.value()).toBe(4);
    blur(optional.field);
    expect([optional.field.value, optional.value()]).toEqual(["6", 6]);
    type(optional.field, "0");
    key(optional.field, "Enter");
    expect([optional.field.value, optional.value()]).toEqual(["1", 1]);
    type(optional.field, "");
    blur(optional.field);
    expect(optional.field.value).toBe("");
    expect(optional.seen.filter((value) => value === null)).toHaveLength(1);

    const required = controlled(
      { value: 3, min: 1, max: 6, required: true },
      (value) => value !== null && Number.isInteger(value),
    );
    type(required.field, "");
    expect(required.value()).toBe(3);
    blur(required.field);
    expect([required.field.value, required.value()]).toEqual(["1", 1]);
    type(required.field, "1.4");
    expect(required.value()).toBe(1);
    key(required.field, "Enter", false, true);
    expect(required.field.value).toBe("1.4");
    key(required.field, "Enter");
    expect(required.field.value).toBe("1");
    expect(required.seen).toEqual([1, 1.4]);

    const decimal = controlled({ value: 0.25, min: 0.25, max: 2, step: 0.5 });
    type(decimal.field, "0.6");
    key(decimal.field, "Enter");
    expect(decimal.value()).toBe(0.75);
    key(decimal.field, "ArrowUp", true);
    expect(decimal.value()).toBe(2);
    key(decimal.field, "ArrowDown");
    expect(decimal.value()).toBe(1.75);
    const any = controlled({ value: 0.6, step: "any", isShiftStepEnabled: false });
    key(any.field, "Enter");
    expect(any.value()).toBe(0.6);
    key(any.field, "ArrowUp", true);
    expect(any.value()).toBe(1.6);

    const drag = controlled({ value: 45, min: 1, max: 100 });
    const oldCursor = document.documentElement.style.cursor;
    const oldSelection = document.documentElement.style.userSelect;
    pointer(drag.field, "pointerdown", 0, 50);
    pointer(window, "pointermove", 0, 44);
    expect(drag.seen).toEqual([]);
    pointer(window, "pointermove", 0, 35);
    expect(drag.value()).toBe(50);
    pointer(window, "pointermove", 0, 34, true, 2);
    expect(drag.value()).toBe(50);
    pointer(window, "pointermove", 0, 34, true);
    expect(drag.value()).toBe(61);
    pointer(window, "pointerup", 0, 34);
    pointer(window, "pointermove", 0, 10);
    expect(drag.value()).toBe(61);
    expect(document.documentElement.style.cursor).toBe(oldCursor);
    expect(document.documentElement.style.userSelect).toBe(oldSelection);

    const rtl = controlled({ value: 10, min: 0, step: 0.5, dragDirection: "e" });
    rtl.field.style.direction = "rtl";
    pointer(rtl.field, "pointerdown", 50, 20);
    pointer(window, "pointermove", 65, 20);
    expect(rtl.value()).toBe(7.5);
    rtl.disable();
    pointer(window, "pointermove", 85, 20);
    key(rtl.field, "ArrowUp");
    expect(rtl.value()).toBe(7.5);
    expect(document.documentElement.style.cursor).toBe(oldCursor);

    pointer(drag.field, "pointerdown", 0, 50);
    pointer(window, "pointermove", 0, 35);
    const beforeUnmount = drag.seen.length;
    act(() => render(null, drag.host));
    pointer(window, "pointermove", 0, 25);
    expect(drag.seen).toHaveLength(beforeUnmount);
    expect(document.documentElement.style.userSelect).toBe(oldSelection);
    const noDrag = controlled({ value: 2, isDragEnabled: false });
    pointer(noDrag.field, "pointerdown", 0, 50);
    pointer(window, "pointermove", 0, 20);
    expect(noDrag.seen).toEqual([]);
    key(noDrag.field, "ArrowUp");
    expect(noDrag.value()).toBe(3);
  });
});

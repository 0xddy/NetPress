import type { VNode } from "preact";
import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it } from "vitest";
import { NumberControl } from "@netpress/editor-sdk";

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
});

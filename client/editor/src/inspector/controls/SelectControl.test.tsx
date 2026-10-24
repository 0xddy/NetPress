import type { VNode } from "preact";
import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it } from "vitest";
import { SelectControl } from "@netpress/editor-sdk";
import type { SelectOption } from "@netpress/editor-sdk";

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

/** n 项选择。 */
function options(n: number): SelectOption[] {
  return Array.from({ length: n }, (_unused, i) => ({ value: `v${i}`, label: `第 ${i} 项` }));
}

afterEach(() => {
  while (hosts.length > 0) render(null, hosts.pop()!);
  document.body.innerHTML = "";
});

describe("选择控件", () => {
  it("4 项以内画分段按钮，选一项就提交", () => {
    const seen: string[] = [];
    const host = mount(
      <SelectControl
        id="e-align"
        label="对齐"
        value="v0"
        options={options(3)}
        onChange={(v) => seen.push(v)}
      />,
    );
    const group = host.querySelector(".np-seg");
    expect(group).not.toBeNull();
    expect(group?.getAttribute("role")).toBe("radiogroup");
    expect(group?.getAttribute("aria-label")).toBe("对齐");
    expect(host.querySelector("span.np-label")?.textContent).toBe("对齐");
    const radios = host.querySelectorAll<HTMLInputElement>("input[type=radio]");
    expect(radios.length).toBe(3);
    expect(radios[0]?.checked).toBe(true);
    expect(host.querySelectorAll(".np-seg__item")[2]?.textContent).toBe("第 2 项");
    act(() => {
      radios[2]!.checked = true;
      radios[2]!.dispatchEvent(new Event("change", { bubbles: true }));
    });
    expect(seen).toEqual(["v2"]);
  });

  it("超过 4 项画下拉，选一项就提交", () => {
    const seen: string[] = [];
    const host = mount(
      <SelectControl
        id="e-size"
        label="尺寸"
        value="v1"
        options={options(5)}
        onChange={(v) => seen.push(v)}
      />,
    );
    expect(host.querySelector(".np-seg")).toBeNull();
    const select = host.querySelector<HTMLSelectElement>("select.np-select");
    expect(select).not.toBeNull();
    expect(select?.className).toBe("np-select np-select--sm");
    expect(select?.value).toBe("v1");
    expect(host.querySelector("label.np-label")?.getAttribute("for")).toBe("e-size");
    act(() => {
      select!.value = "v3";
      select!.dispatchEvent(new Event("change", { bubbles: true }));
    });
    expect(seen).toEqual(["v3"]);
  });

  it("segmented 说了算", () => {
    const seg = mount(
      <SelectControl
        id="e-a"
        label="多"
        value="v0"
        segmented
        options={options(6)}
        onChange={() => {}}
      />,
    );
    expect(seg.querySelector(".np-seg")).not.toBeNull();
    const drop = mount(
      <SelectControl
        id="e-b"
        label="少"
        value="v0"
        segmented={false}
        options={options(2)}
        onChange={() => {}}
      />,
    );
    expect(drop.querySelector("select.np-select")).not.toBeNull();
  });
});

import type { VNode } from "preact";
import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it } from "vitest";
import { ToggleControl } from "@netpress/editor-sdk";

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

afterEach(() => {
  while (hosts.length > 0) render(null, hosts.pop()!);
  document.body.innerHTML = "";
});

describe("开关控件", () => {
  it("画成 np-switch，文字在开关里", () => {
    const host = mount(
      <ToggleControl id="d-map" label="显示地图" value={true} onChange={() => {}} help="帮助" />,
    );
    expect(host.querySelector(".np-label")).toBeNull();
    expect(host.querySelector(".np-switch__text")?.textContent).toBe("显示地图");
    expect(host.querySelector(".np-switch__track")).not.toBeNull();
    const box = host.querySelector<HTMLInputElement>("input[type=checkbox]");
    expect(box?.checked).toBe(true);
    expect(box?.getAttribute("aria-describedby")).toBe("d-map-help");
  });

  it("点一下提交反过来的值", () => {
    const seen: boolean[] = [];
    const host = mount(
      <ToggleControl id="d-map" label="显示地图" value={false} onChange={(v) => seen.push(v)} />,
    );
    const box = host.querySelector<HTMLInputElement>("input[type=checkbox]")!;
    act(() => {
      box.checked = true;
      box.dispatchEvent(new Event("change", { bubbles: true }));
    });
    expect(seen).toEqual([true]);
  });

  it("disabled 时开关也停用", () => {
    const host = mount(
      <ToggleControl id="d-map" label="显示地图" value={false} disabled onChange={() => {}} />,
    );
    expect(host.querySelector<HTMLInputElement>("input[type=checkbox]")?.disabled).toBe(true);
    expect(host.querySelector(".np-switch")?.className).toContain("is-disabled");
  });
});

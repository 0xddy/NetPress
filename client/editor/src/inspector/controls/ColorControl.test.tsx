import type { VNode } from "preact";
import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it } from "vitest";
import { ColorControl } from "@netpress/editor-sdk";
import type { ThemePreset } from "@netpress/editor-sdk";

const hosts: HTMLElement[] = [];

const PALETTE: ThemePreset[] = [
  { slug: "primary", name: "主色", value: "#1F2329" },
  { slug: "light", name: "浅底", value: "#F3F3F1" },
  { slug: "mint", name: "薄荷", value: "#E9EEE6" },
];

function mount(ui: VNode): HTMLElement {
  const host = document.createElement("div");
  document.body.append(host);
  hosts.push(host);
  act(() => {
    render(ui, host);
  });
  return host;
}

function dots(host: HTMLElement): HTMLElement[] {
  return [...host.querySelectorAll<HTMLElement>(".npe-sw__dot")];
}

function key(element: HTMLElement, name: string): void {
  act(() => {
    element.dispatchEvent(new KeyboardEvent("keydown", { key: name, bubbles: true }));
  });
}

afterEach(() => {
  while (hosts.length > 0) render(null, hosts.pop()!);
  document.body.innerHTML = "";
});

describe("颜色控件", () => {
  it("画「无」加每个槽一个圆点，当前项有 is-current", () => {
    const host = mount(
      <ColorControl id="f-bg" label="背景" value="light" palette={PALETTE} onChange={() => {}} />,
    );
    const group = host.querySelector(".npe-sw");
    expect(group?.getAttribute("role")).toBe("radiogroup");
    expect(group?.getAttribute("aria-label")).toBe("背景");
    const all = dots(host);
    expect(all.length).toBe(4);
    expect(all[0]?.getAttribute("aria-label")).toBe("无");
    expect(all[1]?.getAttribute("title")).toBe("主色");
    expect(all[1]?.style.background).not.toBe("");
    expect(all[2]?.getAttribute("aria-checked")).toBe("true");
    expect(all[2]?.className).toContain("is-current");
    expect(all[2]?.tabIndex).toBe(0);
    expect(all[1]?.tabIndex).toBe(-1);
  });

  it("点圆点提交槽名，点「无」提交 null", () => {
    const seen: (string | null)[] = [];
    const host = mount(
      <ColorControl
        id="f-bg"
        label="背景"
        value={null}
        palette={PALETTE}
        onChange={(v) => seen.push(v)}
      />,
    );
    expect(dots(host)[0]?.getAttribute("aria-checked")).toBe("true");
    act(() => {
      dots(host)[3]!.dispatchEvent(new MouseEvent("click", { bubbles: true }));
    });
    expect(seen).toEqual(["mint"]);
    act(() => {
      dots(host)[0]!.dispatchEvent(new MouseEvent("click", { bubbles: true }));
    });
    expect(seen).toEqual(["mint", null]);
  });

  it("←→ 走焦点，空格 / 回车才选", () => {
    const seen: (string | null)[] = [];
    const host = mount(
      <ColorControl
        id="f-bg"
        label="背景"
        value={null}
        palette={PALETTE}
        onChange={(v) => seen.push(v)}
      />,
    );
    const group = host.querySelector<HTMLElement>(".npe-sw")!;
    key(group, "ArrowRight");
    expect(seen).toEqual([]);
    expect(dots(host)[1]?.tabIndex).toBe(0);
    key(group, "ArrowRight");
    key(group, " ");
    expect(seen).toEqual(["light"]);
    key(group, "ArrowLeft");
    key(group, "Enter");
    expect(seen).toEqual(["light", "primary"]);
  });

  it("没有调色板时说一句", () => {
    const host = mount(
      <ColorControl id="f-bg" label="背景" value={null} palette={[]} onChange={() => {}} />,
    );
    expect(host.querySelector(".npe-sw")).toBeNull();
    expect(host.querySelector(".np-help")?.textContent).toBe("主题没有调色板");
  });
});

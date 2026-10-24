import type { VNode } from "preact";
import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it } from "vitest";
import { JsonControl } from "@netpress/editor-sdk";

const hosts: HTMLElement[] = [];

/** 停顿 400ms 后解析，等够再看。 */
const WAIT = 500;

function mount(ui: VNode): HTMLElement {
  const host = document.createElement("div");
  document.body.append(host);
  hosts.push(host);
  act(() => {
    render(ui, host);
  });
  return host;
}

function area(host: HTMLElement): HTMLTextAreaElement {
  const element = host.querySelector<HTMLTextAreaElement>("textarea");
  if (!element) throw new Error("没有文本域");
  return element;
}

function type(host: HTMLElement, text: string): void {
  act(() => {
    area(host).value = text;
    area(host).dispatchEvent(new Event("input", { bubbles: true }));
  });
}

function blur(host: HTMLElement): void {
  act(() => {
    area(host).dispatchEvent(new Event("blur", { bubbles: true }));
  });
}

async function settle(): Promise<void> {
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, WAIT));
  });
}

afterEach(() => {
  while (hosts.length > 0) render(null, hosts.pop()!);
  document.body.innerHTML = "";
});

describe("JSON 控件", () => {
  it("显示缩进过的 JSON，用等宽类", () => {
    const host = mount(
      <JsonControl id="i-data" label="数据" value={{ a: 1 }} onChange={() => {}} />,
    );
    expect(host.querySelector(".np-label")?.textContent).toBe("数据");
    expect(area(host).value).toBe('{\n  "a": 1\n}');
    expect(area(host).className).toContain("npe-json");
  });

  it("失焦解析后提交", () => {
    const seen: unknown[] = [];
    const host = mount(
      <JsonControl id="i-data" label="数据" value={[]} onChange={(v) => seen.push(v)} />,
    );
    type(host, '["一","二"]');
    expect(seen).toEqual([]);
    blur(host);
    expect(seen).toEqual([["一", "二"]]);
  });

  it("停下来 400ms 也提交", async () => {
    const seen: unknown[] = [];
    const host = mount(
      <JsonControl id="i-data" label="数据" value={{}} onChange={(v) => seen.push(v)} />,
    );
    type(host, '{"b":2}');
    await settle();
    expect(seen).toEqual([{ b: 2 }]);
    expect(host.querySelector(".np-field-error")).toBeNull();
  });

  it("解析不了就报错、不提交", () => {
    const seen: unknown[] = [];
    const host = mount(
      <JsonControl id="i-data" label="数据" value={{}} onChange={(v) => seen.push(v)} />,
    );
    type(host, "{坏");
    blur(host);
    expect(seen).toEqual([]);
    expect(host.querySelector(".np-field-error")?.textContent).toBe("不是有效的 JSON");
    expect(area(host).getAttribute("aria-invalid")).toBe("true");
    expect(area(host).value).toBe("{坏");
  });

  it("清空算不合法", () => {
    const seen: unknown[] = [];
    const host = mount(
      <JsonControl id="i-data" label="数据" value={{}} onChange={(v) => seen.push(v)} />,
    );
    type(host, "  ");
    blur(host);
    expect(seen).toEqual([]);
    expect(host.querySelector(".np-field-error")).not.toBeNull();
  });
});

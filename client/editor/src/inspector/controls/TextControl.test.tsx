import type { VNode } from "preact";
import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it } from "vitest";
import { TextControl } from "@netpress/editor-sdk";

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

function type(element: HTMLInputElement | HTMLTextAreaElement, text: string): void {
  act(() => {
    element.value = text;
    element.dispatchEvent(new Event("input", { bubbles: true }));
  });
}

afterEach(() => {
  while (hosts.length > 0) render(null, hosts.pop()!);
  document.body.innerHTML = "";
});

describe("文字控件", () => {
  it("画出标签与值", () => {
    const host = mount(
      <TextControl id="b-alt" label="替代文本" value="秦岭" onChange={() => {}} help="帮助" />,
    );
    expect(host.querySelector(".np-label")?.textContent).toBe("替代文本");
    const element = input(host);
    expect(element.className).toBe("np-input np-input--sm");
    expect(element.value).toBe("秦岭");
    expect(element.getAttribute("aria-describedby")).toBe("b-alt-help");
  });

  it("打字就提交", () => {
    const seen: string[] = [];
    const host = mount(
      <TextControl id="b-alt" label="替代文本" value="" onChange={(v) => seen.push(v)} />,
    );
    type(input(host), "山");
    expect(seen).toEqual(["山"]);
  });

  it("type=url 画成 url 输入框，maxLength 传下去", () => {
    const host = mount(
      <TextControl
        id="b-url"
        label="地址"
        type="url"
        maxLength={20}
        value=""
        onChange={() => {}}
      />,
    );
    expect(input(host).type).toBe("url");
    expect(input(host).maxLength).toBe(20);
  });

  it("multiline 画成文本域", () => {
    const host = mount(
      <TextControl id="b-note" label="说明" multiline value="两行" onChange={() => {}} />,
    );
    const area = host.querySelector<HTMLTextAreaElement>("textarea");
    expect(area?.value).toBe("两行");
    expect(area?.className).toContain("np-textarea");
  });

  it("pattern 不匹配时报错、不提交", () => {
    const seen: string[] = [];
    const host = mount(
      <TextControl
        id="b-anchor"
        label="锚点"
        pattern="[a-z0-9-]+"
        value=""
        onChange={(v) => seen.push(v)}
      />,
    );
    type(input(host), "秦岭");
    expect(seen).toEqual([]);
    expect(host.querySelector(".np-field-error")?.textContent).toBe("格式不对");
    expect(input(host).getAttribute("aria-invalid")).toBe("true");
    type(input(host), "qinling");
    expect(seen).toEqual(["qinling"]);
    expect(host.querySelector(".np-field-error")).toBeNull();
  });
});

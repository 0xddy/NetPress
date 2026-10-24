import type { VNode } from "preact";
import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it } from "vitest";
import { RichTextControl } from "@netpress/editor-sdk";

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

describe("行内富文本控件", () => {
  it("是多行文本，帮助说能写 HTML", () => {
    const host = mount(
      <RichTextControl
        id="j-cap"
        label="说明"
        value="秋天的<strong>秦岭</strong>"
        onChange={() => {}}
      />,
    );
    const area = host.querySelector<HTMLTextAreaElement>("textarea");
    expect(area?.value).toBe("秋天的<strong>秦岭</strong>");
    expect(host.querySelector(".np-help")?.textContent).toBe("可以写简单的 HTML 标签");
  });

  it("改了就提交，帮助文字能换", () => {
    const seen: string[] = [];
    const host = mount(
      <RichTextControl
        id="j-cap"
        label="说明"
        value=""
        help="图片下面那行字"
        onChange={(v) => seen.push(v)}
      />,
    );
    expect(host.querySelector(".np-help")?.textContent).toBe("图片下面那行字");
    const area = host.querySelector<HTMLTextAreaElement>("textarea")!;
    act(() => {
      area.value = "出处";
      area.dispatchEvent(new Event("input", { bubbles: true }));
    });
    expect(seen).toEqual(["出处"]);
  });
});

import { readFileSync } from "node:fs";
import type { VNode } from "preact";
import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it } from "vitest";
import { describedBy, errorId, FieldFrame, helpId } from "@netpress/editor-sdk";

const hostCss = readFileSync("../npui/src/index.css", "utf8");
const formCss = readFileSync("../npui/src/components/form.css", "utf8");
const buttonCss = readFileSync("../npui/src/components/button.css", "utf8");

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

describe("字段外壳", () => {
  it("宿主提供公开的基础表单与按钮类，SDK 字段画标签、帮助与错误行", () => {
    // 只固定插件指南承诺的类；不约束宿主布局、嵌套结构或编辑器内部类。
    expect(hostCss).toContain('@import url("./components/form.css")');
    expect(hostCss).toContain('@import url("./components/button.css")');
    for (const name of [
      "np-field",
      "np-label",
      "np-help",
      "np-field-error",
      "np-input",
      "np-select",
      "np-textarea",
    ]) {
      expect(formCss).toMatch(new RegExp(`\\.${name}(?=[\\s,{:])`));
    }
    for (const name of ["np-btn", "np-btn--sm", "np-btn--primary", "np-btn--ghost"]) {
      expect(buttonCss).toMatch(new RegExp(`\\.${name}(?=[\\s,{:])`));
    }
    const host = mount(
      <FieldFrame id="a-alt" label="替代文本" help="给看不到图的人描述它。" error="格式不对">
        <input id="a-alt" />
      </FieldFrame>,
    );
    const field = host.querySelector(".np-field");
    expect(field).not.toBeNull();
    const label = host.querySelector("label.np-label");
    expect(label?.textContent).toBe("替代文本");
    expect(label?.getAttribute("for")).toBe("a-alt");
    const help = host.querySelector(".np-help");
    expect(help?.id).toBe(helpId("a-alt"));
    const error = host.querySelector(".np-field-error");
    expect(error?.getAttribute("role")).toBe("alert");
    expect(error?.id).toBe(errorId("a-alt"));
    expect(error?.textContent).toBe("格式不对");
  });

  it("htmlFor 为 false 时标签画成 span", () => {
    const host = mount(<FieldFrame id="a-bg" label="背景" htmlFor={false} />);
    expect(host.querySelector("label.np-label")).toBeNull();
    expect(host.querySelector("span.np-label")?.textContent).toBe("背景");
  });

  it("不给标签就不画（开关自己带文字）", () => {
    const host = mount(<FieldFrame id="a-map" help="说明" />);
    expect(host.querySelector(".np-label")).toBeNull();
    expect(host.querySelector(".np-help")).not.toBeNull();
  });

  it("describedBy 按有没有帮助 / 错误拼", () => {
    expect(describedBy("x", undefined, null)).toBeUndefined();
    expect(describedBy("x", "帮助", null)).toBe("x-help");
    expect(describedBy("x", undefined, "错")).toBe("x-error");
    expect(describedBy("x", "帮助", "错")).toBe("x-help x-error");
  });
});

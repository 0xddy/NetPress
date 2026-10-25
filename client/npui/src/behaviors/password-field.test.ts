import { beforeEach, describe, expect, it } from "vitest";

// jsdom 没有动画；这里测生成、强度分档、显隐、弱密码确认与提交前填「重复密码」
const { estimate, generate, init } = await import("./password-field");

init();

function click(el: Element): void {
  el.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 }));
}

function type(input: HTMLInputElement, value: string): void {
  input.value = value;
  input.dispatchEvent(new Event("input", { bubbles: true }));
}

describe("generate / estimate", () => {
  it("生成 24 位、只用 wp_generate_password 的字符集、每次不同", () => {
    const a = generate();
    const b = generate();
    expect(a).toHaveLength(24);
    expect(a).toMatch(/^[A-Za-z0-9!@#$%^&*()]{24}$/);
    expect(a).not.toBe(b);
  });

  it("分档同 WordPress 的叫法：空 / 非常弱 / 弱 / 中等 / 强", () => {
    expect(estimate("")).toBe("empty");
    expect(estimate("abc")).toBe("short");
    expect(estimate("Abcdef12")).toBe("short");
    expect(estimate("password123")).toBe("short");
    expect(estimate("aaaaaaaaaaaa")).toBe("short");
    expect(estimate("qwe7x")).toBe("bad");
    expect(estimate("qwe7xzp")).toBe("good");
    expect(estimate("correct horse battery staple 9!")).toBe("strong");
    expect(estimate(generate())).toBe("strong");
  });

  it("本页的用户名、邮箱当成已知词", () => {
    expect(estimate("zhangsan2026")).toBe("strong");
    expect(estimate("zhangsan2026", ["zhangsan"])).toBe("bad");
  });
});

describe("[data-np-pw]（可收起：编辑用户 / 个人资料）", () => {
  beforeEach(() => {
    document.body.innerHTML = `
      <form id="f">
        <div data-np-pw="pw" data-np-pw-collapsible>
          <button type="button" data-np-pw-generate aria-expanded="false">设置新密码</button>
          <div class="np-hide-if-js" data-np-pw-wrap>
            <div><input type="password" id="pw" name="newPassword" /><div hidden data-np-pw-strength></div></div>
            <button type="button" data-np-pw-toggle aria-label="隐藏密码"><span data-np-pw-icon="hide"></span><span data-np-pw-icon="show" hidden></span><span data-np-pw-toggle-text>隐藏</span></button>
            <button type="button" data-np-pw-cancel>取消</button>
          </div>
        </div>
        <div data-np-pw-confirm="pw"><input type="password" id="pw2" name="confirm" /></div>
        <div data-np-pw-weak="pw" hidden><input type="checkbox" name="pw_weak" /></div>
        <div data-np-pw-extra="pw"><input type="password" id="cur" name="current" /></div>
        <button type="submit" data-np-pw-submit>更新</button>
      </form>`;
    init();
  });

  const $ = <T extends HTMLElement>(selector: string): T => document.querySelector<T>(selector)!;

  it("一开始收着：密码框禁用，「重复」行与「当前密码」行藏起来", () => {
    expect($<HTMLInputElement>("#pw").disabled).toBe(true);
    expect($("[data-np-pw-wrap]").hidden).toBe(true);
    expect($("[data-np-pw-confirm]").hidden).toBe(true);
    expect($("[data-np-pw-extra]").hidden).toBe(true);
  });

  it("「设置新密码」：露出来、生成明文、强度强、aria-expanded", () => {
    click($("[data-np-pw-generate]"));
    const field = $<HTMLInputElement>("#pw");
    expect(field.disabled).toBe(false);
    expect(field.type).toBe("text");
    expect(field.value).toHaveLength(24);
    expect($("[data-np-pw-wrap]").hidden).toBe(false);
    expect($("[data-np-pw-generate]").getAttribute("aria-expanded")).toBe("true");
    expect($("[data-np-pw-strength]").textContent).toBe("强");
    expect($("[data-np-pw-extra]").hidden).toBe(false);
  });

  it("弱密码：出「确认使用弱密码」，没勾之前提交按钮禁用", () => {
    click($("[data-np-pw-generate]"));
    type($<HTMLInputElement>("#pw"), "abc");
    expect($("[data-np-pw-strength]").textContent).toBe("非常弱");
    expect($("[data-np-pw-weak]").hidden).toBe(false);
    expect($<HTMLButtonElement>("[data-np-pw-submit]").disabled).toBe(true);
    const weak = $<HTMLInputElement>("[data-np-pw-weak] input");
    weak.checked = true;
    weak.dispatchEvent(new Event("change", { bubbles: true }));
    expect($<HTMLButtonElement>("[data-np-pw-submit]").disabled).toBe(false);
  });

  it("隐藏 / 显示切换文字与读屏名", () => {
    click($("[data-np-pw-generate]"));
    click($("[data-np-pw-toggle]"));
    expect($<HTMLInputElement>("#pw").type).toBe("password");
    expect($("[data-np-pw-toggle]").getAttribute("aria-label")).toBe("显示密码");
    expect($("[data-np-pw-toggle-text]").textContent).toBe("显示");
  });

  it("取消：清空、禁用、收起，提交按钮恢复", () => {
    click($("[data-np-pw-generate]"));
    type($<HTMLInputElement>("#pw"), "abc");
    click($("[data-np-pw-cancel]"));
    const field = $<HTMLInputElement>("#pw");
    expect(field.value).toBe("");
    expect(field.disabled).toBe(true);
    expect($("[data-np-pw-wrap]").hidden).toBe(true);
    expect($("[data-np-pw-generate]").getAttribute("aria-expanded")).toBe("false");
    expect($<HTMLButtonElement>("[data-np-pw-submit]").disabled).toBe(false);
  });

  it("提交前切回密文，「重复」填成同一个值", () => {
    click($("[data-np-pw-generate]"));
    const form = $<HTMLFormElement>("#f");
    form.addEventListener("submit", (e) => e.preventDefault());
    form.dispatchEvent(new SubmitEvent("submit", { bubbles: true, cancelable: true }));
    expect($<HTMLInputElement>("#pw").type).toBe("password");
    expect($<HTMLInputElement>("#pw2").value).toBe($<HTMLInputElement>("#pw").value);
  });
});

describe("[data-np-pw-reveal]（添加用户）", () => {
  it("一进页面就生成一个并明文显示", () => {
    document.body.innerHTML = `
      <form><div data-np-pw="np" data-np-pw-reveal="1">
        <button type="button" data-np-pw-generate>生成密码</button>
        <div data-np-pw-wrap><div><input type="password" id="np" name="password" /><div hidden data-np-pw-strength></div></div></div>
      </div></form>`;
    init();
    const field = document.getElementById("np") as HTMLInputElement;
    expect(field.type).toBe("text");
    expect(field.value).toHaveLength(24);
  });
});

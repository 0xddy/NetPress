import { beforeEach, describe, expect, it } from "vitest";

const { generate, init, score, strength } = await import("./password");
const reveal = await import("./reveal");

init();
reveal.init();

function input(el: HTMLInputElement, value: string): void {
  el.value = value;
  el.dispatchEvent(new Event("input", { bubbles: true }));
}

describe("密码强度（同 AccountService.Measure）", () => {
  it("长度、大小写、数字与符号各一分", () => {
    expect(score("")).toBe(-1);
    expect(score("abc")).toBe(0);
    expect(score("abcdefgh")).toBe(1);
    expect(score("abcdefghijkl")).toBe(2);
    expect(score("Abcdefghijkl")).toBe(3);
    expect(score("Abcdefghijk1!")).toBe(4);
  });

  it("分档：非常弱 / 弱 / 中等 / 强，确认框不一致为不匹配", () => {
    expect(strength("")).toBe("empty");
    expect(strength("abc")).toBe("short");
    expect(strength("abcdefghijkl")).toBe("bad");
    expect(strength("Abcdefghijkl")).toBe("good");
    expect(strength("Abcdefghijk1!")).toBe("strong");
    expect(strength("Abcdefghijk1!", "x")).toBe("mismatch");
  });

  it("生成的 18 位密码总是「强」", () => {
    for (let i = 0; i < 20; i++) {
      const value = generate(18);
      expect(value).toHaveLength(18);
      expect(strength(value)).toBe("strong");
    }
  });
});

describe("安装向导的密码行", () => {
  beforeEach(() => {
    document.body.innerHTML = `
      <form id="f">
        <input id="p" type="password" data-np-pw-strength="r" data-np-caps />
        <div id="r"></div>
        <button type="button" data-np-reveal="p" aria-pressed="false"><span data-np-reveal-text>显示</span></button>
        <input id="again" type="password" data-np-pw-sync="p" />
        <div data-np-pw-weak hidden><input type="checkbox" id="weak" /></div>
        <button type="submit" id="go" data-np-pw-submit>安装</button>
      </form>`;
  });

  it("弱密码出「确认使用弱密码」并卡住提交，勾上放行；强密码收起", () => {
    const p = document.getElementById("p") as HTMLInputElement;
    const weak = document.querySelector<HTMLElement>("[data-np-pw-weak]")!;
    const go = document.getElementById("go") as HTMLButtonElement;
    input(p, "abc");
    expect(document.getElementById("r")!.textContent).toBe("非常弱");
    expect(document.getElementById("r")!.classList.contains("is-short")).toBe(true);
    expect(weak.hidden).toBe(false);
    expect(go.disabled).toBe(true);
    const box = document.getElementById("weak") as HTMLInputElement;
    box.checked = true;
    box.dispatchEvent(new Event("change", { bubbles: true }));
    expect(go.disabled).toBe(false);
    input(p, "Abcdefghijk1!");
    expect(document.getElementById("r")!.textContent).toBe("强");
    expect(weak.hidden).toBe(true);
    expect(go.disabled).toBe(false);
  });

  it("空密码禁用提交并取消勾选", () => {
    const p = document.getElementById("p") as HTMLInputElement;
    const box = document.getElementById("weak") as HTMLInputElement;
    box.checked = true;
    input(p, "");
    expect((document.getElementById("go") as HTMLButtonElement).disabled).toBe(true);
    expect(box.checked).toBe(false);
  });

  it("重复密码随输入抄过去", () => {
    input(document.getElementById("p") as HTMLInputElement, "Zx9!Zx9!Zx9!");
    expect((document.getElementById("again") as HTMLInputElement).value).toBe("Zx9!Zx9!Zx9!");
  });

  it("显示 / 隐藏：切 type、标签与文字，提交前改回密文", () => {
    const p = document.getElementById("p") as HTMLInputElement;
    const button = document.querySelector<HTMLElement>("[data-np-reveal]")!;
    button.click();
    expect(p.type).toBe("text");
    expect(button.getAttribute("aria-label")).toBe("隐藏密码");
    expect(button.textContent).toBe("隐藏");
    const form = document.getElementById("f") as HTMLFormElement;
    form.addEventListener("submit", (e) => e.preventDefault());
    form.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
    expect(p.type).toBe("password");
    expect(button.getAttribute("aria-pressed")).toBe("false");
  });

  it("大写锁定：开着出提示，关了收起", () => {
    const p = document.getElementById("p") as HTMLInputElement;
    const down = (caps: boolean): void => {
      const event = new KeyboardEvent("keydown", { key: caps ? "A" : "a", bubbles: true });
      Object.defineProperty(event, "getModifierState", { value: (key: string) => key === "CapsLock" && caps });
      p.dispatchEvent(event);
    };
    down(true);
    const warning = document.getElementById("p-caps");
    expect(warning?.hidden).toBe(false);
    expect(warning?.textContent).toContain("大写锁定已打开。");
    down(false);
    expect(warning?.hidden).toBe(true);
  });
});

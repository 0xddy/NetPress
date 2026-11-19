import { afterEach, describe, expect, it } from "vitest";

import { format, init, parse } from "./datepicker";

function page(html: string): HTMLInputElement {
  document.head.innerHTML = '<meta name="np-utc-offset" content="480">';
  document.body.innerHTML = `<div class="np-app"><form>${html}</form></div>`;
  init();
  return document.querySelector("input")!;
}

function panel(): HTMLElement | null {
  return document.querySelector(".np-picker--float");
}

function click(selector: string): void {
  panel()!.querySelector<HTMLElement>(selector)!.click();
}

afterEach(() => {
  document.body.click();
  document.body.innerHTML = "";
  document.head.innerHTML = "";
});

describe("日期的解析与写法", () => {
  it("认几种常见写法，统一写成 2026-10-23（日期时间再加 08:00）", () => {
    for (const text of ["2026-10-23", "2026/10/23", "2026.10.23", "20261023"]) {
      expect(format(parse(text, "date")!, "date")).toBe("2026-10-23");
    }

    expect(format(parse("2026-10-23T08:05", "datetime")!, "datetime")).toBe("2026-10-23 08:05");
    expect(format(parse("2026/10/23 8:05", "datetime")!, "datetime")).toBe("2026-10-23 08:05");
    expect(format(parse("2026-10-23", "datetime")!, "datetime")).toBe("2026-10-23 00:00");
  });

  it("不存在的日子与写错的时间认不出来", () => {
    expect(parse("2026-02-30", "date")).toBeNull();
    expect(parse("2026-10-23 25:00", "datetime")).toBeNull();
    expect(parse("2026-10-23 08:00", "date")).toBeNull();
    expect(parse("明天", "date")).toBeNull();
  });
});

describe("日期选择器", () => {
  it("把原生日期框换成文本框，加日历图标与清除按钮", () => {
    const input = page('<input class="np-input" type="date" name="d" value="2026-10-25" />');
    expect(input.type).toBe("text");
    expect(input.name).toBe("d");
    expect(input.value).toBe("2026-10-25");
    expect(input.parentElement!.classList.contains("np-input-wrap--icon")).toBe(true);
    expect(input.parentElement!.querySelector<HTMLElement>("[data-np-date-clear]")!.hidden).toBe(
      false,
    );
  });

  it("日期时间框把服务端的 T 写法显示成空格", () => {
    const input = page(
      '<input class="np-input" type="datetime-local" name="at" value="2026-10-25T12:55" />',
    );
    expect(input.value).toBe("2026-10-25 12:55");
  });

  it("日期面板点日子就写回并关闭；周一开头、6 周 42 格", () => {
    const input = page('<input class="np-input" type="date" name="d" value="2026-10-25" />');
    input.click();
    expect(panel()).not.toBeNull();
    expect(input.getAttribute("role")).toBe("combobox");
    expect(input.getAttribute("aria-expanded")).toBe("true");
    expect(input.getAttribute("aria-controls")).toBe(panel()!.id);
    expect(panel()!.querySelectorAll(".np-day")).toHaveLength(42);
    expect(panel()!.querySelector(".np-day")!.getAttribute("aria-label")).toBe(
      "2026 年 9 月 28 日 星期一",
    );
    expect(panel()!.querySelector('[aria-pressed="true"]')!.textContent).toBe("25");

    click('[data-key="d:2026-10-28"]');
    expect(input.value).toBe("2026-10-28");
    expect(panel()).toBeNull();
    expect(input.getAttribute("aria-expanded")).toBe("false");
    expect(input.hasAttribute("aria-controls")).toBe(false);
    expect(document.activeElement).toBe(input);
  });

  it("翻月、切到月份选择再回来", () => {
    const input = page('<input class="np-input" type="date" name="d" value="2026-10-25" />');
    input.click();
    click('[data-key="next-month"]');
    expect(panel()!.querySelector('[data-key="title"]')!.textContent).toBe("2026 年 11 月");
    click('[data-key="title"]');
    expect(panel()!.querySelectorAll(".np-calendar__months .np-day")).toHaveLength(12);
    click('[data-key="mo:3"]');
    expect(panel()!.querySelector('[data-key="title"]')!.textContent).toBe("2026 年 3 月");
  });

  it("日期时间面板点日子、时、分不写回，点「确定」才写回", () => {
    const input = page(
      '<input class="np-input" type="datetime-local" name="at" value="2026-10-25T12:55" />',
    );
    input.click();
    click('[data-key="d:2026-10-27"]');
    click('[data-key="h:9"]');
    click('[data-key="m:30"]');
    expect(input.value).toBe("2026-10-25 12:55");
    expect(panel()!.querySelector('[data-key="m:55"]')).not.toBeNull();

    click('[data-key="ok"]');
    expect(input.value).toBe("2026-10-27 09:30");
    expect(panel()).toBeNull();
  });

  it("页脚写站点时区的偏移", () => {
    const input = page('<input class="np-input" type="datetime-local" name="at" value="" />');
    input.click();
    expect(panel()!.querySelector(".np-picker__foot")!.textContent).toContain("UTC+08:00");
    expect(panel()!.querySelector<HTMLButtonElement>('[data-key="ok"]')!.disabled).toBe(true);
  });

  it("清除按钮清空并隐藏自己；手写的值失焦后统一写法，写错标红", () => {
    const input = page('<input class="np-input" type="date" name="d" value="2026-10-25" />');
    const clear = input.parentElement!.querySelector<HTMLElement>("[data-np-date-clear]")!;
    clear.click();
    expect(input.value).toBe("");
    expect(clear.hidden).toBe(true);

    input.value = "2026/1/5";
    input.dispatchEvent(new Event("change", { bubbles: true }));
    expect(input.value).toBe("2026-01-05");
    input.value = "2026-13-40";
    input.dispatchEvent(new Event("change", { bubbles: true }));
    expect(input.getAttribute("aria-invalid")).toBe("true");
  });

  it("方向键在日历里移动焦点，跨月时跟着翻页；Esc 关掉回到输入框", () => {
    const input = page('<input class="np-input" type="date" name="d" value="2026-10-31" />');
    input.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
    expect((document.activeElement as HTMLElement).dataset["key"]).toBe("d:2026-10-31");
    document.activeElement!.dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }),
    );
    expect((document.activeElement as HTMLElement).dataset["key"]).toBe("d:2026-11-01");
    expect(panel()!.querySelector('[data-key="title"]')!.textContent).toBe("2026 年 11 月");
    document.activeElement!.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Escape", bubbles: true }),
    );
    expect(panel()).toBeNull();
    expect(document.activeElement).toBe(input);
  });
});

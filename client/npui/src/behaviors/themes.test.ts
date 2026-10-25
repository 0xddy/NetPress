import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// jsdom 没有 Element.animate：关浮层的淡出直接到终态
const { init, matches, search } = await import("./themes");

const card = (id: string, name: string, text: string): string => `
  <div class="pg-theme" data-np-theme="${id}" data-name="${name}" data-search="${text}">
    <a class="pg-theme__shot" href="/admin/themes?theme=${id}" data-np-theme-more aria-label="主题详情：${name}"></a>
    <h2 class="pg-theme__name">${name}</h2>
    <div class="pg-theme__actions"><button type="submit">启用</button></div>
  </div>`;

const overlay = (id: string): string => `
  <div class="pg-overlay" data-np-theme-overlay="${id}" hidden>
    <a class="pg-overlay__backdrop" href="/admin/themes" data-np-theme-close></a>
    <div class="pg-overlay__wrap" role="dialog" tabindex="0">
      <div class="pg-overlay__header">
        <a href="#" data-np-theme-nav="prev">‹</a><a href="#" data-np-theme-nav="next">›</a><a href="/admin/themes" data-np-theme-close>×</a>
      </div>
      <div class="pg-overlay__actions"><a class="np-btn" href="/x">设置</a></div>
    </div>
  </div>`;

function visibleOverlay(): string | undefined {
  return [...document.querySelectorAll<HTMLElement>("[data-np-theme-overlay]")].find((o) => !o.hidden)?.dataset["npThemeOverlay"];
}

beforeEach(() => {
  history.replaceState(null, "", "/admin/themes");
  document.body.innerHTML = `
    <span data-np-theme-count>3</span>
    <p data-np-theme-none hidden>未找到主题，请重新搜索。</p>
    <div class="pg-themes" data-np-themes>
      ${card("aurora", "Aurora", "Aurora aurora 默认主题")}${card("starter", "Starter", "Starter starter 开发模板")}${card("dark", "Dark", "Dark dark 深色 子主题")}
    </div>
    ${overlay("aurora")}${overlay("starter")}${overlay("dark")}`;
  init();
  search("");
});

afterEach(() => {
  vi.useRealTimers();
});

function click(el: Element, init: MouseEventInit = {}): void {
  el.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, button: 0, ...init }));
}

describe("搜索", () => {
  it("空格分开的词都要出现", () => {
    expect(matches("Dark dark 深色 子主题", "dark 子")).toBe(true);
    expect(matches("Dark dark 深色 子主题", "dark 默认")).toBe(false);
  });

  it("筛卡片、改计数、没结果时出提示并播报", () => {
    search("star");
    expect([...document.querySelectorAll<HTMLElement>("[data-np-theme]")].filter((c) => !c.hidden).map((c) => c.dataset["npTheme"])).toEqual(["starter"]);
    expect(document.querySelector("[data-np-theme-count]")!.textContent).toBe("1");
    expect(location.search).toBe("?q=star");
    search("zzz");
    expect(document.querySelector<HTMLElement>("[data-np-theme-none]")!.hidden).toBe(false);
    expect(document.getElementById("np-a11y-speak-polite")!.textContent).toBe("未找到主题，请重新搜索。");
  });
});

describe("详情浮层", () => {
  it("点卡片打开（不跳页），点按钮不打开", () => {
    click(document.querySelector("[data-np-theme='starter'] .pg-theme__actions button")!);
    expect(visibleOverlay()).toBeUndefined();
    click(document.querySelector("[data-np-theme='starter'] .pg-theme__name")!);
    expect(visibleOverlay()).toBe("starter");
    expect(location.search).toBe("?theme=starter");
    expect(document.body.classList.contains("np-modal-open")).toBe(true);
  });

  it("‹ › 在看得见的卡片里换，到头的灰掉；Alt + ← / → 也能换", () => {
    click(document.querySelector("[data-np-theme='aurora'] .pg-theme__shot")!);
    const prev = document.querySelector("[data-np-theme-overlay='aurora'] [data-np-theme-nav='prev']")!;
    expect(prev.getAttribute("aria-disabled")).toBe("true");
    click(document.querySelector("[data-np-theme-overlay='aurora'] [data-np-theme-nav='next']")!);
    expect(visibleOverlay()).toBe("starter");
    document.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", altKey: true, bubbles: true }));
    expect(visibleOverlay()).toBe("dark");
    expect(document.querySelector("[data-np-theme-overlay='dark'] [data-np-theme-nav='next']")!.getAttribute("aria-disabled")).toBe("true");
    // 不按 Alt 的方向键不管（留给读屏）
    document.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowLeft", bubbles: true }));
    expect(visibleOverlay()).toBe("dark");
  });

  it("搜索后只在结果里换", () => {
    search("dark");
    click(document.querySelector("[data-np-theme='dark'] .pg-theme__shot")!);
    expect(document.querySelector("[data-np-theme-overlay='dark'] [data-np-theme-nav='prev']")!.getAttribute("aria-disabled")).toBe("true");
  });

  it("Esc 关闭、地址回到列表、焦点回到卡片", async () => {
    click(document.querySelector("[data-np-theme='starter'] .pg-theme__shot")!);
    document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(visibleOverlay()).toBeUndefined();
    expect(location.search).toBe("");
    expect(document.activeElement).toBe(document.querySelector("[data-np-theme='starter'] [data-np-theme-more]"));
    expect(document.body.classList.contains("np-modal-open")).toBe(false);
  });
});

import { afterEach, describe, expect, it, vi } from "vitest";

const { HINT_DELAY, init } = await import("./hint");

init();

describe("按钮提示气泡（wp-tooltip）", () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it("移入 300ms 后出现，移出立刻收起", () => {
    vi.useFakeTimers();
    document.body.innerHTML = `<button type="button" id="b" data-np-hint="上移" aria-label="上移"></button><span id="other"></span>`;
    const button = document.getElementById("b")!;
    button.dispatchEvent(new MouseEvent("mouseover", { bubbles: true }));
    vi.advanceTimersByTime(HINT_DELAY - 1);
    expect(document.getElementById("np-hint")?.hidden ?? true).toBe(true);
    vi.advanceTimersByTime(1);
    const bubble = document.getElementById("np-hint")!;
    expect(bubble.hidden).toBe(false);
    expect(bubble.textContent).toBe("上移");
    expect(bubble.getAttribute("role")).toBe("tooltip");
    button.dispatchEvent(new MouseEvent("mouseout", { bubbles: true, relatedTarget: document.getElementById("other") }));
    expect(bubble.hidden).toBe(true);
  });

  it("没到 300ms 就移出，不出现", () => {
    vi.useFakeTimers();
    document.body.innerHTML = `<button type="button" id="b" data-np-hint="下移"></button>`;
    const button = document.getElementById("b")!;
    button.dispatchEvent(new FocusEvent("focusin", { bubbles: true }));
    vi.advanceTimersByTime(100);
    button.dispatchEvent(new FocusEvent("focusout", { bubbles: true }));
    vi.advanceTimersByTime(HINT_DELAY);
    expect(document.getElementById("np-hint")?.hidden ?? true).toBe(true);
  });
});

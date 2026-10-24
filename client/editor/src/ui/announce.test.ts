import { afterEach, describe, expect, it, vi } from "vitest";
import { createAnnouncer } from "./announce";

afterEach(() => {
  vi.useRealTimers();
  document.body.innerHTML = "";
});

describe("播报区", () => {
  it("是视觉隐藏的 polite 区，不是 display: none", () => {
    const root = document.createElement("div");
    document.body.appendChild(root);
    const announcer = createAnnouncer(root);
    const region = root.querySelector("div")!;
    expect(region.getAttribute("aria-live")).toBe("polite");
    expect(region.getAttribute("aria-atomic")).toBe("true");
    // np-sr 是「挪到视口外」的那种隐藏（display: none / hidden 会让读屏跳过整块）
    expect(region.className.split(" ")).toContain("np-sr");
    expect(region.hidden).toBe(false);
    expect(region.getAttribute("aria-hidden")).toBeNull();
    announcer.destroy();
    expect(root.children).toHaveLength(0);
  });

  it("先清空、下一拍再写：同一句连说两次也会再念一遍", () => {
    vi.useFakeTimers();
    const root = document.createElement("div");
    document.body.appendChild(root);
    const announcer = createAnnouncer(root);
    const region = root.querySelector("div")!;

    announcer.announce("已上移");
    expect(region.textContent).toBe("");
    vi.advanceTimersByTime(50);
    expect(region.textContent).toBe("已上移");

    announcer.announce("已上移");
    expect(region.textContent).toBe("");
    vi.advanceTimersByTime(50);
    expect(region.textContent).toBe("已上移");

    announcer.destroy();
  });

  it("连着来几句只留最后一句", () => {
    vi.useFakeTimers();
    const root = document.createElement("div");
    document.body.appendChild(root);
    const announcer = createAnnouncer(root);
    const region = root.querySelector("div")!;
    announcer.announce("已上移");
    announcer.announce("已下移");
    vi.advanceTimersByTime(50);
    expect(region.textContent).toBe("已下移");
    announcer.destroy();
  });
});

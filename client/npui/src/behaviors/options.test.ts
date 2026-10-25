import { describe, expect, it } from "vitest";

const { barTitle, init } = await import("./options");
const { speak } = await import("./speak");
const health = await import("./health");

describe("常规选项：管理栏站点名", () => {
  it("超过 40 个字截断加省略号；空了显示站点地址", () => {
    expect(barTitle("  我的站点  ", "https://www.example.com")).toBe("我的站点");
    expect(barTitle("", "https://www.example.com")).toBe("example.com");
    expect(barTitle("a".repeat(45), "")).toBe(`${"a".repeat(40)}…`);
  });

  it("输入时当场改管理栏", () => {
    document.body.innerHTML = `<span class="np-ab__site">旧</span><input id="n" data-np-site-title="http://localhost:5080" />`;
    init();
    const field = document.getElementById("n") as HTMLInputElement;
    field.value = "新站点";
    field.dispatchEvent(new Event("input", { bubbles: true }));
    expect(document.querySelector(".np-ab__site")!.textContent).toBe("新站点");
  });
});

describe("播报（wp.a11y.speak）", () => {
  it("同一句再说一遍时补一个空格，读屏才会再读", () => {
    speak("屏幕选项已更新。");
    const polite = document.getElementById("np-a11y-speak-polite")!;
    expect(polite.textContent).toBe("屏幕选项已更新。");
    speak("屏幕选项已更新。");
    expect(polite.textContent).toBe("屏幕选项已更新。 ");
    speak("出错了", "assertive");
    expect(polite.textContent).toBe("");
    expect(document.getElementById("np-a11y-speak-assertive")!.textContent).toBe("出错了");
  });
});

describe("站点健康圆环", () => {
  it("算完换上色调、总评与进度，并播报", () => {
    document.body.innerHTML = `
      <div class="pg-health-progress is-loading" data-np-health="is-orange" data-np-health-label="有待改进" data-np-health-offset="120.5" data-np-health-speak="所有站点健康测试均已完成。有些项目需要处理。">
        <svg><circle class="pg-health-ring__bar"></circle></svg><div class="pg-health-label">结果载入中…</div>
      </div>`;
    const element = document.querySelector<HTMLElement>("[data-np-health]")!;
    health.finish(element);
    expect(element.classList.contains("is-loading")).toBe(false);
    expect(element.classList.contains("is-orange")).toBe(true);
    expect(element.querySelector(".pg-health-label")!.textContent).toBe("有待改进");
    expect(element.querySelector<SVGElement>(".pg-health-ring__bar")!.style.getPropertyValue("stroke-dashoffset")).toBe("120.5px");
    expect(document.getElementById("np-a11y-speak-polite")!.textContent).toBe("所有站点健康测试均已完成。有些项目需要处理。");
  });
});

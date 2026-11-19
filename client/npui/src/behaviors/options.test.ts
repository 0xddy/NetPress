import { describe, expect, it, vi } from "vitest";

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

describe("阅读设置：主页显示", () => {
  it("选择静态主页时启用两个下拉框，切换显示方式后保留选项", () => {
    document.body.innerHTML = `<fieldset data-np-reading-home>
      <input type="radio" name="frontPage" value="posts" checked />
      <input type="radio" name="frontPage" value="page" />
      <select><option value=""></option><option value="11">首页</option></select>
      <select><option value=""></option><option value="12">博客</option></select>
    </fieldset>`;
    const selects = [...document.querySelectorAll("select")];
    const page = document.querySelector<HTMLInputElement>('[value="page"]')!;
    const posts = document.querySelector<HTMLInputElement>('[value="posts"]')!;

    init();
    expect(selects.map(select => select.disabled)).toEqual([true, true]);
    page.click();
    expect(selects.map(select => select.disabled)).toEqual([false, false]);
    selects[0]!.value = "11";
    selects[1]!.value = "12";
    posts.click();
    expect(selects.map(select => select.disabled)).toEqual([true, true]);
    page.click();
    expect(selects.map(select => select.value)).toEqual(["11", "12"]);
  });
});

describe("常规选项：日期和时间格式", () => {
  it("两组可独立预览自定义输入，切回预设后保留所选示例", async () => {
    function formatGroup(name: string, format: string, example: string): string {
      return `<fieldset id="${name}" data-np-format-preview="/admin/settings/format-preview">
        <label><input type="radio" name="${name}" value="${format}" checked /><span class="np-check__text">${example}</span></label>
        <input type="radio" name="${name}" value="custom" />
        <input data-np-custom-format value="${format}" /><span data-np-format-output>${example}</span>
      </fieldset>`;
    }
    document.body.innerHTML = formatGroup("date", "yyyy", "2026") + formatGroup("time", "HH", "08");
    const date = document.querySelector<HTMLInputElement>("#date [data-np-custom-format]")!;
    const time = document.querySelector<HTMLInputElement>("#time [data-np-custom-format]")!;
    const datePreview = document.querySelector("#date [data-np-format-output]")!;
    const timePreview = document.querySelector("#time [data-np-format-output]")!;
    const dateCustom = document.querySelector<HTMLInputElement>('#date [value="custom"]')!;
    const requests: { url: URL; signal: AbortSignal; respond: (value: Response) => void }[] = [];
    const fetch = vi.spyOn(globalThis, "fetch").mockImplementation((url, init) =>
      new Promise<Response>((respond) => requests.push({ url: new URL(String(url)), signal: init!.signal!, respond })));
    try {
      init();
      date.focus();
      date.value = "yyyy' & 'MM";
      date.dispatchEvent(new Event("input", { bubbles: true }));
      expect(dateCustom.checked).toBe(true);
      expect(document.activeElement).toBe(date);
      expect(requests[0]!.url.pathname).toBe("/admin/settings/format-preview");
      expect(requests[0]!.url.searchParams.get("format")).toBe(date.value);

      time.value = "HH:mm";
      time.dispatchEvent(new Event("input", { bubbles: true }));
      expect(requests[0]!.signal.aborted).toBe(false);
      requests[1]!.respond(new Response("08:05"));
      await vi.waitFor(() => expect(timePreview.textContent).toBe("08:05"));

      date.value = "%";
      date.dispatchEvent(new Event("input", { bubbles: true }));
      requests[2]!.respond(new Response(null, { status: 400 }));
      await vi.waitFor(() => expect(datePreview.textContent).toBe("格式无效。"));
      document.querySelector<HTMLInputElement>('#date input[type="radio"][value="yyyy"]')!.click();
      expect(date.value).toBe("yyyy");
      expect(datePreview.textContent).toBe("2026");
      requests[0]!.respond(new Response("过期结果"));
      await new Promise((resolve) => setTimeout(resolve, 0));
      expect(datePreview.textContent).toBe("2026");

      dateCustom.click();
      expect(requests[3]!.url.searchParams.get("format")).toBe("yyyy");
      requests[3]!.respond(new Response("2027"));
      await vi.waitFor(() => expect(datePreview.textContent).toBe("2027"));
      expect(timePreview.textContent).toBe("08:05");
    } finally {
      fetch.mockRestore();
    }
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

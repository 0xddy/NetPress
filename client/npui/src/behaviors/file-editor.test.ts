import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// jsdom 没有 Element.animate：提示的滑入滑出直接到终态
const fileEditor = await import("./file-editor");
const saveState = await import("./save-state");

async function settle(): Promise<void> {
  for (let i = 0; i < 10; i++) {
    await new Promise((resolve) => setTimeout(resolve, 0));
  }
}

afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
  localStorage.clear();
});

describe("第一次来时的警告", () => {
  beforeEach(() => {
    document.body.innerHTML = `
      <div class="np-app"><p>页面</p>
        <div data-np-file-warning="tpl" hidden><div data-np-file-warning-message><h1>小心！</h1><p>不推荐！</p></div>
          <a href="/admin/themes" data-np-file-warning-back>返回</a><button type="button" data-np-file-warning-dismiss>我明白</button></div>
      </div>`;
  });

  it("显示、焦点在「返回」、背后 aria-hidden；「我明白」后记下、以后不再弹", () => {
    vi.useFakeTimers();
    fileEditor.init();
    const warning = document.querySelector<HTMLElement>("[data-np-file-warning]")!;
    expect(warning.hidden).toBe(false);
    expect(warning.parentElement).toBe(document.body);
    expect(document.activeElement?.textContent).toBe("返回");
    expect(document.querySelector(".np-app")!.getAttribute("aria-hidden")).toBe("true");
    vi.advanceTimersByTime(1000);
    expect(document.getElementById("np-a11y-speak-assertive")!.textContent).toBe("小心！不推荐！");
    document.querySelector<HTMLElement>("[data-np-file-warning-dismiss]")!.click();
    expect(document.querySelector("[data-np-file-warning]")).toBeNull();
    expect(document.querySelector(".np-app")!.hasAttribute("aria-hidden")).toBe(false);
    expect(JSON.parse(localStorage.getItem("np.dismissed") ?? "[]")).toContain("tpl");
  });

  it("记过就直接拿掉", () => {
    localStorage.setItem("np.dismissed", JSON.stringify(["tpl"]));
    fileEditor.init();
    expect(document.querySelector("[data-np-file-warning]")).toBeNull();
  });
});

describe("保存与行号", () => {
  beforeEach(() => {
    document.body.innerHTML = `
      <form method="post" data-np-file-editor data-np-save-url="/admin/_actions/template-save" data-np-confirm-leave>
        <input type="hidden" name="path" value="layouts/base.liquid" />
        <pre data-np-gutter>1\n2</pre>
        <textarea name="content" rows="2">a\nb</textarea>
        <div data-np-file-notices></div>
        <button type="submit">更新文件</button><span data-np-file-spinner></span>
      </form>`;
    fileEditor.init();
  });

  it("行号跟着内容走", () => {
    const area = document.querySelector("textarea")!;
    area.value = "a\nb\nc\nd";
    area.dispatchEvent(new Event("input", { bubbles: true }));
    expect(document.querySelector("[data-np-gutter]")!.textContent).toBe("1\n2\n3\n4");
    expect(area.rows).toBe(4);
  });

  it("Ajax 保存：成功出「文件修改成功。」，再改就收起", async () => {
    const fetch = vi.fn(async () => new Response(JSON.stringify({ success: true, message: "文件修改成功。" }), { headers: { "content-type": "application/json" } }));
    vi.stubGlobal("fetch", fetch);
    const form = document.querySelector("form")!;
    const event = new SubmitEvent("submit", { bubbles: true, cancelable: true });
    form.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    expect(document.querySelector("textarea")!.readOnly).toBe(true);
    expect(document.querySelector("[data-np-file-spinner]")!.classList.contains("is-active")).toBe(true);
    await settle();
    const container = document.querySelector<HTMLElement>("[data-np-file-notices]")!;
    expect(fileEditor.noticeTexts(container)).toEqual(["文件修改成功。"]);
    expect(document.querySelector("textarea")!.readOnly).toBe(false);
    document.querySelector("textarea")!.dispatchEvent(new Event("input", { bubbles: true }));
    await settle();
    expect(container.querySelector(".np-banner")).toBeNull();
  });

  it("校验错误：出错误提示带行号，仍算有改动；Ctrl+S 也保存", async () => {
    const fetch = vi.fn(async () => new Response(JSON.stringify({ success: false, errors: [{ line: 2, message: "坏了" }] }), { headers: { "content-type": "application/json" } }));
    vi.stubGlobal("fetch", fetch);
    // jsdom 没有 requestSubmit 的提交者语义，这里直接派发 submit
    const form = document.querySelector("form")!;
    form.requestSubmit = () => form.dispatchEvent(new SubmitEvent("submit", { bubbles: true, cancelable: true }));
    document.dispatchEvent(new KeyboardEvent("keydown", { key: "s", ctrlKey: true, bubbles: true, cancelable: true }));
    await settle();
    expect(fetch).toHaveBeenCalledTimes(1);
    const container = document.querySelector<HTMLElement>("[data-np-file-notices]")!;
    expect(fileEditor.noticeTexts(container)).toEqual(["在您更新此文件前必须修正 1 个错误。"]);
    expect(container.textContent).toContain("第 2 行");
    expect(form.hasAttribute("data-np-dirty")).toBe(true);
  });
});

describe("保存按钮的状态", () => {
  beforeEach(() => {
    document.body.innerHTML = `
      <form><input name="a" /><button type="submit" data-np-save-state="clean">保存更改</button></form>
      <form><input name="b" /><button type="submit" data-np-save-state="dirty">保存更改</button></form>`;
    saveState.init();
  });

  it("没改动时「已保存」灰掉，一改就可点；带着没存上的值回来时一开始就可点", () => {
    const [clean, dirty] = [...document.querySelectorAll("button")];
    expect(clean!.disabled).toBe(true);
    expect(clean!.textContent).toBe("已保存");
    expect(dirty!.disabled).toBe(false);
    document.querySelector("input[name='a']")!.dispatchEvent(new Event("input", { bubbles: true }));
    expect(clean!.disabled).toBe(false);
    expect(clean!.textContent).toBe("保存更改");
  });
});

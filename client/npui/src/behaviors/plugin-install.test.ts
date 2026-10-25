import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// jsdom 没有 Element.animate：淡入淡出直接到终态
const install = await import("./plugin-install");
const modal = await import("./plugin-modal");

afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

function click(el: Element): void {
  el.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 }));
}

describe("安装插件页", () => {
  beforeEach(() => {
    document.body.innerHTML = `
      <a href="?tab=upload" data-np-upload-toggle="up">上传插件</a>
      <div id="up" hidden><form data-np-upload-form><input type="file" name="file" /><button type="submit">立即安装</button></form></div>
      <form id="np-plugin-actions" action="/admin/_actions/plugins"><input type="hidden" name="__RequestVerificationToken" value="t" /></form>
      <div class="pg-card" data-np-card>
        <ul>
          <li><a class="np-btn" href="?install=x" data-np-plugin-install="x" data-name="甲 1.0" data-np-source="local"><span data-np-button-text>立即安装</span></a></li>
          <li hidden data-np-plugin-activate-item><button type="submit" data-np-plugin-activate>启用</button></li>
        </ul>
        <div class="pg-card__bottom"></div>
      </div>`;
    install.init();
  });

  it("「上传插件」是开关按钮：就地显示 / 藏起上传区，不跳页；没选文件时「立即安装」灰掉", () => {
    const toggle = document.querySelector<HTMLElement>("[data-np-upload-toggle]")!;
    expect(toggle.getAttribute("role")).toBe("button");
    expect(toggle.getAttribute("aria-expanded")).toBe("false");
    click(toggle);
    expect(document.getElementById("up")!.hidden).toBe(false);
    expect(toggle.getAttribute("aria-expanded")).toBe("true");
    expect(document.querySelector<HTMLButtonElement>("#up button")!.disabled).toBe(true);
  });

  it("立即安装：正在安装… → 已安装！→ 1 秒后换成「启用」", async () => {
    vi.useFakeTimers();
    vi.stubGlobal("fetch", vi.fn(async () => new Response(JSON.stringify({ success: true, pluginName: "甲" }), { headers: { "content-type": "application/json" } })));
    const button = document.querySelector<HTMLElement>("[data-np-plugin-install]")!;
    click(button);
    expect(button.textContent).toBe("正在安装…");
    expect(button.classList.contains("is-updating")).toBe(true);
    await vi.advanceTimersByTimeAsync(10);
    expect(button.textContent).toBe("已安装！");
    expect(button.getAttribute("aria-disabled")).toBe("true");
    expect(document.querySelector<HTMLElement>("[data-np-plugin-activate-item]")!.hidden).toBe(true);
    await vi.advanceTimersByTimeAsync(1000);
    expect(document.querySelector<HTMLElement>("[data-np-plugin-activate-item]")!.hidden).toBe(false);
    expect(button.closest("li")!.hidden).toBe(true);
  });

  it("失败：按钮写「安装失败」，卡片底部出错误提示", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => new Response(JSON.stringify({ success: false, error: "源里没有这个包", canForce: true }), { headers: { "content-type": "application/json" } })));
    const button = document.querySelector<HTMLElement>("[data-np-plugin-install]")!;
    click(button);
    for (let i = 0; i < 10; i++) {
      await new Promise((resolve) => setTimeout(resolve, 0));
    }

    expect(button.textContent).toBe("安装失败");
    const card = document.querySelector<HTMLElement>("[data-np-card]")!;
    expect(card.classList.contains("is-failed")).toBe(true);
    expect(card.querySelector("[data-np-card-error]")!.textContent).toContain("安装失败：源里没有这个包");
    expect(card.querySelector("[data-np-card-error] a")!.getAttribute("href")).toBe("?install=x");
  });
});

describe("插件详情窗", () => {
  beforeEach(() => {
    history.replaceState(null, "", "/admin/plugins?filter=enabled");
    document.body.innerHTML = `
      <form id="np-plugin-actions" action="/admin/_actions/plugins"><input type="hidden" name="returnUrl" value="/admin/plugins" /></form>
      <a href="/admin/plugins/acme" data-np-plugin-modal>查看详情</a>`;
    modal.init();
  });

  it("打开：取详情页那一块进窗、表单 id 加后缀、returnUrl 改成本页；Esc 关掉、焦点回到链接", async () => {
    const html = `<div data-np-modal-content>
        <form id="np-plugin-actions" method="post"><input type="hidden" name="returnUrl" value="/admin/plugins/acme" /></form>
        <div class="pg-pinfo"><nav data-np-tabs="description"><a href="?section=description" data-np-tab="description" class="is-current">描述</a><a href="?section=deps" data-np-tab="deps">依赖关系</a></nav>
          <div data-np-section="description">说明</div><div data-np-section="deps" hidden>依赖</div>
          <button type="submit" form="np-plugin-actions" name="action" value="enable:acme">启用</button></div></div>`;
    vi.stubGlobal("fetch", vi.fn(async () => new Response(html)));
    const link = document.querySelector<HTMLElement>("[data-np-plugin-modal]")!;
    click(link);
    const win = document.getElementById("np-tb-window")!;
    expect(win.getAttribute("role")).toBe("dialog");
    expect(document.activeElement?.classList.contains("pg-tb__close")).toBe(true);
    for (let i = 0; i < 10; i++) {
      await new Promise((resolve) => setTimeout(resolve, 0));
    }

    expect(win.querySelector("form")!.id).toBe("np-plugin-actions-modal");
    expect(win.querySelector("button[value='enable:acme']")!.getAttribute("form")).toBe("np-plugin-actions-modal");
    expect(win.querySelector<HTMLInputElement>("input[name='returnUrl']")!.value).toBe("/admin/plugins?filter=enabled");
    click(win.querySelector("a[data-np-tab='deps']")!);
    expect(win.querySelector<HTMLElement>("[data-np-section='deps']")!.hidden).toBe(false);
    expect(win.querySelector<HTMLElement>("[data-np-section='description']")!.hidden).toBe(true);
    expect(location.search).toBe("?filter=enabled");
    document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }));
    for (let i = 0; i < 5; i++) {
      await new Promise((resolve) => setTimeout(resolve, 0));
    }

    expect(document.getElementById("np-tb-window")).toBeNull();
    expect(document.getElementById("np-tb-overlay")).toBeNull();
    expect(document.activeElement).toBe(link);
  });
});

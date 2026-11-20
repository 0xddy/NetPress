import { beforeEach, describe, expect, it, vi } from "vitest";

import { init, mountModules } from "./module";
import type { AdminModule, ModuleContext } from "./module";

const CTX: ModuleContext = {
  apiBase: "/api/v1",
  csrf: { header: "X-CSRF-Token", token: "tok" },
  user: { id: 1, name: "管理员", capabilities: ["site:settings"] },
  locale: "zh-CN",
  page: { url: "/admin/acme/board", title: "看板", pluginId: "netpress.tests.acme-plugin" },
};

function page(ctx: ModuleContext | string = CTX, style?: string): string {
  const raw = typeof ctx === "string" ? ctx : JSON.stringify(ctx);
  const styleAttr = style === undefined ? "" : ` data-np-style="${style}"`;
  return `<div class="pg-module" data-np-mount="module" data-np-module="/_plugins/acme/1.0.0/admin/board.js"${styleAttr} data-enhance-nav="false"><script type="application/json" data-np-ctx>${raw}</script></div>`;
}

function mount(): HTMLElement {
  return document.querySelector<HTMLElement>("[data-np-mount='module']")!;
}

beforeEach(() => {
  document.body.innerHTML = "";
  document.head.querySelectorAll("link[rel='stylesheet']").forEach((link) => link.remove());
  vi.restoreAllMocks();
  vi.spyOn(console, "error").mockImplementation(() => undefined);
  init();
});

describe('[data-np-mount="module"]', () => {
  it("挂载时把元素与 ctx 交给默认导出，并加上模块自己的样式表", async () => {
    document.body.innerHTML = page(CTX, "/_plugins/acme/1.0.0/admin/board.css");
    const mounted = vi.fn(() => undefined);
    const load = vi.fn((): Promise<AdminModule> => Promise.resolve({ default: mounted }));

    await mountModules(load);

    expect(load).toHaveBeenCalledWith("/_plugins/acme/1.0.0/admin/board.js");
    expect(mounted).toHaveBeenCalledWith(mount(), CTX);
    expect(
      document.head.querySelector<HTMLLinkElement>("link[rel='stylesheet']")?.getAttribute("href"),
    ).toBe("/_plugins/acme/1.0.0/admin/board.css");

    // 同一轮里不会挂第二次
    await mountModules(load);
    expect(load).toHaveBeenCalledTimes(1);
  });

  it("换页之后给已经摘掉的挂载点调 unmount", async () => {
    document.body.innerHTML = page();
    const unmount = vi.fn();
    await mountModules(() => Promise.resolve({ default: () => unmount }));
    const el = mount();

    document.dispatchEvent(new Event("blazor:enhancedload"));
    expect(unmount).not.toHaveBeenCalled();

    el.remove();
    document.dispatchEvent(new Event("blazor:enhancedload"));
    expect(unmount).toHaveBeenCalledTimes(1);
  });

  it("增强导航切换模块时，旧模块清空自己的节点后新页面仍能读取上下文", async () => {
    document.body.innerHTML = page();
    const previous = mount();
    await mountModules(() => Promise.resolve({ default: (el) => () => el.replaceChildren() }));

    // Blazor 对旧节点与服务端新节点的 data-permanent 值作比较，值不同就整节点替换。
    const next = document.createElement("template");
    next.innerHTML = page();
    const replacement = next.content.querySelector<HTMLElement>(".pg-module")!;
    expect(previous.getAttribute("data-permanent")).not.toBe(replacement.getAttribute("data-permanent"));
    previous.replaceWith(replacement);
    document.dispatchEvent(new Event("blazor:enhancedload"));

    const render = vi.fn();
    await mountModules(() => Promise.resolve({ default: render }));
    expect(render).toHaveBeenCalledWith(replacement, CTX);
    expect(previous.childElementCount).toBe(0);
    expect(replacement.querySelector("script[data-np-ctx]")?.textContent).toBe(JSON.stringify(CTX));
  });

  it("浏览器从往返缓存恢复时保留模块，文档销毁时卸载", async () => {
    document.body.innerHTML = page();
    const unmount = vi.fn();
    await mountModules(() => Promise.resolve({ default: () => unmount }));

    window.dispatchEvent(new PageTransitionEvent("pagehide", { persisted: true }));
    window.dispatchEvent(new PageTransitionEvent("pageshow", { persisted: true }));
    expect(unmount).not.toHaveBeenCalled();
    expect(mount().hasAttribute("data-np-mounted")).toBe(true);

    window.dispatchEvent(new PageTransitionEvent("pagehide"));
    expect(unmount).toHaveBeenCalledTimes(1);
  });

  it("增强导航把 <head> 里的样式表拿掉后，下一次挂载补回来", async () => {
    document.body.innerHTML = page(CTX, "/_np/editor/classic.css");
    const load = vi.fn((): Promise<AdminModule> => Promise.resolve({ default: () => undefined }));
    await mountModules(load);
    expect(document.head.querySelectorAll("link[href='/_np/editor/classic.css']")).toHaveLength(1);

    // 同步后：样式表没了，挂载点被换成服务端的样子（没有 data-np-mounted）
    document.head.querySelectorAll("link[rel='stylesheet']").forEach((link) => link.remove());
    document.body.innerHTML = page(CTX, "/_np/editor/classic.css");
    await mountModules(load);
    expect(document.head.querySelectorAll("link[href='/_np/editor/classic.css']")).toHaveLength(1);
  });

  it("挂载点被同步复用（打的标记没了）时先卸旧的再重挂；标记还在就不动", async () => {
    document.body.innerHTML = page();
    const unmount = vi.fn();
    const mounted = vi.fn(() => unmount);
    const load = vi.fn((): Promise<AdminModule> => Promise.resolve({ default: mounted }));
    await mountModules(load);
    const el = mount();
    expect(el.hasAttribute("data-np-mounted")).toBe(true);

    await mountModules(load);
    expect(mounted).toHaveBeenCalledTimes(1);

    // Blazor 按服务端 HTML 同步属性：同一个元素，标记被拿掉
    el.removeAttribute("data-np-mounted");
    await mountModules(load);
    expect(unmount).toHaveBeenCalledTimes(1);
    expect(mounted).toHaveBeenCalledTimes(2);
    expect(mount()).toBe(el);
    expect(el.hasAttribute("data-np-mounted")).toBe(true);
  });

  it("模块加载失败时页面上只留一句话", async () => {
    document.body.innerHTML = page();

    await mountModules(() => Promise.reject(new Error("404")));

    const alert = mount().querySelector(".np-inline-alert");
    expect(alert?.textContent).toBe("页面脚本没有加载");
    expect(alert?.getAttribute("role")).toBe("alert");
    expect(alert?.classList.contains("np-inline-alert--danger")).toBe(true);
    expect(console.error).toHaveBeenCalled();
  });

  it("模块加载失败时提供页面指定的恢复入口", async () => {
    document.body.innerHTML = page();
    mount().insertAdjacentHTML("beforeend", '<template data-np-mount-recovery><a href="/admin/acme/board">重新加载</a></template>');

    await mountModules(() => Promise.reject(new Error("404")));

    expect(mount().querySelector("[role='alert'] a")?.getAttribute("href")).toBe("/admin/acme/board");
  });

  it("ctx 不是合法 JSON 时也只留一句话，不去取模块", async () => {
    document.body.innerHTML = page("{坏的");
    const load = vi.fn((): Promise<AdminModule> => Promise.resolve({}));

    await mountModules(load);

    expect(load).not.toHaveBeenCalled();
    expect(mount().querySelector(".np-inline-alert")?.textContent).toBe("页面脚本没有加载");
  });
});

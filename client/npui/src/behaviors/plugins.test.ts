import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// jsdom 没有 Element.animate：淡出直接到终态。fetch 换成假的，按 action 回 JSON。
const { changeViewCount, init } = await import("./plugins");

init();

type Reply = Record<string, unknown>;
let replies: Record<string, Reply> = {};
const posted: FormData[] = [];

function fakeFetch(): void {
  vi.stubGlobal("fetch", vi.fn(async (_url: unknown, init?: RequestInit) => {
    const body = init?.body as FormData;
    posted.push(body);
    const action = String(body.get("action")).split(":")[0] ?? "";
    return new Response(JSON.stringify(replies[action] ?? { success: false, error: "没配" }), { headers: { "content-type": "application/json" } });
  }));
}

function click(el: Element): void {
  el.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 }));
}

async function settle(): Promise<void> {
  for (let i = 0; i < 10; i++) {
    await new Promise((resolve) => setTimeout(resolve, 0));
  }
}

beforeEach(() => {
  replies = {};
  posted.length = 0;
  fakeFetch();
  document.documentElement.style.setProperty("--npa-row-deleted", "#faafaa");
  document.body.innerHTML = `
    <ul class="np-ab"><li class="np-ab__item np-ab__item--updates"><a><span class="np-ab__label">2</span><span class="np-sr">2 个插件更新</span></a></li></ul>
    <form id="np-plugin-actions" action="/admin/_actions/plugins" method="post">
      <input type="hidden" name="__RequestVerificationToken" value="t" />
      <input type="hidden" name="returnUrl" value="/admin/plugins" />
    </form>
    <section class="pg-plugins">
      <ul class="np-views">
        <li><a href="/admin/plugins">全部<span class="np-views__count">（3）</span></a></li>
        <li><a href="/admin/plugins?filter=disabled">已停用<span class="np-views__count">（1）</span></a></li>
        <li><a href="/admin/plugins?filter=updates">有更新<span class="np-views__count">（1）</span></a></li>
      </ul>
      <div class="np-pager"><span class="np-pager__total">3 项</span></div>
      <table class="pg-plugins__table"><thead><tr><td></td><th>插件</th><th>描述</th><th>自动更新</th></tr></thead><tbody>
        <tr data-plugin="a" data-name="甲" data-views="enabled installed updates">
          <th><input type="checkbox" name="ids" value="a" form="np-plugin-actions" /></th>
          <td>甲</td><td><span data-np-plugin-version>1.0.0</span> 版本</td>
          <td><button type="submit" form="np-auto-a" data-np-auto-update="a" data-np-auto-enabled="0" data-name="甲"><span data-np-auto-spin hidden></span><span data-np-auto-label>启用自动更新</span></button>
            <div data-np-auto-error hidden><p></p></div></td>
        </tr>
        <tr data-plugin="a" data-plugin-notice="update"><td colspan="4"><div class="pg-plugins__notice pg-plugins__notice--warning is-update" data-np-update-message><p><span data-np-notice-text>甲 有新版本可用。<button data-np-plugin-update="a">立即更新</button>。</span></p></div></td></tr>
        <tr data-plugin="b" data-name="乙" data-views="disabled installed">
          <th><input type="checkbox" name="ids" value="b" form="np-plugin-actions" /></th>
          <td>乙 <a href="/admin/plugins?uninstall=b" data-np-plugin-delete="b" data-name="乙" data-np-delete-data="1">删除</a></td><td></td><td></td>
        </tr>
      </tbody></table>
    </section>
    <form id="np-auto-a"><input type="hidden" name="enabled" value="1" /></form>`;
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe("立即更新", () => {
  it("提示变「正在更新…」再变「已更新！」，版本号与计数跟着改", async () => {
    replies["update"] = { success: true, pluginName: "甲", oldVersion: "1.0.0", newVersion: "1.1.0" };
    const notice = document.querySelector<HTMLElement>("[data-np-update-message]")!;
    click(document.querySelector("[data-np-plugin-update]")!);
    expect(notice.textContent).toBe("正在更新…");
    expect(notice.classList.contains("is-updating")).toBe(true);
    expect(document.querySelector(".np-ab__item--updates")!.classList.contains("is-spinning")).toBe(true);
    await settle();
    expect(String(posted[0]!.get("action"))).toBe("update:a");
    expect(posted[0]!.get("ajax")).toBe("1");
    expect(notice.textContent).toBe("已更新！");
    expect(notice.classList.contains("pg-plugins__notice--success")).toBe(true);
    expect(document.querySelector("[data-np-plugin-version]")!.textContent).toBe("1.1.0");
    expect(document.querySelector(".np-ab__label")!.textContent).toBe("1");
    // 「有更新」减到 0，整个视图去掉
    expect(document.querySelector(".np-views a[href*='updates']")).toBeNull();
    expect(document.getElementById("np-a11y-speak-polite")!.textContent).toBe("更新成功完成。");
  });

  it("失败时提示变红，写「更新失败：原因」", async () => {
    replies["update"] = { success: false, error: "源里没有新版本" };
    click(document.querySelector("[data-np-plugin-update]")!);
    await settle();
    const notice = document.querySelector<HTMLElement>("[data-np-update-message]")!;
    expect(notice.textContent).toBe("更新失败：源里没有新版本");
    expect(notice.classList.contains("pg-plugins__notice--error")).toBe(true);
    expect(document.getElementById("np-a11y-speak-assertive")!.textContent).toContain("更新失败");
  });
});

describe("删除", () => {
  it("确认后 Ajax 删，整行换成「乙 被成功删除。」，计数减一", async () => {
    replies["uninstall"] = { success: true, pluginName: "乙" };
    vi.spyOn(window, "confirm").mockReturnValue(true);
    click(document.querySelector("[data-np-plugin-delete]")!);
    expect(window.confirm).toHaveBeenCalledWith("您确定要删除 乙 及其数据吗？");
    expect(document.querySelector("[data-np-plugin-delete]")!.textContent).toBe("删除中…");
    await settle();
    expect(posted[0]!.get("deleteData")).toBe("1");
    expect(posted[0]!.get("confirm")).toBe("1");
    expect(document.querySelector("tr[data-plugin='b']")).toBeNull();
    expect(document.querySelector(".pg-plugins__deleted")!.textContent).toBe("乙 被成功删除。");
    expect(document.querySelector(".np-views a")!.textContent).toContain("（2）");
    expect(document.querySelector(".np-views a[href*='disabled']")).toBeNull();
    expect(document.querySelector(".np-pager__total")!.textContent).toBe("2 项");
  });

  it("取消确认就什么都不做", () => {
    vi.spyOn(window, "confirm").mockReturnValue(false);
    click(document.querySelector("[data-np-plugin-delete]")!);
    expect(posted).toHaveLength(0);
    expect(document.querySelector("[data-np-plugin-delete]")!.textContent).toBe("删除");
  });

  it("失败时行下出一条错误提示，链接还原", async () => {
    replies["uninstall"] = { success: false, error: "先停用再卸载。" };
    vi.spyOn(window, "confirm").mockReturnValue(true);
    click(document.querySelector("[data-np-plugin-delete]")!);
    await settle();
    expect(document.querySelector("tr[data-plugin='b'][data-plugin-notice='delete-error']")!.textContent).toBe("先停用再卸载。");
    expect(document.querySelector("[data-np-plugin-delete]")!.textContent).toBe("删除");
  });
});

describe("自动更新", () => {
  it("正在启用… → 禁用自动更新，没有脚本时的小表单也翻过来", async () => {
    replies["auto-update"] = { success: true, autoUpdate: true };
    const toggle = document.querySelector<HTMLElement>("[data-np-auto-update]")!;
    click(toggle);
    expect(toggle.textContent).toBe("正在启用…");
    expect(toggle.querySelector<HTMLElement>("[data-np-auto-spin]")!.hidden).toBe(false);
    await settle();
    expect(toggle.textContent).toBe("禁用自动更新");
    expect(toggle.dataset["npAutoEnabled"]).toBe("1");
    expect(document.querySelector<HTMLInputElement>("#np-auto-a input[name='enabled']")!.value).toBe("0");
    expect(toggle.querySelector<HTMLElement>("[data-np-auto-spin]")!.hidden).toBe(true);
  });

  it("失败时标签还原、格子里出错误", async () => {
    replies["auto-update"] = { success: false, error: "启用过一次才能设自动更新。" };
    const toggle = document.querySelector<HTMLElement>("[data-np-auto-update]")!;
    click(toggle);
    await settle();
    expect(toggle.textContent).toBe("启用自动更新");
    const error = document.querySelector<HTMLElement>("[data-np-auto-error]")!;
    expect(error.hidden).toBe(false);
    expect(error.textContent).toBe("启用过一次才能设自动更新。");
  });
});

describe("视图计数", () => {
  it("「全部」减到 0 也留着，其余减到 0 去掉", () => {
    changeViewCount("", -3);
    expect(document.querySelector(".np-views a")!.textContent).toContain("（0）");
    changeViewCount("disabled", -1);
    expect(document.querySelector(".np-views a[href*='disabled']")).toBeNull();
  });
});

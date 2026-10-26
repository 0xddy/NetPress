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

describe("删除与更新（Ajax）", () => {
  type Reply = Record<string, unknown>;
  let replies: Record<string, Reply> = {};
  const posted: FormData[] = [];

  async function settle(): Promise<void> {
    for (let i = 0; i < 10; i++) {
      await new Promise((resolve) => setTimeout(resolve, 0));
    }
  }

  const updateNotice = (id: string): string =>
    `<div class="pg-plugins__notice pg-plugins__notice--warning pg-theme__notice" data-np-theme-update-message="${id}"><p><span data-np-notice-text>有新版本可用。<button type="submit" form="np-theme-actions" name="action" value="update:${id}" data-np-theme-update="${id}">立即更新</button></span></p></div>`;

  const fullCard = (id: string, name: string, update: boolean): string => `
    <div class="pg-theme" data-np-theme="${id}" data-name="${name}" data-search="${name} ${id}"${update ? " data-np-theme-has-update=\"1\"" : ""}>
      <a class="pg-theme__shot" href="/admin/themes?theme=${id}" data-np-theme-more></a>
      ${update ? updateNotice(id) : ""}
      <h2 class="pg-theme__name">${name}</h2>
      <div class="pg-theme__actions"><button type="submit">启用</button></div>
    </div>`;

  const overlayUpdate = (id: string, name: string): string =>
    `<div class="pg-plugins__notice pg-plugins__notice--warning pg-overlay__update" data-np-theme-update-message="${id}"><h3 class="pg-overlay__update-title">更新可用</h3><p><strong data-np-notice-text>${name} 有新版本可用。<button type="submit" form="np-theme-actions" name="action" value="update:${id}" data-np-theme-update="${id}">立即更新</button>。</strong></p></div>`;

  const deleteButton = (id: string, name: string): string =>
    `<button type="submit" form="np-theme-actions" name="action" value="delete:${id}" class="np-btn pg-overlay__delete" data-np-theme-delete="${id}" data-name="${name}" data-np-theme-confirm="确认？">删除</button>`;

  const fullOverlay = (id: string, name: string, update: boolean, deletable: boolean): string => `
    <div class="pg-overlay" data-np-theme-overlay="${id}" hidden>
      <a class="pg-overlay__backdrop" href="/admin/themes" data-np-theme-close></a>
      <div class="pg-overlay__wrap" role="dialog" tabindex="0">
        <div class="pg-overlay__header"><a href="#" data-np-theme-nav="prev">‹</a><a href="#" data-np-theme-nav="next">›</a><a href="/admin/themes" data-np-theme-close>×</a></div>
        <div class="pg-overlay__info">
          <h2>${name}<span data-np-theme-version>版本：1.0.0</span></h2>
          ${update ? overlayUpdate(id, name) : ""}
          <p class="pg-overlay__desc">说明</p>
        </div>
        <div class="pg-overlay__actions">${deletable ? deleteButton(id, name) : ""}</div>
      </div>
    </div>`;

  beforeEach(() => {
    replies = {};
    posted.length = 0;
    vi.stubGlobal("fetch", vi.fn(async (_url: unknown, request?: RequestInit) => {
      const body = request?.body as FormData;
      posted.push(body);
      const action = String(body.get("action")).split(":")[0] ?? "";
      return new Response(JSON.stringify(replies[action] ?? { success: false, error: "没配" }), { headers: { "content-type": "application/json" } });
    }));
    document.documentElement.style.setProperty("--npa-row-deleted", "#faafaa");
    history.replaceState(null, "", "/admin/themes?q=a");
    document.body.innerHTML = `
      <nav><ul><li data-np-nav="themes"><a href="/admin/themes">主题 <span class="np-bubble">2</span></a></li></ul></nav>
      <main class="np-main">
        <div class="np-page-head"><h1>主题</h1><span data-np-theme-count>3</span></div>
        <form method="post" action="/admin/_actions/themes" id="np-theme-actions">
          <input type="hidden" name="__RequestVerificationToken" value="t" />
          <input type="hidden" name="returnUrl" value="/admin/themes" />
        </form>
        <form role="search"><div data-np-theme-search><input value="a" /></div></form>
        <p data-np-theme-none hidden>未找到主题，请重新搜索。</p>
        <div class="pg-themes" data-np-themes>
          ${fullCard("aurora", "Aurora", false)}${fullCard("paper", "Paper", true)}${fullCard("ink", "Ink", true)}
        </div>
        ${fullOverlay("aurora", "Aurora", false, false)}${fullOverlay("paper", "Paper", true, true)}${fullOverlay("ink", "Ink", true, false)}
      </main>`;
    init();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it("删除：确认后「删除中…」，成功后关浮层、卡片淡出移除、计数与更新计数减一、标题下「主题已删除。」", async () => {
    replies["delete"] = { success: true, message: "主题已删除。", theme: "paper", themeName: "Paper" };
    vi.spyOn(window, "confirm").mockReturnValue(true);
    click(document.querySelector("[data-np-theme='paper'] .pg-theme__name")!);
    expect(visibleOverlay()).toBe("paper");
    const button = document.querySelector<HTMLElement>("[data-np-theme-delete='paper']")!;
    click(button);
    expect(window.confirm).toHaveBeenCalledWith("确认？");
    expect(button.textContent).toBe("删除中…");
    await settle();
    expect(String(posted[0]!.get("action"))).toBe("delete:paper");
    expect(posted[0]!.get("ajax")).toBe("1");
    expect(posted[0]!.get("__RequestVerificationToken")).toBe("t");
    expect(document.querySelector("[data-np-theme='paper']")).toBeNull();
    expect(document.querySelector("[data-np-theme-overlay='paper']")).toBeNull();
    expect(document.body.classList.contains("np-modal-open")).toBe(false);
    expect(document.querySelector("[data-np-theme-count]")!.textContent).toBe("2");
    expect(document.querySelector("[data-np-nav='themes'] .np-bubble")!.textContent).toBe("1");
    // 搜索清空：全部卡片回来、地址去掉 ?q=
    expect(document.querySelector<HTMLInputElement>("[data-np-theme-search] input")!.value).toBe("");
    expect(location.search).toBe("");
    expect(document.getElementById("np-flash")!.textContent).toContain("主题已删除。");
    expect(document.getElementById("np-a11y-speak-polite")!.textContent).toBe("已删除！");
  });

  it("删除：取消确认就不发请求", () => {
    vi.spyOn(window, "confirm").mockReturnValue(false);
    click(document.querySelector("[data-np-theme-delete='paper']")!);
    expect(posted).toHaveLength(0);
    expect(document.querySelector("[data-np-theme-delete='paper']")!.textContent).toBe("删除");
  });

  it("删除失败：说明前插「删除失败：原因」，按钮文字还原，再点一次先清掉旧提示", async () => {
    replies["delete"] = { success: false, error: "您不能删除有已启用子主题的主题。" };
    vi.spyOn(window, "confirm").mockReturnValue(true);
    const button = document.querySelector<HTMLElement>("[data-np-theme-delete='paper']")!;
    click(button);
    await settle();
    const notice = document.querySelector<HTMLElement>("[data-np-theme-overlay='paper'] [data-np-theme-error]")!;
    expect(notice.textContent).toBe("删除失败：您不能删除有已启用子主题的主题。");
    expect(notice.nextElementSibling!.classList.contains("pg-overlay__desc")).toBe(true);
    expect(button.textContent).toBe("删除");
    expect(document.querySelector("[data-np-theme='paper']")).not.toBeNull();
    click(button);
    await settle();
    expect(document.querySelectorAll("[data-np-theme-overlay='paper'] [data-np-theme-error]")).toHaveLength(1);
  });

  it("更新：点卡片上的提示，两处一起「正在更新…」→「已更新！」，版本号换新、计数减一，不打开浮层", async () => {
    replies["update"] = { success: true, theme: "ink", oldVersion: "1.0.0", newVersion: "1.1.0" };
    const card = document.querySelector<HTMLElement>("[data-np-theme='ink'] [data-np-theme-update-message]")!;
    const overlay = document.querySelector<HTMLElement>("[data-np-theme-overlay='ink'] [data-np-theme-update-message]")!;
    click(card.querySelector("p")!);
    expect(visibleOverlay()).toBeUndefined();
    expect(card.textContent).toBe("正在更新…");
    expect(overlay.textContent).toContain("正在更新…");
    expect(overlay.classList.contains("is-compact")).toBe(true);
    expect(card.classList.contains("is-updating")).toBe(true);
    await settle();
    expect(String(posted[0]!.get("action"))).toBe("update:ink");
    expect(card.textContent).toBe("已更新！");
    expect(card.classList.contains("pg-plugins__notice--success")).toBe(true);
    expect(overlay.querySelector("[data-np-notice-text]")!.textContent).toBe("已更新！");
    expect(document.querySelector("[data-np-theme-overlay='ink'] [data-np-theme-version]")!.textContent).toBe("版本：1.1.0");
    expect(document.querySelector("[data-np-nav='themes'] .np-bubble")!.textContent).toBe("1");
    expect(document.querySelector<HTMLElement>("[data-np-theme='ink']")!.dataset["npThemeHasUpdate"]).toBeUndefined();
    // 已经更新过的提示里没有按钮了：再点就是打开浮层，不再发请求
    click(card);
    await settle();
    expect(posted).toHaveLength(1);
  });

  it("更新失败：提示变红「更新失败：原因」；计数减到 0 时气泡去掉", async () => {
    replies["update"] = { success: false, error: "主题已是最新版。" };
    click(document.querySelector("[data-np-theme-overlay='paper'] [data-np-theme-update]")!);
    await settle();
    const notice = document.querySelector<HTMLElement>("[data-np-theme='paper'] [data-np-theme-update-message]")!;
    expect(notice.textContent).toBe("更新失败：主题已是最新版。");
    expect(notice.classList.contains("pg-plugins__notice--error")).toBe(true);
    expect(document.getElementById("np-a11y-speak-assertive")!.textContent).toBe("更新失败：主题已是最新版。");

    replies["update"] = { success: true, newVersion: "2.0.0" };
    document.querySelector("[data-np-nav='themes'] .np-bubble")!.textContent = "1";
    click(document.querySelector("[data-np-theme='ink'] [data-np-theme-update]")!);
    await settle();
    expect(document.querySelector("[data-np-nav='themes'] .np-bubble")).toBeNull();
    expect(document.querySelector("[data-np-nav='themes'] a")!.textContent).toBe("主题");
  });

  it("浮层的「更新可用」框只认「立即更新」本身（theme.js 的 'click #update-theme'）：点标题或那句话不更新", async () => {
    replies["update"] = { success: true, theme: "ink", newVersion: "1.1.0" };
    click(document.querySelector("[data-np-theme='ink'] .pg-theme__name")!);
    expect(visibleOverlay()).toBe("ink");
    const box = document.querySelector<HTMLElement>("[data-np-theme-overlay='ink'] [data-np-theme-update-message]")!;
    click(box.querySelector("h3")!);
    click(box.querySelector("strong")!);
    click(box);
    await settle();
    expect(posted).toHaveLength(0);
    expect(box.querySelector("[data-np-notice-text]")!.textContent).toContain("有新版本可用。");
    expect(visibleOverlay()).toBe("ink");

    click(box.querySelector("[data-np-theme-update]")!);
    await settle();
    expect(String(posted[0]!.get("action"))).toBe("update:ink");
  });
});

describe("覆盖确认的过期", () => {
  it("到时藏起替换按钮、亮出过期提示并播报（init 多次也只排一个定时器）", () => {
    vi.useFakeTimers();
    document.body.innerHTML = `
      <p data-np-upload-expired hidden>原上传文件已过期。请返回并重新上传该文件。</p>
      <p data-np-upload-expires="1000"><button data-np-upload-overwrite>使用上传的版本替换已安装版本</button><button>取消并返回</button></p>`;
    init();
    init();
    const button = document.querySelector<HTMLElement>("[data-np-upload-overwrite]")!;
    vi.advanceTimersByTime(999);
    expect(button.hidden).toBe(false);
    vi.advanceTimersByTime(1);
    expect(button.hidden).toBe(true);
    expect(document.querySelector<HTMLElement>("[data-np-upload-expired]")!.hidden).toBe(false);
    expect(vi.getTimerCount()).toBe(0);
  });
});

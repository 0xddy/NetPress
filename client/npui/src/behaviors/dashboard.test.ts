import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// jsdom 没有布局：isShown 看 getClientRects，这里把列都当成看得见的
const { init, markAreas, updateOrderButtons } = await import("./dashboard");

function box(key: string): string {
  return `<section data-np-dash-box="${key}" id="np-dash-${key}" class="np-postbox">
    <div class="np-postbox__head"><h2 class="np-postbox__title pg-dash__handle">${key}</h2>
      <button type="button" data-np-dash-up aria-disabled="false"></button>
      <button type="button" data-np-dash-down aria-disabled="false"></button>
      <button type="button" data-np-dash-toggle aria-expanded="true"></button></div>
    <div class="np-postbox__inside"></div></section>`;
}

function order(): string[] {
  return [...document.querySelectorAll<HTMLElement>("[data-np-dash-sortables]")].map((a) => [...a.children].map((c) => (c as HTMLElement).dataset["npDashBox"]).join(","));
}

describe("仪表盘小工具", () => {
  let posted: FormData[];

  beforeEach(() => {
    posted = [];
    vi.stubGlobal("fetch", vi.fn((_url: string, init: { body: FormData }) => {
      posted.push(init.body);
      return Promise.resolve(new Response(null, { status: 204 }));
    }));
    vi.spyOn(Element.prototype, "getClientRects").mockReturnValue([{}] as unknown as DOMRectList);
    document.body.innerHTML = `
      <input name="__RequestVerificationToken" value="t" />
      <div data-np-dashboard="/admin/_actions/dashboard">
        <div data-np-dash-sortables="1">${box("health")}${box("glance")}</div>
        <div data-np-dash-sortables="2">${box("quick-draft")}</div>
        <div data-np-dash-sortables="3"></div>
        <div data-np-dash-sortables="4"></div>
      </div>`;
    init();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it("首个框不能上移；后面还有空列时末个框还能下移", () => {
    const root = document.querySelector<HTMLElement>("[data-np-dashboard]")!;
    updateOrderButtons(root);
    expect(document.querySelector("#np-dash-health [data-np-dash-up]")!.getAttribute("aria-disabled")).toBe("true");
    expect(document.querySelector("#np-dash-quick-draft [data-np-dash-down]")!.getAttribute("aria-disabled")).toBe("false");
  });

  it("空列标记与提示文字", () => {
    const root = document.querySelector<HTMLElement>("[data-np-dashboard]")!;
    markAreas(root);
    const areas = [...document.querySelectorAll<HTMLElement>("[data-np-dash-sortables]")];
    expect(areas.map((a) => a.classList.contains("is-empty"))).toEqual([false, false, true, true]);
    expect(areas[2]!.dataset["empty"]).toBe("拖动模块至此");
  });

  it("上移到列顶后挪进前一列的末尾，并把排布存下来", () => {
    (document.querySelector("#np-dash-quick-draft [data-np-dash-up]") as HTMLElement).click();
    expect(order()).toEqual(["health,glance,quick-draft", "", "", ""]);
    expect(posted).toHaveLength(1);
    expect(posted[0]!.get("1")).toBe("health,glance,quick-draft");
    expect(posted[0]!.get("2")).toBe("");
    // 下移回来：挪进后一列的开头
    (document.querySelector("#np-dash-quick-draft [data-np-dash-down]") as HTMLElement).click();
    expect(order()).toEqual(["health,glance", "quick-draft", "", ""]);
  });

  it("点标题或「显示或隐藏面板」开合，并记下收起的框", () => {
    (document.querySelector("#np-dash-glance .pg-dash__handle") as HTMLElement).click();
    const glance = document.getElementById("np-dash-glance")!;
    expect(glance.classList.contains("is-closed")).toBe(true);
    expect(glance.querySelector("[data-np-dash-toggle]")!.getAttribute("aria-expanded")).toBe("false");
    expect(posted.at(-1)!.get("closed")).toBe("glance");
    (glance.querySelector("[data-np-dash-toggle]") as HTMLElement).click();
    expect(glance.classList.contains("is-closed")).toBe(false);
  });

  it("不能挪的按钮只播报，不动排布", () => {
    (document.querySelector("#np-dash-health [data-np-dash-up]") as HTMLElement).click();
    expect(order()[0]).toBe("health,glance");
    expect(posted).toHaveLength(0);
    expect(document.getElementById("np-a11y-speak-polite")?.textContent).toBe("模块已位于顶端位置");
  });
});

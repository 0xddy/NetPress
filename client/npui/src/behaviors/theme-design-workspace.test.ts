import { expect, it, vi } from "vitest";

import { pendingWorkspaceChanges } from "../../../site-workspace";
import { init } from "./theme-design";

const route = "/admin/site-editor/styles";
const header = "X-NetPress-Workspace-Style";
const form = (version: number, css = "", errors = "") => `
  <form method="post" data-np-theme-design="/admin/theme-preview"
        data-site-style-shell="${route}" data-site-style-change-label="Custom Styles">
    <input type="hidden" name="_handler" value="design" />
    <input type="hidden" name="__RequestVerificationToken" value="token" />
    <input type="hidden" name="theme" value="twentytwentyfive" />
    <input type="hidden" name="designVersion" value="${version}" />
    <textarea name="css">${css}</textarea>
    <button type="button" data-np-theme-undo>Undo</button>
    <button type="button" data-np-theme-redo>Redo</button>
    <button type="button" data-np-theme-discard>Discard</button>
    ${errors ? `<div class="np-errsum"><ul class="np-errsum__list"><li>${errors}</li></ul></div>` : ""}
  </form>`;
const field = (name: string) => document.querySelector<HTMLInputElement | HTMLTextAreaElement>(`[name="${name}"]`)!;
const click = (action: string) => document.querySelector<HTMLButtonElement>(`[data-np-theme-${action}]`)!.click();

function edit(css: string): void {
  field("css").value = css;
  field("css").dispatchEvent(new Event("change", { bubbles: true }));
}

it("跨分区保留样式草稿及原版本，冲突后可放弃并从最新版本保存", async () => {
  const requests: URLSearchParams[] = [];
  vi.stubGlobal("fetch", vi.fn(async (url: URL, request: RequestInit) => {
    expect(url.pathname).toBe(route);
    expect(new Headers(request.headers).get(header)).toBe("1");
    const body = request.body as URLSearchParams;
    expect(body.get("__RequestVerificationToken")).toBe("token");
    requests.push(body);
    return requests.length === 1
      ? new Response(form(9, "p { color: blue; }", "Stale draft"), { status: 409, headers: { [header]: "conflict" } })
      : new Response(form(10, "p { color: green; }"), { headers: { [header]: "saved" } });
  }));

  try {
    history.replaceState(null, "", route);
    document.body.innerHTML = form(7);
    init();
    edit("p { color: red; }");
    history.replaceState(null, "", "/admin/site-editor/pages");
    document.body.replaceChildren();
    init();

    const [styles] = pendingWorkspaceChanges();
    expect(styles?.title()).toBe("Custom Styles");
    await expect(styles?.save()).rejects.toThrow("Stale draft");
    expect(requests[0]?.get("designVersion")).toBe("7");
    expect(requests[0]?.get("css")).toBe("p { color: red; }");
    expect(pendingWorkspaceChanges()).toEqual([styles]);

    history.replaceState(null, "", route);
    document.body.innerHTML = form(9, "p { color: blue; }");
    init();
    expect(field("css").value).toBe("p { color: red; }");
    expect(field("designVersion").value).toBe("7");
    click("undo");
    expect(field("css").value).toBe("");
    click("redo");
    expect(field("css").value).toBe("p { color: red; }");
    click("discard");
    expect(field("css").value).toBe("p { color: blue; }");
    expect(pendingWorkspaceChanges()).toHaveLength(0);

    edit("p{color:green}");
    await expect(styles?.save()).resolves.toBe(true);
    expect(requests[1]?.get("designVersion")).toBe("9");
    expect(field("css").value).toBe("p { color: green; }");
    expect(field("designVersion").value).toBe("10");
    expect(pendingWorkspaceChanges()).toHaveLength(0);
  } finally {
    document.body.replaceChildren();
    init();
    history.replaceState(null, "", "/");
    vi.unstubAllGlobals();
  }
});

it("样式历史用方向键移动焦点，明确选中后预览并可回到原入口", () => {
  const requests: URLSearchParams[] = [];
  vi.stubGlobal("fetch", vi.fn((_url: URL, request: RequestInit) => {
    requests.push(request.body as URLSearchParams);
    return new Promise<Response>(() => {});
  }));
  history.replaceState(null, "", route);
  document.body.innerHTML = form(7, "p { color: red; }").replace("</form>", `
    <input type="hidden" name="styleSection" value="overview" />
    <input type="hidden" name="styleRevision" value="" />
    <a data-shortcut data-site-style-link="history" data-style-label="History" href="?section=history">3 Revisions</a>
    <details data-site-style-more>
      <summary>More</summary>
      <a data-site-style-link="history" data-style-label="History" href="?section=history">History</a>
    </details>
    <div data-site-style-subheader hidden>
      <a data-site-style-link="overview" href="${route}">Back</a><h3 data-site-style-title tabindex="-1"></h3>
    </div>
    <details data-np-theme-revisions data-site-style-panel="history" open hidden>
      <div role="listbox" aria-label="Style history">
        <button type="button" role="option" aria-selected="false" tabindex="0" data-np-theme-revision="7">Newest</button>
        <button type="button" role="option" aria-selected="false" tabindex="-1" data-np-theme-revision="6"
                data-styles='{"styles":{"css":"p { color: blue; }"}}'>Earlier</button>
        <button type="button" role="option" aria-selected="false" tabindex="-1" data-np-theme-revision="5">Oldest</button>
      </div>
      <div data-np-theme-revision-actions hidden>
        <button type="button" data-np-theme-revision-cancel>Cancel</button>
        <button type="button" data-np-theme-revision-apply>Apply</button>
      </div>
    </details>
    <iframe data-np-theme-frame></iframe>
  </form>`).replace("twentytwentyfive", "revision-test");

  const shortcut = document.querySelector<HTMLAnchorElement>("[data-shortcut]")!;
  const more = document.querySelector<HTMLDetailsElement>("[data-site-style-more]")!;
  const summary = more.querySelector("summary")!;
  const menuLink = more.querySelector("a")!;
  const back = document.querySelector<HTMLAnchorElement>("[data-site-style-link=overview]")!;
  const [first, second, third] = [...document.querySelectorAll<HTMLButtonElement>("[data-np-theme-revision]")] as
    [HTMLButtonElement, HTMLButtonElement, HTMLButtonElement];
  const rects = Object.assign([new DOMRect()], { item: (index: number) => index === 0 ? new DOMRect() : null });
  vi.spyOn(shortcut, "getClientRects").mockReturnValue(rects);
  vi.spyOn(summary, "getClientRects").mockReturnValue(rects);
  const press = (button: HTMLButtonElement, key: string) =>
    button.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, cancelable: true, key }));

  try {
    init();
    shortcut.click();
    expect(document.activeElement).toBe(document.querySelector("[data-site-style-title]"));
    first.focus();
    press(first, "ArrowDown");
    expect(document.activeElement).toBe(second);
    expect([first.tabIndex, second.tabIndex, third.tabIndex]).toEqual([-1, 0, -1]);
    expect(second.getAttribute("aria-selected")).toBe("false");
    expect(requests.at(-1)?.has("stylePreviewRevision")).toBe(false);
    press(second, "End");
    expect(document.activeElement).toBe(third);
    press(third, "Home");
    expect(document.activeElement).toBe(first);
    press(first, "ArrowDown");
    second.click();
    expect(second.getAttribute("aria-selected")).toBe("true");
    expect(requests.at(-1)?.get("stylePreviewRevision")).toBe("6");
    expect(field("styleRevision").value).toBe("");
    expect(field("css").value).toBe("p { color: red; }");

    click("revision-cancel");
    expect(document.activeElement).toBe(second);
    expect(second.getAttribute("aria-selected")).toBe("false");
    back.click();
    expect(document.activeElement).toBe(shortcut);

    more.open = true;
    menuLink.click();
    second.click();
    click("revision-apply");
    expect(document.activeElement).toBe(second);
    expect(field("styleRevision").value).toBe("6");
    expect(field("css").value).toBe("p { color: blue; }");
    expect(pendingWorkspaceChanges()).toHaveLength(1);
    expect(requests.every((request) => request.get("designVersion") === "7")).toBe(true);
    back.click();
    expect(document.activeElement).toBe(summary);
    click("discard");
  } finally {
    document.body.replaceChildren();
    init();
    history.replaceState(null, "", "/");
    vi.unstubAllGlobals();
  }
});

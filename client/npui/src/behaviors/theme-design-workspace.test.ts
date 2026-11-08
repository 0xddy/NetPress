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

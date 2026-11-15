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
const press = (button: HTMLButtonElement, key: string) =>
  button.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, cancelable: true, key }));

function edit(css: string): void {
  field("css").value = css;
  field("css").dispatchEvent(new Event("change", { bubbles: true }));
}

it("旧预览的资源加载完成后仍等待最新响应", async () => {
  const replies: Array<(response: Response) => void> = [];
  vi.stubGlobal("fetch", vi.fn(() => new Promise<Response>((resolve) => replies.push(resolve))));
  history.replaceState(null, "", route);
  document.body.innerHTML = form(7).replace("twentytwentyfive", "preview-race-test").replace("</form>", `
    <button type="button" data-np-theme-target="post">Post</button>
    <p data-np-theme-status data-loading="Loading" data-error="Error"></p>
    <iframe data-np-theme-frame></iframe>
  </form>`);
  const frame = document.querySelector<HTMLIFrameElement>("iframe")!;
  const preview = frame.contentDocument!;
  const status = document.querySelector("[data-np-theme-status]")!;
  const address = vi.spyOn(preview, "URL", "get").mockReturnValue(location.href);
  const close = vi.spyOn(preview, "close").mockImplementation(() => {});
  try {
    init();
    replies[0]!(new Response('<html><head><style id="np-styles"></style></head><body>First</body></html>'));
    await vi.waitFor(() => expect(preview.body?.textContent).toBe("First"));
    document.querySelector<HTMLButtonElement>('[data-np-theme-target="post"]')!.click();
    frame.dispatchEvent(new Event("load"));
    expect(status.textContent).toBe("Loading");

    replies[1]!(new Response('<html><head><style id="np-styles"></style></head><body>Latest</body></html>'));
    await vi.waitFor(() => expect(preview.body?.textContent).toBe("Latest"));
    frame.dispatchEvent(new Event("load"));
    expect(status.textContent).toBe("");
  } finally {
    close.mockRestore();
    address.mockRestore();
    document.body.replaceChildren();
    init();
    history.replaceState(null, "", "/");
    vi.unstubAllGlobals();
  }
});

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

it("站点样式历史只在当前页移动焦点，确认后才用旧版本替换草稿", () => {
  const storedCss = "p { color: red; }";
  const draftCss = "p { color: green; }";
  const olderCss = "p { color: blue; }";
  const styles = (css: string) => JSON.stringify({ styles: { css } });
  const requests: URLSearchParams[] = [];
  vi.stubGlobal("fetch", vi.fn((_url: URL, request: RequestInit) => {
    requests.push(request.body as URLSearchParams);
    return new Promise<Response>(() => {});
  }));
  history.replaceState(null, "", `${route}?section=history`);
  document.body.innerHTML = form(7, storedCss)
    .replace("twentytwentyfive", "revision-pages-test")
    .replace("<form ", `<form data-np-theme-styles='${styles(storedCss)}' `)
    .replace("</form>", `
    <input type="hidden" name="styleSection" value="history" />
    <input type="hidden" name="styleRevision" value="" />
    <a data-site-style-link="history" data-style-label="History" href="?section=history">History</a>
    <div data-site-style-subheader><h3 data-site-style-title tabindex="-1"></h3></div>
    <details data-np-theme-revisions data-site-style-panel="history" open>
      <div role="listbox" aria-label="Style history" data-np-theme-revision-pages="2">
        <button type="button" role="option" data-np-theme-revision-draft hidden>
          Unsaved changes <span data-np-theme-revision-active hidden>Active</span>
        </button>
        ${[
          { id: 7, page: 0, css: storedCss },
          { id: 6, page: 0, css: "p { color: purple; }" },
          { id: 5, page: 1, css: olderCss },
          { id: 4, page: 1, css: "p { color: black; }" },
        ].map(({ id, page, css }) => `
          <button type="button" role="option" data-np-theme-revision="${id}" data-np-theme-revision-page="${page}"
                  data-styles='${styles(css)}' ${page === 0 ? "" : "hidden"}>
            Revision ${id} <span data-np-theme-revision-active hidden>Active</span>
          </button>`).join("")}
      </div>
      <nav aria-label="Style history">
        <button type="button" data-np-theme-revision-nav="first" disabled>First</button>
        <button type="button" data-np-theme-revision-nav="previous" disabled>Previous</button>
        <span aria-live="polite">
          <span data-np-theme-revision-status="0">Page 1 of 2</span>
          <span data-np-theme-revision-status="1" hidden>Page 2 of 2</span>
        </span>
        <button type="button" data-np-theme-revision-nav="next">Next</button>
        <button type="button" data-np-theme-revision-nav="last">Last</button>
      </nav>
      <div data-np-theme-revision-actions hidden>
        <button type="button" data-np-theme-revision-cancel>Cancel</button>
        <button type="button" data-np-theme-revision-apply>Apply</button>
      </div>
    </details>
    <dialog data-np-theme-revision-confirm>
      <button type="button" data-np-theme-revision-keep>Keep draft</button>
      <button type="button" data-np-theme-revision-replace>Replace draft</button>
    </dialog>
    <iframe data-np-theme-frame></iframe>
  </form>`);

  const revision = (id: number) => document.querySelector<HTMLButtonElement>(`[data-np-theme-revision="${id}"]`)!;
  const nav = (action: string) => document.querySelector<HTMLButtonElement>(`[data-np-theme-revision-nav="${action}"]`)!;
  const active = (option: HTMLButtonElement) => option.querySelector<HTMLElement>("[data-np-theme-revision-active]")!;
  const draft = document.querySelector<HTMLButtonElement>("[data-np-theme-revision-draft]")!;
  const actions = document.querySelector<HTMLElement>("[data-np-theme-revision-actions]")!;
  const dialog = document.querySelector<HTMLDialogElement>("[data-np-theme-revision-confirm]")!;
  const keep = dialog.querySelector<HTMLButtonElement>("[data-np-theme-revision-keep]")!;
  // jsdom 只提供 open 属性，在这个弹窗实例上补足打开和关闭行为。
  dialog.showModal = () => { dialog.open = true; };
  dialog.close = () => {
    dialog.open = false;
    dialog.dispatchEvent(new Event("close"));
  };

  try {
    init();
    const stored = revision(7);
    const older = revision(5);
    expect(stored.getAttribute("aria-selected")).toBe("true");
    expect(active(stored).hidden).toBe(false);
    expect(stored.tabIndex).toBe(0);
    expect(draft.hidden).toBe(true);
    expect(older.hidden).toBe(true);
    expect(nav("first").disabled).toBe(true);
    expect(nav("previous").disabled).toBe(true);
    stored.click();
    expect(actions.hidden).toBe(true);
    expect(requests.at(-1)?.has("stylePreviewRevision")).toBe(false);

    stored.focus();
    press(stored, "ArrowDown");
    expect(document.activeElement).toBe(revision(6));
    press(revision(6), "ArrowDown");
    expect(document.activeElement).toBe(revision(6));
    expect(stored.getAttribute("aria-selected")).toBe("true");

    edit(draftCss);
    expect(draft.hidden).toBe(false);
    expect(draft.getAttribute("aria-selected")).toBe("true");
    expect(active(draft).hidden).toBe(false);
    nav("next").click();
    expect(draft.hidden).toBe(true);
    expect(stored.hidden).toBe(true);
    expect(older.hidden).toBe(false);
    expect(nav("next").disabled).toBe(true);
    expect(nav("last").disabled).toBe(true);
    expect(nav("previous").disabled).toBe(false);
    expect(document.querySelector<HTMLElement>("[data-np-theme-revision-status]:not([hidden])")?.textContent).toBe("Page 2 of 2");
    expect(document.activeElement).toBe(older);
    press(older, "ArrowUp");
    expect(document.activeElement).toBe(older);
    press(older, "ArrowDown");
    expect(document.activeElement).toBe(revision(4));
    press(revision(4), "Home");
    expect(document.activeElement).toBe(older);

    older.click();
    expect(older.getAttribute("aria-selected")).toBe("true");
    expect(active(older).hidden).toBe(true);
    expect(requests.at(-1)?.get("stylePreviewRevision")).toBe("5");
    click("revision-apply");
    expect(dialog.open).toBe(true);
    expect(document.activeElement).toBe(keep);
    expect(field("css").value).toBe(draftCss);
    expect(field("styleRevision").value).toBe("");
    click("revision-keep");
    expect(dialog.open).toBe(false);
    expect(field("css").value).toBe(draftCss);
    expect(field("styleRevision").value).toBe("");
    expect(pendingWorkspaceChanges()).toHaveLength(1);

    click("revision-apply");
    click("revision-replace");
    expect(dialog.open).toBe(false);
    expect(actions.hidden).toBe(true);
    expect(older.getAttribute("aria-selected")).toBe("true");
    expect(active(older).hidden).toBe(false);
    expect(field("css").value).toBe(olderCss);
    expect(field("styleRevision").value).toBe("5");
    expect(requests.at(-1)?.has("stylePreviewRevision")).toBe(false);
    expect(pendingWorkspaceChanges()).toHaveLength(1);
  } finally {
    click("discard");
    document.body.replaceChildren();
    init();
    history.replaceState(null, "", "/");
    vi.unstubAllGlobals();
  }
});

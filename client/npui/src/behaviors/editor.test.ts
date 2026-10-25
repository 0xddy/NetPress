import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { init } from "./editor";

function page(owner: string | null, extra = ""): HTMLFormElement {
  const ownerAttr = owner === null ? "" : ` data-np-autosave-owner="${owner}"`;
  document.body.innerHTML = `<form data-np-editor data-np-autosave="/admin/_actions/content-autosave"${ownerAttr}>
    <input id="np-edit-title" name="title" value="标题" />
    <textarea name="content">正文</textarea>
    <span data-np-autosave-status></span>
    <div data-np-publish><button type="submit" name="action" value="publish">更新</button></div>
    ${extra}
  </form>`;
  init();
  return document.querySelector("form")!;
}

function typed(form: HTMLFormElement, value?: string): void {
  const input = form.querySelector("input")!;
  if (value !== undefined) {
    input.value = value;
  }

  input.dispatchEvent(new Event("input", { bubbles: true }));
}

function saved(): Response {
  return new Response(JSON.stringify({ savedAt: "17:03", message: "草稿保存于 下午5:03:12。" }), { status: 200 });
}

beforeEach(() => {
  vi.useFakeTimers();
  sessionStorage.clear();
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  document.body.innerHTML = "";
  sessionStorage.clear();
});

describe("编辑页的整表单自动保存（WordPress autosave.js）", () => {
  it("打开页面 60 秒后看一眼，标题变了才 POST，状态栏先「草稿保存中…」再写服务端那句", async () => {
    const form = page(null);
    let resolve: (value: Response) => void = () => {};
    const fetchSpy = vi.spyOn(globalThis, "fetch").mockImplementation(() => new Promise<Response>((r) => (resolve = r)));
    typed(form, "新标题");
    await vi.advanceTimersByTimeAsync(59_999);
    expect(fetchSpy).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(1);
    expect(fetchSpy).toHaveBeenCalledTimes(1);
    expect(fetchSpy.mock.calls[0]![0]).toBe("/admin/_actions/content-autosave");
    const status = form.querySelector("[data-np-autosave-status]")!;
    expect(status.textContent).toBe("草稿保存中…");
    expect(form.querySelector("[data-np-publish] button")!.getAttribute("aria-disabled")).toBe("true");
    resolve(saved());
    await vi.advanceTimersByTimeAsync(0);
    expect(status.textContent).toBe("草稿保存于 下午5:03:12。");
    expect(form.querySelector("[data-np-publish] button")!.hasAttribute("aria-disabled")).toBe(false);
  });

  it("没改（标题 / 正文 / 摘要和上次一样）就不发", async () => {
    const form = page(null);
    const fetchSpy = vi.spyOn(globalThis, "fetch").mockResolvedValue(saved());
    typed(form);
    await vi.advanceTimersByTimeAsync(60_000);
    expect(fetchSpy).not.toHaveBeenCalled();
  });

  it("区块编辑器接手（data-np-autosave-owner=editor）时让路，标记拿掉后恢复", async () => {
    const form = page("editor");
    const fetchSpy = vi.spyOn(globalThis, "fetch").mockResolvedValue(saved());
    typed(form, "改了");
    await vi.advanceTimersByTimeAsync(60_000);
    expect(fetchSpy).not.toHaveBeenCalled();

    delete form.dataset["npAutosaveOwner"];
    typed(form, "又改了");
    await vi.advanceTimersByTimeAsync(60_000);
    expect(fetchSpy).toHaveBeenCalledTimes(1);
  });

  it("代码视图里 Ctrl+S 立刻保存，不弹另存为", async () => {
    const form = page(null);
    const fetchSpy = vi.spyOn(globalThis, "fetch").mockResolvedValue(saved());
    const area = form.querySelector("textarea")!;
    area.value = "改过的正文";
    const event = new KeyboardEvent("keydown", { key: "s", ctrlKey: true, bubbles: true, cancelable: true });
    area.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    await vi.advanceTimersByTimeAsync(0);
    expect(fetchSpy).toHaveBeenCalledTimes(1);
  });

  it("浏览器里的备份和页面上的不一样时露出提示，「恢复此备份」填回去", async () => {
    sessionStorage.setItem("np-autosave-7", JSON.stringify({ title: "备份的标题", content: "备份的正文", excerpt: "", time: 1 }));
    const form = page(
      null,
      `<div data-np-local-backup="np-autosave-7" hidden><button type="button" data-np-restore-backup>恢复此备份</button></div>`,
    );
    const notice = form.querySelector<HTMLElement>("[data-np-local-backup]")!;
    expect(notice.hidden).toBe(false);
    notice.querySelector<HTMLElement>("[data-np-restore-backup]")!.click();
    expect(form.querySelector("input")!.value).toBe("备份的标题");
    expect(form.querySelector("textarea")!.value).toBe("备份的正文");
  });

  it("备份和页面一样（保存成功了）：删掉备份，不提示", () => {
    sessionStorage.setItem("np-autosave-7", JSON.stringify({ title: "标题", content: "正文", excerpt: "", time: 1 }));
    const form = page(null, `<div data-np-local-backup="np-autosave-7" hidden></div>`);
    expect(form.querySelector<HTMLElement>("[data-np-local-backup]")!.hidden).toBe(true);
    expect(sessionStorage.getItem("np-autosave-7")).toBeNull();
  });
});

describe("永久链接行内编辑", () => {
  function slugRow(): HTMLElement {
    document.body.innerHTML = `<form data-np-editor>
      <div data-np-slug>
        <span data-np-slug-view>http://x/<strong data-np-slug-text data-np-slug-empty="按标题生成">old</strong>
          <button type="button" data-np-slug-edit>编辑</button></span>
        <span data-np-slug-field hidden>http://x/<input name="slug" value="old" />
          <button type="button" data-np-slug-ok>确定</button>
          <button type="button" data-np-slug-cancel>取消</button></span>
      </div>
    </form>`;
    init();
    return document.querySelector("[data-np-slug]")!;
  }

  function click(row: HTMLElement, attr: string): void {
    row.querySelector<HTMLElement>(`[${attr}]`)!.click();
  }

  function key(row: HTMLElement, name: string): KeyboardEvent {
    const event = new KeyboardEvent("keydown", { key: name, bubbles: true, cancelable: true });
    row.querySelector("input")!.dispatchEvent(event);
    return event;
  }

  it("「编辑」换成输入框并聚焦，「确定」把新别名写回显示态", () => {
    const row = slugRow();
    click(row, "data-np-slug-edit");
    const input = row.querySelector("input")!;
    expect(row.querySelector<HTMLElement>("[data-np-slug-view]")!.hidden).toBe(true);
    expect(row.querySelector<HTMLElement>("[data-np-slug-field]")!.hidden).toBe(false);
    expect(document.activeElement).toBe(input);

    input.value = "  new-slug ";
    click(row, "data-np-slug-ok");
    expect(input.value).toBe("new-slug");
    expect(row.querySelector("[data-np-slug-text]")!.textContent).toBe("new-slug");
    expect(row.querySelector<HTMLElement>("[data-np-slug-field]")!.hidden).toBe(true);
    expect(document.activeElement).toBe(row.querySelector("[data-np-slug-edit]"));
  });

  it("「取消」与 Esc 还原成打开前的别名", () => {
    const row = slugRow();
    const input = row.querySelector("input")!;
    click(row, "data-np-slug-edit");
    input.value = "changed";
    click(row, "data-np-slug-cancel");
    expect(input.value).toBe("old");
    expect(row.querySelector("[data-np-slug-text]")!.textContent).toBe("old");

    click(row, "data-np-slug-edit");
    input.value = "changed again";
    expect(key(row, "Escape").defaultPrevented).toBe(true);
    expect(input.value).toBe("old");
  });

  it("回车等同「确定」且不提交表单；留空显示「按标题生成」", () => {
    const row = slugRow();
    const input = row.querySelector("input")!;
    click(row, "data-np-slug-edit");
    input.value = "";
    expect(key(row, "Enter").defaultPrevented).toBe(true);
    expect(row.querySelector("[data-np-slug-text]")!.textContent).toBe("按标题生成");
    expect(row.querySelector<HTMLElement>("[data-np-slug-view]")!.hidden).toBe(false);
  });
});

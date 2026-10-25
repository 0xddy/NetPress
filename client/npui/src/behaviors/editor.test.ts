import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { init } from "./editor";

function page(owner: string | null): HTMLFormElement {
  const ownerAttr = owner === null ? "" : ` data-np-autosave-owner="${owner}"`;
  document.body.innerHTML = `<form data-np-editor data-np-autosave="/admin/_actions/content-autosave"${ownerAttr}>
    <input id="np-edit-title" name="title" value="标题" />
    <span data-np-autosave-status hidden></span>
  </form>`;
  return document.querySelector("form")!;
}

function typed(form: HTMLFormElement): void {
  form.querySelector("input")!.dispatchEvent(new Event("input", { bubbles: true }));
}

beforeEach(() => {
  vi.useFakeTimers();
  init();
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  document.body.innerHTML = "";
});

describe("编辑页的整表单自动保存", () => {
  it("停止输入 10 秒后把表单 POST 出去，写回保存时刻", async () => {
    const form = page(null);
    const fetchSpy = vi
      .spyOn(globalThis, "fetch")
      .mockResolvedValue(new Response(JSON.stringify({ savedAt: "17:03" }), { status: 200 }));
    typed(form);
    await vi.advanceTimersByTimeAsync(9_999);
    expect(fetchSpy).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(1);
    expect(fetchSpy).toHaveBeenCalledTimes(1);
    expect(fetchSpy.mock.calls[0]![0]).toBe("/admin/_actions/content-autosave");
    expect(form.querySelector("[data-np-autosave-status]")!.textContent).toBe("已自动保存 17:03");
  });

  it("区块编辑器接手（data-np-autosave-owner=editor）时让路，标记拿掉后恢复", async () => {
    const form = page("editor");
    const fetchSpy = vi
      .spyOn(globalThis, "fetch")
      .mockResolvedValue(new Response(JSON.stringify({ savedAt: "17:03" }), { status: 200 }));
    typed(form);
    await vi.advanceTimersByTimeAsync(10_000);
    expect(fetchSpy).not.toHaveBeenCalled();

    delete form.dataset["npAutosaveOwner"];
    typed(form);
    await vi.advanceTimersByTimeAsync(10_000);
    expect(fetchSpy).toHaveBeenCalledTimes(1);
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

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

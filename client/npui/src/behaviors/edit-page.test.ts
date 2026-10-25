import { afterEach, beforeAll, describe, expect, it, vi } from "vitest";

import * as classic from "./classic";
import * as postbox from "./postbox";
import * as tagSuggest from "./tag-suggest";

// 经典编辑页的几样交互：标签联想（tags-suggest.js）、标签框（tags-box.js）、编辑框跨列挪动（postbox.js）。

beforeAll(() => {
  tagSuggest.init();
  classic.init();
  postbox.init();
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  document.body.innerHTML = "";
  localStorage.clear();
});

describe("标签联想", () => {
  it("最后一段按 , ， 、 分；选中的换掉最后一段并补「、 」", () => {
    expect(tagSuggest.lastPiece("苹果、 香")).toBe("香");
    expect(tagSuggest.lastPiece("a, bc")).toBe("bc");
    expect(tagSuggest.replaceLast("苹果、 香", "香蕉")).toBe("苹果、 香蕉、 ");
    expect(tagSuggest.replaceLast("香", "香蕉")).toBe("香蕉、 ");
  });

  it("满两个字停 300ms 去问，弹出列表；↓ 选中、回车填进去并在标签框里点「添加」", async () => {
    vi.useFakeTimers();
    document.body.innerHTML = `<form><div data-np-tags>
      <input name="terms.tag.names" value="" data-np-tags-input data-np-tag-suggest="tag">
      <button type="button" data-np-tags-add>添加</button>
      <ul data-np-tags-list></ul></div></form>`;
    classic.init();
    const fetchSpy = vi.spyOn(globalThis, "fetch").mockResolvedValue(new Response(JSON.stringify(["苹果", "苹果派"])));
    const input = document.querySelector<HTMLInputElement>("[data-np-tags-input]")!;
    input.focus();
    input.value = "苹";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    await vi.advanceTimersByTimeAsync(400);
    expect(fetchSpy).not.toHaveBeenCalled();
    input.value = "苹果";
    input.dispatchEvent(new Event("input", { bubbles: true }));
    await vi.advanceTimersByTimeAsync(299);
    expect(fetchSpy).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(1);
    expect(String(fetchSpy.mock.calls[0]![0])).toBe("/admin/_actions/tag-search?taxonomy=tag&q=%E8%8B%B9%E6%9E%9C");
    await vi.advanceTimersByTimeAsync(0);
    const menu = document.querySelector<HTMLElement>(".np-suggest")!;
    expect(menu.hidden).toBe(false);
    expect([...menu.querySelectorAll("li")].map((li) => li.textContent)).toEqual(["苹果", "苹果派"]);
    expect(input.getAttribute("aria-expanded")).toBe("true");
    input.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true, cancelable: true }));
    expect(input.getAttribute("aria-activedescendant")).toBe(`${menu.id}-0`);
    input.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true }));
    expect(menu.hidden).toBe(true);
    expect([...document.querySelectorAll("[data-np-tags-list] li")].map((li) => li.textContent?.trim())).toEqual(["苹果"]);
  });
});

describe("标签框", () => {
  it("顿号也算分隔；提交时输入框里没加进去的也算上", () => {
    document.body.innerHTML = `<form><div data-np-tags>
      <input name="terms.tag.names" value="红色、甜" data-np-tags-input>
      <button type="button" data-np-tags-add>添加</button>
      <ul data-np-tags-list></ul></div></form>`;
    classic.init();
    const form = document.querySelector("form")!;
    expect([...form.querySelectorAll("[data-np-tags-list] li")].map((li) => li.textContent?.trim())).toEqual(["红色", "甜"]);
    expect(form.querySelector<HTMLButtonElement>("[data-np-tag-remove]")!.getAttribute("aria-label")).toBe("移除标签项目： 红色");
    form.querySelector<HTMLInputElement>("[data-np-tags-input]")!.value = "酸";
    form.dispatchEvent(new SubmitEvent("submit", { bubbles: true, cancelable: true }));
    expect(new FormData(form).get("terms.tag.names")).toBe("红色,甜,酸");
  });

  it("标签云字号：最少 8pt、最多 22pt，中间按次数线性", () => {
    expect(classic.cloudSize(1, 1, 5)).toBe(8);
    expect(classic.cloudSize(5, 1, 5)).toBe(22);
    expect(classic.cloudSize(3, 1, 5)).toBe(15);
    expect(classic.cloudSize(2, 2, 2)).toBe(8);
  });
});

describe("编辑框跨列挪动（postboxes.handleOrder）", () => {
  const box = (id: string) => `<div class="np-postbox" id="${id}" data-np-postbox>
    <div class="np-postbox__head"><h2 class="np-postbox__title">${id}</h2>
      <button type="button" data-np-postbox-up>上移</button><button type="button" data-np-postbox-down>下移</button>
      <button type="button" data-np-postbox-toggle aria-expanded="true">开合</button></div>
    <div class="np-postbox__inside"></div></div>`;

  function mount(): void {
    document.body.innerHTML = `<div id="normal" data-np-postboxes="edit-post-normal" data-np-sortable="edit.post" data-np-postboxes-index="2">${box("excerpt")}</div>
      <div id="side" data-np-postboxes="edit-post-side" data-np-sortable="edit.post" data-np-postboxes-index="1">${box("submit")}${box("tags")}</div>`;
    postbox.init();
  }

  it("整组第一个的上移、最后一个的下移是 aria-disabled；侧栏最后一个下移到正文下方开头，再上移回侧栏末尾", () => {
    mount();
    const up = (id: string) => document.querySelector<HTMLElement>(`#${id} [data-np-postbox-up]`)!;
    const down = (id: string) => document.querySelector<HTMLElement>(`#${id} [data-np-postbox-down]`)!;
    expect(up("submit").getAttribute("aria-disabled")).toBe("true");
    expect(down("excerpt").getAttribute("aria-disabled")).toBe("true");
    expect(down("tags").getAttribute("aria-disabled")).toBe("false");
    down("tags").click();
    expect(document.getElementById("tags")!.parentElement!.id).toBe("normal");
    expect(document.getElementById("normal")!.firstElementChild!.id).toBe("tags");
    expect(document.activeElement).toBe(down("tags"));
    up("tags").click();
    expect(document.getElementById("side")!.lastElementChild!.id).toBe("tags");
    expect(JSON.parse(localStorage.getItem("np.postboxes.edit-post-side")!).order).toEqual(["submit", "tags"]);
  });

  it("点标题开合（.hndle 的 click），开合按钮的 aria-expanded 跟着变", () => {
    mount();
    document.querySelector<HTMLElement>("#tags .np-postbox__title")!.click();
    expect(document.getElementById("tags")!.classList.contains("is-closed")).toBe(true);
    expect(document.querySelector("#tags [data-np-postbox-toggle]")!.getAttribute("aria-expanded")).toBe("false");
  });
});

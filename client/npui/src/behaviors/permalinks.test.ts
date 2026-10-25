import { beforeEach, describe, expect, it } from "vitest";

const { init } = await import("./permalinks");

function tag(name: string): HTMLButtonElement {
  return [...document.querySelectorAll<HTMLButtonElement>("[data-np-permalink-tag]")].find((b) => b.textContent?.trim() === name)!;
}

function structure(): HTMLInputElement {
  return document.querySelector<HTMLInputElement>("#permalink_structure")!;
}

describe("固定链接设置（照 WordPress common.js）", () => {
  beforeEach(() => {
    document.body.innerHTML = `
      <form data-np-permalinks>
        <input type="radio" name="selection" id="permalink-input-day-name" value="/%year%/%monthnum%/%day%/%postname%/" data-np-permalink-choice>
        <input type="radio" name="selection" id="permalink-input-post-name" value="/%postname%/" data-np-permalink-choice checked>
        <input type="radio" name="selection" id="custom_selection" value="custom">
        <input type="text" id="permalink_structure" name="permalink_structure" value="/%postname%/">
        <div id="custom_selection_updated"></div>
        ${["%year%", "%postname%", "%author%"].map((t) => `<button type="button" data-np-permalink-tag aria-label="${t.slice(1, -1)}（说明）" data-added="${t.slice(1, -1)} 已加入固定链接结构" data-removed="${t.slice(1, -1)} 已经从固定链接结构中删除" data-used="${t.slice(1, -1)}（已在固定链接结构中使用）">${t}</button>`).join("")}
      </form>`;
    init();
  });

  it("初始：结构里已有的标签按下去，aria-label 换成「已使用」", () => {
    expect(tag("%postname%").getAttribute("aria-pressed")).toBe("true");
    expect(tag("%postname%").getAttribute("aria-label")).toBe("postname（已在固定链接结构中使用）");
    expect(tag("%year%").getAttribute("aria-pressed")).toBeNull();
  });

  it("选常用结构：自定义框跟着变，按钮状态重算", () => {
    const day = document.querySelector<HTMLInputElement>("#permalink-input-day-name")!;
    day.checked = true;
    day.dispatchEvent(new Event("change", { bubbles: true }));
    expect(structure().value).toBe("/%year%/%monthnum%/%day%/%postname%/");
    expect(tag("%year%").getAttribute("aria-pressed")).toBe("true");
  });

  it("点没用过的标签：插到末尾、补斜杠、选中自定义、播报；再点移出", () => {
    tag("%author%").click();
    expect(structure().value).toBe("/%postname%/%author%/");
    expect(document.querySelector<HTMLInputElement>("#custom_selection")!.checked).toBe(true);
    expect(document.querySelector("#custom_selection_updated")!.textContent).toBe("author 已加入固定链接结构");
    expect(tag("%author%").getAttribute("aria-pressed")).toBe("true");

    tag("%author%").click();
    expect(structure().value).toBe("/%postname%/");
    expect(document.querySelector("#custom_selection_updated")!.textContent).toBe("author 已经从固定链接结构中删除");
    expect(tag("%author%").getAttribute("aria-pressed")).toBe("false");
    expect(tag("%author%").getAttribute("aria-label")).toBe("author（说明）");
  });

  it("在自定义框里输入就选中自定义", () => {
    structure().value = "/blog/%postname%/";
    structure().dispatchEvent(new Event("input", { bubbles: true }));
    expect(document.querySelector<HTMLInputElement>("#custom_selection")!.checked).toBe(true);
  });
});

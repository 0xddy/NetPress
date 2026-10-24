import { render } from "preact";
import { afterEach, describe, expect, it } from "vitest";
import { DropMenu, SEPARATOR, menuLabel, valueLabel } from "./menu";

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let root: HTMLElement | null = null;

afterEach(() => {
  root?.remove();
  root = null;
});

function setup() {
  root = document.createElement("div");
  document.body.appendChild(root);
  const picked: string[] = [];
  let closed = 0;
  render(
    <DropMenu
      label="更多"
      items={[
        menuLabel("变换为"),
        { id: "a", label: "甲", checked: true, onSelect: () => picked.push("a") },
        { id: "b", label: "乙", checked: false, onSelect: () => picked.push("b") },
        SEPARATOR,
        { id: "c", label: "丙", disabled: true, onSelect: () => picked.push("c") },
        { id: "d", label: "丁", danger: true, kbd: "Del", onSelect: () => picked.push("d") },
      ]}
      onClose={() => closed++}
    />,
    root,
  );
  return { picked, closed: () => closed };
}

const button = () => root!.querySelector<HTMLButtonElement>('[aria-haspopup="menu"]')!;
const menu = () => root!.querySelector<HTMLElement>('[role="menu"]');
const press = (key: string) =>
  document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true }));

describe("下拉菜单", () => {
  it("点开后焦点在第一项，↑↓ 走，跳过禁用项，Esc 关回按钮", async () => {
    setup();
    expect(menu()).toBeNull();
    button().click();
    await flush();
    expect(button().getAttribute("aria-expanded")).toBe("true");
    expect(document.activeElement?.textContent).toBe("甲");
    expect(menu()!.querySelector('[aria-checked="true"]')!.textContent).toBe("甲");
    press("ArrowDown");
    expect(document.activeElement?.textContent).toBe("乙");
    press("ArrowDown");
    expect(document.activeElement?.textContent).toContain("丁");
    press("End");
    expect(document.activeElement?.textContent).toContain("丁");
    press("Escape");
    await flush();
    expect(menu()).toBeNull();
    expect(document.activeElement).toBe(button());
  });

  it("选一项：执行、关掉、通知 onClose；禁用项不响应", async () => {
    const { picked, closed } = setup();
    button().click();
    await flush();
    const items = [...menu()!.querySelectorAll<HTMLElement>("[role^=menuitem]")];
    expect(items.map((i) => i.getAttribute("role"))).toEqual([
      "menuitemradio",
      "menuitemradio",
      "menuitem",
      "menuitem",
    ]);
    items[2]!.click();
    expect(picked).toEqual([]);
    items[3]!.click();
    await flush();
    expect(picked).toEqual(["d"]);
    expect(closed()).toBe(1);
    expect(menu()).toBeNull();
    expect(items[3]!.className).toContain("np-dropdown__item--danger");
  });
});

describe("带当前值的按钮名", () => {
  it("把看得见的字拼进无障碍名，一样就不重复", () => {
    // 按钮上写着「两栏均分」，名字只叫「布局」的话 axe 报 label-content-name-mismatch
    expect(valueLabel("布局", "两栏均分")).toBe("布局：两栏均分");
    expect(valueLabel("语言", "语言")).toBe("语言");
    expect(valueLabel("宽度", undefined)).toBe("宽度");
    expect(valueLabel("宽度", "")).toBe("宽度");
  });
});

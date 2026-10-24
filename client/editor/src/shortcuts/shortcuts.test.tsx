import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it } from "vitest";
import { SHORTCUT_GROUPS } from "./shortcuts";
import { ShortcutsDialog } from "./ShortcutsDialog";

/** E7 板子上的六组与每组的条数。 */
const E7: readonly (readonly [string, number])[] = [
  ["整篇", 7],
  ["选择", 4],
  ["区块", 7],
  ["文字", 8],
  ["在行首输入", 6],
  ["列表视图里", 3],
];

let host: HTMLElement | null = null;

function draw(open: boolean, onClose: () => void = () => {}): HTMLElement {
  host ??= document.body.appendChild(document.createElement("div"));
  const element = host;
  act(() => {
    render(<ShortcutsDialog open={open} onClose={onClose} />, element);
  });
  return element;
}

afterEach(() => {
  if (host) render(null, host);
  host = null;
  document.body.innerHTML = "";
});

describe("快捷键表", () => {
  it("六组，顺序与条数都照 E7", () => {
    expect(SHORTCUT_GROUPS.map((group) => [group.title, group.items.length])).toEqual(
      E7.map(([title, count]) => [title, count]),
    );
  });

  it("每条都有键", () => {
    for (const group of SHORTCUT_GROUPS)
      for (const item of group.items) expect(item.keys.length).toBeGreaterThan(0);
  });

  it("「在行首输入」那组是输入规则", () => {
    const rules = SHORTCUT_GROUPS.find((group) => group.title === "在行首输入");
    expect(rules?.items.every((item) => item.rule === true)).toBe(true);
    expect(SHORTCUT_GROUPS.filter((group) => group.items.some((item) => item.rule)).length).toBe(1);
  });
});

describe("快捷键面板", () => {
  it("打开时画出所有条目与「知道了」", () => {
    const element = draw(true);
    const dialog = element.querySelector("dialog")!;
    expect(dialog.hasAttribute("open")).toBe(true);
    expect(dialog.querySelector(".np-dialog__title")?.textContent).toBe("快捷键");
    const groups = dialog.querySelectorAll(".npe-sc__grp");
    expect(groups.length).toBe(E7.length);
    expect([...groups].map((group) => group.querySelector(".npe-sc__grp-t")?.textContent)).toEqual(
      E7.map(([title]) => title),
    );
    const total = E7.reduce((sum, [, count]) => sum + count, 0);
    expect(dialog.querySelectorAll(".npe-sc__k").length).toBe(total);
    for (const group of SHORTCUT_GROUPS)
      for (const item of group.items) expect(dialog.textContent).toContain(item.label);
    expect(dialog.querySelector(".np-btn--primary")?.textContent).toBe("知道了");
  });

  it("会滚的那一块自己可聚焦（键盘滚得动）", () => {
    const body = draw(true).querySelector<HTMLElement>(".np-dialog__body")!;
    expect(body.getAttribute("tabindex")).toBe("0");
  });

  it("关着的时候不显示", () => {
    const element = draw(false);
    expect(element.querySelector("dialog")?.hasAttribute("open")).toBe(false);
  });

  it("关闭与「知道了」都回调", () => {
    let closed = 0;
    const element = draw(true, () => closed++);
    const dialog = element.querySelector("dialog")!;
    for (const selector of ['[aria-label="关闭"]', ".np-btn--primary"]) {
      const button = dialog.querySelector<HTMLElement>(selector)!;
      act(() => {
        button.dispatchEvent(new MouseEvent("click", { bubbles: true }));
      });
    }
    expect(closed).toBe(2);
  });
});

import { beforeEach, describe, expect, it } from "vitest";

const { init } = await import("./tree");

const folder = (name: string, inner: string): string =>
  `<li role="treeitem" aria-expanded="true" tabindex="-1"><span class="pg-tree__label">${name}<span class="np-sr">文件夹</span></span><ul role="group">${inner}</ul></li>`;
const file = (name: string, current = false): string =>
  `<li role="none"><a role="treeitem" tabindex="-1" href="/x?path=${name}"${current ? ' aria-current="true"' : ""}>${name}</a></li>`;

beforeEach(() => {
  document.body.innerHTML = `
    <div data-np-tree-scroll>
      <ul role="tree" data-np-tree>
        ${folder("layouts", file("base.liquid"))}
        ${folder("parts", file("footer.liquid") + file("header.liquid", true))}
        ${folder("templates", folder("partials", file("card.liquid")) + file("index.liquid"))}
      </ul>
    </div>`;
  init();
});

function key(name: string): void {
  document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: name, bubbles: true, cancelable: true }));
}

function focused(): string {
  const el = document.activeElement as HTMLElement;
  return el.hasAttribute("aria-expanded") ? `${el.firstElementChild!.firstChild!.textContent}[${el.getAttribute("aria-expanded")}]` : el.textContent ?? "";
}

describe("文件树", () => {
  it("初始化：全部收起，只展开当前文件的上级；只有当前文件 tabindex=0", () => {
    const expanded = [...document.querySelectorAll<HTMLElement>("[aria-expanded]")].map((f) => f.getAttribute("aria-expanded"));
    expect(expanded).toEqual(["false", "true", "false", "false"]);
    const zero = [...document.querySelectorAll<HTMLElement>("[role='treeitem']")].filter((i) => i.tabIndex === 0);
    expect(zero.map((i) => i.textContent)).toEqual(["header.liquid"]);
  });

  it("方向键：↑ ↓ 只走看得见的项，→ 展开 / 进入，← 收起 / 回上级，Home / End", () => {
    (document.querySelector("a[aria-current]") as HTMLElement).focus();
    const steps: string[] = [];
    for (const name of ["ArrowUp", "ArrowUp", "ArrowLeft", "ArrowRight", "ArrowRight", "ArrowLeft", "ArrowLeft", "End", "ArrowRight", "ArrowRight", "Home"]) {
      key(name);
      steps.push(focused());
    }

    expect(steps).toEqual([
      "footer.liquid", "parts[true]", "parts[false]", "parts[true]", "footer.liquid", "parts[true]", "parts[false]",
      "templates[false]", "templates[true]", "partials[false]", "layouts[false]",
    ]);
  });

  it("回车 / 空格开合目录，* 展开同级全部，首字母跳转", () => {
    const layouts = document.querySelector<HTMLElement>("[role='tree'] > li")!;
    layouts.focus();
    key("Enter");
    expect(layouts.getAttribute("aria-expanded")).toBe("true");
    key(" ");
    expect(layouts.getAttribute("aria-expanded")).toBe("false");
    key("*");
    expect([...document.querySelectorAll("[role='tree'] > li")].every((f) => f.getAttribute("aria-expanded") === "true")).toBe(true);
    key("t");
    expect(focused()).toBe("templates[true]");
  });

  it("点目录标签开合", () => {
    const label = document.querySelector<HTMLElement>("[role='tree'] > li .pg-tree__label")!;
    label.dispatchEvent(new MouseEvent("click", { bubbles: true }));
    expect(label.parentElement!.getAttribute("aria-expanded")).toBe("true");
  });
});

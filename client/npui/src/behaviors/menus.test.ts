import { beforeEach, describe, expect, it, vi } from "vitest";

// jsdom 没有 Element.animate：移除直接到终态。这里测的是 nav-menu.js 的挪动规则、刷新出来的「移动至」与说明、标题跟着改、批量选择。
const menus = await import("./menus");
const slide = await import("./slide");

slide.init();

/** 画一个菜单编辑区：labels 前面每个 "-" 深一层。 */
function render(...labels: string[]): void {
  const rows = labels
    .map((raw, i) => {
      const depth = raw.length - raw.replace(/^-+/, "").length;
      const label = raw.slice(depth);
      const key = String(i + 1);
      return `
      <li class="pg-menus__item pg-menus__item--d${String(depth)}" data-np-menu-item="${key}">
        <input type="hidden" name="order" value="${key}">
        <input type="hidden" name="depth.${key}" value="${String(depth)}" data-np-menu-depth>
        <div class="pg-menus__bar" data-np-menu-handle>
          <label><input type="checkbox" disabled data-np-menu-check><span data-np-menu-title>${label}</span><span class="pg-menus__sub"${depth === 0 ? " hidden" : ""}>子项目</span></label>
          <span data-np-menu-type>自定义链接</span>
          <a href="#" data-np-menu-edit data-np-slide-toggle="s${key}">编辑</a>
        </div>
        <div id="s${key}" hidden>
          <input name="label.${key}" value="${label}" data-np-menu-label>
          <div data-np-menu-combo hidden><select data-np-menu-parent></select><select data-np-menu-order></select></div>
          <fieldset data-np-menu-moves>
            <button type="submit" name="move" value="up:${key}" data-np-menu-move="up">上一位</button>
            <button type="submit" name="move" value="down:${key}" data-np-menu-move="down">下一位</button>
            <button type="submit" name="move" value="left:${key}" data-np-menu-move="left"></button>
            <button type="submit" name="move" value="right:${key}" data-np-menu-move="right"></button>
            <button type="submit" name="move" value="top:${key}" data-np-menu-move="top">最顶</button>
          </fieldset>
          <button type="submit" name="remove" value="${key}" data-np-menu-remove>移除</button>
          <a href="#" data-np-slide-cancel="s${key}">取消</a>
        </div>
      </li>`;
    })
    .join("");
  document.body.innerHTML = `
    <form data-np-menu-editor data-np-confirm-leave="离开这个页面，您所做的更改将丢失。">
      <p data-np-menu-empty hidden>从左边栏中添加菜单项目。</p>
      <div data-np-menu-bulk="top" hidden><input type="checkbox" data-np-menu-bulk-switch></div>
      <ul data-np-menu-list>${rows}</ul>
      <div data-np-menu-bulk="bottom" hidden>
        <input type="checkbox" data-np-menu-bulk-switch>
        <button type="button" hidden data-np-menu-bulk-remove>移除所选项目</button>
        <div data-np-menu-pending hidden><p>选择要删除的菜单项列表：</p><ul></ul></div>
      </div>
    </form>`;
  menus.init();
}

/** 结构拍成一行：深一层一个 "-"。 */
function outline(): string {
  return menus
    .items()
    .map((li) => "-".repeat(menus.depthOf(li)) + (li.querySelector("[data-np-menu-title]")?.textContent ?? ""))
    .join(" / ");
}

function item(label: string): HTMLLIElement {
  const found = menus.items().find((li) => li.querySelector("[data-np-menu-title]")?.textContent === label);
  if (found === undefined) {
    throw new Error(label);
  }

  return found;
}

function click(element: Element, init: MouseEventInit = {}): MouseEvent {
  const event = new MouseEvent("click", { bubbles: true, cancelable: true, button: 0, ...init });
  element.dispatchEvent(event);
  return event;
}

describe("挪动（nav-menu.js moveMenuItem）", () => {
  it("上一位：前一项是子项时跟着变成同一层，连同子项一起挪", () => {
    render("首页", "-甲", "关于", "-乙");
    expect(menus.move(item("关于"), "up")).toBe(true);
    expect(outline()).toBe("首页 / -关于 / --乙 / -甲");
  });

  it("上一位挪到最前面的子项回到顶层", () => {
    render("首页", "-甲");
    menus.move(item("甲"), "up");
    expect(outline()).toBe("甲 / 首页");
  });

  it("下一位：后一项有子项时成为它的第一个子项", () => {
    render("首页", "关于", "-乙", "联系");
    menus.move(item("首页"), "down");
    expect(outline()).toBe("关于 / -首页 / -乙 / 联系");
  });

  it("最顶、X 之外、X 下", () => {
    render("首页", "关于", "-乙", "联系");
    menus.move(item("联系"), "top");
    expect(outline()).toBe("联系 / 首页 / 关于 / -乙");
    menus.move(item("乙"), "left");
    expect(outline()).toBe("联系 / 首页 / 关于 / 乙");
    menus.move(item("乙"), "right");
    expect(outline()).toBe("联系 / 首页 / 关于 / -乙");
    // 已经是前一项的子项：不能再降
    expect(menus.move(item("乙"), "right")).toBe(false);
  });

  it("挪不动的给 false，结构不变", () => {
    render("首页", "关于");
    expect(menus.move(item("首页"), "up")).toBe(false);
    expect(menus.move(item("关于"), "down")).toBe(false);
    expect(menus.move(item("首页"), "left")).toBe(false);
    expect(outline()).toBe("首页 / 关于");
  });

  it("「移动至」按钮就地挪、不提交，表单标脏，焦点回到编辑箭头并播报", () => {
    render("首页", "关于");
    const button = item("关于").querySelector<HTMLButtonElement>("[data-np-menu-move=up]")!;
    const event = click(button);
    expect(event.defaultPrevented).toBe(true);
    expect(outline()).toBe("关于 / 首页");
    expect(document.querySelector("[data-np-menu-editor]")!.hasAttribute("data-np-dirty")).toBe(true);
    expect(document.activeElement).toBe(item("关于").querySelector("[data-np-menu-edit]"));
    expect(document.getElementById("np-a11y-speak-polite")?.textContent).toBe("菜单项已上移");
  });

  it("编辑箭头上的方向键挪动", () => {
    render("首页", "关于");
    const edit = item("关于").querySelector<HTMLElement>("[data-np-menu-edit]")!;
    edit.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true, cancelable: true }));
    expect(outline()).toBe("首页 / -关于");
    expect(item("关于").querySelector<HTMLElement>(".pg-menus__sub")!.hidden).toBe(false);
  });
});

describe("刷新（refreshAdvancedAccessibilityOfItem）", () => {
  it("每项只露出能用的挪法，X 之外 / X 下带名字", () => {
    render("首页", "关于", "-乙");
    const visible = (label: string): string =>
      [...item(label).querySelectorAll<HTMLButtonElement>("[data-np-menu-move]")]
        .filter((b) => !b.hidden)
        .map((b) => b.textContent)
        .join(",");
    expect(visible("首页")).toBe("下一位");
    // 照 WordPress：不是最后一项就露「下一位」（哪怕后面只有它自己的子项）
    expect(visible("关于")).toBe("上一位,下一位,首页 下,最顶");
    expect(visible("乙")).toBe("上一位,关于 之外");
    expect(item("乙").querySelector("[data-np-menu-move=left]")!.getAttribute("aria-label")).toBe("从 关于 移出");
  });

  it("编辑箭头的说明：第几个、在谁下面", () => {
    render("首页", "关于", "-乙");
    expect(item("关于").querySelector("[data-np-menu-edit]")!.getAttribute("aria-label")).toBe("编辑 关于（自定义链接，2 个中的第 2 个）");
    expect(item("乙").querySelector("[data-np-menu-edit]")!.getAttribute("aria-label")).toBe("编辑 乙（自定义链接，关于 下 1 个子项目中的第 1 个）");
  });

  it("菜单父级与菜单排序两个下拉；改父级就地挪", () => {
    render("首页", "关于", "联系");
    const parent = item("联系").querySelector<HTMLSelectElement>("[data-np-menu-parent]")!;
    expect([...parent.options].map((o) => o.text)).toEqual(["无父级", "首页", "关于"]);
    const order = item("联系").querySelector<HTMLSelectElement>("[data-np-menu-order]")!;
    expect(order.value).toBe("3");
    parent.value = "1";
    parent.dispatchEvent(new Event("change", { bubbles: true }));
    expect(outline()).toBe("首页 / -联系 / 关于");
  });
});

describe("标题、移除、批量选择", () => {
  beforeEach(() => {
    render("首页", "关于", "-乙");
  });

  it("改导航标签时条上的标题跟着变，清空显示（无标签），取消后还原", () => {
    const label = item("关于").querySelector<HTMLInputElement>("[data-np-menu-label]")!;
    const title = item("关于").querySelector<HTMLElement>("[data-np-menu-title]")!;
    label.value = "关于我们";
    label.dispatchEvent(new Event("input", { bubbles: true }));
    expect(title.textContent).toBe("关于我们");
    label.value = "";
    label.dispatchEvent(new Event("input", { bubbles: true }));
    expect(title.textContent).toBe("（无标签）");
    expect(title.classList.contains("is-empty")).toBe(true);
    click(item("（无标签）").querySelector("[data-np-slide-cancel]")!);
    expect(title.textContent).toBe("关于");
    expect(label.value).toBe("关于");
  });

  it("移除：子项升一级留在原处", async () => {
    await menus.remove(item("关于"));
    expect(outline()).toBe("首页 / 乙");
    expect(document.getElementById("np-a11y-speak-polite")?.textContent).toBe("菜单项已移除");
  });

  it("批量选择：勾选后列出待删项，移除所选项目", () => {
    const toggle = document.querySelector<HTMLInputElement>("[data-np-menu-bulk-switch]")!;
    toggle.checked = true;
    toggle.dispatchEvent(new Event("change", { bubbles: true }));
    expect(document.querySelector("[data-np-menu-list]")!.classList.contains("is-bulk")).toBe(true);
    const check = item("首页").querySelector<HTMLInputElement>("[data-np-menu-check]")!;
    expect(check.disabled).toBe(false);
    check.checked = true;
    check.dispatchEvent(new Event("change", { bubbles: true }));
    expect(document.querySelector("[data-np-menu-pending] ul")!.textContent).toBe("首页 (自定义链接).");
    expect(document.querySelector<HTMLElement>("[data-np-menu-bulk-remove]")!.hidden).toBe(false);
    click(document.querySelector("[data-np-menu-bulk-remove]")!);
    expect(document.getElementById("np-a11y-speak-polite")?.textContent).toBe("已删除菜单项：项目 首页。");
    expect(toggle.checked).toBe(false);
  });
});

describe("显示选项：显示高级菜单属性（columns.checked / unchecked）", () => {
  it("勾选改表单上的 data-np-menu-hidden，存到显示选项端点并播报", async () => {
    const fetchMock = vi.fn(() => Promise.resolve(new Response(null, { status: 204 })));
    vi.stubGlobal("fetch", fetchMock);
    try {
      const columns = ["link-target", "title-attribute", "css-classes", "xfn", "description"];
      document.body.innerHTML = `
        <fieldset data-np-menu-screen="menus" data-np-screen-save="/admin/_actions/screen-options">
          ${columns.map((c) => `<input type="checkbox" value="${c}" data-np-menu-column${c === "title-attribute" ? " checked" : ""}>`).join("")}
        </fieldset>
        <form data-np-menu-editor data-np-menu-hidden="link-target css-classes xfn description">
          <input type="hidden" name="__RequestVerificationToken" value="tok">
          <ul data-np-menu-list></ul>
        </form>`;
      menus.init();
      const xfn = document.querySelector<HTMLInputElement>("[data-np-menu-column][value=xfn]")!;
      xfn.checked = true;
      xfn.dispatchEvent(new Event("change", { bubbles: true }));
      const form = document.querySelector<HTMLFormElement>("[data-np-menu-editor]")!;
      expect(form.dataset["npMenuHidden"]).toBe("link-target css-classes description");

      const title = document.querySelector<HTMLInputElement>("[data-np-menu-column][value=title-attribute]")!;
      title.checked = false;
      title.dispatchEvent(new Event("change", { bubbles: true }));
      expect(form.dataset["npMenuHidden"]!.split(" ").sort()).toEqual(["css-classes", "description", "link-target", "title-attribute"]);

      expect(fetchMock).toHaveBeenCalledTimes(2);
      const [url, init] = fetchMock.mock.calls[1] as unknown as [string, RequestInit];
      expect(url).toBe("/admin/_actions/screen-options");
      const body = init.body as FormData;
      expect(body.get("list")).toBe("menus");
      expect(body.get("ajax")).toBe("1");
      expect(body.getAll("columns")).toEqual(columns);
      expect(body.getAll("show")).toEqual(["xfn"]);
      expect(body.get("__RequestVerificationToken")).toBe("tok");
      await Promise.resolve();
      await Promise.resolve();
      // 同一句连说两次时 speak 会补一个不换行空格（让读屏再念一遍）
      expect(document.getElementById("np-a11y-speak-polite")?.textContent?.trim()).toBe("屏幕选项已更新。");
    } finally {
      vi.unstubAllGlobals();
    }
  });
});

describe("管理位置（initManageLocations）", () => {
  it("下拉选回原来挂着的菜单才显示「编辑」链接", () => {
    document.body.innerHTML = `
      <form data-np-menu-locations>
        <select id="locations-primary" name="assign.primary" data-np-menu-assign>
          <option value="0">— 选择菜单 —</option>
          <option value="1" selected data-np-orig="true">主导航</option>
          <option value="2">页脚</option>
        </select>
        <span data-np-menu-assign-edit="locations-primary"><a href="/admin/menus?menu=1">编辑</a></span>
      </form>`;
    menus.init();
    const select = document.querySelector<HTMLSelectElement>("#locations-primary")!;
    const edit = document.querySelector<HTMLElement>("[data-np-menu-assign-edit]")!;
    expect(edit.hidden).toBe(false);
    select.value = "2";
    select.dispatchEvent(new Event("change", { bubbles: true }));
    expect(edit.hidden).toBe(true);
    select.value = "0";
    select.dispatchEvent(new Event("change", { bubbles: true }));
    expect(edit.hidden).toBe(true);
    select.value = "1";
    select.dispatchEvent(new Event("change", { bubbles: true }));
    expect(edit.hidden).toBe(false);
  });
});

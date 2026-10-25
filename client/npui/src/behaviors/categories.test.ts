import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const { HIGHLIGHT_MS, QUICK_ADD_PATH, apply, init } = await import("./categories");

// 同服务端渲染的分类目录框（ContentEdit.razor）：两个标签页、勾选列表（勾选的在最上面、子项嵌在 ul 里）、快速添加
function render(): HTMLElement {
  document.body.innerHTML = `
    <form id="post"><input type="hidden" name="__RequestVerificationToken" value="tok" />
      <div class="pg-tax" id="taxonomy-category" data-np-tax="category">
        <ul class="pg-tax__tabs" role="tablist">
          <li class="is-current"><a href="#category-all" role="tab" aria-selected="true" aria-controls="category-all" data-np-tax-tab>所有分类</a></li>
          <li><a href="#category-pop" role="tab" aria-controls="category-pop" tabindex="-1" data-np-tax-tab>最多使用</a></li>
        </ul>
        <div id="category-pop" class="pg-tax__panel" hidden>
          <ul data-np-tax-popular><li><label class="np-check"><input type="checkbox" value="1" /> 未分类</label></li></ul>
        </div>
        <div id="category-all" class="pg-tax__panel">
          <ul class="pg-tax__checklist" data-np-tax-list>
            <li data-np-term="3"><label class="np-check"><input type="checkbox" name="terms.category" value="3" checked /> 随笔</label></li>
            <li data-np-term="1"><label class="np-check"><input type="checkbox" name="terms.category" value="1" /> 未分类</label></li>
            <li data-np-term="2"><label class="np-check"><input type="checkbox" name="terms.category" value="2" /> 装备</label></li>
          </ul>
        </div>
        <div class="pg-tax__adder">
          <a href="#category-add" role="button" aria-expanded="false" aria-controls="category-add" data-np-tax-toggle>+ 添加分类</a>
          <p id="category-add" hidden>
            <input type="text" id="newcategory" data-np-tax-name />
            <select id="newcategory-parent" data-np-tax-parent><option value="">— 父级分类 —</option><option value="1">未分类</option><option value="2">装备</option></select>
            <button type="button" data-np-tax-add>添加分类</button>
            <span data-np-tax-response></span>
          </p>
        </div>
      </div>
    </form>`;
  return document.querySelector<HTMLElement>("[data-np-tax]")!;
}

function click(el: Element): void {
  el.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 }));
}

function names(list: Element): string[] {
  return Array.from(list.querySelectorAll(":scope > li > label"), (label) => label.textContent?.trim() ?? "");
}

describe("分类目录框", () => {
  beforeEach(() => {
    localStorage.clear();
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it("标签页切换并记住「最多使用」", () => {
    const box = render();
    init();
    const [all, pop] = Array.from(box.querySelectorAll<HTMLAnchorElement>("[data-np-tax-tab]"));
    click(pop!);
    expect(document.getElementById("category-pop")!.hidden).toBe(false);
    expect(document.getElementById("category-all")!.hidden).toBe(true);
    expect(pop!.getAttribute("aria-selected")).toBe("true");
    expect(pop!.hasAttribute("tabindex")).toBe(false);
    expect(all!.getAttribute("tabindex")).toBe("-1");
    expect(pop!.parentElement!.classList.contains("is-current")).toBe(true);
    expect(localStorage.getItem("np-tax-tab:category")).toBe("pop");

    // 换页后重新渲染：停在「最多使用」
    const again = render();
    init();
    expect(document.getElementById("category-pop")!.hidden).toBe(false);
    click(again.querySelector("[aria-controls='category-all']")!);
    expect(localStorage.getItem("np-tax-tab:category")).toBe("");
  });

  it("两个列表里同一分类一起勾", () => {
    const box = render();
    init();
    const popular = box.querySelector<HTMLInputElement>("[data-np-tax-popular] input")!;
    popular.checked = true;
    popular.dispatchEvent(new Event("change", { bubbles: true }));
    expect(box.querySelector<HTMLInputElement>("[data-np-tax-list] input[value='1']")!.checked).toBe(true);
  });

  it("「+ 添加分类」展开收起、切回所有分类、焦点给名称框", () => {
    const box = render();
    init();
    click(box.querySelector("[aria-controls='category-pop']")!);
    const toggle = box.querySelector<HTMLAnchorElement>("[data-np-tax-toggle]")!;
    click(toggle);
    expect(document.getElementById("category-add")!.hidden).toBe(false);
    expect(toggle.getAttribute("aria-expanded")).toBe("true");
    expect(document.getElementById("category-all")!.hidden).toBe(false);
    expect(document.activeElement?.id).toBe("newcategory");
    click(toggle);
    expect(document.getElementById("category-add")!.hidden).toBe(true);
  });

  it("新顶层分类勾上放到最上面，高亮 400ms，父级下拉刷新", () => {
    vi.useFakeTimers();
    const box = render();
    init();
    const input = box.querySelector<HTMLInputElement>("[data-np-tax-name]")!;
    input.value = "炉具";
    let edited = 0;
    box.addEventListener("input", () => edited++);
    apply(box, {
      trees: [{ rootId: 9, terms: [{ id: 9, name: "炉具", parentId: null }] }],
      added: [9],
      parents: [
        { id: 1, label: "未分类", depth: 0 },
        { id: 9, label: "炉具", depth: 0 },
        { id: 2, label: "装备", depth: 0 },
      ],
    });
    const list = box.querySelector("[data-np-tax-list]")!;
    expect(names(list)).toEqual(["炉具", "随笔", "未分类", "装备"]);
    const added = list.querySelector<HTMLLIElement>("li[data-np-term='9']")!;
    expect(added.querySelector<HTMLInputElement>("input")!.checked).toBe(true);
    expect(added.querySelector<HTMLInputElement>("input")!.name).toBe("terms.category");
    expect(added.classList.contains("is-added")).toBe(true);
    vi.advanceTimersByTime(HIGHLIGHT_MS);
    expect(added.classList.contains("is-added")).toBe(false);
    expect(input.value).toBe("");
    const select = box.querySelector<HTMLSelectElement>("[data-np-tax-parent]")!;
    expect(Array.from(select.options, (o) => o.textContent)).toEqual(["— 父级分类 —", "未分类", "炉具", "装备"]);
    expect(select.selectedIndex).toBe(0);
    expect(edited).toBe(1);
  });

  it("子分类：最上层祖先整棵换掉挪到最上面，原来勾着的照样勾着", () => {
    const box = render();
    init();
    box.querySelector<HTMLInputElement>("[data-np-tax-list] input[value='2']")!.checked = true;
    apply(box, {
      trees: [
        {
          rootId: 2,
          terms: [
            { id: 2, name: "装备", parentId: null },
            { id: 10, name: "帐篷", parentId: 2 },
          ],
        },
      ],
      added: [10],
      parents: [],
    });
    const list = box.querySelector("[data-np-tax-list]")!;
    expect(names(list)).toEqual(["装备", "随笔", "未分类"]);
    expect(list.querySelectorAll("li[data-np-term='2']").length).toBe(1);
    const gear = list.querySelector<HTMLLIElement>(":scope > li[data-np-term='2']")!;
    expect(gear.querySelector<HTMLInputElement>(":scope > label > input")!.checked).toBe(true);
    const child = gear.querySelector<HTMLLIElement>(":scope > ul.pg-tax__children > li[data-np-term='10']")!;
    expect(child.querySelector<HTMLInputElement>("input")!.checked).toBe(true);
    expect(gear.classList.contains("is-added")).toBe(true);
  });

  it("没建成：写原因，列表不动", () => {
    const box = render();
    init();
    apply(box, { trees: [], added: [], parents: [], error: "父项目中已存在同名项目。" });
    expect(box.querySelector("[data-np-tax-response]")!.textContent).toBe("父项目中已存在同名项目。");
    expect(names(box.querySelector("[data-np-tax-list]")!)).toEqual(["随笔", "未分类", "装备"]);
  });

  it("「添加分类」带防伪令牌 POST 到快速添加端点；名称空不提交；名称框回车也是添加", async () => {
    const box = render();
    init();
    const fetch = vi.fn(async () => new Response(JSON.stringify({ trees: [{ rootId: 11, terms: [{ id: 11, name: "睡袋", parentId: null }] }], added: [11], parents: [] }), { status: 200 }));
    vi.stubGlobal("fetch", fetch);

    click(box.querySelector("[data-np-tax-add]")!);
    expect(fetch).not.toHaveBeenCalled();

    const input = box.querySelector<HTMLInputElement>("[data-np-tax-name]")!;
    input.value = " 睡袋 ";
    box.querySelector<HTMLSelectElement>("[data-np-tax-parent]")!.value = "2";
    const enter = new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true });
    input.dispatchEvent(enter);
    expect(enter.defaultPrevented).toBe(true);
    await vi.waitFor(() => expect(box.querySelector("li[data-np-term='11']")).not.toBeNull());

    expect(fetch).toHaveBeenCalledTimes(1);
    const [url, options] = fetch.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toBe(QUICK_ADD_PATH);
    const body = options.body as FormData;
    expect(body.get("taxonomy")).toBe("category");
    expect(body.get("name")).toBe("睡袋");
    expect(body.get("parentId")).toBe("2");
    expect(body.get("__RequestVerificationToken")).toBe("tok");
    expect(box.querySelector<HTMLButtonElement>("[data-np-tax-add]")!.disabled).toBe(false);
  });
});

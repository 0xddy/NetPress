import { afterEach, beforeAll, describe, expect, it, vi } from "vitest";

import * as columns from "./columns";
import * as inlineEdit from "./inline-edit";
import * as lists from "./lists";

// 内容列表（WordPress edit.php）的几样交互：Shift 连选、显示选项关列、快速编辑、批量编辑、结果提示后的地址清理。

const ROW = (id: number, title: string, data: object) => `
<tr data-np-row="${id}" id="post-${id}">
  <th class="np-col-check"><input type="checkbox" name="ids" value="${id}" form="np-actions"></th>
  <td><strong><a class="np-cell-title">${title}</a></strong>
    <button type="button" data-np-row-toggle aria-expanded="false"><span>详情</span></button>
    <div hidden data-np-inline='${JSON.stringify(data)}'></div>
    <div class="np-row-actions"><span><button type="button" data-np-quick-edit aria-expanded="false">快速编辑</button></span></div>
  </td>
  <td data-np-col="author">admin</td>
</tr>`;

const PAGE = `
<form id="np-actions" method="post" action="/admin/_actions/content"><input type="hidden" name="type" value="post"></form>
<form id="np-inline-form" method="post" action="/admin/_actions/content-inline" data-np-inline-form>
  <input type="hidden" name="__RequestVerificationToken" value="tok"><input type="hidden" name="type" value="post">
</form>
<form class="np-screen-meta__form" method="post" action="/admin/_actions/screen-options">
  <input type="hidden" name="__RequestVerificationToken" value="tok">
  <input type="checkbox" name="show" value="author" checked data-np-col-toggle="content.post">
  <input type="number" name="perPage" value="20">
</form>
<select id="np-bulk-action" name="action" form="np-actions"><option value=""></option><option value="edit">批量编辑</option></select>
<button type="submit" id="np-bulk-apply" form="np-actions" data-np-bulk-apply>应用</button>
<template data-np-inline-template><tr data-np-inline-row><td colspan="3" data-np-colspan>
  <input name="title" form="np-inline-form" data-np-inline-field="title">
  <input name="slug" form="np-inline-form" data-np-inline-field="slug">
  <input name="aa" data-np-inline-field="aa" form="np-inline-form"><select name="mm" data-np-inline-field="mm" form="np-inline-form"><option value="09">9</option><option value="10">10</option></select>
  <input name="jj" data-np-inline-field="jj" form="np-inline-form"><input name="hh" data-np-inline-field="hh" form="np-inline-form"><input name="mn" data-np-inline-field="mn" form="np-inline-form">
  <input type="hidden" name="origDate" form="np-inline-form" data-np-inline-orig-date>
  <input type="hidden" name="commentsPresent" value="1" form="np-inline-form"><input type="checkbox" name="commentsOpen" value="open" form="np-inline-form" data-np-inline-comments>
  <input type="text" name="password" form="np-inline-form" data-np-inline-field="password">
  <input type="checkbox" name="keepPrivate" value="private" form="np-inline-form" data-np-inline-private>
  <input type="hidden" name="stickyPresent" value="1" form="np-inline-form"><input type="checkbox" name="sticky" value="sticky" form="np-inline-form" data-np-inline-sticky>
  <select name="template" form="np-inline-form" data-np-inline-field="template"><option value="default">默认模板</option><option value="page-no-title">无标题页面</option></select>
  <select name="status" form="np-inline-form" data-np-inline-status><option value="publish">已发布</option><option value="future">已计划</option><option value="pending">等待复审</option><option value="draft">草稿</option></select>
  <ul data-np-inline-terms="category"><li><input type="checkbox" name="terms.category" value="5" form="np-inline-form"></li><li><input type="checkbox" name="terms.category" value="6" form="np-inline-form"></li></ul>
  <textarea name="terms.tag.names" form="np-inline-form" data-np-inline-tags="tag"></textarea>
  <button type="button" data-np-inline-save>更新</button><button type="button" data-np-inline-cancel>取消</button>
  <span data-np-inline-spinner hidden></span><div data-np-inline-error hidden><span data-np-inline-error-text></span></div>
</td></tr></template>
<template data-np-bulk-template><tr data-np-bulk-row><td colspan="3" data-np-colspan><div data-np-bulk-wrap>
  <div data-np-bulk-titles></div>
  <ul data-np-bulk-terms="category"><li><label><input type="checkbox" name="terms.category" value="5" form="np-actions">水果</label></li><li><label><input type="checkbox" name="terms.category" value="6" form="np-actions">蔬菜</label></li></ul>
  <button type="button" data-np-inline-cancel>取消</button>
</div></td></tr></template>
<table data-np-list-table>
  <thead><tr><td><input type="checkbox" id="all-top" data-np-check-all="np-actions"></td><th>标题</th><th data-np-col="author">作者</th></tr></thead>
  <tbody>
    ${ROW(1, "苹果", { title: "苹果", slug: "apple", status: "published", aa: "2026", mm: "10", jj: "01", hh: "09", mn: "30", password: "秋天", sticky: true, commentsOpen: true, template: "page-no-title", version: 3, terms: { category: ["5"], tag: "红色、甜" } })}
    ${ROW(2, "香蕉", { title: "香蕉", slug: "banana", status: "draft", aa: "2026", mm: "09", jj: "02", hh: "08", mn: "00", template: "legacy-page", version: 1, terms: { category: ["5", "6"] } })}
    ${ROW(3, "橙子", { title: "橙子", slug: "orange", status: "private", aa: "2026", mm: "09", jj: "03", hh: "08", mn: "00", password: "", sticky: false, commentsOpen: false, version: 1, terms: {} })}
    ${ROW(4, "葡萄", { title: "葡萄", slug: "grape", status: "pending", aa: "2026", mm: "09", jj: "04", hh: "08", mn: "00", version: 1, terms: {} })}
  </tbody>
  <tfoot><tr><td><input type="checkbox" id="all-bottom" data-np-check-all="np-actions"></td><th>标题</th><th data-np-col="author">作者</th></tr></tfoot>
</table>`;

beforeAll(() => {
  lists.init();
  columns.init();
  inlineEdit.init();
});

afterEach(() => {
  vi.restoreAllMocks();
  document.body.innerHTML = "";
});

function mount(): void {
  document.body.innerHTML = PAGE;
}

const boxes = () => [...document.querySelectorAll<HTMLInputElement>("tr[data-np-row] input[name=ids]")];
const states = () => boxes().map((b) => (b.checked ? 1 : 0)).join("");
const click = (el: Element, init: MouseEventInit = {}) => el.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, ...init }));

describe("Shift 连选（common.js）", () => {
  it("往下连选含上次那个，往上不含；全选框 Shift 是逐行反选，上下两个全选框同步", () => {
    mount();
    // 合成的 click 照样会切换复选框（激活行为）并派发 change
    click(boxes()[0]!);
    click(boxes()[3]!, { shiftKey: true });
    expect(states()).toBe("1111");
    click(boxes()[1]!, { shiftKey: true });
    expect(states()).toBe("1001");
    const top = document.getElementById("all-top") as HTMLInputElement;
    click(top, { shiftKey: true });
    expect(states()).toBe("0110");
    expect(top.checked).toBe(false);
    click(top);
    expect(states()).toBe("1111");
    expect((document.getElementById("all-bottom") as HTMLInputElement).checked).toBe(true);
  });
});

describe("显示选项关列（common.js columns）", () => {
  it("当场藏起表头与单元格，跨整行的 colspan 跟着减，并 POST 保存", () => {
    mount();
    const fetchSpy = vi.spyOn(globalThis, "fetch").mockResolvedValue(new Response(null, { status: 204 }));
    const box = document.querySelector<HTMLInputElement>("[data-np-col-toggle]")!;
    box.checked = false;
    box.dispatchEvent(new Event("change", { bubbles: true }));
    expect([...document.querySelectorAll<HTMLElement>("[data-np-col=author]")].every((c) => c.hidden)).toBe(true);
    const template = document.querySelector<HTMLTemplateElement>("template[data-np-inline-template]")!;
    expect(template.content.querySelector<HTMLTableCellElement>("td[data-np-colspan]")!.colSpan).toBe(2);
    expect(fetchSpy).toHaveBeenCalledTimes(1);
    const body = fetchSpy.mock.calls[0]![1]!.body as FormData;
    expect(body.get("list")).toBe("content.post");
    expect(body.getAll("columns")).toEqual(["author"]);
    expect(body.getAll("show")).toEqual([]);
    expect(body.get("perPage")).toBe("20");
  });
});

describe("快速编辑（inline-edit-post.js）", () => {
  it("打开：行藏起来、插一行空的与编辑行，按这一行的值填好、去掉不该有的状态，焦点给标题", () => {
    mount();
    click(document.querySelector("tr[data-np-row='1'] [data-np-quick-edit]")!);
    const row = document.querySelector<HTMLTableRowElement>("tr[data-np-row='1']")!;
    expect(row.hidden).toBe(true);
    expect(row.nextElementSibling!.hasAttribute("data-np-inline-spacer")).toBe(true);
    const edit = document.querySelector<HTMLTableRowElement>("tr[data-np-inline-row]")!;
    expect(row.nextElementSibling!.nextElementSibling).toBe(edit);
    expect(edit.querySelector<HTMLTableCellElement>("td")!.colSpan).toBe(3);
    expect(edit.querySelector<HTMLInputElement>("[data-np-inline-field=title]")!.value).toBe("苹果");
    expect(edit.querySelector<HTMLInputElement>("[data-np-inline-orig-date]")!.value).toBe("2026-10-01T09:30");
    expect(edit.querySelector<HTMLTextAreaElement>("[data-np-inline-tags]")!.value).toBe("红色、甜");
    expect([...edit.querySelectorAll<HTMLInputElement>("[data-np-inline-terms] input")].map((b) => b.checked)).toEqual([true, false]);
    const status = edit.querySelector<HTMLSelectElement>("[data-np-inline-status]")!;
    expect([...status.options].map((o) => o.value)).toEqual(["publish", "pending", "draft"]);
    expect(status.value).toBe("publish");
    expect(document.activeElement).toBe(edit.querySelector("[data-np-inline-field=title]"));
  });

  it("模板：清单里的直接选中；换过主题的未知值补一项（文字就用那个值）；没有模板选「默认模板」", () => {
    mount();
    click(document.querySelector("tr[data-np-row='1'] [data-np-quick-edit]")!);
    const known = document.querySelector<HTMLSelectElement>("[data-np-inline-field=template]")!;
    expect([...known.options].map((o) => o.value)).toEqual(["default", "page-no-title"]);
    expect(known.value).toBe("page-no-title");

    click(document.querySelector("tr[data-np-row='2'] [data-np-quick-edit]")!);
    const unknown = document.querySelector<HTMLSelectElement>("[data-np-inline-field=template]")!;
    expect([...unknown.options].map((o) => o.value)).toEqual(["legacy-page", "default", "page-no-title"]);
    expect(unknown.options[0]!.text).toBe("legacy-page");
    expect(unknown.value).toBe("legacy-page");

    click(document.querySelector("tr[data-np-row='3'] [data-np-quick-edit]")!);
    expect(document.querySelector<HTMLSelectElement>("[data-np-inline-field=template]")!.value).toBe("default");
  });

  it("密码、置顶与允许评论：按这一行的值填好；勾「私密」就清空并禁用密码框", () => {
    mount();
    click(document.querySelector("tr[data-np-row='1'] [data-np-quick-edit]")!);
    const password = document.querySelector<HTMLInputElement>("[data-np-inline-field=password]")!;
    const privateBox = document.querySelector<HTMLInputElement>("[data-np-inline-private]")!;
    expect(password.value).toBe("秋天");
    expect(password.disabled).toBe(false);
    expect(document.querySelector<HTMLInputElement>("[data-np-inline-sticky]")!.checked).toBe(true);
    expect(document.querySelector<HTMLInputElement>("[data-np-inline-comments]")!.checked).toBe(true);

    privateBox.checked = true;
    privateBox.dispatchEvent(new Event("change", { bubbles: true }));
    expect(password.value).toBe("");
    expect(password.disabled).toBe(true);
    privateBox.checked = false;
    privateBox.dispatchEvent(new Event("change", { bubbles: true }));
    expect(password.disabled).toBe(false);
  });

  it("私密的勾上「私密」、密码框清空禁用；Esc 收起，行回来、焦点回「快速编辑」", () => {
    mount();
    click(document.querySelector("tr[data-np-row='3'] [data-np-quick-edit]")!);
    expect(document.querySelector<HTMLInputElement>("[data-np-inline-private]")!.checked).toBe(true);
    expect(document.querySelector<HTMLInputElement>("[data-np-inline-field=password]")!.disabled).toBe(true);
    expect(document.querySelector<HTMLInputElement>("[data-np-inline-comments]")!.checked).toBe(false);
    const title = document.querySelector<HTMLInputElement>("[data-np-inline-field=title]")!;
    title.dispatchEvent(new KeyboardEvent("keyup", { key: "Escape", bubbles: true }));
    expect(document.querySelector("tr[data-np-inline-row]")).toBeNull();
    expect(document.querySelector("[data-np-inline-spacer]")).toBeNull();
    expect(document.querySelector<HTMLTableRowElement>("tr[data-np-row='3']")!.hidden).toBe(false);
    expect(document.activeElement).toBe(document.querySelector("tr[data-np-row='3'] [data-np-quick-edit]"));
  });

  it("回车保存：POST 快速编辑表单（带 id、version），回来的新行换掉旧行；出错就显示在编辑行里", async () => {
    mount();
    const fetchSpy = vi
      .spyOn(globalThis, "fetch")
      .mockResolvedValueOnce(new Response(JSON.stringify({ row: ROW(1, "苹果（改）", { version: 4 }) })))
      .mockResolvedValueOnce(new Response(JSON.stringify({ error: "别人改过这一项" })));
    click(document.querySelector("#post-1 [data-np-row-toggle] span")!);
    expect(document.querySelector("#post-1 [data-np-row-toggle]")!.getAttribute("aria-expanded")).toBe("true");
    expect(document.querySelector("#post-2 [data-np-row-toggle]")!.getAttribute("aria-expanded")).toBe("false");
    click(document.querySelector("tr[data-np-row='1'] [data-np-quick-edit]")!);
    const title = document.querySelector<HTMLInputElement>("[data-np-inline-field=title]")!;
    title.value = "苹果（改）";
    title.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true }));
    await vi.waitFor(() => expect(document.querySelector("tr[data-np-inline-row]")).toBeNull());
    const body = fetchSpy.mock.calls[0]![1]!.body as FormData;
    expect(body.get("id")).toBe("1");
    expect(body.get("version")).toBe("3");
    expect(body.get("title")).toBe("苹果（改）");
    expect(body.get("__RequestVerificationToken")).toBe("tok");
    expect(document.querySelectorAll("tr[data-np-row='1']").length).toBe(1);
    expect(document.querySelector("tr[data-np-row='1'] .np-cell-title")!.textContent).toBe("苹果（改）");
    const toggle = document.querySelector("#post-1 [data-np-row-toggle]")!;
    expect(toggle.getAttribute("aria-expanded")).toBe("true");
    click(toggle);
    expect(toggle.getAttribute("aria-expanded")).toBe("false");
    expect(document.querySelector("[data-np-inline-spacer]")).toBeNull();

    click(document.querySelector("tr[data-np-row='2'] [data-np-quick-edit]")!);
    click(document.querySelector("[data-np-inline-save]")!);
    await vi.waitFor(() => expect(document.querySelector<HTMLElement>("[data-np-inline-error]")!.hidden).toBe(false));
    expect(document.querySelector("[data-np-inline-error-text]")!.textContent).toBe("别人改过这一项");
  });
});

describe("批量编辑", () => {
  it("选「批量编辑」点「应用」不提交：顶上展开、列出标题、分类按选中各行勾上或半选；移除一个取消那一行的勾选；Esc 收起焦点回「应用」", () => {
    mount();
    boxes()[0]!.checked = true;
    boxes()[1]!.checked = true;
    document.querySelector<HTMLSelectElement>("#np-bulk-action")!.value = "edit";
    const apply = document.getElementById("np-bulk-apply")!;
    const event = new MouseEvent("click", { bubbles: true, cancelable: true });
    apply.dispatchEvent(event);
    expect(event.defaultPrevented).toBe(true);
    const bulk = document.querySelector<HTMLTableRowElement>("tr[data-np-bulk-row]")!;
    expect(bulk.previousElementSibling!.hasAttribute("data-np-inline-spacer")).toBe(true);
    expect(bulk.parentElement!.firstElementChild!.hasAttribute("data-np-inline-spacer")).toBe(true);
    expect([...bulk.querySelectorAll(".pg-inline__ntdel-title")].map((e) => e.textContent)).toEqual(["苹果", "香蕉"]);
    const cats = [...bulk.querySelectorAll<HTMLInputElement>("[data-np-bulk-terms] input[type=checkbox]")];
    expect(cats[0]!.checked).toBe(true);
    expect(cats[1]!.indeterminate).toBe(true);
    expect(bulk.querySelector<HTMLInputElement>("input[name='terms.category.indeterminate']")!.value).toBe("6");
    // 点过半选的那个：不再算「各自保留」
    cats[1]!.dispatchEvent(new Event("change", { bubbles: true }));
    expect(bulk.querySelector("input[name='terms.category.indeterminate']")).toBeNull();

    click(bulk.querySelector("[data-np-bulk-remove='1']")!);
    expect(boxes()[0]!.checked).toBe(false);
    expect([...bulk.querySelectorAll(".pg-inline__ntdel-title")].map((e) => e.textContent)).toEqual(["香蕉"]);
    expect(document.activeElement).toBe(bulk.querySelector("[data-np-bulk-remove='2']"));

    bulk.dispatchEvent(new KeyboardEvent("keyup", { key: "Escape", bubbles: true }));
    expect(document.querySelector("tr[data-np-bulk-row]")).toBeNull();
    expect(document.activeElement).toBe(apply);
  });
});

describe("结果提示后的地址清理", () => {
  it("[data-np-clean-url] 出现时把地址栏换成去掉结果参数的地址", () => {
    history.replaceState(null, "", "/admin/content/post?trashed=1&ids=5");
    document.body.innerHTML = `<div data-np-clean-url="/admin/content/post"></div>`;
    inlineEdit.init();
    expect(location.pathname + location.search).toBe("/admin/content/post");
  });
});

import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { runInNewContext } from "node:vm";
import { __ } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { CORE_BLOCKS } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { BlockTools } from "../toolbar/BlockTools";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";
import { quoteInlineView } from "./quote-inline";

it("搜索整场景：字段编辑、布局、宽度、取消撤销与未知属性往返", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const canvas = createCanvas(mount, { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [
    { id: "search", type: "core/search", attrs: { className: "custom has-text-color", marginTop: "20", future: { kept: true }, query: { post_type: "page" }, border: { width: "2px", color: "#123456", style: "solid" }, borderRadius: { all: "12px" }, customTextColor: "#654321", textDecoration: "underline" } },
    { id: "empty", type: "core/search", attrs: { label: "", buttonText: "", buttonPosition: "future", tagName: "future", widthUnit: "em" } },
    { id: "other", type: "core/paragraph", attrs: { content: "Other" } },
  ] } });
  const store = createStore(canvas, { apiBase: "/api/search", csrf: { header: "X", token: "t" }, locale: "zh-CN", user: { id: 0, name: "", capabilities: [] }, page: { url: "/", title: "编辑", pluginId: "core" } });
  const view = canvas.view, dispatch = view.props.dispatchTransaction!;
  view.setProps({ dispatchTransaction(tr) { dispatch.call(view, tr); store.notify(tr); } });
  const flush = async () => { await act(() => new Promise(resolve => setTimeout(resolve, 0))); };
  const found = (id = "search") => findById(view.state.doc, id)!;
  const root = (id = "search") => view.nodeDOM(found(id).pos) as HTMLElement;
  const select = async (id = "search") => {
    await act(() => {
      view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)));
      render(<BlockPanel store={store} variant="sidebar" announce={() => {}} />, sidebar);
      render(<BlockTools store={store} container={mount} fixed announce={() => {}} />, toolbar);
    }); await flush();
  };
  const click = async (element: HTMLElement | undefined | null) => { expect(element).toBeTruthy(); await act(() => element!.click()); await flush(); };
  const input = async (element: HTMLInputElement | HTMLSelectElement, value: string) => {
    await act(() => { element.value = value; element.dispatchEvent(new Event(element.tagName === "SELECT" ? "change" : "input", { bubbles: true })); }); await flush();
  };
  const set = async (patch: Record<string, unknown>) => { await act(() => { const tr = view.state.tr; for (const [key, value] of Object.entries(patch)) tr.setNodeAttribute(found().pos, key, value); view.dispatch(tr); }); await flush(); };
  const pointer = (target: EventTarget, type: string, x: number) => {
    const event = new MouseEvent(type, { bubbles: true, cancelable: true, button: 0, clientX: x });
    Object.defineProperties(event, { pointerId: { value: 12 }, pointerType: { value: "touch" } }); target.dispatchEvent(event);
  };
  try {
    const definition = CORE_BLOCKS.find(item => item.name === "core/search")!;
    expect(definition.attributes.label?.default).toBeUndefined();
    expect(definition.attributes.query?.default).toEqual({});
    expect(definition.attributes.textAlign).toBeUndefined();
    await select();
    expect(root().querySelector("label")?.textContent).toBe("");
    expect(root().querySelector("label")?.getAttribute("data-placeholder")).toBe(__("SearchBlock.AddLabel"));
    expect(root().classList.contains("has-margin-top-20")).toBe(true);
    expect(root().querySelector("input")!.classList.contains("has-margin-top-20")).toBe(false);
    expect(root("empty").querySelector("label")?.textContent).toBe("");
    expect(sidebar.querySelectorAll('[role="tab"]')).toHaveLength(2);
    for (const element of [root().querySelector("label")!, root().querySelector("button span")!]) {
      const editor = quoteInlineView(element)!;
      expect(editor.state.schema.marks.link).toBeUndefined();
      expect(editor.state.schema.nodes.inline_math).toBeUndefined();
      expect(editor.state.schema.nodes.footnote).toBeUndefined();
      await act(() => editor.dispatch(editor.state.tr.insertText("Edited ")));
    }
    expect(found().node.attrs.label).toContain("Edited"); expect(found().node.attrs.buttonText).toContain("Edited");
    await input(root().querySelector("input")!, "Find pages");
    expect(found().node.attrs.placeholder).toBe("Find pages");
    expect(root().querySelector<HTMLInputElement>("input")!.value).toBe("Find pages");
    expect(root().dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }))).toBe(false);
    await click(sidebar.querySelector<HTMLElement>('[id$="-showLabel"]'));
    expect(root().querySelector("label")?.classList.contains("np-sr")).toBe(true);
    expect(root().querySelector("label")?.getAttribute("for")).toBe(root().querySelector("input")?.id);
    const position = () => sidebar.querySelector<HTMLSelectElement>('[id$="-buttonPosition"]')!;
    await input(position(), "button-inside");
    expect(root().querySelector<HTMLElement>(".wp-block-search__inside-wrapper")!.style.borderTopWidth).toBe("2px");
    expect(root().querySelector<HTMLElement>(".wp-block-search__inside-wrapper")!.style.borderRadius).toMatch(/^calc\((?:12px \+ 4px|16px)\)$/);
    expect(root().querySelector<HTMLInputElement>("input")!.style.borderTopWidth).toBe("");
    expect(root().style.color).toBe(""); expect(root().classList.contains("has-text-color")).toBe(true);
    expect(root().querySelector<HTMLInputElement>("input")!.style.textDecoration).toBe("");
    await click(sidebar.querySelector<HTMLElement>('[id$="-buttonUseIcon"]'));
    expect(root().classList.contains("wp-block-search__icon-button")).toBe(true);
    expect(root().querySelector("svg")?.getAttribute("viewBox")).toBe("0 0 24 24");
    await input(position(), "no-button");
    expect(root().querySelector<HTMLButtonElement>(".wp-block-search__button")!.hidden).toBe(true);
    expect(sidebar.querySelector<HTMLElement>('[id$="-buttonUseIcon"]')).toBeNull();
    expect(root().querySelector<HTMLInputElement>("input")!.style.color).toBe("rgb(101, 67, 33)");
    await input(position(), "button-only"); await select("other");
    expect(root().querySelector<HTMLInputElement>("input")!.hidden).toBe(true);
    await select();
    expect(root().querySelector<HTMLInputElement>("input")!.hidden).toBe(false);
    expect(root().querySelector<HTMLButtonElement>(".npe-search-resize")!.hidden).toBe(true);
    await input(position(), "button-outside");
    const width = () => sidebar.querySelector<HTMLInputElement>('[id$="-width"]')!;
    const unit = () => sidebar.querySelector<HTMLSelectElement>('select[aria-label="' + __("SearchBlock.Width") + '"]')!;
    await input(unit(), "%"); expect(found().node.attrs).toMatchObject({ width: 50, widthUnit: "%" });
    await input(width(), "150"); expect(found().node.attrs.width).toBe(100);
    await input(width(), "-1"); expect(found().node.attrs.width).toBe(0);
    await input(unit(), "px"); expect(found().node.attrs.width).toBe(350);
    await input(width(), "10"); expect(found().node.attrs.width).toBe(220);
    await input(width(), ""); expect(found().node.attrs.width).toBeNull();
    await click(Array.from(sidebar.querySelectorAll("button")).find(button => button.textContent === "75%"));
    expect(found().node.attrs).toMatchObject({ width: 75, widthUnit: "%" });
    await set({ width: 350, widthUnit: "px" });
    const inner = () => root().querySelector<HTMLElement>(".wp-block-search__inside-wrapper")!;
    const handle = () => root().querySelector<HTMLElement>(".npe-search-resize")!;
    await act(() => { pointer(handle(), "pointerdown", 100); pointer(window, "pointermove", 140); });
    expect(found().node.attrs.width).toBe(350); expect(inner().style.width).toBe("390px");
    await act(() => pointer(window, "pointercancel", 140));
    expect(inner().style.width).toBe("350px");
    await act(() => { pointer(handle(), "pointerdown", 100); pointer(window, "pointermove", 150); pointer(window, "pointerup", 150); }); await flush();
    expect(found().node.attrs).toMatchObject({ width: 400, widthUnit: "px" });
    await act(() => { expect(undo(view.state, view.dispatch)).toBe(true); }); await flush();
    expect(found().node.attrs.width).toBe(350);
    root().style.direction = "rtl"; window.dispatchEvent(new Event("resize"));
    expect(handle().dataset.side).toBe("right");
    await set({ align: "right" });
    expect(handle().dataset.side).toBe("left");
    await act(() => { pointer(handle(), "pointerdown", 100); pointer(window, "pointermove", 130); window.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape" })); });
    expect(found().node.attrs.width).toBe(350);
    expect(toolbar.querySelector('[aria-label="' + __("SearchBlock.ButtonPosition") + '"]')).toBeNull();
    await select("empty");
    expect(sidebar.querySelector<HTMLSelectElement>('[id$="-buttonPosition"]')!.value).toBe("future");
    await select();
    await set({ customCss: "color:#112233;border-radius:7px", customTextColor: "#654321" });
    expect(root().style.color).toBe("rgb(17, 34, 51)");
    expect(root().style.borderRadius).toBe("7px");
    expect(root().classList.contains("has-custom-css")).toBe(true);
    expect(root().querySelector<HTMLElement>(".wp-block-search__button")!.style.color).toBe("rgb(101, 67, 33)");
    await click(sidebar.querySelector<HTMLButtonElement>(".npe-query__heading button"));
    await click(Array.from(document.querySelectorAll<HTMLElement>('[role="menuitem"]')).find(item => item.textContent?.includes(__("GallerySettings.ResetAll"))));
    expect(found().node.attrs).toMatchObject({ showLabel: true, buttonPosition: "button-outside", buttonUseIcon: false, width: null, widthUnit: null });
    await act(() => { expect(undo(view.state, view.dispatch)).toBe(true); }); await flush();
    expect(found().node.attrs).toMatchObject({ showLabel: false, buttonUseIcon: true, width: 350, widthUnit: "px" });
    const tree = canvas.getTree(); canvas.setTree(tree); await flush();
    expect(canvas.getTree().blocks[0]!.attrs).toMatchObject({ future: { kept: true }, query: { post_type: "page" }, placeholder: "Find pages" });
    expect(canvas.getTree().blocks[1]!.attrs).toMatchObject({ buttonPosition: "future", tagName: "future", widthUnit: "em", label: "", buttonText: "" });
    await select();
    await act(() => { pointer(handle(), "pointerdown", 100); pointer(window, "pointermove", 150); canvas.destroy(); pointer(window, "pointerup", 150); });
  } finally {
    render(null, sidebar); render(null, toolbar); if (!view.isDestroyed) canvas.destroy(); mount.remove(); sidebar.remove(); toolbar.remove();
  }
});

it("访客搜索脚本：同页表单独立展开、提交与收拢后恢复初始值", () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const shell = (tag: "form" | "search", id: string, value: string) => `<${tag} data-np-expandable-search class="np-block-search wp-block-search__searchfield-hidden" data-np-search-expand="展开搜索框" data-np-search-submit="提交搜索">${tag === "search" ? "<form>" : ""}<div><input id="${id}" class="wp-block-search__input" type="search" name="q" value="${value}" required aria-hidden="true" tabindex="-1"><input type="hidden" name="post_type" value="page"><button type="button" class="wp-block-search__button" aria-expanded="false" aria-controls="${id}">搜索</button></div>${tag === "search" ? "</form>" : ""}</${tag}>`;
  mount.innerHTML = shell("form", "visitor-search-one", "") + shell("search", "visitor-search-two", "server query") + '<button id="outside-search">外部</button>';
  const add = vi.spyOn(document, "addEventListener");
  const source = readFileSync(resolve(process.cwd(), "../../src/NetPress.Blocks/Core/search.js"), "utf8");
  const execute = () => runInNewContext(source, { document, Element });
  try {
    execute();
    const count = add.mock.calls.length;
    execute();
    expect(add.mock.calls).toHaveLength(count);
    const roots = Array.from(mount.querySelectorAll<HTMLElement>("[data-np-expandable-search]"));
    let submissions = 0;
    mount.addEventListener("submit", event => { event.preventDefault(); submissions++; });
    const input = (index: number) => roots[index]!.querySelector<HTMLInputElement>(".wp-block-search__input")!;
    const hidden = (index: number) => roots[index]!.querySelector<HTMLInputElement>('input[name="post_type"]')!;
    const button = (index: number) => roots[index]!.querySelector<HTMLButtonElement>("button")!;
    const click = (index: number) => { const event = new MouseEvent("click", { bubbles: true, cancelable: true }); button(index).dispatchEvent(event); return event; };
    expect(click(0).defaultPrevented).toBe(true);
    expect(document.activeElement).toBe(input(0));
    expect(button(0).type).toBe("submit");
    expect(button(0).getAttribute("aria-expanded")).toBe("true");
    expect(button(0).hasAttribute("aria-controls")).toBe(false);
    expect(input(0).tabIndex).toBe(0);
    expect(input(0).getAttribute("aria-hidden")).toBe("false");
    expect(button(1).type).toBe("button");
    expect(submissions).toBe(0);
    input(0).value = "keyword";
    expect(click(0).defaultPrevented).toBe(false);
    expect(submissions).toBe(1);
    input(1).value = "other draft";
    input(0).dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    expect(button(0).getAttribute("aria-expanded")).toBe("false");
    expect(document.activeElement).toBe(button(0));
    expect(button(0).getAttribute("aria-controls")).toBe(input(0).id);
    expect(input(0).value).toBe("");
    expect(input(1).value).toBe("other draft");
    expect(click(1).defaultPrevented).toBe(true);
    expect(document.activeElement).toBe(input(1));
    expect(button(1).getAttribute("aria-label")).toBe("提交搜索");
    button(1).focus();
    expect(button(1).getAttribute("aria-expanded")).toBe("true");
    expect(input(1).value).toBe("other draft");
    mount.querySelector<HTMLButtonElement>("#outside-search")!.focus();
    expect(button(1).type).toBe("button");
    expect(button(1).getAttribute("aria-label")).toBe("展开搜索框");
    expect(input(1).tabIndex).toBe(-1);
    expect(roots[1]!.classList.contains("wp-block-search__searchfield-hidden")).toBe(true);
    expect(hidden(0).value).toBe("page");
    expect(hidden(1).value).toBe("page");
    expect(input(1).value).toBe("server query");
    expect(click(1).defaultPrevented).toBe(true);
    expect(input(1).value).toBe("server query");
  } finally {
    for (const [type, listener, options] of add.mock.calls) document.removeEventListener(type, listener, options);
    add.mockRestore();
    delete document.documentElement.dataset.npSearchReady;
    mount.remove();
  }
});

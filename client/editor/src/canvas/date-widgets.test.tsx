import { __, createPreviewClient } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BlockPanel } from "../inspector/BlockPanel";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { createStore } from "../ui/store";
import { blockTarget, transformBlock, transformOptions } from "./blocks";
import { createCanvas } from "./create";

it("日期组件整场景：归档条件设置与重置、只读SSR、日历外层日期与单向转换", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  let noPosts = false;
  const requests: { block: { type: string; attrs?: Record<string, unknown> }; context: { contentType?: string; draft?: { publishedAt?: string } } }[] = [];
  const preview = createPreviewClient({ apiBase: "/api/date-widget-scene", csrf: { header: "X", token: "t" }, contentId: 7, contentType: "post",
    fetcher: vi.fn(async (_input, init) => {
      const body = JSON.parse(String(init?.body)); requests.push(body);
      return Response.json({ html: body.block.type === "core/archives"
        ? body.block.attrs?.displayAsDropdown ? '<div class="wp-block-archives-dropdown"><label class="wp-block-archives__label">Archives</label><select><option>2026</option></select></div>' : '<ul class="wp-block-archives"><li><a href="/2026/">2026</a></li></ul>'
        : noPosts ? `<div class="npe-date-widget-empty">${__("CalendarBlock.NoPosts")}</div>` : `<div class="wp-block-calendar"><table class="wp-calendar-table"><caption>${body.context.draft?.publishedAt ?? "saved"}</caption><tbody><tr><td><a href="/2026/11/">6</a></td></tr></tbody></table></div>` });
    }) });
  const host = { apiBase: "/api/date-widget-scene", csrf: { header: "X", token: "t" }, locale: "zh-CN", user: { id: 1, name: "作者", capabilities: [] }, page: { url: "/editor", title: "编辑", pluginId: "core" } };
  const canvas = createCanvas(mount, { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [
    { id: "archives", type: "core/archives" }, { id: "calendar", type: "core/calendar", attrs: { year: 2001, month: 2 } },
    { id: "limited", type: "core/quote", attrs: { allowedBlocks: ["core/archives"] }, children: [{ id: "nested-archives", type: "core/archives" }] },
  ] }, plugins: { preview, modules: createModuleRegistry(), host: { ...host, contentId: 7, contentType: "post" } } });
  const view = canvas.view, store = createStore(canvas, host), dispatch = view.props.dispatchTransaction!;
  view.setProps({ dispatchTransaction(tr) { dispatch.call(view, tr); store.notify(tr); } });
  const found = (id = "archives") => findById(view.state.doc, id)!;
  const root = (id = "archives") => view.nodeDOM(found(id).pos) as HTMLElement;
  const flush = async (wait = false) => { await act(() => new Promise(resolve => setTimeout(resolve, wait ? 360 : 0))); };
  const select = async (id = "archives") => { act(() => view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)))); await flush(); };
  const input = (key: string) => sidebar.querySelector<HTMLInputElement>(`[id$="-${key}"]`)!;
  const toggle = async (key: string) => { act(() => input(key).click()); await flush(); };
  const press = async (label: string) => {
    const button = [...document.querySelectorAll<HTMLButtonElement>("button")].find(item => item.getAttribute("aria-label") === label || item.textContent?.trim() === label || item.querySelector(".npe-c-menu__text > span")?.textContent === label);
    expect(button, label).toBeDefined(); act(() => button!.click()); await flush();
  };
  try {
    act(() => render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, sidebar));
    await select(); await flush(true);
    expect(input("showLabel")).toBeNull();
    expect([...input("type").querySelectorAll("option")].map(item => item.value)).toEqual(["yearly", "monthly", "weekly", "daily"]);
    await toggle("displayAsDropdown"); await toggle("showLabel"); await toggle("showPostCounts");
    act(() => { input("type").value = "weekly"; input("type").dispatchEvent(new Event("change", { bubbles: true })); }); await flush(true);
    expect(found().node.attrs).toMatchObject({ displayAsDropdown: true, showLabel: false, showPostCounts: true, type: "weekly" });
    expect(root().querySelector("select")?.disabled).toBe(true);
    await select("calendar");
    act(() => { root("archives").dispatchEvent(new MouseEvent("mousedown", { button: 0, bubbles: true, cancelable: true })); }); await flush();
    expect(blockTarget(view.state)?.node.attrs.id).toBe("archives");
    // 使用工具面板菜单重置分组，并验证隐藏、再次显示及整组撤销。
    const menu = sidebar.querySelector<HTMLButtonElement>('.npe-query__heading button')!;
    act(() => menu.click()); await flush(); await press(__("ArchivesBlock.GroupBy"));
    expect(input("type")).toBeNull(); expect(found().node.attrs.type).toBe("monthly");
    act(() => sidebar.querySelector<HTMLButtonElement>('.npe-query__heading button')!.click()); await flush(); await press(__("ArchivesBlock.GroupBy"));
    expect(input("type")).not.toBeNull();
    act(() => sidebar.querySelector<HTMLButtonElement>('.npe-query__heading button')!.click()); await flush(); await press(__("GallerySettings.ResetAll"));
    expect(found().node.attrs).toMatchObject({ displayAsDropdown: false, showLabel: true, showPostCounts: false, type: "monthly" });
    act(() => { undo(view.state, view.dispatch); }); await flush(); expect(found().node.attrs.showPostCounts).toBe(true);
    view.setProps({ editable: () => false }); act(() => store.notify()); await flush(); expect(input("showPostCounts").disabled).toBe(true);
    view.setProps({ editable: () => true });
    await select("calendar");
    expect(input("month")).toBeNull(); expect(input("year")).toBeNull();
    const before = canvas.getTree();
    act(() => preview.setContext!({ contentId: 7, contentType: "post", draft: { title: "草稿", excerpt: null, fields: {}, publishedAt: "2031-04-05T00:00:00Z" } })); await flush(true);
    expect(root("calendar").textContent).toContain("2031-04-05"); expect(canvas.getTree()).toEqual(before);
    expect(requests.filter(item => item.block.type === "core/calendar").at(-1)).toMatchObject({ block: { attrs: { year: 2001, month: 2 } }, context: { contentType: "post", draft: { publishedAt: "2031-04-05T00:00:00Z" } } });
    const link = root("calendar").querySelector("a")!, click = new MouseEvent("click", { bubbles: true, cancelable: true }); link.dispatchEvent(click); expect(click.defaultPrevented).toBe(true); expect(link.tabIndex).toBe(-1);
    noPosts = true; act(() => preview.setContext!({ contentId: 8, contentType: "page" })); await flush(true);
    expect(root("calendar").querySelector(".npe-date-widgets__label svg")).not.toBeNull(); expect(root("calendar").textContent).toContain(__("CalendarBlock.NoPosts"));
    expect(transformOptions(canvas.codec, blockTarget(view.state)!)).toEqual([]);
    await select();
    expect(transformOptions(canvas.codec, blockTarget(view.state)!).map(item => item.name)).toContain("core/calendar");
    act(() => view.dispatch(view.state.tr.setNodeAttribute(found().pos, "lock", { remove: true }).setMeta("addToHistory", false)));
    const locked = canvas.getTree();
    expect(transformBlock(canvas.codec, "core/calendar")(view.state, view.dispatch)).toBe(false);
    expect(canvas.getTree()).toEqual(locked);
    act(() => view.dispatch(view.state.tr.setNodeAttribute(found().pos, "lock", null).setMeta("addToHistory", false)));
    const archiveAttrs = found().node.attrs;
    act(() => { expect(transformBlock(canvas.codec, "core/calendar")(view.state, view.dispatch)).toBe(true); }); await flush();
    expect(canvas.getTree().blocks[0]?.type).toBe("core/calendar"); expect(canvas.getTree().blocks[0]?.attrs ?? {}).not.toHaveProperty("displayAsDropdown");
    act(() => { undo(view.state, view.dispatch); }); await flush(); expect(found().node.attrs).toEqual(archiveAttrs);
    await select("nested-archives");
    const limited = canvas.getTree();
    expect(transformOptions(canvas.codec, blockTarget(view.state)!)).toEqual([]);
    expect(transformBlock(canvas.codec, "core/calendar")(view.state, view.dispatch)).toBe(false);
    expect(canvas.getTree()).toEqual(limited);
  } finally { act(() => render(null, sidebar)); canvas.destroy(); mount.remove(); sidebar.remove(); }
}, 15000);

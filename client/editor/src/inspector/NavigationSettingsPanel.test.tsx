import { render } from "preact";
import { act } from "preact/test-utils";
import { NodeSelection } from "prosemirror-state";
import { redo, undo, undoDepth } from "prosemirror-history";
import { afterEach, expect, it, vi } from "vitest";
import { __, sprintf, type BlockTree } from "@netpress/editor-sdk";
import { createCanvas, type Canvas } from "../canvas/create";
import { CORE_BLOCKS } from "../schema/definitions";
import { docToTree } from "../serialize/json";
import { findById } from "../serialize/ids";
import { createStore } from "../ui/store";
import { BlockPanel } from "./BlockPanel";
import { navigationSettingsCommand } from "./navigation-settings";
import type { MountContext } from "../context";
import { NavigationMenus } from "../navigation-menus";

const mounts: HTMLElement[] = [];
const canvases: Canvas[] = [];
afterEach(() => {
  vi.unstubAllGlobals();
  for (const host of mounts) render(null, host);
  for (const canvas of canvases) canvas.view.destroy();
  for (const host of mounts) host.remove();
  mounts.length = 0;
  canvases.length = 0;
});

function setup(tree: BlockTree, id: string, context: MountContext | null = null) {
  const host = document.createElement("div"),
    ui = document.createElement("div");
  document.body.append(host, ui);
  mounts.push(host, ui);
  const canvas = createCanvas(host, { definitions: CORE_BLOCKS, tree });
  canvases.push(canvas);
  const store = createStore(canvas, context);
  canvas.view.setProps({
    dispatchTransaction(tr) {
      canvas.view.updateState(canvas.view.state.apply(tr));
      store.notify(tr);
    },
  });
  const select = (selected: string) => {
    const found = findById(canvas.view.state.doc, selected)!;
    canvas.view.dispatch(
      canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, found.pos)),
    );
  };
  select(id);
  act(() => render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, ui));
  const input = (name: string, value: string) =>
    act(() => {
      const field = ui.querySelector<HTMLInputElement | HTMLTextAreaElement>(`#npe-${id}-${name}`)!;
      field.value = value;
      field.dispatchEvent(new Event("input", { bubbles: true }));
    });
  return {
    canvas,
    store,
    ui,
    select,
    input,
    tree: () => docToTree(canvas.codec, canvas.view.state.doc),
  };
}

it("共享导航布局和显示独立重置，父属性一次撤销，子项编辑仍同步另一画布", async () => {
  const context: MountContext = {
    apiBase: "/shared-menu-history/api/v1",
    csrf: { header: "X-CSRF", token: "test" },
    user: { id: 1, name: "作者", capabilities: ["site:themes"] },
    locale: "zh-CN",
    page: { url: "/edit", title: "编辑", pluginId: "netpress" },
  };
  const manager = new NavigationMenus(context);
  const body: BlockTree = {
    v: 1,
    blocks: [
      {
        id: "source-sub",
        type: "core/navigation-submenu",
        attrs: { label: "栏目" },
        children: [
          {
            id: "source-link",
            type: "core/navigation-link",
            attrs: { label: "文章", url: "/post" },
          },
        ],
      },
    ],
  };
  manager.drafts.set(41, {
    record: { id: 41, title: "共享菜单", body, version: 1, status: "published" },
    body,
    saved: body,
    publishPending: false,
  });
  const scenes = ["nav-a", "nav-b"].map((id) =>
    setup({ v: 1, blocks: [{ id, type: "core/navigation", attrs: {
      ref: 41,
      layout: { type: "flex", flexWrap: "nowrap" },
      textColor: "primary",
      customOverlayTextColor: "#123456",
      hasIcon: false,
      icon: "menu",
    } }] }, id),
  );
  const detach = scenes.map(({ canvas }) => manager.attach(canvas.view, canvas.codec));
  try {
    await act(async () => {
      await Promise.resolve();
    });
    const first = scenes[0]!;
    const second = scenes[1]!;
    const before = first.canvas.view.state.doc.toJSON();
    const other = second.canvas.view.state.doc.toJSON();
    for (const mode of ["never", "always"]) {
      act(() =>
        first.ui
          .querySelector<HTMLButtonElement>(`.npe-navigation-overlay [data-value="${mode}"]`)!
          .click(),
      );
      expect(first.tree().blocks[0]!.attrs!.overlayMenu).toBe(mode);
      expect(manager.pending).toHaveLength(0);
      act(() => {
        expect(undo(first.canvas.view.state, first.canvas.view.dispatch)).toBe(true);
      });
      expect(first.canvas.view.state.doc.toJSON()).toEqual(before);
      expect(second.canvas.view.state.doc.toJSON()).toEqual(other);
      act(() => {
        expect(redo(first.canvas.view.state, first.canvas.view.dispatch)).toBe(true);
      });
      expect(first.tree().blocks[0]!.attrs!.overlayMenu).toBe(mode);
      act(() => {
        expect(undo(first.canvas.view.state, first.canvas.view.dispatch)).toBe(true);
      });
      expect(first.canvas.view.state.doc.toJSON()).toEqual(before);
    }

    const { ui, canvas } = first;
    const attrs = () => canvas.view.state.doc.firstChild!.attrs;
    const tab = (name: "settings" | "styles") =>
      ui.querySelector<HTMLButtonElement>(`[role="tab"][id$="-tab-${name}"]`)!;
    const options = (label: string) => ui.querySelector<HTMLButtonElement>(`button[aria-label="${label}"]`)!;
    const menuItem = (label: string) => [...document.querySelectorAll<HTMLButtonElement>('[role^="menuitem"]')]
      .find((item) => (item.getAttribute("aria-label") ?? item.textContent?.trim()) === label)!;
    const click = (button: HTMLButtonElement) => act(() => button.click());
    const radio = (label: string) => ui.querySelector<HTMLButtonElement>(`[role="radio"][aria-label="${label}"]`)!;
    const resetLabel = (label: string) => sprintf(__("DimensionsPanel.Reset"), label);
    const undoLast = () => act(() => { expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true); });
    const expectDefault = (field: string, value: string) => {
      expect(menuItem(field).getAttribute("aria-checked")).toBe("true");
      expect(menuItem(field).getAttribute("aria-disabled")).toBe("true");
      expect(radio(value).getAttribute("aria-checked")).toBe("true");
    };
    const sectionTitle = () => ui.querySelector(".npe-layout h2")?.textContent;
    const orientation = __("GroupLayout.Orientation");
    const justification = __("LayoutPanel.Justification");
    const horizontal = __("GroupLayout.Horizontal");
    const left = __("LayoutPanel.JustifyItemsLeft");
    const vertical = __("GroupLayout.Vertical");
    const center = __("LayoutPanel.JustifyItemsCenter");
    const layoutOptions = () => options(__("LayoutPanel.LayoutOptions"));
    expect(sectionTitle()).toBe(__("Navigation.Display"));
    click(tab("styles"));
    expect(sectionTitle()).toBe(__("LayoutPanel.Layout"));
    expect(ui.querySelector(".npe-navigation-submenus")).toBeNull();
    click(layoutOptions());
    expectDefault(orientation, horizontal);
    expectDefault(justification, left);
    expect(menuItem(sprintf(__("BindingsPanel.HideAndReset"), __("GroupLayout.Wrap"))).getAttribute("aria-checked")).toBe("true");
    expect(ui.querySelector<HTMLInputElement>('.npe-layout input[type="checkbox"]')?.checked).toBe(false);
    click(layoutOptions());
    click(radio(vertical));
    click(radio(center));
    click(layoutOptions());
    click(menuItem(resetLabel(orientation)));
    expectDefault(orientation, horizontal);
    click(menuItem(resetLabel(justification)));
    expectDefault(justification, left);
    expect(attrs().layout).toMatchObject({ flexWrap: "nowrap" });
    click(layoutOptions());
    click(radio(vertical));
    click(radio(center));

    click(tab("settings"));
    expect(sectionTitle()).toBe(__("Navigation.Display"));
    click(ui.querySelector<HTMLButtonElement>('.npe-navigation-overlay [data-value="always"]')!);
    click(ui.querySelector<HTMLButtonElement>('.npe-navigation-submenus [data-value="always"]')!);
    const displayBefore = canvas.view.state.doc.toJSON();
    const displayAttrs = attrs();
    const displayHistory = undoDepth(canvas.view.state);
    const displayOptions = () => options(__("Navigation.DisplayOptions"));
    click(displayOptions());
    click(menuItem(resetLabel(__("Navigation.SubmenuVisibility"))));
    const hover = { submenuVisibility: "hover", openSubmenusOnClick: null };
    expect(attrs()).toEqual({ ...displayAttrs, ...hover });
    click(menuItem(resetLabel(__("Navigation.ShowSubmenuIcon"))));
    expect(attrs()).toEqual({ ...displayAttrs, ...hover, showSubmenuIcon: true });
    undoLast();
    undoLast();
    expect(canvas.view.state.doc.toJSON()).toEqual(displayBefore);
    click(menuItem(__("BindingsPanel.ResetAll")));
    expect(undoDepth(canvas.view.state)).toBe(displayHistory + 1);
    expect(attrs()).toEqual({
      ...displayAttrs, ...hover, showSubmenuIcon: true, overlayMenu: "mobile", hasIcon: true, icon: "handle",
    });
    expect(canvas.view.state.doc.toJSON().content[0].content).toEqual(displayBefore.content[0].content);
    expect(second.canvas.view.state.doc.toJSON()).toEqual(other);
    expect(manager.pending).toHaveLength(0);
    undoLast();
    expect(canvas.view.state.doc.toJSON()).toEqual(displayBefore);
    click(displayOptions());

    const submenu = first.canvas.view.state.doc.firstChild!.firstChild!;
    act(() => first.select(String(submenu.attrs.id)));
    act(() => {
      expect(
        navigationSettingsCommand(
          String(submenu.attrs.id),
          {},
          "新栏目",
        )(first.canvas.view.state, first.canvas.view.dispatch),
      ).toBe(true);
    });
    expect(manager.drafts.get(41)!.body.blocks[0]!.attrs!.label).toBe("新栏目");
    expect(second.canvas.view.state.doc.firstChild!.firstChild!.firstChild!.textContent).toBe(
      "新栏目",
    );
    expect(second.canvas.view.state.doc.firstChild!.attrs.overlayMenu).toBe("mobile");
    expect(manager.pending).toHaveLength(1);
    act(() => {
      expect(undo(first.canvas.view.state, first.canvas.view.dispatch)).toBe(true);
    });
    expect(manager.drafts.get(41)!.body).toEqual(body);
    expect(manager.pending).toHaveLength(0);
  } finally {
    detach.forEach((close) => close());
  }
});

it("子菜单侧栏更新真实首段富文本并保留子树、链接元数据和撤销", () => {
  const { canvas, input, tree, select } = setup(
    {
      v: 1,
      blocks: [
        {
          id: "nav",
          type: "core/navigation",
          children: [
            {
              id: "sub",
              type: "core/navigation-submenu",
              attrs: {
                label: "<strong>栏目</strong>",
                url: "/old",
                title: "保留标题",
                targetId: 12,
                entityType: "page",
                kind: "post-type",
              },
              children: [
                {
                  id: "child",
                  type: "core/navigation-link",
                  attrs: { label: "子项", url: "/child" },
                },
              ],
            },
            { id: "next", type: "core/navigation-link", attrs: { label: "邻项", url: "/next" } },
          ],
        },
      ],
    },
    "sub",
  );
  const before = tree();
  input("label", "新<strong>栏目</strong>");
  const updated = tree().blocks[0]!.children![0]!;
  expect(updated.attrs?.label).toBe("新<strong>栏目</strong>");
  expect(updated.attrs?.url).toBe("/old");
  expect(updated.attrs?.title).toBe("保留标题");
  expect(updated.children).toEqual(before.blocks[0]!.children![0]!.children);
  expect(canvas.view.state.selection instanceof NodeSelection).toBe(true);
  act(() => {
    undo(canvas.view.state, canvas.view.dispatch);
  });
  expect(tree()).toEqual(before);
  input("description", "栏目描述");
  input("rel", "external nofollow");
  expect(tree().blocks[0]!.children![0]!.attrs?.description).toBe("栏目描述");
  expect(tree().blocks[0]!.children![0]!.attrs?.rel).toBe("external nofollow");
  select("next");
  expect(
    navigationSettingsCommand("sub", { url: "/wrong" })(canvas.view.state, canvas.view.dispatch),
  ).toBe(false);
  expect(tree().blocks[0]!.children![0]!.attrs?.url).toBe("/old");
});

it("父导航用单选设置覆盖层与子菜单，兼容旧属性并支持撤销和保存重载", async () => {
  const { canvas, ui, input, tree, select } = setup(
    {
      v: 1,
      blocks: [
        {
          id: "nav",
          type: "core/navigation",
          attrs: { ariaLabel: "主菜单", openSubmenusOnClick: true },
          children: [
            {
              id: "link",
              type: "core/navigation-link",
              attrs: { label: "<em>栏目</em>", url: "/fallback" },
              bindings: { url: { source: "core/content", args: { key: "url" } } },
            },
            {
              id: "submenu",
              type: "core/navigation-submenu",
              attrs: { label: "专题", url: "/topics" },
              children: [{ id: "child", type: "core/navigation-link", attrs: { label: "子项", url: "/topics/child" } }],
            },
          ],
        },
      ],
    },
    "link",
  );
  expect((ui.querySelector("#npe-link-label") as HTMLInputElement).value).toBe("<em>栏目</em>");
  expect(ui.querySelector(".npe-navigation-link")).toBeNull();
  expect(ui.querySelector(".npe-bindings")).not.toBeNull();
  expect(
    navigationSettingsCommand("link", { url: "/wrong" })(canvas.view.state, canvas.view.dispatch),
  ).toBe(false);
  input("label", "新项目");
  expect(tree().blocks[0]!.children![0]!.attrs?.label).toBe("新项目");
  expect(tree().blocks[0]!.children![0]!.attrs?.url).toBe("/fallback");
  expect(tree().blocks[0]!.children![0]!.bindings?.url?.source).toBe("core/content");
  act(() => select("nav"));
  const name = ui.querySelector<HTMLInputElement>("#npe-nav-ariaLabel")!;
  act(() => {
    name.value = "页脚导航";
    name.dispatchEvent(new Event("input", { bubbles: true }));
  });
  expect(tree().blocks[0]!.attrs?.ariaLabel).toBe("页脚导航");
  expect(ui.querySelector("#npe-nav-label")).toBeNull();
  const overlay = () => ui.querySelector<HTMLElement>(".npe-navigation-overlay [role=radiogroup]")!;
  const option = (value: string) =>
    overlay().querySelector<HTMLButtonElement>(`[data-value="${value}"]`)!;
  expect(option("mobile").getAttribute("aria-checked")).toBe("true");
  expect(option("mobile").tabIndex).toBe(0);
  expect(option("never").tabIndex).toBe(-1);
  const beforeOverlay = tree();
  await act(async () => {
    option("mobile").focus();
    option("mobile").dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }),
    );
    await Promise.resolve();
  });
  expect(tree().blocks[0]!.attrs?.overlayMenu).toBe("always");
  expect(option("always").getAttribute("aria-checked")).toBe("true");
  expect(document.activeElement).toBe(option("always"));
  act(() => option("never").click());
  expect(tree().blocks[0]!.attrs?.overlayMenu).toBe("never");
  expect(tree().blocks[0]!.children).toEqual(beforeOverlay.blocks[0]!.children);
  act(() => {
    undo(canvas.view.state, canvas.view.dispatch);
  });
  expect(tree().blocks[0]!.attrs?.overlayMenu).toBe("always");
  expect(tree().blocks[0]!.attrs?.ariaLabel).toBe("页脚导航");
  act(() => {
    redo(canvas.view.state, canvas.view.dispatch);
  });
  expect(option("never").getAttribute("aria-checked")).toBe("true");
  const submenuOptions = (panel = ui) =>
    [...panel.querySelectorAll<HTMLButtonElement>('.npe-navigation-submenus [role="radio"]')];
  const submenuOption = (value: string) => submenuOptions().find((button) => button.dataset.value === value)!;
  const selectedSubmenu = (panel = ui) =>
    submenuOptions(panel).find((button) => button.getAttribute("aria-checked") === "true")?.dataset.value;
  const arrow = () => ui.querySelector<HTMLInputElement>("#npe-nav-showSubmenuIcon")!;
  const attrs = () => canvas.view.state.doc.firstChild!.attrs;
  const nav = () => canvas.view.dom.querySelector<HTMLElement>("nav")!;
  expect(submenuOptions().map((button) => button.textContent)).toEqual([
    __("Navigation.SubmenuHover"), __("Navigation.SubmenuClick"),
  ]);
  expect(selectedSubmenu()).toBe("click");
  expect(attrs().openSubmenusOnClick).toBe(true);
  expect(arrow().checked).toBe(true);
  expect(arrow().disabled).toBe(true);

  act(() => submenuOption("hover").click());
  expect(selectedSubmenu()).toBe("hover");
  expect(attrs()).toMatchObject({ submenuVisibility: "hover", openSubmenusOnClick: null });
  expect(arrow().disabled).toBe(false);
  act(() => arrow().click());
  expect(attrs().showSubmenuIcon).toBe(false);
  expect(nav().dataset.submenuIcon).toBe("false");
  act(() => submenuOption("click").click());
  expect(selectedSubmenu()).toBe("click");
  expect(attrs()).toMatchObject({ submenuVisibility: "click", openSubmenusOnClick: null, showSubmenuIcon: true });
  expect(arrow().checked).toBe(true);
  expect(arrow().disabled).toBe(true);
  expect(nav().dataset.submenuIcon).toBe("true");
  const beforeDisabledArrow = undoDepth(canvas.view.state);
  act(() => arrow().click());
  expect(undoDepth(canvas.view.state)).toBe(beforeDisabledArrow);
  expect(attrs().showSubmenuIcon).toBe(true);

  const direction = (index: number) =>
    ui.querySelector<HTMLElement>('[id$="-orientation-label"]')!.parentElement!
      .querySelectorAll<HTMLButtonElement>('[role="radio"]')[index]!;
  const showTab = (name: "settings" | "styles") =>
    act(() => ui.querySelector<HTMLButtonElement>(`[role="tab"][id$="-tab-${name}"]`)!.click());
  showTab("styles");
  act(() => direction(1).click());
  showTab("settings");
  expect(attrs().layout).toMatchObject({ type: "flex", orientation: "vertical" });
  const list = canvas.view.dom.querySelector<HTMLElement>("nav > .npe-navigation-items")!;
  expect(list.classList.contains("is-vertical")).toBe(true);
  expect(nav().classList.contains("is-layout-flex")).toBe(false);
  expect(submenuOption("always").textContent).toBe(__("Navigation.OverlayAlways"));
  act(() => submenuOption("always").click());
  expect(selectedSubmenu()).toBe("always");
  expect(attrs()).toMatchObject({ submenuVisibility: "always", openSubmenusOnClick: null, showSubmenuIcon: false });
  expect(arrow().checked).toBe(false);
  expect(arrow().disabled).toBe(true);
  expect(nav().dataset.submenuIcon).toBe("false");

  // 横排回退的布局、展示方式和箭头必须在同一个历史步骤内。
  const vertical = tree();
  const beforeHorizontal = undoDepth(canvas.view.state);
  showTab("styles");
  act(() => direction(0).click());
  showTab("settings");
  expect(undoDepth(canvas.view.state)).toBe(beforeHorizontal + 1);
  expect(submenuOptions().map((button) => button.dataset.value)).toEqual(["hover", "click"]);
  expect(selectedSubmenu()).toBe("hover");
  expect(attrs()).toMatchObject({ submenuVisibility: "hover", openSubmenusOnClick: null, showSubmenuIcon: true });
  expect(list.classList.contains("is-vertical")).toBe(false);
  expect(arrow().checked).toBe(true);
  expect(arrow().disabled).toBe(false);
  expect(nav().dataset.submenuIcon).toBe("true");
  act(() => { expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true); });
  expect(tree()).toEqual(vertical);
  expect(selectedSubmenu()).toBe("always");
  expect(nav().dataset.submenuIcon).toBe("false");
  act(() => { expect(redo(canvas.view.state, canvas.view.dispatch)).toBe(true); });
  expect(selectedSubmenu()).toBe("hover");
  expect(nav().dataset.submenuIcon).toBe("true");

  act(() => option("always").click());
  const preview = () => canvas.view.dom.querySelector<HTMLElement>(".npe-navigation-trigger-preview")!;
  const trigger = () => preview().querySelector<HTMLButtonElement>(".npe-navigation-trigger-preview__toggle")!;
  const beforePreview = tree();
  const beforePreviewDepth = undoDepth(canvas.view.state);
  act(() => trigger().click());
  expect(trigger().getAttribute("aria-expanded")).toBe("true");
  expect(tree()).toEqual(beforePreview);
  expect(undoDepth(canvas.view.state)).toBe(beforePreviewDepth);
  act(() => preview().querySelector<HTMLInputElement>('input[type="checkbox"]')!.click());
  expect(tree().blocks[0]!.attrs?.hasIcon).toBe(false);
  act(() => preview().querySelectorAll<HTMLButtonElement>('[role="radio"]')[1]!.click());
  expect(tree().blocks[0]!.attrs?.icon).toBe("menu");
  act(() => { preview().dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })); });
  expect(trigger().getAttribute("aria-expanded")).toBe("false");
  expect(document.activeElement).toBe(trigger());
  act(() => trigger().click());
  act(() => select("link"));
  expect(preview().hidden).toBe(true);
  act(() => select("nav"));
  expect(trigger().getAttribute("aria-expanded")).toBe("false");
  act(() => option("never").click());
  expect(preview().hidden).toBe(true);
  const saved = tree();
  const reloaded = setup(saved, "nav");
  expect(reloaded.tree()).toEqual(saved);
  expect(reloaded.ui.querySelector('[data-value="never"]')!.getAttribute("aria-checked")).toBe(
    "true",
  );
  expect(selectedSubmenu(reloaded.ui)).toBe("hover");
  const legacy = setup({ v: 1, blocks: [
    { ...saved.blocks[0]!, attrs: {
      ...saved.blocks[0]!.attrs, submenuVisibility: "click", openSubmenusOnClick: false,
    } },
  ] }, "nav");
  expect(selectedSubmenu(legacy.ui)).toBe("hover");
  act(() => {
    canvas.view.setProps({ editable: () => false });
    select("nav");
  });
  expect(ui.querySelector<HTMLFieldSetElement>(".npe-navigation-overlay")!.disabled).toBe(true);
  act(() => {
    option("never").dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }),
    );
  });
  expect(tree()).toEqual(saved);
});

it("正常链接验证 URL，支持站内搜索选择实体及切换新窗口，修改链接不改标签", async () => {
  const fetcher = vi.fn(
    async (url: string) =>
      new Response(
        JSON.stringify(
          url.includes("/search?")
            ? {
                items: [{ id: 42, title: "关于本站", type: "page", url: "/about" }],
              }
            : { items: [] },
        ),
        { status: 200, headers: { "Content-Type": "application/json" } },
      ),
  );
  vi.stubGlobal("fetch", fetcher);
  const context: MountContext = {
    apiBase: "/api/v1",
    csrf: { header: "X-CSRF", token: "test" },
    user: { id: 1, name: "admin", capabilities: [] },
    locale: "zh-CN",
    page: { url: "/edit", title: "编辑", pluginId: "test" },
  };
  const { ui, tree } = setup(
    {
      v: 1,
      blocks: [
        {
          id: "nav",
          type: "core/navigation",
          children: [
            {
              id: "link",
              type: "core/navigation-link",
              attrs: { label: "原<strong>栏目</strong>", url: "/old" },
            },
          ],
        },
      ],
    },
    "link",
    context,
  );
  act(() => ui.querySelector<HTMLButtonElement>(".npe-navigation-link")!.click());
  const edit = (value: string) =>
    act(() => {
      const field = document.querySelector<HTMLInputElement>("#npe-link-url")!;
      field.value = value;
      field.dispatchEvent(new Event("input", { bubbles: true }));
    });
  edit("javascript:alert(1)");
  act(() =>
    document.querySelector<HTMLButtonElement>(".npe-navigation-search .is-primary")!.click(),
  );
  expect(document.querySelector(".npe-navigation-search [role=alert]")).not.toBeNull();
  expect(tree().blocks[0]!.children![0]!.attrs?.url).toBe("/old");
  edit("关于");
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 310));
  });
  expect(fetcher.mock.calls.some(([url]) => url.includes("/search?q="))).toBe(true);
  const option = document.querySelector<HTMLButtonElement>(".npe-navigation-search [role=option]")!;
  expect(option.textContent).toContain("关于本站");
  act(() => option.click());
  expect(document.querySelector(".npe-navigation-search")).toBeNull();
  act(() => ui.querySelector<HTMLInputElement>("#npe-link-opensInNewTab")!.click());
  const attrs = tree().blocks[0]!.children![0]!.attrs;
  expect(attrs).toMatchObject({
    url: "/about",
    entityType: "page",
    targetId: 42,
    kind: "post-type",
    opensInNewTab: true,
    label: "原<strong>栏目</strong>",
  });
});

import { __, sprintf } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { catalogItems } from "../inserter/catalog";
import { insertBlockWith } from "./blocks";
import { createCanvas } from "./create";
import { BINDINGS_ATTR } from "../schema/schema";
import { CORE_BLOCKS } from "../schema/definitions";
import { createModuleRegistry } from "../plugins/modules";
import { createStore } from "../ui/store";
import { findById } from "../serialize/ids";
import { BlockPanel } from "../inspector/BlockPanel";
import { BlockTools } from "../toolbar/BlockTools";
import { iconLibrary, iconSvg, type LibraryIcon } from "../icon-library";

it("图标单文档：共享目录、集合搜索键盘、选择替换、设置样式撤销与迟到隔离", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const context = {
    apiBase: "/api/icon-scene",
    csrf: { header: "X", token: "t" },
    locale: "zh-CN",
    user: { id: 1, name: "编辑", capabilities: [] },
    page: { url: "/editor", title: "编辑", pluginId: "core" },
  };
  const icons = ["apple", "arrow", "audio"].map((name): LibraryIcon => ({
    name: `core/${name}`,
    label: name,
    collection: "core",
    content: `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><path d="M1 1h20v20z"/></svg>`,
  }));
  const pluginIcon: LibraryIcon = {
    name: "plugin_pack/custom_icon",
    collection: "plugin_pack",
    label: "Plugin",
    content:
      '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" aria-hidden="true" focusable="false" role="img" aria-label="initial"><path d="M1 1h20v20z"/></svg>',
  };
  let release: ((response: Response) => void) | undefined;
  let delay = false;
  let firstOther = true;
  let releaseOther: ((response: Response) => void) | undefined;
  const fetcher = vi.fn(async (input: RequestInfo | URL) => {
    const url = String(input);
    if (url.endsWith("/plugin_pack/custom_icon")) return Response.json(pluginIcon);
    if (url.endsWith("icon-collections"))
      return Response.json([
        { slug: "core", label: "Core", description: "" },
        { slug: "other", label: "Other", description: "" },
        { slug: "plugin_pack", label: "Plugin", description: "" },
      ]);
    if (url.includes("collection=other")) {
      if (firstOther) {
        firstOther = false;
        return new Promise<Response>((resolve) => {
          releaseOther = resolve;
        });
      }
      return Response.json([]);
    }
    if (url.includes("collection=core") || url.endsWith("/icons")) return Response.json(icons);
    if (url.endsWith("/core/late") && delay)
      return new Promise<Response>((resolve) => {
        release = resolve;
      });
    return Response.json(icons.find((icon) => url.endsWith(icon.name)) ?? icons[0]);
  });
  vi.stubGlobal("fetch", fetcher);
  const canvas = createCanvas(mount, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        { id: "one", type: "core/icon", attrs: { icon: "core/apple", marginTop: "large" } },
        { id: "two", type: "core/icon", attrs: { icon: "core/apple" } },
        { id: "empty", type: "core/icon" },
        {
          id: "plugin",
          type: "core/icon",
          attrs: {
            icon: pluginIcon.name,
            customTextColor: "#123456",
            customCss: "color:#123456",
            ariaLabel: "Plugin label",
          },
        },
        { id: "after", type: "core/paragraph", attrs: { text: "后文" } },
      ],
    },
    plugins: {
      preview: { render: async () => ({ html: "", styles: [], cacheTags: [] }) },
      modules: createModuleRegistry(),
      host: { ...context, contentId: 1, contentType: "post" },
    },
  });
  const view = canvas.view;
  const store = createStore(canvas, context);
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(view, tr);
      store.notify(tr);
    },
  });
  const found = (id = "one") => findById(view.state.doc, id)!;
  const root = (id = "one") => view.nodeDOM(found(id).pos) as HTMLElement;
  const flush = async (ms = 0) => {
    await act(() => new Promise((resolve) => setTimeout(resolve, ms)));
  };
  const select = (id = "one") => {
    act(() =>
      view.dispatch(
        view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)),
      ),
    );
  };
  const button = (parent: ParentNode, label: string) =>
    [...parent.querySelectorAll<HTMLButtonElement>("button")].find(
      (el) => el.getAttribute("aria-label") === label || el.textContent?.trim() === label,
    )!;
  const click = async (parent: ParentNode, label: string) => {
    const el = button(parent, label);
    expect(el, label).toBeDefined();
    act(() => {
      el.focus();
      el.click();
    });
    await flush();
  };
  const input = async (element: HTMLInputElement, value: string) => {
    expect(element).not.toBeNull();
    act(() => {
      element.value = value;
      element.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await flush();
  };
  const dialog = () => document.querySelector<HTMLElement>('[role="dialog"]')!;
  try {
    act(() => {
      render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, sidebar);
      render(<BlockTools store={store} container={mount} announce={() => {}} />, toolbar);
    });
    select();
    await flush(50);
    expect(root("plugin").querySelector("svg")?.getAttribute("aria-label")).toBe("Plugin label");
    expect(root("plugin").querySelector("svg")?.hasAttribute("aria-hidden")).toBe(false);
    expect(root("plugin").querySelector("svg")?.hasAttribute("focusable")).toBe(false);
    expect(root("plugin").style.color).toBe("rgb(18, 52, 86)");
    select("plugin");
    await flush();
    act(() => view.dispatch(view.state.tr.setNodeAttribute(found("plugin").pos, "ariaLabel", "0")));
    await flush();
    expect(root("plugin").querySelector("svg")?.getAttribute("aria-hidden")).toBe("true");
    expect(root("plugin").querySelector("svg")?.hasAttribute("role")).toBe(false);
    expect(root("plugin").querySelector("svg")?.hasAttribute("aria-label")).toBe(false);
    select();
    await flush();
    expect(fetcher.mock.calls.filter(([url]) => String(url).endsWith("core/apple"))).toHaveLength(
      1,
    );
    expect(fetcher.mock.calls.some(([url]) => String(url).endsWith("icon-collections"))).toBe(
      false,
    );
    expect(root("empty").querySelector("svg")?.getAttribute("viewBox")).toBe("0 0 60 60");
    expect(root("empty").querySelector("svg")?.classList.contains("wp-block-icon__placeholder")).toBe(true);
    expect(root("empty").querySelector("svg")?.style.height).toBe("auto");
    expect(root().querySelector("svg")?.getAttribute("viewBox")).toBe("0 0 24 24");
    act(() =>
      view.dispatch(
        view.state.tr.setNodeAttribute(found().pos, BINDINGS_ATTR, {
          flipHorizontal: { source: "legacy", args: {} },
          ariaLabel: { source: "legacy", args: {} },
          icon: { source: "legacy", args: {} },
        }),
      ),
    );
    await flush();
    expect(button(toolbar, __("IconBlock.FlipHorizontal")).disabled).toBe(true);
    expect(button(toolbar, __("IconBlock.Replace")).disabled).toBe(true);
    expect(button(toolbar, __("IconBlock.FlipVertical")).disabled).toBe(false);
    expect(sidebar.querySelector<HTMLInputElement>('[id$="-ariaLabel"]')!.disabled).toBe(true);
    act(() =>
      view.dispatch(view.state.tr.setNodeAttribute(found().pos, "ariaLabel", "Bound label")),
    );
    await flush();
    await click(sidebar, __("GallerySettings.Options"));
    const boundReset = [...document.querySelectorAll<HTMLElement>('[role="menuitem"]')].find(
      (item) => item.textContent?.includes(__("IconBlock.Label")),
    )!;
    expect(boundReset.getAttribute("aria-disabled")).toBe("true");
    expect(button(document.body, __("BindingsPanel.ResetAll")).disabled).toBe(true);
    act(() => {
      document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
    await flush(240);
    await click(toolbar, __("IconBlock.Rotate"));
    expect(found().node.attrs.rotation).toBe(90);
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.rotation).toBe(0);
    await click(toolbar, __("IconBlock.FlipHorizontal"));
    expect(found().node.attrs.flipHorizontal).toBe(false);
    act(() => view.dispatch(view.state.tr.setNodeAttribute(found().pos, BINDINGS_ATTR, null)));
    await flush();
    const tabs = [...sidebar.querySelectorAll<HTMLButtonElement>('[role="tab"]')];
    const settingsTab = tabs.find((item) => item.textContent?.trim() === __("Cover.Settings"))!;
    const stylesTab = tabs.find((item) => item.textContent?.trim() === __("Cover.Styles"))!;
    expect(settingsTab.tabIndex).toBe(0);
    expect(stylesTab.tabIndex).toBe(-1);
    for (const [key, target] of [
      ["ArrowRight", stylesTab],
      ["ArrowLeft", settingsTab],
      ["End", stylesTab],
      ["Home", settingsTab],
    ] as const) {
      act(() => {
        (document.activeElement?.closest('[role="tab"]') ?? settingsTab).dispatchEvent(
          new KeyboardEvent("keydown", { key, bubbles: true }),
        );
      });
      await flush();
      expect(document.activeElement).toBe(target);
      expect(target.tabIndex).toBe(0);
      expect(sidebar.querySelector('[role="tabpanel"]')?.getAttribute("aria-labelledby")).toBe(
        target.id,
      );
    }
    const library = iconLibrary(view, context);
    expect(library.icons("core")).toBe(library.icons("core"));
    await click(toolbar, __("IconBlock.Replace"));
    await flush(70);
    expect(dialog().getAttribute("aria-label")).toBe(__("IconBlock.ChooseTitle"));
    expect(dialog().querySelector('[aria-pressed="true"]')?.textContent).toBe("apple");
    const search = dialog().querySelector<HTMLInputElement>('input[type="search"]')!;
    const count = fetcher.mock.calls.length;
    await input(search, "zzzz");
    await flush(330);
    expect(dialog().textContent).toContain(__("IconBlock.NoResults"));
    expect(fetcher.mock.calls.length).toBe(count);
    await input(search, "");
    await flush(330);
    await click(dialog(), "Other");
    expect(dialog().querySelector('[role="status"]')?.getAttribute("aria-label")).toBe(
      __("IconBlock.Loading"),
    );
    releaseOther?.(Response.json({ message: "error" }, { status: 500 }));
    await flush();
    expect(dialog().querySelector('[role="alert"]')?.textContent).toBe(__("IconBlock.LoadFailed"));
    await click(dialog(), "Core");
    await click(dialog(), "Other");
    expect(dialog().textContent).toContain(__("IconBlock.NoResults"));
    await click(dialog(), __("PatternsPanel.All"));
    await flush(30);
    const cells = dialog().querySelectorAll<HTMLButtonElement>(".npe-icon-library__grid button");
    act(() => {
      cells[0]!.focus();
      cells[0]!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }));
    });
    expect(document.activeElement).toBe(cells[1]);
    act(() => cells[1]!.click());
    await flush(30);
    expect(dialog()).toBeNull();
    expect(found().node.attrs.icon).toBe("core/arrow");
    await click(toolbar, __("IconBlock.FlipHorizontal"));
    await click(toolbar, __("IconBlock.FlipVertical"));
    await click(toolbar, __("IconBlock.Rotate"));
    expect(root().querySelector("svg")?.classList.contains("is-flip-horizontal")).toBe(true);
    expect((root().querySelector("svg") as SVGSVGElement).style.rotate).toBe("90deg");
    await input(sidebar.querySelector<HTMLInputElement>('[id$="-ariaLabel"]')!, "说明");
    expect(root().querySelector("svg")?.getAttribute("aria-label")).toBe("说明");
    await click(sidebar, __("GallerySettings.Options"));
    await click(document.body, __("BindingsPanel.ResetAll"));
    expect(found().node.attrs.ariaLabel).toBeNull();
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.ariaLabel).toBe("说明");
    await click(sidebar, __("Cover.Styles"));
    const width = sidebar.querySelector<HTMLInputElement>(
      `input[aria-label="${__("Common.Width")}"]`,
    )!;
    await input(width, "80");
    expect(found().node.attrs.width).toBe("80px");
    expect((root().querySelector("svg") as SVGSVGElement).style.width).toBe("80px");
    expect(root().style.width).toBe("");
    const range = sidebar.querySelector<HTMLInputElement>(
      `input[type="range"][aria-label="${__("Common.Width")}"]`,
    )!;
    expect(range.max).toBe("1000");
    expect(range.value).toBe("80");
    await input(range, "96");
    expect(width.value).toBe("96");
    expect(found().node.attrs.width).toBe("96px");
    act(() =>
      view.dispatch(view.state.tr.setNodeAttribute(found().pos, "width", "calc(100% - 10px)")),
    );
    await flush();
    expect(
      sidebar.querySelector<HTMLInputElement>(`input[aria-label="${__("Common.Width")}"]`)!.value,
    ).toBe("calc(100% - 10px)");
    await click(sidebar, __("DimensionsPanel.DimensionsOptions"));
    await click(document.body, sprintf(__("DimensionsPanel.Reset"), __("Common.Width")));
    expect(found().node.attrs.width).toBeNull();
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.width).toBe("calc(100% - 10px)");
    await click(toolbar, __("IconBlock.Replace"));
    await flush(40);
    act(() => {
      document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
    await flush(240);
    expect(dialog()).toBeNull();
    expect(document.activeElement).toBe(button(toolbar, __("IconBlock.Replace")));
    await click(toolbar, __("IconBlock.Replace"));
    await flush(40);
    const stale = dialog().querySelector<HTMLButtonElement>(".npe-icon-library__grid button")!;
    select("two");
    await flush();
    act(() => stale.click());
    expect(found("two").node.attrs.icon).toBe("core/apple");
    select();
    await flush();
    await click(toolbar, __("IconBlock.Replace"));
    await flush(40);
    const readonlyChoice = dialog().querySelector<HTMLButtonElement>(
      ".npe-icon-library__grid button",
    )!;
    view.setProps({ editable: () => false });
    act(() => readonlyChoice.click());
    expect(found().node.attrs.icon).toBe("core/arrow");
    view.setProps({ editable: () => true });
    delay = true;
    act(() => view.dispatch(view.state.tr.setNodeAttribute(found().pos, "icon", "core/late")));
    await flush();
    const old = root();
    act(() =>
      view.dispatch(view.state.tr.delete(found().pos, found().pos + found().node.nodeSize)),
    );
    release?.(Response.json(icons[0]));
    await flush();
    expect(old.isConnected).toBe(false);
    expect(root("two").querySelector("svg")?.getAttribute("viewBox")).toBe("0 0 24 24");
    select("after");
    const item = catalogItems(
      CORE_BLOCKS.find((definition) => definition.name === "core/icon")!,
    )[0]!;
    act(() => {
      insertBlockWith(
        canvas.codec,
        item.definition,
        item.variation?.attributes,
      )(view.state, view.dispatch);
    });
    expect(view.state.doc.nodeAt(view.state.selection.from)?.attrs.icon).toBe("core/info");
    expect(view.state.doc.nodeAt(view.state.selection.from)?.attrs.width).toBeNull();
    expect(
      iconSvg('<svg xmlns="http://www.w3.org/2000/svg"><script>alert(1)</script></svg>'),
    ).toBeNull();
  } finally {
    act(() => {
      render(null, toolbar);
      render(null, sidebar);
    });
    canvas.destroy();
    mount.remove();
    sidebar.remove();
    toolbar.remove();
    vi.unstubAllGlobals();
  }
});

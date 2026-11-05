import { __, type Block, type PreviewResult } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { redo, undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { BINDINGS_ATTR } from "../schema/schema";
import { BlockPanel } from "../inspector/BlockPanel";
import { loadPalette } from "../inspector/palette";
import { createModuleRegistry } from "../plugins/modules";
import { CORE_BLOCKS } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { createStore } from "../ui/store";
import { createCanvas } from "./create";

it("标签云整场景：原生设置、字号与单位、显隐历史、SSR隔离及编辑约束", async () => {
  const mount = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const fetcher = vi.fn(async (input: RequestInfo | URL) => {
    expect(String(input)).not.toContain("/terms/");
    return Response.json([
      { name: "tag", label: "Tags", isPublic: true, showTagCloud: true, hierarchical: false },
      {
        name: "category",
        label: "Categories",
        isPublic: true,
        showTagCloud: false,
        hierarchical: true,
      },
      {
        name: "private-cloud",
        label: "Private cloud",
        isPublic: false,
        showTagCloud: true,
        hierarchical: false,
      },
    ]);
  });
  vi.stubGlobal("fetch", fetcher);
  let failed = false,
    delayed = false,
    empty = false;
  let release: ((value: PreviewResult) => void) | undefined;
  const preview = vi.fn(async (block: Block): Promise<PreviewResult> => {
    if (failed) throw new Error("预览失败");
    if (delayed)
      return new Promise((resolve) => {
        release = resolve;
      });
    return {
      html: empty
        ? ""
        : `<p class="np-block-tag-cloud ${block.attrs?.className ?? ""}"><a class="tag-cloud-link" href="/tag/real" style="font-size:8pt">真实标签 ${block.attrs?.numberOfTags ?? 45}${block.attrs?.showTagCounts ? "<span>(3)</span>" : ""}</a></p>`,
      cacheTags: [],
    };
  });
  const context = {
    apiBase: "/api/tag-cloud-scene",
    csrf: { header: "X", token: "t" },
    locale: "zh-CN",
    user: { id: 1, name: "作者", capabilities: [] },
    page: { url: "/editor", title: "编辑", pluginId: "core" },
  };
  const canvas = createCanvas(mount, {
    definitions: CORE_BLOCKS,
    tree: {
      v: 1,
      blocks: [
        { id: "cloud", type: "core/tag-cloud" },
        { id: "other", type: "core/tag-cloud" },
      ],
    },
    plugins: {
      preview: { render: preview },
      modules: createModuleRegistry(),
      host: { ...context, contentId: 1, contentType: "post" },
    },
  });
  const view = canvas.view,
    store = createStore(canvas, context);
  const dispatch = view.props.dispatchTransaction!;
  view.setProps({
    dispatchTransaction(tr) {
      dispatch.call(view, tr);
      store.notify(tr);
    },
  });
  const found = (id = "cloud") => findById(view.state.doc, id)!;
  const root = () => view.nodeDOM(found().pos) as HTMLElement;
  const flush = async (wait = false) => {
    await act(() => new Promise((resolve) => setTimeout(resolve, wait ? 360 : 0)));
  };
  const select = async (id = "cloud") => {
    act(() =>
      view.dispatch(
        view.state.tr.setSelection(NodeSelection.create(view.state.doc, found(id).pos)),
      ),
    );
    await flush();
  };
  const input = (key: string) => sidebar.querySelector<HTMLInputElement>(`[id$="-${key}"]`)!;
  const change = async (key: string, value: string) => {
    act(() => {
      const control = input(key);
      control.value = value;
      control.dispatchEvent(
        new Event(control.tagName === "SELECT" ? "change" : "input", { bubbles: true }),
      );
    });
    await flush();
  };
  const patch = async (key: string, value: unknown) => {
    act(() =>
      view.dispatch(
        view.state.tr.setNodeAttribute(found().pos, key, value).setMeta("addToHistory", false),
      ),
    );
    await flush();
  };
  const press = async (parent: ParentNode, label: string) => {
    const button = [...parent.querySelectorAll<HTMLButtonElement>("button")].find(
      (item) =>
        item.getAttribute("aria-label") === label ||
        item.textContent?.trim() === label ||
        item.querySelector(".npe-c-menu__text > span")?.textContent === label,
    );
    expect(button, label).toBeDefined();
    act(() => button!.click());
    await flush();
  };
  try {
    act(() => render(<BlockPanel store={store} announce={() => {}} variant="sidebar" />, sidebar));
    await select();
    await flush(true);
    expect(
      [...sidebar.querySelectorAll("[id$='-taxonomy'] option")].map(
        (option) => (option as HTMLOptionElement).value,
      ),
    ).toEqual(["", "tag", "private-cloud"]);
    expect(sidebar.querySelector<HTMLOptionElement>("[id$='-taxonomy'] option")!.disabled).toBe(true);
    expect(fetcher.mock.calls.filter(([url]) => String(url).endsWith("taxonomies/"))).toHaveLength(
      1,
    );
    expect(root().textContent).toContain("真实标签 45");
    const link = root().querySelector("a")!;
    const click = new MouseEvent("click", { bubbles: true, cancelable: true });
    link.dispatchEvent(click);
    expect(click.defaultPrevented).toBe(true);
    expect(root().contentEditable).toBe("false");
    const key = async (value: string, shiftKey = false, ctrlKey = false) => {
      act(() => {
        input("smallestFontSize").dispatchEvent(
          new KeyboardEvent("keydown", {
            key: value,
            shiftKey,
            ctrlKey,
            bubbles: true,
            cancelable: true,
          }),
        );
      });
      await flush();
    };
    const blur = async () => {
      act(() => { input("smallestFontSize").dispatchEvent(new FocusEvent("blur")); });
      await flush();
    };
    const wheel = async (deltaY: number, shiftKey = false) => {
      act(() => {
        input("smallestFontSize").focus();
        input("smallestFontSize").dispatchEvent(
          new WheelEvent("wheel", { deltaY, shiftKey, bubbles: true, cancelable: true }),
        );
      });
      await flush();
    };
    expect(input("smallestFontSize").step).toBe("1");
    await key("ArrowUp");
    expect(found().node.attrs.smallestFontSize).toBe("9.1pt");
    await change("smallestFontSize", "8");
    await key("ArrowDown");
    expect(found().node.attrs.smallestFontSize).toBe("7.1pt");
    await change("smallestFontSize", "8");
    await key("ArrowUp", true);
    expect(found().node.attrs.smallestFontSize).toBe("20.1pt");
    await change("smallestFontSize", "8");
    await key("ArrowDown", true);
    expect(found().node.attrs.smallestFontSize).toBe("0.1pt");
    await key("ArrowDown");
    expect(found().node.attrs.smallestFontSize).toBe("0.1pt");
    await change("smallestFontSize", "100");
    await key("ArrowUp", true);
    expect(found().node.attrs.smallestFontSize).toBe("100pt");
    await change("smallestFontSize", "8");
    await blur();
    expect(found().node.attrs.smallestFontSize).toBe("8.1pt");
    await change("smallestFontSize", "8.4");
    await key("Enter");
    expect(found().node.attrs.smallestFontSize).toBe("8.1pt");
    for (const invalid of ["", "101"]) {
      await change("smallestFontSize", invalid);
      await key("Enter");
      await blur();
      expect(found().node.attrs.smallestFontSize).toBe("8.1pt");
      expect(input("smallestFontSize").value).toBe(invalid);
    }
    await change("smallestFontSize", "8");
    await wheel(-1);
    expect(found().node.attrs.smallestFontSize).toBe("9.1pt");
    await wheel(1, true);
    expect(found().node.attrs.smallestFontSize).toBe("0.1pt");
    await key("p", false, true);
    expect(document.activeElement).toBe(input("smallestFontSize"));
    await key("p");
    expect(document.activeElement).toBe(input("smallestFontSize-unit"));
    await change("smallestFontSize-unit", "em");
    await change("smallestFontSize", "8");
    expect(input("smallestFontSize").step).toBe("0.01");
    await key("ArrowUp");
    expect(found().node.attrs.smallestFontSize).toBe("8.01em");
    await change("smallestFontSize", "8");
    await key("ArrowUp", true);
    expect(found().node.attrs.smallestFontSize).toBe("8.1em");
    await change("smallestFontSize", "8");
    await wheel(1);
    expect(found().node.attrs.smallestFontSize).toBe("7.99em");
    await change("smallestFontSize", "8.016");
    await key("Enter");
    expect(found().node.attrs.smallestFontSize).toBe("8.02em");
    await key("E");
    expect(document.activeElement).toBe(input("smallestFontSize-unit"));
    await change("smallestFontSize-unit", "pt");
    await change("taxonomy", "private-cloud");
    expect(found().node.attrs.taxonomy).toBe("private-cloud");
    await change("smallestFontSize", "100");
    await change("largestFontSize", "0.1");
    expect(found().node.attrs).toMatchObject({
      smallestFontSize: "100pt",
      largestFontSize: "0.1pt",
    });
    await change("smallestFontSize-unit", "em");
    expect(found().node.attrs).toMatchObject({
      smallestFontSize: "100em",
      largestFontSize: "0.1em",
    });
    for (const invalid of ["", "0", "101"]) {
      await change("smallestFontSize", invalid);
      expect(found().node.attrs.smallestFontSize).toBe("100em");
      expect(input("smallestFontSize").value).toBe(invalid);
    }
    await change("smallestFontSize", "12");
    await change("smallestFontSize-unit", "px");
    expect(found().node.attrs.largestFontSize).toBe("0.1px");
    const paletteFetch = vi.fn<typeof fetch>(async () =>
      Response.json({
        colors: [],
        fontSizes: [],
        spacing: [],
        spacingUnits: ["vw", "px", "vw", "banana", "", "12px", "px; color:red", null, 3],
      }),
    );
    const palette = await loadPalette("/api/v1", paletteFetch);
    expect(paletteFetch).toHaveBeenCalledWith("/api/v1/blocks/palette", {
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    expect(palette.spacingUnits).toEqual(["vw", "px", "vw", "banana"]);
    act(() => store.setPalette(palette));
    await flush();
    expect(
      [...input("smallestFontSize-unit").querySelectorAll("option")].map((option) => option.value),
    ).toEqual(["px", "vw", "pt"]);
    await change("largestFontSize-unit", "vw");
    expect(found().node.attrs.smallestFontSize).toBe("12vw");
    act(() => store.setPalette({ colors: [], fontSizes: [], spacing: [], spacingUnits: [] }));
    await flush();
    expect(
      [...input("largestFontSize-unit").querySelectorAll("option")].map((option) => option.value),
    ).toEqual(["vw", "pt"]);
    await change("number", "1");
    expect(found().node.attrs.numberOfTags).toBe(1);
    await change("range", "100");
    expect(found().node.attrs.numberOfTags).toBe(100);
    for (const invalid of ["", "0", "101", "1.5"]) {
      await change("number", invalid);
      expect(found().node.attrs.numberOfTags).toBe(100);
    }
    act(() => input("counts").click());
    await flush();
    expect(found().node.attrs.showTagCounts).toBe(true);
    await press(sidebar, __("TagCloud.Options"));
    await press(document.body, __("TagCloud.FontSize"));
    expect(input("smallestFontSize")).toBeNull();
    expect(found().node.attrs).toMatchObject({ smallestFontSize: "8pt", largestFontSize: "22pt" });
    await press(sidebar, __("TagCloud.Options"));
    await press(document.body, __("TagCloud.FontSize"));
    expect(input("smallestFontSize")).not.toBeNull();
    await select("other");
    expect(input("smallestFontSize")).not.toBeNull();
    await select();
    await press(sidebar, __("TagCloud.Options"));
    await press(document.body, __("TagCloud.ResetAll"));
    expect(found().node.attrs).toMatchObject({
      taxonomy: "tag",
      numberOfTags: 45,
      showTagCounts: false,
      smallestFontSize: "8pt",
      largestFontSize: "22pt",
    });
    act(() => {
      undo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.numberOfTags).toBe(100);
    act(() => {
      redo(view.state, view.dispatch);
    });
    await flush();
    expect(found().node.attrs.numberOfTags).toBe(45);
    await patch("className", "is-style-outline");
    await flush(true);
    expect(
      root().querySelector(".np-block-tag-cloud.is-style-outline a.tag-cloud-link"),
    ).not.toBeNull();
    delayed = true;
    await change("number", "46");
    await flush(true);
    delayed = false;
    empty = true;
    await change("number", "47");
    await flush(true);
    expect(root().textContent).toBe(__("TagCloud.Empty"));
    act(() => release?.({ html: "迟到预览", cacheTags: [] }));
    await flush();
    expect(root().textContent).not.toContain("迟到预览");
    empty = false;
    failed = true;
    await change("number", "48");
    await flush(true);
    expect(root().querySelector('[role="alert"]')).not.toBeNull();
    failed = false;
    await press(root(), __("Preview.Retry"));
    await flush(true);
    expect(root().textContent).toContain("真实标签 48");
    view.setProps({ editable: () => false });
    act(() => store.notify());
    await flush();
    expect(input("number").disabled).toBe(true);
    const saved = canvas.getTree();
    await change("number", "19");
    expect(canvas.getTree()).toEqual(saved);
    view.setProps({ editable: () => true });
    await patch(BINDINGS_ATTR, {
      numberOfTags: { source: "test/readonly" },
      largestFontSize: { source: "test/readonly" },
    });
    expect(input("number").disabled).toBe(true);
    expect(input("smallestFontSize-unit").disabled).toBe(true);
    await patch(BINDINGS_ATTR, null);
    await patch("lock", { move: true, remove: true });
    await change("number", "49");
    expect(found().node.attrs.numberOfTags).toBe(49);
    const locked = canvas.getTree();
    act(() =>
      view.dispatch(view.state.tr.delete(found().pos, found().pos + found().node.nodeSize)),
    );
    expect(canvas.getTree()).toEqual(locked);
    const stale = input("number");
    await select("other");
    act(() => {
      stale.value = "20";
      stale.dispatchEvent(new Event("input", { bubbles: true }));
    });
    expect(found().node.attrs.numberOfTags).toBe(49);
    expect(canvas.getTree().blocks[0]?.attrs).not.toHaveProperty("html");
    expect(canvas.getTree().blocks[0]?.children).toBeUndefined();
    expect(fetcher.mock.calls.filter(([url]) => String(url).endsWith("taxonomies/"))).toHaveLength(
      1,
    );
  } finally {
    act(() => render(null, sidebar));
    canvas.destroy();
    mount.remove();
    sidebar.remove();
    vi.unstubAllGlobals();
  }
}, 30000);

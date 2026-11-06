import { __ } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { closeHistory, redo, undo, undoDepth } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it } from "vitest";
import { SupportsPanels } from "../inspector/supports";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { BINDINGS_ATTR } from "../schema/schema";
import { findById } from "../serialize/ids";
import { createStore } from "../ui/store";
import { definitionOf, setBlockAttrs } from "./blocks";
import { createCanvas } from "./create";
import { pasteBlockStyles } from "./styles";

it("共享阴影作者整场景：入口、预设历史、继承、主题、权限绑定与样式复制隔离", async () => {
  const host = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const neighbor = document.body.appendChild(document.createElement("div"));
  const only: BlockDefinition = {
    name: "test/shadow",
    title: "Shadow",
    icon: "group",
    category: "design",
    attributes: {},
    content: { kind: "blocks" },
    supports: { shadow: true },
  };
  const canvas = createCanvas(host, {
    definitions: [...CORE_BLOCKS, only],
    tree: {
      v: 1,
      blocks: [
        {
          id: "g",
          type: "core/group",
          attrs: { border: { width: "2px", extension: "keep" } },
          children: [{ id: "p", type: "core/paragraph", attrs: { text: "Body" } }],
        },
        { id: "other", type: "core/group", children: [] },
        { id: "only", type: only.name },
      ],
    },
  });
  const adjacent = createCanvas(neighbor, {
    definitions: CORE_BLOCKS,
    tree: { v: 1, blocks: [{ id: "n", type: "core/paragraph", attrs: { text: "Adjacent" } }] },
  });
  const store = createStore(canvas, null);
  const palette = {
    colors: [],
    gradients: [],
    spacing: [],
    fontSizes: [],
    shadows: [
      {
        slug: "natural",
        name: __("ShadowPreset.Natural"),
        value: "6px 6px 9px rgba(0, 0, 0, 0.2)",
      },
      { slug: "deep", name: __("ShadowPreset.Deep"), value: "12px 12px 50px rgba(0, 0, 0, 0.4)" },
    ],
  };
  store.setPalette(palette);
  let selected = "g",
    override: BlockDefinition | undefined;
  const found = (id = selected) => findById(canvas.view.state.doc, id)!;
  const attrs = (id = selected) => found(id).node.attrs;
  const patch = (values: Readonly<Record<string, unknown>>, separate = false) => {
    if (separate) canvas.view.dispatch(closeHistory(canvas.view.state.tr));
    setBlockAttrs(values)(canvas.view.state, canvas.view.dispatch, canvas.view);
    if (separate) canvas.view.dispatch(closeHistory(canvas.view.state.tr));
  };
  const draw = () =>
    render(
      <SupportsPanels
        store={store}
        sidebar
        section="styles"
        definition={override ?? definitionOf(canvas.codec, found().node.type)!}
        node={found().node}
        palette={store.palette}
        prefix="shadow-scene"
        onChange={(name, value) => patch({ [name]: value })}
        onChangeMany={patch}
        announce={() => {}}
      />,
      sidebar,
    );
  const refresh = async () => {
    await act(draw);
  };
  const select = async (id: string) => {
    selected = id;
    await act(() => {
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, found().pos)),
      );
      draw();
    });
  };
  const click = async (element: Element | null | undefined) => {
    expect(element).toBeTruthy();
    await act(() => {
      (element as HTMLElement).click();
    });
    await refresh();
  };
  const toggle = () => sidebar.querySelector<HTMLButtonElement>(".npe-shadow__toggle");
  const option = (label: string) =>
    [...document.querySelectorAll('[role="option"]')].find(
      (item) => item.getAttribute("aria-label") === label,
    );
  const menu = async () => {
    await click(sidebar.querySelector(".npe-border .npe-c-dropdown button"));
  };
  const menuItem = (label: string) =>
    [...document.querySelectorAll('[role^="menuitem"]')].find((item) => item.textContent === label);
  const escape = async () => {
    await act(() => {
      document
        .querySelector(".npe-c-popover")
        ?.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
  };
  const history = async (command: typeof undo) => {
    await act(() => {
      expect(command(canvas.view.state, canvas.view.dispatch)).toBe(true);
    });
    await refresh();
  };
  try {
    await select("g");
    expect(sidebar.querySelector(".npe-border h2")?.textContent).toBe(__("Shadow.BorderAndShadow"));
    expect(toggle()).toBeNull();
    await menu();
    await click(menuItem(__("Shadow.Title")));
    await escape();
    expect(toggle()).toBeTruthy();
    expect(attrs().shadow).toBeNull();
    await click(toggle());
    const grid = document.querySelector('[role="listbox"]')!;
    expect(grid.getAttribute("aria-label")).toBe(__("Shadow.DropShadows"));
    expect(document.activeElement).toBe(option(__("ImageDuotone.Unset")));
    await act(() => {
      document.activeElement!.dispatchEvent(
        new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }),
      );
    });
    expect(document.activeElement).toBe(option(__("ShadowPreset.Natural")));
    await click(option(__("ShadowPreset.Natural")));
    expect(attrs().shadow).toBe("var:preset|shadow|natural");
    expect(option(__("ShadowPreset.Natural"))?.getAttribute("aria-selected")).toBe("true");
    expect(
      host.querySelector('[data-block-id="g"]')?.getAttribute("style") ?? host.innerHTML,
    ).toContain("var(--np-shadow-natural)");
    const depth = undoDepth(canvas.view.state);
    // 再点当前项回到继承，仅增加一步历史。
    await click(option(__("ShadowPreset.Natural")));
    expect(attrs().shadow).toBeNull();
    expect(undoDepth(canvas.view.state)).toBe(depth + 1);
    await history(undo);
    expect(attrs().shadow).toBe("var:preset|shadow|natural");
    await history(redo);
    expect(attrs().shadow).toBeNull();
    await click(option(__("ImageDuotone.Unset")));
    expect(attrs().shadow).toBe("none");
    await click([...document.querySelectorAll(".npe-shadow__clear button")][0]);
    expect(attrs().shadow).toBeNull();
    await click(option(__("ShadowPreset.Deep")));
    await escape();
    // 再次打开把焦点落在当前项，短行的上方向键仍能循环。
    // 移除入口按钮也恢复继承，并关闭当前弹层。
    await click(toggle());
    expect(document.activeElement).toBe(option(__("ShadowPreset.Deep")));
    await act(() => {
      document.activeElement!.dispatchEvent(
        new KeyboardEvent("keydown", { key: "Home", bubbles: true }),
      );
      document.activeElement!.dispatchEvent(
        new KeyboardEvent("keydown", { key: "ArrowUp", bubbles: true }),
      );
    });
    expect(document.activeElement).toBe(option(__("ShadowPreset.Deep")));
    await click(sidebar.querySelector(".npe-shadow__remove"));
    expect(attrs().shadow).toBeNull();
    expect(document.querySelector(".npe-shadow__popover")).toBeNull();
    await click(toggle());
    await click(option(__("ShadowPreset.Natural")));
    await escape();
    const source = canvas.getTree().blocks[0]!;
    await act(() => {
      expect(
        pasteBlockStyles(
          canvas.codec,
          ["other"],
          [source],
        )(canvas.view.state, canvas.view.dispatch),
      ).toBe(true);
    });
    expect(attrs("other").shadow).toBe("var:preset|shadow|natural");
    expect(attrs("p").shadow).toBeUndefined();
    expect(JSON.stringify(adjacent.getTree())).not.toContain("natural");
    const root = canvas.view.dom;
    expect(root.style.getPropertyValue("--np-shadow-natural")).toBe(palette.shadows[0]!.value);
    expect(adjacent.view.dom.style.getPropertyValue("--np-shadow-natural")).toBe("");
    await act(() => {
      store.setPalette({
        ...palette,
        shadows: [{ ...palette.shadows[0]!, value: "1px 2px 3px #123456" }],
      });
      draw();
    });
    expect(root.style.getPropertyValue("--np-shadow-natural")).toBe("1px 2px 3px #123456");
    expect(attrs().shadow).toBe("var:preset|shadow|natural");
    await act(() => {
      store.setPalette({ ...palette, shadows: [palette.shadows[1]!] });
      draw();
    });
    expect(root.style.getPropertyValue("--np-shadow-natural")).toBe("");
    expect(attrs().shadow).toBe("var:preset|shadow|natural");
    await click(toggle());
    expect(option(__("ShadowPreset.Deep"))?.getAttribute("aria-selected")).toBe("false");
    // 主题名称优先，旧字面值只投影选中；打开面板不能改写存储。
    const literal = palette.shadows[1]!.value;
    await act(() => {
      patch({ shadow: literal }, true);
      store.setPalette({
        ...palette,
        shadows: [{ ...palette.shadows[1]!, name: "Theme renamed" }],
      });
      draw();
    });
    expect(option("Theme renamed")?.getAttribute("aria-selected")).toBe("true");
    expect(attrs().shadow).toBe(literal);
    const list = document.querySelector<HTMLElement>(".npe-shadow__list")!;
    list.style.direction = "rtl";
    await act(() => {
      (option(__("ImageDuotone.Unset")) as HTMLElement).focus();
      list.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowLeft", bubbles: true }));
    });
    expect(document.activeElement).toBe(option("Theme renamed"));
    await act(() => {
      store.setPalette({ ...palette, shadows: [palette.shadows[1]!] });
      patch({ shadow: "var:preset|shadow|natural" }, true);
      draw();
    });
    // 权限变化立即收起，恢复权限不会重新弹开。
    await act(() => {
      canvas.view.setProps({ editable: () => false });
      draw();
    });
    expect(document.querySelector(".npe-shadow__popover")).toBeNull();
    expect(toggle()?.disabled).toBe(true);
    expect(
      [...sidebar.querySelectorAll<HTMLInputElement>(".npe-border input")].every(
        (item) => item.disabled,
      ),
    ).toBe(true);
    await act(() => {
      canvas.view.setProps({ editable: () => true });
      draw();
    });
    expect(document.querySelector(".npe-shadow__popover")).toBeNull();
    await click(toggle());
    await act(() => {
      patch({ [BINDINGS_ATTR]: { shadow: { source: "test/source" } } }, true);
      draw();
    });
    expect(document.querySelector(".npe-shadow__popover")).toBeNull();
    expect(toggle()?.disabled).toBe(true);
    // 绑定阴影不妨碍重置未绑定的边框，也保留扩展属性。
    await menu();
    expect((menuItem(__("Shadow.Title")) as HTMLButtonElement).disabled).toBe(true);
    await click(menuItem(__("BindingsPanel.ResetAll")));
    expect(attrs().shadow).toBe("var:preset|shadow|natural");
    expect(attrs().border).toEqual({ extension: "keep" });
    await act(() => {
      patch({ [BINDINGS_ATTR]: null, border: { width: "3px", extension: "keep" } }, true);
      draw();
    });
    await menu();
    const resetDepth = undoDepth(canvas.view.state);
    await click(menuItem(__("BindingsPanel.ResetAll")));
    expect(attrs().border).toEqual({ extension: "keep" });
    expect(attrs().shadow).toBeNull();
    expect(undoDepth(canvas.view.state)).toBe(resetDepth + 1);
    await history(undo);
    expect(attrs().border.width).toBe("3px");
    expect(attrs().shadow).toBe("var:preset|shadow|natural");
    await act(() => {
      patch({ [BINDINGS_ATTR]: null, shadow: "legacy unknown shadow" }, true);
      draw();
    });
    const preserved = JSON.stringify(canvas.getTree());
    await click(toggle());
    await escape();
    expect(JSON.stringify(canvas.getTree())).toBe(preserved);
    await click(toggle());
    await click(option(__("ShadowPreset.Deep")));
    await escape();
    await menu();
    const beforeHide = undoDepth(canvas.view.state);
    await click(menuItem(__("Shadow.Title")));
    await escape();
    expect(toggle()).toBeNull();
    expect(attrs().shadow).toBeNull();
    expect(undoDepth(canvas.view.state)).toBe(beforeHide + 1);
    await history(undo);
    expect(attrs().shadow).toBe("var:preset|shadow|deep");
    await select("only");
    expect(sidebar.querySelector(".npe-border h2")?.textContent).toBe(__("Shadow.Title"));
    await menu();
    await click(menuItem(__("Shadow.Title")));
    await escape();
    expect(toggle()).toBeTruthy();
    override = { ...only, supports: { shadow: false } };
    await refresh();
    expect(sidebar.querySelector(".npe-border")).toBeNull();
    override = undefined;
    await act(() => {
      store.setPalette({ ...palette, shadows: [] });
      draw();
    });
    expect(sidebar.querySelector(".npe-border")).toBeNull();
    const serialized = JSON.stringify(canvas.getTree());
    expect(serialized).not.toContain("--np-shadow-");
    expect(serialized).not.toContain("1px 2px 3px");
    canvas.setTree(JSON.parse(serialized));
    expect(JSON.stringify(canvas.getTree())).toBe(serialized);
  } finally {
    await act(() => {
      render(null, sidebar);
    });
    canvas.destroy();
    adjacent.destroy();
    host.remove();
    sidebar.remove();
    neighbor.remove();
  }
});

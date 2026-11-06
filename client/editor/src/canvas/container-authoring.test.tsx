import { __ } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { closeHistory, undo, undoDepth } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { SupportsPanels } from "../inspector/supports";
import { CoverInspector } from "../inspector/CoverInspector";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { BINDINGS_ATTR } from "../schema/schema";
import { findById } from "../serialize/ids";
import { copyStyles, pasteStyles } from "../toolbar/styles";
import { CoverSegment } from "../toolbar/CoverControls";
import { createStore } from "../ui/store";
import { blockTarget, definitionOf, setBlockAttrs } from "./blocks";
import { createCanvas } from "./create";

it("容器共享作者整场景：默认提示、双轴兼容、比例高度历史、布局隔离及真实样式往返", async () => {
  const host = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const toolbar = document.body.appendChild(document.createElement("div"));
  const group = CORE_BLOCKS.find((item) => item.name === "core/group")!;
  const plugin: BlockDefinition = {
    ...group,
    name: "test/container",
    title: "Plugin container",
    supports: {
      ...group.supports,
      defaultControls: { typography: [], spacing: [], border: [], color: [] },
    },
  };
  const ratioOnly: BlockDefinition = {
    ...plugin,
    name: "test/ratio-only",
    supports: { aspectRatio: true },
  };
  const canvas = createCanvas(host, {
    definitions: [...CORE_BLOCKS, plugin, ratioOnly],
    tree: {
      v: 1,
      blocks: [
        {
          id: "g",
          type: "core/group",
          children: [{ id: "p", type: "core/paragraph", attrs: { text: "Child" } }],
        },
        {
          id: "columns",
          type: "core/columns",
          attrs: { customBlockGap: "3em" },
          children: [{ id: "column", type: "core/column", children: [] }],
        },
        {
          id: "cover",
          type: "core/cover",
          attrs: {
            src: "/cover.jpg",
            minHeight: "430px",
            layout: { type: "flex", justifyContent: "right", extension: "keep" },
          },
          children: [{ id: "cp", type: "core/paragraph", attrs: { text: "Cover child" } }],
        },
        { id: "plugin", type: plugin.name, children: [] },
        { id: "ratioOnly", type: ratioOnly.name, children: [] },
        { id: "legacy", type: "core/paragraph", attrs: { text: "Legacy" } },
      ],
    },
  });
  const store = createStore(canvas, null);
  store.setPalette({
    colors: [{ slug: "primary", name: "Primary", value: "#123456" }],
    gradients: [{ slug: "dawn", name: "Dawn", value: "linear-gradient(90deg,#123456,#ffffff)" }],
    spacing: [],
    fontSizes: [],
  });
  let selected = "g",
    override: BlockDefinition | undefined;
  const found = (id = selected) => findById(canvas.view.state.doc, id)!;
  const attrs = (id = selected) => found(id).node.attrs;
  const patch = (values: Readonly<Record<string, unknown>>, separate = false) => {
    if (separate) canvas.view.dispatch(closeHistory(canvas.view.state.tr));
    setBlockAttrs(values)(canvas.view.state, canvas.view.dispatch, canvas.view);
    if (separate) canvas.view.dispatch(closeHistory(canvas.view.state.tr));
  };
  const run = (command: Command) => {
    command(canvas.view.state, canvas.view.dispatch, canvas.view);
  };
  const draw = () => {
    const definition = override ?? definitionOf(canvas.codec, found().node.type)!;
    render(
      selected === "cover" ? (
        <CoverInspector
          store={store}
          sidebar
          definition={definition}
          node={found().node}
          prefix="container"
          announce={() => {}}
        />
      ) : (
        <SupportsPanels
          store={store}
          sidebar
          section="styles"
          definition={definition}
          node={found().node}
          palette={store.palette}
          prefix="container"
          onChange={(name, value) => patch({ [name]: value })}
          onChangeMany={patch}
          announce={() => {}}
        />
      ),
      sidebar,
    );
    render(
      selected === "cover" ? (
        <CoverSegment
          store={store}
          definition={definition}
          target={blockTarget(canvas.view.state)!}
          run={run}
          can={(command) => command(canvas.view.state, undefined, canvas.view)}
          announce={() => {}}
          openLink={() => {}}
        />
      ) : null,
      toolbar,
    );
  };
  const refresh = () => act(draw);
  const select = async (id: string) => {
    selected = id;
    override = undefined;
    await act(() => {
      canvas.view.dispatch(
        canvas.view.state.tr.setSelection(NodeSelection.create(canvas.view.state.doc, found().pos)),
      );
      draw();
    });
  };
  const click = async (element: Element | null | undefined) => {
    expect(element).toBeTruthy();
    await act(() => (element as HTMLElement).click());
    await refresh();
  };
  const item = (text: string) =>
    [...document.querySelectorAll('[role^="menuitem"]')].find((node) => node.textContent === text);
  const escape = () =>
    act(() => {
      document
        .querySelector(".npe-c-popover")
        ?.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
  const menu = async (selector: string) =>
    click(sidebar.querySelector(`${selector} .npe-c-dropdown button`));
  const change = async (element: HTMLInputElement | HTMLSelectElement, value: string) => {
    expect(element).toBeTruthy();
    await act(() => {
      element.value = value;
      element.dispatchEvent(
        new Event(element.tagName === "SELECT" ? "change" : "input", { bubbles: true }),
      );
    });
    await refresh();
  };
  const history = async () => {
    await act(() => {
      expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    });
    await refresh();
  };
  const gapRows = () =>
    sidebar.querySelectorAll<HTMLInputElement>('.npe-gap-control input[type="number"]');
  const minimum = () =>
    sidebar.querySelector<HTMLInputElement>('.npe-minimum-control input[type="number"]')!;
  const ratioSelect = () => sidebar.querySelector<HTMLSelectElement>("#container-container-ratio")!;
  const clipboard = Object.getOwnPropertyDescriptor(navigator, "clipboard");
  let copied = "";
  Object.defineProperty(navigator, "clipboard", {
    configurable: true,
    value: {
      writeText: vi.fn(async (text: string) => {
        copied = text;
      }),
      readText: vi.fn(async () => copied),
    },
  });
  try {
    for (const id of ["g", "columns", "column", "cover"]) {
      await select(id);
      if (id === "cover") await click(sidebar.querySelector("#container-tab-styles"));
      expect(sidebar.querySelector(".npe-border__edges")).toBeTruthy();
      expect(sidebar.querySelector(".npe-border__radius")).toBeTruthy();
      expect(sidebar.querySelectorAll(".npe-spacing-control")).not.toHaveLength(0);
      expect(sidebar.querySelector('[id="container-fontSize"]')).toBeTruthy();
      expect(sidebar.querySelector('[id="container-lineHeight"]')).toBeNull();
      expect(
        sidebar.querySelector('[aria-label="' + __("DimensionsPanel.Margin") + '"]'),
      ).toBeNull();
      expect(!!sidebar.querySelector(".npe-layout")).toBe(id !== "columns");
      await menu(".npe-typography");
      for (const label of [
        "TypographyPanel.Font",
        "TypographyPanel.Appearance",
        "TypographyPanel.LineHeight",
        "TypographyPanel.LetterSpacing",
        "TypographyPanel.Decoration",
        "TypographyPanel.LetterCase",
      ])
        expect(item(__(label))).toBeTruthy();
      await click(item(__("TypographyPanel.LineHeight")));
      await escape();
      await change(sidebar.querySelector<HTMLInputElement>("#container-lineHeight")!, "1.7");
      expect(attrs().lineHeight).toBe("1.7");
      expect(attrs("p").lineHeight).toBeNull();
      await menu(".npe-typography");
      await click(item(__("BindingsPanel.ResetAll")));
      await escape();
      expect(attrs().lineHeight).toBeNull();
    }
    await select("columns");
    expect(gapRows()).toHaveLength(2);
    expect(gapRows()[0]!.value).toBe("3");
    expect(gapRows()[1]!.value).toBe("3");
    const depth = undoDepth(canvas.view.state);
    await change(gapRows()[1]!, "5");
    expect(attrs().blockGap).toEqual({ top: "3em", left: "5em" });
    expect(attrs().customBlockGap).toBeNull();
    expect(undoDepth(canvas.view.state)).toBe(depth + 1);
    await history();
    expect(attrs().customBlockGap).toBe("3em");
    await act(() =>
      patch(
        { blockGap: { top: "2em", left: "4em", extension: "keep" }, customBlockGap: null },
        true,
      ),
    );
    await refresh();
    await change(gapRows()[0]!, "");
    expect(attrs().blockGap).toEqual({ left: "4em", extension: "keep" });
    await menu(".npe-dimensions");
    await click(item(__("BindingsPanel.ResetAll")));
    await escape();
    expect(attrs().blockGap).toEqual({ extension: "keep" });
    expect(gapRows()[0]!.placeholder).toBe("2em");
    await act(() => {
      const target = found();
      canvas.view.dispatch(
        canvas.view.state.tr.setNodeAttribute(target.pos, BINDINGS_ATTR, {
          customBlockGap: { source: "test/value" },
        }),
      );
    });
    await refresh();
    expect([...gapRows()].every((row) => row.disabled)).toBe(true);
    await act(() => {
      canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(found().pos, BINDINGS_ATTR, {}));
    });
    await refresh();
    await select("plugin");
    expect(sidebar.querySelector(".npe-border__edges")).toBeNull();
    expect(sidebar.querySelector("#container-fontSize")).toBeNull();
    expect(sidebar.querySelector(".npe-spacing-control")).toBeNull();
    expect(sidebar.querySelector(".npe-color-row")).toBeNull();
    await menu(".npe-typography");
    await click(item(__("DimensionsPanel.Size")));
    await escape();
    expect(sidebar.querySelector("#container-fontSize")).toBeTruthy();
    await menu(".npe-typography");
    await click(item(__("DimensionsPanel.Size")));
    await escape();
    expect(sidebar.querySelector("#container-fontSize")).toBeNull();
    override = {
      ...plugin,
      supports: {
        ...plugin.supports,
        defaultControls: {
          typography: ["lineHeight", "unknown"],
          spacing: ["padding"],
          border: ["radius"],
          color: ["text"],
        },
      },
    };
    await refresh();
    expect(sidebar.querySelector("#container-lineHeight")).toBeTruthy();
    expect(sidebar.querySelector(".npe-border__radius")).toBeTruthy();
    expect(sidebar.querySelector(".npe-border__edges")).toBeNull();
    expect(sidebar.querySelector("#container-fontSize")).toBeNull();
    await select("ratioOnly");
    expect(sidebar.querySelector(".npe-dimensions")).toBeTruthy();
    expect(ratioSelect()).toBeNull();
    await menu(".npe-dimensions");
    await click(item(__("GallerySettings.AspectRatio")));
    await escape();
    await change(ratioSelect(), "3/2");
    expect(attrs().aspectRatio).toBe("3/2");
    expect(
      canvas.getTree().blocks.find((block) => block.id === "ratioOnly")!.attrs?.aspectRatio,
    ).toBe("3/2");
    await select("legacy");
    expect(sidebar.querySelector("#container-fontSize")).toBeTruthy();
    await select("cover");
    await click(sidebar.querySelector("#container-tab-styles"));
    expect(sidebar.querySelector("#container-justify-label")).toBeNull();
    await menu(".npe-layout");
    expect(item(__("Announce.Alignment"))).toBeFalsy();
    await click(item(__("BindingsPanel.ResetAll")));
    await escape();
    expect(attrs().layout.justifyContent).toBe("right");
    expect(attrs().layout.extension).toBe("keep");
    await menu(".npe-dimensions");
    await click(item(__("GallerySettings.AspectRatio")));
    await escape();
    expect(minimum().value).toBe("430");
    const ratioDepth = undoDepth(canvas.view.state);
    await change(ratioSelect(), "16/9");
    expect(attrs().minHeight).toBe("430px");
    expect(minimum().value).toBe("");
    expect(undoDepth(canvas.view.state)).toBe(ratioDepth + 1);
    await menu(".npe-dimensions");
    await click(
      [...document.querySelectorAll('[role^="menuitem"]')].find((node) =>
        node.textContent?.startsWith(__("DimensionsPanel.MinimumHeight")),
      ),
    );
    await escape();
    expect(attrs().aspectRatio).toBe("16/9");
    expect(attrs().minHeight).toBeNull();
    await history();
    expect(attrs().minHeight).toBe("430px");
    await change(minimum(), "350");
    expect(attrs().aspectRatio).toBeNull();
    expect(attrs().minHeight).toBe("350px");
    await history();
    expect(attrs().aspectRatio).toBe("16/9");
    await click(toolbar.querySelector('[aria-label="' + __("Cover.FullHeight") + '"]'));
    expect(attrs().aspectRatio).toBeNull();
    expect(attrs().minHeight).toBe("100vh");
    await history();
    expect(attrs().aspectRatio).toBe("16/9");
    expect(attrs().minHeight).toBe("430px");
    await menu(".npe-dimensions");
    await click(item(__("GallerySettings.AspectRatio")));
    await escape();
    expect(attrs().aspectRatio).toBeNull();
    expect(minimum().value).toBe("430");
    await menu(".npe-dimensions");
    await click(item(__("GallerySettings.AspectRatio")));
    await escape();
    await change(ratioSelect(), "4/3");
    await act(() => {
      canvas.view.dispatch(
        canvas.view.state.tr.setNodeAttribute(found().pos, BINDINGS_ATTR, {
          aspectRatio: { source: "test/value" },
        }),
      );
    });
    await refresh();
    expect(ratioSelect().disabled).toBe(true);
    expect(minimum().disabled).toBe(true);
    expect(
      toolbar.querySelector<HTMLButtonElement>('[aria-label="' + __("Cover.FullHeight") + '"]')!
        .disabled,
    ).toBe(true);
    await act(() => {
      canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(found().pos, BINDINGS_ATTR, {}));
    });
    await refresh();
    await select("g");
    await act(() =>
      patch(
        {
          fontFamily: "serif",
          fontWeight: "700",
          fontStyle: "italic",
          lineHeight: "1.8",
          textTransform: "uppercase",
          textDecoration: "underline",
          letterSpacing: "2px",
          gradient: "dawn",
          customPaddingTop: "2em",
          border: { width: "3px" },
        },
        true,
      ),
    );
    await refresh();
    await copyStyles(store, [{ ...found(), id: "g" }], () => {});
    await select("column");
    await act(() => pasteStyles(store, [{ ...found(), id: "column" }], () => {}));
    await refresh();
    expect(attrs().customPaddingTop).toBe("2em");
    for (const [name, expected] of Object.entries({
      fontFamily: "serif",
      fontWeight: "700",
      fontStyle: "italic",
      lineHeight: "1.8",
      textTransform: "uppercase",
      textDecoration: "underline",
      letterSpacing: "2px",
    }))
      expect(attrs()[name]).toBe(expected);
    expect(attrs().fontFamily).toBe("serif");
    expect(attrs().gradient).toBe("dawn");
    expect(attrs().border.width).toBe("3px");
    expect(attrs("p").fontWeight).toBeNull();
    expect(attrs("cp").fontFamily).toBeNull();
    await select("g");
    await menu(".npe-layout");
    await act(() => canvas.view.setProps({ editable: () => false }));
    await refresh();
    expect(document.querySelector('[role="menu"]')).toBeNull();
    expect(
      [
        ...sidebar.querySelectorAll<HTMLButtonElement | HTMLInputElement>(
          ".npe-layout button, .npe-layout input",
        ),
      ].every((node) => node.disabled),
    ).toBe(true);
    await act(() => canvas.view.setProps({ editable: () => true }));
    await select("cover");
    const cover = host.querySelector(".np-cover")!;
    const inner = cover.querySelector(".np-cover__inner")!;
    expect(cover.className).not.toContain("is-layout-");
    expect(inner.className).toContain("is-layout-");
    expect(cover.querySelector(".np-cover__overlay")?.closest(".np-cover__inner")).toBeNull();
    expect(cover.querySelector("img")?.closest(".np-cover__inner")).toBeNull();
    const serialized = JSON.stringify(canvas.getTree());
    canvas.setTree(JSON.parse(serialized));
    expect(JSON.stringify(canvas.getTree())).toBe(serialized);
  } finally {
    if (clipboard) Object.defineProperty(navigator, "clipboard", clipboard);
    else Reflect.deleteProperty(navigator, "clipboard");
    await act(() => {
      render(null, sidebar);
      render(null, toolbar);
    });
    canvas.destroy();
    host.remove();
    sidebar.remove();
    toolbar.remove();
  }
});

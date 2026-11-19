import { readFileSync } from "node:fs";
import { runInNewContext } from "node:vm";
import { allowsBlockTypes, permitsAllowedBlocks } from "./allowed-blocks";
import { finiteAttrs, finiteDefaultTab, finiteStructure, selectFiniteTab, toggleFinite } from "./finite";
import { DOMParser, DOMSerializer } from "prosemirror-model";
import { __, type Block } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { closeHistory, undo, undoDepth } from "prosemirror-history";
import { NodeSelection, TextSelection, type Command } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import canonicalAuthoring from "../../../../src/NetPress.Blocks/Core/authoring-supports.json";
import { layoutStyle } from "../schema/layout";
import { LayoutToolbar } from "../toolbar/LayoutToolbar";
import { SupportsPanels } from "../inspector/supports";
import { AdditionalBlockCss } from "../inspector/BlockAdvanced";
import { CoverInspector } from "../inspector/CoverInspector";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { BINDINGS_ATTR } from "../schema/schema";
import { spacingAttrs } from "../schema/spacing";
import { findById } from "../serialize/ids";
import { copyStyles, pasteStyles } from "../toolbar/styles";
import { CoverSegment } from "../toolbar/CoverControls";
import { createStore } from "../ui/store";
import { blockTarget, definitionOf, setBlockAttrs } from "./blocks";
import { createCanvas } from "./create";
import { canInsertChildren, canMoveBlock, canRemoveBlock } from "./locks";

it("容器、八类共享作者、图库表格与查询七块整场景：默认提示、双轴兼容、比例高度历史、布局隔离及真实样式往返", async () => {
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
  const defaultGrid: BlockDefinition = {
    ...plugin,
    name: "test/default-grid",
    attributes: { ...plugin.attributes, layout: { type: "object", default: { type: "grid", minimumColumnWidth: "180px" } } },
  };
  const canvas = createCanvas(host, {
    definitions: [...CORE_BLOCKS.map((definition) => definition.name === "core/gallery" ? {
      ...definition, styles: [...(definition.styles ?? []), { name: "host-gallery", label: "Host gallery" }],
    } : definition), plugin, ratioOnly, defaultGrid],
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
        {
          id: "list",
          type: "core/list",
          children: [
            {
              id: "item",
              type: "core/list-item",
              attrs: { text: 'Item <a href="/link">link</a>' },
              children: [
                {
                  id: "nested",
                  type: "core/list",
                  children: [
                    { id: "nested-item", type: "core/list-item", attrs: { text: "Nested" } },
                  ],
                },
              ],
            },
          ],
        },
        {
          id: "buttons",
          type: "core/buttons",
          children: [
            { id: "button", type: "core/button", attrs: { text: "Action", url: "/action" } },
          ],
        },
        { id: "video", type: "core/video", attrs: { src: "/video.mp4", caption: "Video caption" } },
        {
          id: "embed",
          type: "core/embed",
          attrs: { url: "https://example.com/watch", provider: "example" },
        },
        {
          id: "gallery", type: "core/gallery", attrs: { caption: "Gallery caption", columns: 2, style: "host-gallery" },
          children: [
            { id: "gallery-image", type: "core/image", attrs: { src: "/gallery.jpg", caption: "Image caption" } },
            { id: "gallery-image-two", type: "core/image", attrs: { src: "/gallery-two.jpg" } },
          ],
        },
        {
          id: "table", type: "core/table", attrs: {
            rows: [{ cells: ["Heading", "Value"] }, { cells: ["Cell", "<strong>2</strong>"] }],
            hasHeader: true, caption: "Table <strong>caption</strong>",
          },
        },
        {
          id: "query", type: "core/query", children: [
            { id: "post-template", type: "core/post-template", children: [
              { id: "query-post", type: "core/paragraph", attrs: { text: "Post template" } },
            ] },
            { id: "pagination", type: "core/query-pagination", children: [
              { id: "previous", type: "core/query-pagination-previous", attrs: { label: "Previous" } },
              { id: "numbers", type: "core/query-pagination-numbers" },
              { id: "next", type: "core/query-pagination-next", attrs: { label: "Next" } },
            ] },
            { id: "no-results", type: "core/query-no-results", children: [
              { id: "query-empty-message", type: "core/paragraph", attrs: { text: "Nothing found" } },
            ] },
          ],
        },
        { id: "empty-query", type: "core/query", children: [] },
        { id: "title", type: "core/site-title" },
        { id: "tagline", type: "core/site-tagline" },
        { id: "plugin", type: plugin.name, children: [] },
        { id: "ratioOnly", type: ratioOnly.name, children: [] },
        { id: "default-grid", type: defaultGrid.name, attrs: { layout: null }, children: [
          { id: "default-grid-child", type: "core/group", attrs: { gridSpan: { columnSpan: 2 } }, children: [] },
        ] },
        { id: "legacy", type: "core/paragraph", attrs: { text: "Legacy" } },
      ],
    },
  });
  const store = createStore(canvas, {
    apiBase: "/api", csrf: { header: "X-CSRF", token: "test" },
    user: { id: 1, name: "Author", capabilities: ["html:unfiltered"] },
    locale: "zh-CN", page: { url: "/editor", title: "Editor", pluginId: "test" },
  });
  store.setPalette({
    colors: [{ slug: "primary", name: "Primary", value: "#123456" }],
    gradients: [{ slug: "dawn", name: "Dawn", value: "linear-gradient(90deg,#123456,#ffffff)" }],
    spacing: [],
    fontSizes: [{ slug: "large", name: "Large", value: "24px" }],
    fontFamilies: [{ slug: "serif", name: "Serif", value: "serif" }],
  });
  let selected = "g",
    override: BlockDefinition | undefined;
  let section: "styles" | "advanced" = "styles";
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
        <>
        <SupportsPanels
          store={store}
          sidebar
          section={section}
          definition={definition}
          node={found().node}
          palette={store.palette}
          prefix="container"
          onChange={(name, value) => patch({ [name]: value })}
          onChangeMany={patch}
          announce={() => {}}
        />
        {section === "advanced" && ["gallery", "table", "query", "pagination", "previous", "numbers", "next", "no-results", "post-template"].includes(selected) && (
          <AdditionalBlockCss store={store} node={found().node} prefix="container"
            onChange={(name, value) => patch({ [name]: value })} />
        )}
        </>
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
      ) : ["query", "pagination", "post-template", "empty-query"].includes(selected) ? (
        <LayoutToolbar definition={definition} node={found().node}
          onChange={(layout) => patch({ layout })} onClose={() => {}} />
      ) : null,
      toolbar,
    );
  };
  const refresh = () => act(draw);
  const select = async (id: string) => {
    selected = id;
    override = undefined;
    section = "styles";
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
  const change = async (element: HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement, value: string) => {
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
        sidebar.querySelector('[aria-label="' + __("DimensionsPanel.Margin") + '"]') !== null,
      ).toBe(id !== "column");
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
    await click(
      [...document.querySelectorAll('[role="menuitem"]')].find((node) =>
        node.textContent?.startsWith(__("GallerySettings.AspectRatio")),
      ),
    );
    await escape();
    expect(attrs().aspectRatio).toBeNull();
    expect(minimum().value).toBe("430");
    expect(ratioSelect().value).toBe("auto");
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
    // 八类沿用同一画布和真实属性命令，逐个验证菜单、根样式与往返。
    const root = () => canvas.view.nodeDOM(found().pos) as HTMLElement;
    const toggle = async (panel: string, label: string) => {
      await menu(panel);
      await click(item(__(label)));
      await escape();
    };
    const paletteOption = () => document.querySelector('[role="option"][aria-label="Primary"]');
    const checkRootSpacing = (id: string) => {
      for (const kind of id === "embed" ? ["margin"] : ["padding", "margin"]) {
        const sides =
          id === "buttons" && kind === "margin"
            ? ["top", "bottom"]
            : ["top", "bottom", "left", "right"];
        // 原始 CSS 逐边核对固定期望，保证生成语义正确；真实浏览器四边布局留整批统一验收。
        const declarations =
          spacingAttrs(definitionOf(canvas.codec, found().node.type)!, attrs()).style?.split(";") ??
          [];
        sides.forEach((side, index) =>
          expect(declarations, `${id}/${kind}-${side} declaration`).toContain(
            `${kind}-${side}:${index + 11}px`,
          ),
        );
        // jsdom 的 cssstyle 会按声明插入顺序合并四边；同源参考声明隔离已独立复现的重排缺陷。
        const reference = document.createElement("div");
        reference.style.cssText = sides
          .map((side, index) => `${kind}-${side}:${index + 11}px`)
          .join(";");
        for (const side of sides)
          expect
            .soft(root().style.getPropertyValue(`${kind}-${side}`), `${id}/${kind}-${side}`)
            .toBe(reference.style.getPropertyValue(`${kind}-${side}`));
      }
    };
    const snapshots = new Map<string, Record<string, unknown>>();
    for (const id of ["item", "buttons", "video", "embed", "title", "tagline", "gallery", "table"]) {
      await select(id);
      const rich = !["video", "embed", "gallery"].includes(id);
      const appearance = () => id === "table" ? root().querySelector<HTMLElement>("table")! : root();
      const site = ["title", "tagline"].includes(id);
      const imageDOM = id === "gallery" ? canvas.view.nodeDOM(found("gallery-image").pos) : null;
      if (id === "table") {
        const choices = () => [...sidebar.querySelectorAll<HTMLInputElement>('input[name="container-style"]')];
        expect(choices().map((choice) => choice.value)).toEqual(["", "stripes"]);
        expect(choices()[0]!.checked).toBe(true);
        await click(choices()[1]!);
        expect(attrs().style).toBe("stripes");
        expect(root().classList.contains("is-style-stripes")).toBe(true);
        await click(choices()[0]!);
        expect(attrs().style).toBeNull();
        expect(root().classList.contains("is-style-stripes")).toBe(false);
      }
      expect(!!sidebar.querySelector(".npe-layout"), id).toBe(id === "buttons");
      expect(!!sidebar.querySelector("#container-fontSize"), id).toBe(rich);
      expect(sidebar.querySelector("#container-lineHeight"), id).toBeNull();
      expect(!!sidebar.querySelector(".npe-border__edges"), id).toBe(["buttons", "gallery", "table"].includes(id));
      expect(!!sidebar.querySelector(".npe-border__radius"), id).toBe(["buttons", "gallery"].includes(id));
      const spacing = (kind: string) =>
        sidebar.querySelector<HTMLElement>(
          `.npe-spacing-control[aria-label="${__(kind === "padding" ? "Announce.Padding" : "DimensionsPanel.Margin")}"]`,
        );
      expect(!!spacing("margin"), id).toBe(["buttons", "embed"].includes(id));
      expect(!!spacing("padding"), id).toBe(id === "buttons");
      if (id === "buttons") {
        expect(gapRows()).toHaveLength(2);
        await change(gapRows()[0]!, "6");
        await change(gapRows()[1]!, "9");
        expect(attrs().buttonGap).toEqual({ top: "6px", left: "9px" });
        expect(attrs().blockGap).toBeUndefined();
        expect(sidebar.querySelector("#container-textColor")).toBeNull();
      }
      if (id === "gallery") {
        expect(gapRows()).toHaveLength(2);
        expect(attrs().blockGap).toBeNull();
        expect(attrs().customBlockGap).toBeNull();
        expect(root().style.rowGap).toBe("");
        expect(sidebar.querySelector("#container-backgroundColor")).toBeNull();
        expect(sidebar.querySelector("#container-gradient")).toBeNull();
        expect(sidebar.querySelector("#container-textColor")).toBeNull();
        await change(gapRows()[0]!, "6");
        await change(gapRows()[1]!, "9");
        expect(attrs().blockGap).toEqual({ top: "6px", left: "9px" });
        expect(root().style.rowGap).toBe("6px");
        expect(root().style.columnGap).toBe("9px");
        expect.soft(root().className).toContain("is-style-host-gallery");
        expect(root().dataset.columns).toBe("2");
        expect(root().classList.contains("is-cropped")).toBe(true);
      }
      if (rich) {
        const typography = [
          ["fontFamily", "TypographyPanel.Font"],
          ["appearance", "TypographyPanel.Appearance"],
          ["lineHeight", "TypographyPanel.LineHeight"],
          ["letterSpacing", "TypographyPanel.LetterSpacing"],
          ["textDecoration", "TypographyPanel.Decoration"],
          ["textTransform", "TypographyPanel.LetterCase"],
          ...(site ? [["writingMode", "TypographyPanel.Orientation"]] : []),
        ];
        for (const [name, label] of typography) {
          expect(sidebar.querySelector(`#container-${name}`), `${id}/${name}`).toBeNull();
          await toggle('[aria-labelledby="container-typography-heading"]', label!);
          expect(sidebar.querySelector(`#container-${name}`), `${id}/${name}`).toBeTruthy();
        }
        await click(sidebar.querySelector('#container-fontSize [aria-label="Large"]'));
        await click(sidebar.querySelector("#container-fontFamily"));
        await click(document.querySelector('[role="option"]:last-child'));
        await click(sidebar.querySelector("#container-appearance"));
        await click(
          [...document.querySelectorAll('[role="option"]')].find(
            (node) => node.textContent === `${__("Main.Bold")} ${__("Main.Italic")}`,
          ),
        );
        await change(sidebar.querySelector<HTMLInputElement>("#container-lineHeight")!, "1.8");
        await change(sidebar.querySelector<HTMLInputElement>("#container-letterSpacing")!, "2");
        await click(
          sidebar.querySelector(
            `#container-textDecoration [aria-label="${__("TypographyPanel.Underline")}"]`,
          ),
        );
        await click(
          sidebar.querySelector(
            `#container-textTransform [aria-label="${__("TypographyPanel.Uppercase")}"]`,
          ),
        );
        if (site)
          await click(
            sidebar.querySelector(
              `#container-writingMode [aria-label="${__("TypographyPanel.Vertical")}"]`,
            ),
          );
        expect(attrs().fontSize).toBe("large");
        expect(attrs().fontFamily).toBe("serif");
        expect(attrs().fontWeight).toBe("700");
        expect(attrs().fontStyle).toBe("italic");
        expect(attrs().lineHeight).toBe("1.8");
        expect(attrs().letterSpacing).toBe("2px");
        expect(attrs().textDecoration).toBe("underline");
        expect(attrs().textTransform).toBe("uppercase");
        if (site) expect(attrs().writingMode).toBe("vertical-rl");
      }
      if (rich || id === "gallery") {
        await toggle('[aria-labelledby="container-background-heading"]', "GradientRow.Gradient");
        await click(sidebar.querySelector("#container-gradient"));
        await click(document.querySelector('[aria-label="Dawn"]'));
        await escape();
        expect(attrs().gradient).toBe("dawn");
        if (["item", "gallery"].includes(id))
          await toggle('[aria-labelledby="container-background-heading"]', "ColorRow.Color");
        await click(sidebar.querySelector("#container-backgroundColor"));
        await click(paletteOption());
        await escape();
        expect(attrs().backgroundColor).toBe("primary");
        if (!["buttons", "gallery"].includes(id)) {
          await click(sidebar.querySelector("#container-textColor"));
          await click(paletteOption());
          await escape();
          expect(attrs().textColor).toBe("primary");
        }
        if (!["buttons", "table"].includes(id)) await toggle(".npe-border", "Border.Title");
        if (!["buttons", "gallery", "table"].includes(id)) await toggle(".npe-border", "Border.Corners");
        await change(sidebar.querySelector<HTMLInputElement>("#container-border")!, "3");
        if (id !== "table") await change(sidebar.querySelector<HTMLInputElement>("#container-radius-all")!, "5");
        await click(sidebar.querySelector(".npe-border__color"));
        await click(paletteOption());
        await click(document.querySelector(`[aria-label="${__("Border.dashed")}"]`));
        await escape();
        expect(attrs().border).toEqual({
          width: "3px",
          color: "var:preset|color|primary",
          style: "dashed",
        });
        if (id !== "table") expect(attrs().borderRadius).toEqual({ all: "5px" });
        else expect(attrs().borderRadius).toBeUndefined();
      } else {
        expect(sidebar.querySelector(".npe-typography-panels .npe-typography")).toBeNull();
        expect(sidebar.querySelector(".npe-border")).toBeNull();
        await menu(".npe-dimensions");
        expect(item(__("DimensionsPanel.BlockSpacing"))).toBeFalsy();
        expect(!!item(__("Announce.Padding"))).toBe(id === "video");
        await escape();
      }
      for (const kind of id === "embed" ? ["margin"] : ["padding", "margin"]) {
        if (!spacing(kind))
          await toggle(
            ".npe-dimensions",
            kind === "padding" ? "Announce.Padding" : "DimensionsPanel.Margin",
          );
        await click(spacing(kind)?.querySelector(".npe-spacing-control__link"));
        const count = id === "buttons" && kind === "margin" ? 2 : 4;
        expect(
          spacing(kind)?.querySelectorAll('input[type="number"]'),
          `${id}/${kind}`,
        ).toHaveLength(count);
        const sides =
          id === "buttons" && kind === "margin"
            ? ["Top", "Bottom"]
            : ["Top", "Bottom", "Left", "Right"];
        for (let index = 0; index < sides.length; index++) {
          await change(
            spacing(kind)!.querySelectorAll<HTMLInputElement>('input[type="number"]')[index]!,
            String(index + 11),
          );
          expect(attrs()[`custom${kind === "padding" ? "Padding" : "Margin"}${sides[index]}`]).toBe(
            `${index + 11}px`,
          );
        }
      }
      section = "advanced";
      await refresh();
      const advanced = sidebar.querySelector("details")!;
      expect(advanced.open).toBe(false);
      await click(advanced.querySelector("summary"));
      await change(sidebar.querySelector<HTMLInputElement>("#container-anchor")!, `anchor-${id}`);
      expect.soft(root().id, `${id}/anchor`).toBe(`anchor-${id}`);
      if (["gallery", "table"].includes(id)) {
        await change(sidebar.querySelector<HTMLInputElement>("#container-class")!, `author-${id}`);
        await change(sidebar.querySelector<HTMLTextAreaElement>("#container-custom-css")!, "opacity:.8");
        expect.soft(appearance().style.opacity, `${id}/css`).toBe("0.8");
        expect.soft(appearance().className, `${id}/css-class`).toContain("has-custom-css");
        expect.soft(root().className).toContain(`author-${id}`);
        if (id === "table") {
          expect.soft(root().style.opacity).toBe("");
          expect.soft(root().className).not.toContain("has-custom-css");
          expect.soft(appearance().className).not.toContain("author-table");
          await act(() => patch({ align: "wide" }, true));
          expect.soft(root().className).toContain("alignwide");
          expect.soft(appearance().className).not.toContain("alignwide");
        }
      }
      section = "styles";
      await refresh();
      const before = attrs().customMarginTop;
      await act(() => patch({ customMarginTop: "31px" }, true));
      await refresh();
      expect.soft(root().style.marginTop, `${id}/marginTop`).toBe("31px");
      await history();
      expect(attrs().customMarginTop).toBe(before);
      expect.soft(root().style.marginTop, `${id}/marginTop`).toBe(before);
      expect.soft(root().style.paddingTop, `${id}/paddingTop`).toBe(id === "embed" ? "" : "11px");
      checkRootSpacing(id);
      if (rich) {
        expect(root().style.fontSize).toBe("var(--np-font-size-large)");
        expect(root().style.fontFamily).toBe("var(--np-font-family-serif)");
        expect(root().style.fontWeight).toBe("700");
        expect(root().style.fontStyle).toBe("italic");
        expect(root().style.textTransform).toBe("uppercase");
        expect(root().style.textDecoration).toBe("underline");
        if (site) expect(root().style.writingMode).toBe("vertical-rl");
        expect(root().style.lineHeight).toBe("1.8");
        expect(root().style.letterSpacing).toBe("2px");
        expect(appearance().style.borderWidth).toBe("3px");
        expect(appearance().style.borderStyle).toBe("dashed");
        expect(appearance().style.borderRadius).toBe(id === "table" ? "" : "5px");
        expect(appearance().className).toContain("has-primary-border-color");
        expect(appearance().className).toContain("has-dawn-gradient-background");
        expect(appearance().className).toContain("has-primary-background-color");
        if (id !== "buttons") expect(appearance().className).toContain("has-primary-color");
        await toggle(
          '[aria-labelledby="container-typography-heading"]',
          "TypographyPanel.LineHeight",
        );
        expect(attrs().lineHeight).toBeNull();
        expect(sidebar.querySelector("#container-lineHeight")).toBeNull();
        await toggle(
          '[aria-labelledby="container-typography-heading"]',
          "TypographyPanel.LineHeight",
        );
        await change(sidebar.querySelector<HTMLInputElement>("#container-lineHeight")!, "1.8");
        if (site || id === "table") {
          await click(
            sidebar.querySelector(`[aria-label="${__("TypographyPanel.SetCustomSize")}"]`),
          );
          await change(
            sidebar.querySelector<HTMLSelectElement>("#container-fontSize + select")!,
            "em",
          );
          await change(sidebar.querySelector<HTMLInputElement>("#container-fontSize")!, "2");
          expect(attrs().customFontSize).toBe("2em");
          expect(root().style.fontSize).toBe("var(--npe-font-size-2em,2em)");
        }
      }
      // 作者值留在当前根；嵌套列表、按钮、媒体和动态标题不重复写样式。
      for (const child of root().querySelectorAll<HTMLElement>(
        "li, .np-button, video, figcaption, h1, .np-site-tagline, .npe-gallery__item, .npe-gallery__item img",
      )) {
        expect(child.style.marginTop, `${id}/${child.localName}`).toBe("");
        expect(child.style.paddingTop, `${id}/${child.localName}`).toBe("");
        expect(["", ...(site ? ["inherit"] : [])], `${id}/${child.localName}`).toContain(
          child.style.lineHeight,
        );
        expect(child.style.borderWidth, `${id}/${child.localName}`).toBe("");
        expect(child.style.fontSize, `${id}/${child.localName}`).not.toBe("var(--npe-font-size-2em,2em)");
        expect(child.id).not.toBe(`anchor-${id}`);
      }
      if (id === "item") {
        expect(sidebar.querySelector(".npe-elements")).toBeTruthy();
        await toggle(".npe-elements", "Elements.Link");
        await click(sidebar.querySelector(".npe-elements__button"));
        await click(paletteOption());
        await escape();
        expect(attrs().elements.link.color.text).toBe("var:preset|color|primary");
        expect(attrs("nested-item").elements).toBeNull();
      }
      if (id === "table") {
        expect.soft(root().localName).toBe("figure");
        for (const property of ["color", "background-color", "border-width"])
          expect.soft(root().style.getPropertyValue(property), `table/outer/${property}`).toBe("");
        for (const property of ["font-size", "font-family", "font-weight", "font-style", "line-height", "letter-spacing", "text-decoration", "text-transform"]) {
          expect.soft(appearance().style.getPropertyValue(property), `table/inner/${property}`).toBe("");
          expect.soft(root().querySelector<HTMLElement>("figcaption")!.style.getPropertyValue(property), `table/caption/${property}`).toBe("");
        }
        for (const property of ["color", "background-color", "border-color", "border-width", "border-style"])
          expect.soft(root().querySelector<HTMLElement>("figcaption")!.style.getPropertyValue(property), `table/caption/${property}`).toBe("");
        expect.soft(root().style.fontSize).toBe("var(--npe-font-size-2em,2em)");
        expect.soft(root().querySelectorAll('[style*="--npe-font-size-2em"]')).toHaveLength(0);
        expect.soft(appearance().style.marginTop).toBe("");
        expect.soft(appearance().style.paddingTop).toBe("");
        expect.soft(appearance().id).toBe("");
        expect.soft(root().querySelector("figcaption [role=textbox]")?.innerHTML).toBe("Table <strong>caption</strong>");
        await act(() => patch({ caption: '<img src="x" onerror="alert(1)"><script>alert(1)</script>Safe' }, true));
        expect.soft(root().querySelector("figcaption img, figcaption script")).toBeNull();
        await history();
        expect.soft(attrs().caption).toBe("Table <strong>caption</strong>");
        const dom = document.createElement("div");
        dom.appendChild(DOMSerializer.fromSchema(canvas.view.state.schema).serializeNode(found().node));
        const parsed = DOMParser.fromSchema(canvas.view.state.schema).parse(dom).firstChild!;
        expect.soft(parsed.attrs.hasHeader).toBe(true);
        expect.soft(parsed.attrs.caption).toBe("Table <strong>caption</strong>");
        expect.soft(parsed.childCount).toBe(2);
        expect.soft(parsed.textContent).toBe("HeadingValueCell2");
        const legacy = document.createElement("div");
        legacy.innerHTML = '<table><caption>Legacy <em>caption</em></caption><thead><tr><th>Header</th></tr></thead><tbody><tr><td>Cell</td></tr></tbody></table>';
        const old = DOMParser.fromSchema(canvas.view.state.schema).parse(legacy).firstChild!;
        expect.soft(old.attrs.caption).toBe("Legacy <em>caption</em>");
        expect.soft(old.attrs.hasHeader).toBe(true);
        expect.soft(old.childCount).toBe(2);
        expect.soft(old.textContent).toBe("HeaderCell");
      }
      if (id === "gallery") {
        expect.soft(root().className).toContain("has-dawn-gradient-background");
        expect.soft(root().className).toContain("has-primary-background-color");
        expect.soft(root().className).toContain("has-primary-border-color");
        expect.soft(root().style.borderWidth).toBe("3px");
        expect.soft(root().style.borderRadius).toBe("5px");
        expect.soft(attrs("gallery-image").src).toBe("/gallery.jpg");
        expect.soft(root().querySelectorAll(".npe-gallery__item")).toHaveLength(2);
        expect.soft(canvas.view.nodeDOM(found("gallery-image").pos)).toBe(imageDOM);
        expect.soft(root().classList.contains("ProseMirror-selectednode")).toBe(true);
      }
      snapshots.set(id, { ...attrs() });
      await copyStyles(store, [{ ...found(), id }], () => {});
      const styleNames = [
        "customCss",
        "fontSize",
        "customFontSize",
        "fontFamily",
        "fontWeight",
        "fontStyle",
        "lineHeight",
        "letterSpacing",
        "textDecoration",
        "textTransform",
        "writingMode",
        "backgroundColor",
        "customBackgroundColor",
        "textColor",
        "customTextColor",
        "gradient",
        "customGradient",
        "border",
        "borderRadius",
        "elements",
        "buttonGap",
        "blockGap",
        "customBlockGap",
        ...["Padding", "Margin"].flatMap((kind) =>
          ["Top", "Bottom", "Left", "Right"].map((side) => `custom${kind}${side}`),
        ),
      ];
      await act(() =>
        patch(
          Object.fromEntries(
            styleNames.filter((name) => name in attrs()).map((name) => [name, null]),
          ),
          true,
        ),
      );
      expect.soft(root().style.marginTop, `${id}/marginTop`).toBe("");
      if (["gallery", "table"].includes(id)) {
        expect.soft(appearance().style.opacity).toBe("");
        expect.soft(appearance().className).not.toContain("has-custom-css");
        if (id === "gallery") {
          expect.soft(root().style.rowGap).toBe("");
          expect.soft(root().style.columnGap).toBe("");
        }
        await act(() => pasteStyles(createStore(canvas, null), [{ ...found(), id }], () => {}));
        expect.soft(attrs().customCss).toBeNull();
      }
      await act(() => pasteStyles(store, [{ ...found(), id }], () => {}));
      await refresh();
      expect(attrs()).toEqual(snapshots.get(id));
      if (["gallery", "table"].includes(id)) {
        expect.soft(appearance().style.opacity).toBe("0.8");
        expect.soft(appearance().className).toContain("has-custom-css");
      }
    }
    const savedSix = JSON.stringify(canvas.getTree());
    await act(() => canvas.setTree(JSON.parse(savedSix)));
    expect(JSON.stringify(canvas.getTree())).toBe(savedSix);
    for (const [id, expected] of snapshots) {
      await select(id);
      expect(attrs(), id).toEqual(expected);
      expect.soft(root().id, `${id}/anchor`).toBe(`anchor-${id}`);
      expect.soft(root().style.marginTop, `${id}/marginTop`).toBe("11px");
      checkRootSpacing(id);
      if (["gallery", "table"].includes(id)) {
        const inner = id === "table" ? root().querySelector<HTMLElement>("table")! : root();
        expect.soft(inner.style.opacity).toBe("0.8");
        expect.soft(root().className).toContain(`author-${id}`);
        if (id === "gallery") {
          expect.soft(root().style.rowGap).toBe("6px");
          expect.soft(root().style.columnGap).toBe("9px");
          expect.soft(attrs("gallery-image").src).toBe("/gallery.jpg");
        } else {
          expect.soft(root().style.opacity).toBe("");
          expect.soft(root().className).toContain("alignwide");
          expect.soft(root().querySelector("figcaption [role=textbox]")?.innerHTML).toBe("Table <strong>caption</strong>");
        }
      }
      if (!["video", "embed", "gallery"].includes(id)) {
        const appearance = () => id === "table" ? root().querySelector<HTMLElement>("table")! : root();
        expect(root().style.fontSize).toBe(
          ["title", "tagline", "table"].includes(id) ? "var(--npe-font-size-2em,2em)" : "var(--np-font-size-large)",
        );
        if (id === "table") {
          expect.soft(appearance().style.fontSize).toBe("");
          expect.soft(root().querySelectorAll('[style*="--npe-font-size-2em"]')).toHaveLength(0);
        }
        expect(appearance().style.borderWidth).toBe("3px");
        expect(appearance().style.borderStyle).toBe("dashed");
        expect(appearance().style.borderRadius).toBe(id === "table" ? "" : "5px");
        expect(appearance().className).toContain("has-dawn-gradient-background");
      }
    }
    // 查询家族仍属于同一作者场景，直接使用 canonical 投影的真实离线后备。
    expect.soft(CORE_BLOCKS).toHaveLength(107);
    const queryIds = ["query", "pagination", "previous", "numbers", "next", "no-results", "post-template"];
    const querySnapshots = new Map<string, Record<string, unknown>>();
    const queryAppearance = () => selected === "post-template"
      ? root().querySelector<HTMLElement>("ul.np-post-template")! : root();
    for (const id of queryIds) {
      await select(id);
      const definition = definitionOf(canvas.codec, found().node.type)!;
      const declaration = canonicalAuthoring[definition.name as keyof typeof canonicalAuthoring];
      expect.soft(definition.supports, `${id}/canonical`).toMatchObject(declaration);
      const rich = id !== "query";
      const defaults = definition.supports?.defaultControls;
      expect.soft(!!sidebar.querySelector(".npe-layout"), `${id}/layout`).toBe(
        ["query", "pagination", "post-template"].includes(id),
      );
      expect.soft(!!sidebar.querySelector("#container-fontSize"), `${id}/font default`).toBe(
        defaults?.typography?.includes("fontSize") === true,
      );
      for (const [field, control] of [["background", "backgroundColor"], ["text", "textColor"]])
        expect.soft(!!sidebar.querySelector(`#container-${control}`), `${id}/${field} default`).toBe(
          defaults?.color?.includes(field!) === true,
        );
      expect.soft(sidebar.querySelector("#container-lineHeight"), `${id}/line-height hidden`).toBeNull();
      expect.soft(sidebar.querySelector(".npe-border__edges"), `${id}/border hidden`).toBeNull();
      expect.soft(sidebar.querySelector(".npe-spacing-control:not(.npe-flex-item, .npe-gap-control)"), `${id}/spacing hidden`).toBeNull();
      expect.soft(!!sidebar.querySelector(".npe-gap-control"), `${id}/gap default`).toBe(
        defaults?.spacing?.includes("blockGap") === true,
      );
      if (["pagination", "no-results"].includes(id))
        expect.soft(definition.supports?.align, `${id}/align`).toEqual(["left", "center", "right", "wide", "full"]);
      if (id === "pagination") {
        expect.soft(attrs().layout).toEqual({ type: "flex" });
        expect.soft(root().className).toContain("is-layout-flex");
        expect.soft(sidebar.querySelector("#container-orientation-label")).toBeTruthy();
        expect.soft(toolbar.querySelectorAll("button").length).toBeGreaterThan(0);
        expect.soft(sidebar.querySelector(".npe-layout__variations")).toBeNull();
      }
      if (id === "numbers") {
        expect.soft(attrs().midSize).toBe(2);
        expect.soft(root().querySelector('[aria-current="page"]')?.textContent).toBe("3");
        expect.soft(root().querySelectorAll(".page-numbers")).toHaveLength(7);
      }
      if (["previous", "next"].includes(id)) {
        expect.soft(root().localName).toBe("a");
        expect.soft(root().hasAttribute("href")).toBe(false);
      }
      if (rich) {
        const typography = [
          ["fontFamily", "TypographyPanel.Font"], ["appearance", "TypographyPanel.Appearance"],
          ["lineHeight", "TypographyPanel.LineHeight"], ["letterSpacing", "TypographyPanel.LetterSpacing"],
          ["textDecoration", "TypographyPanel.Decoration"], ["textTransform", "TypographyPanel.LetterCase"],
        ];
        await menu('[aria-labelledby="container-typography-heading"]');
        for (const [, label] of typography) expect.soft(item(__(label!)), `${id}/${label}`).toBeTruthy();
        expect.soft(item(__("TypographyPanel.Orientation")), `${id}/no writing mode`).toBeFalsy();
        await escape();
        for (const [name, label] of typography) {
          if (!sidebar.querySelector(`#container-${name}`))
            await toggle('[aria-labelledby="container-typography-heading"]', label!);
        }
        await click(sidebar.querySelector('#container-fontSize [aria-label="Large"]'));
        await click(sidebar.querySelector("#container-fontFamily"));
        await click(document.querySelector('[role="option"]:last-child'));
        await click(sidebar.querySelector("#container-appearance"));
        await click([...document.querySelectorAll('[role="option"]')].find(
          (node) => node.textContent === `${__("Main.Bold")} ${__("Main.Italic")}`,
        ));
        await change(sidebar.querySelector<HTMLInputElement>("#container-lineHeight")!, "1.8");
        await change(sidebar.querySelector<HTMLInputElement>("#container-letterSpacing")!, "2");
        await click(sidebar.querySelector(`#container-textDecoration [aria-label="${__("TypographyPanel.Underline")}"]`));
        await click(sidebar.querySelector(`#container-textTransform [aria-label="${__("TypographyPanel.Uppercase")}"]`));
        if (!sidebar.querySelector("#container-gradient"))
          await toggle('[aria-labelledby="container-background-heading"]', "GradientRow.Gradient");
        await click(sidebar.querySelector("#container-gradient"));
        await click(document.querySelector('[aria-label="Dawn"]'));
        await escape();
        if (!sidebar.querySelector("#container-backgroundColor"))
          await toggle('[aria-labelledby="container-background-heading"]', "ColorRow.Color");
        await click(sidebar.querySelector("#container-backgroundColor"));
        await click(paletteOption());
        await escape();
        if (["pagination", "no-results", "post-template"].includes(id)) {
          if (!sidebar.querySelector("#container-textColor"))
            await toggle('[aria-labelledby="container-typography-heading"]', "ColorRow.Color");
          await click(sidebar.querySelector("#container-textColor"));
          await click(paletteOption());
          await escape();
          if (!sidebar.querySelector(".npe-elements__button")) await toggle(".npe-elements", "Elements.Link");
          await click(sidebar.querySelector(".npe-elements__button"));
          await click(paletteOption());
          await escape();
          expect.soft(attrs().elements.link.color.text, `${id}/link`).toBe("var:preset|color|primary");
        } else {
          expect.soft(sidebar.querySelector("#container-textColor"), `${id}/text disabled`).toBeNull();
          expect.soft(sidebar.querySelector(".npe-elements"), `${id}/link disabled`).toBeNull();
        }
        const styled = queryAppearance();
        for (const [name, value] of Object.entries({
          fontSize: "var(--np-font-size-large)", fontFamily: "var(--np-font-family-serif)",
          fontWeight: "700", fontStyle: "italic", lineHeight: "1.8", letterSpacing: "2px",
          textDecoration: "underline", textTransform: "uppercase",
        })) expect.soft(styled.style[name as keyof CSSStyleDeclaration], `${id}/${name}`).toBe(value);
        expect.soft(styled.className, `${id}/gradient`).toContain("has-dawn-gradient-background");
        expect.soft(styled.className, `${id}/background`).toContain("has-primary-background-color");
        await act(() => canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(found().pos, BINDINGS_ATTR, {
          lineHeight: { source: "test/value" },
        })));
        await refresh();
        expect.soft(sidebar.querySelector<HTMLInputElement>("#container-lineHeight")?.disabled, `${id}/binding`).toBe(true);
        await act(() => canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(found().pos, BINDINGS_ATTR, {})));
        await refresh();
        await act(() => patch({ lineHeight: "2.3" }, true));
        expect.soft(queryAppearance().style.lineHeight, `${id}/history before`).toBe("2.3");
        await history();
        expect.soft(queryAppearance().style.lineHeight, `${id}/history after`).toBe("1.8");
      }
      if (id === "post-template") {
        expect.soft(queryAppearance().className).toContain("is-layout-flow");
        const flow = layoutStyle(definition, attrs())!;
        expect.soft(flow.css).toContain("--np-parent-block-gap:var(--np-post-template-gap,1.25em)");
        expect.soft(attrs().customBlockGap).toBeNull();
        await toggle(".npe-border", "Border.Title");
        await toggle(".npe-border", "Border.Corners");
        await change(sidebar.querySelector<HTMLInputElement>("#container-border")!, "3");
        await change(sidebar.querySelector<HTMLInputElement>("#container-radius-all")!, "5");
        await click(sidebar.querySelector(".npe-border__color"));
        await click(paletteOption());
        await click(document.querySelector(`[aria-label="${__("Border.dashed")}"]`));
        await escape();
        expect.soft(queryAppearance().style.borderWidth).toBe("3px");
        expect.soft(queryAppearance().style.borderStyle).toBe("dashed");
        expect.soft(queryAppearance().style.borderRadius).toBe("5px");
        expect.soft(queryAppearance().className).toContain("has-primary-border-color");
        for (const [kind, label] of [["padding", "Announce.Padding"], ["margin", "DimensionsPanel.Margin"]]) {
          await toggle(".npe-dimensions", label!);
          const spacing = sidebar.querySelector(`.npe-spacing-control[aria-label="${__(label!)}"]`)!;
          await click(spacing.querySelector(".npe-spacing-control__link"));
          expect.soft(spacing.querySelectorAll('input[type="number"]')).toHaveLength(4);
          for (let index = 0; index < 4; index++) {
            const current = sidebar.querySelector(`.npe-spacing-control[aria-label="${__(label!)}"]`)!;
            await change(current.querySelectorAll<HTMLInputElement>('input[type="number"]')[index]!, String(index + 11));
          }
          expect.soft(queryAppearance().style.getPropertyValue(`${kind}-top`)).toBe("11px");
        }
        await act(() => patch({ layout: { type: "grid", columnCount: 3 } }, true));
        await refresh();
        expect.soft(queryAppearance().className).toContain("is-layout-grid");
        expect.soft(layoutStyle(definition, attrs())?.css).toContain("repeat(3,minmax(0,1fr))");
        expect.soft(layoutStyle(definition, attrs())?.css).toContain("gap:var(--np-post-template-gap,1.25em)");
        expect.soft(root().className).not.toContain("is-layout-grid");
        expect.soft(root().style.fontSize).toBe("");
        expect.soft(root().querySelector("li")?.style.fontSize).toBe("");
        const beforeRead = JSON.stringify(canvas.getTree());
        await refresh();
        expect.soft(JSON.stringify(canvas.getTree()), "post-template/read without write").toBe(beforeRead);
        await act(() => patch({ customBlockGap: "2em" }, true));
        expect.soft(layoutStyle(definition, attrs())?.css).toContain("gap:2em");
        await act(() => canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(found().pos, BINDINGS_ATTR, {
          customBlockGap: { source: "test/value" }, layout: { source: "test/value" },
        })));
        await refresh();
        expect.soft([...gapRows()].every((input) => input.disabled), "post-template/gap binding").toBe(true);
        expect.soft([...sidebar.querySelectorAll<HTMLButtonElement | HTMLInputElement>(".npe-layout button, .npe-layout input")]
          .every((input) => input.disabled), "post-template/grid binding").toBe(true);
        await act(() => canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(found().pos, BINDINGS_ATTR, {})));
        await refresh();
      }
      section = "advanced";
      await refresh();
      await click(sidebar.querySelector("details summary"));
      await change(sidebar.querySelector<HTMLInputElement>("#container-anchor")!, `anchor-${id}`);
      await change(sidebar.querySelector<HTMLInputElement>("#container-class")!, `author-${id}`);
      await change(sidebar.querySelector<HTMLTextAreaElement>("#container-custom-css")!, "opacity:.8");
      expect.soft(queryAppearance().style.opacity, `${id}/author CSS`).toBe("0.8");
      expect.soft(queryAppearance().className, `${id}/author CSS class`).toContain("has-custom-css");
      expect.soft(queryAppearance().id, `${id}/anchor`).toBe(`anchor-${id}`);
      expect.soft(queryAppearance().className, `${id}/class`).toContain(`author-${id}`);
      section = "styles";
      await refresh();
      querySnapshots.set(id, { ...attrs() });
      await copyStyles(store, [{ ...found(), id }], () => {});
      const names = ["customCss", "layout", "fontSize", "fontFamily", "fontWeight", "fontStyle", "lineHeight", "letterSpacing",
        "textDecoration", "textTransform", "gradient", "backgroundColor", "textColor", "elements", "border", "borderRadius", "customBlockGap",
        ...["Padding", "Margin"].flatMap((kind) => ["Top", "Bottom", "Left", "Right"].map((side) => `custom${kind}${side}`))];
      await act(() => patch(Object.fromEntries(names.filter((name) => name in attrs()).map((name) => [name, null])), true));
      await act(() => pasteStyles(store, [{ ...found(), id }], () => {}));
      expect.soft(attrs(), `${id}/style roundtrip`).toEqual(querySnapshots.get(id));
    }
    await select("pagination");
    await act(() => patch({ layout: null }, true));
    await refresh();
    expect.soft(attrs().layout).toBeNull();
    expect.soft(root().className).toContain("is-layout-flex");
    expect.soft(sidebar.querySelector("#container-orientation-label"), "pagination/null uses flex panel").toBeTruthy();
    expect.soft(toolbar.querySelectorAll("button")).toHaveLength(2);
    const defaultRead = JSON.stringify(canvas.getTree());
    const defaultDepth = undoDepth(canvas.view.state);
    await refresh();
    expect.soft(JSON.stringify(canvas.getTree())).toBe(defaultRead);
    expect.soft(undoDepth(canvas.view.state)).toBe(defaultDepth);
    await click(toolbar.querySelector(`[aria-label="${__("LayoutToolbar.ChangeItemsJustification")}"]`));
    await click([...document.querySelectorAll('[role="menuitemradio"]')].find(
      (node) => node.getAttribute("aria-checked") === "false",
    ));
    expect.soft(attrs().layout?.type, "pagination/toolbar starts with effective flex").toBe("flex");
    expect.soft(root().className).toContain("is-layout-flex");
    await act(() => patch({ layout: null }, true));
    await refresh();
    await act(() => canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(found().pos, BINDINGS_ATTR, { layout: { source: "test/value" } })));
    await refresh();
    expect.soft([...sidebar.querySelectorAll<HTMLButtonElement>(".npe-layout button")].every((button) => button.disabled)).toBe(true);
    expect.soft([...toolbar.querySelectorAll<HTMLButtonElement>("button")].every((button) => button.disabled)).toBe(true);
    await act(() => canvas.view.dispatch(canvas.view.state.tr.setNodeAttribute(found().pos, BINDINGS_ATTR, {})));
    querySnapshots.set("pagination", { ...attrs() });
    for (const id of ["query", "empty-query"]) {
      await select(id);
      await act(() => patch({ layout: { type: "grid", columnCount: 3 } }, true));
      await refresh();
      const content = root().querySelector<HTMLElement>(".npe-query-block__content")!;
      const starter = root().querySelector<HTMLElement>(".npe-query-block__starter")!;
      expect.soft(root().className, `${id}/chrome layout isolation`).not.toContain("is-layout-");
      expect.soft(content.className).toContain("is-layout-grid");
      expect.soft(starter.className).not.toContain("is-layout-");
      expect.soft(content.hidden).toBe(id === "empty-query");
      expect.soft(content.style.display).toBe(id === "empty-query" ? "none" : "");
      if (id === "empty-query") {
        await act(() => patch({ layout: { type: "flex" } }, true));
        expect.soft(content.className).toContain("is-layout-flex");
        expect.soft(content.hidden).toBe(true);
        expect.soft(content.style.display).toBe("none");
        expect.soft(root().className).not.toContain("is-layout-");
        expect.soft(starter.className).not.toContain("is-layout-");
      }
      if (id === "query") querySnapshots.set(id, { ...attrs() });
    }
    // 清空布局的宿主默认网格仍要为子项生成跨度规则，不能直接读取 null 父属性。
    await select("default-grid");
    expect(attrs().layout).toBeNull();
    expect(root().className).toContain("is-layout-grid");
    const gridRules = host.querySelector<HTMLStyleElement>("style[data-np-layout]")!.textContent!;
    expect(gridRules).toContain("min(180px,100%)");
    expect(gridRules).toContain("grid-column:span 2");
    expect(gridRules).toContain("2 * 180px + 1 * 24px");
    const savedQuery = JSON.stringify(canvas.getTree());
    await act(() => canvas.setTree(JSON.parse(savedQuery)));
    expect.soft(JSON.stringify(canvas.getTree())).toBe(savedQuery);
    for (const [id, snapshot] of querySnapshots) {
      await select(id);
      expect.soft(attrs(), `${id}/reopen`).toEqual(snapshot);
      expect.soft(queryAppearance().style.opacity, `${id}/reopen CSS`).toBe("0.8");
      expect.soft(queryAppearance().id, `${id}/reopen anchor`).toBe(`anchor-${id}`);
      expect.soft(queryAppearance().className, `${id}/reopen class`).toContain(`author-${id}`);
      if (id !== "query") {
        expect.soft(queryAppearance().style.lineHeight, `${id}/reopen style`).toBe("1.8");
        expect.soft(queryAppearance().className, `${id}/reopen gradient`).toContain("has-dawn-gradient-background");
      }
    }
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
    const finiteHost = document.body.appendChild(document.createElement("div"));
    const finite = createCanvas(finiteHost, { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [
      { id: "finite-details", type: "core/details", attrs: { summary: "摘要", allowedBlocks: ["core/paragraph"] }, children: [{ id: "finite-details-body", type: "core/paragraph", attrs: { text: "正文" } }] },
      { id: "finite-tabs", type: "core/tabs", children: [{ id: "finite-list", type: "core/tab-list", attrs: { tabs: [{ label: "第一项" }, { label: "第二项" }] } }, { id: "finite-panels", type: "core/tab-panels", children: [{ id: "finite-first", type: "core/tab-panel", attrs: { label: "第一项" }, children: [{ id: "finite-one-body", type: "core/paragraph", attrs: { text: "第一正文" } }] }, { id: "finite-second", type: "core/tab-panel", attrs: { label: "第二项" }, children: [{ id: "finite-two-body", type: "core/paragraph", attrs: { text: "第二正文" } }] }] }] },
      { id: "finite-accordion", type: "core/accordion", attrs: { backgroundImage: { url: "/finite.jpg", id: 3 }, backgroundSize: "contain", backgroundPosition: "25% 75%", backgroundRepeat: "no-repeat", backgroundAttachment: "fixed" }, children: [{ id: "finite-item", type: "core/accordion-item", children: [{ id: "finite-item-heading", type: "core/accordion-heading", attrs: { title: "标题", level: 3 } }, { id: "finite-item-panel", type: "core/accordion-panel", attrs: { allowedBlocks: [] }, children: [{ id: "finite-panel-existing", type: "core/paragraph", attrs: { text: "已有限制正文" } }] }] }] },
    ] } });
    try {
      const details = findById(finite.view.state.doc, "finite-details")!;
      const panel = findById(finite.view.state.doc, "finite-item-panel")!;
      const paragraph = finite.schema.nodes.core_paragraph!;
      const heading = finite.schema.nodes.core_heading!;
      expect(allowsBlockTypes(details.node, [paragraph])).toBe(true);
      expect(allowsBlockTypes(details.node, [heading])).toBe(false);
      expect(allowsBlockTypes(panel.node, [paragraph])).toBe(false);
      expect(permitsAllowedBlocks(finite.view.state.tr.insert(details.pos + details.node.nodeSize - 1, heading.create({ id: "finite-forbidden" }, finite.schema.text("不新增"))), finite.view.state)).toBe(false);
      expect(permitsAllowedBlocks(finite.view.state.tr.insertText("仍可编辑", panel.pos + 2), finite.view.state)).toBe(true);
      expect(finite.getTree().blocks[2]!.children![0]!.children![1]!.children![0]!.id).toBe("finite-panel-existing");
      const accordionElement = finiteHost.querySelector<HTMLElement>(".wp-block-accordion")!;
      expect(accordionElement.style.backgroundImage).toContain("/finite.jpg");
      expect(accordionElement.style.backgroundSize).toBe("contain");
      expect(accordionElement.style.backgroundAttachment).toBe("fixed");
      const summary = finiteHost.querySelector("summary");
      const before = JSON.stringify(finite.getTree());
      for (const id of ["finite-list", "finite-panels", "finite-item-heading", "finite-item-panel"]) {
        const { pos, node } = findById(finite.view.state.doc, id)!;
        expect(canMoveBlock(finite.view.state, pos)).toBe(false);
        expect(canRemoveBlock(finite.view.state, pos)).toBe(false);
        finite.view.dispatch(finite.view.state.tr.delete(pos, pos + node.nodeSize));
        expect(JSON.stringify(finite.getTree())).toBe(before);
      }
      const fixedTabs = findById(finite.view.state.doc, "finite-tabs")!;
      expect(canInsertChildren(finite.view.state, fixedTabs.pos)).toBe(false);
      const fixedList = findById(finite.view.state.doc, "finite-list")!;
      finite.view.dispatch(finite.view.state.tr.insert(fixedList.pos, fixedList.node.type.create({ id: "duplicate-list" })));
      expect(JSON.stringify(finite.getTree())).toBe(before);
      toggleFinite("finite-details")(finite.view.state, finite.view.dispatch, finite.view);
      selectFiniteTab("finite-tabs", 1)(finite.view.state, finite.view.dispatch, finite.view);
      expect(JSON.stringify(finite.getTree())).toBe(before);
      expect(finiteHost.querySelector("summary")).toBe(summary);
      expect(finiteStructure("finite-tabs", "before")(finite.view.state, finite.view.dispatch, finite.view)).toBe(true);
      const moved = finite.getTree().blocks[1]!;
      expect(moved.children![1]!.children!.map(item => item.id)).toEqual(["finite-second", "finite-first"]);
      expect(moved.attrs!.activeTabIndex).toBe(1);
      expect(moved.children![0]!.attrs!.tabs).toEqual([{ label: "第二项" }, { label: "第一项" }]);
      expect(undo(finite.view.state, finite.view.dispatch)).toBe(true);
      expect(JSON.stringify(finite.getTree())).toBe(before);
      selectFiniteTab("finite-tabs", 0)(finite.view.state, finite.view.dispatch, finite.view);
      expect(finiteStructure("finite-tabs", "add")(finite.view.state, finite.view.dispatch, finite.view)).toBe(true);
      expect(finite.getTree().blocks[1]!.children![0]!.attrs!.tabs).toEqual([{ label: "第一项" }, { label: "第二项" }, { label: "" }]);
      expect(undo(finite.view.state, finite.view.dispatch)).toBe(true);
      selectFiniteTab("finite-tabs", 0)(finite.view.state, finite.view.dispatch, finite.view);
      const labelList = findById(finite.view.state.doc, "finite-list")!;
      const labelEnd = labelList.pos + 2 + labelList.node.firstChild!.content.size;
      finite.view.dispatch(finite.view.state.tr.setSelection(TextSelection.create(finite.view.state.doc, labelEnd)));
      finite.view.dom.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true }));
      expect(finite.getTree().blocks[1]!.children![0]!.attrs!.tabs).toEqual([{ label: "第一项" }, { label: "" }, { label: "第二项" }]);
      expect(undo(finite.view.state, finite.view.dispatch)).toBe(true);
      expect(JSON.stringify(finite.getTree())).toBe(before);
      expect(finiteDefaultTab("finite-second", true)(finite.view.state, finite.view.dispatch, finite.view)).toBe(true);
      expect(finite.getTree().blocks[1]!.attrs!.activeTabIndex).toBe(1);
      expect(finiteDefaultTab("finite-second", false)(finite.view.state, finite.view.dispatch, finite.view)).toBe(true);
      expect(finite.getTree().blocks[1]!.attrs?.activeTabIndex ?? 0).toBe(0);
      expect(undo(finite.view.state, finite.view.dispatch)).toBe(true);
      expect(finite.getTree().blocks[1]!.attrs!.activeTabIndex).toBe(1);
      expect(undo(finite.view.state, finite.view.dispatch)).toBe(true);
      expect(JSON.stringify(finite.getTree())).toBe(before);
      selectFiniteTab("finite-tabs", 1)(finite.view.state, finite.view.dispatch, finite.view);
      expect(finiteStructure("finite-tabs", "remove")(finite.view.state, finite.view.dispatch, finite.view)).toBe(true);
      expect(finiteStructure("finite-tabs", "remove")(finite.view.state, finite.view.dispatch, finite.view)).toBe(false);
      const lastTab = findById(finite.view.state.doc, "finite-first")!;
      finite.view.dispatch(finite.view.state.tr.delete(lastTab.pos, lastTab.pos + lastTab.node.nodeSize));
      expect(findById(finite.view.state.doc, "finite-first")).not.toBeNull();
      const allTabs = findById(finite.view.state.doc, "finite-tabs")!;
      finite.view.dispatch(closeHistory(finite.view.state.tr).delete(allTabs.pos, allTabs.pos + allTabs.node.nodeSize));
      expect(findById(finite.view.state.doc, "finite-tabs")).toBeNull();
      expect(undo(finite.view.state, finite.view.dispatch)).toBe(true);
      expect(undo(finite.view.state, finite.view.dispatch)).toBe(true);
      expect(JSON.stringify(finite.getTree())).toBe(before);
      const accordion = findById(finite.view.state.doc, "finite-accordion")!;
      finite.view.dispatch(finite.view.state.tr.setSelection(NodeSelection.create(finite.view.state.doc, accordion.pos)));
      expect(finiteAttrs("finite-accordion", { autoclose: true })(finite.view.state, finite.view.dispatch, finite.view)).toBe(true);
      expect(finite.view.state.selection).toMatchObject({ from: accordion.pos, node: { attrs: { id: "finite-accordion", autoclose: true } } });
      expect(undo(finite.view.state, finite.view.dispatch)).toBe(true);
      expect(finiteAttrs("finite-accordion", { headingLevel: 4 })(finite.view.state, finite.view.dispatch, finite.view)).toBe(true);
      expect(findById(finite.view.state.doc, "finite-item-heading")!.node.attrs.level).toBe(4);
      expect(undo(finite.view.state, finite.view.dispatch)).toBe(true);
      expect(findById(finite.view.state.doc, "finite-item-heading")!.node.attrs.level).toBe(3);
      finite.view.setProps({ editable: () => false });
      expect(finiteStructure("finite-tabs", "add")(finite.view.state, finite.view.dispatch, finite.view)).toBe(false);
      expect(finiteAttrs("finite-tabs", { activeTabIndex: 1 })(finite.view.state, finite.view.dispatch, finite.view)).toBe(false);
      expect(finiteDefaultTab("finite-second", true)(finite.view.state, finite.view.dispatch, finite.view)).toBe(false);
      finite.view.setProps({ editable: () => true });
      const panels = finite.getTree().blocks[1]!.children![1]!;
      finite.setTree({ v: 1, blocks: [{ id: "legacy-tabs", type: "core/tabs", children: [panels] }] });
      expect(finiteStructure("legacy-tabs", "add")(finite.view.state, finite.view.dispatch, finite.view)).toBe(true);
      const completed = finite.getTree().blocks[0]!.children!;
      expect(completed.map(block => block.type)).toEqual(["core/tab-list", "core/tab-panels"]);
      expect(completed[1]!.children!.slice(0, 2)).toEqual(panels.children);
    } finally { finite.destroy(); finiteHost.remove(); }
    const serialized = JSON.stringify(canvas.getTree());
    visitorFiniteNavigation();
    expect(JSON.stringify(canvas.getTree())).toBe(serialized);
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
}, 25000);


/** 在既有整场景执行实际访客脚本；同文档多份和嵌套容器不能串扰或写入保存模型。 */
it("嵌套手风琴的语义标题与图标使用最近的容器设置", () => {
  const host = document.body.appendChild(document.createElement("div"));
  const item = (id: string, children: Block[] = []): Block => ({
    id, type: "core/accordion-item", attrs: { openByDefault: true }, children: [
      { id: `${id}-heading`, type: "core/accordion-heading", attrs: { title: id, level: 3 } },
      { id: `${id}-panel`, type: "core/accordion-panel", children },
    ],
  });
  const nested: Block = {
    id: "inner", type: "core/accordion", attrs: { anchor: "inner", headingLevel: 5, iconPosition: "right", showIcon: false },
    children: [item("inner-one")],
  };
  const canvas = createCanvas(host, { definitions: CORE_BLOCKS, tree: { v: 1, blocks: [{
    id: "outer", type: "core/accordion", attrs: { anchor: "outer", headingLevel: 2, iconPosition: "left", autoclose: true },
    children: [item("outer-one", [nested]), item("outer-two")],
  }] } });
  const outer = () => host.querySelector<HTMLElement>("#outer > .wp-block-accordion-item > .wp-block-accordion-heading")!;
  const inner = () => host.querySelector<HTMLElement>("#inner > .wp-block-accordion-item > .wp-block-accordion-heading")!;
  const attrs = (id: string, patch: Record<string, unknown>) => finiteAttrs(id, patch)(canvas.view.state, canvas.view.dispatch);
  try {
    expect(outer()).toMatchObject({ tagName: "H2", dataset: { iconPosition: "left", showIcon: "true" } });
    expect(inner()).toMatchObject({ tagName: "H5", dataset: { iconPosition: "right", showIcon: "false" } });
    const title = inner().querySelector(".wp-block-accordion-heading__toggle-title");
    attrs("inner", { showIcon: true });
    expect(inner().dataset.showIcon).toBe("true");
    expect(inner().querySelector(".wp-block-accordion-heading__toggle-title")).toBe(title);
    attrs("outer", { headingLevel: 4, iconPosition: "right" });
    expect(outer()).toMatchObject({ tagName: "H4", dataset: { iconPosition: "right" } });
    expect(inner()).toMatchObject({ tagName: "H5", dataset: { iconPosition: "right" } });
    expect(inner().textContent).toContain("inner-one");
    expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    expect(outer().tagName).toBe("H2");
    const saved = canvas.getTree();
    toggleFinite("outer-two")(canvas.view.state, canvas.view.dispatch);
    expect([...host.querySelectorAll("#outer > .wp-block-accordion-item")].map(node => node.getAttribute("data-npe-expanded"))).toEqual(["false", "false"]);
    expect(host.querySelector("#inner > .wp-block-accordion-item")!.getAttribute("data-npe-expanded")).toBe("true");
    expect(canvas.getTree()).toEqual(saved);
  } finally {
    canvas.destroy();
    host.remove();
  }
});

function visitorFiniteNavigation() {
  const source = readFileSync("../../src/NetPress.Blocks/Core/finite.js", "utf8");
  const saved = { accordion: { autoclose: true, items: [{ openByDefault: false }, { openByDefault: false }] }, tabs: { activeTabIndex: 0 }, secondTabs: { activeTabIndex: 1 } };
  const savedBefore = JSON.stringify(saved);
  const accordion = (id: string, first = "", second = "", autoclose = true) => `<div id="${id}" class="wp-block-accordion" role="group" data-np-accordion-autoclose="${autoclose}">${[first, second].map((body, index) => `<div id="${id}-item-${index}" class="wp-block-accordion-item"><h3 class="wp-block-accordion-heading"><button id="${id}-heading-${index}" type="button" class="wp-block-accordion-heading__toggle" aria-expanded="false" aria-controls="${id}-panel-${index}"><span class="wp-block-accordion-heading__toggle-title">${id}-${index}</span><span class="wp-block-accordion-heading__toggle-icon" aria-hidden="true">+</span></button></h3><div id="${id}-panel-${index}" class="wp-block-accordion-panel" role="region" aria-labelledby="${id}-heading-${index}" hidden="until-found">${body}</div></div>`).join("")}</div>`;
  const tabs = (id: string, first = "", second = "", active = 0, rtl = false) => `<div id="${id}" class="wp-block-tabs" data-np-tabs="true" data-np-active-tab="${active}"><div class="wp-block-tab-list" role="tablist" style="direction:${rtl ? "rtl" : "ltr"}">${[first, second, "第三项"].map((_body, index) => `<button id="${id}-tab-${index}" type="button" role="tab" aria-controls="${id}-panel-${index}" aria-selected="${index === active}" tabindex="${index === active ? 0 : -1}">${id}-${index}</button>`).join("")}</div><div class="wp-block-tab-panels">${[first, second, "第三项"].map((body, index) => `<section id="${id}-panel-${index}" class="wp-block-tab-panel" role="tabpanel" tabindex="0" aria-labelledby="${id}-tab-${index}"${index !== active ? " hidden" : ""}>${body}</section>`).join("")}</div></div>`;
  const host = document.body.appendChild(document.createElement("div"));
  const disclosure = '<details id="finite-visitor-details" class="wp-block-details"><summary>摘要</summary><span id="finite-visitor-hash">片段目标</span></details>';
  host.innerHTML = '<a id="finite-visitor-link" href="#finite-visitor-hash">定位</a>' + accordion("finite-visitor-a", tabs("finite-visitor-tabs-a", accordion("finite-visitor-nested", "", tabs("finite-visitor-tabs-nested", "", disclosure)))) + accordion("finite-visitor-b", "", "", false) + tabs("finite-visitor-tabs-b", "", "", saved.secondTabs.activeTabIndex) + tabs("finite-visitor-rtl", "", "", 0, true);
  const runtime = new EventTarget();
  const location = { hash: "", href: "" };
  let reducedMotion = false;
  Object.assign(runtime, { matchMedia: () => ({ matches: reducedMotion }) });
  const fetcher = vi.fn();
  const listeners: { type: string; listener: EventListenerOrEventListenerObject; options: boolean | AddEventListenerOptions | undefined }[] = [];
  // 使用当前 JSDOM 的原生节点和事件；记录监听，结束后全部卸载，避免影响同文件后续检查。
  const visitorDocument = {
    readyState: "complete",
    querySelectorAll: document.querySelectorAll.bind(document),
    getElementById: document.getElementById.bind(document),
    addEventListener(type: string, listener: EventListenerOrEventListenerObject, options?: boolean | AddEventListenerOptions) {
      listeners.push({ type, listener, options });
      document.addEventListener(type, listener, options);
    },
  };
  const sandbox = { window: runtime, document: visitorDocument, location, getComputedStyle, fetch: fetcher };
  const element = <T extends HTMLElement = HTMLElement>(id: string) => document.getElementById(id) as T;
  const details = element<HTMLDetailsElement>("finite-visitor-details");
  const scrollToTarget = vi.fn();
  element("finite-visitor-hash").scrollIntoView = scrollToTarget;
  const click = (id: string) => element(id).dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }));
  const key = (id: string, value: string) => element(id).dispatchEvent(new KeyboardEvent("keydown", { key: value, bubbles: true, cancelable: true }));
  const expanded = (id: string, index: number) => element(`${id}-heading-${index}`).getAttribute("aria-expanded");
  const active = (id: string) => element(id).dataset.npActiveTab;
  const assertTabs = (id: string, selected: number) => {
    for (let index = 0; index < 3; index++) {
      const button = element<HTMLButtonElement>(`${id}-tab-${index}`);
      expect(button.getAttribute("aria-selected")).toBe(String(index === selected));
      expect(button.tabIndex).toBe(index === selected ? 0 : -1);
      expect(element(`${id}-panel-${index}`).hidden).toBe(index !== selected);
    }
  };
  try {
    runInNewContext(source, sandbox);
    const listenerCount = listeners.length;
    runInNewContext(source, sandbox);
    expect(listeners).toHaveLength(listenerCount);
    assertTabs("finite-visitor-tabs-a", saved.tabs.activeTabIndex);
    assertTabs("finite-visitor-tabs-b", saved.secondTabs.activeTabIndex);
    // 两项均默认打开时，自动关闭组里的第一次点击也会关闭其同级项。
    host.insertAdjacentHTML("beforeend", accordion("finite-visitor-default-open"));
    for (let index = 0; index < 2; index++) {
      element(`finite-visitor-default-open-heading-${index}`).setAttribute("aria-expanded", "true");
      element(`finite-visitor-default-open-item-${index}`).classList.add("is-open");
      element(`finite-visitor-default-open-panel-${index}`).removeAttribute("hidden");
    }
    click("finite-visitor-default-open-heading-1");
    expect([0, 1].map(index => expanded("finite-visitor-default-open", index))).toEqual(["false", "false"]);
    expect(element("finite-visitor-default-open-panel-0").getAttribute("hidden")).toBe("until-found");
    // 单击图标只切换一次；同级自动关闭不关闭嵌套容器或其它实例。
    element("finite-visitor-a-heading-0").querySelector(".wp-block-accordion-heading__toggle-icon")!.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }));
    expect(expanded("finite-visitor-a", 0)).toBe("true");
    expect(element("finite-visitor-a-item-0").classList.contains("is-open")).toBe(true);
    expect(element("finite-visitor-a-panel-0").hasAttribute("hidden")).toBe(false);
    click("finite-visitor-nested-heading-0");
    click("finite-visitor-a-heading-1");
    expect(expanded("finite-visitor-a", 0)).toBe("false");
    expect(expanded("finite-visitor-a", 1)).toBe("true");
    expect(element("finite-visitor-a-panel-0").getAttribute("hidden")).toBe("until-found");
    expect(expanded("finite-visitor-nested", 0)).toBe("true");
    expect(expanded("finite-visitor-b", 0)).toBe("false");
    click("finite-visitor-b-heading-0"); click("finite-visitor-b-heading-1");
    expect(expanded("finite-visitor-b", 0)).toBe("true");
    expect(expanded("finite-visitor-b", 1)).toBe("true");
    click("finite-visitor-a-heading-1");
    expect(expanded("finite-visitor-a", 1)).toBe("false");
    // 折叠标题方向键只移动本根标题的焦点，不把嵌套标题算进同级序列。
    element("finite-visitor-a-heading-0").focus();
    key("finite-visitor-a-heading-0", "ArrowDown");
    expect(document.activeElement).toBe(element("finite-visitor-a-heading-1"));
    key("finite-visitor-a-heading-1", "ArrowDown");
    expect(document.activeElement).toBe(element("finite-visitor-a-heading-0"));
    key("finite-visitor-a-heading-0", "ArrowUp");
    expect(document.activeElement).toBe(element("finite-visitor-a-heading-1"));
    key("finite-visitor-a-heading-1", "Home");
    expect(document.activeElement).toBe(element("finite-visitor-a-heading-0"));
    key("finite-visitor-a-heading-0", "End");
    expect(document.activeElement).toBe(element("finite-visitor-a-heading-1"));
    expect(expanded("finite-visitor-a", 1)).toBe("false");
    // 标签切换的选择、焦点及 hidden 同步；多份与嵌套标签独立。
    click("finite-visitor-a-heading-0"); click("finite-visitor-nested-heading-1");
    click("finite-visitor-tabs-nested-tab-1");
    click("finite-visitor-tabs-a-tab-2");
    assertTabs("finite-visitor-tabs-a", 2);
    assertTabs("finite-visitor-tabs-nested", 1);
    assertTabs("finite-visitor-tabs-b", 1);
    key("finite-visitor-tabs-a-tab-2", "ArrowRight");
    assertTabs("finite-visitor-tabs-a", 2);
    expect(document.activeElement).toBe(element("finite-visitor-tabs-a-tab-0"));
    key("finite-visitor-tabs-a-tab-0", "ArrowLeft");
    assertTabs("finite-visitor-tabs-a", 2);
    expect(document.activeElement).toBe(element("finite-visitor-tabs-a-tab-2"));
    key("finite-visitor-tabs-a-tab-2", "Home"); assertTabs("finite-visitor-tabs-a", 2);
    expect(document.activeElement).toBe(element("finite-visitor-tabs-a-tab-0"));
    click("finite-visitor-tabs-a-tab-0"); assertTabs("finite-visitor-tabs-a", 0);
    key("finite-visitor-tabs-a-tab-0", "ArrowRight"); assertTabs("finite-visitor-tabs-a", 0);
    expect(document.activeElement).toBe(element("finite-visitor-tabs-a-tab-1"));
    click("finite-visitor-tabs-a-tab-1"); assertTabs("finite-visitor-tabs-a", 1);
    key("finite-visitor-tabs-a-tab-1", "End"); assertTabs("finite-visitor-tabs-a", 1);
    expect(document.activeElement).toBe(element("finite-visitor-tabs-a-tab-2"));
    key("finite-visitor-rtl-tab-0", "ArrowRight"); assertTabs("finite-visitor-rtl", 0);
    expect(document.activeElement).toBe(element("finite-visitor-rtl-tab-2"));
    key("finite-visitor-rtl-tab-2", "ArrowLeft"); assertTabs("finite-visitor-rtl", 0);
    expect(document.activeElement).toBe(element("finite-visitor-rtl-tab-0"));
    key("finite-visitor-rtl-tab-0", "End"); assertTabs("finite-visitor-rtl", 0);
    expect(document.activeElement).toBe(element("finite-visitor-rtl-tab-2"));
    key("finite-visitor-rtl-tab-2", "Home"); assertTabs("finite-visitor-rtl", 0);
    expect(document.activeElement).toBe(element("finite-visitor-rtl-tab-0"));
    // 查找命中和片段导航逐层揭示外层 accordion 与外层/内层 tabs。
    element("finite-visitor-hash").dispatchEvent(new Event("beforematch", { bubbles: true }));
    expect(expanded("finite-visitor-a", 0)).toBe("true");
    expect(expanded("finite-visitor-nested", 1)).toBe("true");
    assertTabs("finite-visitor-tabs-a", 0); assertTabs("finite-visitor-tabs-nested", 1);
    expect(details.open).toBe(true);
    expect(scrollToTarget).not.toHaveBeenCalled();
    click("finite-visitor-tabs-nested-tab-0"); click("finite-visitor-nested-heading-1");
    click("finite-visitor-tabs-a-tab-2"); click("finite-visitor-a-heading-0");
    details.open = false;
    location.hash = "#finite-visitor-hash";
    runtime.dispatchEvent(new HashChangeEvent("hashchange"));
    expect(expanded("finite-visitor-a", 0)).toBe("true");
    expect(expanded("finite-visitor-nested", 1)).toBe("true");
    assertTabs("finite-visitor-tabs-a", 0); assertTabs("finite-visitor-tabs-nested", 1);
    expect(details.open).toBe(true);
    expect(scrollToTarget).toHaveBeenLastCalledWith({ behavior: "smooth" });
    reducedMotion = true;
    click("finite-visitor-tabs-nested-tab-0");
    runtime.dispatchEvent(new HashChangeEvent("hashchange"));
    expect(scrollToTarget).toHaveBeenLastCalledWith({ behavior: "instant" });
    click("finite-visitor-tabs-nested-tab-0");
    details.open = false;
    location.href = element<HTMLAnchorElement>("finite-visitor-link").href;
    click("finite-visitor-link");
    expect(details.open).toBe(true);
    assertTabs("finite-visitor-tabs-nested", 1);
    expect(scrollToTarget).toHaveBeenCalledTimes(2);
    location.hash = "#%invalid";
    expect(() => runtime.dispatchEvent(new HashChangeEvent("hashchange"))).not.toThrow();
    location.hash = "";
    // 动态内容只需发送同一通知；不重装监听即可初始化新标签和响应新标题。
    host.insertAdjacentHTML("beforeend", accordion("finite-visitor-dynamic") + tabs("finite-visitor-dynamic-tabs", "", "", 2));
    document.dispatchEvent(new CustomEvent("netpress:content-updated"));
    assertTabs("finite-visitor-dynamic-tabs", 2);
    click("finite-visitor-dynamic-heading-0");
    expect(expanded("finite-visitor-dynamic", 0)).toBe("true");
    key("finite-visitor-dynamic-tabs-tab-2", "ArrowRight");
    assertTabs("finite-visitor-dynamic-tabs", 2);
    expect(document.activeElement).toBe(element("finite-visitor-dynamic-tabs-tab-0"));
    click("finite-visitor-dynamic-tabs-tab-0");
    assertTabs("finite-visitor-dynamic-tabs", 0);
    runInNewContext(source, sandbox);
    expect(listeners).toHaveLength(listenerCount);
    click("finite-visitor-dynamic-heading-0");
    expect(expanded("finite-visitor-dynamic", 0)).toBe("false");
    expect(element("finite-visitor-dynamic-panel-0").getAttribute("hidden")).toBe("until-found");
    expect(active("finite-visitor-tabs-a")).toBe("0");
    expect(JSON.stringify(saved)).toBe(savedBefore);
    expect(fetcher).not.toHaveBeenCalled();
  } finally {
    for (const { type, listener, options } of listeners) document.removeEventListener(type, listener, options);
    host.remove();
  }
}

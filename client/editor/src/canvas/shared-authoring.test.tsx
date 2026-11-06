import { __ } from "@netpress/editor-sdk";
import { Fragment, Slice } from "prosemirror-model";
import { render } from "preact";
import { act } from "preact/test-utils";
import { closeHistory, undo, undoDepth } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it } from "vitest";
import { SupportsPanels } from "../inspector/supports";
import { BlockPanel } from "../inspector/BlockPanel";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { editableElementTargets, scopedElements } from "../schema/elements";
import { BINDINGS_ATTR } from "../schema/schema";
import { blockClipboardText, parseBlockClipboard } from "../serialize/clipboard";
import { findById } from "../serialize/ids";
import { createStore } from "../ui/store";
import { definitionOf, setBlockAttrs } from "./blocks";
import { createCanvas } from "./create";
import { pasteBlockStyles } from "./styles";

it("共享元素声明整场景：目标、按钮三色、链接悬停、局部重置撤销、权限和保存复制", async () => {
  const host = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const plugin: BlockDefinition = {
    name: "test/elements",
    title: "Plugin",
    icon: "group",
    category: "design",
    attributes: {},
    content: { kind: "blocks" },
    supports: { elementColors: ["button"] },
  };
  const definitions = [...CORE_BLOCKS, plugin];
  const paragraph = CORE_BLOCKS.find((item) => item.name === "core/paragraph")!;
  expect(editableElementTargets(paragraph)).toEqual(["link"]);
  for (const name of ["core/group", "core/columns"])
    expect(editableElementTargets(CORE_BLOCKS.find((item) => item.name === name)!)).toEqual([
      "link",
      "heading",
      "h1",
      "h2",
      "h3",
      "h4",
      "h5",
      "h6",
      "button",
    ]);
  const unknown = { extension: true, h4: { color: { text: "#010203" } } };
  const canvas = createCanvas(host, {
    definitions,
    tree: {
      v: 1,
      blocks: [
        {
          id: "p",
          type: paragraph.name,
          attrs: {
            text: '<a href="/p">Paragraph</a>',
            elements: {
              ...unknown,
              link: {
                color: { text: "#123456", token: "keep" },
                ":hover": { color: { text: "#654321", future: "keep" } },
              },
            },
          },
        },
        {
          id: "g",
          type: "core/group",
          attrs: { elements: { button: { color: { text: "#123456" } } } },
          children: [
            {
              id: "buttons",
              type: "core/buttons",
              children: [
                { id: "button", type: "core/button", attrs: { text: "Button", url: "/button" } },
              ],
            },
            { id: "heading", type: "core/heading", attrs: { text: "Heading", level: 2 } },
          ],
        },
        { id: "plugin", type: plugin.name },
        {
          id: "comments",
          type: "core/post-comments-link",
          attrs: {
            elements: {
              link: { color: { text: "#123456" }, ":hover": { color: { text: "#654321" } } },
            },
          },
        },
      ],
    },
  });
  const store = createStore(canvas, null);
  store.setPalette({
    colors: [
      { slug: "red", name: "Red", value: "#ff0000" },
      { slug: "blue", name: "Blue", value: "#0000ff" },
    ],
    gradients: [
      { slug: "sunset", name: "Sunset", value: "linear-gradient(90deg, #ff0000 0%, #0000ff 100%)" },
    ],
    spacing: [],
    fontSizes: [],
  });
  let selected = "p",
    override: BlockDefinition | undefined;
  const found = (id = selected) => findById(canvas.view.state.doc, id)!;
  const attrs = (id = selected) => found(id).node.attrs;
  const definition = () => override ?? definitionOf(canvas.codec, found().node.type)!;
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
        definition={definition()}
        node={found().node}
        palette={store.palette}
        prefix="shared"
        onChange={(name, value) => patch({ [name]: value })}
        onChangeMany={patch}
        announce={() => {}}
      />,
      sidebar,
    );
  const refresh = async () => {
    await act(() => {
      draw();
    });
  };
  const select = async (id: string, replacement?: BlockDefinition) => {
    selected = id;
    override = replacement;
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
  const button = (label: string) =>
    [...document.querySelectorAll<HTMLButtonElement>(".npe-elements__popover button")].find(
      (item) => item.textContent?.trim() === label,
    );
  const row = (label: string) =>
    [...sidebar.querySelectorAll<HTMLButtonElement>(".npe-elements__button")].find(
      (item) => item.textContent?.trim() === label,
    );
  const option = (label: string) =>
    document.querySelector(`.npe-elements__popover button[aria-label="${label}"]`);
  const options = () =>
    sidebar.querySelector('.npe-elements button[aria-label="' + __("Elements.Options") + '"]');
  const escape = async () => {
    await act(() => {
      document
        .querySelector(".npe-elements__popover [role=tabpanel]")
        ?.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
  };
  const show = async (label: string) => {
    await click(options());
    await click(
      [...document.querySelectorAll('[role="menuitemcheckbox"]')].find(
        (item) => item.textContent === label,
      ),
    );
    await act(() => {
      document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
  };
  try {
    await select("p");
    expect(row(__("Elements.Link"))).toBeTruthy();
    expect(row("H4")).toBeUndefined();
    expect(row(__("Elements.Button"))).toBeUndefined();
    await click(row(__("Elements.Link")));
    expect(
      [...document.querySelectorAll(".npe-elements__tabs button")].map((item) => item.textContent),
    ).toEqual([__("Common.Default"), __("Elements.Hover")]);
    await click(button(__("Elements.Hover")));
    await click(option("Blue"));
    expect(attrs().elements.link[":hover"].color.text).toBe("var:preset|color|blue");
    await escape();
    const beforeReset = attrs().elements,
      depth = undoDepth(canvas.view.state);
    await click(
      row(__("Elements.Link"))!.parentElement!.querySelector(
        'button[aria-label="' + __("ColorRow.Reset") + '"]',
      ),
    );
    expect(attrs().elements).toEqual({
      ...unknown,
      link: { color: { token: "keep" }, ":hover": { color: { future: "keep" } } },
    });
    expect(undoDepth(canvas.view.state)).toBe(depth + 1);
    await act(() => {
      undo(canvas.view.state, canvas.view.dispatch);
    });
    await refresh();
    expect(attrs().elements).toEqual(beforeReset);
    await click(options());
    await click(
      [...document.querySelectorAll('[role="menuitem"]')].find(
        (item) => item.textContent === __("BindingsPanel.ResetAll"),
      ),
    );
    expect(attrs().elements.h4).toEqual(unknown.h4);
    expect(attrs().elements.extension).toBe(true);
    expect(attrs().elements.link.color).toEqual({ token: "keep" });
    await act(() => {
      undo(canvas.view.state, canvas.view.dispatch);
    });
    await select("g");
    await click(row(__("Elements.Button")));
    expect(
      [...document.querySelectorAll(".npe-elements__tabs button")].map((item) => item.textContent),
    ).toEqual([__("Elements.Text"), __("Supports.Background"), __("GradientRow.Gradient")]);
    await click(option("Red"));
    await click(button(__("Supports.Background")));
    await click(option("Blue"));
    expect(attrs().elements.button.color).toEqual({
      text: "var:preset|color|red",
      background: "var:preset|color|blue",
    });
    const scope = scopedElements(attrs().elements, ".npe-canvas")!;
    expect(host.querySelector("style[data-np-block-css]")?.textContent).toContain(scope.stylesheet);
    const groupDOM = canvas.view.nodeDOM(found().pos) as HTMLElement;
    expect(groupDOM.classList.contains(scope.className)).toBe(true);
    expect(getComputedStyle(groupDOM.querySelector(".np-button")!).color).toBe(
      "var(--np-color-red)",
    );
    expect(getComputedStyle(canvas.view.dom.querySelector("p a")!).color).not.toBe(
      "var(--np-color-red)",
    );
    await click(button(__("GradientRow.Gradient")));
    await click(option("Sunset"));
    expect(attrs().elements.button.color).toEqual({
      text: "var:preset|color|red",
      gradient: "var:preset|gradient|sunset",
    });
    await escape();
    expect(document.activeElement).toBe(row(__("Elements.Button")));
    await show(__("Elements.Heading"));
    await click(row(__("Elements.Heading")));
    await click(option("Blue"));
    expect(
      getComputedStyle((canvas.view.nodeDOM(found().pos) as HTMLElement).querySelector("h2")!)
        .color,
    ).toBe("var(--np-color-blue)");
    await select("plugin");
    expect(plugin.attributes.elements).toBeUndefined();
    await show(__("Elements.Button"));
    await click(row(__("Elements.Button")));
    await click(option("Red"));
    expect(attrs().elements.button.color.text).toBe("var:preset|color|red");
    await act(() => {
      patch({ [BINDINGS_ATTR]: { elements: { source: "test/source" } } });
      draw();
    });
    expect(document.querySelector(".npe-elements__popover")).toBeNull();
    expect((options() as HTMLButtonElement).disabled).toBe(true);
    await act(() => {
      patch({ [BINDINGS_ATTR]: null });
      draw();
    });
    await click(options());
    expect(document.querySelector('[role="menu"]')).toBeTruthy();
    await act(() => {
      patch({ [BINDINGS_ATTR]: { elements: { source: "test/source" } } });
      draw();
    });
    expect(document.querySelector('[role="menu"]')).toBeNull();
    await act(() => {
      patch({ [BINDINGS_ATTR]: null });
      draw();
    });
    await click(row(__("Elements.Button")));
    await act(() => {
      canvas.view.setProps({ editable: () => false });
      draw();
    });
    expect(document.querySelector(".npe-elements__popover")).toBeNull();
    expect(row(__("Elements.Button"))!.disabled).toBe(true);
    await act(() => {
      canvas.view.setProps({ editable: () => true });
      draw();
    });
    await click(row(__("Elements.Button")));
    override = { ...plugin, supports: { elementColors: ["link"] } };
    await refresh();
    expect(document.querySelector(".npe-elements__popover")).toBeNull();
    expect(row(__("Elements.Button"))).toBeUndefined();
    await select("p", {
      ...paragraph,
      supports: { ...paragraph.supports, elementColors: ["button"] },
    });
    expect(row(__("Elements.Link"))).toBeUndefined();
    await show(__("Elements.Button"));
    expect(row(__("Elements.Button"))).toBeTruthy();
    // 样式粘贴走真实命令，只有 supports 声明的插件也接受元素色，整次仅一步撤销。
    await select("plugin");
    const sourceStyles = canvas.getTree().blocks.find((block) => block.id === "g")!;
    const pluginBeforePaste = attrs().elements;
    const beforePasteDepth = undoDepth(canvas.view.state);
    await act(() => {
      expect(
        pasteBlockStyles(canvas.codec, ["plugin"], [sourceStyles])(
          canvas.view.state,
          canvas.view.dispatch,
        ),
      ).toBe(true);
    });
    expect(attrs().elements).toEqual(sourceStyles.attrs?.elements);
    expect(undoDepth(canvas.view.state)).toBe(beforePasteDepth + 1);
    await act(() => {
      expect(undo(canvas.view.state, canvas.view.dispatch)).toBe(true);
    });
    expect(attrs().elements).toEqual(pluginBeforePaste);
    // 绑定阻断元素样式覆盖，也不会为无变化的粘贴建立历史记录。
    await act(() => {
      patch({ [BINDINGS_ATTR]: { elements: { source: "test/source" } } }, true);
    });
    const boundPasteDepth = undoDepth(canvas.view.state);
    await act(() => {
      pasteBlockStyles(canvas.codec, ["plugin"], [sourceStyles])(
        canvas.view.state,
        canvas.view.dispatch,
      );
    });
    expect(attrs().elements).toEqual(pluginBeforePaste);
    expect(undoDepth(canvas.view.state)).toBe(boundPasteDepth);
    await act(() => {
      patch({ [BINDINGS_ATTR]: null }, true);
    });
    const serialized = JSON.stringify(canvas.getTree());
    expect(serialized).not.toContain(scope.className);
    const copied = blockClipboardText(
      canvas.codec,
      new Slice(Fragment.from(found("g").node), 0, 0),
    );
    expect(copied).not.toContain(scope.className);
    expect(parseBlockClipboard(copied)?.blocks[0]?.attrs?.elements).toEqual(attrs("g").elements);
    await select("comments");
    await act(() => {
      render(<BlockPanel store={store} variant="sidebar" announce={() => {}} />, sidebar);
    });
    expect(sidebar.querySelectorAll(".npe-elements")).toHaveLength(1);
    expect(sidebar.querySelector(".npe-post-comments-link-color")).toBeNull();
    // 动态链接可能自己就是根 a；同一份画布样式同时覆盖根与后代。
    const linkScope = scopedElements(attrs().elements, ".npe-canvas")!;
    const preview = host.appendChild(document.createElement("div"));
    preview.className = "npe-canvas";
    const ownLink = preview.appendChild(document.createElement("a"));
    ownLink.className = linkScope.className;
    ownLink.textContent = "Comments";
    expect(getComputedStyle(ownLink).color).toBe("rgb(18, 52, 86)");
    expect(linkScope.stylesheet).toContain(`.${linkScope.className}:where(a:not(`);
    expect(linkScope.stylesheet).toContain(")):hover{color:#654321}");
    preview.remove();
    canvas.setTree(JSON.parse(serialized));
    expect(attrs("g").elements.button.color.gradient).toBe("var:preset|gradient|sunset");
    expect(JSON.stringify(canvas.getTree())).toBe(serialized);
  } finally {
    await act(() => {
      render(null, sidebar);
    });
    canvas.destroy();
    host.remove();
    sidebar.remove();
  }
});

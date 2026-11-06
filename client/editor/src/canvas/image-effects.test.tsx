import { __ } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { closeHistory, redo, undo } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import { expect, it, vi } from "vitest";
import { SupportsPanels } from "../inspector/supports";
import { CORE_BLOCKS, type BlockDefinition } from "../schema/definitions";
import { BINDINGS_ATTR, EXTRA_ATTRS } from "../schema/schema";
import { borderAttributes } from "../schema/border";
import { findById } from "../serialize/ids";
import { copyStyles, pasteStyles } from "../toolbar/styles";
import { createStore } from "../ui/store";
import { definitionOf, setBlockAttrs } from "./blocks";
import { createCanvas } from "./create";
import { imageHtmlSource, parseImageHtml } from "./image-html";

it("图片效果作者整场景：细粒度边框、图库继承、阴影历史、权限绑定、真实样式复制及源码往返", async () => {
  const host = document.body.appendChild(document.createElement("div"));
  const sidebar = document.body.appendChild(document.createElement("div"));
  const image = CORE_BLOCKS.find((item) => item.name === "core/image")!;
  // API 投影只给能力，不要求插件重复声明六个边框对象。
  const photo: BlockDefinition = {
    ...image,
    supports: { ...image.supports, borderControls: ["color", "width", "radius"], shadow: true },
  };
  const featured: BlockDefinition = { ...photo, name: "core/post-featured-image" };
  const plugin: BlockDefinition = {
    name: "test/color-only",
    title: "Color only",
    category: "design",
    icon: "group",
    attributes: {},
    content: { kind: "none" },
    supports: { borderControls: ["color"] },
  };
  const definitions = [
    ...CORE_BLOCKS.filter((item) => item.name !== image.name),
    photo,
    featured,
    plugin,
  ];
  const canvas = createCanvas(host, {
    definitions,
    tree: {
      v: 1,
      blocks: [
        {
          id: "image",
          type: image.name,
          attrs: {
            src: "/photo.png",
            alt: "Photo",
            caption: "Caption",
            width: 120,
            height: "80px",
            link: "/target",
            linkTarget: "_blank",
            rel: "noopener",
            future: { keep: true },
            border: { extension: "keep" },
          },
        },
        {
          id: "gallery",
          type: "core/gallery",
          children: [{ id: "child", type: image.name, attrs: { src: "/child.png", alt: "Child" } }],
        },
        { id: "featured", type: featured.name },
        { id: "plugin", type: plugin.name, attrs: { border: { color: "#123456" } } },
        { id: "legacy", type: "core/paragraph", attrs: { text: "Body", border: { width: "1px" } } },
      ],
    },
  });
  const store = createStore(canvas, null);
  const palette = {
    colors: [{ slug: "primary", name: "Primary", value: "#123456" }],
    gradients: [],
    spacing: [],
    fontSizes: [],
    shadows: [{ slug: "natural", name: "Natural", value: "1px 2px 3px #123456" }],
  };
  store.setPalette(palette);
  let selected = "image",
    override: BlockDefinition | undefined;
  const found = (id = selected) => findById(canvas.view.state.doc, id)!;
  const attrs = (id = selected) => found(id).node.attrs;
  const patch = (values: Readonly<Record<string, unknown>>, separate = true) => {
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
        prefix="image-effects"
        onChange={(name, value) => patch({ [name]: value })}
        onChangeMany={patch}
        announce={() => {}}
      />,
      sidebar,
    );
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
  const input = (suffix: string) =>
    sidebar.querySelector<HTMLInputElement>(`input[id$="${suffix}"]`)!;
  const change = async (element: HTMLInputElement, value: string) => {
    await act(() => {
      element.value = value;
      element.dispatchEvent(new Event("input", { bubbles: true }));
    });
    await refresh();
  };
  const escape = () =>
    act(() => {
      document
        .querySelector(".npe-c-popover")
        ?.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
    });
  const history = async (command: typeof undo) => {
    await act(() => {
      expect(command(canvas.view.state, canvas.view.dispatch)).toBe(true);
    });
    await refresh();
  };
  const html = (source: string) => {
    const template = document.createElement("template");
    template.innerHTML = source;
    return template.content.firstElementChild!;
  };
  const parse = (source: string) => parseImageHtml(canvas.codec, found("image").node, html(source));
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
    await select("image");
    expect(borderAttributes(featured)).toHaveLength(6);
    expect(input("-border")).toBeTruthy();
    expect(input("-radius-all")).toBeTruthy();
    expect(sidebar.querySelector(".npe-shadow__toggle")).toBeNull();
    await change(input("-border"), "4");
    expect(attrs().border).toEqual({ extension: "keep", width: "4px" });
    await click(sidebar.querySelector(".npe-border__color"));
    expect(document.querySelector(".npe-border__styles")).toBeNull();
    await click(document.querySelector(".npe-border__popover .npe-color-palette__option"));
    expect(attrs().border.color).toBe("var:preset|color|primary");
    await escape();
    await change(input("-border"), "0");
    expect(attrs().border).toEqual({ extension: "keep", width: "0px", style: "none" });
    await change(input("-border"), "5");
    expect(attrs().border).toEqual({
      extension: "keep",
      width: "5px",
      color: "var:preset|color|primary",
    });
    await click(sidebar.querySelector(".npe-border__radius .npe-border__label button"));
    await change(input("-radius-topLeft"), "12");
    expect(attrs().borderRadius).toEqual({ topLeft: "12px" });
    await click(sidebar.querySelector(".npe-border .npe-c-dropdown button"));
    await click(
      [...document.querySelectorAll('[role^="menuitem"]')].find(
        (item) => item.textContent === __("Shadow.Title"),
      ),
    );
    await escape();
    await click(sidebar.querySelector(".npe-shadow__toggle"));
    await click(document.querySelector('[role="option"][aria-label="Natural"]'));
    expect(attrs().shadow).toBe("var:preset|shadow|natural");
    await escape();
    await history(undo);
    expect(attrs().shadow).toBeNull();
    await history(redo);
    expect(attrs().shadow).toBe("var:preset|shadow|natural");
    const rendered = (canvas.view.nodeDOM(found().pos) as Element).querySelector<HTMLImageElement>(
      "img",
    )!;
    expect(rendered.style.boxShadow).toBe("var(--np-shadow-natural)");
    expect(rendered.style.borderTopLeftRadius).toBe("12px");
    expect(rendered.closest("figure")?.style.boxShadow).toBe("");
    await act(() => {
      store.setPalette({
        ...palette,
        shadows: [{ ...palette.shadows[0]!, value: "2px 3px 4px #654321" }],
      });
      draw();
    });
    expect(canvas.view.dom.style.getPropertyValue("--np-shadow-natural")).toBe(
      "2px 3px 4px #654321",
    );
    expect(attrs().shadow).toBe("var:preset|shadow|natural");
    // HTML 打开、格式化与保存不污染原有属性；改和清效果保留链接、尺寸、图注及插件数据。
    const source = imageHtmlSource(canvas.codec, found().node);
    expect(source).toContain('class="has-border-color has-primary-border-color"');
    expect(source).not.toContain("has-custom-border");
    expect(parse(source)?.eq(found().node)).toBe(true);
    const formatted = html(source);
    (formatted.querySelector("img") as HTMLElement).style.cssText = formatted
      .querySelector("img")!
      .getAttribute("style")!;
    expect(parseImageHtml(canvas.codec, found().node, formatted)?.eq(found().node)).toBe(true);
    const changed = html(source);
    changed
      .querySelector("img")!
      .setAttribute(
        "style",
        "height:80px;border-width:9px;border-top-left-radius:7px;box-shadow:none",
      );
    changed.querySelector("img")!.removeAttribute("class");
    const edited = parseImageHtml(canvas.codec, found().node, changed)!;
    expect(edited.attrs.border).toEqual({ extension: "keep", width: "9px" });
    expect(edited.attrs.shadow).toBe("none");
    expect(edited.attrs.borderRadius).toEqual({ topLeft: "7px" });
    expect(edited.attrs.width).toBe(120);
    expect(edited.attrs.height).toBe("80px");
    expect(edited.attrs.link).toBe("/target");
    expect(edited.textContent).toBe("Caption");
    expect(imageHtmlSource(canvas.codec, edited)).toContain('target="_blank"');
    changed.querySelector("img")!.setAttribute("style", "height:80px");
    const cleared = parseImageHtml(canvas.codec, found().node, changed)!;
    expect(cleared.attrs.border).toEqual({ extension: "keep" });
    expect(cleared.attrs.borderRadius).toBeNull();
    expect(cleared.attrs.shadow).toBeNull();
    expect(cleared.attrs[EXTRA_ATTRS]?.future).toEqual({ keep: true });
    const plainSource = imageHtmlSource(canvas.codec, cleared);
    expect(plainSource).not.toContain("class=");
    for (const value of [
      "position:fixed",
      "border-width:expression(1)",
      "border-image:url(/evil)",
      "box-shadow:url(/evil)",
      "border-width:1px;border-width:2px",
      "border-color:red!important",
    ]) {
      const unsafe = html(source);
      unsafe.querySelector("img")!.setAttribute("style", value);
      expect(parseImageHtml(canvas.codec, found().node, unsafe), value).toBeNull();
    }
    for (const className of [
      "arbitrary",
      "has-wrong-border-color",
      "has-primary-border-color has-other-border-color",
    ]) {
      const unsafe = html(source);
      unsafe.querySelector("img")!.setAttribute("class", className);
      expect(parseImageHtml(canvas.codec, found().node, unsafe), className).toBeNull();
    }
    const unknown = html(source);
    unknown.querySelector("img")!.setAttribute("data-extra", "unsupported");
    expect(parseImageHtml(canvas.codec, found().node, unknown)).toBeNull();
    await copyStyles(store, [{ ...found(), id: selected }], () => {});
    await select("child");
    await pasteStyles(store, [{ ...found(), id: selected }], () => {});
    await refresh();
    expect(attrs().border.width).toBe("5px");
    expect(attrs().border.extension).toBeUndefined();
    expect(attrs().shadow).toBe("var:preset|shadow|natural");
    expect(
      (canvas.view.nodeDOM(found().pos) as Element).querySelector<HTMLImageElement>("img")?.style
        .borderWidth,
    ).toBe("5px");
    await click(sidebar.querySelector(".npe-border__color"));
    await act(() => {
      canvas.view.setProps({ editable: () => false });
      draw();
    });
    expect(document.querySelector(".npe-border__popover")).toBeNull();
    expect(input("-border").disabled).toBe(true);
    await act(() => {
      canvas.view.setProps({ editable: () => true });
      patch({ [BINDINGS_ATTR]: { border: { source: "test" }, shadow: { source: "test" } } });
      draw();
    });
    expect(input("-border").disabled).toBe(true);
    expect(sidebar.querySelector<HTMLButtonElement>(".npe-shadow__toggle")!.disabled).toBe(true);
    await select("image");
    await click(sidebar.querySelector(".npe-border .npe-c-dropdown button"));
    await click(
      [...document.querySelectorAll('[role^="menuitem"]')].find(
        (item) => item.textContent === __("BindingsPanel.ResetAll"),
      ),
    );
    expect(attrs().border).toEqual({ extension: "keep" });
    expect(attrs().borderRadius).toBeNull();
    expect(attrs().shadow).toBeNull();
    await history(undo);
    expect(attrs().border.width).toBe("5px");
    expect(attrs().shadow).toBe("var:preset|shadow|natural");
    await select("featured");
    expect(input("-border")).toBeTruthy();
    expect(input("-radius-all")).toBeTruthy();
    await click(sidebar.querySelector(".npe-border__color"));
    expect(document.querySelector(".npe-border__styles")).toBeNull();
    await escape();
    await select("plugin");
    expect(sidebar.querySelector(".npe-border__edges input")).toBeNull();
    expect(sidebar.querySelector(".npe-border__radius")).toBeNull();
    await click(sidebar.querySelector(".npe-border__color"));
    expect(document.querySelector(".npe-border__styles")).toBeNull();
    await escape();
    override = { ...plugin, supports: { borderControls: ["radius"] } };
    await refresh();
    expect(sidebar.querySelector(".npe-border__edges")).toBeNull();
    await click(sidebar.querySelector(".npe-border .npe-c-dropdown button"));
    await click(
      [...document.querySelectorAll('[role^="menuitem"]')].find(
        (item) => item.textContent === __("Border.Corners"),
      ),
    );
    await escape();
    expect(input("-radius-all")).toBeTruthy();
    await select("legacy");
    await click(sidebar.querySelector(".npe-border__color"));
    expect(document.querySelectorAll(".npe-border__styles button")).toHaveLength(3);
    await escape();
    const serialized = JSON.stringify(canvas.getTree());
    expect(serialized).not.toContain("has-border-color");
    expect(serialized).not.toContain("--np-shadow-");
    canvas.setTree(JSON.parse(serialized));
    expect(JSON.stringify(canvas.getTree())).toBe(serialized);
  } finally {
    if (clipboard) Object.defineProperty(navigator, "clipboard", clipboard);
    else Reflect.deleteProperty(navigator, "clipboard");
    await act(() => render(null, sidebar));
    canvas.destroy();
    host.remove();
    sidebar.remove();
  }
});

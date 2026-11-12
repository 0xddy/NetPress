import { describe, expect, it } from "vitest";
import { CORE_BLOCKS, indexDefinitions, type BlockDefinition } from "../schema/definitions";
import { buildSchema, nodeName } from "../schema/schema";
import { createCodec, docToTree, treeToDoc } from "../serialize/json";
import { isAnchor, isClassName, normalizeAnchor, supportAttributes, wrapperAttrs } from "./supports";
import { viewportStyleCss } from "./viewport-css";
import { projectViewportStyles } from "./viewport-styles";
import { layoutStyle } from "./layout";
import { createCanvas } from "../canvas/create";
import { setCanvasResponsivePalette } from "../canvas/layout";
import { normalizeBackgroundImage, backgroundSetting } from "./background";
import { normalizeElements, scopedElements, elementTextColor, setElementColor } from "./elements";
import {
  blockCssDeclarations,
  isBlockCssScopeClass,
  isSupportedBlockCss,
  scopedBlockCss,
} from "./block-css";

const group: BlockDefinition = {
  ...CORE_BLOCKS.find((d) => d.name === "core/group")!,
  supports: {
    align: ["wide", "full"],
    backgroundColor: true,
    textColor: true,
    padding: true,
    margin: ["top", "bottom"],
    minHeight: true,
    minWidth: true,
    anchor: true,
    className: true,
  },
  styles: [{ name: "boxed", label: "带框" }],
};
const definitions = [...CORE_BLOCKS.filter((d) => d.name !== "core/group"), group];

describe("supports 的隐含属性", () => {
  it("元素只接受建模的颜色与状态，规范WP预设且默认link才标记has-link-color", () => {
    const elements = {
      link: {
        color: { text: "var(--wp--preset--color--primary)", background: "#fff" },
        ":hover": { color: { text: "#123456" } },
      },
      heading: {
        color: { text: "#abc", background: "#fff", gradient: "var(--wp--preset--gradient--sky)" },
      },
      h2: { color: { background: "#eee" } },
      script: { color: { text: "#fff" } },
    };
    expect(normalizeElements(elements)).toEqual({
      link: {
        color: { text: "var:preset|color|primary" },
        ":hover": { color: { text: "#123456" } },
      },
      heading: { color: { text: "#abc", background: "#fff", gradient: "var:preset|gradient|sky" } },
      h2: { color: { background: "#eee" } },
    });
    const scoped = scopedElements(elements)!;
    expect(scoped.stylesheet).toContain(
      `.${scoped.className} a:where(:not(.np-button,.wp-element-button,.wp-block-button__link)){color:var(--np-color-primary)}`,
    );
    expect(scoped.stylesheet).toContain(
      `.${scoped.className}:where(a:not(.np-button,.wp-element-button,.wp-block-button__link)):hover{color:#123456}`,
    );
    expect(scoped.stylesheet).toContain("background-image:var(--np-gradient-sky)");
    expect(scoped.stylesheet).not.toContain("script");
    expect(scopedElements(elements, ".npe-canvas")!.className).toBe(scoped.className);
    expect(scopedElements({ link: { color: { text: "rgb(1,2,3)" } } })).toBeNull();
    const quote = CORE_BLOCKS.find((d) => d.name === "core/quote")!;
    expect(wrapperAttrs(quote, { elements }).class).toContain("has-link-color");
    expect(
      wrapperAttrs(quote, {
        elements: { link: { ":hover": { color: { text: "#fff" } } } },
        className: "has-link-color",
      }).class,
    ).not.toContain("has-link-color");
    const changed = setElementColor(elements, "h2", "background", "#000");
    expect(elementTextColor(changed, "heading")).toBe("#abc");
    expect(normalizeElements(changed)?.heading?.color?.gradient).toBe("var:preset|gradient|sky");
  });
  it("背景图严格校验URL与尺寸，媒体元数据不进入CSS，图片覆盖渐变", () => {
    const image = { url: "/uploads/quote.png", id: 12, source: "core-media", title: "风景" };
    expect(
      normalizeBackgroundImage(
        JSON.stringify({ title: "风景", source: "core-media", id: 12, url: image.url, extra: 1 }),
      ),
    ).toEqual(image);
    expect(backgroundSetting("backgroundImage", image)).toBe(JSON.stringify(image));
    for (const url of [
      "//evil.test/a",
      "javascript:alert(1)",
      "https://user:pass@example.com/a",
      "/a\\b",
      "/a\n",
      '/a"',
      "/a<b",
      " /a",
      "data:image/png,a",
    ])
      expect(normalizeBackgroundImage({ url })).toBeNull();
    expect(
      normalizeBackgroundImage({
        url: "https://example.com/a?q=1&b=2",
        id: 0,
        source: "Bad",
        title: "x".repeat(1025),
      }),
    ).toEqual({ url: "https://example.com/a?q=1&b=2" });
    for (const value of ["cover", "contain", "auto", "0", ".5rem", "120%", "12px"])
      expect(backgroundSetting("backgroundSize", value)).toBe(value);
    for (const value of ["-1px", "12", "calc(1px)", "cover\n", "1px 2px"])
      expect(backgroundSetting("backgroundSize", value)).toBeNull();
    for (const value of ["left top", "center bottom", "0% 100%", ".5% 50%", "100.000% 0%"])
      expect(backgroundSetting("backgroundPosition", value)).toBe(value);
    for (const value of ["top left", "101% 0%", "50%  50%", "50%", "left 50%", "0% 0%\n"])
      expect(backgroundSetting("backgroundPosition", value)).toBeNull();
    const quote = CORE_BLOCKS.find((d) => d.name === "core/quote")!;
    expect(backgroundSetting("backgroundPosition", "100.0000000000000001% 0%")).toBeNull();
    expect(backgroundSetting("backgroundPosition", "100.000000000000000000000000001% 0%")).toBe(
      "100.000000000000000000000000001% 0%",
    );
    const style = wrapperAttrs(quote, {
      customGradient: "linear-gradient(90deg, #000 0%, #fff 100%)",
      backgroundImage: image,
      backgroundSize: "cover",
      backgroundPosition: "0% 0%",
      backgroundRepeat: "repeat",
      backgroundAttachment: "scroll",
    }).style!;
    expect(style).toContain(
      'background-image:url("/uploads/quote.png");background-size:cover;background-position:0% 0%;background-repeat:repeat;background-attachment:scroll',
    );
    expect(style.indexOf("linear-gradient")).toBeLessThan(style.indexOf('url("'));
    expect(style).not.toContain("风景");
    expect(wrapperAttrs(CORE_BLOCKS[0]!, { backgroundImage: image }).style ?? "").not.toContain(
      "url(",
    );
  });
  it("局部 CSS 与 C# 的签名、选择器、媒体及复杂度门禁一致，生成类不能作为作者类套用", () => {
    const css =
      "letter-spacing:2.5px; & strong { color: rgb(18, 52, 86); } &:hover { letter-spacing:4.5px; } @media (min-width: 600px) { & { word-spacing: 6px; } }";
    // 签名向量由 C# unchecked ulong / foreach(char) 独立计算。
    const className = "np-custom-css-2c2d8fbb781cf3c1";
    const root = `.${className}`;
    const stylesheet = `${root}{letter-spacing:2.5px}${root} strong{color:rgb(18, 52, 86)}${root}:hover{letter-spacing:4.5px}@media (min-width: 600px){${root}{word-spacing:6px}}`;
    expect(scopedBlockCss(css)).toEqual({ className, stylesheet });
    expect(scopedBlockCss(css, ".npe-canvas")).toEqual({
      className,
      stylesheet: stylesheet.replaceAll(root, `.npe-canvas ${root}`),
    });
    expect(scopedBlockCss("& { color:red; }\n")!.className).toBe("np-custom-css-babbae30d8ad312e");
    expect(blockCssDeclarations(css)).toBeNull();
    expect(blockCssDeclarations("word-spacing: 6px;")).toBe("word-spacing:6px");
    expect(isSupportedBlockCss(css)).toBe(true);
    expect(isBlockCssScopeClass(className)).toBe(true);
    expect(isBlockCssScopeClass("wp-custom-css-0")).toBe(true);
    expect(isBlockCssScopeClass("wp-custom-css-brand")).toBe(false);
    expect(isBlockCssScopeClass(className + "\n")).toBe(false);
    const paragraph = CORE_BLOCKS.find((definition) => definition.name === "core/paragraph")!;
    expect(
      wrapperAttrs(paragraph, {
        customCss: css,
        className: "author np-custom-css-0123456789abcdef",
      }),
    ).toMatchObject({
      class: `author has-custom-css ${className}`,
      style: null,
    });
    expect(wrapperAttrs(paragraph, { customCss: "word-spacing:6px" })).toMatchObject({
      class: "has-custom-css",
      style: "word-spacing:6px",
    });
    expect(wrapperAttrs(group, { className })).not.toHaveProperty("class", className);
    const valid = [
      "> strong,.note { color:red; }",
      "&:hover { > strong { color:red; } }",
      "@media screen and (orientation: landscape) and (prefers-color-scheme: dark) { &:focus-visible{opacity:1;} }",
      "@media (min-width: ١px) { color:red; }", // .NET 的 \d 包含 Unicode 十进制数字。
      "&{&{&{&{color:red;}}}}",
      "&{color:red;}".repeat(64),
      `${Array(16).fill("&").join(",")}{color:red;}`,
      `${Array(12).fill("p").join(" ")}{color:red;}`,
    ];
    for (const source of valid) expect(scopedBlockCss(source), source).not.toBeNull();
    const invalid = [
      "& + body{color:red;}",
      "& ~ div{color:red;}",
      "& &{color:red;}",
      "&:has(a){color:red;}",
      "[href]{color:red;}",
      "@import url(x);",
      "@supports(display:grid){color:red;}",
      "@media screen,print{color:red;}",
      "@media (width > 10px){color:red;}",
      "@media print{}",
      "&{color:expression(alert(1));}",
      "&{background:url(/x);}",
      "&{color:red;} body{position:fixed;}",
      "/* comment */ &{color:red;}",
      "&{color:red;",
      "&{color:red;}}",
      "&{&{&{&{&{color:red;}}}}}",
      "&{color:red;}".repeat(65),
      `${Array(17).fill("&").join(",")}{color:red;}`,
      `a,b,c,d{a,b,c,d{a,b{color:red;}}}`,
      `${Array(13).fill("p").join(" ")}{color:red;}`,
      `${"." + "x".repeat(256)}{color:red;}`,
      " ".repeat(8192) + "&{color:red;}",
      `a,b,c,d{a,b,c,d{${`.${"x".repeat(254)}{color:red;}`.repeat(8)}}}`,
    ];
    for (const source of invalid) expect(scopedBlockCss(source), source).toBeNull();
  });

  it("按 supports 列出，自定义类与样式变体总在", () => {
    expect(supportAttributes(group)).toEqual([
      "align",
      "backgroundColor",
      "customBackgroundColor",
      "textColor",
      "customTextColor",
      "viewportStyles",
      "padding",
      "paddingTop",
      "customPaddingTop",
      "paddingBottom",
      "customPaddingBottom",
      "paddingLeft",
      "customPaddingLeft",
      "paddingRight",
      "customPaddingRight",
      "marginTop",
      "customMarginTop",
      "marginBottom",
      "customMarginBottom",
      "minHeight",
      "minWidth",
      "anchor",
      "className",
      "style",
      "lock",
      "templateLock",
      "gridSpan",
      "gridPosition",
      "flexItem",
    ]);
    const paragraph = CORE_BLOCKS.find((d) => d.name === "core/paragraph")!;
    expect(supportAttributes(paragraph)).toEqual([
      "elements",
      "backgroundColor",
      "customBackgroundColor",
      "textColor",
      "customTextColor",
      "fontSize",
      "customFontSize",
      "fontFamily",
      "fontWeight",
      "fontStyle",
      "lineHeight",
      "letterSpacing",
      "textDecoration",
      "textTransform",
      "textIndent",
      "textColumns",
      "writingMode",
      "fitText",
      "viewportStyles",
      "padding",
      "paddingTop",
      "customPaddingTop",
      "paddingBottom",
      "customPaddingBottom",
      "paddingLeft",
      "customPaddingLeft",
      "paddingRight",
      "customPaddingRight",
      "marginTop",
      "customMarginTop",
      "marginBottom",
      "customMarginBottom",
      "marginLeft",
      "customMarginLeft",
      "marginRight",
      "customMarginRight",
      "anchor",
      "className",
      "style",
      "lock",
      "templateLock",
      "gridSpan",
      "gridPosition",
      "flexItem",
    ]);
    // 定义自己有 align 属性（图片）就不再当隐含属性
    const image = {
      ...CORE_BLOCKS.find((d) => d.name === "core/image")!,
      supports: { align: ["wide"] },
    };
    expect(supportAttributes(image)).not.toContain("align");
    // 组支持两个最小尺寸；引用、引文、诗歌和封面支持高度。
    const coreGroup = CORE_BLOCKS.find((d) => d.name === "core/group")!;
    expect(coreGroup.supports).toMatchObject({ minHeight: true, minWidth: true });
    for (const definition of CORE_BLOCKS.filter((d) => d.name !== "core/group")) {
      const supportsHeight = ["core/quote", "core/pullquote", "core/verse", "core/cover", "core/post-content"].includes(
        definition.name,
      );
      expect(definition.supports?.minHeight ?? false, definition.name).toBe(supportsHeight);
      expect(definition.supports?.minWidth ?? false, definition.name).toBe(false);
      expect(supportAttributes(definition).includes("minHeight")).toBe(supportsHeight);
      expect(supportAttributes(definition)).not.toContain("minWidth");
    }
    const withoutSupports = { ...group };
    delete withoutSupports.supports;
    expect(supportAttributes(withoutSupports)).not.toContain("minHeight");
    expect(supportAttributes(withoutSupports)).not.toContain("minWidth");
    expect(supportAttributes({ ...group, supports: { minHeight: true, minWidth: false } })).toEqual(
      [
        "viewportStyles",
        "minHeight",
        "className",
        "style",
        "lock",
        "templateLock",
        "gridSpan",
        "gridPosition",
        "flexItem",
      ],
    );
    const schema = buildSchema(CORE_BLOCKS);
    expect(schema.nodes[nodeName("core/group")]!.spec.attrs).toMatchObject({
      minHeight: { default: null },
      minWidth: { default: null },
    });
    expect(schema.nodes[nodeName("core/paragraph")]!.spec.attrs).not.toHaveProperty("minHeight");
    expect(schema.nodes[nodeName("core/paragraph")]!.spec.attrs).not.toHaveProperty("minWidth");
  });

  it("画布包装类与前台一致，不合法的值不出类", () => {
    const attrs = {
      align: "wide",
      backgroundColor: "primary",
      textColor: "Bad Slug",
      padding: "30",
      marginTop: "20",
      anchor: "intro",
      className: "promo  x-1 9bad",
      style: "boxed",
    };
    expect(wrapperAttrs(group, attrs)).toEqual({
      class:
        "alignwide has-background has-primary-background-color has-padding-30 has-margin-top-20 is-style-boxed promo x-1",
      id: "intro",
      style: null,
    });
    expect(wrapperAttrs(group, { align: "left", style: "unknown", anchor: "1#abc" })).toEqual({
      class: null,
      id: null,
      style: null,
    });
  });

  it("隐含属性进节点、进存储，往返不丢", () => {
    const schema = buildSchema(definitions);
    const codec = createCodec(schema, indexDefinitions(definitions));
    const tree = {
      v: 1 as const,
      blocks: [
        {
          id: "g",
          type: "core/group",
          attrs: { backgroundColor: "primary", anchor: "2026概览", style: "boxed" },
          children: [{ id: "p", type: "core/paragraph", attrs: { text: "里面" } }],
        },
      ],
    };
    const doc = treeToDoc(codec, tree);
    const node = doc.child(0);
    expect(node.type.name).toBe(nodeName("core/group"));
    expect(node.attrs.backgroundColor).toBe("primary");
    expect(schema.nodes[nodeName("core/paragraph")]!.spec.attrs).toHaveProperty("className");
    expect(docToTree(codec, doc)).toEqual(tree);
    // 画布 DOM 上带包装类与锚点
    const spec = schema.nodes[nodeName("core/group")]!.spec.toDOM!(node) as unknown as readonly [
      string,
      Record<string, unknown>,
    ];
    expect(spec[1]).toMatchObject({
      class: "npe-group np-group has-background has-primary-background-color is-style-boxed",
      id: "2026概览",
    });
  });

  it("锚点的校验和规范化与类名的校验", () => {
    expect(isAnchor("intro-1")).toBe(true);
    expect(isAnchor("123")).toBe(true);
    expect(isAnchor("概览")).toBe(true);
    expect(isAnchor("")).toBe(false);
    expect(isAnchor("目录 章节")).toBe(false);
    expect(isAnchor("目录#章节")).toBe(false);
    expect(isAnchor("目录\u007F章节")).toBe(false);
    expect(normalizeAnchor("2026 目录#第\u007F一章")).toBe("2026-目录-第-一章");
    expect(normalizeAnchor("")).toBeNull();
    expect(isClassName("a b-c _d")).toBe(true);
    expect(isClassName("9a")).toBe(false);
  });
});

describe("画布设备样式", () => {
  it("固定列文章模板在手机画布回到单列，并保留作者的设备列数", () => {
    const template = CORE_BLOCKS.find((block) => block.name === "core/post-template")!;
    const terms = CORE_BLOCKS.find((block) => block.name === "core/term-template")!;
    const group = CORE_BLOCKS.find((block) => block.name === "core/group")!;
    const layout = { type: "grid", columnCount: 3 };
    const postGap = "var(--np-post-template-gap,1.25em)";
    const fixed = layoutStyle(template, { layout })!;
    expect(atob(fixed.className.slice("np-layout-".length))).toBe(`grid|3|0||auto-fill|${postGap}|post-template-compact`);
    expect(fixed.css).toBe(`.${fixed.className}{display:grid;gap:${postGap};grid-template-columns:repeat(3,minmax(0,1fr))}` +
      `@container npe-canvas-width (width <= 600px){.npe-canvas .${fixed.className}{grid-template-columns:1fr}}`);
    expect(layoutStyle(template, { layout: { type: "grid", minimumColumnWidth: "auto" } })).toEqual(fixed);
    expect(layoutStyle(terms, { layout })?.css).toContain("gap:1.25em;");
    expect(layoutStyle(group, { layout })?.css).not.toContain("@container");
    const adaptive = layoutStyle(template, { layout: { ...layout, minimumColumnWidth: "10rem" } })!;
    expect(adaptive.css).toContain("repeat(auto-fill,minmax(max(min(10rem,100%)");
    expect(adaptive.css).not.toContain("@container");
    const legacy = layoutStyle(template, { className: "is-grid" })!;
    expect(legacy.css).toContain("repeat(auto-fill,minmax(min(14rem,100%),1fr))");
    expect(legacy.css).not.toContain("@container");
    const authored = viewportStyleCss(template, {
      layout,
      viewportStyles: { "@mobile": { layout: { columnCount: 3 } } },
    })!;
    expect(authored.stylesheet).toContain(`.${authored.className}{grid-template-columns:repeat(3,minmax(0,1fr))!important}`);
  });

  it("投影到真实容器及布局子项，只覆盖受影响的布局规则", () => {
    const definition = (name: string) => CORE_BLOCKS.find((block) => block.name === name)!;
    const attrs = {
      layout: { type: "flex", orientation: "vertical", justifyContent: "stretch" },
      blockGap: "40",
      viewportStyles: {
        "@mobile": {
          layout: { orientation: null, justifyContent: "right" },
          color: { background: "var:preset|color|base" },
          spacing: { blockGap: null, padding: { left: "var:preset|spacing|30" } },
          dimensions: { minHeight: "9rem" },
          border: { width: "2px", radius: "1rem" },
        },
      },
    };
    const cover = definition("core/cover");
    const rule = viewportStyleCss(cover, attrs)!;
    expect(wrapperAttrs(cover, attrs).class).toContain(rule.className);
    expect(rule.stylesheet).toContain(`.${rule.className}>.np-cover__inner{flex-direction:row!important`);
    expect(rule.stylesheet).toContain("justify-content:flex-end!important");
    expect(rule.stylesheet).not.toContain("display:flex");
    expect(projectViewportStyles(attrs, "@mobile").paddingLeft).toBe("30");
    const styled = viewportStyleCss(definition("core/group"), attrs)!.stylesheet;
    expect(styled).toContain("background-color:var(--np-color-base)!important;background-image:none!important");
    expect(styled).toContain("padding-left:var(--np-spacing-30)!important");
    expect(styled).toContain("gap:var(--np-style-block-gap,.5em)!important");
    expect(styled).toContain("min-height:9rem!important");
    expect(styled).toContain("border-style:solid!important");
    const child = definition("core/spacer");
    expect(supportAttributes(child)).toContain("viewportStyles");
    const item = viewportStyleCss(child, {
      gridPosition: { columnStart: 2, rowStart: 2 },
      gridSpan: { columnSpan: 2 },
      flexItem: { selfStretch: "fixedNoShrink", flexSize: "7rem" },
      viewportStyles: {
        "@mobile": { layout: { columnStart: null, columnSpan: null, selfStretch: null } },
      },
    })!.stylesheet;
    expect(item).toContain("flex-grow:0!important;flex-basis:auto!important;flex-shrink:1!important");
    expect(item).toContain("grid-column:auto!important");
    expect(item).not.toContain("grid-row");
  });

  it("表格设备样式将外观应用到内层表格，外层只接收间距", () => {
    const definition = CORE_BLOCKS.find((block) => block.name === "core/table")!;
    const rule = viewportStyleCss(definition, {
      gradient: "sky",
      viewportStyles: {
        "@mobile": { color: { background: "#fff" } },
        "@tablet": {
          typography: { fontSize: "18px" },
          color: { text: "#123456", gradient: "var:preset|gradient|dusk" },
          spacing: { padding: { left: "1rem" }, margin: { top: "2rem" } },
          border: { width: "3px" },
        },
      },
    })!;
    const figure = `.npe-canvas .${rule.className}`;
    const table = `${figure}>table`;
    expect(rule.stylesheet).toBe(
      `@container npe-canvas-width (width <= 480px){${table}{background-color:#fff!important;background-image:none!important}}` +
      `@container npe-canvas-width (480px < width <= 782px){` +
      `${table}{border-style:solid}${table}{border-width:3px!important}` +
      `${figure}{padding-left:1rem!important;margin-top:2rem!important}` +
      `${table}{font-size:18px!important;color:#123456!important;background:var(--wp--preset--gradient--dusk)!important}}`,
    );
  });

  it("导航按设备保留内联主轴对齐，默认覆盖层只接收间距、换行和横向对齐", () => {
    const definition = CORE_BLOCKS.find((block) => block.name === "core/navigation")!;
    const rule = viewportStyleCss(definition, {
      overlayMenu: "mobile",
      customBlockGap: "24px",
      layout: { type: "flex", orientation: "vertical", justifyContent: "right", flexWrap: "wrap" },
      viewportStyles: {
        "@mobile": {
          spacing: { blockGap: "0px" },
          layout: { orientation: "horizontal", flexWrap: "nowrap", justifyContent: "left" },
        },
      },
    })!;
    const root = `.${rule.className}`;
    const panel = `${root}>.npe-region-navigation-panel`;
    const inline = `:is(${root}>.np-navigation__list,${panel}:not([role="dialog"])>.np-navigation__list)`;
    const overlay = `${panel}[role="dialog"]>.np-navigation__list`;
    expect(rule.stylesheet).toBe(
      `@container npe-canvas-width (width <= 480px){` +
      `.npe-canvas ${inline}{flex-direction:row!important;flex-wrap:nowrap!important;align-items:center!important;justify-content:flex-start!important;gap:0px!important}` +
      `.npe-canvas ${overlay}{flex-wrap:nowrap!important;gap:0px!important;--np-navigation-overlay-align:flex-start!important}}`,
    );

    for (const [justifyContent, mainAxis, crossAxisOverride] of [
      ["right", "flex-end", ";align-items:flex-end!important"],
      ["center", "center", ""],
      ["space-between", "space-between", ";align-items:flex-start!important"],
    ]) {
      const attrs = {
        overlayMenu: "mobile",
        layout: { type: "flex", orientation: "horizontal", justifyContent },
        viewportStyles: { "@tablet": { layout: { orientation: "vertical", flexWrap: "nowrap" } } },
      };
      const tablet = viewportStyleCss(definition, attrs)!;
      const tabletRoot = `.${tablet.className}`;
      const tabletPanel = `${tabletRoot}>.npe-region-navigation-panel`;
      const tabletInline = `:is(${tabletRoot}>.np-navigation__list,${tabletPanel}:not([role="dialog"])>.np-navigation__list)`;
      const tabletOverlay = `${tabletPanel}[role="dialog"]>.np-navigation__list`;
      expect(layoutStyle(definition, attrs)?.css).toContain(`align-items:center;justify-content:${mainAxis}`);
      expect(tablet.stylesheet).toBe(
        `@container npe-canvas-width (480px < width <= 782px){` +
        `.npe-canvas ${tabletInline}{flex-direction:column!important;flex-wrap:nowrap!important${crossAxisOverride}}` +
        `.npe-canvas ${tabletOverlay}{flex-wrap:nowrap!important}}`,
      );
    }
  });

  it("同页画布分别更新断点和按钮盒宽，保留按钮状态与文档", () => {
    const host = document.createElement("div");
    const mirrorHost = document.createElement("div");
    document.body.append(host, mirrorHost);
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: { v: 1, blocks: [{
        id: "buttons", type: "core/buttons", attrs: {}, children: [{
          id: "button", type: "core/button", attrs: {
            text: "按钮",
            tagName: "button",
            viewportStyles: {
              ":focus": { color: { text: "#abc" } },
              "@mobile": { dimensions: { width: "25%" } },
              "@tablet": { ":hover": { dimensions: { width: "var:preset|dimension|custom" } } },
            },
          },
        }],
      }] },
    });
    const mirror = canvas.createMirror(mirrorHost);
    try {
      const button = host.querySelector("button.npe-button")!;
      const name = [...button.classList].find(isBlockCssScopeClass)!;
      const previous = canvas.view.state;
      const stylesheet = () => host.querySelector("style[data-np-layout]")!.textContent!;
      expect(stylesheet()).toContain("@container npe-canvas-width (width <= 480px)");
      setCanvasResponsivePalette(canvas.view, {
        viewportBreakpoints: { tablet: "50em" },
        buttonWidths: [{ slug: "custom", name: "自定义", value: "11rem" }],
      });
      expect(canvas.view.state).toBe(previous);
      expect(button.classList.contains(name)).toBe(true);
      expect(stylesheet()).toContain(`.${name}:is(:focus,[data-npe-style-state="focus"]){color:#abc!important}`);
      expect(stylesheet()).toContain("@container npe-canvas-width (width <= 50rem)");
      expect(stylesheet()).toContain(`.np-button-box:has(>.${name}:is(:hover,[data-npe-style-state="hover"])){--np-button-width:11rem!important`);
      expect(stylesheet()).not.toContain("480px");
      expect(mirrorHost.querySelector("style[data-np-layout]")!.textContent).toContain("480px");
      expect(canvas.view.dom.dataset.npeResponsiveCss).not.toBe(mirror.view.dom.dataset.npeResponsiveCss);
    } finally {
      mirror.destroy();
      canvas.destroy();
      host.remove();
      mirrorHost.remove();
    }
  });

  it("图片路径保留合法分号，设备内的每个元素选择器仍限制在本画布", () => {
    const definition = CORE_BLOCKS.find((block) => block.name === "core/group")!;
    const rule = viewportStyleCss(definition, {
      viewportStyles: {
        "@mobile": {
          background: { backgroundImage: { url: "/uploads/a;b.png" }, backgroundSize: "cover" },
          elements: {
            heading: { color: { gradient: "var:preset|gradient|sky" } },
            link: { ":hover": { color: { text: "#abc" } } },
            script: { color: { text: "#000" } },
          },
        },
        "@tablet": { background: { backgroundImage: { url: "javascript:alert(1)" } } },
      },
    }, { scope: 3 })!;
    const selector = `.npe-canvas [data-npe-responsive-css="3"] .${rule.className}`;
    expect(rule.stylesheet).toContain('background-image:url("/uploads/a\\3b b.png")!important;background-size:cover!important');
    expect(rule.stylesheet).toContain(`${selector} h1,${selector} h2`);
    expect(rule.stylesheet).toContain("background-image:var(--wp--preset--gradient--sky)!important");
    expect(rule.stylesheet).toContain("):hover{color:#abc!important}");
    expect(rule.stylesheet).not.toMatch(/script|alert|782px/);
  });
});

import { FILE_NAME, FILE_DOWNLOAD, DETAILS_SUMMARY, TAB_LABEL } from "./canvas";
import { spacerStyle } from "./layout";
/**
 * 区块定义 → ProseMirror schema。一棵 ProseMirror 文档就是一棵区块树：
 * 每种区块是一种节点，属性是节点属性，子区块是子节点；编辑器不认识的类型是一个原子节点 `np_unknown`，原样保留 JSON。
 * 画布侧另有两处「展开」（见 ./canvas.ts）：图片 / 图集的说明是节点内容（figcaption 就地编辑），表格的 rows 是行 / 格节点。
 */
import { tableAppearanceAttrs } from "./table-authoring";
import { coverDOM } from "./cover";
import { mediaTextDOM, mediaTextDomAttrs } from "./media-text";
import { __ } from "@netpress/editor-sdk";
import {
  Schema,
  DOMParser as PmDOMParser,
  DOMSerializer,
  type DOMOutputSpec,
  type MarkSpec,
  type Node,
  type NodeSpec,
  type NodeType,
} from "prosemirror-model";
import {
  TABLE_CELL,
  TABLE_ROW,
  TABLE_SETUP,
  GALLERY_CAPTION,
  PLAYLIST_CAPTION,
  cellSpanFromDOM,
  canvasModel,
  consumedAttribute,
  hasPlainInlineContent,
  tableCellAlignment,
  tableFooterCount,
  tableHeaderCount,
  tableHeaderRows,
  tableCellAlignmentFromDOM,
} from "./canvas";
import { allowedChildren, contentAttribute, type BlockDefinition } from "./definitions";
import { readVideoTrack } from "../canvas/video-tracks";
import { isAnchor, supportAttributes, wrapperAttrs } from "./supports";
import { buttonWidthStyle, layoutStyle } from "./layout";
import { imageDimensionStyle, readImageDimensions } from "./dimensions";
import { imageEffects, readImageEffects } from "./image-effects";
import { linkRel } from "./link-rel";
import { inlineLinkEntity } from "./link-entity";
import { imageAnchor, readImageAnchor } from "./image-link";
import { listDomAttrs, listNumberStyle } from "./list";
import {
  inlineImageAttrs,
  safeInlineImageSource,
  supportedInline,
  safeAddress,
  inlineLiteralText,
} from "../canvas/figure-html";
import { inlineMathAttrs, inlineMathDOM, normalizeInlineMath } from "./inline-math";
import { footnoteAttrs, footnoteId, footnoteNotes } from "./footnote";

export const FOOTNOTE = "footnote";
export const footnoteSpec: NodeSpec = {
  inline: true,
  group: "inline",
  atom: true,
  attrs: { id: { default: "" }, number: { default: 1 } },
  leafText: (node) => String(node.attrs.number),
  parseDOM: [
    { tag: "sup[data-fn]", priority: 60, getAttrs: (element) => footnoteAttrs(element) ?? false },
  ],
  toDOM: (node) => {
    const id = footnoteId(node.attrs.id);
    return id
      ? [
          "sup",
          { "data-fn": id, class: "fn" },
          ["a", { href: `#${id}`, id: `${id}-link` }, String(node.attrs.number)],
        ]
      : ["sup"];
  },
};

export const INLINE_MATH = "inlineMath";
export const inlineMathSpec: NodeSpec = {
  inline: true,
  group: "inline",
  atom: true,
  attrs: { latex: { default: "" }, mathML: { default: "" } },
  leafText: (node) => String(node.attrs.latex ?? ""),
  parseDOM: [{ tag: "math[data-latex]", getAttrs: (element) => inlineMathAttrs(element) ?? false }],
  toDOM: (node) => {
    const attrs = normalizeInlineMath(node.attrs.latex, node.attrs.mathML);
    return attrs ? inlineMathDOM(attrs) : ["span"];
  },
};

export const INLINE_IMAGE = "inlineImage";
/** 行内图片独立于媒体区块；出处的独立 schema 复用同一规格。 */
export const inlineImageSpec: NodeSpec = {
  inline: true,
  group: "inline",
  atom: true,
  attrs: {
    src: { default: "" },
    alt: { default: "" },
    className: { default: "" },
    style: { default: "" },
  },
  leafText: () => "",
  parseDOM: [
    { tag: "img[src]", priority: 40, getAttrs: (element) => inlineImageAttrs(element) ?? false },
  ],
  toDOM: (node) => {
    if (!safeInlineImageSource(node.attrs.src)) return ["span"];
    const element = document.createElement("img");
    element.setAttribute("src", String(node.attrs.src ?? ""));
    element.setAttribute("alt", String(node.attrs.alt ?? ""));
    element.setAttribute("class", String(node.attrs.className ?? ""));
    element.setAttribute("style", String(node.attrs.style ?? ""));
    const attrs = inlineImageAttrs(element);
    return attrs
      ? [
          "img",
          {
            ...(attrs.className ? { class: attrs.className } : {}),
            ...(attrs.style ? { style: attrs.style } : {}),
            src: attrs.src,
            alt: attrs.alt,
          },
        ]
      : ["span"];
  },
};

/** 未知区块的节点名。 */
export const UNKNOWN = "np_unknown";

/** 节点上放区块属性绑定（区块树的 `bindings`）的属性名；不和区块属性重名。 */
export const BINDINGS_ATTR = "npBindings";

/** 区块树 name 对应的编辑器显示名称，与区块自身属性分开。 */
export const NAME_ATTR = "npName";

/** 发布可见性独立于区块自身属性，避免污染主题包装与插件属性。 */
export const VISIBILITY_ATTR = "npVisibility";

/** 服务端持久化的区块复核标记。 */
export const NEEDS_REVIEW_ATTR = "npNeedsReview";

/** 节点（与文档根）上放钩子忽略表（区块树的 `ignoredHookedBlocks`）的属性名。 */
export const IGNORED_HOOKS_ATTR = "npIgnoredHooked";

/** 当前定义尚未识别的属性，只用于原样往返，不参与画布 DOM。 */
export const EXTRA_ATTRS = "npExtraAttrs";

/**
 * 区块类型 → 节点名（内容表达式里只能用字母数字下划线）：`core/list-item` → `core_list_item`，
 * 命名空间里的点（插件 ID）→ 双下划线：`netpress.samples.events/event-card` → `netpress__samples__events_event_card`。
 */
export function nodeName(type: string): string {
  return type.replace(/\./g, "__").replace(/[^A-Za-z0-9_]/g, "_");
}

/** 旧引用把首段文字存在父块的 text 属性；真正的 paragraph 子块保留自己的标识和属性。 */
export function hasQuoteLead(node: Node): boolean {
  return node.type.name === nodeName("core/quote") && node.firstChild?.attrs.quoteLead === true;
}

const SPACING_TYPES = new Set(["core/paragraph", "core/heading", "core/code"]);

/** 节点类型在画布里的内容模型（buildSchema 记在 spec 上）。 */
export function canvasKind(type: NodeType): "default" | "caption" | "table" {
  const kind = (type.spec as { canvasModel?: unknown }).canvasModel;
  return kind === "caption" || kind === "table" ? kind : "default";
}

/** 把 supports 的包装类与锚点 id 合进最外层元素（画布与前台同一套类名，主题样式表才认得）。 */
function withWrapper(
  spec: DOMOutputSpec,
  definition: BlockDefinition,
  node: Node,
  omitAnchor = false,
): DOMOutputSpec {
  if (!Array.isArray(spec)) return spec;
  const extra = wrapperAttrs(definition, node.attrs);
  if (!extra.class && !extra.id && !extra.style) return spec;
  const [tag, second, ...rest] = spec as [string, ...unknown[]];
  const hasAttrs =
    second !== undefined && second !== null && typeof second === "object" && !Array.isArray(second);
  const attrs: Record<string, unknown> = hasAttrs ? { ...(second as Record<string, unknown>) } : {};
  if (extra.class)
    attrs.class = typeof attrs.class === "string" ? `${attrs.class} ${extra.class}` : extra.class;
  if (extra.id && !omitAnchor) attrs.id = extra.id;
  if (extra.style)
    attrs.style = typeof attrs.style === "string" ? `${attrs.style};${extra.style}` : extra.style;
  const tail = hasAttrs ? rest : second === undefined ? [] : [second, ...rest];
  return [tag, attrs, ...tail] as unknown as DOMOutputSpec;
}

/** 节点的编辑视图（画布里怎么画）。没列出的容器画成 div.npe-block，原子画成占位。 */
function toDOM(definition: BlockDefinition): (node: Node) => DOMOutputSpec {
  const base = baseDOM(definition);
  if (definition.name === "core/button")
    return (node) => [
      "div",
      {
        class: "np-button-box np-block-button-box",
        id: wrapperAttrs(definition, node.attrs).id,
        style: buttonWidthStyle(node.attrs.buttonWidth, undefined, true),
      },
      withWrapper(base(node), definition, node, true),
    ];
  return (node) => withWrapper(base(node), definition, node);
}

/** 未识别的布局对象原样保留，不生成任意 CSS。 */
export function flexLayoutClasses(value: unknown): string[] {
  if (!value || typeof value !== "object" || Array.isArray(value)) return [];
  const layout = value as Record<string, unknown>;
  if (layout.type !== undefined && layout.type !== "flex") return [];
  const classes: string[] = [];
  if (
    typeof layout.justifyContent === "string" &&
    ["left", "center", "right", "space-between"].includes(layout.justifyContent)
  )
    classes.push(`is-content-justification-${layout.justifyContent}`);
  if (
    typeof layout.verticalAlignment === "string" &&
    ["top", "center", "bottom", "stretch"].includes(layout.verticalAlignment)
  )
    classes.push(`are-vertically-aligned-${layout.verticalAlignment}`);
  if (layout.orientation === "vertical") classes.push("is-vertical");
  if (layout.flexWrap === "nowrap") classes.push("is-nowrap");
  return classes;
}

/** 文字方向的类名与 WordPress 静态 HTML 对应，未选时留空。 */
export function textAlignmentClass(value: unknown): string {
  return value === "left" || value === "center" || value === "right"
    ? `has-text-align-${value}`
    : "";
}

/** 旧图片的 url 保存在额外属性里，前台优先用 src，缺省才回退到 url。 */
export function imageSource(attrs: Node["attrs"]): string {
  return text(attrs.src) || text(attrs[EXTRA_ATTRS]?.url);
}

function text(value: unknown): string {
  return typeof value === "string" ? value : "";
}

/** 旧引文逐字显示；显式 HTML 表示仅在惰性模板中读取文案，不挂载作者提供的节点。 */
export function quoteCitationText(node: Node): string {
  const value = text(node.attrs.citation);
  if (node.attrs.citationFormat !== "html" && node.type.name !== nodeName("core/pullquote")) return value;
  const template = document.createElement("template");
  template.innerHTML = value;
  return inlineLiteralText(template.content);
}

/** 原生 DOM/剪贴板也保留安全的引文行内对象，不把图片退成空文字。 */
function quoteCitationDOM(node: Node): HTMLElement | null {
  if (!node.attrs.citation) return null;
  const cite = document.createElement("cite");
  const template = document.createElement("template");
  template.innerHTML = text(node.attrs.citation);
  const paragraph = node.type.schema.nodes[nodeName("core/paragraph")];
  if (
    (node.attrs.citationFormat === "html" || node.type.name === nodeName("core/pullquote")) &&
    paragraph &&
    Array.from(template.content.childNodes).every(supportedInline)
  ) {
    const content = PmDOMParser.fromSchema(node.type.schema).parse(template.content, {
      topNode: paragraph.create(),
      preserveWhitespace: "full",
    }).content;
    cite.appendChild(DOMSerializer.fromSchema(node.type.schema).serializeFragment(content));
  } else cite.textContent = quoteCitationText(node);
  return cite;
}

/** 图注经行内 schema 重新构建，作者 HTML 不直接挂入画布。 */
function tableCaptionDOM(node: Node): HTMLElement | null {
  if (!node.attrs.caption) return null;
  const caption = document.createElement("figcaption");
  caption.className = "npe-caption";
  const template = document.createElement("template");
  template.innerHTML = text(node.attrs.caption);
  const paragraph = node.type.schema.nodes[nodeName("core/paragraph")];
  if (paragraph && Array.from(template.content.childNodes).every(supportedInline)) {
    const content = PmDOMParser.fromSchema(node.type.schema).parse(template.content, {
      topNode: paragraph.create(),
      preserveWhitespace: "full",
    }).content;
    caption.appendChild(DOMSerializer.fromSchema(node.type.schema).serializeFragment(content));
  } else caption.textContent = inlineLiteralText(template.content);
  return caption;
}

/**
 * 画布里的 DOM 与前台同一套类名（np-*），再加编辑器自己的（npe-*）。
 * 图片 / 图集 / 视频 / 嵌入在画布里由节点视图接管（canvas/views），这里的 toDOM 供剪贴板、序列化与测试用。
 */
function baseDOM(definition: BlockDefinition): (node: Node) => DOMOutputSpec {
  if (["core/details", "core/accordion", "core/accordion-item", "core/accordion-heading", "core/accordion-panel", "core/tabs", "core/tab-list", "core/tab-panels", "core/tab-panel"].includes(definition.name)) return node => [
    definition.name === "core/details" ? "details" : definition.name === "core/tab-panel" ? "section" : definition.name === "core/accordion-heading" ? `h${clampLevel(node.attrs.level ?? 3)}` : "div",
    { class: `wp-block-${definition.name.slice(5)}`, ...(definition.name === "core/details" ? { open: node.attrs.showContent ? "" : null, name: node.attrs.name || null } : {}), ...(definition.name === "core/tab-list" ? { role: "tablist" } : {}), ...(definition.name === "core/tab-panel" ? { role: "tabpanel", tabindex: "0" } : {}) }, 0,
  ];
  switch (definition.name) {
    case "core/site-title":
    case "core/site-tagline":
      return (node) => {
        const level = typeof node.attrs.level === "number" ? Math.max(0, Math.min(6, Math.round(node.attrs.level))) : 0;
        return [level ? `h${level}` : "p", { class: definition.name === "core/site-title" ? "np-site-title" : "np-site-tagline", "data-block": definition.name, style: node.attrs.textAlign ? `text-align:${node.attrs.textAlign}` : null }];
      };
    case "core/paragraph":
      return (node) => [
        "p",
        {
          class: [
            "npe-p np-block-paragraph",
            node.attrs.dropCap && "has-drop-cap",
            textAlignmentClass(node.attrs.align),
          ]
            .filter(Boolean)
            .join(" "),
          "data-align": alignAttr(node.attrs.align),
        },
        0,
      ];
    case "core/heading":
      return (node) => [
        `h${clampLevel(node.attrs.level)}`,
        {
          class: ["np-block-heading", textAlignmentClass(node.attrs.align)]
            .filter(Boolean)
            .join(" "),
          "data-align": alignAttr(node.attrs.align),
        },
        0,
      ];
    case "core/list":
      return (node) => {
        const marker = node.attrs.ordered && listNumberStyle(node.attrs.type);
        return [
          node.attrs.ordered ? "ol" : "ul",
          {
            class: "np-block-list",
            start: Number.isInteger(node.attrs.start) ? node.attrs.start : null,
            reversed: node.attrs.reversed === true ? "" : null,
            "data-np-list-type": listNumberStyle(node.attrs.type),
            style: marker && marker !== "decimal" ? `list-style-type:${marker}` : null,
          },
          0,
        ];
      };
    case "core/list-item":
      return () => ["li", { class: "np-block-list-item" }, 0];
    case "core/footnotes":
      return (node) => {
        const ol = document.createElement("ol");
        const paragraph = node.type.schema.nodes[nodeName("core/paragraph")];
        for (const note of footnoteNotes(node.attrs.notes)) {
          const li = document.createElement("li"),
            body = document.createElement("span"),
            back = document.createElement("a");
          body.id = note.id;
          if (paragraph) {
            const template = document.createElement("template");
            template.innerHTML = note.content;
            const content = PmDOMParser.fromSchema(node.type.schema).parse(template.content, {
              topNode: paragraph.create(),
              preserveWhitespace: "full",
            }).content;
            body.append(DOMSerializer.fromSchema(node.type.schema).serializeFragment(content));
          }
          back.href = `#${note.id}-link`;
          back.textContent = "↩︎";
          li.append(body, document.createTextNode(" "), back);
          ol.append(li);
        }
        return [
          "ol",
          { class: "wp-block-footnotes np-block-footnotes" },
          ...Array.from(ol.children),
        ] as DOMOutputSpec;
      };
    case "core/pullquote":
      return (node) => {
        const cite = quoteCitationDOM(node);
        return ["figure", { class: ["np-block-pullquote", textAlignmentClass(node.attrs.textAlign)].filter(Boolean).join(" ") },
          ["blockquote", ["p", 0], ...(cite ? [cite] : [])]];
      };
    case "core/quote":
      return (node) => {
        const cite = quoteCitationDOM(node);
        return [
          "blockquote",
          {
            class: ["np-block-quote", textAlignmentClass(node.attrs.textAlign)]
              .filter(Boolean)
              .join(" "),
          },
          ["div", 0],
          ...(cite ? [cite] : []),
        ];
      };
    case "core/read-more":
      return () => ["a", { class: "np-block-read-more", role: "textbox", "aria-label": __("ReadMore.LinkText"), "data-placeholder": __("ContentBoundary.ReadMore") }, 0];
    case "core/preformatted":
    case "core/verse":
      return (node) => ["pre", {
        class: [definition.name === "core/verse" ? "np-block-verse" : "np-block-preformatted", textAlignmentClass(node.attrs.textAlign)].filter(Boolean).join(" "),
        "aria-label": (definition.name === "core/verse" ? __("Preformatted.PoetryText") : __("Preformatted.Text")),
        "data-placeholder": (definition.name === "core/verse" ? __("Preformatted.PoetryPlaceholder") : __("Preformatted.Placeholder")),
      }, 0];
    case "core/code":
      return (node) => [
        "pre",
        { class: "np-block-code", "data-language": node.attrs.language || null },
        ["code", 0],
      ];
    case "core/shortcode":
      return () => ["pre", { "data-np-shortcode": "" }, 0];
    case "core/markdown":
      return () => ["pre", { "data-np-markdown": "" }, ["code", 0]];
    case "core/image":
      return (node) => {
        const src = imageSource(node.attrs);
        const anchor = imageAnchor(node.attrs);
        const effects = imageEffects(node.attrs, definition);
        // ProseMirror 的 style 字符串经 cssText 会丢弃负宽高和改写单位。
        // 在惰性文档中设置已校验的原始属性，复制时也保留作者尺寸。
        const img = document.createElement("template").content.ownerDocument.createElement("img");
        for (const [name, value] of Object.entries({
          src: src || null,
          alt: node.attrs.isDecorative === true ? "" : text(node.attrs.alt),
          title: typeof node.attrs.title === "string" ? node.attrs.title : null,
          role: node.attrs.isDecorative === true ? "none" : null,
          class: effects.className || null,
          style: [effects.style, imageDimensionStyle(node.attrs)].filter(Boolean).join(";") || null,
          draggable: "false",
        })) {
          if (value !== null) img.setAttribute(name, value);
        }
        return [
          "figure",
          {
            class: "npe-image np-image",
            "data-align": alignAttr(node.attrs.align),
            "data-empty": src ? null : "",
          },
          anchor ? ["a", anchor, img] : img,
          ...(node.attrs.isDecorative === true
            ? []
            : [["figcaption", { class: "npe-caption" }, 0] as DOMOutputSpec]),
        ];
      };
    case "core/gallery":
      if (definition.content.kind === "blocks")
        return (node) => [
          "figure",
          {
            class: "npe-gallery np-gallery",
            "data-columns": String(clampColumns(node.attrs.columns, node.childCount - 1)),
            "data-auto-columns": node.attrs.columns == null ? "" : null,
          },
          0,
        ];
      return (node) => [
        "figure",
        {
          class: "npe-gallery np-gallery",
          "data-columns": String(clampColumns(node.attrs.columns)),
        },
        ["div", { class: "npe-gallery__grid", contenteditable: "false" }],
        ["figcaption", { class: "npe-caption" }, 0],
      ];
    case "core/file":
      return () => ["div", { class: "wp-block-file" }, 0];
    case "core/audio":
      return (node) => ["figure", { class: "npe-audio np-audio wp-block-audio" },
        ["audio", { src: text(node.attrs.src) || null, controls: "", autoplay: node.attrs.autoplay === true ? "" : null,
          loop: node.attrs.loop === true ? "" : null, preload: ["none", "metadata", "auto"].includes(text(node.attrs.preload)) ? text(node.attrs.preload) : null }],
        ["figcaption", { class: "npe-caption" }, 0]];
    case "core/playlist":
      return () => ["figure", { class: "npe-playlist np-playlist wp-block-playlist" }, 0];
    case "core/playlist-track":
      return (node) => ["li", { class: "wp-block-playlist-track", "data-np-track-media": node.attrs.media ?? "" }, text(node.attrs.title)];
    case "core/video":
      return (node) => {
        const src = text(node.attrs.src);
        let hasDefault = false;
        const tracks: DOMOutputSpec[] = (
          Array.isArray(node.attrs.tracks) ? node.attrs.tracks : []
        ).flatMap((value: unknown) => {
          const track = readVideoTrack(value);
          if (!track) return [];
          const selected = track.default === true && !hasDefault;
          if (selected) hasDefault = true;
          return [
            [
              "track",
              {
                src: track.src,
                label: track.label ?? null,
                srclang: track.srcLang ?? null,
                kind: track.kind ?? "subtitles",
                default: selected ? "" : null,
              },
            ] as DOMOutputSpec,
          ];
        });
        const preload = text(node.attrs.preload);
        const children: DOMOutputSpec[] = src
          ? [
              [
                "video",
                {
                  src,
                  poster: text(node.attrs.poster) || null,
                  controls: node.attrs.controls !== false ? "" : null,
                  autoplay: node.attrs.autoplay === true ? "" : null,
                  loop: node.attrs.loop === true ? "" : null,
                  muted: node.attrs.muted === true ? "" : null,
                  playsinline: node.attrs.playsInline !== false ? "" : null,
                  preload: ["none", "metadata", "auto"].includes(preload) ? preload : null,
                },
                ...tracks,
              ],
            ]
          : [];
        if (node.inlineContent) children.push(["figcaption", { class: "npe-caption" }, 0]);
        return [
          "figure",
          { class: "npe-video np-video", "data-empty": src ? null : "" },
          ...children,
        ];
      };
    case "core/embed":
      return (node) => [
        "figure",
        {
          class: "npe-embed np-embed",
          "data-provider": text(node.attrs.provider) || null,
          "data-url": text(node.attrs.url) || null,
        },
        text(node.attrs.url) || __("Embed.Embed"),
      ];
    case "core/table":
      return (node) => {
        const appearance = tableAppearanceAttrs(definition, node.attrs);
        const caption = tableCaptionDOM(node);
        const header = tableHeaderRows(node);
        return [
          "figure",
          { class: "np-block-table" },
          ["table", {
            class: `npe-table${appearance.class ? ` ${appearance.class}` : ""}`,
            style: appearance.style,
            "data-table-setup": node.attrs[TABLE_SETUP] ? "" : null,
            "data-header": header ? "" : null,
            "data-header-rows": header > 1 ? String(header) : null,
            "data-footer-rows": String(tableFooterCount(node.attrs.footerRowCount, node.childCount, header)),
            "data-fixed-layout": node.attrs.hasFixedLayout === true ? "true" : "false",
          }, ["tbody", 0]],
          ...(caption ? [caption] : []),
        ];
      };
    case "core/spacer":
      return (node) => ["div", { class: "np-block-spacer", "aria-hidden": "true", style: spacerStyle(node.attrs) }];
    case "core/separator":
      return (node) => {
        const decorative = node.attrs.tagName === "div";
        const classes = [
          "np-block-separator",
          decorative ? "np-separator" : "",
          node.attrs.opacity === "css" ? "has-css-opacity" : "",
        ]
          .filter(Boolean)
          .join(" ");
        return [decorative ? "div" : "hr", { class: classes || null }];
      };
    case "core/more":
      return (node) => ["div", { "data-block": "core/more", "data-custom-text": node.attrs.customText || "", "data-no-teaser": node.attrs.noTeaser ? "true" : "false" }, text(node.attrs.customText)];
    case "core/nextpage":
      return () => ["div", { "data-block": "core/nextpage" }];
    case "core/freeform":
      return (node) => ["div", { class: "npe-classic" }, text(node.attrs.html)];
    case "core/html":
      return () => ["div", { class: "npe-atom npe-html" }, "HTML"];
    case "core/page-list":
      return () => ["div", { class: "npe-page-list np-page-list wp-block-page-list", "data-block": "core/page-list" }];
    case "core/navigation":
      return (node) => ["nav", { class: "npe-navigation", "aria-label": node.attrs.ariaLabel }, 0];
    case "core/navigation-link":
      return (node) => ["span", { class: "npe-navigation-link", "data-url": node.attrs.url }, 0];
    case "core/home-link":
      return () => ["span", { class: "npe-navigation-link np-block-home-link wp-block-home-link" }, 0];
    case "core/navigation-submenu":
      return () => ["div", { class: "npe-navigation-submenu" }, 0];
    case "core/buttons":
      return (node) => [
        "div",
        {
          class: [
            "npe-buttons np-buttons np-block-buttons",
            ...flexLayoutClasses(node.attrs.layout),
          ].join(" "),
        },
        0,
      ];
    case "core/button":
      return (node) => [
        node.attrs.tagName === "button" ? "button" : "span",
        {
          class: ["npe-button np-button np-block-button", textAlignmentClass(node.attrs.textAlign)]
            .filter(Boolean)
            .join(" "),
          "data-url": node.attrs.tagName === "button" ? null : text(node.attrs.url) || null,
          type:
            node.attrs.tagName === "button"
              ? ["submit", "reset"].includes(node.attrs.type)
                ? node.attrs.type
                : "button"
              : null,
          title: node.attrs.title,
        },
        0,
      ];
    case "core/columns":
      return (node) => [
        "div",
        {
          class: `npe-columns np-columns${node.attrs.isStackedOnMobile === false ? " is-not-stacked-on-mobile" : ""}`,
          "data-vertical-align":
            typeof node.attrs.verticalAlign === "string" && node.attrs.verticalAlign !== "top"
              ? node.attrs.verticalAlign
              : null,
        },
        0,
      ];
    case "core/column":
      return (node) => [
        "div",
        {
          class: `npe-column np-column${["top", "center", "bottom", "stretch"].includes(node.attrs.verticalAlign) ? ` is-vertically-aligned-${node.attrs.verticalAlign}` : ""}`,
          style: node.attrs.width ? `flex-basis:${node.attrs.width}` : null,
        },
        0,
      ];
    case "core/cover":
      return (node) => {
        const layout = layoutStyle(definition, node.attrs);
        return coverDOM(node.attrs, layout ? `is-layout-${layout.mode} ${layout.className}` : "");
      };
    case "core/media-text":
      return (node) => mediaTextDOM(node.attrs);
    case "core/group":
      return (node) => [
        definition.attributes.tagName?.values?.includes(node.attrs.tagName)
          ? node.attrs.tagName
          : "div",
        {
          class:
            "npe-group np-group" + (node.attrs.position === "sticky" ? " is-position-sticky" : ""),
          "aria-label": node.attrs.tagName === "nav" ? node.attrs.ariaLabel : null,
        },
        0,
      ];
    default:
      return definition.content.kind === "none"
        ? () => ["div", { class: "npe-atom", "data-block": definition.name }, definition.title]
        : () => ["div", { class: "npe-block", "data-block": definition.name }, 0];
  }
}

/** 粘贴 / 解析 HTML 时认哪些标签（核心文本区块、图片、表格）。 */
function parseDOM(definition: BlockDefinition): NodeSpec["parseDOM"] {
  if (["core/details", "core/accordion", "core/accordion-item", "core/accordion-heading", "core/accordion-panel", "core/tabs", "core/tab-list", "core/tab-panels", "core/tab-panel"].includes(definition.name)) return [{
    tag: `.wp-block-${definition.name.slice(5)}`, priority: 70,
    getAttrs: element => definition.name === "core/details" ? { showContent: element.hasAttribute("open"), name: element.getAttribute("name") ?? "" } : definition.name === "core/accordion-heading" ? { level: /^H[1-6]$/.test(element.tagName) ? Number(element.tagName.slice(1)) : null } : {},
  }];
  switch (definition.name) {
    case "core/read-more":
      return [{ tag: "a:is(.np-block-read-more,.wp-block-read-more)", priority: 75,
        getAttrs: (element) => ({ linkTarget: element.getAttribute("target") ?? "_self", anchor: element.id || null }),
        contentElement: (element) => {
          const copy = element.cloneNode(true) as HTMLElement;
          copy.querySelectorAll(".screen-reader-text").forEach((child) => child.remove());
          return copy;
        },
      }];
    case "core/verse":
      return [{ tag: "pre:is(.wp-block-verse,.np-block-verse)", priority: 75,
        getAttrs: (element) => ({ anchor: element.id || null, textAlign: ["left", "center", "right"].find((align) => element.classList.contains(`has-text-align-${align}`)) ?? null }) }];
    case "core/preformatted":
      return [{ tag: "pre:not([data-np-shortcode])", priority: 60, getAttrs: (element) => element.matches(".wp-block-verse,.np-block-verse,[data-np-markdown]") ||
        !element.matches(".wp-block-preformatted,.np-block-preformatted") && element.children.length === 1 && element.firstChild instanceof Element && element.firstChild.tagName === "CODE" ? false : { anchor: element.id || null } }];
    case "core/pullquote":
      return [{ tag: "figure:is(.wp-block-pullquote,.np-block-pullquote)", priority: 75,
        getAttrs: (element) => ({ citation: element.querySelector("blockquote > cite")?.innerHTML ?? "", anchor: element.id || null,
          textAlign: ["left", "center", "right"].find((align) => element.classList.contains(`has-text-align-${align}`)) ?? null }),
        contentElement: "blockquote > p",
      }];
    case "core/more":
      return [{ tag: 'div[data-block="core/more"]', priority: 70, getAttrs: (element) => ({ customText: element.getAttribute("data-custom-text") || "", noTeaser: element.getAttribute("data-no-teaser") === "true" }) }];
    case "core/nextpage":
      return [{ tag: 'div[data-block="core/nextpage"]', priority: 70 }];
    case "core/media-text":
      return [{
        tag: "div:is(.wp-block-media-text,.np-media-text,.npe-media-text)",
        priority: 70,
        getAttrs: mediaTextDomAttrs,
        contentElement: ".np-media-text__content, .wp-block-media-text__content",
      }];
    case "core/buttons":
      return [{ tag: "div:is(.wp-block-buttons,.np-block-buttons,.npe-buttons)" }];
    case "core/button":
      return [
        {
          tag: ":is(a,button,span):is(.wp-block-button__link,.np-block-button,.npe-button)",
          priority: 70,
          getAttrs: (element) => ({
            tagName: element.localName === "button" ? "button" : "a",
            type:
              element.localName === "button" &&
              ["submit", "reset"].includes(element.getAttribute("type") ?? "")
                ? element.getAttribute("type")
                : "button",
            title: element.getAttribute("title"),
            anchor: (() => {
              const wrapper = element.parentElement;
              const id = wrapper?.matches("div:is(.wp-block-button,.np-button-box,.np-block-button-box)")
                ? wrapper.getAttribute("id") : null;
              return id && isAnchor(id) ? id : null;
            })(),
            url:
              element.localName !== "button" &&
              safeAddress(
                element.getAttribute("href") ?? element.getAttribute("data-url") ?? "",
                true,
              )
                ? (element.getAttribute("href") ?? element.getAttribute("data-url") ?? "")
                : "",
            target: element.localName === "a" ? element.getAttribute("target") : null,
            rel: element.localName === "a" ? element.getAttribute("rel") : null,
          }),
        },
      ];
    case "core/footnotes":
      return [
        {
          tag: "ol.wp-block-footnotes",
          priority: 60,
          getAttrs: (element) => ({
            notes: footnoteNotes(
              Array.from(element.querySelectorAll(":scope > li")).map((li) => {
                const body = li.querySelector(":scope > span[id]");
                return { id: body?.id, content: body?.innerHTML ?? "" };
              }),
            ),
          }),
        },
      ];
    case "core/paragraph":
      return [{ tag: "p" }];
    case "core/heading":
      return [1, 2, 3, 4, 5, 6].map((level) => ({ tag: `h${level}`, attrs: { level } }));
    case "core/list":
      return [
        { tag: "ul", getAttrs: listDomAttrs },
        { tag: "ol", getAttrs: listDomAttrs },
      ];
    case "core/list-item":
      return [{ tag: "li" }];
    case "core/quote":
      return [
        {
          tag: "blockquote",
          getAttrs: (element) => ({
            ...(() => {
              const cite = element.querySelector(":scope > cite");
              const formatted =
                !!cite?.childElementCount && Array.from(cite.childNodes).every(supportedInline);
              return {
                citation: formatted ? cite!.innerHTML : (cite?.textContent ?? ""),
                citationFormat: formatted ? "html" : null,
              };
            })(),
            anchor: element.getAttribute("id"),
            textAlign:
              ["left", "center", "right"].find((align) =>
                element.classList.contains(`has-text-align-${align}`),
              ) ?? null,
          }),
          contentElement: (element) => {
            // 引文属于属性，粘贴或读取 DOM 时不能再变成引用正文的一段。
            const content = element.cloneNode(true) as HTMLElement;
            content.querySelector(":scope > cite")?.remove();
            return content;
          },
        },
      ];
    case "core/code":
      return [
        {
          tag: "pre:not([data-np-markdown]):not([data-np-shortcode])",
          preserveWhitespace: "full",
          contentElement: (element) =>
            element.childNodes.length === 1 &&
            element.firstElementChild instanceof HTMLElement &&
            element.firstElementChild.localName === "code"
              ? element.firstElementChild
              : element,
          getAttrs: (element) => ({ language: element.getAttribute("data-language") ?? "" }),
        },
      ];
    case "core/shortcode":
      return [{ tag: "pre[data-np-shortcode]", priority: 80, preserveWhitespace: "full" }];
    case "core/markdown":
      return [{ tag: "pre[data-np-markdown]", preserveWhitespace: "full" }];
    case "core/spacer":
      return [{ tag: "div.np-block-spacer", getAttrs: (element) => ({ height: element.style.height || "100px", width: element.style.width || null }) }];
    case "core/separator":
      return [{ tag: "hr" }, { tag: "div.np-separator", getAttrs: () => ({ tagName: "div" }) }];
    case "core/gallery":
      if (definition.content.kind !== "blocks") return undefined;
      return [
        {
          tag: "figure:is(.npe-gallery,.np-gallery,.wp-block-gallery)",
          priority: 65,
          getAttrs: (element) => {
            if (element.hasAttribute("data-auto-columns")) return {};
            const value =
              element.getAttribute("data-columns") ??
              element.className.match(/\bcolumns-(\d+)\b/)?.[1];
            return value ? { columns: clampColumns(Number(value)) } : {};
          },
        },
      ];
    case "core/file":
      return [{ tag: "div.wp-block-file", priority: 80,
        contentElement: element => element.querySelector<HTMLElement>(".npe-file__labels") ?? element,
        getAttrs: element => {
          const name = element.querySelector<HTMLAnchorElement>("a:not([download])");
          const download = element.querySelector<HTMLAnchorElement>("a[download]");
          const preview = element.querySelector<HTMLObjectElement>("object");
          return { href: download?.getAttribute("href") ?? name?.getAttribute("href") ?? null, fileId: name?.id || null, textLinkHref: name?.getAttribute("href") ?? null,
            textLinkTarget: name?.target === "_blank" ? "_blank" : null, showDownloadButton: !!download && !download.hidden,
            displayPreview: !!preview, previewHeight: preview ? (Number.isFinite(parseFloat(preview.style.height)) ? Math.max(0, parseFloat(preview.style.height)) : 600) : null };
        } }];
    case "core/audio":
      return [{ tag: "figure", priority: 70, contentElement: (element) => element.querySelector(":scope > figcaption") ?? element.ownerDocument.createElement("figcaption"),
        getAttrs: (element) => {
          const audio = element.querySelector("audio");
          if (!audio) return false;
          return { src: audio.getAttribute("src") ?? audio.querySelector("source")?.getAttribute("src") ?? "", autoplay: audio.hasAttribute("autoplay"), loop: audio.hasAttribute("loop"),
            preload: ["none", "metadata", "auto"].includes(audio.getAttribute("preload") ?? "") ? audio.getAttribute("preload") : null };
        } }];
    case "core/playlist":
      return [{ tag: "figure:is(.npe-playlist,.np-playlist,.wp-block-playlist)", priority: 75 }];
    case "core/playlist-track":
      return [{ tag: "li.wp-block-playlist-track", getAttrs: (element) => ({ media: Number(element.getAttribute("data-np-track-media")) || null, title: element.textContent ?? "" }) }];
    case "core/image":
      return [
        {
          tag: "figure",
          contentElement: (element) =>
            element.querySelector(":scope > figcaption") ??
            element.ownerDocument.createElement("figcaption"),
          getAttrs: (dom) => {
            const img = dom.querySelector("img");
            return img ? imageAttrs(img) : false;
          },
        },
        { tag: "img[src]", getAttrs: (dom) => imageAttrs(dom) },
      ];
    case "core/table": {
      const getAttrs = (dom: HTMLElement) => {
        const table = dom.localName === "table" ? dom : dom.querySelector("table");
        if (!table) return false;
        const caption = dom.querySelector(":scope > figcaption") ?? table.querySelector(":scope > caption");
        const rows = table.querySelectorAll(":scope > :is(thead,tbody,tfoot) > tr, :scope > tr").length;
        const head = table.hasAttribute("data-header-rows") ? Number(table.getAttribute("data-header-rows")) :
          table.querySelectorAll(":scope > thead > tr").length;
        const header = tableHeaderCount(head, rows, table.hasAttribute("data-header") || table.querySelector("tr:first-child th") !== null);
        return {
          hasHeader: header > 0,
          headerRowCount: header > 1 ? header : 0,
          [TABLE_SETUP]: table.hasAttribute("data-table-setup"),
          footerRowCount: tableFooterCount(
            table.hasAttribute("data-footer-rows") ? Number(table.getAttribute("data-footer-rows")) : table.querySelectorAll(":scope > tfoot > tr").length,
            rows,
            header,
          ),
          hasFixedLayout: table.hasAttribute("data-fixed-layout")
            ? table.getAttribute("data-fixed-layout") === "true"
            : table.classList.contains("has-fixed-layout") || table.style.tableLayout !== "auto",
          ...(caption ? { caption: caption.innerHTML } : {}),
        };
      };
      const contentElement = (dom: HTMLElement) => {
        const table = (dom.localName === "table" ? dom : dom.querySelector("table")!).cloneNode(true) as HTMLElement;
        table.querySelectorAll("caption").forEach((caption) => caption.remove());
        // HTML 允许 tfoot 写在 tbody 前，存储始终按头、体、脚的阅读顺序展开。
        const sections = Array.from(table.children);
        for (const tag of ["THEAD", "TBODY", "TFOOT"])
          for (const section of sections) if (section.tagName === tag) table.append(section);
        return table;
      };
      return [
        { tag: "figure:is(.np-block-table,.wp-block-table)", priority: 70, getAttrs, contentElement },
        { tag: "table", getAttrs, contentElement },
      ];
    }
    default:
      return undefined;
  }
}

function imageAttrs(img: Element): Record<string, unknown> {
  const anchor = img.parentElement;
  return {
    src: img.getAttribute("src") ?? "",
    ...(img.hasAttribute("title") ? { title: img.getAttribute("title") } : {}),
    ...(img.getAttribute("role") !== "none" && anchor?.localName === "a"
      ? readImageAnchor(anchor)
      : {}),
    ...readImageDimensions(img as HTMLElement),
    ...(readImageEffects(img) ?? {}),
    alt: img.getAttribute("role") === "none" ? "" : (img.getAttribute("alt") ?? ""),
    ...(img.getAttribute("role") === "none" ? { isDecorative: true } : {}),
  };
}

function alignAttr(value: unknown): string | null {
  return typeof value === "string" && value !== "left" && value !== "none" ? value : null;
}

function clampLevel(value: unknown): number {
  const level = typeof value === "number" ? Math.round(value) : 2;
  return Math.min(6, Math.max(1, level));
}

/** 图集列数 1–8，缺省 3。 */
export function clampColumns(value: unknown, images = 0): number {
  const columns =
    typeof value === "number" ? Math.round(value) : images > 0 ? Math.min(3, images) : 3;
  return Math.min(8, Math.max(1, columns));
}

/** 内容表达式：按内容模型；同一组定义里按名字限定父子；画布侧的展开优先。 */
function contentExpression(
  definition: BlockDefinition,
  definitions: readonly BlockDefinition[],
): string | undefined {
  if (hasPlainInlineContent(definition))
    return definition.name === "core/code"
      ? `(text | ${INLINE_IMAGE} | ${INLINE_MATH} | ${FOOTNOTE})*`
      : "text*";
  const model = canvasModel(definition);
  if (model.kind === "playlist")
    return definitions.some((d) => d.name === "core/playlist-track")
      ? `${nodeName("core/playlist-track")}* ${PLAYLIST_CAPTION}`
      : PLAYLIST_CAPTION;
  if (model.kind === "gallery")
    return definitions.some((d) => d.name === "core/image")
      ? `${nodeName("core/image")}* ${GALLERY_CAPTION}`
      : GALLERY_CAPTION;
  if (model.kind === "file") return `${FILE_NAME} ${FILE_DOWNLOAD}`;
  if (model.kind === "tabs") return `${TAB_LABEL}*`;
  if (definition.name === "core/details") return `${DETAILS_SUMMARY} block*`;
  if (model.kind === "caption") return "inline*";
  if (model.kind === "table") return `${TABLE_ROW}+`;
  const content = definition.content;
  const children = definitions.filter((child) => child.parent?.includes(definition.name));
  const anyBlock = ["block", ...children.map((child) => nodeName(child.name))].join(" | ");
  switch (content.kind) {
    case "inline":
      return "inline*";
    case "textblocks": {
      if (definition.name === "core/quote") return `(${anyBlock})+`;
      const allowed = allowedChildren(content);
      return `${nodeName("core/paragraph")} (${allowed ? allowed.map(nodeName).join(" | ") : anyBlock})*`;
    }
    case "blocks": {
      if (definition.name === "core/cover") return "block*";
      const allowed = allowedChildren(content);
      const many = definition.name.startsWith("core/accordion") || ["core/tabs", "core/tab-panels", "core/tab-panel"].includes(definition.name) ? "*" : ["core/group", "core/navigation", "core/comments", "core/comment-template", "core/comments-pagination", "core/social-links", "core/columns", "core/column"].includes(definition.name) ? "*" : "+";
      return allowed
        ? `(${allowed.map(nodeName).join(" | ")})${many}`
        : children.length > 0
          ? `(${anyBlock})${many}`
          : `block${many}`;
    }
    case "none":
      return undefined;
  }
}

/** 节点属性：`id` + 定义里除内容属性（与画布展开的属性）外的属性，缺省值取 schema 的 default（没有就 null）。 */
function nodeAttrs(definition: BlockDefinition): Record<string, { default: unknown }> {
  // v：属性结构的版本（存储里的 v），原样带着走
  const attrs: Record<string, { default: unknown }> = {
    id: { default: null },
    npMenuSourceId: { default: null },
    npSharedNavigationEditable: { default: false },
    v: { default: null },
    [NAME_ATTR]: { default: null },
    [VISIBILITY_ATTR]: { default: null },
    [NEEDS_REVIEW_ATTR]: { default: false },
    // 属性绑定（服务端渲染时按数据源换值）：编辑器不改它，只原样带着走
    [BINDINGS_ATTR]: { default: null },
    // 区块钩子的忽略表（42 第 4 周）：钩子区块实体化后、或在「插件」面板关掉后记在锚点上
    [IGNORED_HOOKS_ATTR]: { default: null },
    [EXTRA_ATTRS]: { default: null },
  };
  const content = contentAttribute(definition.content);
  if (definition.name === "core/paragraph") attrs.quoteLead = { default: false };
  if (canvasModel(definition).kind === "table") attrs[TABLE_SETUP] = { default: false };
  const consumed = consumedAttribute(definition);
  for (const [name, schema] of Object.entries(definition.attributes)) {
    if (name === content || name === consumed) continue;
    attrs[name] = { default: schema.default ?? null };
  }
  // supports 的隐含属性（对齐、颜色、间距、锚点、自定义类、样式变体）
  for (const name of supportAttributes(definition)) attrs[name] = { default: null };
  return attrs;
}

/** 行内标记：与服务端行内白名单一致；链接排最前，序列化时在最外层。 */
const MARKS: Record<string, MarkSpec> = {
  link: {
    attrs: {
      href: {},
      title: { default: null },
      target: { default: null },
      rel: { default: null },
      class: { default: null },
      entityId: { default: null },
      entityType: { default: null },
    },
    inclusive: false,
    parseDOM: [
      {
        tag: "a[href]",
        getAttrs: (dom) => {
          const entity = inlineLinkEntity(dom.getAttribute("data-id"), dom.getAttribute("data-type"));
          return {
            href: dom.getAttribute("href"),
            title: dom.getAttribute("title"),
            target: dom.getAttribute("target") === "_blank" ? "_blank" : null,
            rel: linkRel(dom.getAttribute("rel"), dom.getAttribute("target") === "_blank"),
            class: dom.getAttribute("class"),
            entityId: entity?.id ?? null,
            entityType: entity?.type ?? null,
          };
        },
      },
    ],
    toDOM: (mark) => [
      "a",
      {
        href: mark.attrs.href,
        title: mark.attrs.title,
        target: mark.attrs.target === "_blank" ? "_blank" : null,
        rel: linkRel(mark.attrs.rel, mark.attrs.target === "_blank"),
        class: mark.attrs.class,
        "data-id": mark.attrs.entityId,
        "data-type": mark.attrs.entityType,
      },
      0,
    ],
  },
  language: {
    attrs: { lang: { default: "" }, dir: { default: "ltr" } },
    parseDOM: [
      {
        tag: "bdo",
        getAttrs: (dom) => {
          const dir = dom.getAttribute("dir") ?? "ltr";
          return dir === "ltr" || dir === "rtl"
            ? { lang: dom.getAttribute("lang") ?? "", dir }
            : false;
        },
      },
    ],
    toDOM: (mark) => [
      "bdo",
      {
        lang: typeof mark.attrs.lang === "string" ? mark.attrs.lang : "",
        dir: mark.attrs.dir === "rtl" ? "rtl" : "ltr",
      },
      0,
    ],
  },
  strong: { parseDOM: [{ tag: "strong" }, { tag: "b" }], toDOM: () => ["strong", 0] },
  em: { parseDOM: [{ tag: "em" }, { tag: "i" }], toDOM: () => ["em", 0] },
  underline: { parseDOM: [{ tag: "u" }], toDOM: () => ["u", 0] },
  strike: { parseDOM: [{ tag: "s" }, { tag: "del" }], toDOM: () => ["s", 0] },
  code: {
    parseDOM: [
      {
        tag: "code",
        getAttrs: (element) => {
          const pre = element.parentElement;
          return pre?.localName === "pre" && !pre.matches(".np-block-preformatted,.wp-block-preformatted,.np-block-verse,.wp-block-verse") &&
            pre.children.length === 1 && pre.firstChild === element ? false : null;
        },
      },
    ],
    toDOM: () => ["code", 0],
  },
  note: {
    attrs: { id: {} },
    inclusive: false,
    excludes: "",
    parseDOM: [{
      tag: "mark.wp-note[data-id]",
      priority: 60,
      getAttrs: element => {
        const id = Number((element as HTMLElement).dataset.id);
        return Number.isSafeInteger(id) && id > 0 ? { id } : false;
      },
    }],
    toDOM: mark => ["mark", { class: "wp-note", "data-id": String(mark.attrs.id) }, 0],
  },
  mark: { parseDOM: [{ tag: "mark" }], toDOM: () => ["mark", 0] },
  inlineFontSize: {
    attrs: { size: {} },
    parseDOM: [{
      tag: "span[style]",
      getAttrs: (element) => {
        const size = (element as HTMLElement).style.fontSize;
        return /^[0-9]{1,4}(?:\.[0-9]{1,6})?(?:px|em|rem|vw|vh)$/i.test(size) ? { size } : false;
      },
    }],
    toDOM: (mark) => ["span", { style: `font-size: ${mark.attrs.size};` }, 0],
  },
  kbd: { parseDOM: [{ tag: "kbd" }], toDOM: () => ["kbd", 0] },
  sub: { parseDOM: [{ tag: "sub" }], toDOM: () => ["sub", 0] },
  sup: { parseDOM: [{ tag: "sup" }], toDOM: () => ["sup", 0] },
  abbr: {
    attrs: { title: { default: null } },
    parseDOM: [
      {
        tag: "abbr",
        getAttrs: (element) => ({ title: element.getAttribute("title") }),
      },
    ],
    toDOM: (mark) => ["abbr", mark.attrs.title ? { title: mark.attrs.title } : {}, 0],
  },
  time: {
    attrs: { datetime: { default: null } },
    parseDOM: [
      {
        tag: "time",
        getAttrs: (element) => ({ datetime: element.getAttribute("datetime") }),
      },
    ],
    toDOM: (mark) => ["time", mark.attrs.datetime ? { datetime: mark.attrs.datetime } : {}, 0],
  },
};

/** 由区块定义生成 schema。 */
export function buildSchema(definitions: readonly BlockDefinition[], topLevelBlocks?: readonly string[]): Schema {
  const documentContent = definitions.some((definition) => definition.name === "core/nextpage") ? "(block | content_body)+" : "block+";
  const nodes: Record<string, NodeSpec> = {
    doc: { content: topLevelBlocks ? `(${topLevelBlocks.map(nodeName).join(" | ")})*` : documentContent, topLevelBlocks, attrs: { [IGNORED_HOOKS_ATTR]: { default: null } } },
    text: { group: "inline" },
    [INLINE_MATH]: inlineMathSpec,
    [FOOTNOTE]: footnoteSpec,
    [INLINE_IMAGE]: {
      ...inlineImageSpec,
      parseDOM: [
        {
          tag: "img[src]",
          priority: 60,
          context: [
            ...definitions
              .filter((d) => d.content.kind === "inline" || canvasModel(d).kind === "caption")
              .map((d) => `${nodeName(d.name)}/`),
            `${TABLE_CELL}/`,
          ].join("|"),
          getAttrs: (element) => inlineImageAttrs(element) ?? false,
        },
        ...inlineImageSpec.parseDOM!,
      ],
    },
    hard_break: {
      inline: true,
      group: "inline",
      selectable: false,
      parseDOM: [{ tag: "br" }],
      toDOM: () => ["br"],
    },
  };
  let hasTable = false;
  // ProseMirror按schema登记顺序选择可生成的默认子块；目录新增原子块不能改变空正文的段落占位。
  const orderedDefinitions = [
    ...definitions.filter(definition => definition.name === "core/paragraph"),
    ...definitions.filter(definition => definition.name !== "core/paragraph"),
  ];
  const seenBlocks = new Map<string, string>();
  for (const definition of orderedDefinitions) {
    const name = nodeName(definition.name);
    const existing = seenBlocks.get(name);
    if (existing && existing !== definition.name) {
      throw new Error(`Block node name collision: "${existing}" and "${definition.name}" both map to "${name}".`);
    }
    if (!existing && name in nodes) {
      throw new Error(`Block node name collision: "${definition.name}" conflicts with reserved node "${name}".`);
    }
    seenBlocks.set(name, definition.name);
    const model = canvasModel(definition);
    const spec: NodeSpec = { attrs: nodeAttrs(definition), toDOM: toDOM(definition) };
    spec.multiple = definition.supports?.multiple !== false;
    spec.npeBlock = true;
    spec.contentRole = definition.supports?.contentRole === true || Object.values(definition.attributes).some(attribute => attribute.role === "content");
    spec.ancestor = definition.ancestor?.map(nodeName) ?? [];
    // 只能出现在特定父区块里的，不进 block 组（内容表达式按名字指定）
    // GET /blocks 给的是空数组、本地镜像是 undefined：都算「没有父级限制」
    if (!definition.parent || definition.parent.length === 0) spec.group = "block";
    // core/post-content 在编辑器中是文档根；分页符不进入任意容器的 block 组。
    if (definition.name === "core/nextpage") spec.group = "content_body";
    if (definition.name === "core/accordion-heading") spec.marks = Object.keys(MARKS).filter(name => name !== "link").join(" ");
    if (["core/read-more", "core/home-link"].includes(definition.name)) spec.marks = Object.keys(MARKS).filter((name) => name !== "link").join(" ");
    if (["core/preformatted", "core/verse"].includes(definition.name)) spec.whitespace = "pre";
    const rules = parseDOM(definition);
    if (rules) spec.parseDOM = rules;
    const content = contentExpression(definition, definitions);
    if (content) spec.content = content;
    spec.freeContainer =
      definition.name === "core/quote" ||
      (definition.content.kind === "blocks" && !allowedChildren(definition.content));
    if (model.kind !== "default") {
      // 展开成内容的原子：边界不让退格 / 回车跨过去，整块可拖
      (spec as Record<string, unknown>).canvasModel = model.kind;
      spec.isolating = true;
      spec.defining = true;
      spec.draggable = true;
      if (model.kind === "table") {
        hasTable = true;
        spec.tableRole = "table";
      }
    } else if (definition.content.kind === "none") {
      spec.atom = true;
      spec.draggable = true;
      spec.selectable = true;
    }
    if (definition.content.kind === "inline") {
      if (!SPACING_TYPES.has(definition.name)) spec.defining = true;
      if (hasPlainInlineContent(definition)) {
        spec.code = true;
        spec.marks = definition.name === "core/code" ? "_" : "";
      }
    }
    if (definition.content.kind === "blocks") spec.isolating = ["core/column", "core/accordion", "core/accordion-item", "core/accordion-panel", "core/tabs", "core/tab-panels", "core/tab-panel"].includes(definition.name);
    if (definition.name === "core/accordion-heading") spec.isolating = true;
    nodes[name] = spec;
  }
  if (definitions.some((d) => canvasModel(d).kind === "gallery")) {
    nodes[GALLERY_CAPTION] = {
      content: "inline*",
      selectable: false,
      defining: true,
      isolating: true,
      parseDOM: [{ tag: "figure:is(.npe-gallery,.np-gallery,.wp-block-gallery) > figcaption" }],
      toDOM: () => ["figcaption", { class: "npe-caption npe-gallery__caption" }, 0],
    };
  }
  if (definitions.some((d) => canvasModel(d).kind === "playlist")) {
    nodes[PLAYLIST_CAPTION] = {
      content: "inline*", selectable: false, defining: true, isolating: true,
      parseDOM: [{ tag: "figure:is(.npe-playlist,.np-playlist,.wp-block-playlist) > figcaption" }],
      toDOM: () => ["figcaption", { class: "npe-caption npe-playlist__caption" }, 0],
    };
  }
  if (definitions.some(d => d.name === "core/details")) nodes[DETAILS_SUMMARY] = {
    content: "inline*", selectable: false, defining: true, isolating: true,
    marks: Object.keys(MARKS).filter(name => name !== "link").join(" "),
    parseDOM: [{ tag: "details > summary" }], toDOM: () => ["summary", 0],
  };
  if (definitions.some(d => d.name === "core/tab-list")) nodes[TAB_LABEL] = {
    attrs: { extra: { default: null } }, content: "inline*", selectable: false, defining: true, isolating: true,
    marks: Object.keys(MARKS).filter(name => name !== "link").join(" "),
    parseDOM: [{ tag: ".wp-block-tab-list > :is(button, [role='tab'])" }],
    // 作者画布需要文字光标，访客按钮由服务端单独渲染。
    toDOM: () => ["div", { role: "tab", class: "wp-block-tab-list__tab" }, 0],
  };
  if (definitions.some(d => d.name === "core/file")) for (const [name, button] of [[FILE_NAME, false], [FILE_DOWNLOAD, true]] as const) nodes[name] = {
    content: "inline*", selectable: false, defining: true, isolating: true,
    marks: Object.keys(MARKS).filter(name => name !== "link").join(" "),
    parseDOM: [{ tag: button ? ".wp-block-file a[download]" : ".wp-block-file a:not([download])" }],
    toDOM: () => ["a", button ? { class: "wp-block-file__button wp-element-button", download: "" } : {}, 0],
  };
  if (hasTable) {
    nodes[TABLE_ROW] = {
      tableRole: "row",
      content: `${TABLE_CELL}*`,
      parseDOM: [{ tag: "tr" }],
      toDOM: () => ["tr", 0],
    };
    nodes[TABLE_CELL] = {
      tableRole: "cell",
      content: "inline*",
      isolating: true,
      attrs: {
        align: { default: null },
        colspan: { default: 1 },
        rowspan: { default: 1 },
        colwidth: { default: null },
      },
      parseDOM: ["td", "th"].map((tag) => ({
        tag,
        getAttrs: (element: HTMLElement) => ({
          align: tableCellAlignmentFromDOM(element),
          ...cellSpanFromDOM(element),
        }),
      })),
      toDOM: (node) => {
        const align = tableCellAlignment(node.attrs.align);
        return [
          "td",
          {
            class: align ? `has-text-align-${align}` : null,
            colspan: node.attrs.colspan > 1 ? node.attrs.colspan : null,
            rowspan: node.attrs.rowspan > 1 ? node.attrs.rowspan : null,
          },
          0,
        ];
      },
    };
  }
  nodes[UNKNOWN] = {
    group: "block",
    atom: true,
    draggable: true,
    selectable: true,
    attrs: {
      id: { default: null },
      type: { default: "" },
      json: { default: "{}" },
      [NAME_ATTR]: { default: null },
      [VISIBILITY_ATTR]: { default: null },
      lock: { default: null },
      templateLock: { default: null },
    },
    toDOM: (node) => [
      "div",
      { class: "npe-atom npe-unknown", "data-block": node.attrs.type },
      String(node.attrs.type),
    ],
  };
  return new Schema({ nodes, marks: MARKS });
}

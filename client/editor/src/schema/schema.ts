/**
 * 区块定义 → ProseMirror schema。一棵 ProseMirror 文档就是一棵区块树：
 * 每种区块是一种节点，属性是节点属性，子区块是子节点；编辑器不认识的类型是一个原子节点 `np_unknown`，原样保留 JSON。
 */
import {
  Schema,
  type DOMOutputSpec,
  type MarkSpec,
  type Node,
  type NodeSpec,
} from "prosemirror-model";
import { allowedChildren, contentAttribute, type BlockDefinition } from "./definitions";
import { supportAttributes, wrapperAttrs } from "./supports";

/** 未知区块的节点名。 */
export const UNKNOWN = "np_unknown";

/**
 * 区块类型 → 节点名（内容表达式里只能用字母数字下划线）：`core/list-item` → `core_list_item`，
 * 命名空间里的点（插件 ID）→ 双下划线：`netpress.samples.events/event-card` → `netpress__samples__events_event_card`。
 */
export function nodeName(type: string): string {
  return type.replace(/\./g, "__").replace(/[^A-Za-z0-9_]/g, "_");
}

const SPACING_TYPES = new Set(["core/paragraph", "core/heading", "core/code"]);

/** 把 supports 的包装类与锚点 id 合进最外层元素（画布与前台同一套类名，主题样式表才认得）。 */
function withWrapper(spec: DOMOutputSpec, definition: BlockDefinition, node: Node): DOMOutputSpec {
  if (!Array.isArray(spec)) return spec;
  const extra = wrapperAttrs(definition, node.attrs);
  if (!extra.class && !extra.id) return spec;
  const [tag, second, ...rest] = spec as [string, ...unknown[]];
  const hasAttrs =
    second !== undefined && second !== null && typeof second === "object" && !Array.isArray(second);
  const attrs: Record<string, unknown> = hasAttrs ? { ...(second as Record<string, unknown>) } : {};
  if (extra.class)
    attrs.class = typeof attrs.class === "string" ? `${attrs.class} ${extra.class}` : extra.class;
  if (extra.id) attrs.id = extra.id;
  const tail = hasAttrs ? rest : second === undefined ? [] : [second, ...rest];
  return [tag, attrs, ...tail] as unknown as DOMOutputSpec;
}

/** 节点的编辑视图（画布里怎么画）。没列出的容器画成 div.npe-block，原子画成占位。 */
function toDOM(definition: BlockDefinition): (node: Node) => DOMOutputSpec {
  const base = baseDOM(definition);
  return (node) => withWrapper(base(node), definition, node);
}

function baseDOM(definition: BlockDefinition): (node: Node) => DOMOutputSpec {
  switch (definition.name) {
    case "core/paragraph":
      return (node) => ["p", { class: "npe-p", "data-align": alignAttr(node.attrs.align) }, 0];
    case "core/heading":
      return (node) => [
        `h${clampLevel(node.attrs.level)}`,
        { "data-align": alignAttr(node.attrs.align) },
        0,
      ];
    case "core/list":
      return (node) =>
        node.attrs.ordered
          ? ["ol", { start: node.attrs.start === 1 ? null : node.attrs.start }, 0]
          : ["ul", 0];
    case "core/list-item":
      return () => ["li", 0];
    case "core/quote":
      return () => ["blockquote", 0];
    case "core/code":
      return (node) => ["pre", { "data-language": node.attrs.language || null }, ["code", 0]];
    case "core/image":
      return (node) => {
        const img: DOMOutputSpec = [
          "img",
          { src: node.attrs.src || null, alt: node.attrs.alt || "", draggable: "false" },
        ];
        return ["figure", { class: "npe-image", "data-align": alignAttr(node.attrs.align) }, img];
      };
    case "core/separator":
      return () => ["hr"];
    case "core/html":
      return () => ["div", { class: "npe-atom npe-html" }, "HTML"];
    case "core/columns":
      return () => ["div", { class: "npe-columns np-columns" }, 0];
    case "core/column":
      return (node) => [
        "div",
        {
          class: "npe-column np-column",
          style: node.attrs.width ? `flex-basis:${node.attrs.width}` : null,
        },
        0,
      ];
    case "core/group":
      return () => ["div", { class: "npe-group np-group" }, 0];
    default:
      return definition.content.kind === "none"
        ? () => ["div", { class: "npe-atom", "data-block": definition.name }, definition.title]
        : () => ["div", { class: "npe-block", "data-block": definition.name }, 0];
  }
}

/** 粘贴 / 解析 HTML 时认哪些标签（只给核心文本区块；第 4 周的粘贴转换再扩）。 */
function parseDOM(definition: BlockDefinition): NodeSpec["parseDOM"] {
  switch (definition.name) {
    case "core/paragraph":
      return [{ tag: "p" }];
    case "core/heading":
      return [1, 2, 3, 4, 5, 6].map((level) => ({ tag: `h${level}`, attrs: { level } }));
    case "core/list":
      return [
        { tag: "ul", attrs: { ordered: false } },
        { tag: "ol", attrs: { ordered: true } },
      ];
    case "core/list-item":
      return [{ tag: "li" }];
    case "core/quote":
      return [{ tag: "blockquote" }];
    case "core/code":
      return [{ tag: "pre", preserveWhitespace: "full" }];
    case "core/separator":
      return [{ tag: "hr" }];
    default:
      return undefined;
  }
}

function alignAttr(value: unknown): string | null {
  return typeof value === "string" && value !== "left" && value !== "none" ? value : null;
}

function clampLevel(value: unknown): number {
  const level = typeof value === "number" ? Math.round(value) : 2;
  return Math.min(6, Math.max(1, level));
}

/** 内容表达式：按内容模型；同一组定义里按名字限定父子。 */
function contentExpression(definition: BlockDefinition): string | undefined {
  const content = definition.content;
  switch (content.kind) {
    case "inline":
      return "inline*";
    case "textblocks": {
      const allowed = allowedChildren(content);
      return `${nodeName("core/paragraph")} (${allowed ? allowed.map(nodeName).join(" | ") : "block"})*`;
    }
    case "blocks": {
      const allowed = allowedChildren(content);
      return allowed ? `(${allowed.map(nodeName).join(" | ")})+` : "block+";
    }
    case "none":
      return undefined;
  }
}

/** 节点属性：`id` + 定义里除内容属性外的属性，缺省值取 schema 的 default（没有就 null）。 */
function nodeAttrs(definition: BlockDefinition): Record<string, { default: unknown }> {
  // v：属性结构的版本（存储里的 v），原样带着走
  const attrs: Record<string, { default: unknown }> = {
    id: { default: null },
    v: { default: null },
  };
  const content = contentAttribute(definition.content);
  for (const [name, schema] of Object.entries(definition.attributes)) {
    if (name === content) continue;
    attrs[name] = { default: schema.default ?? null };
  }
  // supports 的隐含属性（对齐、颜色、间距、锚点、自定义类、样式变体）
  for (const name of supportAttributes(definition)) attrs[name] = { default: null };
  return attrs;
}

/** 行内标记：与服务端行内白名单一致；链接排最前，序列化时在最外层。 */
const MARKS: Record<string, MarkSpec> = {
  link: {
    attrs: { href: {}, title: { default: null } },
    inclusive: false,
    parseDOM: [
      {
        tag: "a[href]",
        getAttrs: (dom) => ({ href: dom.getAttribute("href"), title: dom.getAttribute("title") }),
      },
    ],
    toDOM: (mark) => ["a", { href: mark.attrs.href, title: mark.attrs.title }, 0],
  },
  strong: { parseDOM: [{ tag: "strong" }, { tag: "b" }], toDOM: () => ["strong", 0] },
  em: { parseDOM: [{ tag: "em" }, { tag: "i" }], toDOM: () => ["em", 0] },
  underline: { parseDOM: [{ tag: "u" }], toDOM: () => ["u", 0] },
  strike: { parseDOM: [{ tag: "s" }, { tag: "del" }], toDOM: () => ["s", 0] },
  code: { parseDOM: [{ tag: "code" }], toDOM: () => ["code", 0] },
  mark: { parseDOM: [{ tag: "mark" }], toDOM: () => ["mark", 0] },
  sub: { parseDOM: [{ tag: "sub" }], toDOM: () => ["sub", 0] },
  sup: { parseDOM: [{ tag: "sup" }], toDOM: () => ["sup", 0] },
};

/** 由区块定义生成 schema。 */
export function buildSchema(definitions: readonly BlockDefinition[]): Schema {
  const nodes: Record<string, NodeSpec> = {
    doc: { content: "block+" },
    text: { group: "inline" },
    hard_break: {
      inline: true,
      group: "inline",
      selectable: false,
      parseDOM: [{ tag: "br" }],
      toDOM: () => ["br"],
    },
  };
  for (const definition of definitions) {
    const name = nodeName(definition.name);
    const spec: NodeSpec = { attrs: nodeAttrs(definition), toDOM: toDOM(definition) };
    // 只能出现在特定父区块里的，不进 block 组（内容表达式按名字指定）
    // GET /blocks 给的是空数组、本地镜像是 undefined：都算「没有父级限制」
    if (!definition.parent || definition.parent.length === 0) spec.group = "block";
    const rules = parseDOM(definition);
    if (rules) spec.parseDOM = rules;
    const content = contentExpression(definition);
    if (content) spec.content = content;
    if (definition.content.kind === "none") {
      spec.atom = true;
      spec.draggable = true;
      spec.selectable = true;
    }
    if (definition.content.kind === "inline") {
      if (!SPACING_TYPES.has(definition.name)) spec.defining = true;
      if (definition.name === "core/code") {
        spec.code = true;
        spec.marks = "";
      }
    }
    if (definition.content.kind === "blocks") spec.isolating = definition.name === "core/column";
    nodes[name] = spec;
  }
  nodes[UNKNOWN] = {
    group: "block",
    atom: true,
    draggable: true,
    selectable: true,
    attrs: { id: { default: null }, type: { default: "" }, json: { default: "{}" } },
    toDOM: (node) => [
      "div",
      { class: "npe-atom npe-unknown", "data-block": node.attrs.type },
      String(node.attrs.type),
    ],
  };
  return new Schema({ nodes, marks: MARKS });
}

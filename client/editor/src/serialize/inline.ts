/**
 * 行内富文本 ↔ ProseMirror 片段。存储里是受限 HTML 字符串（含 kbd 与带 lang/dir 的 bdo），
 * 标记的嵌套顺序由 schema 决定（链接最外层），同一片段序列化两次字节相同。
 */
import { DOMParser, DOMSerializer, Fragment, type Node, type Schema } from "prosemirror-model";
import { supportedInline, inlineLiteralText } from "../canvas/figure-html";
import { INLINE_IMAGE, INLINE_MATH, FOOTNOTE } from "../schema/schema";

const parsers = new WeakMap<Schema, DOMParser>();
const serializers = new WeakMap<Schema, DOMSerializer>();

function parserFor(schema: Schema): DOMParser {
  let parser = parsers.get(schema);
  if (!parser) {
    parser = DOMParser.fromSchema(schema);
    parsers.set(schema, parser);
  }
  return parser;
}

function serializerFor(schema: Schema): DOMSerializer {
  let serializer = serializers.get(schema);
  if (!serializer) {
    serializer = DOMSerializer.fromSchema(schema);
    serializers.set(schema, serializer);
  }
  return serializer;
}

/** 受限 HTML → 行内片段。正文可保留边缘空格，同时沿用 HTML 内部的空白规则。 */
export function parseInline(
  schema: Schema,
  html: string,
  into: Node,
  preserveWhitespace: boolean | "edges" = false,
): Fragment {
  if (!html) return Fragment.empty;
  const container = document.createElement("template");
  container.innerHTML = html;
  const keepEdges = preserveWhitespace === "edges";
  if (keepEdges) {
    // 临时文字把片段边缘变成普通行内位置，让解析器保留分段产生的首尾空格。
    container.content.prepend("\u2060");
    container.content.append("\u2060");
  }
  const whitespace = into.type.spec.code || into.type.spec.whitespace === "pre" || preserveWhitespace === true
    ? "full" as const
    : false;
  const content = parserFor(schema).parse(container.content, { topNode: into, preserveWhitespace: whitespace }).content;
  return keepEdges ? content.cut(1, content.size - 1) : content;
}

/** 行内片段 → 受限 HTML。 */
export function serializeInline(schema: Schema, fragment: Fragment): string {
  if (fragment.size === 0) return "";
  const container = document.createElement("div");
  container.appendChild(serializerFor(schema).serializeFragment(fragment, { document }));
  return container.innerHTML;
}

/** 代码伴随格式只接受文字与安全图片；图片的纯文字贡献为空，旧正文始终按字面读取。 */
export function codeInlineFragment(
  schema: Schema,
  node: Node,
  text: string,
  formattedText: unknown,
): Fragment {
  if (typeof formattedText === "string" && formattedText) {
    // 模板保持惰性，危险元素与地址在进入 ProseMirror 之前就退回字面正文。
    const template = document.createElement("template");
    template.innerHTML = formattedText;
    if (
      !template.content.querySelector("br") &&
      inlineLiteralText(template.content) === text &&
      Array.from(template.content.childNodes).every(supportedInline)
    ) {
      const fragment = parserFor(schema).parse(template.content, {
        topNode: node,
        preserveWhitespace: "full",
      }).content;
      let valid = true;
      fragment.forEach((child) => {
        if (
          !child.isText &&
          child.type.name !== INLINE_IMAGE &&
          child.type.name !== INLINE_MATH &&
          child.type.name !== FOOTNOTE
        )
          valid = false;
      });
      if (valid && fragment.textBetween(0, fragment.size) === text) return fragment;
    }
  }
  return text ? Fragment.from(schema.text(text)) : Fragment.empty;
}

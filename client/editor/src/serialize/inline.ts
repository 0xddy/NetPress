/**
 * 行内富文本 ↔ ProseMirror 片段。存储里是受限 HTML 字符串（strong / em / a / code / mark / sub / sup / s / u / br），
 * 标记的嵌套顺序由 schema 决定（链接最外层），同一片段序列化两次字节相同。
 */
import { DOMParser, DOMSerializer, Fragment, type Node, type Schema } from "prosemirror-model";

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

/** 受限 HTML → 行内片段（解析进一个段落，块级标签剥壳留文字）。 */
export function parseInline(
  schema: Schema,
  html: string,
  into: Node,
  preserveWhitespace = false,
): Fragment {
  if (!html) return Fragment.empty;
  const container = document.createElement("div");
  container.innerHTML = html;
  const options =
    into.type.spec.code || preserveWhitespace
      ? { topNode: into, preserveWhitespace: "full" as const }
      : { topNode: into };
  return parserFor(schema).parse(container, options).content;
}

/** 行内片段 → 受限 HTML。 */
export function serializeInline(schema: Schema, fragment: Fragment): string {
  if (fragment.size === 0) return "";
  const container = document.createElement("div");
  container.appendChild(serializerFor(schema).serializeFragment(fragment, { document }));
  return container.innerHTML;
}

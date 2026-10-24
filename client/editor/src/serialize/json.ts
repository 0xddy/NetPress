/**
 * JSON 区块树 ↔ ProseMirror 文档。
 * - 属性按定义顺序输出，等于缺省值的省略；同一棵树往返后字节相同（自动保存去重与修订对比的前提）；
 * - 未知类型进 `np_unknown` 节点，原样保留；
 * - 列表项 / 引用在 ProseMirror 里是「第一段 + 子区块」，存储里是「text 属性 + children」。
 */
import type { Block, BlockTree } from "@netpress/editor-sdk";
import { Fragment, type Node, type NodeType, type Schema } from "prosemirror-model";
import type { BlockDefinition } from "../schema/definitions";
import { UNKNOWN, nodeName } from "../schema/schema";
import { isId, newId } from "./ids";
import { parseInline, serializeInline } from "./inline";

/** 序列化上下文：schema 与定义表。 */
export interface Codec {
  readonly schema: Schema;
  readonly definitions: ReadonlyMap<string, BlockDefinition>;
}

/** 建一个编解码上下文。 */
export function createCodec(
  schema: Schema,
  definitions: ReadonlyMap<string, BlockDefinition>,
): Codec {
  return { schema, definitions };
}

/** 区块树 → 文档。空树给一个空段落（文档至少要有一个区块）。 */
export function treeToDoc(codec: Codec, tree: BlockTree | null | undefined): Node {
  const blocks = (tree?.blocks ?? [])
    .map((block) => blockToNode(codec, block))
    .filter((node): node is Node => node !== null);
  const doc = codec.schema.nodes.doc!;
  if (blocks.length === 0) return doc.createAndFill()!;
  return doc.create(null, blocks);
}

/** 文档 → 区块树。缺 id 的节点在这里拿到 id（与服务端保存时补 id 的行为一致）。 */
export function docToTree(codec: Codec, doc: Node): BlockTree {
  const blocks: Block[] = [];
  doc.forEach((node) => blocks.push(nodeToBlock(codec, node)));
  return { v: 1, blocks };
}

function typeOf(codec: Codec, name: string): NodeType | undefined {
  return codec.schema.nodes[nodeName(name)];
}

function blockToNode(codec: Codec, block: Block): Node | null {
  const definition = codec.definitions.get(block.type);
  const type = definition ? typeOf(codec, block.type) : undefined;
  if (!definition || !type) {
    return codec.schema.nodes[UNKNOWN]!.create({
      id: isId(block.id) ? block.id : null,
      type: block.type,
      json: JSON.stringify(block),
    });
  }

  const attrs: Record<string, unknown> = { id: isId(block.id) ? block.id : null };
  const content = definition.content;
  const contentAttribute = "attribute" in content ? content.attribute : null;
  for (const name of Object.keys(definition.attributes)) {
    if (name === contentAttribute) continue;
    const value = block.attrs?.[name];
    attrs[name] = value === undefined ? (definition.attributes[name]?.default ?? null) : value;
  }

  switch (content.kind) {
    case "inline": {
      const shell = type.create(attrs);
      return type.create(attrs, parseInline(codec.schema, textOf(block, contentAttribute!), shell));
    }
    case "textblocks": {
      const paragraph = typeOf(codec, "core/paragraph")!;
      const shell = paragraph.create();
      const first = paragraph.create(
        null,
        parseInline(codec.schema, textOf(block, contentAttribute!), shell),
      );
      const children = childrenOf(codec, block, content.allowed);
      return type.createAndFill(attrs, [first, ...children]) ?? type.create(attrs, [first]);
    }
    case "blocks": {
      const children = childrenOf(codec, block, content.allowed);
      return (
        type.createAndFill(attrs, children.length > 0 ? children : undefined) ??
        type.create(attrs, children)
      );
    }
    case "none":
      return type.create(attrs);
  }
}

function textOf(block: Block, attribute: string): string {
  const value = block.attrs?.[attribute];
  return typeof value === "string" ? value : "";
}

function childrenOf(codec: Codec, block: Block, allowed?: readonly string[]): Node[] {
  const nodes: Node[] = [];
  for (const child of block.children ?? []) {
    // 容器里不允许的类型（旧数据、插件区块）也保留：进未知节点
    const node =
      allowed && !allowed.includes(child.type) && codec.definitions.has(child.type)
        ? null
        : blockToNode(codec, child);
    if (node) nodes.push(node);
  }
  return nodes;
}

function nodeToBlock(codec: Codec, node: Node): Block {
  if (node.type.name === UNKNOWN) {
    const raw = JSON.parse(String(node.attrs.json)) as Block;
    return isId(node.attrs.id) && raw.id !== node.attrs.id ? { ...raw, id: node.attrs.id } : raw;
  }

  const definition = [...codec.definitions.values()].find(
    (d) => nodeName(d.name) === node.type.name,
  )!;
  const content = definition.content;
  const contentAttribute = "attribute" in content ? content.attribute : null;
  const attrs: Record<string, unknown> = {};
  for (const [name, schema] of Object.entries(definition.attributes)) {
    if (name === contentAttribute) {
      const html =
        content.kind === "inline"
          ? serializeInline(codec.schema, node.content)
          : serializeInline(codec.schema, firstParagraph(node));
      if (html !== "" || schema.default !== "") attrs[name] = html;
      continue;
    }
    const value = node.attrs[name];
    if (value === undefined || value === null) continue;
    if (schema.default !== undefined && JSON.stringify(value) === JSON.stringify(schema.default))
      continue;
    attrs[name] = value;
  }

  const block: { id: string; type: string; attrs?: Record<string, unknown>; children?: Block[] } = {
    id: isId(node.attrs.id) ? node.attrs.id : newId(),
    type: definition.name,
  };
  if (Object.keys(attrs).length > 0) block.attrs = attrs;
  if (content.kind === "blocks" || content.kind === "textblocks") {
    const children: Block[] = [];
    node.forEach((child, _offset, index) => {
      if (content.kind === "textblocks" && index === 0) return;
      children.push(nodeToBlock(codec, child));
    });
    if (children.length > 0) block.children = children;
  }
  return block;
}

function firstParagraph(node: Node): Fragment {
  return node.childCount > 0 ? node.child(0).content : Fragment.empty;
}

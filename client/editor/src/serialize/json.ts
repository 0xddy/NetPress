import { FILE_NAME, FILE_DOWNLOAD, DETAILS_SUMMARY, TAB_LABEL } from "../schema/canvas";
/**
 * JSON 区块树 ↔ ProseMirror 文档。
 * - 属性按定义顺序输出，等于缺省值的省略；同一棵树往返后字节相同（自动保存去重与修订对比的前提）；
 * - 未知类型进 `np_unknown` 节点，原样保留；
 * - 列表项 / 引用在 ProseMirror 里是「第一段 + 子区块」，存储里是「text 属性 + children」。
 */
import type { Block, BlockTree } from "@netpress/editor-sdk";
import { Fragment, type Node, type NodeType, type Schema } from "prosemirror-model";
import {
  TABLE_CELL,
  TABLE_ROW,
  TABLE_SETUP,
  canvasModel,
  GALLERY_CAPTION,
  PLAYLIST_CAPTION,
  consumedAttribute,
  hasPlainInlineContent,
  readTableRowData,
  tableFooterCount,
  tableHeaderCount,
  tableHeaderRows,
  tableSectionRemaining,
  cellSpan,
  tableCellAlignment,
  type TableRowData,
} from "../schema/canvas";
import { allowedChildren, contentAttribute, type BlockDefinition } from "../schema/definitions";
import {
  BINDINGS_ATTR,
  EXTRA_ATTRS,
  IGNORED_HOOKS_ATTR,
  NAME_ATTR,
  NEEDS_REVIEW_ATTR,
  VISIBILITY_ATTR,
  UNKNOWN,
  INLINE_IMAGE,
  INLINE_MATH,
  FOOTNOTE,
  hasQuoteLead,
  nodeName,
} from "../schema/schema";
import { supportAttributes } from "../schema/supports";
import { MINIMUM_DIMENSIONS } from "../schema/dimensions";
import { LAYOUT_ATTRIBUTES } from "../schema/layout";
import { isId, newId } from "./ids";
import { codeInlineFragment, parseInline, serializeInline } from "./inline";

// 原生查询同时保存 raw 配置和扁平编辑值；显式重置不能被省略后回退到旧 raw 值。
const QUERY_VALUES = new Set(["postType", "perPage", "offset", "pages", "orderBy", "order", "author", "authors", "search", "sticky", "inherit", "excludeCurrent", "taxonomy", "terms", "termFilters", "parents", "exclude", "formats"]);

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

function objectValue(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function blockShape(value: unknown): value is Block {
  return objectValue(value) && typeof value["type"] === "string" &&
    (value["attrs"] === undefined || objectValue(value["attrs"])) &&
    (value["children"] === undefined || (Array.isArray(value["children"]) && value["children"].every(blockShape)));
}

/** 检查外部 JSON 的树形结构，同时允许旧稿和未注册的区块类型。 */
export function hasBlockTreeBlocks(value: unknown): value is Record<string, unknown> & Pick<BlockTree, "blocks"> {
  return objectValue(value) && Array.isArray(value["blocks"]) && value["blocks"].every(blockShape);
}

/** 区块树 → 文档。空树给一个空段落（文档至少要有一个区块）。 */
export function treeToDoc(codec: Codec, tree: BlockTree | null | undefined): Node {
  const blocks = (tree?.blocks ?? [])
    .map((block) => blockToNode(codec, block))
    .filter((node): node is Node => node !== null);
  const doc = codec.schema.nodes.doc!;
  const ignored = stringList(tree?.ignoredHookedBlocks);
  const attrs = ignored ? { [IGNORED_HOOKS_ATTR]: ignored } : null;
  if (blocks.length === 0) return doc.createAndFill(attrs)!;
  return doc.create(attrs, blocks);
}

/** 文档 → 区块树。缺 id 的节点在这里拿到 id（与服务端保存时补 id 的行为一致）。 */
export function docToTree(codec: Codec, doc: Node): BlockTree {
  const blocks: Block[] = [];
  doc.forEach((node) => blocks.push(nodeToBlock(codec, node)));
  const ignored = stringList(doc.attrs[IGNORED_HOOKS_ATTR]);
  return ignored ? { v: 1, blocks, ignoredHookedBlocks: ignored } : { v: 1, blocks };
}

/** 非空的字符串数组（钩子忽略表）；别的都当没有。 */
function stringList(value: unknown): readonly string[] | null {
  if (!Array.isArray(value)) return null;
  const list = value.filter((item): item is string => typeof item === "string" && item !== "");
  return list.length > 0 ? list : null;
}

function typeOf(codec: Codec, name: string): NodeType | undefined {
  return codec.schema.nodes[nodeName(name)];
}

function unknownBlock(codec: Codec, block: Block): Node {
  return codec.schema.nodes[UNKNOWN]!.create({
    id: isId(block.id) ? block.id : null,
    type: block.type,
    [NAME_ATTR]: block.name ?? null,
    [VISIBILITY_ATTR]: block.visibility ?? null,
    json: JSON.stringify(block),
    lock: block.attrs?.lock ?? null,
    templateLock: block.attrs?.templateLock ?? null,
  });
}

function blockToNode(codec: Codec, block: Block): Node | null {
  const definition = codec.definitions.get(block.type);
  const type = definition ? typeOf(codec, block.type) : undefined;
  if (!definition || !type) return unknownBlock(codec, block);

  block = upgradeList(block);
  // 旧版最新评论必须在 schema 补 displayContent 缺省值之前迁移。
  if (block.type === "core/latest-comments" && typeof block.attrs?.displayExcerpt === "boolean") {
    const { displayExcerpt, ...values } = block.attrs;
    block = {
      ...block,
      attrs: { ...values, displayContent: values.displayContent ?? (displayExcerpt ? "excerpt" : "none") },
    };
  }
  const attrs: Record<string, unknown> = {
    id: isId(block.id) ? block.id : null,
    v: typeof block.v === "number" ? block.v : null,
    [NAME_ATTR]: block.name ?? null,
    [VISIBILITY_ATTR]: block.visibility ?? null,
    [NEEDS_REVIEW_ATTR]: block.needsReview === true,
    [BINDINGS_ATTR]: block.bindings && typeof block.bindings === "object" ? block.bindings : null,
    [IGNORED_HOOKS_ATTR]: stringList(block.ignoredHookedBlocks),
  };
  const content = definition.content;
  const textAttribute = contentAttribute(content);
  const model = canvasModel(definition);
  const consumed = consumedAttribute(definition);
  for (const name of Object.keys(definition.attributes)) {
    if (name === textAttribute || name === consumed) continue;
    const value = block.attrs?.[name];
    attrs[name] = value === undefined ? (definition.attributes[name]?.default ?? null) : value;
  }
  // 旧正文缺少原生模式字段时保留旧显示；新插入节点仍采用 schema 的原生缺省。
  if (definition.name === "core/post-excerpt" && block.attrs?.excerptLength === undefined && (block.v ?? 1) < 2)
    attrs.excerptLength = null;
  if (definition.name === "core/post-author" && block.attrs?.showAvatar === undefined && (block.v ?? 1) < 2)
    attrs.showAvatar = false;
  for (const name of supportAttributes(definition)) {
    const value = block.attrs?.[name];
    attrs[name] = value === undefined ? null : value;
  }
  const known = new Set([...Object.keys(definition.attributes), ...supportAttributes(definition)]);
  const extra = Object.fromEntries(
    Object.entries(block.attrs ?? {}).filter(([name]) => !known.has(name) && !(definition.name === "core/tabs" && name === "editorActiveTabIndex")),
  );
  attrs[EXTRA_ATTRS] = Object.keys(extra).length > 0 ? extra : null;

  // 画布侧的展开：说明进节点内容，表格的 rows 进行 / 格节点
  if (model.kind === "file") {
    return type.create(attrs, [FILE_NAME, FILE_DOWNLOAD].map((name, index) => {
      const helper = codec.schema.nodes[name]!;
      return helper.create(null, parseInline(codec.schema, textOf(block, index ? "downloadButtonText" : "fileName"), helper.create()));
    }));
  }
  if (model.kind === "tabs") {
    const label = codec.schema.nodes[TAB_LABEL]!;
    const tabs = Array.isArray(block.attrs?.tabs) ? block.attrs.tabs : [];
    return type.create(attrs, tabs.map(value => {
      const item = value && typeof value === "object" ? value as Record<string, unknown> : {};
      const { label: html, ...extra } = item;
      return label.create({ extra }, parseInline(codec.schema, typeof html === "string" ? html : "", label.create()));
    }));
  }
  if (model.kind === "caption") {
    return captionedNode(type, attrs, textOf(block, model.attribute));
  }
  if (model.kind === "playlist") {
    const tracks = (block.children ?? []).filter((child) => child.type === "core/playlist-track")
      .map((track) => blockToNode(codec, track)).filter((child): child is Node => child !== null);
    const caption = codec.schema.nodes[PLAYLIST_CAPTION]!;
    tracks.push(caption.create(null, parseInline(codec.schema, textOf(block, "caption"), caption.create())));
    return type.create(attrs, tracks);
  }
  if (model.kind === "gallery") {
    const legacy = Array.isArray(block.attrs?.items) ? block.attrs.items : [];
    const images = block.children?.length
      ? block.children.filter((child) => child.type === "core/image")
      : legacy
          .filter((id) => typeof id === "number" && Number.isSafeInteger(id) && id > 0)
          .map((id) => ({ id: newId(), type: "core/image", attrs: { media: id } }));
    const nodes = images
      .map((image) => blockToNode(codec, image))
      .filter((node): node is Node => node?.type.name === nodeName("core/image"));
    const caption = codec.schema.nodes[GALLERY_CAPTION]!;
    nodes.push(
      caption.create(null, parseInline(codec.schema, textOf(block, "caption"), caption.create())),
    );
    return type.create(attrs, nodes);
  }
  if (model.kind === "table") {
    const sourceRows = block.attrs?.[model.attribute];
    attrs[TABLE_SETUP] = Array.isArray(sourceRows) && sourceRows.length === 0;
    const count = Array.isArray(sourceRows) ? Math.max(1, sourceRows.length) : 1;
    const header = tableHeaderCount(attrs.headerRowCount, count, attrs.hasHeader === true);
    if (header) attrs.hasHeader = true;
    attrs.headerRowCount = header > 1 ? header : 0;
    attrs.footerRowCount = tableFooterCount(attrs.footerRowCount, count, header);
    return type.create(
      attrs,
      tableRows(
        codec,
        readTableRowData(sourceRows, header, attrs.footerRowCount),
      ),
    );
  }

  switch (content.kind) {
    case "inline": {
      // 纯文本属性保留实体、标签、缩进和空行。
      if (hasPlainInlineContent(definition)) {
        const source = textOf(block, textAttribute!);
        if (definition.name === "core/code") {
          // 伴随字段只在导入时读取；此后格式和文字均以节点内容为准。
          attrs.formattedText = null;
          return type.create(
            attrs,
            codeInlineFragment(
              codec.schema,
              type.create(attrs),
              source,
              block.attrs?.formattedText,
            ),
          );
        }
        return type.create(attrs, source === "" ? undefined : codec.schema.text(source));
      }
      const shell = type.create(attrs);
      const keepEdges = block.type === "core/paragraph" || block.type === "core/heading";
      return type.create(attrs, parseInline(codec.schema, textOf(block, textAttribute!), shell, keepEdges ? "edges" : false));
    }
    case "textblocks": {
      const paragraph = definition.name === "core/details" ? codec.schema.nodes[DETAILS_SUMMARY]! : typeOf(codec, "core/paragraph")!;
      const shell = paragraph.create();
      if (definition.name === "core/quote") {
        const children = (block.children ?? []).map((child) => {
          const node = blockToNode(codec, child);
          return node && type.contentMatch.matchType(node.type) ? node : unknownBlock(codec, child);
        });
        const text = textOf(block, textAttribute!);
        if (text || children.length === 0)
          children.unshift(
            paragraph.create({ quoteLead: true }, parseInline(codec.schema, text, shell)),
          );
        return type.createChecked(attrs, children);
      }
      const first = paragraph.create(
        null,
        parseInline(codec.schema, textOf(block, textAttribute!), shell, block.type === "core/list-item" ? "edges" : false),
      );
      const children = childrenOf(codec, block, allowedChildren(content));
      return type.createAndFill(attrs, [first, ...children]) ?? type.create(attrs, [first]);
    }
    case "blocks": {
      const children = childrenOf(codec, block, allowedChildren(content));
      if (definition.name === "core/tabs") {
        const listIndex = children.findIndex(child => child.type.name === nodeName("core/tab-list"));
        const list = children[listIndex];
        const panels = children.find(child => child.type.name === nodeName("core/tab-panels"));
        if (list && panels && list.childCount < panels.childCount) {
          const labels: Node[] = []; list.forEach(label => labels.push(label));
          const helper = codec.schema.nodes[TAB_LABEL]!;
          while (labels.length < panels.childCount) labels.push(helper.create(null, parseInline(codec.schema, String(panels.child(labels.length).attrs.label ?? ""), helper.create())));
          children[listIndex] = list.copy(Fragment.fromArray(labels));
        }
      }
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

/** 旧数据：core/list 的 items 字符串数组 → core/list-item 子区块（服务端保存时也做同样的升级）。 */
function upgradeList(block: Block): Block {
  if (block.type !== "core/list") return block;
  const items = block.attrs?.items;
  if (!Array.isArray(items) || items.length === 0) return block;
  const rest: Record<string, unknown> = { ...(block.attrs ?? {}) };
  delete rest.items;
  const children: Block[] = items.map((text) => ({
    id: newId(),
    type: "core/list-item",
    attrs: { text: typeof text === "string" ? text : "" },
  }));
  return { ...block, attrs: rest, children: [...children, ...(block.children ?? [])] };
}

function childrenOf(codec: Codec, block: Block, allowed?: readonly string[]): Node[] {
  const nodes: Node[] = [];
  for (const child of block.children ?? []) {
    // 固定类型容器按静态内容模型构造；未知插件区块保留其原始数据。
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
  const textAttribute = contentAttribute(content);
  const model = canvasModel(definition);
  const attrs: Record<string, unknown> = {};
  for (const [name, schema] of Object.entries(definition.attributes)) {
    if (definition.name === "core/code" && name === "formattedText") {
      let marked = false;
      node.content.forEach((child) => {
        if (
          child.marks.length ||
          child.type.name === INLINE_IMAGE ||
          child.type.name === INLINE_MATH ||
          child.type.name === FOOTNOTE
        )
          marked = true;
      });
      if (marked) attrs.formattedText = serializeInline(codec.schema, node.content);
      continue;
    }
    if (model.kind === "file" && ["fileName", "downloadButtonText"].includes(name)) {
      const html = serializeInline(codec.schema, node.child(name === "fileName" ? 0 : 1).content);
      if (html !== "" || schema.default !== "") attrs[name] = html;
      continue;
    }
    if (model.kind !== "default" && name === model.attribute) {
      if (definition.name === "core/image" && node.attrs.isDecorative === true) continue;
      if (model.kind === "caption" || model.kind === "gallery" || model.kind === "playlist") {
        const rich = model.kind === "gallery" || model.kind === "playlist" ? node.lastChild : node;
        const html = rich ? serializeInline(codec.schema, rich.content) : "";
        if (html !== "" || schema.default !== "") attrs[name] = html;
      } else if (model.kind === "tabs") {
        const tabs: Record<string, unknown>[] = [];
        node.forEach(label => tabs.push({ ...label.attrs.extra, label: serializeInline(codec.schema, label.content) }));
        attrs[name] = tabs;
      } else {
        attrs[name] = node.attrs[TABLE_SETUP] ? [] : rowsOf(codec, node);
      }
      continue;
    }
    if (name === textAttribute) {
      if (definition.name === "core/quote" && !hasQuoteLead(node)) continue;
      const html = hasPlainInlineContent(definition)
        ? node.textContent
        : content.kind === "inline"
          ? serializeInline(codec.schema, node.content)
          : serializeInline(codec.schema, firstParagraph(node));
      if (html !== "" || schema.default !== "") attrs[name] = html;
      continue;
    }
    let value = node.attrs[name];
    // 上传占位的本地地址只在浏览器会话里有效。
    if (typeof value === "string" && value.startsWith("blob:") &&
        (name === "src" && ["core/image", "core/audio", "core/video"].includes(definition.name) ||
          name === "href" && definition.name === "core/file")) continue;
    if (model.kind === "table" && name === "footerRowCount")
      value = tableFooterCount(value, node.childCount, tableHeaderRows(node));
    if (model.kind === "table" && name === "headerRowCount") {
      const header = tableHeaderRows(node);
      value = header > 1 ? header : 0;
    }
    if (
      definition.name === "core/button" &&
      node.attrs.tagName === "button" &&
      ["url", "target", "rel"].includes(name)
    )
      continue;
    if (model.kind === "gallery" && name === "items") {
      // 子区块是唯一编辑来源；旧宿主仍可按其原顺序读取媒体 ID。
      const ids: number[] = [];
      node.forEach((child) => {
        const media = child.attrs.media;
        if (child.type.name === nodeName("core/image") && Number.isSafeInteger(media) && media > 0)
          ids.push(media);
      });
      if (ids.length) attrs.items = ids;
      continue;
    }
    if (definition.name === "core/query" && node.attrs[EXTRA_ATTRS]?.query && QUERY_VALUES.has(name)) {
      if (value !== undefined) attrs[name] = value;
      continue;
    }
    if ((definition.name === "core/post-excerpt" && name === "excerptLength") ||
        (definition.name === "core/post-author" && name === "showAvatar")) {
      if (value !== undefined) attrs[name] = value;
      continue;
    }
    if (value === undefined || value === null) continue;
    if (
      definition.name === "core/image" &&
      node.attrs.isDecorative === true &&
      (name === "link" || (name === "alt" && !node.attrs[BINDINGS_ATTR]?.alt))
    )
      continue;
    if (schema.default !== undefined && JSON.stringify(value) === JSON.stringify(schema.default))
      continue;
    attrs[name] = value;
  }
  // 隐含属性：有值才存；最小尺寸与布局保留导入的空字符串。
  for (const name of supportAttributes(definition)) {
    const value = node.attrs[name];
    // 尺寸与布局用 null 表示清空；导入的空字符串仍是原始数据，不因一次保存被迁移。
    if (
      value === undefined ||
      value === null ||
      (value === "" &&
        ![...MINIMUM_DIMENSIONS, ...LAYOUT_ATTRIBUTES].some((field) => field === name))
    )
      continue;
    attrs[name] = value;
  }
  const known = new Set([...Object.keys(definition.attributes), ...supportAttributes(definition)]);
  for (const [name, value] of Object.entries(node.attrs[EXTRA_ATTRS] ?? {})) {
    if (!known.has(name)) attrs[name] = value;
  }

  const block: {
    id: string;
    type: string;
    name?: string;
    visibility?: NonNullable<Block["visibility"]>;
    needsReview?: boolean;
    v?: number;
    attrs?: Record<string, unknown>;
    children?: Block[];
    bindings?: NonNullable<Block["bindings"]>;
    ignoredHookedBlocks?: readonly string[];
  } = {
    id: isId(node.attrs.id) ? node.attrs.id : newId(),
    type: definition.name,
  };
  if (typeof node.attrs.v === "number") block.v = node.attrs.v;
  if (node.attrs[NEEDS_REVIEW_ATTR] === true) block.needsReview = true;
  if (typeof node.attrs[NAME_ATTR] === "string" && node.attrs[NAME_ATTR] !== "")
    block.name = node.attrs[NAME_ATTR];
  if (node.attrs[VISIBILITY_ATTR] !== null) block.visibility = node.attrs[VISIBILITY_ATTR];
  if (Object.keys(attrs).length > 0) block.attrs = attrs;
  if ((content.kind === "blocks" || content.kind === "textblocks") && !(definition.name === "core/navigation" && node.attrs.ref != null)) {
    const children: Block[] = [];
    node.forEach((child, _offset, index) => {
      if (model.kind === "gallery" && child.type.name === GALLERY_CAPTION) return;
      if (model.kind === "playlist" && child.type.name === PLAYLIST_CAPTION) return;
      if (
        content.kind === "textblocks" &&
        index === 0 &&
        (definition.name !== "core/quote" || hasQuoteLead(node))
      )
        return;
      children.push(nodeToBlock(codec, child));
    });
    if (children.length > 0) block.children = children;
  }
  // 属性绑定原样带回去（服务端 Block 的 bindings 也在最后）
  const bindings: unknown = node.attrs[BINDINGS_ATTR];
  if (bindings && typeof bindings === "object")
    block.bindings = bindings as NonNullable<Block["bindings"]>;
  const ignored = stringList(node.attrs[IGNORED_HOOKS_ATTR]);
  if (ignored) block.ignoredHookedBlocks = ignored;
  return block;
}

function firstParagraph(node: Node): Fragment {
  return node.childCount > 0 ? node.child(0).content : Fragment.empty;
}

/** 图片、图集和视频在插入与重开时用同一种可编辑的说明节点。 */
export function captionedNode(
  type: NodeType,
  attrs: Record<string, unknown> | null,
  caption: string,
): Node {
  if (type.name === nodeName("core/image") && attrs?.isDecorative === true)
    return type.create({
      ...attrs,
      ...(!(attrs[BINDINGS_ATTR] as Block["bindings"])?.alt ? { alt: "" } : {}),
      link: "",
    });
  const shell = type.create(attrs);
  return caption ? shell.copy(parseInline(type.schema, caption, shell)) : shell;
}

/** 一个节点 → 区块（插件编辑模块的 props 用；缺 id 的给临时 id）。 */
export function blockOf(codec: Codec, node: Node): Block {
  return nodeToBlock(codec, node);
}

/** 一串区块 → 节点（插样板、脱离同步样板用）；不认识的类型与树里一样进未知节点。 */
export function blocksToNodes(codec: Codec, blocks: readonly Block[]): Node[] {
  return blocks
    .map((block) => blockToNode(codec, block))
    .filter((node): node is Node => node !== null);
}

/** 表格数据 → 行 / 格节点（至少一行一格，readTableRows 已补齐）。 */
export function tableRows(
  codec: Codec,
  rows: readonly (TableRowData | readonly string[])[],
): Node[] {
  const row = codec.schema.nodes[TABLE_ROW]!;
  const cell = codec.schema.nodes[TABLE_CELL]!;
  const shell = cell.create();
  return rows.map((data) => {
    const { cells, alignments, spans } = Array.isArray(data)
      ? { cells: data as readonly string[], alignments: undefined, spans: undefined }
      : (data as TableRowData);
    return row.create(
      null,
      cells.map((html, index) =>
        cell.create(
          { align: tableCellAlignment(alignments?.[index]), ...spans?.[index] },
          parseInline(codec.schema, html, shell),
        ),
      ),
    );
  });
}

/** 表格节点 → rows 数据（`[{ cells: [richtext] }]`）。 */
export function rowsOf(codec: Codec, table: Node): TableRowData[] {
  const rows: TableRowData[] = [];
  table.forEach((row, _offset, index) => {
    const cells: string[] = [];
    const alignments: ReturnType<typeof tableCellAlignment>[] = [];
    const spans: ReturnType<typeof cellSpan>[] = [];
    row.forEach((cell) => {
      cells.push(serializeInline(codec.schema, cell.content));
      alignments.push(tableCellAlignment(cell.attrs.align));
      spans.push(
        cellSpan(cell.attrs, tableSectionRemaining(index, table.childCount, tableHeaderRows(table), table.attrs.footerRowCount)),
      );
    });
    rows.push({
      cells,
      ...(alignments.some(Boolean) ? { alignments } : {}),
      ...(spans.some(Boolean) ? { spans } : {}),
    });
  });
  return rows;
}

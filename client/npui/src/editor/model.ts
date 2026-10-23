// 最小区块编辑器的数据层：区块树 JSON ↔ 内部模型，纯逻辑、不碰 DOM（能单独测）。
// 存储格式见 src/NetPress.Sdk/Blocks/BlockTree.cs：{ "v": 1, "blocks": [ { id?, type, attrs?, children? } ] }。
// 编辑器只认六种核心区块（段落 / 标题 / 列表 / 引用 / 图片 / 分隔线）；其余一律当「未知区块」——
// core/code、core/html、core/columns / core/column / core/group，以及插件注册的任何类型——
// 原始 JSON 一字不改地存着（id、attrs、children 都不动），保存时原样写回去。
// 认识的区块也保留两样东西：id，以及 attrs 里编辑器不管的键（别的模块加的属性不会被编辑器吃掉）。

/** 区块树格式版本（与 BlockTree.CurrentVersion 一致）。 */
export const BLOCK_VERSION = 1;

/** 编辑器能编辑的六种区块。 */
export type KnownKind = "paragraph" | "heading" | "list" | "quote" | "image" | "separator";

/** 区块种类：六种能编辑的，加「未知」。 */
export type BlockKind = KnownKind | "unknown";

/** 每个区块都带的东西。 */
interface BlockCommon {
  /** 稳定 ID；没有就是 null（保存时不写这个键）。 */
  id: string | null;
  /** attrs 里编辑器不管的键，原样带回去。 */
  extra: Readonly<Record<string, unknown>>;
}

/** 段落：text 是受限的行内 HTML。 */
export interface ParagraphBlock extends BlockCommon {
  kind: "paragraph";
  text: string;
}

/** 标题：level 1–6（编辑器只给 2 / 3），text 是受限的行内 HTML。 */
export interface HeadingBlock extends BlockCommon {
  kind: "heading";
  level: number;
  text: string;
}

/** 列表：每项是受限的行内 HTML。 */
export interface ListBlock extends BlockCommon {
  kind: "list";
  ordered: boolean;
  items: string[];
}

/** 引用：text 是受限的行内 HTML，citation 是纯文本（空串表示没有）。 */
export interface QuoteBlock extends BlockCommon {
  kind: "quote";
  text: string;
  citation: string;
}

/** 图片：url / alt 必写，其它没有就是 null 或空串。 */
export interface ImageBlock extends BlockCommon {
  kind: "image";
  url: string;
  alt: string;
  width: number | null;
  height: number | null;
  caption: string;
  mediaId: number | null;
}

/** 分隔线：没有属性。 */
export interface SeparatorBlock extends BlockCommon {
  kind: "separator";
}

/** 编辑器不认识的区块：只留原始 JSON，显示用 type。 */
export interface UnknownBlock {
  kind: "unknown";
  id: string | null;
  type: string;
  /** 解析出来的原始区块对象，一字不改。 */
  raw: unknown;
}

/** 一个区块。 */
export type EditorBlock =
  | ParagraphBlock
  | HeadingBlock
  | ListBlock
  | QuoteBlock
  | ImageBlock
  | SeparatorBlock
  | UnknownBlock;

/** 一份正文。 */
export interface BlockDoc {
  /** 格式版本，原样带回去。 */
  version: number;
  blocks: EditorBlock[];
}

const TYPE_OF_KIND: Readonly<Record<KnownKind, string>> = {
  paragraph: "core/paragraph",
  heading: "core/heading",
  list: "core/list",
  quote: "core/quote",
  image: "core/image",
  separator: "core/separator",
};

const KIND_OF_TYPE: Readonly<Record<string, KnownKind>> = {
  "core/paragraph": "paragraph",
  "core/heading": "heading",
  "core/list": "list",
  "core/quote": "quote",
  "core/image": "image",
  "core/separator": "separator",
};

/** 各种区块自己管的 attrs 键（其余键进 extra）。 */
const MANAGED: Readonly<Record<KnownKind, readonly string[]>> = {
  paragraph: ["text"],
  heading: ["level", "text"],
  list: ["ordered", "items"],
  quote: ["text", "citation"],
  image: ["url", "alt", "width", "height", "caption", "mediaId"],
  separator: [],
};

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function asString(value: unknown, fallback = ""): string {
  return typeof value === "string" ? value : fallback;
}

function asNumber(value: unknown): number | null {
  return typeof value === "number" && Number.isFinite(value) ? value : null;
}

function clamp(value: number, min: number, max: number): number {
  return Math.min(max, Math.max(min, Math.round(value)));
}

function extraOf(attrs: Record<string, unknown>, managed: readonly string[]): Record<string, unknown> {
  const out: Record<string, unknown> = {};
  for (const [key, value] of Object.entries(attrs)) {
    if (!managed.includes(key)) {
      out[key] = value;
    }
  }

  return out;
}

function readBlock(raw: unknown): EditorBlock {
  if (!isRecord(raw) || typeof raw["type"] !== "string") {
    return { kind: "unknown", id: null, type: "", raw };
  }

  const type = raw["type"];
  const id = typeof raw["id"] === "string" ? raw["id"] : null;
  const kind = KIND_OF_TYPE[type];
  const hasChildren = Array.isArray(raw["children"]) && raw["children"].length > 0;
  if (kind === undefined || hasChildren) {
    // 不认识的类型，或核心区块却带着子区块（别的编辑器塞的）：别动它
    return { kind: "unknown", id, type, raw };
  }

  const attrs = isRecord(raw["attrs"]) ? raw["attrs"] : {};
  const common: BlockCommon = { id, extra: extraOf(attrs, MANAGED[kind]) };
  switch (kind) {
    case "paragraph":
      return { ...common, kind, text: asString(attrs["text"]) };
    case "heading":
      return { ...common, kind, level: clamp(asNumber(attrs["level"]) ?? 2, 1, 6), text: asString(attrs["text"]) };
    case "list":
      return {
        ...common,
        kind,
        ordered: attrs["ordered"] === true,
        items: Array.isArray(attrs["items"]) ? attrs["items"].filter((item): item is string => typeof item === "string") : [],
      };
    case "quote":
      return { ...common, kind, text: asString(attrs["text"]), citation: asString(attrs["citation"]) };
    case "image":
      return {
        ...common,
        kind,
        url: asString(attrs["url"]),
        alt: asString(attrs["alt"]),
        width: asNumber(attrs["width"]),
        height: asNumber(attrs["height"]),
        caption: asString(attrs["caption"]),
        mediaId: asNumber(attrs["mediaId"]),
      };
    case "separator":
      return { ...common, kind };
  }
}

/** 解析存储用的 JSON。坏 JSON、空串、结构不对都给一份空正文（不抛）。 */
export function parse(json: string | null | undefined): BlockDoc {
  const doc: BlockDoc = { version: BLOCK_VERSION, blocks: [] };
  if (json === null || json === undefined || json.trim().length === 0) {
    return doc;
  }

  let parsed: unknown;
  try {
    parsed = JSON.parse(json);
  } catch {
    // 存的不是合法 JSON：当作空正文（原文会被下一次保存覆盖）
    return doc;
  }

  if (!isRecord(parsed)) {
    return doc;
  }

  const version = asNumber(parsed["v"]);
  if (version !== null) {
    doc.version = version;
  }

  const blocks = parsed["blocks"];
  if (Array.isArray(blocks)) {
    for (const raw of blocks) {
      doc.blocks.push(readBlock(raw));
    }
  }

  return doc;
}

function managedAttrs(block: Exclude<EditorBlock, UnknownBlock>): Record<string, unknown> {
  switch (block.kind) {
    case "paragraph":
      return { text: block.text };
    case "heading":
      return { level: block.level, text: block.text };
    case "list":
      return { ordered: block.ordered, items: [...block.items] };
    case "quote":
      return block.citation.length > 0 ? { text: block.text, citation: block.citation } : { text: block.text };
    case "image": {
      const attrs: Record<string, unknown> = { url: block.url, alt: block.alt };
      if (block.width !== null) {
        attrs["width"] = block.width;
      }

      if (block.height !== null) {
        attrs["height"] = block.height;
      }

      if (block.caption.length > 0) {
        attrs["caption"] = block.caption;
      }

      if (block.mediaId !== null) {
        attrs["mediaId"] = block.mediaId;
      }

      return attrs;
    }
    case "separator":
      return {};
  }
}

function writeBlock(block: EditorBlock): unknown {
  if (block.kind === "unknown") {
    return block.raw;
  }

  const out: Record<string, unknown> = {};
  if (block.id !== null) {
    out["id"] = block.id;
  }

  out["type"] = TYPE_OF_KIND[block.kind];
  const attrs = { ...managedAttrs(block), ...block.extra };
  if (Object.keys(attrs).length > 0) {
    out["attrs"] = attrs;
  }

  return out;
}

/** 序列化成存储用的 JSON。 */
export function serialize(doc: BlockDoc): string {
  return JSON.stringify({ v: doc.version, blocks: doc.blocks.map(writeBlock) });
}

/** 新建一个空区块。 */
export function createBlock(kind: KnownKind): EditorBlock {
  const common: BlockCommon = { id: null, extra: {} };
  switch (kind) {
    case "paragraph":
      return { ...common, kind, text: "" };
    case "heading":
      return { ...common, kind, level: 2, text: "" };
    case "list":
      return { ...common, kind, ordered: false, items: [""] };
    case "quote":
      return { ...common, kind, text: "", citation: "" };
    case "image":
      return { ...common, kind, url: "", alt: "", width: null, height: null, caption: "", mediaId: null };
    case "separator":
      return { ...common, kind };
  }
}

const ENTITIES: Readonly<Record<string, string>> = {
  amp: "&",
  lt: "<",
  gt: ">",
  quot: '"',
  apos: "'",
  nbsp: " ",
};

function decodeEntities(text: string): string {
  return text.replace(/&(#x[0-9a-f]+|#[0-9]+|[a-z]+);/gi, (whole, name: string) => {
    const lower = name.toLowerCase();
    if (lower.startsWith("#")) {
      const code = lower.startsWith("#x") ? Number.parseInt(lower.slice(2), 16) : Number.parseInt(lower.slice(1), 10);
      try {
        return Number.isFinite(code) ? String.fromCodePoint(code) : whole;
      } catch {
        // 不是合法码位：原样留着
        return whole;
      }
    }

    return ENTITIES[lower] ?? whole;
  });
}

/** 行内 HTML → 纯文本：标签去掉、实体还原、br 当空格、连续空白并成一个。 */
export function stripInline(html: string): string {
  return decodeEntities(
    html
      .replace(/<br\s*\/?>/gi, " ")
      .replace(/<[^>]*>/g, ""),
  )
    .replace(/\s+/g, " ")
    .trim();
}

/** 把一份正文压成纯文本（给「纯文本模式」用）。 */
export function docToText(doc: BlockDoc): string {
  const lines: string[] = [];
  for (const block of doc.blocks) {
    switch (block.kind) {
      case "paragraph":
      case "heading":
      case "quote":
        lines.push(stripInline(block.text));
        break;
      case "list":
        for (const item of block.items) {
          lines.push(`- ${stripInline(item)}`);
        }

        break;
      case "image":
        lines.push(stripInline(block.alt));
        break;
      case "separator":
        lines.push("");
        break;
      case "unknown":
        // 不认识的区块没有纯文本形态：跳过（切回区块模式时它还在）
        break;
    }
  }

  return lines.join("\n").trim();
}

/** 把区块树 JSON 压成纯文本（给「纯文本模式」用）。 */
export function toText(json: string): string {
  return docToText(parse(json));
}

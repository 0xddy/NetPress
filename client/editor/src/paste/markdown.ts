/**
 * 纯文本粘贴的 Markdown 识别与转换。剪贴板里没有 text/html 时（终端、代码编辑器、聊天窗口复制出来的文字）
 * 按 Markdown 解析成存储格式的区块树，再由 `treeToDoc` 变成文档。
 * 只认常用写法：标题、列表（含嵌套）、引用、围栏代码、分隔线、独占一行的图片，其余都是段落。
 */
import type { Block } from "@netpress/editor-sdk";
import { newId } from "../serialize/ids";

/** 可变的区块（构造时用，返回时就是只读的 Block）。 */
interface Draft {
  id: string;
  type: string;
  attrs?: Record<string, unknown>;
  children?: Draft[];
}

const HEADING = /^ {0,3}(#{1,6})\s+(.*)$/;
const FENCE = /^ {0,3}(`{3,}|~{3,})\s*([^\s`]*)/;
const SEPARATOR = /^ {0,3}(?:-{3,}|\*{3,}|_{3,})\s*$/;
const QUOTE = /^ {0,3}>\s?(.*)$/;
const BULLET = /^(\s*)([-*+])\s+(.*)$/;
const ORDERED = /^(\s*)(\d{1,9})[.)]\s+(.*)$/;
const IMAGE = /^\s*!\[([^\]]*)\]\(([^)\s]+)\)\s*$/;

/** 看起来像 Markdown：有一行是块级写法，或者文字里有行内写法。 */
export function looksLikeMarkdown(text: string): boolean {
  if (text === "") return false;
  for (const line of text.split(/\r?\n/)) {
    if (HEADING.test(line)) return true;
    if (SEPARATOR.test(line)) return true;
    if (QUOTE.test(line)) return true;
    if (FENCE.test(line)) return true;
    if (listItem(line)) return true;
  }
  return /\*\*[^*\n]+\*\*/.test(text) || /\[[^\]\n]+\]\([^)\s]+\)/.test(text);
}

/** Markdown 文本 → 存储格式的区块。 */
export function markdownToBlocks(text: string): Block[] {
  const lines = text.replace(/\r\n?/g, "\n").split("\n");
  const blocks: Draft[] = [];
  let index = 0;
  while (index < lines.length) {
    const line = lines[index]!;
    if (line.trim() === "") {
      index++;
      continue;
    }

    const fence = FENCE.exec(line);
    if (fence) {
      index = readCode(lines, index, fence[1]!, fence[2] ?? "", blocks);
      continue;
    }

    const heading = HEADING.exec(line);
    if (heading) {
      blocks.push({
        id: newId(),
        type: "core/heading",
        attrs: {
          text: inlineToHtml(heading[2]!.replace(/\s+#+\s*$/, "").trim()),
          level: heading[1]!.length,
        },
      });
      index++;
      continue;
    }

    // 分隔线要先于项目符号判断（`---` 既像分隔线又像 `-` 开头的列表）
    if (SEPARATOR.test(line)) {
      blocks.push({ id: newId(), type: "core/separator" });
      index++;
      continue;
    }

    const image = IMAGE.exec(line);
    if (image) {
      const attrs: Record<string, unknown> = { src: image[2]! };
      if (image[1] !== "") attrs.alt = image[1]!;
      blocks.push({ id: newId(), type: "core/image", attrs });
      index++;
      continue;
    }

    if (QUOTE.test(line)) {
      index = readQuote(lines, index, blocks);
      continue;
    }

    if (listItem(line)) {
      index = readList(lines, index, blocks);
      continue;
    }

    index = readParagraph(lines, index, blocks);
  }
  return blocks;
}

/** 围栏代码：原样的行，HTML 转义后放进 text。 */
function readCode(
  lines: readonly string[],
  start: number,
  fence: string,
  language: string,
  blocks: Draft[],
): number {
  const close = new RegExp(`^ {0,3}${fence[0] === "`" ? "`" : "~"}{${fence.length},}\\s*$`);
  const body: string[] = [];
  let index = start + 1;
  while (index < lines.length && !close.test(lines[index]!)) {
    body.push(lines[index]!);
    index++;
  }
  const attrs: Record<string, unknown> = { text: body.join("\n") };
  if (language !== "") attrs.language = language.toLowerCase();
  blocks.push({ id: newId(), type: "core/code", attrs });
  return index < lines.length ? index + 1 : index;
}

/** 连着的 `>` 行合成一个引用。 */
function readQuote(lines: readonly string[], start: number, blocks: Draft[]): number {
  const parts: string[] = [];
  let index = start;
  while (index < lines.length) {
    const match = QUOTE.exec(lines[index]!);
    if (!match) break;
    const body = match[1]!.trim();
    if (body !== "") parts.push(body);
    index++;
  }
  blocks.push({
    id: newId(),
    type: "core/quote",
    attrs: { text: inlineToHtml(parts.join(" ")) },
  });
  return index;
}

interface Item {
  readonly indent: number;
  readonly ordered: boolean;
  readonly start: number;
  readonly text: string;
}

/** 一行列表项（缩进里的 tab 当两个空格）。 */
function listItem(line: string): Item | null {
  const ordered = ORDERED.exec(line);
  if (ordered)
    return {
      indent: indentOf(ordered[1]!),
      ordered: true,
      start: Number(ordered[2]!),
      text: ordered[3]!,
    };
  const bullet = BULLET.exec(line);
  if (bullet && bullet[3]!.trim() !== "")
    return { indent: indentOf(bullet[1]!), ordered: false, start: 1, text: bullet[3]! };
  return null;
}

function indentOf(prefix: string): number {
  return prefix.replace(/\t/g, "  ").length;
}

function newList(item: Item): Draft {
  const attrs: Record<string, unknown> = {};
  if (item.ordered) {
    attrs.ordered = true;
    if (item.start !== 1) attrs.start = item.start;
  }
  // 键的顺序与 docToTree 的输出一致（id、type、attrs、children），往返后字节相同
  const list: Draft = { id: newId(), type: "core/list" };
  if (Object.keys(attrs).length > 0) list.attrs = attrs;
  list.children = [];
  return list;
}

interface Level {
  readonly indent: number;
  readonly ordered: boolean;
  readonly items: Draft[];
}

/** 列表：缩进两格以上算嵌套，嵌套列表放在上一个列表项的 children 里。 */
function readList(lines: readonly string[], start: number, blocks: Draft[]): number {
  const first = listItem(lines[start]!)!;
  const root = newList(first);
  blocks.push(root);
  const stack: Level[] = [{ indent: first.indent, ordered: first.ordered, items: root.children! }];
  let index = start;
  while (index < lines.length) {
    const line = lines[index]!;
    if (line.trim() === "") {
      // 松散列表：空行之后还是列表项就接着算同一个列表
      const next = index + 1 < lines.length ? listItem(lines[index + 1]!) : null;
      if (!next || next.indent < stack[0]!.indent) break;
      index++;
      continue;
    }
    const item = listItem(line);
    if (!item) break;
    while (stack.length > 1 && item.indent < stack[stack.length - 1]!.indent) stack.pop();
    let level = stack[stack.length - 1]!;
    if (item.indent >= level.indent + 2) {
      const host = level.items[level.items.length - 1];
      if (host) {
        const nested = newList(item);
        (host.children ??= []).push(nested);
        level = { indent: item.indent, ordered: item.ordered, items: nested.children! };
        stack.push(level);
      }
    } else if (item.ordered !== level.ordered) {
      // 同一层换了有序 / 无序：根层交给主循环另起一个列表，嵌套层在同一个父项里另起
      if (stack.length === 1) break;
      stack.pop();
      const parent = stack[stack.length - 1]!;
      const host = parent.items[parent.items.length - 1]!;
      const nested = newList(item);
      (host.children ??= []).push(nested);
      level = { indent: item.indent, ordered: item.ordered, items: nested.children! };
      stack.push(level);
    }
    level.items.push({
      id: newId(),
      type: "core/list-item",
      attrs: { text: inlineToHtml(item.text.trim()) },
    });
    index++;
  }
  return index;
}

/** 段落：连着的非空行用空格接起来，空行开新段。 */
function readParagraph(lines: readonly string[], start: number, blocks: Draft[]): number {
  const parts: string[] = [];
  let index = start;
  while (index < lines.length) {
    const line = lines[index]!;
    if (line.trim() === "") break;
    if (index > start && startsBlock(line)) break;
    parts.push(line.trim());
    index++;
  }
  blocks.push({
    id: newId(),
    type: "core/paragraph",
    attrs: { text: inlineToHtml(parts.join(" ")) },
  });
  return index;
}

/** 这一行另起一个块。 */
function startsBlock(line: string): boolean {
  return (
    HEADING.test(line) ||
    FENCE.test(line) ||
    SEPARATOR.test(line) ||
    QUOTE.test(line) ||
    IMAGE.test(line) ||
    listItem(line) !== null
  );
}

/** 按空行分段。列表粘贴整块并保留软换行，画布里的单段交给默认行内粘贴。 */
export function textToParagraphs(text: string, wholeBlocks = false): Block[] {
  const parts = text
    .replace(/\r\n?/g, "\n")
    .split(/\n{2,}/)
    .map((part) => part.trim())
    .filter((part) => part !== "");
  if (parts.length < 2 && !wholeBlocks) return [];
  return parts.map((part) => ({
    id: newId(),
    type: "core/paragraph",
    attrs: { text: wholeBlocks ? escapeHtml(part).replace(/\n/g, "<br>") : escapeHtml(part.replace(/\s*\n\s*/g, " ")) },
  }));
}

function escapeHtml(text: string): string {
  return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
}

/** 占位符的分隔符：正常文字里不会有。 */
const MARK = "\u0000";

/**
 * 行内 Markdown → 受限 HTML。先转义，再把代码与链接抽成占位符（里面的星号、下划线不再当标记），
 * 剩下的做强调，最后倒序还原（链接里可能嵌着代码的占位符）。
 */
function inlineToHtml(source: string): string {
  if (source === "") return "";
  const parts: string[] = [];
  const keep = (html: string): string => {
    parts.push(html);
    return `${MARK}${parts.length - 1}${MARK}`;
  };
  let text = escapeHtml(source);
  text = text.replace(/`([^`\n]+)`/g, (_all, code: string) => keep(`<code>${code}</code>`));
  text = text.replace(
    /\[([^\]\n]*)\]\(([^)\s]*)\)/g,
    (all: string, label: string, href: string) => {
      const url = safeUrl(href);
      if (url === null || label.trim() === "") return all;
      return keep(`<a href="${url.replace(/"/g, "&quot;")}">${emphasis(label)}</a>`);
    },
  );
  text = emphasis(text);
  for (let index = parts.length - 1; index >= 0; index--)
    text = text.split(`${MARK}${index}${MARK}`).join(parts[index]!);
  return text;
}

function emphasis(text: string): string {
  return (
    text
      .replace(/~~(?=\S)([\s\S]*?\S)~~/g, "<s>$1</s>")
      .replace(/\*\*\*(?=\S)([^*\n]*?\S)\*\*\*/g, "<strong><em>$1</em></strong>")
      .replace(/\*\*(?=\S)([\s\S]*?\S)\*\*/g, "<strong>$1</strong>")
      .replace(/__(?=\S)([\s\S]*?\S)__/g, "<strong>$1</strong>")
      .replace(/\*(?=\S)([^*\n]*?\S)\*/g, "<em>$1</em>")
      // `_` 夹在单词中间（snake_case）不算强调
      .replace(/(?<![\p{L}\p{N}_])_(?=\S)([^_\n]*?\S)_(?![\p{L}\p{N}])/gu, "<em>$1</em>")
  );
}

/** 只认 http(s) / mailto 与相对地址（已经是转义过的字符串）。 */
function safeUrl(href: string): string | null {
  const url = href.trim();
  if (url === "") return null;
  const scheme = /^([a-zA-Z][a-zA-Z0-9+.-]*):/.exec(url);
  if (!scheme) return url;
  const name = scheme[1]!.toLowerCase();
  return name === "http" || name === "https" || name === "mailto" ? url : null;
}

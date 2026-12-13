// 经典 HTML 与可视化文档之间的转换，以及字数统计。
// - 进可视化：先 autop（同服务端 FreeformBlock.Autop：块级元素之外空行隔开的文字成段，段内单换行成 <br>），<!--more--> 换成占位，再按 schema 解析。
// - 回代码：同 WordPress 的 removep——没带属性的段落去掉 <p>，段与段之间空一行，段内 <br> 变换行；别的块原样，列表一项一行。

import {
  DOMParser as PmDOMParser,
  DOMSerializer,
  type Fragment,
  type Node as PmNode,
} from "prosemirror-model";
import { RAW_TAGS, schema } from "./schema";
import {
  formatShortcodeAtom,
  formatShortcodeContainer,
  preprocessShortcodes,
  stripShortcodesForWordCount,
  type ClassicShortcodeKind,
} from "./shortcodes";

const BLOCK_TAGS = new Set(
  "p h1 h2 h3 h4 h5 h6 ul ol li blockquote pre figure figcaption table thead tbody tfoot tr td th caption div hr dl dt dd details summary section article aside header footer nav address iframe video audio form fieldset legend style script noscript np-sc-atom np-sc-container".split(
    " ",
  ),
);
const VOID_TAGS = new Set(["hr", "br", "img", "input", "source", "track", "wbr", "col", "embed"]);
const TOKEN =
  /(<!--[\s\S]*?-->)|<(\/)?([a-zA-Z][a-zA-Z0-9-]*)(?![a-zA-Z0-9-])(?:"[^"]*"|'[^']*'|[^>])*>/g;

/** 自动分段（与服务端一致）。 */
export function autop(html: string): string {
  const text = html.replace(/\r\n?/g, "\n");
  let out = "";
  let inline = "";
  let position = 0;
  const flush = (): void => {
    for (const chunk of inline.split(/\n\s*\n/)) {
      const trimmed = chunk.trim();
      if (trimmed.length > 0) {
        out += `<p>${trimmed.replace(/\n/g, "<br>\n")}</p>\n`;
      }
    }

    inline = "";
  };

  while (position < text.length) {
    TOKEN.lastIndex = position;
    const match = TOKEN.exec(text);
    if (match === null) {
      inline += text.slice(position);
      break;
    }

    inline += text.slice(position, match.index);
    const end = match.index + match[0].length;
    if (match[1] !== undefined) {
      if (/^<!--\s*more\s*-->$/i.test(match[0])) {
        inline += match[0];
      } else {
        flush();
        out += match[0] + "\n";
      }
      position = end;
      continue;
    }

    const name = (match[3] ?? "").toLowerCase();
    if (match[2] !== undefined || !BLOCK_TAGS.has(name)) {
      inline += match[0];
      position = end;
      continue;
    }

    flush();
    const close = VOID_TAGS.has(name) || match[0].endsWith("/>") ? end : closeOf(text, name, end);
    out += text.slice(match.index, close) + "\n";
    position = close;
  }

  flush();
  return out;
}

function closeOf(text: string, name: string, from: number): number {
  let depth = 1;
  const token = new RegExp(TOKEN.source, "g");
  token.lastIndex = from;
  for (;;) {
    const match = token.exec(text);
    if (match === null) {
      return text.length;
    }

    if (match[1] !== undefined || (match[3] ?? "").toLowerCase() !== name) {
      continue;
    }

    depth += match[2] !== undefined ? -1 : match[0].endsWith("/>") ? 0 : 1;
    if (depth === 0) {
      return match.index + match[0].length;
    }
  }
}

/** 经典 HTML → 可视化文档。 */
export function parseHtml(
  html: string,
  shortcodes?: ReadonlyMap<string, ClassicShortcodeKind>,
): PmNode {
  const source =
    shortcodes && shortcodes.size > 0 && html.includes("[")
      ? preprocessShortcodes(html, shortcodes, autop)
      : html;
  const prepared = autop(source);
  const dom = new window.DOMParser().parseFromString(
    `<!doctype html><body>${prepared}</body>`,
    "text/html",
  );
  // 仅替换真实的 HTML 注释；原样保留的表格等块仍由 raw 节点负责。
  const comments = dom.createTreeWalker(dom.body, NodeFilter.SHOW_COMMENT);
  const markers: Node[] = [];
  while (comments.nextNode()) {
    const node = comments.currentNode;
    if (
      /^\s*more\s*$/i.test(node.nodeValue ?? "") &&
      !node.parentElement?.closest(RAW_TAGS.join(","))
    )
      markers.push(node);
  }
  for (const marker of markers) {
    const span = dom.createElement("span");
    span.setAttribute("data-np-more", "");
    marker.parentNode?.replaceChild(span, marker);
  }
  return PmDOMParser.fromSchema(schema).parse(dom.body);
}

/** 区块模态使用保守解析：模型不能往返的整段作为原始节点保留。 */
export function parsePreservedHtml(html: string): PmNode {
  const dom = document.createElement("template");
  dom.innerHTML = autop(html);
  const allowed: Record<string, readonly string[]> = {
    P: ["class"],
    H1: ["class"],
    H2: ["class"],
    H3: ["class"],
    H4: ["class"],
    H5: ["class"],
    H6: ["class"],
    BLOCKQUOTE: [],
    PRE: [],
    UL: [],
    OL: ["start"],
    LI: [],
    HR: [],
    BR: [],
    STRONG: [],
    EM: [],
    DEL: [],
    INS: [],
    U: [],
    CODE: [],
    SUB: [],
    SUP: [],
    A: ["href", "target", "title"],
    IMG: ["src", "alt", "title", "width", "height", "class"],
    SPAN: ["class", "lang", "dir", "title"],
  };
  const supported = (node: globalThis.Node): boolean => {
    if (node.nodeType === Node.TEXT_NODE) return true;
    if (!(node instanceof HTMLElement)) return false;
    const attrs = allowed[node.tagName];
    if (!attrs || [...node.attributes].some((attr) => !attrs.includes(attr.name))) return false;
    if (
      node.hasAttribute("class") &&
      node.tagName !== "IMG" &&
      ![...node.classList].every((name) =>
        (node.tagName === "SPAN"
          ? /^has-[a-z0-9-]+-color$/
          : /^has-text-align-(left|center|right)$|^has-classic-indent-[1-8]$/
        ).test(name),
      )
    )
      return false;
    if (node.tagName === "SPAN" && node.attributes.length === 0) return false;
    for (const key of ["href", "src"]) {
      const value = node.getAttribute(key);
      if (value !== null && !/^(https?:\/\/|mailto:|tel:|\/|#|\.\.?\/)/i.test(value)) return false;
    }
    return [...node.childNodes].every(supported);
  };
  const blocks: PmNode[] = [];
  for (const node of [...dom.content.childNodes]) {
    if (node.nodeType === Node.TEXT_NODE && !node.textContent?.trim()) continue;
    if (!supported(node)) {
      const raw = node instanceof Element ? node.outerHTML : `<!--${node.nodeValue ?? ""}-->`;
      blocks.push(schema.nodes["raw"]!.create({ html: raw }));
    } else {
      const holder = document.createElement("div");
      holder.append(node.cloneNode(true));
      PmDOMParser.fromSchema(schema)
        .parse(holder)
        .forEach((block) => blocks.push(block));
    }
  }
  return schema.nodes["doc"]!.create(
    null,
    blocks.length ? blocks : schema.nodes["paragraph"]!.create(),
  );
}

/** 可视化文档 → 经典 HTML（removep 形态）。 */
export function serializeHtml(doc: PmNode, preserveParagraphs = false): string {
  return serializeFragment(doc.content, preserveParagraphs);
}

/** 序列化任意 ProseMirror Fragment 为经典 HTML（支持容器块与原子卡片递归）。 */
export function serializeFragment(fragment: Fragment, preserveParagraphs = false): string {
  const raws: string[] = [];
  const shortcodes: string[] = [];
  const base = DOMSerializer.fromSchema(schema);
  const serializer = new DOMSerializer(
    {
      ...base.nodes,
      raw: (node) => {
        raws.push(String(node.attrs["html"]));
        return ["np-raw", { "data-i": String(raws.length - 1) }];
      },
      more: () => ["np-more"],
      shortcode_atom: (node) => {
        const text = formatShortcodeAtom(
          String(node.attrs["tag"] ?? ""),
          (node.attrs["attrs"] as Record<string, string>) ?? {},
          (node.attrs["args"] as string[]) ?? [],
          String(node.attrs["raw"] ?? ""),
          Boolean(node.attrs["paired"]),
          Boolean(node.attrs["selfClosing"]),
        );
        shortcodes.push(text);
        return ["np-sc-out", { "data-i": String(shortcodes.length - 1) }];
      },
      shortcode_container: (node) => {
        const inner = serializeFragment(node.content, preserveParagraphs);
        const compact = isCompactContainerContent(node);
        const text = formatShortcodeContainer(
          String(node.attrs["tag"] ?? ""),
          (node.attrs["attrs"] as Record<string, string>) ?? {},
          (node.attrs["args"] as string[]) ?? [],
          String(node.attrs["openRaw"] ?? ""),
          inner,
          compact,
        );
        shortcodes.push(text);
        return ["np-sc-out", { "data-i": String(shortcodes.length - 1) }];
      },
    },
    base.marks,
  );

  const holder = document.createElement("div");
  holder.append(serializer.serializeFragment(fragment));
  // 列表项只有一段时不要 <p>（同 TinyMCE 的输出）
  for (const li of Array.from(holder.querySelectorAll("li"))) {
    const only = li.firstElementChild;
    if (only?.tagName === "P" && only.attributes.length === 0 && only.nextSibling === null) {
      only.replaceWith(...Array.from(only.childNodes));
    }
  }
  const parts: string[] = [];
  for (const child of Array.from(holder.childNodes)) {
    if (!(child instanceof HTMLElement)) {
      continue;
    }

    if (!preserveParagraphs && child.tagName === "P" && child.attributes.length === 0) {
      const inner = child.innerHTML.replace(/<br\s*\/?>/gi, "\n");
      if (inner.trim().length > 0) {
        parts.push(inner);
      }

      continue;
    }

    parts.push(pretty(child.outerHTML));
  }

  return parts
    .join(preserveParagraphs ? "\n" : "\n\n")
    .replace(/<np-more><\/np-more>/g, "<!--more-->")
    .replace(/<np-raw data-i="(\d+)"><\/np-raw>/g, (_, i: string) => raws[Number(i)] ?? "")
    .replace(/<np-sc-out data-i="(\d+)"><\/np-sc-out>/g, (_, i: string) => shortcodes[Number(i)] ?? "");
}

function isCompactContainerContent(node: PmNode): boolean {
  if (node.childCount !== 1) {
    return false;
  }

  const only = node.firstChild!;
  if (
    only.type !== schema.nodes["paragraph"] ||
    only.attrs["align"] ||
    only.attrs["indent"]
  ) {
    return false;
  }

  const hardBreak = schema.nodes["hard_break"];
  let hasBreak = false;
  only.forEach((child) => {
    if (child.type === hardBreak || (child.isText && child.text?.includes("\n"))) {
      hasBreak = true;
    }
  });
  return !hasBreak;
}

/** 列表、引用里每一项 / 每一段换一行，代码视图里好读一些。 */
function pretty(html: string): string {
  return html
    .replace(/<(ul|ol)([^>]*)><li>/g, "<$1$2>\n<li>")
    .replace(/<\/li><li>/g, "</li>\n<li>")
    .replace(/<\/li><\/(ul|ol)>/g, "</li>\n</$1>")
    .replace(/<blockquote><p>/g, "<blockquote>\n<p>")
    .replace(/<\/p><p>/g, "</p>\n<p>")
    .replace(/<\/p><\/blockquote>/g, "</p>\n</blockquote>");
}

/** 字数（WordPress 中文版的「字数统计」：去掉已知简码标签、HTML 标签与空白后的字符数）。 */
export function countWords(html: string, knownTags?: ReadonlySet<string>): number {
  const source =
    knownTags && knownTags.size > 0 && html.includes("[")
      ? stripShortcodesForWordCount(html, knownTags)
      : html;
  const text = source
    .replace(/<!--[\s\S]*?-->/g, "")
    .replace(/<[^>]*>/g, " ")
    .replace(/&nbsp;|&#160;/g, " ")
    .replace(/&[a-z]+;|&#\d+;/gi, "x");
  return text.replace(/\s+/g, "").length;
}

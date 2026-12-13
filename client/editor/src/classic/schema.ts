// 经典编辑器（照 WordPress 的 TinyMCE）可视化视图的文档模型：经典 HTML 能表达的那些块与行内格式。
// 段落 / 标题的对齐存成 class（has-text-align-*，与区块渲染一致；服务端清洗不放行 style）。
// 认不出的块级元素（表格、div、iframe…）整段收进 raw 节点，原样保留、不可编辑，保证切到可视化再切回来不丢东西。
// <!--more--> 是一个 more 节点。

import { __ } from "@netpress/editor-sdk";
import { Schema, type DOMOutputSpec, type Node as PmNode, type Mark } from "prosemirror-model";
import { classicPreview } from "./preview";
import {
  normalizeShortcodeAttrs,
  sanitizeVerifiedAtomRaw,
  sanitizeVerifiedContainerOpenRaw,
} from "./shortcodes";

type Align = "left" | "center" | "right" | null;

function alignOf(dom: HTMLElement): Align {
  const style = dom.style?.textAlign;
  for (const value of ["left", "center", "right"] as const) {
    if (dom.classList.contains(`has-text-align-${value}`) || style === value) {
      return value;
    }
  }

  return null;
}

/** 经典缩进每级 40px，前台 StyleCss.Presets 对同一组类提供样式。 */
export const classicIndentMax = 8;

function blockAttrs(dom: HTMLElement) {
  const saved = [...dom.classList].find((name) => /^has-classic-indent-[1-8]$/.test(name));
  const legacy = /^(\d+)px$/.exec(dom.style.paddingInlineStart || dom.style.paddingLeft);
  const indent = saved ? Number(saved.slice(-1)) : Math.round(Number(legacy?.[1] ?? 0) / 40);
  return { align: alignOf(dom), indent: Math.min(indent, classicIndentMax) };
}

function blockClasses(node: PmNode): Record<string, string> {
  const classes = [];
  const align = node.attrs["align"];
  if (align === "center" || align === "right") classes.push(`has-text-align-${align}`);
  if (node.attrs["indent"]) classes.push(`has-classic-indent-${node.attrs["indent"]}`);
  return classes.length ? { class: classes.join(" ") } : {};
}

/** 收进 raw 节点的块级元素（除了 schema 自己认识的那些）。 */
export const RAW_TAGS = [
  "table",
  "div",
  "figure",
  "iframe",
  "video",
  "audio",
  "dl",
  "details",
  "section",
  "article",
  "aside",
  "header",
  "footer",
  "nav",
  "address",
  "form",
  "object",
  "embed",
];

function readJsonRecord(raw: string | null): Record<string, string> {
  if (!raw) return {};
  try {
    const parsed = JSON.parse(raw) as unknown;
    if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) return {};
    const out: Record<string, string> = {};
    for (const [k, v] of Object.entries(parsed)) {
      if (v !== null && v !== undefined) out[k.toLowerCase()] = String(v);
    }
    return out;
  } catch {
    return {};
  }
}

function readJsonList(raw: string | null): string[] {
  if (!raw) return [];
  try {
    const parsed = JSON.parse(raw) as unknown;
    return Array.isArray(parsed) ? parsed.map((item) => String(item ?? "")) : [];
  } catch {
    return [];
  }
}

function formatShortcodeFallback(tag: string, attrs: Record<string, string>, args: string[]): string {
  const parts = [`[${tag}]`];
  for (const arg of args) {
    if (arg) parts.push(arg);
  }
  for (const [k, v] of Object.entries(attrs)) {
    parts.push(`${k}=${v}`);
  }
  return parts.join(" ");
}

export const schema = new Schema({
  nodes: {
    doc: { content: "block+" },
    paragraph: {
      group: "block flow_block container_block",
      content: "inline*",
      attrs: { align: { default: null }, indent: { default: 0 } },
      parseDOM: [{ tag: "p", getAttrs: blockAttrs }],
      toDOM: (node): DOMOutputSpec => ["p", blockClasses(node), 0],
    },
    heading: {
      group: "block flow_block container_block",
      content: "inline*",
      defining: true,
      attrs: { level: { default: 2 }, align: { default: null }, indent: { default: 0 } },
      parseDOM: [1, 2, 3, 4, 5, 6].map((level) => ({
        tag: `h${level}`,
        getAttrs: (dom: HTMLElement) => ({ level, ...blockAttrs(dom) }),
      })),
      toDOM: (node): DOMOutputSpec => [`h${node.attrs["level"]}`, blockClasses(node), 0],
    },
    blockquote: {
      group: "block flow_block container_block",
      content: "flow_block+",
      defining: true,
      parseDOM: [{ tag: "blockquote" }],
      toDOM: (): DOMOutputSpec => ["blockquote", 0],
    },
    code_block: {
      group: "block flow_block container_block",
      content: "text*",
      marks: "",
      code: true,
      defining: true,
      parseDOM: [{ tag: "pre", preserveWhitespace: "full" }],
      toDOM: (): DOMOutputSpec => ["pre", 0],
    },
    bullet_list: {
      group: "block flow_block container_block",
      content: "list_item+",
      parseDOM: [{ tag: "ul" }],
      toDOM: (): DOMOutputSpec => ["ul", 0],
    },
    ordered_list: {
      group: "block flow_block container_block",
      content: "list_item+",
      attrs: { start: { default: 1 } },
      parseDOM: [
        {
          tag: "ol",
          getAttrs: (dom) => ({
            start: (dom as HTMLElement).hasAttribute("start")
              ? Number((dom as HTMLElement).getAttribute("start")) || 1
              : 1,
          }),
        },
      ],
      toDOM: (node): DOMOutputSpec => [
        "ol",
        node.attrs["start"] === 1 ? {} : { start: String(node.attrs["start"]) },
        0,
      ],
    },
    list_item: {
      content: "paragraph flow_block*",
      defining: true,
      parseDOM: [{ tag: "li" }],
      toDOM: (): DOMOutputSpec => ["li", 0],
    },
    horizontal_rule: {
      group: "block flow_block container_block",
      parseDOM: [{ tag: "hr:not([data-np-more])" }],
      toDOM: (): DOMOutputSpec => ["hr"],
    },
    more: {
      group: "inline",
      inline: true,
      atom: true,
      selectable: true,
      parseDOM: [{ tag: "span[data-np-more], hr[data-np-more]", priority: 60 }],
      toDOM: (): DOMOutputSpec => [
        "span",
        {
          class: "npc-more",
          "data-np-more": "",
          contenteditable: "false",
          role: "img",
          "aria-label": __("Common.More"),
        },
      ],
    },
    raw: {
      group: "block flow_block container_block",
      atom: true,
      selectable: true,
      attrs: { html: { default: "" } },
      parseDOM: [
        {
          tag: RAW_TAGS.join(","),
          priority: 40,
          getAttrs: (dom) => ({ html: (dom as HTMLElement).outerHTML }),
        },
      ],
      toDOM: (node): DOMOutputSpec => {
        const box = classicPreview(String(node.attrs["html"]));
        box.classList.add("npc-raw");
        box.contentEditable = "false";
        box.dataset["npRaw"] = "";
        // 只展示白名单重建的被动 DOM，序列化仍从 html 属性读取原文。
        return box;
      },
    },
    shortcode_atom: {
      group: "block container_block",
      atom: true,
      selectable: true,
      draggable: false,
      attrs: {
        tag: {},
        attrs: { default: {} },
        args: { default: [] },
        raw: { default: "" },
        paired: { default: false },
        selfClosing: { default: false },
      },
      parseDOM: [
        {
          tag: "np-sc-atom[data-tag]",
          priority: 70,
          getAttrs: (dom) => {
            const el = dom as HTMLElement;
            const tag = (el.getAttribute("data-tag") ?? "").trim();
            if (!tag) return false;
            const attrs = normalizeShortcodeAttrs(readJsonRecord(el.getAttribute("data-attrs")));
            const args = readJsonList(el.getAttribute("data-args"));
            const paired = el.getAttribute("data-paired") === "1";
            const selfClosing = !paired && el.getAttribute("data-self-closing") === "1";
            const raw = sanitizeVerifiedAtomRaw(
              tag,
              attrs,
              args,
              el.getAttribute("data-raw") ?? "",
              paired,
              selfClosing,
            );
            return { tag, attrs, args, raw, paired, selfClosing };
          },
        },
        {
          tag: "div[data-np-sc-atom][data-np-sc-tag]",
          priority: 70,
          getAttrs: (dom) => {
            const el = dom as HTMLElement;
            const tag = (el.getAttribute("data-np-sc-tag") ?? "").trim();
            if (!tag) return false;
            const attrs = normalizeShortcodeAttrs(readJsonRecord(el.getAttribute("data-np-sc-attrs")));
            const args = readJsonList(el.getAttribute("data-np-sc-args"));
            const paired = el.getAttribute("data-np-sc-paired") === "1";
            const selfClosing = !paired && el.getAttribute("data-np-sc-self-closing") === "1";
            const raw = sanitizeVerifiedAtomRaw(
              tag,
              attrs,
              args,
              el.getAttribute("data-np-sc-raw") ?? "",
              paired,
              selfClosing,
            );
            return { tag, attrs, args, raw, paired, selfClosing };
          },
        },
      ],
      toDOM: (node): DOMOutputSpec => {
        const tag = String(node.attrs["tag"] ?? "");
        const attrs = (node.attrs["attrs"] as Record<string, string>) ?? {};
        const args = (node.attrs["args"] as string[]) ?? [];
        return [
          "div",
          {
            class: "npc-sc-atom",
            "data-np-sc-atom": "",
            "data-np-sc-tag": tag,
            "data-np-sc-attrs": JSON.stringify(attrs),
            "data-np-sc-args": JSON.stringify(args),
            "data-np-sc-raw": String(node.attrs["raw"] ?? ""),
            "data-np-sc-paired": node.attrs["paired"] ? "1" : "0",
            "data-np-sc-self-closing": node.attrs["selfClosing"] ? "1" : "0",
            contenteditable: "false",
          },
          ["span", { class: "npc-sc-atom__fallback" }, formatShortcodeFallback(tag, attrs, args)],
        ];
      },
    },
    shortcode_container: {
      group: "block",
      content: "container_block+",
      defining: true,
      isolating: true,
      selectable: true,
      attrs: {
        tag: {},
        attrs: { default: {} },
        args: { default: [] },
        openRaw: { default: "" },
      },
      parseDOM: [
        {
          tag: "np-sc-container[data-tag]",
          priority: 70,
          getAttrs: (dom) => {
            const el = dom as HTMLElement;
            const tag = (el.getAttribute("data-tag") ?? "").trim();
            if (!tag) return false;
            const attrs = normalizeShortcodeAttrs(readJsonRecord(el.getAttribute("data-attrs")));
            const args = readJsonList(el.getAttribute("data-args"));
            const openRaw = sanitizeVerifiedContainerOpenRaw(
              tag,
              attrs,
              args,
              el.getAttribute("data-open-raw") ?? "",
            );
            return { tag, attrs, args, openRaw };
          },
        },
        {
          tag: "div[data-np-sc-container][data-np-sc-tag]",
          priority: 70,
          contentElement: (dom) =>
            (dom as HTMLElement).querySelector<HTMLElement>("[data-np-sc-body]") ??
            (dom as HTMLElement),
          getAttrs: (dom) => {
            const el = dom as HTMLElement;
            const tag = (el.getAttribute("data-np-sc-tag") ?? "").trim();
            if (!tag) return false;
            const attrs = normalizeShortcodeAttrs(readJsonRecord(el.getAttribute("data-np-sc-attrs")));
            const args = readJsonList(el.getAttribute("data-np-sc-args"));
            const openRaw = sanitizeVerifiedContainerOpenRaw(
              tag,
              attrs,
              args,
              el.getAttribute("data-np-sc-open-raw") ?? "",
            );
            return { tag, attrs, args, openRaw };
          },
        },
      ],
      toDOM: (node): DOMOutputSpec => {
        const tag = String(node.attrs["tag"] ?? "");
        const attrs = (node.attrs["attrs"] as Record<string, string>) ?? {};
        const args = (node.attrs["args"] as string[]) ?? [];
        return [
          "div",
          {
            class: "npc-sc-container",
            "data-np-sc-container": "",
            "data-np-sc-tag": tag,
            "data-np-sc-attrs": JSON.stringify(attrs),
            "data-np-sc-args": JSON.stringify(args),
            "data-np-sc-open-raw": String(node.attrs["openRaw"] ?? ""),
          },
          ["div", { class: "npc-sc-container__body", "data-np-sc-body": "" }, 0],
        ];
      },
    },
    text: { group: "inline" },
    image: {
      group: "inline",
      inline: true,
      draggable: true,
      attrs: {
        src: {},
        alt: { default: null },
        title: { default: null },
        width: { default: null },
        height: { default: null },
        class: { default: null },
      },
      parseDOM: [
        {
          tag: "img[src]",
          getAttrs: (dom) => {
            const img = dom as HTMLImageElement;
            return {
              src: img.getAttribute("src"),
              alt: img.getAttribute("alt"),
              title: img.getAttribute("title"),
              width: img.getAttribute("width"),
              height: img.getAttribute("height"),
              class: img.getAttribute("class"),
            };
          },
        },
      ],
      toDOM: (node): DOMOutputSpec => {
        const attrs: Record<string, string> = {};
        for (const key of ["src", "alt", "title", "width", "height", "class"]) {
          const value = node.attrs[key] as string | null;
          if (value !== null && value !== undefined && value !== "") {
            attrs[key] = value;
          }
        }

        return ["img", attrs];
      },
    },
    hard_break: {
      group: "inline",
      inline: true,
      selectable: false,
      parseDOM: [{ tag: "br" }],
      toDOM: (): DOMOutputSpec => ["br"],
    },
  },
  marks: {
    textColor: {
      attrs: { color: {}, attributes: { default: null } },
      parseDOM: [
        {
          tag: "span",
          getAttrs: (span) => {
            // text 也可以是主题的槽名。旧的双类写法优先取更具体的颜色。
            const classes = [...span.classList].filter(
              (name) =>
                /^has-[a-z0-9-]+-color$/.test(name) &&
                !(span.classList.contains("has-background") && name.endsWith("-background-color")),
            );
            const name = classes.find((item) => item !== "has-text-color") ?? classes[0];
            // 颜色与同一 span 上的说明分别记录，清除颜色后仍保留后者。
            const attributes: Record<string, string> = {};
            for (const key of ["class", "lang", "dir", "title"]) {
              const value = span.getAttribute(key);
              if (value !== null) attributes[key] = value;
            }
            return Object.keys(attributes).length
              ? { color: name?.slice(4, -6) ?? null, attributes }
              : false;
          },
        },
      ],
      toDOM: (mark): DOMOutputSpec => [
        "span",
        mark.attrs["attributes"] ?? { class: `has-${mark.attrs["color"]}-color` },
        0,
      ],
    },
    link: {
      attrs: { href: {}, target: { default: null }, title: { default: null } },
      inclusive: false,
      parseDOM: [
        {
          tag: "a[href]",
          getAttrs: (dom) => ({
            href: (dom as HTMLElement).getAttribute("href"),
            target: (dom as HTMLElement).getAttribute("target"),
            title: (dom as HTMLElement).getAttribute("title"),
          }),
        },
      ],
      toDOM: (mark: Mark): DOMOutputSpec => {
        const attrs: Record<string, string> = { href: String(mark.attrs["href"]) };
        if (mark.attrs["target"]) {
          attrs["target"] = String(mark.attrs["target"]);
          attrs["rel"] = "noopener";
        }

        if (mark.attrs["title"]) {
          attrs["title"] = String(mark.attrs["title"]);
        }

        return ["a", attrs, 0];
      },
    },
    strong: {
      parseDOM: [
        { tag: "strong" },
        {
          tag: "b",
          getAttrs: (dom) => ((dom as HTMLElement).style.fontWeight !== "normal" ? null : false),
        },
        { style: "font-weight=bold" },
      ],
      toDOM: (): DOMOutputSpec => ["strong", 0],
    },
    em: {
      parseDOM: [{ tag: "em" }, { tag: "i" }, { style: "font-style=italic" }],
      toDOM: (): DOMOutputSpec => ["em", 0],
    },
    del: {
      parseDOM: [
        { tag: "del" },
        { tag: "s" },
        { tag: "strike" },
        { style: "text-decoration=line-through" },
      ],
      toDOM: (): DOMOutputSpec => ["del", 0],
    },
    ins: { parseDOM: [{ tag: "ins" }], toDOM: (): DOMOutputSpec => ["ins", 0] },
    u: { parseDOM: [{ tag: "u" }], toDOM: (): DOMOutputSpec => ["u", 0] },
    code: { parseDOM: [{ tag: "code" }], toDOM: (): DOMOutputSpec => ["code", 0] },
    sub: { excludes: "sup", parseDOM: [{ tag: "sub" }], toDOM: (): DOMOutputSpec => ["sub", 0] },
    sup: { excludes: "sub", parseDOM: [{ tag: "sup" }], toDOM: (): DOMOutputSpec => ["sup", 0] },
  },
});

/** 节点是不是带对齐的文本块。 */
export function isAlignable(node: PmNode): boolean {
  return node.type === schema.nodes["paragraph"] || node.type === schema.nodes["heading"];
}

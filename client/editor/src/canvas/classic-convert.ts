/** 将经典 HTML 拆为同级区块；无法无损表示的元素作为自定义 HTML 保留。 */
import { Fragment, type Node as PmNode } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { hasBindings } from "../bindings/service";
import { autop } from "../classic/html";
import {
  EXTRA_ATTRS,
  IGNORED_HOOKS_ATTR,
  NAME_ATTR,
  VISIBILITY_ATTR,
  nodeName,
} from "../schema/schema";
import { parseInline } from "../serialize/inline";
import { listDomAttrs } from "../schema/list";
import { findById, newId } from "../serialize/ids";
import type { Codec } from "../serialize/json";
import { parseStaticHtml } from "./block-html";
import { allowsBlockNodes } from "./allowed-blocks";
import { onlyAttributes, structuralChildren, supportedInline } from "./figure-html";
import { canInsertChildren, canRemoveBlock } from "./locks";

/** 列表项正文与其后嵌套列表分别占据现有 list-item schema 的段落和子列表槽。 */
function classicList(codec: Codec, element: Element): PmNode | null {
  if (!onlyAttributes(element, ["start", "reversed", "type", "style"])) return null;
  const marker = listDomAttrs(element as HTMLElement);
  if (
    (element.hasAttribute("start") && marker.start === null) ||
    (element.hasAttribute("type") && !marker.type) ||
    (element.hasAttribute("style") &&
      (!marker.type ||
        !/^\s*list-style-type\s*:\s*[a-z-]+\s*;?\s*$/i.test(element.getAttribute("style") ?? "")))
  )
    return null;
  const rows = structuralChildren(element);
  const list = codec.schema.nodes[nodeName("core/list")];
  const item = codec.schema.nodes[nodeName("core/list-item")];
  const paragraph = codec.schema.nodes[nodeName("core/paragraph")];
  if (!rows?.length || !list || !item || !paragraph) return null;
  const items: PmNode[] = [];
  for (const row of rows) {
    if (row.localName !== "li" || row.attributes.length) return null;
    const inline = document.createElement("template");
    const nested: PmNode[] = [];
    for (const child of row.childNodes) {
      if (child instanceof Element && ["ul", "ol"].includes(child.localName)) {
        const sublist = classicList(codec, child);
        if (!sublist) return null;
        nested.push(sublist);
      } else if (nested.length && child.nodeType === Node.TEXT_NODE && !child.textContent?.trim())
        continue;
      else if (!nested.length && supportedInline(child))
        inline.content.appendChild(child.cloneNode(true));
      else return null;
    }
    const body = paragraph.create(
      null,
      parseInline(codec.schema, inline.innerHTML, paragraph.create(), true),
    );
    items.push(item.createChecked({ id: newId() }, [body, ...nested]));
  }
  return list.createChecked({ id: newId(), ...marker }, items);
}

function elementBlock(codec: Codec, element: Element): PmNode | null {
  const tag = element.localName;
  if (tag === "ul" || tag === "ol") return classicList(codec, element);
  let name: string;
  let source = element.outerHTML;
  if (tag === "p") name = "core/paragraph";
  else if (/^h[1-6]$/.test(tag)) name = "core/heading";
  else if (tag === "pre") name = "core/code";
  else if (tag === "table" || tag === "img") {
    name = tag === "table" ? "core/table" : "core/image";
    source = `<figure>${source}</figure>`;
  } else if (tag === "figure" && element.querySelector("table,img,video")) {
    name = element.querySelector("table")
      ? "core/table"
      : element.querySelector("img")
        ? "core/image"
        : "core/video";
  } else if (tag === "hr") name = "core/separator";
  else return null;
  const seed = codec.schema.nodes[nodeName(name)]?.createAndFill({ id: newId() });
  if (!seed) return null;
  if (tag === "hr" && !element.attributes.length) return seed;
  return parseStaticHtml(codec, seed, name, source);
}

function convertFragment(codec: Codec, html: string): Fragment | null {
  const template = document.createElement("template");
  template.innerHTML = html;
  const result: PmNode[] = [];
  const raw = codec.schema.nodes[nodeName("core/html")];
  const append = (value: PmNode | null, fallback: string): boolean => {
    const node = value ?? raw?.create({ id: newId(), html: fallback });
    if (!node) return false;
    result.push(node);
    return true;
  };
  // 连续的文本与行内标记沿用经典编辑器的自动分段，未知块仍占据原来的位置。
  const inline = document.createElement("template");
  const flush = (): boolean => {
    const source = inline.innerHTML;
    inline.innerHTML = "";
    if (!source.trim()) return true;
    const paragraphs = document.createElement("template");
    paragraphs.innerHTML = autop(source);
    return Array.from(paragraphs.content.children).every((p) =>
      append(elementBlock(codec, p), p.outerHTML),
    );
  };
  for (const node of Array.from(template.content.childNodes)) {
    if (supportedInline(node)) {
      inline.content.appendChild(node.cloneNode(true));
      continue;
    }
    if (!flush()) return null;
    if (node instanceof Element) {
      if (!append(elementBlock(codec, node), node.outerHTML)) return null;
    } else if (
      node.nodeType === Node.COMMENT_NODE &&
      !append(null, `<!--${node.nodeValue ?? ""}-->`)
    )
      return null;
  }
  if (!flush()) return null;
  if (!result.length) {
    const paragraph = codec.schema.nodes[nodeName("core/paragraph")]?.createAndFill({
      id: newId(),
    });
    if (!paragraph) return null;
    result.push(paragraph);
  }
  return Fragment.from(result);
}

/** 可用性检查和实际事务使用同一份解析结果；文档变化后重新核对父槽、身份和锁。 */
export function convertClassic(codec: Codec, id: string): Command {
  return (state, dispatch) => {
    const target = findById(state.doc, id);
    if (
      !target ||
      target.node.type.name !== nodeName("core/freeform") ||
      hasBindings(target.node) ||
      !canRemoveBlock(state.doc, target.pos)
    )
      return false;
    const at = state.doc.resolve(target.pos);
    if (!canInsertChildren(state.doc, at.depth ? at.before() : null)) return false;
    let blocks = conversions.get(target.node);
    if (blocks === undefined) {
      blocks = convertFragment(codec, String(target.node.attrs.html ?? ""));
      conversions.set(target.node, blocks);
    }
    if (!blocks || !at.parent.canReplace(at.index(), at.index() + 1, blocks)) return false;
    const direct: PmNode[] = [];
    blocks.forEach((node) => direct.push(node));
    if (!allowsBlockNodes(at.parent, direct)) return false;
    if (dispatch) {
      const nodes: PmNode[] = [];
      blocks.forEach((node, _offset, index) => {
        const attrs: Record<string, unknown> = {
          ...node.attrs,
          lock: target.node.attrs.lock,
          [VISIBILITY_ATTR]: target.node.attrs[VISIBILITY_ATTR],
        };
        if (index === 0) {
          for (const key of [
            "id",
            "className",
            "style",
            "templateLock",
            NAME_ATTR,
            EXTRA_ATTRS,
            IGNORED_HOOKS_ATTR,
          ])
            attrs[key] = target.node.attrs[key];
        }
        nodes.push(node.type.createChecked(attrs, node.content, node.marks));
      });
      const tr = closeHistory(state.tr).replaceWith(
        target.pos,
        target.pos + target.node.nodeSize,
        nodes,
      );
      tr.setSelection(NodeSelection.create(tr.doc, target.pos));
      dispatch(tr);
    }
    return true;
  };
}

const conversions = new WeakMap<PmNode, Fragment | null>();

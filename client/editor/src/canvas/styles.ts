/** 按双方区块能力复制样式；不改变正文、身份、锁定或动态绑定。 */
import { __, type Block } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import type { Command, EditorState } from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import type { BlockDefinition } from "../schema/definitions";
import { TYPOGRAPHY_ATTRIBUTES } from "../schema/typography";
import { COLOR_ATTRIBUTES, colorCounterpart, supportsGradient } from "../schema/colors";
import { borderAttributes, borderBindingBlocked, safeBorderRecord } from "../schema/border";
import { isSupportedBlockCss, isBlockCssScopeClass } from "../schema/block-css";
import { SPACING_ATTRIBUTES, spacingBindingBlocked } from "../schema/spacing";
import { containerAspectRatio, MINIMUM_DIMENSIONS } from "../schema/dimensions";
import { normalizeElements } from "../schema/elements";
import { storedShadow } from "../schema/shadow";
import {
  backgroundAttributes,
  backgroundSetting,
  normalizeBackgroundImage,
} from "../schema/background";
import {
  LAYOUT_ATTRIBUTES,
  buttonGapRecord,
  buttonWidthValue,
  copiedLayout,
  layoutBindingBlocked,
} from "../schema/layout";
import { isClassName, supportAttributes, supportsClassName } from "../schema/supports";
import type { Codec } from "../serialize/json";
import { blockRange, blockTarget, definitionOf, forEachSelectedBlock } from "./blocks";

export interface StyleTarget {
  readonly node: Node;
  readonly pos: number;
  readonly id: string;
}

/** 原版的默认项与主题注册的顺序共用于侧栏和工具栏。 */
export function blockStyleOptions(definition: BlockDefinition) {
  const styles = definition.styles ?? [];
  if (styles.some(style => style.name === "default")) {
    return styles.map(style => style.name === "default" ? { ...style, name: "" } : style);
  }
  return styles.length ? [{ name: "", label: __("Common.Default") }, ...styles] : [];
}

export function registeredStyleSelection(definition: BlockDefinition, node: Node, implicitDefault: boolean) {
  const classes = typeof node.attrs.className === "string" ? node.attrs.className.split(/\s+/).filter(Boolean) : [];
  const registered = new Set((definition.styles ?? []).map(style => `is-style-${style.name}`));
  if (implicitDefault) registered.add("is-style-default");
  const styleClass = classes.find(token => registered.has(token));
  const stored = (typeof node.attrs.style === "string" && node.attrs.style) || styleClass?.slice(9) || "";
  return {
    value: implicitDefault && stored === "default" ? "" : stored,
    hasStyleClass: styleClass !== undefined,
    customClasses: classes.filter(token => !registered.has(token)).join(" ") || null,
  };
}

const STYLE_ATTRIBUTES = new Set([
  ...TYPOGRAPHY_ATTRIBUTES,
  ...COLOR_ATTRIBUTES,
  ...SPACING_ATTRIBUTES,
  ...MINIMUM_DIMENSIONS,
  ...LAYOUT_ATTRIBUTES,
  "align",
  "className",
  "style",
  "shadow",
  "aspectRatio",
]);

function textAlign(definition: BlockDefinition): boolean {
  return definition.name === "core/paragraph" || definition.name === "core/heading";
}

/** NetPress 已实现的样式能力；锚点、结构锁和内容属性不参与复制。 */
function styleAttributes(definition: BlockDefinition, canEditCSS = false): string[] {
  const names = supportAttributes(definition).filter(
    (name) =>
      STYLE_ATTRIBUTES.has(name) &&
      (name !== "style" || supportsClassName(definition) || !!definition.styles?.length),
  );
  if ((textAlign(definition) || definition.supports?.align?.length) && !names.includes("align"))
    names.push("align");
  if (definition.attributes.blockWidth) names.push("blockWidth");
  if (definition.name === "core/quote" && definition.attributes.textAlign?.type === "enum")
    names.push("textAlign");
  if (supportsGradient(definition)) names.push("gradient", "customGradient");
  names.push(...backgroundAttributes(definition));
  if (definition.attributes.elements || definition.supports?.elementColors?.length)
    names.push("elements");
  if (definition.name === "core/buttons" && definition.attributes.buttonGap)
    names.push("buttonGap");
  if (definition.name === "core/button" && definition.attributes.buttonWidth)
    names.push("buttonWidth");
  names.push(...borderAttributes(definition));
  if (canEditCSS && definition.attributes.customCss) names.push("customCss");
  return names;
}

export function canCopyBlockStyles(codec: Codec, nodes: readonly Node[]): boolean {
  return (
    nodes.length > 0 &&
    nodes.every((node) => {
      const definition = definitionOf(codec, node.type);
      return !!definition && styleAttributes(definition).length > 0;
    })
  );
}

/** 取完整的选中根区块；子树由粘贴时按层级配对。 */
export function styleTargets(state: EditorState): StyleTarget[] {
  const range = blockRange(state);
  const target = range ? null : blockTarget(state);
  const targets: StyleTarget[] = [];
  const add = (node: Node, pos: number) => {
    if (typeof node.attrs.id === "string") targets.push({ node, pos, id: node.attrs.id });
  };
  if (range) forEachSelectedBlock(range, add);
  else if (target) add(target.node, target.pos);
  return targets;
}

function children(codec: Codec, target: StyleTarget): StyleTarget[] {
  const kind = definitionOf(codec, target.node.type)?.content.kind;
  if (kind !== "blocks" && kind !== "textblocks") return [];
  const result: StyleTarget[] = [];
  target.node.forEach((node, offset, index) => {
    if (kind === "textblocks" && index === 0) return;
    result.push({ node, pos: target.pos + 1 + offset, id: node.attrs.id });
  });
  return result;
}

/** 单来源广播到选中根；多来源及子区块按位置配对，整次粘贴只占一步撤销。 */
export function pasteBlockStyles(
  codec: Codec,
  ids: readonly string[],
  sources: readonly Block[],
  canEditCSS = false,
): Command {
  return (state, dispatch) => {
    const wanted = new Set(ids);
    const found = new Map<string, StyleTarget>();
    state.doc.descendants((node, pos) => {
      if (!wanted.has(node.attrs.id)) return true;
      found.set(node.attrs.id, { node, pos, id: node.attrs.id });
      return false;
    });
    const targets = ids.map((id) => found.get(id));
    if (!found.size || !sources.length) return false;
    const tr = closeHistory(state.tr);
    const apply = (source: Block, target: StyleTarget) => {
      const from = codec.definitions.get(source.type);
      const to = definitionOf(codec, target.node.type);
      if (from && to) {
        const accepted = new Set(styleAttributes(to, canEditCSS));
        const bindings = bindingsOf(target.node);
        const borderNames = new Set<string>(borderAttributes(to));
        for (const name of styleAttributes(from, canEditCSS)) {
          if (!accepted.has(name) || !(name in target.node.attrs) || bindings[name]) continue;
          const counterpart = colorCounterpart(name);
          if (counterpart && bindings[counterpart]) continue;
          if (spacingBindingBlocked(name, bindings)) continue;
          if (layoutBindingBlocked(name, bindings)) continue;
          if (borderNames.has(name) && borderBindingBlocked(name, bindings)) continue;
          if (name === "align" && textAlign(from) !== textAlign(to)) continue;
          if (name === "textAlign" && (from.name !== "core/quote" || to.name !== "core/quote"))
            continue;
          let value: unknown = source.attrs?.[name] ?? from.attributes[name]?.default ?? null;
          if (name === "shadow") value = storedShadow(value);
          if (name === "aspectRatio") value = containerAspectRatio(value);
          if (name === "blockGap" && value !== null && typeof value === "object") {
            if (!to.supports?.blockGapAxes) continue;
            value = buttonGapRecord(value);
            if (JSON.stringify(target.node.attrs[name]) !== JSON.stringify(value))
              tr.setNodeAttribute(target.pos, name, value);
            continue;
          }
          if (name === "buttonGap") {
            value = buttonGapRecord(value);
            if (JSON.stringify(target.node.attrs[name]) !== JSON.stringify(value))
              tr.setNodeAttribute(target.pos, name, value);
            continue;
          }
          if (name === "buttonWidth") {
            value = buttonWidthValue(value);
            if (target.node.attrs[name] !== value) tr.setNodeAttribute(target.pos, name, value);
            continue;
          }
          if (name === "elements") {
            value = normalizeElements(value);
            if (JSON.stringify(target.node.attrs[name]) !== JSON.stringify(value))
              tr.setNodeAttribute(target.pos, name, value);
            continue;
          }
          if (backgroundAttributes(to).includes(name)) {
            value =
              name === "backgroundImage"
                ? normalizeBackgroundImage(value)
                : backgroundSetting(name, value);
            if (JSON.stringify(target.node.attrs[name]) !== JSON.stringify(value))
              tr.setNodeAttribute(target.pos, name, value);
            continue;
          }
          if (borderNames.has(name)) {
            value = safeBorderRecord(name, value);
            if (JSON.stringify(target.node.attrs[name]) !== JSON.stringify(value))
              tr.setNodeAttribute(target.pos, name, value);
            continue;
          }
          if (name === "layout") {
            value = copiedLayout(target.node.attrs.layout, value, to.supports?.layoutJustification !== false);
            if (JSON.stringify(target.node.attrs.layout) !== JSON.stringify(value))
              tr.setNodeAttribute(target.pos, name, value);
            continue;
          }
          if (value !== null && typeof value !== "string") continue;
          if (name === "blockWidth" && value && !to.attributes.blockWidth?.values?.includes(value))
            continue;
          if (name === "customCss" && value && !isSupportedBlockCss(value)) continue;
          if (name === "className" && typeof value === "string" && !isClassName(value)) continue;
          if (name === "className" && typeof value === "string")
            value =
              value
                .split(/\s+/)
                .filter((token) => token && !isBlockCssScopeClass(token))
                .join(" ") || null;
          // 旧宽度类同样遵守目标能力，避免经自定义类绕过宽幅限制。
          if (name === "className" && typeof value === "string" && to.attributes.blockWidth)
            value =
              value
                .split(/\s+/)
                .filter(
                  (token) =>
                    !["alignwide", "alignfull"].includes(token) ||
                    to.attributes.blockWidth?.values?.includes(token.slice(5)),
                )
                .join(" ") || null;
          if (name === "style" && value && !to.styles?.some((style) => style.name === value))
            continue;
          if (
            name === "textAlign" &&
            typeof value === "string" &&
            !to.attributes.textAlign?.values?.includes(value)
          )
            continue;
          if (
            name === "align" &&
            typeof value === "string" &&
            value &&
            !(to.attributes.align?.values ?? to.supports?.align ?? []).includes(value)
          )
            continue;
          value ??= target.node.type.spec.attrs?.[name]?.default ?? null;
          if (JSON.stringify(target.node.attrs[name]) !== JSON.stringify(value))
            tr.setNodeAttribute(target.pos, name, value);
        }
      }
      const targetChildren = children(codec, target);
      source.children
        ?.slice(0, targetChildren.length)
        .forEach((child, index) => apply(child, targetChildren[index]!));
    };
    targets.forEach((target, index) => {
      const source = sources.length === 1 ? sources[0] : sources[index];
      if (source && target) apply(source, target);
    });
    if (tr.docChanged) dispatch?.(tr);
    return true;
  };
}

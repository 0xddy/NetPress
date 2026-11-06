/** 旧文章作者按原生推荐结构重新创建；只操作当前区块树。 */
import type { Block } from "@netpress/editor-sdk";
import { Fragment } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { bindingsOf } from "../bindings/service";
import { blockOf, blocksToNodes, type Codec } from "../serialize/json";
import { newId } from "../serialize/ids";
import { nodeName } from "../schema/schema";
import { blockTarget } from "./blocks";
import { allowsBlockNodes } from "./allowed-blocks";
import { canInsertChildren, canRemoveBlock } from "./locks";

const record = (value: unknown): Record<string, unknown> => value !== null && typeof value === "object" && !Array.isArray(value) ? value as Record<string, unknown> : {};

/** 可用定义决定头像、署名、作者姓名及简介是否进入新组合。 */
export function recreatePostAuthor(codec: Codec): Command {
  return (state, dispatch, view) => {
    const target = blockTarget(state);
    if (view && (!view.editable || view.isDestroyed)) return false;
    if (!target || target.node.type.name !== nodeName("core/post-author") || Object.keys(bindingsOf(target.node)).length
      || !canRemoveBlock(state.doc, target.pos)
      || !canInsertChildren(state.doc, (target.depth > 1 ? state.doc.resolve(target.pos).before() : null))) return false;
    const available = (name: string) => codec.definitions.has(name) && !!codec.schema.nodes[nodeName(name)];
    if (!available("core/group")) return false;
    const original = blockOf(codec, target.node);
    const attrs = { ...original.attrs };
    const { avatarSize, byline, showAvatar, showBio, isLink, linkTarget, textAlign, duotone, duotonePreset, style, ...rest } = attrs;
    const nativeStyle = record(style);
    const color = { ...record(nativeStyle.color) };
    const avatarDuotone = duotone ?? color.duotone;
    delete color.duotone;
    const make = (type: string, values: Record<string, unknown>, children?: Block[]): Block => ({
      id: newId(), type, attrs: values, ...(children ? { children } : {}),
    });
    const typography = (size: string) => ({ customFontSize: size, textAlign,
      style: { typography: { fontSize: size, textAlign } } });
    const children: Block[] = [];
    if (showAvatar !== false && available("core/avatar")) children.push(make("core/avatar", {
      size: avatarSize ?? 48, borderRadius: "0px", duotone: avatarDuotone, duotonePreset,
      style: { border: { radius: "0px" }, ...(avatarDuotone ? { color: { duotone: avatarDuotone } } : {}) },
    }));
    const text: Block[] = [];
    if (byline && available("core/paragraph")) text.push(make("core/paragraph", { text: byline, ...typography("0.5em"), align: textAlign }));
    if (available("core/post-author-name")) text.push(make("core/post-author-name", { isLink, linkTarget, ...typography("1em") }));
    if (showBio && available("core/post-author-biography")) text.push(make("core/post-author-biography", typography("0.7em")));
    children.push(make("core/group", { customBlockGap: "0", flexItem: { selfStretch: "fill", flexSize: null },
      layout: { type: "flex", orientation: "vertical", justifyContent: "stretch" },
      style: { layout: { selfStretch: "fill", flexSize: null }, spacing: { blockGap: "0" } },
    }, text));
    const outer: Block = { ...original, id: newId(), type: "core/group", attrs: {
      ...rest, customBlockGap: "1em", layout: { type: "flex", flexWrap: "nowrap", verticalAlignment: "top" },
      ...(typeof style === "string" ? { style } : Object.keys(nativeStyle).length ? { style: { ...nativeStyle, color,
        spacing: { ...record(nativeStyle.spacing), blockGap: "1em" } } } : {}),
    }, children };
    const nodes = blocksToNodes(codec, [outer]);
    if (!nodes.length || !allowsBlockNodes(target.parent, nodes)
      || !target.parent.canReplace(target.index, target.index + 1, Fragment.from(nodes))) return false;
    if (dispatch) {
      const tr = closeHistory(state.tr).replaceWith(target.pos, target.end, nodes);
      dispatch(tr.setSelection(NodeSelection.create(tr.doc, target.pos)).scrollIntoView());
    }
    return true;
  };
}

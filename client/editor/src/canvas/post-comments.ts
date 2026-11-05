import { Fragment } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { NodeSelection, type Command } from "prosemirror-state";
import { hasBindings } from "../bindings/service";
import { EXTRA_ATTRS, NAME_ATTR, VISIBILITY_ATTR, nodeName } from "../schema/schema";
import type { Codec } from "../serialize/json";
import { allowsBlockTypes } from "./allowed-blocks";
import { blockTarget } from "./blocks";
import { canInsertChildren, canRemoveBlock } from "./locks";

export const POST_COMMENTS = ["core/post-comments-count", "core/post-comments-link"] as const;

/** 原生评论原子互转：只迁移目标支持的原生白名单与显示元数据。 */
export function transformPostComments(codec: Codec, name: string): Command {
  return (state, dispatch, view) => {
    if (view && !view.editable) return false;
    const target = blockTarget(state);
    const type = codec.schema.nodes[nodeName(name)];
    if (
      !target ||
      !type ||
      !POST_COMMENTS.some((value) => value === name) ||
      !POST_COMMENTS.some((value) => nodeName(value) === target.node.type.name) ||
      target.node.type === type ||
      hasBindings(target.node) ||
      !canRemoveBlock(state.doc, target.pos) ||
      !canInsertChildren(
        state.doc,
        target.depth > 1 ? state.doc.resolve(target.pos).before() : null,
      ) ||
      !allowsBlockTypes(target.parent, [type])
    )
      return false;
    const attrs: Record<string, unknown> = { id: target.node.attrs.id };
    for (const key of [
      "textAlign",
      "backgroundColor",
      "customBackgroundColor",
      "fontSize",
      "customFontSize",
      "className",
      NAME_ATTR,
      VISIBILITY_ATTR,
    ])
      if (key in type.spec.attrs!) attrs[key] = target.node.attrs[key];
    // noteId 属于导入元数据；未知业务字段不参与互转。
    const extra = target.node.attrs[EXTRA_ATTRS];
    const metadata = extra?.metadata;
    if (metadata && typeof metadata === "object" && !Array.isArray(metadata)) {
      const kept = Object.fromEntries(
        ["name", "noteId", "blockVisibility"]
          .filter((key) => Object.hasOwn(metadata, key))
          .map((key) => [key, metadata[key]]),
      );
      if (Object.keys(kept).length) attrs[EXTRA_ATTRS] = { metadata: kept };
    }
    const replacement = type.create(attrs);
    if (!target.parent.canReplace(target.index, target.index + 1, Fragment.from(replacement)))
      return false;
    if (dispatch) {
      const tr = closeHistory(state.tr).replaceWith(target.pos, target.end, replacement);
      dispatch(tr.setSelection(NodeSelection.create(tr.doc, target.pos)).scrollIntoView());
    }
    return true;
  };
}

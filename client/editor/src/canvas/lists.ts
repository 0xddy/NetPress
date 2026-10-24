/**
 * 列表的工具栏命令（第 7 周）：有序 / 无序切换、缩进 / 减少缩进（嵌套列表）。
 */
import type { Command } from "prosemirror-state";
import { liftListItem, sinkListItem } from "prosemirror-schema-list";
import { nodeName } from "../schema/schema";
import type { Codec } from "../serialize/json";
import { blockTarget, setBlockAttrs } from "./blocks";

/** 当前列表切成有序 / 无序（同类型只改属性，内容不动）。 */
export function setListOrdered(codec: Codec, ordered: boolean): Command {
  return (state, dispatch) => {
    const target = blockTarget(state);
    const list = codec.schema.nodes[nodeName("core/list")];
    if (!target || !list || target.node.type !== list) return false;
    if (target.node.attrs.ordered === ordered) return false;
    return setBlockAttrs({ ordered, start: 1 })(state, dispatch);
  };
}

/** 光标所在的列表项往里缩一级（变成上一项的子列表）。 */
export function indentListItem(codec: Codec): Command {
  const item = codec.schema.nodes[nodeName("core/list-item")];
  return item ? sinkListItem(item) : () => false;
}

/** 光标所在的列表项往外提一级。 */
export function outdentListItem(codec: Codec): Command {
  const item = codec.schema.nodes[nodeName("core/list-item")];
  return item ? liftListItem(item) : () => false;
}

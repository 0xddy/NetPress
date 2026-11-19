/** 列表与网格只更新布局对象，保留隐藏的网格参数。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { ToolbarButton } from "./ToolbarParts";

export function LatestPostsTools({
  store,
  node,
}: {
  readonly store: EditorStore;
  readonly node: Node;
}) {
  const layout = (node.attrs.layout ?? {}) as Record<string, unknown>;
  const can = () => {
    const view = store.canvas.view;
    return (
      !view.isDestroyed &&
      view.editable &&
      findById(view.state.doc, String(node.attrs.id))?.node === node &&
      blockTarget(view.state)?.node === node &&
      !bindingsOf(node).layout
    );
  };
  const change = (type: string) => {
    if (!can() || (layout.type ?? "default") === type) return;
    const view = store.canvas.view;
    setBlockAttrs({
      layout: {
        ...layout,
        type,
        ...(type === "grid" ? { columnCount: layout.columnCount ?? 3 } : {}),
      },
    })(view.state, (tr) => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  return (
    <>
      {["default", "grid"].map((type) => (
        <ToolbarButton
          key={type}
          icon={type === "grid" ? "grid" : "list"}
          label={(type === "grid" ? __("LatestPosts.Grid") : __("LatestPosts.List"))}
          pressed={(layout.type ?? "default") === type}
          disabled={!can()}
          onClick={() => change(type)}
        />
      ))}
    </>
  );
}

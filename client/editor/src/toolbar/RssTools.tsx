/** RSS 工具栏共享于主工具栏及旧工具栏。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { RSS_EDIT_EVENT, useRssEditing } from "../canvas/views/rss-state";
import type { EditorStore } from "../ui/store";
import { ToolbarButton } from "./ToolbarParts";
export function RssTools({ store, node }: { readonly store: EditorStore; readonly node: Node }) {
  const editing = useRssEditing(store.canvas.events, String(node.attrs.id), !node.attrs.feedURL);
  const can = (key: string) => {
    const view = store.canvas.view;
    return (
      !view.isDestroyed &&
      view.editable &&
      blockTarget(view.state)?.node === node &&
      !bindingsOf(node)[key]
    );
  };
  if (editing) return null;
  return (
    <>
      <ToolbarButton
        label={__("Rss.EditURL")}
        icon="pencil"
        disabled={!can("feedURL")}
        onClick={() => {
          if (can("feedURL"))
            store.canvas.events.dispatchEvent(
              new CustomEvent(RSS_EDIT_EVENT, { detail: { id: node.attrs.id } }),
            );
        }}
      />
      {[
        { value: "list", label: __("Rss.ListView") },
        { value: "grid", label: __("Rss.GridView") },
      ].map(({ value, label }) => (
        <ToolbarButton
          key={value}
          label={label}
          icon={value}
          pressed={node.attrs.blockLayout === value}
          disabled={!can("blockLayout")}
          onClick={() => {
            if (!can("blockLayout") || node.attrs.blockLayout === value) return;
            const view = store.canvas.view;
            setBlockAttrs({ blockLayout: value })(view.state, (tr) =>
              view.dispatch(closeHistory(tr)),
            );
            view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
          }}
        />
      ))}
    </>
  );
}

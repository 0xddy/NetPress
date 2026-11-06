/** 文章模板的列表与网格使用同一份原生 layout 属性。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { effectiveLayout, layoutBindingBlocked, layoutPatch } from "../schema/layout";
import type { EditorStore } from "../ui/store";
import { ToolbarButton } from "./ToolbarParts";

export function PostTemplateControls({ store, node, definition, announce }: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly announce: (text: string) => void;
}) {
  const layout = effectiveLayout(definition, node.attrs) ?? {};
  const disabled = !store.canvas.view.editable || layoutBindingBlocked("layout", bindingsOf(node));
  return <>{([
    { type: "default", label: __("PostTemplate.ListView"), icon: "list" },
    { type: "grid", label: __("PostTemplate.GridView"), icon: "grid" },
  ] as const).map((item) => <ToolbarButton
    key={item.type}
    label={item.label}
    icon={item.icon}
    pressed={item.type === "grid" ? layout.type === "grid" : layout.type !== "grid"}
    disabled={disabled}
    onClick={() => {
      const { view } = store.canvas;
      const target = blockTarget(view.state);
      if (disabled || !view.editable || target?.node.attrs.id !== node.attrs.id || target?.node.type !== node.type) return;
      const current = effectiveLayout(definition, target.node.attrs) ?? {};
      const next = layoutPatch(current, { type: item.type, ...(item.type === "grid" ? { columnCount: current.columnCount ?? 3 } : {}) });
      if (setBlockAttrs({ layout: next })(view.state, (tr) => view.dispatch(closeHistory(tr)))) announce(item.label);
      view.focus();
    }}
  />)}</>;
}

/** 原生有限容器的增删与重排控件。 */
import { __ } from "@netpress/editor-sdk";
import { finiteAncestor, finiteStructure } from "../canvas/finite";
import { ToolbarButton } from "./ToolbarParts";
import type { SegmentProps } from "./segments";

export function FiniteControls(props: SegmentProps) {
  const state = props.store.canvas.view.state;
  const root = finiteAncestor(state, "tabs") ?? finiteAncestor(state, "accordion");
  if (!root || props.contentOnly) return null;
  const id = root.node.attrs.id;
  const tabs = root.node.type.name === "core_tabs";
  return <>
    {(["before", "after", "add", "remove"] as const).map(action => {
      const command = finiteStructure(id, action);
      return <ToolbarButton key={action} label={(action === "before" ? (tabs ? __("Finite.TabBefore") : __("Finite.ItemBefore")) : action === "after" ? (tabs ? __("Finite.TabAfter") : __("Finite.ItemAfter")) : action === "add" ? (tabs ? __("Finite.TabAdd") : __("Finite.ItemAdd")) : (tabs ? __("Finite.TabRemove") : __("Finite.ItemRemove")))} disabled={!props.can(command)} onClick={() => props.run(command)}>{action === "before" ? "←" : action === "after" ? "→" : action === "add" ? "+" : "−"}</ToolbarButton>;
    })}
  </>;
}

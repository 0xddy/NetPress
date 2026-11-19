/** 原生有限容器的标题级别、增删与重排控件。 */
import { __ } from "@netpress/editor-sdk";
import type { Command } from "prosemirror-state";
import { finiteAncestor, finiteAttrs, finiteStructure } from "../canvas/finite";
import { ToolbarButton, ToolbarMenu } from "./ToolbarParts";
import type { SegmentProps } from "./segments";

function AccordionLevelMenu(props: SegmentProps) {
  const view = props.store.canvas.view;
  const { id, headingLevel, levelOptions } = props.target.node.attrs;
  const levels = [1, 2, 3, 4, 5, 6].filter(level => !Array.isArray(levelOptions) || levelOptions.length === 0 || levelOptions.includes(level));
  if (!levels.length) return null;
  const current = headingLevel ?? 3;
  // 工具栏的通用执行器不传 view，这里显式传入以复核只读状态。
  const setLevel = (level: number): Command => (state, dispatch) => finiteAttrs(id, { headingLevel: level })(state, dispatch, view);
  const editable = props.can(setLevel(current));
  return <ToolbarMenu label={__("SiteIdentity.ChangeLevel")} text={`H${current}`} disabled={!editable}
    onClose={() => view.focus()} groups={[{ items: levels.map(level => ({
      id: `level:${level}`, label: `H${level}`, radio: true, checked: current === level, disabled: !editable,
      onSelect: () => { if (current !== level) props.run(setLevel(level)); },
    })) }]} />;
}

export function FiniteControls(props: SegmentProps) {
  const state = props.store.canvas.view.state;
  const tabGroup = finiteAncestor(state, "tabs");
  const accordion = finiteAncestor(state, "accordion");
  const root = !tabGroup || (accordion && accordion.pos > tabGroup.pos) ? accordion : tabGroup;
  if (!root || props.contentOnly) return null;
  const id = root.node.attrs.id;
  const tabs = root.node.type.name === "core_tabs";
  return <>
    {props.target.node.type.name === "core_accordion" && <AccordionLevelMenu key={props.target.node.attrs.id} {...props} />}
    {(["before", "after", "add", "remove"] as const).map(action => {
      const command = finiteStructure(id, action);
      return <ToolbarButton key={action} label={(action === "before" ? (tabs ? __("Finite.TabBefore") : __("Finite.ItemBefore")) : action === "after" ? (tabs ? __("Finite.TabAfter") : __("Finite.ItemAfter")) : action === "add" ? (tabs ? __("Finite.TabAdd") : __("Finite.ItemAdd")) : (tabs ? __("Finite.TabRemove") : __("Finite.ItemRemove")))} disabled={!props.can(command)} onClick={() => props.run(command)}>{action === "before" ? "←" : action === "after" ? "→" : action === "add" ? "+" : "−"}</ToolbarButton>;
    })}
  </>;
}

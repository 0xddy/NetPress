import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { blockTarget } from "../canvas/blocks";
import { HTML_EDIT_EVENT } from "../canvas/views/types";
import { htmlEditingBlocked } from "../media/html-code";
import type { BlockDefinition } from "../schema/definitions";
import type { EditorStore } from "../ui/store";
import { ToolbarButton } from "./ToolbarParts";

export interface HtmlControlsProps {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix?: string | undefined;
  readonly announce: (text: string) => void;
}

/** 打开本地代码草稿；工具栏和侧栏入口本身不派发文档事务。 */
export function openHtmlCode({ store, node }: HtmlControlsProps, opener: HTMLButtonElement): void {
  const { view } = store.canvas;
  if (view.isDestroyed || !view.editable) return;
  const target = blockTarget(view.state);
  if (
    !target ||
    target.node.type !== node.type ||
    target.node.attrs.id !== node.attrs.id ||
    htmlEditingBlocked(view.state.doc, target.pos)
  )
    return;
  opener.focus({ preventScroll: true });
  store.canvas.events.dispatchEvent(
    new CustomEvent(HTML_EDIT_EVENT, { detail: { pos: target.pos } }),
  );
}

export function htmlControlDisabled({ store, node }: HtmlControlsProps): boolean {
  const { view } = store.canvas;
  if (view.isDestroyed || !view.editable) return true;
  const target = blockTarget(view.state);
  return (
    !target ||
    target.node.attrs.id !== node.attrs.id ||
    htmlEditingBlocked(view.state.doc, target.pos)
  );
}

export function HtmlControls(props: HtmlControlsProps) {
  return (
    <ToolbarButton
      label={__("Html.EditCode")}
      disabled={htmlControlDisabled(props)}
      onClick={(event) => openHtmlCode(props, event.currentTarget)}
    >
      {__("Html.EditCode")}
    </ToolbarButton>
  );
}

/** 文章模板网格列数编辑；普通列表不显示无效的列数入口。 */
import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { useRef } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { effectiveLayout, layoutBindingBlocked, layoutPatch } from "../schema/layout";
import type { EditorStore } from "../ui/store";
import { PanelBody } from "../app/components/PanelBody";
import "./layout/layout.css";
import "./spacing/spacing.css";

export function PostTemplatePanel({ store, node, definition, prefix, announce }: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix: string;
  readonly announce: (text: string) => void;
}) {
  const layout = effectiveLayout(definition, node.attrs) ?? {};
  const separateHistory = useRef(true);
  if (layout.type !== "grid") return null;
  const disabled = !store.canvas.view.editable || layoutBindingBlocked("layout", bindingsOf(node));
  const count = Number(layout.columnCount ?? 3);
  const change = (raw: string) => {
    const value = Number(raw);
    const { view } = store.canvas;
    const target = blockTarget(view.state);
    if (disabled || !view.editable || !Number.isInteger(value) || value < 1 || value > 2147483647 ||
      target?.node.attrs.id !== node.attrs.id || target?.node.type !== node.type) return;
    const current = effectiveLayout(definition, target.node.attrs);
    if (current?.type !== "grid") return;
    if (setBlockAttrs({ layout: layoutPatch(current, { columnCount: value }) })(view.state, (tr) => {
      view.dispatch(separateHistory.current ? closeHistory(tr) : tr);
      separateHistory.current = false;
    }))
      announce(`${__("GridLayout.Columns")}: ${value}`);
  };
  return <PanelBody title={__("LayoutPanel.Layout")}>
    <div class="npe-sb-field">
      <label class="npe-sb-label" for={`${prefix}-columns`}>{__("GridLayout.Columns")}</label>
      <div class="npe-layout__grid-row">
        <input id={`${prefix}-columns`} class="npe-sb-input" type="number" min={1} step={1}
          value={count} disabled={disabled} onFocus={() => { separateHistory.current = true; }}
          onInput={(event) => change(event.currentTarget.value)} />
        <div class="npe-spacing-row__range" style={{ "--npe-spacing-progress": `${Math.max(0, Math.min(100, (count - 1) / 15 * 100))}%` }}>
          <input type="range" min={1} max={16} step={1} aria-label={__("GridLayout.Columns")}
            value={Math.max(1, Math.min(16, count))} disabled={disabled}
            onFocus={() => { separateHistory.current = true; }}
            onPointerDown={() => { separateHistory.current = true; }}
            onInput={(event) => change(event.currentTarget.value)} />
        </div>
      </div>
    </div>
  </PanelBody>;
}

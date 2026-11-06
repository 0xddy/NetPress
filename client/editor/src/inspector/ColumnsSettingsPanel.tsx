/** 多列及单栏的设置共用原有布局命令，减少栏数时保留所有正文。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import type { Command } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { applyColumnsPreset } from "../canvas/columns";
import { nodeName } from "../schema/schema";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { SelectControl, ToggleControl } from "./controls";
import { UnitInput } from "./layout/UnitInput";
import { enumLabel } from "./labels";
import { QuerySection } from "./query/QueryPanel";
import { SupportsPanels } from "./supports";
import "./NavigationQueryTitlePanel.css";

export function ColumnsSettingsPanel({ store, node, definition, prefix, announce }: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix: string;
  readonly announce: (text: string) => void;
}) {
  const [tab, setTab] = useState("settings");
  const current = () => {
    const view = store.canvas.view;
    return !view.isDestroyed && view.editable &&
      findById(view.state.doc, String(node.attrs.id))?.node === node &&
      blockTarget(view.state)?.node === node;
  };
  const can = (keys: readonly string[], command?: Command) => current() &&
    keys.every(key => key in node.attrs && !bindingsOf(node)[key]) &&
    (!command || command(store.canvas.view.state));
  const run = (command: Command, keys: readonly string[], label: string) => {
    if (!can(keys, command)) return;
    const view = store.canvas.view;
    if (command(view.state, tr => view.dispatch(closeHistory(tr)))) {
      view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
      announce(label);
    }
  };
  const change = (patch: Readonly<Record<string, unknown>>) => {
    if (!can(Object.keys(patch))) return;
    const view = store.canvas.view;
    setBlockAttrs(patch)(view.state, tr => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const parent = node.type.name === nodeName("core/columns");
  const count = node.childCount;
  const preset = (value: number) => ({ id: `count-${value}`, label: __("Columns.Count"), widths: Array<string>(value).fill(`${Math.round(10000 / value) / 100}%`) });
  const canCount = (value: number) => current() && Number.isInteger(value) && value >= 1 && value <= 6 &&
    applyColumnsPreset(store.canvas.codec, preset(value))(store.canvas.view.state);
  const changeCount = (raw: string) => {
    const value = Number(raw);
    if (value === count || !canCount(value)) return;
    run(applyColumnsPreset(store.canvas.codec, preset(value)), [], __("Columns.Count"));
  };
  const countDisabled = !Array.from({ length: 6 }, (_, index) => index + 1).some(value => value !== count && canCount(value));
  const width = typeof node.attrs.width === "string" ? node.attrs.width : "";
  const changeWidth = (value: string | null) => {
    if (value !== null && !/^(?:0|(?:\d+(?:\.\d+)?|\.\d+)(?:px|%|em|rem|vw|vh))$/.test(value)) return;
    change({ width: value });
  };
  return <>
    <div class="npe-navigation-query-tabs" role="tablist" aria-label={definition.title}>
      {["settings", "styles"].map(value => <button type="button" key={value} role="tab" id={`${prefix}-tab-${value}`}
        aria-selected={tab === value} aria-controls={`${prefix}-${value}`} tabIndex={tab === value ? 0 : -1}
        onClick={() => setTab(value)} onKeyDown={event => {
          if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
          event.preventDefault();
          const next = event.key === "Home" ? "settings" : event.key === "End" ? "styles" : value === "settings" ? "styles" : "settings";
          setTab(next); document.getElementById(`${prefix}-tab-${next}`)?.focus();
        }}><WpIcon name={value === "settings" ? "cog" : "styles"} /><span class="np-sr">{__(value === "settings" ? "Cover.Settings" : "Cover.Styles")}</span></button>)}
    </div>
    <div role="tabpanel" id={`${prefix}-${tab}`} aria-labelledby={`${prefix}-tab-${tab}`}>
      {tab === "settings" && <QuerySection title={__("Cover.Settings")} menu={[
        { items: parent ? [{ id: "stack", label: __("Columns.StackOnMobile"), checked: node.attrs.isStackedOnMobile !== false,
          disabled: !can(["isStackedOnMobile"]), onSelect: () => change({ isStackedOnMobile: node.attrs.isStackedOnMobile === false }) }]
          : [{ id: "width", label: __("Common.Width"), disabled: !can(["width"]) || !width, onSelect: () => change({ width: null }), shortcut: __("Common.Reset") }] },
      ]}>
        {parent ? <>
          <div class="npe-layout__field">
            <label for={`${prefix}-count`}>{__("Columns.Count")}</label>
            <input type="range" aria-label={__("Columns.Count")} min={1} max={6} step={1} value={count} disabled={countDisabled}
              onInput={event => changeCount(event.currentTarget.value)} />
            <input type="number" id={`${prefix}-count`} aria-label={__("Columns.Count")} min={1} max={6} step={1} value={count} disabled={countDisabled}
              onInput={event => changeCount(event.currentTarget.value)} />
          </div>
          <ToggleControl id={`${prefix}-stack`} label={__("Columns.StackOnMobile")} value={node.attrs.isStackedOnMobile !== false}
            disabled={!can(["isStackedOnMobile"])} onChange={value => change({ isStackedOnMobile: value })} />
        </> : <>
          <div class="npe-layout__field">
            <label for={`${prefix}-width`}>{__("Common.Width")}</label>
            <UnitInput id={`${prefix}-width`} label={__("Common.Width")} value={width} icon="stretch-full-width"
              disabled={!can(["width"])} onChange={changeWidth} />
          </div>
          <SelectControl id={`${prefix}-vertical-align`} label={__("GroupLayout.Alignment")} value={node.attrs.verticalAlign || "top"}
            options={["top", "center", "bottom", "stretch"].map(value => ({ value, label: value === "stretch" ? __("GroupLayout.StretchItems") : enumLabel("verticalAlign", value) }))}
            disabled={!can(["verticalAlign"])} onChange={value => change({ verticalAlign: value })} />
        </>}
      </QuerySection>}
      <SupportsPanels store={store} node={node} definition={definition} palette={store.palette} prefix={prefix} sidebar
        section={tab === "settings" ? "advanced" : "styles"} announce={announce}
        onChange={(name, value) => change({ [name]: value })} onChangeMany={change} />
    </div>
  </>;
}

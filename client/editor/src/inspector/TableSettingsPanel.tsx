/** 表格分组与列宽的设置共用画布命令，每次修改只写入一个历史事务。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import type { Command } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { toggleHeaderSection, toggleFooter, toggleFixedLayout, resetTableSettings } from "../canvas/table";
import { tableFooterCount, tableHeaderRows } from "../schema/canvas";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { ToggleControl } from "./controls";
import { QuerySection } from "./query/QueryPanel";
import { SupportsPanels } from "./supports";
import "./NavigationQueryTitlePanel.css";

export function TableSettingsPanel({ store, node, definition, prefix, announce }: {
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
  const canRun = (command: Command) => current() && command(store.canvas.view.state);
  const run = (command: Command, label: string) => {
    if (!canRun(command)) return;
    const view = store.canvas.view;
    if (command(view.state, tr => view.dispatch(closeHistory(tr)))) {
      view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
      announce(label);
    }
  };
  const change = (patch: Readonly<Record<string, unknown>>) => {
    if (!current() || !Object.keys(patch).every(key => key in node.attrs && !bindingsOf(node)[key])) return;
    const view = store.canvas.view;
    setBlockAttrs(patch)(view.state, tr => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const headers = tableHeaderRows(node);
  const fields = [
    { key: "hasFixedLayout", label: __("Table.FixedWidth"), value: node.attrs.hasFixedLayout === true, defaultValue: true, command: toggleFixedLayout },
    { key: "hasHeader", label: __("Table.HeaderSection"), value: headers > 0, defaultValue: false, command: toggleHeaderSection },
    { key: "footerRowCount", label: __("Table.FooterSection"), value: tableFooterCount(node.attrs.footerRowCount, node.childCount, headers) > 0, defaultValue: false, command: toggleFooter },
  ];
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
        { items: fields.map(field => {
          const atDefault = field.value === field.defaultValue;
          return { id: field.key, label: field.label, checked: atDefault ? true : undefined,
            accessibleWhenDisabled: true, disabled: atDefault || !canRun(field.command),
            shortcut: atDefault ? undefined : __("Common.Reset"), onSelect: () => run(field.command, field.label) };
        }) },
        { items: [{ id: "reset-all", label: __("GallerySettings.ResetAll"), disabled: !canRun(resetTableSettings),
          onSelect: () => run(resetTableSettings, __("GallerySettings.ResetAll")) }] },
      ]}>
        {fields.map(field => <ToggleControl key={field.key} id={`${prefix}-${field.key}`} label={field.label}
          value={field.value} disabled={!canRun(field.command)} onChange={() => run(field.command, field.label)} />)}
      </QuerySection>}
      <SupportsPanels store={store} node={node} definition={definition} palette={store.palette} prefix={prefix} sidebar
        section={tab === "settings" ? "advanced" : "styles"} announce={announce}
        onChange={(name, value) => change({ [name]: value })} onChangeMany={change} />
    </div>
  </>;
}

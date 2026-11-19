/** 日期归档复用原生设置顺序与工具面板的逐项重置、显隐。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { SelectControl, ToggleControl } from "./controls";
import { QuerySection } from "./query/QueryPanel";
import { SupportsPanels } from "./supports";
import "./CategoriesPanel.css";

const defaults = { displayAsDropdown: false, showLabel: true, showPostCounts: false, type: "monthly" };
type Field = keyof typeof defaults;

export function ArchivesPanel({ store, node, definition, prefix, sidebar, announce }: {
  readonly store: EditorStore; readonly node: Node; readonly definition: BlockDefinition;
  readonly prefix: string; readonly sidebar: boolean; readonly announce: (text: string) => void;
}) {
  const [tab, setTab] = useState("settings");
  const [hidden, setHidden] = useState<readonly Field[]>([]);
  const fields: { key: Field; label: string }[] = [
    { key: "displayAsDropdown", label: __("ArchivesBlock.DisplayDropdown") },
    ...(node.attrs.displayAsDropdown ? [{ key: "showLabel" as const, label: __("ArchivesBlock.ShowLabel") }] : []),
    { key: "showPostCounts", label: __("ArchivesBlock.ShowCounts") },
    { key: "type", label: __("ArchivesBlock.GroupBy") },
  ];
  const can = (patch: Readonly<Record<string, unknown>>) => {
    const view = store.canvas.view;
    return !view.isDestroyed && view.editable && findById(view.state.doc, String(node.attrs.id))?.node === node
      && blockTarget(view.state)?.node === node
      && Object.keys(patch).every(key => key in node.attrs && !bindingsOf(node)[key]);
  };
  const change = (patch: Readonly<Record<string, unknown>>) => {
    if (!can(patch) || Object.entries(patch).every(([key, value]) => node.attrs[key] === value)) return;
    const view = store.canvas.view;
    setBlockAttrs(patch)(view.state, tr => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const groups = [
    { value: "yearly", label: __("ArchivesBlock.Year") },
    { value: "monthly", label: __("ArchivesBlock.Month") },
    { value: "weekly", label: __("ArchivesBlock.Week") },
    { value: "daily", label: __("ArchivesBlock.Day") },
  ];
  return <>
    <div class="npe-categories-tabs" role="tablist" aria-label={definition.title}>
      {["settings", "styles"].map(value => <button type="button" key={value} role="tab" id={`${prefix}-tab-${value}`}
        aria-selected={tab === value} aria-controls={`${prefix}-${value}`} tabIndex={tab === value ? 0 : -1}
        onClick={() => setTab(value)} onKeyDown={event => {
          if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
          event.preventDefault();
          const next = event.key === "Home" ? "settings" : event.key === "End" ? "styles" : value === "settings" ? "styles" : "settings";
          setTab(next); document.getElementById(`${prefix}-tab-${next}`)?.focus();
        }}><WpIcon name={value === "settings" ? "settings" : "styles"} /><span class="np-sr">{__(value === "settings" ? "Cover.Settings" : "Cover.Styles")}</span></button>)}
    </div>
    <div role="tabpanel" id={`${prefix}-${tab}`} aria-labelledby={`${prefix}-tab-${tab}`}>
      {tab === "settings" && <QuerySection title={__("Cover.Settings")} menu={[
        { items: fields.map(({ key, label }) => ({ id: key, label, checked: !hidden.includes(key),
          disabled: !can({ [key]: defaults[key] }),
          shortcut: node.attrs[key] !== defaults[key] ? __("Common.Reset") : undefined,
          onSelect: () => {
            if (!hidden.includes(key)) change({ [key]: defaults[key] });
            setHidden(hidden.includes(key) ? hidden.filter(item => item !== key) : [...hidden, key]);
          } })) },
        { items: [{ id: "reset-all", label: __("GallerySettings.ResetAll"), disabled: !can(defaults), onSelect: () => { change(defaults); setHidden([]); } }] },
      ]}>
        {fields.filter(({ key }) => !hidden.includes(key)).map(({ key, label }) => key === "type"
          ? <SelectControl segmented={false} id={`${prefix}-${key}`} label={label} value={String(node.attrs.type)}
            options={groups.some(group => group.value === node.attrs.type) ? groups : [{ value: String(node.attrs.type), label: String(node.attrs.type) }, ...groups]}
            disabled={!can({ type: node.attrs.type })} onChange={type => { if (groups.some(group => group.value === type)) change({ type }); }} />
          : <ToggleControl id={`${prefix}-${key}`} label={label} value={node.attrs[key] === true}
            disabled={!can({ [key]: node.attrs[key] })} onChange={value => change({ [key]: value })} />)}
      </QuerySection>}
      <SupportsPanels store={store} node={node} definition={definition} palette={store.palette} prefix={prefix} sidebar={sidebar}
        section={tab === "settings" ? "advanced" : "styles"} announce={announce}
        onChange={(name, value) => change({ [name]: value })} onChangeMany={change} />
    </div>
  </>;
}

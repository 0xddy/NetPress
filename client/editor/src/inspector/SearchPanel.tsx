/** 搜索块设置与样式；未知导入值保留到用户主动修改。 */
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
import "./NavigationQueryTitlePanel.css";

export const searchPositions = () => [
  { value: "button-outside", label: __("SearchBlock.ButtonOutside") },
  { value: "button-inside", label: __("SearchBlock.ButtonInside") },
  { value: "no-button", label: __("SearchBlock.NoButton") },
  { value: "button-only", label: __("SearchBlock.ButtonOnly") },
];
export function SearchPanel({ store, node, definition, prefix, sidebar, announce }: {
  readonly store: EditorStore; readonly node: Node; readonly definition: BlockDefinition;
  readonly prefix: string; readonly sidebar: boolean; readonly announce: (text: string) => void;
}) {
  const [tab, setTab] = useState("settings");
  const [hidden, setHidden] = useState<readonly string[]>([]);
  const defaults: Record<string, unknown> = { showLabel: true, buttonPosition: "button-outside", buttonUseIcon: false, width: undefined, widthUnit: undefined };
  const labels: Record<string, string> = { showLabel: __("SearchBlock.ShowLabel"), buttonPosition: __("SearchBlock.ButtonPosition"), buttonUseIcon: __("SearchBlock.UseIcon"), width: __("SearchBlock.Width") };
  const keys = ["showLabel", "buttonPosition", ...(node.attrs.buttonPosition === "no-button" ? [] : ["buttonUseIcon"]), "width"];
  const names = (key: string) => key === "width" ? ["width", "widthUnit"] : [key];
  const can = (keys: readonly string[]) => {
    const view = store.canvas.view;
    return !view.isDestroyed && view.editable && findById(view.state.doc, String(node.attrs.id))?.node === node
      && blockTarget(view.state)?.node === node && keys.every(key => key in node.attrs && !bindingsOf(node)[key]);
  };
  const change = (patch: Readonly<Record<string, unknown>>) => {
    if (!can(Object.keys(patch)) || Object.entries(patch).every(([key, value]) => value === node.attrs[key])) return;
    const view = store.canvas.view;
    setBlockAttrs(patch)(view.state, tr => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const position = String(node.attrs.buttonPosition), unit = String(node.attrs.widthUnit ?? "px"), tag = String(node.attrs.tagName ?? "");
  const positions = searchPositions();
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
        { items: keys.map(key => ({ id: key, label: labels[key]!, checked: !hidden.includes(key), disabled: !can(names(key)),
          shortcut: names(key).some(name => node.attrs[name] !== (defaults[name] ?? null)) ? __("Common.Reset") : undefined,
          onSelect: () => { if (!hidden.includes(key)) change(Object.fromEntries(names(key).map(name => [name, defaults[name]]))); setHidden(hidden.includes(key) ? hidden.filter(item => item !== key) : [...hidden, key]); } })) },
        { items: [{ id: "reset-all", label: __("GallerySettings.ResetAll"), disabled: !can(Object.keys(defaults)), onSelect: () => change(defaults) }] },
      ]}>
        {!hidden.includes("showLabel") && <ToggleControl id={`${prefix}-showLabel`} label={labels.showLabel!} value={!!node.attrs.showLabel} disabled={!can(["showLabel"])} onChange={showLabel => change({ showLabel })} />}
        {!hidden.includes("buttonPosition") && <SelectControl segmented={false} id={`${prefix}-buttonPosition`} label={labels.buttonPosition!} value={position}
          options={positions.some(item => item.value === position) ? positions : [{ value: position, label: position }, ...positions]}
          disabled={!can(["buttonPosition"])} onChange={buttonPosition => change({ buttonPosition })} />}
        {position !== "no-button" && !hidden.includes("buttonUseIcon") && <ToggleControl id={`${prefix}-buttonUseIcon`} label={labels.buttonUseIcon!} value={!!node.attrs.buttonUseIcon} disabled={!can(["buttonUseIcon"])} onChange={buttonUseIcon => change({ buttonUseIcon })} />}
        {!hidden.includes("width") && <fieldset disabled={!can(names("width"))}>
          <label for={`${prefix}-width`}>{labels.width}</label>
          <input id={`${prefix}-width`} type="number" min={unit === "%" ? 0 : 220} max={unit === "%" ? 100 : undefined} step="1" value={node.attrs.width ?? ""}
            onInput={event => { const value = event.currentTarget.value; change(value === "" ? { width: undefined, widthUnit: undefined } : { width: Math.max(unit === "%" ? 0 : 220, unit === "%" ? Math.min(100, Number(value)) : Number(value)), widthUnit: unit }); }} />
          <select aria-label={__("SearchBlock.Width")} value={unit} onChange={event => { const widthUnit = event.currentTarget.value; change({ widthUnit, width: widthUnit === "%" ? 50 : 350 }); }}>
            {!["px", "%"].includes(unit) && <option value={unit}>{unit}</option>}<option value="px">px</option><option value="%">%</option>
          </select>
          <div role="group" aria-label={__("SearchBlock.PercentageWidth")}>
            {[25, 50, 75, 100].map(width => <button key={width} type="button" aria-pressed={unit === "%" && node.attrs.width === width} onClick={() => change({ width, widthUnit: "%" })}>{width}%</button>)}
          </div>
        </fieldset>}
      </QuerySection>}
      <SupportsPanels store={store} node={node} definition={definition} palette={store.palette} prefix={prefix} sidebar={sidebar}
        section={tab === "settings" ? "advanced" : "styles"} announce={announce}
        onChange={(name, value) => change({ [name]: value })} onChangeMany={change}
        advancedContent={<SelectControl segmented={false} id={`${prefix}-tagName`} label={__("SearchBlock.HtmlElement")} value={tag}
          options={[...(!["", "search", "form"].includes(tag) ? [{ value: tag, label: tag }] : []), { value: "", label: __("SearchBlock.ThemeDefault") }, { value: "search", label: "<search>" }, { value: "form", label: "<form>" }]}
          disabled={!can(["tagName"])} onChange={tagName => change({ tagName })} />} />
    </div>
  </>;
}

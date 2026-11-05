/** 登录区块只编辑显示选项，画布中的登出文字不可修改。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { ToggleControl } from "./controls";
import { QuerySection } from "./query/QueryPanel";
import { SupportsPanels } from "./supports";
import "./NavigationQueryTitlePanel.css";

export function LoginOutPanel({ store, node, definition, prefix, sidebar, announce, beforeAdvanced }: {
  readonly store: EditorStore; readonly node: Node; readonly definition: BlockDefinition;
  readonly prefix: string; readonly sidebar: boolean; readonly announce: (text: string) => void;
  readonly beforeAdvanced?: ComponentChildren;
}) {
  const [tab, setTab] = useState("settings");
  const [hidden, setHidden] = useState<readonly string[]>([]);
  const defaults = { displayLoginAsForm: false, redirectToCurrent: true };
  const keys = ["displayLoginAsForm", "redirectToCurrent"] as const;
  const labels = { displayLoginAsForm: __("Loginout.DisplayAsForm"), redirectToCurrent: __("Loginout.RedirectCurrent") };
  const can = (names: readonly string[]) => {
    const view = store.canvas.view;
    return !view.isDestroyed && view.editable && findById(view.state.doc, String(node.attrs.id))?.node === node
      && blockTarget(view.state)?.node === node && names.every(name => name in node.attrs && !bindingsOf(node)[name]);
  };
  const change = (patch: Readonly<Record<string, unknown>>) => {
    if (!can(Object.keys(patch)) || Object.entries(patch).every(([key, value]) => JSON.stringify(value) === JSON.stringify(node.attrs[key]))) return;
    const view = store.canvas.view;
    setBlockAttrs(patch)(view.state, tr => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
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
        { items: keys.map(key => ({ id: key, label: labels[key], checked: !hidden.includes(key), disabled: !can([key]),
          shortcut: node.attrs[key] !== defaults[key] ? __("Common.Reset") : undefined,
          onSelect: () => { if (!hidden.includes(key)) change({ [key]: defaults[key] }); setHidden(hidden.includes(key) ? hidden.filter(item => item !== key) : [...hidden, key]); } })) },
        { items: [{ id: "reset-all", label: __("GallerySettings.ResetAll"), disabled: !can(keys) || keys.every(key => node.attrs[key] === defaults[key]), onSelect: () => change(defaults) }] },
      ]}>
        {keys.filter(key => !hidden.includes(key)).map(key => <ToggleControl key={key} id={`${prefix}-${key}`} label={labels[key]}
          value={!!node.attrs[key]} disabled={!can([key])} onChange={value => change({ [key]: value })} />)}
      </QuerySection>}
      <SupportsPanels store={store} node={node} definition={definition} palette={store.palette} prefix={prefix} sidebar={sidebar}
        section={tab === "settings" ? "advanced" : "styles"} announce={announce} beforeAdvanced={beforeAdvanced}
        onChange={(name, value) => change({ [name]: value })} onChangeMany={change} />
    </div>
  </>;
}

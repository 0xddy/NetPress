/** 相邻文章与查询标题使用原生设置面板；动态标题内容始终只读。 */
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { useEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import type { EditorStore } from "../ui/store";
import { ToggleGroupControl } from "../app/sidebar/controls/controls";
import { SelectControl, ToggleControl } from "./controls";
import { QuerySection } from "./query/QueryPanel";
import { SupportsPanels } from "./supports";
import "./NavigationQueryTitlePanel.css";

interface Taxonomy { readonly name: string; readonly label: string; readonly isPublic: boolean }
interface ContentType { readonly name: string; readonly taxonomies: readonly Taxonomy[] }

export function NavigationQueryTitlePanel({ store, node, definition, prefix, sidebar, announce, beforeAdvanced }: {
  readonly store: EditorStore; readonly node: Node; readonly definition: BlockDefinition;
  readonly prefix: string; readonly sidebar: boolean; readonly announce: (text: string) => void;
  readonly beforeAdvanced?: ComponentChildren;
}) {
  const navigation = definition.name === "core/post-navigation-link";
  const [tab, setTab] = useState("settings");
  const [hidden, setHidden] = useState<readonly string[]>([]);
  const [types, setTypes] = useState<readonly ContentType[]>([]);
  const [typeStatus, setTypeStatus] = useState("loading");
  const apiBase = store.context?.apiBase;
  useEffect(() => {
    if (!navigation || apiBase === undefined) return;
    const controller = new AbortController();
    setTypeStatus("loading");
    void fetch(`${apiBase.replace(/\/+$/, "")}/types/`, {
      credentials: "same-origin", headers: { Accept: "application/json" }, signal: controller.signal,
    }).then(async response => {
      if (!response.ok) throw new Error("types");
      const body = await response.json() as { types: ContentType[] };
      if (!controller.signal.aborted) { setTypes(body.types); setTypeStatus("ready"); }
    }).catch(() => { if (!controller.signal.aborted) setTypeStatus("error"); });
    return () => controller.abort();
  }, [apiBase, navigation]);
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
  const variations = sidebar && navigation ? ["previous", "next"].flatMap(type => {
    const variation = definition.variations?.find(item => item.attributes.type === type);
    if (!variation) return [];
    const title = variation.title;
    return [{ value: type, icon: variation.icon ?? type,
      label: node.attrs.type === type ? title : sprintf(__("PostNavigation.TransformTo"), title) }];
  }) : [];
  const queryKey = node.attrs.type === "search" ? "showSearchTerm" : "showPrefix";
  const labels: Record<string, string> = {
    showTitle: __("PostNavigation.ShowTitle"), linkLabel: __("PostNavigation.LinkLabel"), arrow: __("PostNavigation.Arrow"),
    [queryKey]: (node.attrs.type === "search" ? __("QueryTitle.ShowSearchTerm") : (node.attrs.type === "post-type" ? __("QueryTitle.ShowPostTypeLabel") : __("QueryTitle.ShowPrefix"))),
  };
  const defaults: Record<string, unknown> = navigation ? { showTitle: false, linkLabel: false, arrow: "none" } : { [queryKey]: true };
  const keys = navigation ? ["showTitle", ...(node.attrs.showTitle ? ["linkLabel"] : []), "arrow"] : [queryKey];
  const plugins = store.canvas.plugins;
  const contentType = (plugins?.preview.getContext?.() ?? plugins?.host)?.contentType;
  const taxonomies = types.find(type => type.name === contentType)?.taxonomies.filter(taxonomy => taxonomy.isPublic) ?? [];
  const supported = navigation || ["archive", "search", "post-type"].includes(String(node.attrs.type));
  return <>
    {variations.length === 2 && <fieldset disabled={!can(["type"])} class="npe-navigation-variations">
      <ToggleGroupControl label={__("PostNavigation.TransformToVariation")} value={String(node.attrs.type)}
        options={variations} onChange={type => change({ type })} />
    </fieldset>}
    <div class="npe-navigation-query-tabs" role="tablist" aria-label={definition.title}>
      {["settings", "styles"].map(value => <button type="button" key={value} role="tab" id={`${prefix}-tab-${value}`}
        aria-selected={tab === value} aria-controls={`${prefix}-${value}`} tabIndex={tab === value ? 0 : -1}
        onClick={() => setTab(value)} onKeyDown={event => {
          if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
          event.preventDefault();
          const next = event.key === "Home" ? "settings" : event.key === "End" ? "styles" : value === "settings" ? "styles" : "settings";
          setTab(next); document.getElementById(`${prefix}-tab-${next}`)?.focus();
        }}><WpIcon name={value === "settings" ? "cog" : "styles"} /><span class="np-sr">{(value === "settings" ? __("Cover.Settings") : __("Cover.Styles"))}</span></button>)}
    </div>
    <div role="tabpanel" id={`${prefix}-${tab}`} aria-labelledby={`${prefix}-tab-${tab}`}>
      {tab === "settings" && (supported ? <QuerySection title={__("Cover.Settings")} menu={[
        { items: keys.map(key => ({ id: key, label: labels[key]!, checked: !hidden.includes(key), disabled: !can([key]),
          onSelect: () => { if (!hidden.includes(key)) change({ [key]: defaults[key] }); setHidden(hidden.includes(key) ? hidden.filter(item => item !== key) : [...hidden, key]); } })) },
        { items: [{ id: "reset-all", label: __("GallerySettings.ResetAll"), disabled: !can(Object.keys(defaults)), onSelect: () => change(defaults) }] },
      ]}>
        {keys.filter(key => !hidden.includes(key)).map(key => key === "arrow" ? <div key={key}>
          <fieldset disabled={!can([key])} class="npe-navigation-arrow"><ToggleGroupControl label={labels[key]!} hideLabel={false} isBlock
            value={String(node.attrs.arrow)} options={[{ value: "none", label: __("PostNavigation.None") }, { value: "arrow", label: __("PostNavigation.Arrow") }, { value: "chevron", label: __("PostNavigation.Chevron") }]}
            onChange={value => change({ arrow: value })} /></fieldset><p class="npe-sb-help">{__("PostNavigation.ArrowHelp")}</p>
        </div> : <ToggleControl key={key} id={`${prefix}-${key}`} label={labels[key]!} value={!!node.attrs[key]}
          disabled={!can([key])} onChange={value => change({ [key]: value })}
          {...(key === "showTitle" ? { help: __("PostNavigation.ShowTitleHelp") } : {})} />)}
      </QuerySection> : <p role="alert">{__("QueryTitle.UnsupportedType")}</p>)}
      <SupportsPanels store={store} node={node} definition={definition} palette={store.palette} prefix={prefix} sidebar={sidebar}
        section={tab === "settings" ? "advanced" : "styles"} announce={announce} beforeAdvanced={beforeAdvanced}
        onChange={(name, value) => change({ [name]: value })} onChangeMany={change}
        advancedContent={navigation ? <SelectControl segmented={false} id={`${prefix}-taxonomy`} label={__("PostNavigation.Taxonomy")}
          value={node.attrs.taxonomy ?? ""} disabled={!can(["taxonomy"]) || typeStatus !== "ready"}
          options={[{ value: "", label: __("PostNavigation.Unfiltered") },
            ...(node.attrs.taxonomy && !taxonomies.some(item => item.name === node.attrs.taxonomy) ? [{ value: String(node.attrs.taxonomy), label: String(node.attrs.taxonomy) }] : []),
            ...taxonomies.map(item => ({ value: item.name, label: item.label }))]}
          onChange={value => { if (!value || taxonomies.some(item => item.name === value)) change({ taxonomy: value }); }} /> : undefined} />
    </div>
  </>;
}

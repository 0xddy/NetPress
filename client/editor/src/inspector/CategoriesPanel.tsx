/** 术语列表设置复用原生的条件控件与逐项重置。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useRef, useState } from "preact/hooks";
import type { ComponentChildren } from "preact";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { findById } from "../serialize/ids";
import { useTermsList } from "../terms-list";
import type { EditorStore } from "../ui/store";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { SelectControl, ToggleControl } from "./controls";
import { SupportsPanels } from "./supports";
import "./CategoriesPanel.css";

const defaults = {
  taxonomy: "category",
  displayAsDropdown: false,
  showLabel: true,
  showPostCounts: false,
  showOnlyTopLevel: false,
  showEmpty: false,
  showHierarchy: false,
};
export function CategoriesPanel({
  store,
  node,
  definition,
  prefix,
  sidebar,
  announce,
  beforeAdvanced,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix: string;
  readonly sidebar: boolean;
  readonly announce: (text: string) => void;
  readonly beforeAdvanced?: ComponentChildren;
}) {
  const [tab, setTab] = useState<"settings" | "styles">("settings");
  const heading = useRef<HTMLDivElement>(null);
  const attrs = node.attrs;
  const { data, taxonomies } = useTermsList(
    store.canvas.view,
    String(attrs.taxonomy || "category"),
  );
  const hierarchical = taxonomies.items.find((item) => item.name === attrs.taxonomy)?.hierarchical;
  const can = (patch: Readonly<Record<string, unknown>>) => {
    const view = store.canvas.view,
      found = findById(view.state.doc, String(attrs.id));
    return !!(
      view.editable &&
      found &&
      found.node === node &&
      blockTarget(view.state)?.node.attrs.id === attrs.id &&
      Object.keys(patch).every((key) => key in found.node.attrs && !bindingsOf(found.node)[key])
    );
  };
  const change = (patch: Readonly<Record<string, unknown>>) => {
    if (!can(patch)) return;
    const view = store.canvas.view;
    if (Object.entries(patch).every(([key, value]) => node.attrs[key] === value)) return;
    setBlockAttrs(patch)(view.state, (tr) => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const fields: { key: keyof typeof defaults; label: string }[] = [
    ...(taxonomies.status === "ready"
      ? [{ key: "taxonomy" as const, label: __("TermsList.Taxonomy") }]
      : []),
    { key: "displayAsDropdown", label: __("TermsList.Dropdown") },
    ...(attrs.displayAsDropdown
      ? [{ key: "showLabel" as const, label: __("TermsList.ShowLabel") }]
      : []),
    { key: "showPostCounts", label: __("TermsList.ShowCounts") },
    ...(hierarchical
      ? [{ key: "showOnlyTopLevel" as const, label: __("TermsList.TopLevel") }]
      : []),
    { key: "showEmpty", label: __("TermsList.ShowEmpty") },
    ...(hierarchical && !attrs.showOnlyTopLevel
      ? [{ key: "showHierarchy" as const, label: __("TermsList.Hierarchy") }]
      : []),
  ];
  const reset = (patch: Readonly<Record<string, unknown>>) => {
    change(patch);
    heading.current?.querySelector<HTMLButtonElement>("button")?.focus();
  };
  return (
    <>
      <div class="npe-categories-tabs" role="tablist" aria-label={definition.title}>
        {(["settings", "styles"] as const).map((value) => (
          <button
            type="button"
            role="tab"
            id={`${prefix}-tab-${value}`}
            aria-selected={tab === value}
            aria-controls={`${prefix}-${value}`}
            onClick={() => setTab(value)}
          >
            <WpIcon name={value === "settings" ? "settings" : "styles"} />
            <span class="np-sr">
              {value === "settings" ? __("Cover.Settings") : __("Cover.Styles")}
            </span>
          </button>
        ))}
      </div>
      <div role="tabpanel" id={`${prefix}-${tab}`} aria-labelledby={`${prefix}-tab-${tab}`}>
        {tab === "settings" && (
          <section class="npe-categories-settings" aria-label={__("Cover.Settings")}>
            <div class="npe-categories-settings__heading" ref={heading}>
              <h2>{__("Cover.Settings")}</h2>
              <DropdownMenu
                icon="more-vertical"
                label={__("GallerySettings.Options")}
                toggleProps={{ size: "small" }}
                groups={[
                  {
                    label: __("Cover.Settings"),
                    items: fields.map(({ key, label }) => ({
                      id: key,
                      label,
                      checked: attrs[key] === defaults[key] ? true : undefined,
                      shortcut: attrs[key] !== defaults[key] ? __("Common.Reset") : undefined,
                      disabled: attrs[key] === defaults[key] || !can({ [key]: defaults[key] }),
                      accessibleWhenDisabled: true,
                      onSelect: () => reset({ [key]: defaults[key] }),
                    })),
                  },
                  {
                    items: [
                      {
                        id: "reset-all",
                        label: __("GallerySettings.ResetAll"),
                        disabled:
                          !can(defaults) ||
                          Object.entries(defaults).every(([key, value]) => attrs[key] === value),
                        onSelect: () => reset(defaults),
                      },
                    ],
                  },
                ]}
              />
            </div>
            {taxonomies.status !== "ready" && (
              <p role={taxonomies.status === "error" ? "alert" : "status"}>
                {__(taxonomies.status === "error" ? "TermsList.LoadError" : "TermsList.Loading")}
                {taxonomies.status === "error" && (
                  <button type="button" onClick={() => data.retry(String(attrs.taxonomy))}>
                    {__("Preview.Retry")}
                  </button>
                )}
              </p>
            )}
            <div class="npe-categories-settings__fields">
              {fields.map(({ key, label }) =>
                key === "taxonomy" ? (
                  <SelectControl
                    segmented={false}
                    id={`${prefix}-${key}`}
                    label={label}
                    value={String(attrs[key])}
                    options={taxonomies.items.map((item) => ({
                      value: item.name,
                      label: item.label,
                    }))}
                    disabled={!can({ [key]: attrs[key] })}
                    onChange={(value) => {
                      if (taxonomies.items.some((item) => item.name === value))
                        change({ [key]: value });
                    }}
                  />
                ) : (
                  <ToggleControl
                    id={`${prefix}-${key}`}
                    label={label}
                    value={attrs[key] === true}
                    disabled={!can({ [key]: attrs[key] })}
                    onChange={(value) => change({ [key]: value })}
                  />
                ),
              )}
            </div>
          </section>
        )}
        <SupportsPanels
          store={store}
          node={node}
          definition={definition}
          palette={store.palette}
          prefix={prefix}
          sidebar={sidebar}
          section={tab === "settings" ? "advanced" : "styles"}
          announce={announce}
          beforeAdvanced={beforeAdvanced}
          onChange={(name, value) => change({ [name]: value })}
          onChangeMany={change}
        />
      </div>
    </>
  );
}

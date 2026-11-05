/** 社交图标原生设置、颜色与高级链接关系。 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import type { ComponentChildren } from "preact";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import type { EditorStore } from "../ui/store";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { SelectControl, TextControl, ToggleControl } from "./controls";
import { ColorRow } from "./colors/ColorRow";
import { horizontalOptions } from "./layout/group-layout";
import { layoutPatch } from "../schema/layout";
import { SupportsPanels } from "./supports";
import "./RssPanel.css";
export function SocialLinksPanel({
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
  const attrs = node.attrs;
  const parent = definition.name === "core/social-links";
  const can = (patch: Readonly<Record<string, unknown>>) =>
    !store.canvas.view.isDestroyed &&
    store.canvas.view.editable &&
    blockTarget(store.canvas.view.state)?.node === node &&
    Object.keys(patch).every((key) => key in attrs && !bindingsOf(node)[key]);
  const change = (patch: Readonly<Record<string, unknown>>) => {
    if (
      !can(patch) ||
      Object.entries(patch).every(
        ([key, value]) => JSON.stringify(attrs[key] ?? null) === JSON.stringify(value ?? null),
      )
    )
      return;
    const view = store.canvas.view;
    setBlockAttrs(patch)(view.state, (tr) => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const defaults = parent
    ? { size: null, showLabels: false, openInNewTab: false }
    : { label: null };
  const items = parent
    ? [
        { key: "size", label: __("SocialLinks.Size"), value: null },
        { key: "showLabels", label: __("SocialLinks.ShowText"), value: false },
        { key: "openInNewTab", label: __("SocialLinks.NewTab"), value: false },
      ]
    : [{ key: "label", label: __("SocialLinks.Text"), value: null }];
  return (
    <>
      {parent && (
        <div class="npe-rss-tabs" role="tablist" aria-label={definition.title}>
          {(["settings", "styles"] as const).map((value) => (
            <button
              type="button"
              role="tab"
              aria-selected={tab === value}
              onClick={() => setTab(value)}
            >
              <WpIcon name={value === "settings" ? "settings" : "styles"} />
              <span class="np-sr">
                {__(value === "settings" ? "Cover.Settings" : "Cover.Styles")}
              </span>
            </button>
          ))}
        </div>
      )}
      <div role="tabpanel">
        {tab === "settings" && (
          <section class="npe-rss-settings">
            <div class="npe-rss-settings__heading">
              <h2>{__("Cover.Settings")}</h2>
              <DropdownMenu
                icon="more-vertical"
                label={__("GallerySettings.Options")}
                groups={[
                  {
                    items: items.map((item) => ({
                      id: item.key,
                      label: item.label,
                      shortcut: __("Common.Reset"),
                      disabled: !can({ [item.key]: item.value }),
                      onSelect: () => change({ [item.key]: item.value }),
                    })),
                  },
                  {
                    items: [
                      {
                        id: "reset-all",
                        label: __("GallerySettings.ResetAll"),
                        disabled: !can(defaults),
                        onSelect: () => change(defaults),
                      },
                    ],
                  },
                ]}
              />
            </div>
            <div class="npe-rss-settings__fields">
              {parent ? (
                <>
                  <SelectControl
                    id={`${prefix}-size`}
                    label={__("SocialLinks.Size")}
                    value={String(attrs.size ?? "")}
                    disabled={!can({ size: null })}
                    options={[
                      { value: "", label: __("Common.Default") },
                      { value: "has-small-icon-size", label: __("SocialLinks.Small") },
                      { value: "has-normal-icon-size", label: __("SocialLinks.Normal") },
                      { value: "has-large-icon-size", label: __("SocialLinks.Large") },
                      { value: "has-huge-icon-size", label: __("SocialLinks.Huge") },
                    ]}
                    onChange={(value) => change({ size: value || null })}
                  />
                  {items.slice(1).map((item) => (
                    <ToggleControl
                      id={`${prefix}-${item.key}`}
                      label={item.label}
                      value={attrs[item.key] === true}
                      disabled={!can({ [item.key]: false })}
                      onChange={(value) => change({ [item.key]: value })}
                    />
                  ))}
                </>
              ) : (
                <TextControl
                  id={`${prefix}-label`}
                  label={__("SocialLinks.Text")}
                  help={__("SocialLinks.TextHelp")}
                  value={String(attrs.label ?? "")}
                  disabled={!can({ label: null })}
                  onChange={(value) => {
                    if (value.length <= 1024) change({ label: value });
                  }}
                />
              )}
            </div>
          </section>
        )}
        {parent && tab === "styles" && (
          <section class="npe-rss-settings">
            {[
              "iconColor",
              ...(attrs.style === "logos-only" ||
              String(attrs.className ?? "").includes("is-style-logos-only")
                ? []
                : ["iconBackgroundColor"]),
            ].map((key) => {
              const custom = `custom${key[0]!.toUpperCase()}${key.slice(1)}`;
              return (
                <div>
                  <h3>
                    {__(
                      key === "iconColor" ? "SocialLinks.IconColor" : "SocialLinks.IconBackground",
                    )}
                  </h3>
                  <ColorRow
                    id={`${prefix}-${key}`}
                    preset={attrs[key] ?? null}
                    custom={attrs[custom] ?? attrs[`${key}Value`] ?? null}
                    palette={store.palette.colors}
                    disabled={!can({ [key]: null, [custom]: null, [`${key}Value`]: null })}
                    onChange={(preset, value) =>
                      change({
                        [key]: preset,
                        [custom]: value,
                        [`${key}Value`]: preset
                          ? (store.palette.colors.find((item) => item.slug === preset)?.value ??
                            null)
                          : value,
                      })
                    }
                  />
                </div>
              );
            })}
          </section>
        )}
        {parent && tab === "settings" && (
          <section class="npe-rss-settings">
            <h2>{__("LayoutPanel.Layout")}</h2>
            <div class="npe-rss-settings__fields">
              <SelectControl
                id={`${prefix}-justifyContent`}
                label={__("LayoutToolbar.ChangeItemsJustification")}
                value={String(attrs.layout?.justifyContent ?? "left")}
                options={horizontalOptions(attrs.layout?.orientation === "vertical")}
                disabled={!can({ layout: null })}
                onChange={(value) =>
                  change({ layout: layoutPatch(attrs.layout, { justifyContent: value }) })
                }
              />
              <SelectControl
                id={`${prefix}-orientation`}
                label={__("GroupLayout.Orientation")}
                value={attrs.layout?.orientation ?? "horizontal"}
                options={[
                  { value: "horizontal", label: __("SocialLinks.Horizontal") },
                  { value: "vertical", label: __("SocialLinks.Vertical") },
                ]}
                disabled={!can({ layout: null })}
                onChange={(value) =>
                  change({ layout: layoutPatch(attrs.layout, { orientation: value }) })
                }
              />
              <ToggleControl
                id={`${prefix}-wrap`}
                label={__("GroupLayout.Wrap")}
                value={attrs.layout?.flexWrap !== "nowrap"}
                disabled={!can({ layout: null })}
                onChange={(value) =>
                  change({
                    layout: layoutPatch(attrs.layout, { flexWrap: value ? "wrap" : "nowrap" }),
                  })
                }
              />
            </div>
          </section>
        )}
        <SupportsPanels
          store={store}
          node={node}
          definition={
            parent
              ? { ...definition, supports: { ...definition.supports, layout: false } }
              : definition
          }
          palette={store.palette}
          prefix={prefix}
          sidebar={sidebar}
          section={tab === "settings" ? "advanced" : "styles"}
          announce={announce}
          beforeAdvanced={beforeAdvanced}
          advancedContent={
            !parent && (
              <TextControl
                id={`${prefix}-rel`}
                label={__("Rss.LinkRelation")}
                help={__("Rss.LinkRelationHelp")}
                value={String(attrs.rel ?? "")}
                disabled={!can({ rel: null })}
                onChange={(value) => {
                  if (value.length <= 1024) change({ rel: value });
                }}
              />
            )
          }
          onChange={(key, value) => change({ [key]: value })}
          onChangeMany={change}
        />
      </div>
    </>
  );
}

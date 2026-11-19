/** 阅读时间只保存作者设置，计数由共用服务端预览提供。 */
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import type { ComponentChildren } from "preact";
import type { Node } from "prosemirror-model";
import { closeHistory } from "prosemirror-history";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { bindingsOf } from "../bindings/service";
import { blockTarget, setBlockAttrs } from "../canvas/blocks";
import { findById } from "../serialize/ids";
import type { BlockDefinition } from "../schema/definitions";
import type { EditorStore } from "../ui/store";
import { ToggleControl } from "./controls";
import { SupportsPanels } from "./supports";
import "./PostTimeToReadPanel.css";

export function PostTimeToReadPanel({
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
  const [shown, setShown] = useState(true);
  const can = (keys: readonly string[]) => {
    const view = store.canvas.view;
    return (
      !view.isDestroyed &&
      view.editable &&
      findById(view.state.doc, String(node.attrs.id))?.node === node &&
      blockTarget(view.state)?.node === node &&
      keys.every((key) => key in node.attrs && !bindingsOf(node)[key])
    );
  };
  const change = (patch: Readonly<Record<string, unknown>>) => {
    if (
      !can(Object.keys(patch)) ||
      Object.entries(patch).every(
        ([key, value]) => JSON.stringify(value) === JSON.stringify(node.attrs[key]),
      )
    )
      return;
    const view = store.canvas.view;
    setBlockAttrs(patch)(view.state, (tr) => view.dispatch(closeHistory(tr)));
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  };
  const time = node.attrs.displayMode === "time";
  const label = __("PostTimeToRead.DisplayAsRange");
  return (
    <>
      <div class="npe-post-time-variations" role="group" aria-label={definition.title}>
        {(definition.variations ?? []).map((variation) => {
          const active = node.attrs.displayMode === variation.attributes.displayMode;
          const actionLabel = active
            ? variation.title
            : sprintf(__("PostNavigation.TransformTo"), variation.title);
          return (
            <button
              key={variation.name}
              type="button"
              class="np-icon-btn"
              title={actionLabel}
              aria-label={actionLabel}
              aria-pressed={active}
              disabled={!can(["displayMode"])}
              onClick={() => change({ displayMode: variation.attributes.displayMode })}
            >
              <WpIcon name={variation.icon ?? definition.icon} />
            </button>
          );
        })}
      </div>
      {time && (
        <div class="npe-post-time-tabs" role="tablist" aria-label={definition.title}>
          {(["settings", "styles"] as const).map((value) => (
            <button
              key={value}
              type="button"
              role="tab"
              id={`${prefix}-tab-${value}`}
              aria-selected={tab === value}
              aria-controls={`${prefix}-${value}`}
              tabIndex={tab === value ? 0 : -1}
              onClick={() => setTab(value)}
              onKeyDown={(event) => {
                if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
                event.preventDefault();
                const next =
                  event.key === "Home"
                    ? "settings"
                    : event.key === "End"
                      ? "styles"
                      : value === "settings"
                        ? "styles"
                        : "settings";
                setTab(next);
                document.getElementById(`${prefix}-tab-${next}`)?.focus();
              }}
            >
              <WpIcon name={value === "settings" ? "cog" : "styles"} />
              <span class="np-sr">
                {value === "settings" ? __("Cover.Settings") : __("Cover.Styles")}
              </span>
            </button>
          ))}
        </div>
      )}
      <div
        role={time ? "tabpanel" : undefined}
        id={time ? `${prefix}-${tab}` : undefined}
        aria-labelledby={time ? `${prefix}-tab-${tab}` : undefined}
      >
        {time && tab === "settings" && (
          <section class="npe-post-time-settings" aria-label={__("Cover.Settings")}>
            <div class="npe-post-time-settings__heading">
              <h2>{__("Cover.Settings")}</h2>
              <DropdownMenu
                icon="more-vertical"
                label={__("GallerySettings.Options")}
                toggleProps={{ size: "small" }}
                groups={[
                  {
                    label: __("Cover.Settings"),
                    items: [
                      {
                        id: "range",
                        label,
                        checked: shown,
                        shortcut: !node.attrs.displayAsRange ? __("Common.Reset") : undefined,
                        disabled: !can(["displayAsRange"]),
                        onSelect: () => {
                          if (shown) change({ displayAsRange: true });
                          setShown(!shown);
                        },
                      },
                    ],
                  },
                  {
                    items: [
                      {
                        id: "reset-all",
                        label: __("GallerySettings.ResetAll"),
                        disabled: !can(["displayAsRange"]) || node.attrs.displayAsRange === true,
                        onSelect: () => change({ displayAsRange: true }),
                      },
                    ],
                  },
                ]}
              />
            </div>
            {shown && (
              <ToggleControl
                id={`${prefix}-display-as-range`}
                label={label}
                value={!!node.attrs.displayAsRange}
                disabled={!can(["displayAsRange"])}
                onChange={(value) => change({ displayAsRange: value })}
              />
            )}
          </section>
        )}
        <SupportsPanels
          store={store}
          node={node}
          definition={definition}
          palette={store.palette}
          prefix={prefix}
          sidebar={sidebar}
          section={time ? (tab === "settings" ? "advanced" : "styles") : undefined}
          announce={announce}
          beforeAdvanced={beforeAdvanced}
          onChange={(name, value) => change({ [name]: value })}
          onChangeMany={change}
        />
      </div>
    </>
  );
}

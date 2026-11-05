import { __, WpIcon } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import type { BlockDefinition } from "../schema/definitions";
import type { EditorStore } from "../ui/store";
import { canChangeIcon, changeIcon } from "../toolbar/IconToolbar";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { TextControl } from "./controls";
import { SupportsPanels } from "./supports";
import "./ReadMorePanel.css";

/** 图标正常模式提供 Label 设置，原生内容模式等待编辑器公共能力。 */
export function IconPanel({
  store,
  node,
  definition,
  prefix,
  sidebar,
  announce,
}: {
  readonly store: EditorStore;
  readonly node: Node;
  readonly definition: BlockDefinition;
  readonly prefix: string;
  readonly sidebar: boolean;
  readonly announce: (text: string) => void;
}) {
  const [tab, setTab] = useState<"settings" | "styles">("settings");
  const disabled = !canChangeIcon(store, node, { ariaLabel: node.attrs.ariaLabel });
  const reset = () => changeIcon(store, node, { ariaLabel: null });
  return (
    <>
      <div class="npe-read-more-tabs" role="tablist" aria-label={definition.title}>
        {(["settings", "styles"] as const).map((value) => (
          <button
            type="button"
            role="tab"
            id={`${prefix}-icon-tab-${value}`}
            tabIndex={tab === value ? 0 : -1}
            aria-selected={tab === value}
            aria-controls={`${prefix}-icon-${value}`}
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
              document.getElementById(`${prefix}-icon-tab-${next}`)?.focus();
            }}
          >
            <WpIcon name={value === "settings" ? "settings" : "styles"} />
            <span class="np-sr">
              {__(value === "settings" ? "Cover.Settings" : "Cover.Styles")}
            </span>
          </button>
        ))}
      </div>
      <div
        role="tabpanel"
        id={`${prefix}-icon-${tab}`}
        aria-labelledby={`${prefix}-icon-tab-${tab}`}
      >
        {tab === "settings" && node.attrs.icon && (
          <section class="npe-content-boundary-settings" aria-label={__("Cover.Settings")}>
            <div class="npe-content-boundary-settings__heading">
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
                        id: "label",
                        label: __("IconBlock.Label"),
                        checked: node.attrs.ariaLabel ? undefined : true,
                        shortcut: node.attrs.ariaLabel ? __("Common.Reset") : undefined,
                        disabled: disabled || !node.attrs.ariaLabel,
                        accessibleWhenDisabled: true,
                        onSelect: reset,
                      },
                    ],
                  },
                  {
                    items: [
                      {
                        id: "reset-all",
                        label: __("BindingsPanel.ResetAll"),
                        disabled: disabled || !node.attrs.ariaLabel,
                        onSelect: reset,
                      },
                    ],
                  },
                ]}
              />
            </div>
            <TextControl
              id={`${prefix}-ariaLabel`}
              label={__("IconBlock.Label")}
              help={__("IconBlock.LabelHelp")}
              value={String(node.attrs.ariaLabel ?? "")}
              disabled={disabled}
              onChange={(value) => {
                if (value.length <= 4096) changeIcon(store, node, { ariaLabel: value });
              }}
            />
          </section>
        )}
        <SupportsPanels
          store={store}
          definition={definition}
          node={node}
          palette={store.palette}
          prefix={prefix}
          sidebar={sidebar}
          section={tab === "settings" ? "advanced" : "styles"}
          announce={announce}
          onChange={(name, value) => changeIcon(store, node, { [name]: value })}
          onChangeMany={(patch) => changeIcon(store, node, patch)}
        />
      </div>
    </>
  );
}

import { __, sprintf } from "@netpress/editor-sdk";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { bindingsOf } from "../bindings/service";
import type { SupportsPanelsProps } from "./supports";
import { SpacingRow } from "./spacing/DimensionsPanel";

export function SpacerSettings({ node, palette, store, onChangeMany }: SupportsPanelsProps) {
  const bindings = bindingsOf(node);
  const readonly = store?.canvas.view.editable === false;
  const disabled = readonly || !!bindings.height;
  const raw = typeof node.attrs.height === "string" ? node.attrs.height : "100px";
  const resetHeight = node.attrs.height !== "100px" && !bindings.height;
  const resetWidth = node.attrs.width != null && !bindings.width;
  const preset = /^var:preset\|spacing\|([a-z0-9-]+)$/.exec(raw)?.[1] ?? null;
  return (
    <section class="npe-dimensions">
      <div class="npe-dimensions__heading">
        <h2>{__("Navigation.Settings")}</h2>
        <DropdownMenu
          icon="more-vertical"
          label={__("Spacer.SettingsOptions")}
          toggleProps={{ size: "small" }}
          groups={[
            {
              items: [
                {
                  id: "height",
                  label: __("Spacer.Height"),
                  checked: resetHeight ? undefined : true,
                  ariaLabel: resetHeight
                    ? sprintf(__("DimensionsPanel.Reset"), __("Spacer.Height"))
                    : __("Spacer.Height"),
                  shortcut: resetHeight ? __("ColorRow.Reset") : undefined,
                  disabled: disabled || !resetHeight,
                  onSelect: () => onChangeMany({ height: "100px" }, true),
                },
                {
                  id: "reset",
                  label: __("BindingsPanel.ResetAll"),
                  disabled: readonly || (!resetHeight && !resetWidth),
                  onSelect: () =>
                    onChangeMany(
                      {
                        ...(resetHeight ? { height: "100px" } : {}),
                        ...(resetWidth ? { width: null } : {}),
                      },
                      true,
                    ),
                },
              ],
            },
          ]}
        />
      </div>
      <fieldset class="npe-spacing-control npe-minimum-control npe-spacer-height-control">
        <legend>{__("Spacer.Height")}</legend>
        <div class="npe-spacing-control__rows">
          <SpacingRow
            kind="spacerHeight"
            value={{ preset, custom: preset ? null : raw }}
            presets={palette.spacing}
            disabled={disabled}
            onChange={(value) => {
              if (!disabled)
                onChangeMany({
                  height: value.preset
                    ? `var:preset|spacing|${value.preset}`
                    : (value.custom ?? "100px"),
                });
            }}
          />
        </div>
      </fieldset>
    </section>
  );
}

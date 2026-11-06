/** 网格父布局按旧手动状态显示列行，默认新网格显示列宽和填充。 */
import { useState } from "preact/hooks";
import { __, sprintf } from "@netpress/editor-sdk";
import { DropdownMenu } from "../../app/components/DropdownMenu";
import { ToggleControl } from "../../app/sidebar/controls/controls";
import { bindingsOf } from "../../bindings/service";
import { layoutBindingBlocked, layoutPatch } from "../../schema/layout";
import { layoutRecord } from "./group-layout";
import type { LayoutPanelProps } from "./types";

const WIDTH = /^(\d+(?:\.\d+)?|\.\d+)(px|rem|em)$/;
export function GridLayoutPanel({
  disabled: readOnly = false,
  node,
  prefix,
  onChange,
  announce,
}: LayoutPanelProps) {
  const layout = layoutRecord(node.attrs.layout);
  const manual = layout.isManualPlacement === true;
  const disabled = readOnly || layoutBindingBlocked("layout", bindingsOf(node));
  const [showFill, setShowFill] = useState<boolean | null>(null);
  const [emptyUnit, setEmptyUnit] = useState("rem");
  const fillVisible = !manual && (showFill ?? layout.autoFit != null);
  const count =
    typeof layout.columnCount === "number" &&
    Number.isInteger(layout.columnCount) &&
    layout.columnCount > 0
      ? layout.columnCount
      : "";
  const minimum =
    typeof layout.minimumColumnWidth === "string"
      ? layout.minimumColumnWidth
      : count === ""
        ? "12rem"
        : "";
  const parsed = WIDTH.exec(minimum);
  const unit = parsed?.[2] ?? emptyUnit;
  const quantity = parsed?.[1] ?? "";
  const max = unit === "px" ? 600 : 38;
  const patch = (value: Parameters<typeof layoutPatch>[1], separate = false) => {
    if (!disabled) onChange({ layout: layoutPatch(layout, value) }, separate);
  };
  const columnsChanged =
    (layout.columnCount ?? (manual ? 3 : undefined)) !== (manual ? 3 : undefined) ||
    layout.rowCount != null;
  const fields = [
    {
      name: "columnCount" as const,
      label: __("GridLayout.ColumnsAndRows"),
      changed: columnsChanged,
      reset: { columnCount: manual ? 3 : null, rowCount: manual ? 1 : null },
    },
    ...(!manual
      ? [
          {
            name: "minimumColumnWidth" as const,
            label: __("GridLayout.MinimumColumnWidth"),
            changed: layout.minimumColumnWidth != null,
            reset: { minimumColumnWidth: null },
          },
        ]
      : []),
  ];
  const range = (
    label: string,
    value: number,
    minimum: number,
    maximum: number,
    change: (value: number) => void,
  ) => (
    <div
      class="npe-spacing-row__range"
      style={{
        "--npe-spacing-progress": `${Math.max(0, Math.min(100, ((value - minimum) / (maximum - minimum)) * 100))}%`,
      }}
    >
      <input
        type="range"
        aria-label={label}
        min={minimum}
        max={maximum}
        step="1"
        value={Math.min(maximum, Math.max(minimum, value))}
        disabled={disabled}
        onInput={(event) => {
          if (!disabled) change(Number(event.currentTarget.value));
        }}
      />
    </div>
  );
  return (
    <section class="npe-layout npe-layout--grid" aria-labelledby={`${prefix}-layout-heading`}>
      <div class="npe-layout__heading">
        <h2 id={`${prefix}-layout-heading`}>{__("LayoutPanel.Layout")}</h2>
        <DropdownMenu
          key={disabled ? "disabled" : "editable"}
          icon="more-vertical"
          label={__("LayoutPanel.LayoutOptions")}
          toggleProps={{ size: "small", disabled }}
          groups={[
            {
              label: __("LayoutPanel.Layout"),
              items: [
                ...fields.map((field) => ({
                  id: field.name,
                  label: field.label,
                  ariaLabel: field.changed
                    ? sprintf(__("GridLayout.ResetOption"), field.label)
                    : field.label,
                  checked: field.changed ? undefined : true,
                  shortcut: field.changed ? __("ColorRow.Reset") : undefined,
                  disabled: disabled || !field.changed,
                  closeOnSelect: false,
                  onSelect: () => patch(field.reset, true),
                })),
                ...(!manual
                  ? [
                      {
                        id: "autoFit",
                        label: __("GridLayout.FillAvailableSpace"),
                        ariaLabel: sprintf(
                          fillVisible ? __("BindingsPanel.HideAndReset") : __("BindingsPanel.Show"),
                          __("GridLayout.FillAvailableSpace"),
                        ),
                        checked: fillVisible,
                        disabled,
                        closeOnSelect: false,
                        onSelect: () => {
                          if (disabled) return;
                          setShowFill(!fillVisible);
                          if (fillVisible) patch({ autoFit: null }, true);
                          else
                            announce(
                              sprintf(
                                __("LayoutPanel.IsNowVisible"),
                                __("GridLayout.FillAvailableSpace"),
                              ),
                            );
                        },
                      },
                    ]
                  : []),
              ],
            },
            {
              items: [
                {
                  id: "reset",
                  label: __("BindingsPanel.ResetAll"),
                  disabled:
                    disabled ||
                    (!manual &&
                      !columnsChanged &&
                      layout.minimumColumnWidth == null &&
                      layout.autoFit == null &&
                      !fillVisible),
                  closeOnSelect: false,
                  onSelect: () => {
                    if (!disabled) {
                      patch(
                        {
                          columnCount: null,
                          rowCount: null,
                          isManualPlacement: null,
                          minimumColumnWidth: null,
                          autoFit: null,
                        },
                        true,
                      );
                      setShowFill(false);
                      announce(__("LayoutPanel.AllOptionsReset"));
                    }
                  },
                },
              ],
            },
          ]}
        />
      </div>
      <div
        class={manual ? "npe-layout__grid-row" : undefined}
        style={manual ? { alignItems: "stretch" } : { display: "contents" }}
      >
        <div class="npe-layout__field">
          <label for={`${prefix}-columns`}>
            {manual ? __("GridLayout.Columns") : __("GridLayout.MaximumColumns")}
          </label>
          <div class="npe-layout__grid-row">
            <div class="npe-spacing-row__unit-input">
              <input
                id={`${prefix}-columns`}
                type="number"
                aria-label={__("GridLayout.Columns")}
                min="1"
                step="1"
                value={count}
                disabled={disabled}
                onInput={(event) => {
                  const value = event.currentTarget.value;
                  if (value === "" || value === "0") patch({ columnCount: manual ? 1 : null });
                  else if (Number.isInteger(Number(value)) && Number(value) >= 1)
                    patch({ columnCount: Number(value) });
                }}
              />
            </div>
            {!manual &&
              range(__("GridLayout.Columns"), Number(count || 1), 1, 16, (value) =>
                patch({ columnCount: value }),
              )}
          </div>
        </div>
        {manual ? (
          <div class="npe-layout__field" style={{ flex: 1, minWidth: 0 }}>
            <label for={`${prefix}-rows`}>{__("Common.Rows")}</label>
            <div class="npe-spacing-row__unit-input">
              <input
                id={`${prefix}-rows`}
                type="number"
                aria-label={__("Common.Rows")}
                min="1"
                step="1"
                value={
                  typeof layout.rowCount === "number" && layout.rowCount > 0 ? layout.rowCount : ""
                }
                disabled={disabled}
                onInput={(event) => {
                  const value = event.currentTarget.value;
                  if (value === "" || value === "0") patch({ rowCount: 1 });
                  else if (Number.isInteger(Number(value)) && Number(value) >= 1)
                    patch({ rowCount: Number(value) });
                }}
              />
            </div>
          </div>
        ) : (
          <div class="npe-layout__field">
            <label for={`${prefix}-minimum-column`}>{__("GridLayout.MinimumColumnWidth")}</label>
            <div class="npe-layout__grid-row">
              <div class="npe-spacing-row__unit-input">
                {minimum && !parsed ? (
                  <input
                    id={`${prefix}-minimum-column`}
                    type="text"
                    aria-label={__("GridLayout.MinimumColumnWidth")}
                    value={minimum}
                    disabled={disabled}
                    onInput={(event) => {
                      const value = event.currentTarget.value;
                      if (value === "") patch({ minimumColumnWidth: null });
                      else if (Number.isFinite(Number(value)) && Number(value) >= 0)
                        patch({ minimumColumnWidth: `${value}${unit}` });
                    }}
                  />
                ) : (
                  <input
                    id={`${prefix}-minimum-column`}
                    type="number"
                    aria-label={__("GridLayout.MinimumColumnWidth")}
                    value={quantity}
                    min="0"
                    step="1"
                    disabled={disabled}
                    onInput={(event) => {
                      const value = event.currentTarget.value;
                      if (value === "") patch({ minimumColumnWidth: null });
                      else if (Number.isFinite(Number(value)) && Number(value) >= 0)
                        patch({ minimumColumnWidth: `${value}${unit}` });
                    }}
                  />
                )}
                <select
                  aria-label={__("UnitInput.SelectUnit")}
                  value={unit}
                  disabled={disabled}
                  onChange={(event) => {
                    if (disabled) return;
                    const next = event.currentTarget.value;
                    setEmptyUnit(next);
                    if (parsed) {
                      // WordPress 的 px、em、rem 单位转换使用 16px 基准，保留非整数值。
                      const value =
                        (Number(quantity) * (unit === "px" ? 1 : 16)) / (next === "px" ? 1 : 16);
                      patch({ minimumColumnWidth: `${Number(value.toFixed(4))}${next}` });
                    }
                  }}
                >
                  {["px", "rem", "em"].map((item) => (
                    <option value={item} key={item}>
                      {item}
                    </option>
                  ))}
                </select>
              </div>
              {range(__("GridLayout.MinimumColumnWidth"), Number(quantity || 0), 0, max, (value) =>
                patch({ minimumColumnWidth: `${value}${unit}` }),
              )}
            </div>
            <p class="npe-layout__grid-help">{__("GridLayout.MinimumWidthHelp")}</p>
          </div>
        )}
      </div>
      {fillVisible && (
        <ToggleControl
          label={__("GridLayout.FillAvailableSpace")}
          checked={layout.autoFit === true}
          disabled={disabled}
          help={__("GridLayout.FillAvailableSpaceHelp")}
          onChange={(checked) => patch({ autoFit: checked ? true : null })}
        />
      )}
    </section>
  );
}

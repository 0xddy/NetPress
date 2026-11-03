import { __ } from "@netpress/editor-sdk";
import type { Node } from "prosemirror-model";
import { ToggleGroupControl } from "../app/sidebar/controls/controls";
import { LengthControl } from "./typography/TypographyPanel";

/** 直接父 Flex 的主轴尺寸；与区块自身的 width/height 独立保存。 */
export function FlexItemControl({
  node,
  vertical,
  disabled,
  onChange,
}: {
  node: Node;
  vertical: boolean;
  disabled: boolean;
  onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
}) {
  const current =
    node.attrs.flexItem && typeof node.attrs.flexItem === "object" ? node.attrs.flexItem : {};
  const mode = current.selfStretch || "fit";
  const label = vertical ? __("Spacer.Height") : __("Common.Width");
  const options = [
    { value: "fit", label: __("FlexItem.Fit") },
    { value: "fill", label: __("FlexItem.Fill") },
    { value: "fixed", label: __("FlexItem.Fixed") },
    { value: "fixedNoShrink", label: __("FlexItem.FixedNoShrink") },
  ];
  const help =
    mode === "fill"
      ? __("FlexItem.FillHelp")
      : mode === "fixed"
        ? vertical
          ? __("FlexItem.FixedHeightHelp")
          : __("FlexItem.FixedWidthHelp")
        : mode === "fixedNoShrink"
          ? vertical
            ? __("FlexItem.FixedNoShrinkHeightHelp")
            : __("FlexItem.FixedNoShrinkWidthHelp")
          : __("FlexItem.FitHelp");
  return (
    <fieldset class="npe-spacing-control npe-flex-item" aria-label={label} disabled={disabled}>
      <legend>{label}</legend>
      <ToggleGroupControl
        class="npe-flex-item__modes"
        label={label}
        value={mode}
        options={options}
        isBlock
        onChange={(value) => {
          if (!disabled)
            onChange(
              {
                flexItem: {
                  ...current,
                  selfStretch: value,
                  flexSize: value === "fit" || value === "fill" ? null : (current.flexSize ?? null),
                },
              },
              true,
            );
        }}
      />
      <p class="np-help">{help}</p>
      {(mode === "fixed" || mode === "fixedNoShrink") && (
        <LengthControl
          id={`npe-flex-${node.attrs.id}`}
          label={label}
          value={typeof current.flexSize === "string" ? current.flexSize : ""}
          disabled={disabled}
          spacing
          allowedUnits={["px", "%", "em", "rem", "vw", "vh"]}
          onChange={(value) => {
            if (!disabled && (value === null || !value.startsWith("-")))
              onChange({ flexItem: { ...current, flexSize: value } });
          }}
        />
      )}
    </fieldset>
  );
}

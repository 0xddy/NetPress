/** 段落缩进复用 SDK 的数字草稿、步进与拖动，空单位仅保留在本地。 */
import { useState } from "preact/hooks";
import { __, NumberControl } from "@netpress/editor-sdk";

export function TextIndentControl({
  id,
  label,
  value,
  disabled,
  onChange,
}: {
  readonly id: string;
  readonly label: string;
  readonly value: string;
  readonly disabled: boolean;
  readonly onChange: (value: string | null) => void;
}) {
  const [emptyUnit, setEmptyUnit] = useState("px");
  const parsed = /^(-?(?:\d+(?:\.\d+)?|\.\d+))(px|em|rem|ch|%|vw|vh)?$/.exec(value);
  const quantity = parsed ? Number(parsed[1]) : null;
  const unit = parsed?.[2] ?? emptyUnit;
  return (
    <div class="npe-typography__indent">
      <div class="npe-typography__unit-input">
        <NumberControl
          id={id}
          label={label}
          value={quantity}
          min={0}
          step={unit === "px" ? 1 : ["em", "rem", "ch"].includes(unit) ? 0.01 : 0.1}
          disabled={disabled}
          onChange={(next) => {
            setEmptyUnit(unit);
            onChange(next === null ? null : `${next}${unit}`);
          }}
        />
        <select
          aria-label={__("UnitInput.SelectUnit")}
          value={unit}
          disabled={disabled}
          onChange={(event) => {
            const next = event.currentTarget.value;
            setEmptyUnit(next);
            if (quantity !== null) onChange(`${quantity}${next}`);
          }}
        >
          {["px", "em", "rem", "ch", "%", "vw", "vh"].map((item) => (
            <option key={item} value={item}>
              {item}
            </option>
          ))}
        </select>
      </div>
      <input
        class="npe-typography__range"
        type="range"
        aria-label={label}
        min={0}
        max={unit === "px" ? 100 : 10}
        step={unit === "px" ? 1 : 0.1}
        value={quantity ?? 0}
        disabled={disabled}
        onInput={(event) => onChange(`${event.currentTarget.value}${unit}`)}
      />
    </div>
  );
}

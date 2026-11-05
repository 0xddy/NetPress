/** 两端字号只同步单位，保留各自数值与未提交的输入草稿。 */
import { __ } from "@netpress/editor-sdk";
import { useEffect, useRef, useState } from "preact/hooks";

// 与原生 useCustomUnits 的内置顺序一致，主题只负责缩小可选集合。
export const TAG_CLOUD_UNITS: readonly string[] = [
  "px",
  "%",
  "em",
  "rem",
  "vw",
  "vh",
  "vmin",
  "vmax",
  "ch",
  "ex",
  "cm",
  "mm",
  "in",
  "pc",
  "pt",
  "svw",
  "svh",
  "svi",
  "svb",
  "svmin",
  "lvw",
  "lvh",
  "lvi",
  "lvb",
  "lvmin",
  "dvw",
  "dvh",
  "dvi",
  "dvb",
  "dvmin",
  "dvmax",
  "svmax",
  "lvmax",
];

export function tagCloudQuantity(value: string) {
  const match = /^(\d+(?:\.\d+)?|\.\d+)([%a-z]+)$/i.exec(value);
  return { number: match ? Number(match[1]) : 8, unit: match?.[2] ?? "pt" };
}

export function TagCloudFontSize({
  id,
  label,
  value,
  units,
  disabled,
  onChange,
}: {
  readonly id: string;
  readonly label: string;
  readonly value: string;
  readonly units: readonly string[];
  readonly disabled: boolean;
  readonly onChange: (value: string) => void;
}) {
  const parsed = tagCloudQuantity(value);
  const quantity = {
    ...parsed,
    unit: TAG_CLOUD_UNITS.includes(parsed.unit) ? parsed.unit : (units[0] ?? "pt"),
  };
  const unitSelect = useRef<HTMLSelectElement>(null);
  const step = ["em", "rem", "ch", "ex"].includes(quantity.unit)
    ? 0.01
    : ["cm", "in"].includes(quantity.unit)
      ? 0.001
      : quantity.unit === "%" ||
          quantity.unit === "mm" ||
          /^(?:s|l|d)?v(?:w|h|min|max|i|b)$/.test(quantity.unit)
        ? 0.1
        : 1;
  const [draft, setDraft] = useState(String(quantity.number));
  useEffect(() => setDraft(String(tagCloudQuantity(value).number)), [value]);
  const valid = (raw: string) =>
    raw.trim() !== "" && Number.isFinite(Number(raw)) && Number(raw) >= 0.1 && Number(raw) <= 100;
  const edit = (raw: string) => {
    if (disabled) return;
    setDraft(raw);
    if (valid(raw)) onChange(`${Number(raw)}${quantity.unit}`);
  };
  // 原生以 min 为步进基准，提交和旋转都先对齐步长再截断范围。
  const normalize = (number: number, increment = step) => {
    const tare = 0.1 % increment ? 0.1 : 0;
    const precision = Math.max(1, String(increment).split(".")[1]?.length ?? 0);
    const rounded = Number(
      (Math.round((number - tare) / increment) * increment + tare).toFixed(precision),
    );
    return Math.min(100, Math.max(0.1, rounded));
  };
  const commit = () => {
    if (!disabled && valid(draft)) edit(String(normalize(Number(draft))));
  };
  const spin = (direction: number, shift: boolean) => {
    if (disabled || !valid(draft)) return;
    const increment = step * (shift ? 10 : 1);
    edit(String(normalize(Number(draft) + direction * increment, increment)));
  };
  return (
    <div class="np-field npe-tag-cloud-font">
      <label class="np-label" for={id}>
        {label}
      </label>
      <div class="npe-tag-cloud-font__input">
        <input
          id={id}
          type="number"
          min="0.1"
          max="100"
          step={step}
          value={draft}
          disabled={disabled}
          aria-invalid={!valid(draft) || undefined}
          onInput={(event) => edit(event.currentTarget.value)}
          onBlur={commit}
          onKeyDown={(event) => {
            if (disabled) return;
            if (event.key === "ArrowUp" || event.key === "ArrowDown") {
              event.preventDefault();
              spin(event.key === "ArrowUp" ? 1 : -1, event.shiftKey);
            } else if (event.key === "Enter") {
              event.preventDefault();
              commit();
            } else if (
              !event.metaKey &&
              !event.ctrlKey &&
              event.key.length === 1 &&
              [...units, quantity.unit].some(
                (unit) => unit[0]?.toLowerCase() === event.key.toLowerCase(),
              )
            ) {
              unitSelect.current?.focus();
            }
          }}
          onWheel={(event) => {
            if (disabled || document.activeElement !== event.currentTarget || !event.deltaY) return;
            event.preventDefault();
            spin(event.deltaY < 0 ? 1 : -1, event.shiftKey);
          }}
        />
        <select
          ref={unitSelect}
          id={`${id}-unit`}
          aria-label={`${label} ${__("TagCloud.Unit")}`}
          value={quantity.unit}
          disabled={disabled}
          onChange={(event) => {
            if (disabled) return;
            const unit = event.currentTarget.value;
            if (units.includes(unit))
              onChange(`${valid(draft) ? Number(draft) : quantity.number}${unit}`);
          }}
        >
          {(units.includes(quantity.unit) ? units : [quantity.unit, ...units]).map((unit) => (
            <option key={unit} value={unit}>
              {unit}
            </option>
          ))}
        </select>
      </div>
    </div>
  );
}

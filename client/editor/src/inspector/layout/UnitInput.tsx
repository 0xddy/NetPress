/** 布局宽度输入，沿用尺寸数值框的单位与拖动行为。 */
import { useRef, useState } from "preact/hooks";
import type { TargetedPointerEvent } from "preact";
import { __, WpIcon } from "@netpress/editor-sdk";
const UNITS = ["px", "%", "em", "rem", "vw", "vh"];
const LENGTH = /^(-?(?:\d+(?:\.\d+)?|\.\d+))(px|%|em|rem|vw|vh)?$/;
export function UnitInput({
  id,
  label,
  value,
  icon,
  disabled,
  onChange,
}: {
  readonly id: string;
  readonly label: string;
  readonly value: string;
  readonly icon: string;
  readonly disabled: boolean;
  readonly onChange: (value: string | null) => void;
}) {
  const [emptyUnit, setEmptyUnit] = useState("px");
  const drag = useRef<{ id: number; y: number; value: number; active: boolean } | null>(null);
  const raw = value;
  const parsed = LENGTH.exec(raw);
  const quantity = parsed?.[1] ?? raw;
  const unit = parsed?.[2] ?? emptyUnit;
  const step = unit === "em" || unit === "rem" ? 0.01 : 1;
  const commit = (text: string) => {
    if (!disabled && (text === "" || LENGTH.test(text))) onChange(text || null);
  };
  const increment = (number: number) => commit(String(Math.round(number * 100) / 100) + unit);
  const finish = (event: TargetedPointerEvent<HTMLInputElement>) => {
    if (drag.current?.id !== event.pointerId) return;
    drag.current = null;
    if (event.currentTarget.hasPointerCapture(event.pointerId))
      event.currentTarget.releasePointerCapture(event.pointerId);
  };
  return (
    <div class="npe-layout__unit npe-spacing-row__unit-input">
      <WpIcon name={icon} />
      {raw !== "" && !parsed ? (
        <input
          type="text"
          id={id}
          aria-label={label}
          value={raw}
          disabled={disabled}
          onInput={(event) => commit(event.currentTarget.value)}
        />
      ) : (
        <input
          type="number"
          id={id}
          aria-label={label}
          value={quantity}
          step={step}
          disabled={disabled}
          onInput={(event) => {
            const input = event.currentTarget;
            if (input.validity.badInput) return;
            commit(input.value === "" ? "" : `${input.value}${unit}`);
          }}
          onKeyDown={(event) => {
            if (event.key !== "ArrowUp" && event.key !== "ArrowDown") return;
            if (raw !== "" && !parsed) return;
            event.preventDefault();
            increment(
              Number(quantity || 0) +
                (event.key === "ArrowUp" ? 1 : -1) * step * (event.shiftKey ? 10 : 1),
            );
          }}
          onPointerDown={(event) => {
            if (
              event.button !== 0 ||
              event.isPrimary === false ||
              disabled ||
              (raw !== "" && !parsed)
            )
              return;
            drag.current = {
              id: event.pointerId,
              y: event.clientY,
              value: Number(quantity || 0),
              active: false,
            };
            event.currentTarget.setPointerCapture(event.pointerId);
          }}
          onPointerMove={(event) => {
            const start = drag.current;
            if (!start || start.id !== event.pointerId) return;
            let distance = start.y - event.clientY;
            if (!start.active) {
              if (Math.abs(distance) < 10) return;
              start.active = true;
              distance -= Math.sign(distance) * 10;
            }
            event.preventDefault();
            start.y = event.clientY;
            if (!distance) return;
            start.value +=
              Math.ceil(Math.abs(distance)) *
              Math.sign(distance) *
              step *
              (event.shiftKey ? 10 : 1);
            increment(start.value);
          }}
          onPointerUp={finish}
          onPointerCancel={finish}
          onLostPointerCapture={finish}
        />
      )}
      <select
        aria-label={__("UnitInput.SelectUnit")}
        value={unit}
        disabled={disabled}
        onChange={(event) => {
          setEmptyUnit(event.currentTarget.value);
          if (parsed) commit(`${quantity}${event.currentTarget.value}`);
        }}
      >
        {UNITS.map((item) => (
          <option key={item} value={item}>
            {item}
          </option>
        ))}
      </select>
    </div>
  );
}

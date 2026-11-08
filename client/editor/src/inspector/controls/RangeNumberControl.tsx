import { NumberControl, type NumberControlProps } from "@netpress/editor-sdk";

interface RangeNumberControlProps extends NumberControlProps {
  readonly value: number;
  readonly min: number;
  readonly max: number;
}

/** 同一个整数设置可用滑杆或精确的数字输入调整。 */
export function RangeNumberControl(props: RangeNumberControlProps) {
  const { id, label, min, max, value, disabled, onChange } = props;
  return (
    <div class="npe-range-number">
      <label class="np-label" for={`${id}-range`}>
        {label}
      </label>
      <input
        id={`${id}-range`}
        type="range"
        min={min}
        max={max}
        step={1}
        value={value}
        disabled={disabled}
        onInput={(event) => onChange(event.currentTarget.valueAsNumber)}
      />
      <NumberControl {...props} step={1} />
    </div>
  );
}

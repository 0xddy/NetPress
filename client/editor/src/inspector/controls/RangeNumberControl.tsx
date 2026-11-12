import { NumberControl, type NumberControlProps } from "@netpress/editor-sdk";

interface RangeNumberControlProps extends NumberControlProps {
  readonly value: number | null;
  readonly min: number;
  readonly max: number;
  readonly initialValue?: number;
}

/** 同一个整数设置可用滑杆或精确的数字输入调整。 */
export function RangeNumberControl(props: RangeNumberControlProps) {
  const { initialValue, ...numberProps } = props;
  const { id, label, min, max, value, disabled, onChange } = numberProps;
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
        value={value ?? initialValue ?? min}
        disabled={disabled}
        onInput={(event) => onChange(event.currentTarget.valueAsNumber)}
      />
      <NumberControl {...numberProps} step={1} />
    </div>
  );
}

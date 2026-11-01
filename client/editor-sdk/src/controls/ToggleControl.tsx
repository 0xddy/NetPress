/**
 * 开关控件：boolean 属性。标签文字在开关里（E5 的 np-switch），所以外壳不再画 np-label。
 */
import { describedBy, FieldFrame } from "./FieldFrame.js";
import type { ToggleControlProps } from "./types.js";

/** 开关控件。 */
export function ToggleControl(props: ToggleControlProps) {
  const off = props.disabled === true;

  return (
    <FieldFrame id={props.id} help={props.help}>
      <label class={off ? "np-switch is-disabled" : "np-switch"}>
        <input
          id={props.id}
          type="checkbox"
          checked={props.value}
          disabled={off}
          aria-describedby={describedBy(props.id, props.help)}
          onChange={(event) => props.onChange(event.currentTarget.checked)}
        />
        <span class="np-switch__track"></span>
        <span class="np-switch__text">{props.label}</span>
      </label>
    </FieldFrame>
  );
}

/**
 * 选择控件：enum 属性。4 项以内（或要求 segmented）画分段按钮 np-seg，多了画下拉 np-select。
 * 分段是一组原生单选，左右键与选中由浏览器管。
 */
import { describedBy, FieldFrame } from "./FieldFrame.js";
import type { SelectControlProps } from "./types.js";

/** 画成分段按钮的上限。 */
const SEG_MAX = 4;

/** 选择控件。 */
export function SelectControl(props: SelectControlProps) {
  const seg = props.segmented ?? props.options.length <= SEG_MAX;
  const off = props.disabled === true;
  const described = describedBy(props.id, props.help);

  if (seg) {
    return (
      <FieldFrame id={props.id} label={props.label} help={props.help} htmlFor={false}>
        <div
          class="np-seg"
          role="radiogroup"
          aria-label={props.label}
          aria-describedby={described}
          aria-disabled={off ? "true" : undefined}
        >
          {props.options.map((option) => (
            <label key={option.value}>
              <input
                type="radio"
                name={props.id}
                value={option.value}
                checked={option.value === props.value}
                disabled={off}
                onChange={() => props.onChange(option.value)}
              />
              <span class="np-seg__item">{option.label}</span>
            </label>
          ))}
        </div>
      </FieldFrame>
    );
  }

  return (
    <FieldFrame id={props.id} label={props.label} help={props.help}>
      <select
        class="np-select np-select--sm"
        id={props.id}
        value={props.value}
        disabled={off}
        aria-describedby={described}
        onChange={(event) => props.onChange(event.currentTarget.value)}
      >
        {props.options.map((option) => (
          <option key={option.value} value={option.value}>
            {option.label}
          </option>
        ))}
      </select>
    </FieldFrame>
  );
}

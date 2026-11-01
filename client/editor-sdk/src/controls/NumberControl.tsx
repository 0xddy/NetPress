/**
 * 数字控件：integer / number 属性。清空给 null；越界或不是数字只显示错误，不提交。
 */
import { useEffect, useState } from "preact/hooks";
import { __, sprintf } from "../i18n.js";
import { describedBy, FieldFrame } from "./FieldFrame.js";
import type { NumberControlProps } from "./types.js";

/** 数字控件。 */
export function NumberControl(props: NumberControlProps) {
  const [draft, setDraft] = useState(text(props.value));
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    setDraft(text(props.value));
    setError(null);
  }, [props.value]);

  const edit = (next: string) => {
    setDraft(next);
    if (next.trim().length === 0) {
      setError(null);
      props.onChange(null);
      return;
    }
    const value = Number(next);
    if (!Number.isFinite(value)) {
      setError(__("NumberControl.EnterANumber"));
      return;
    }
    if (props.min !== undefined && value < props.min) {
      setError(sprintf(__("NumberControl.MustBeAtLeast"), props.min));
      return;
    }
    if (props.max !== undefined && value > props.max) {
      setError(sprintf(__("NumberControl.MustBeNoGreaterThan"), props.max));
      return;
    }
    setError(null);
    props.onChange(value);
  };

  return (
    <FieldFrame id={props.id} label={props.label} help={props.help} error={error}>
      <input
        class="np-input np-input--sm npe-num"
        id={props.id}
        type="number"
        value={draft}
        min={props.min}
        max={props.max}
        step={props.step}
        disabled={props.disabled === true}
        aria-invalid={error !== null ? "true" : undefined}
        aria-describedby={describedBy(props.id, props.help, error)}
        onInput={(event) => edit(event.currentTarget.value)}
      />
    </FieldFrame>
  );
}

/** 值变输入框里的字。 */
function text(value: number | null): string {
  return value === null ? "" : String(value);
}

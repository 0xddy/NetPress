/**
 * 数字控件：保留输入草稿，提交时按原生步长和边界规范化；可空、必填及拖动分别配置。
 */
import { useEffect, useRef, useState } from "preact/hooks";
import { __, sprintf } from "../i18n.js";
import { describedBy, FieldFrame } from "./FieldFrame.js";
import type { NumberControlProps } from "./types.js";

/** 数字控件。 */
export function NumberControl(props: NumberControlProps) {
  const [draft, setDraft] = useState(text(props.value));
  const [error, setError] = useState<string | null>(null);
  const current = useRef(props);
  const draftValue = useRef(draft);
  const emitted = useRef(props.value);
  const stopDrag = useRef<(() => void) | null>(null);
  current.current = props;

  useEffect(() => {
    setDraft(text(props.value));
    draftValue.current = text(props.value);
    emitted.current = props.value;
    setError(null);
  }, [props.value]);

  useEffect(() => {
    if (props.disabled || props.isDragEnabled === false) stopDrag.current?.();
  }, [props.disabled, props.isDragEnabled]);
  useEffect(() => () => stopDrag.current?.(), []);

  const publish = (value: number | null) => {
    if (emitted.current === value) return;
    emitted.current = value;
    if (current.current.value !== value) current.current.onChange(value);
  };
  const apply = (value: number | null) => {
    if (value !== null && !Number.isFinite(value)) return;
    draftValue.current = text(value);
    setDraft(draftValue.current);
    setError(null);
    publish(value);
  };
  const commit = () => {
    if (current.current.disabled) return;
    apply(
      draftValue.current.trim() === "" && !current.current.required
        ? null
        : constrain(number(draftValue.current), current.current),
    );
  };

  const edit = (next: string) => {
    if (current.current.disabled) return;
    draftValue.current = next;
    setDraft(next);
    if (next.trim().length === 0) {
      setError(null);
      if (!current.current.required) publish(null);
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
    publish(value);
  };

  const spin = (direction: number, shift: boolean) => {
    const options = current.current;
    const delta = increment(options, shift);
    const value =
      draftValue.current.trim() === "" ? constrain(0, options) : number(draftValue.current);
    apply(constrain(value + direction * delta, options, shift ? delta : undefined));
  };

  const beginDrag = (event: PointerEvent, element: HTMLInputElement) => {
    if (
      current.current.disabled ||
      current.current.isDragEnabled === false ||
      event.button !== 0 ||
      event.isPrimary === false
    )
      return;
    stopDrag.current?.();
    const view = element.ownerDocument.defaultView;
    if (!view) return;
    const direction = current.current.dragDirection ?? "n";
    const horizontal = direction === "e" || direction === "w";
    const rtl = horizontal && view.getComputedStyle(element).direction === "rtl";
    const factor = (direction === "n" || direction === "w" ? -1 : 1) * (rtl ? -1 : 1);
    const start = horizontal ? event.clientX : event.clientY;
    let threshold: number | null = null;
    let previous = 0;
    let dragging = false;
    const root = element.ownerDocument.documentElement;
    const cursor = root.style.cursor;
    const selection = root.style.userSelect;
    const stop = () => {
      view.removeEventListener("pointermove", move);
      view.removeEventListener("pointerup", end);
      view.removeEventListener("pointercancel", end);
      view.removeEventListener("blur", stop);
      if (dragging) {
        root.style.cursor = cursor;
        root.style.userSelect = selection;
      }
      if (stopDrag.current === stop) stopDrag.current = null;
    };
    const end = (next: PointerEvent) => {
      if (next.pointerId === event.pointerId) stop();
    };
    const move = (next: PointerEvent) => {
      if (next.pointerId !== event.pointerId) return;
      if (
        !element.isConnected ||
        current.current.disabled ||
        current.current.isDragEnabled === false ||
        (next.pointerType === "mouse" && next.buttons === 0)
      ) {
        stop();
        return;
      }
      const distance = (horizontal ? next.clientX : next.clientY) - start;
      if (threshold === null && Math.abs(distance) >= 10) threshold = Math.sign(distance) * 10;
      if (threshold === null) return;
      const movement = distance - threshold;
      const delta = movement - previous;
      previous = movement;
      if (delta === 0) return;
      dragging = true;
      root.style.cursor = horizontal ? "ew-resize" : "ns-resize";
      root.style.userSelect = "none";
      next.preventDefault();
      next.stopPropagation();
      const options = current.current;
      const shift = next.shiftKey && options.isShiftStepEnabled !== false;
      const step = increment(options, shift);
      const change = Math.ceil(Math.abs(delta)) * Math.sign(delta) * step * factor;
      apply(constrain(number(draftValue.current) + change, options, shift ? step : undefined));
    };
    stopDrag.current = stop;
    view.addEventListener("pointermove", move, { passive: false });
    view.addEventListener("pointerup", end);
    view.addEventListener("pointercancel", end);
    view.addEventListener("blur", stop);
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
        step={props.step ?? 1}
        required={props.required === true}
        disabled={props.disabled === true}
        aria-invalid={error !== null ? "true" : undefined}
        aria-describedby={describedBy(props.id, props.help, error)}
        onInput={(event) => edit(event.currentTarget.value)}
        onBlur={commit}
        onKeyDown={(event) => {
          if (props.disabled || event.isComposing || event.keyCode === 229) return;
          if (event.key === "Enter") {
            event.preventDefault();
            commit();
          } else if (event.key === "ArrowUp" || event.key === "ArrowDown") {
            event.preventDefault();
            spin(
              event.key === "ArrowUp" ? 1 : -1,
              event.shiftKey && props.isShiftStepEnabled !== false,
            );
          }
        }}
        onPointerDown={(event) => beginDrag(event, event.currentTarget)}
      />
    </FieldFrame>
  );
}

/** 值变输入框里的字。 */
function text(value: number | null): string {
  return value === null ? "" : String(value);
}

/** 输入中的空白或无效数字在必填提交时以零为基准。 */
function number(value: string): number {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : 0;
}

function increment(props: NumberControlProps, shift: boolean): number {
  const step =
    typeof props.step === "number" && props.step > 0 && Number.isFinite(props.step)
      ? props.step
      : 1;
  const multiplier =
    props.shiftStep !== undefined && props.shiftStep > 0 && Number.isFinite(props.shiftStep)
      ? props.shiftStep
      : 10;
  return step * (shift ? multiplier : 1);
}

/** 对齐原生 ensureValidStep 的最小值偏移、十进制精度与先对齐后限界顺序。 */
function constrain(value: number, props: NumberControlProps, stepOverride?: number): number {
  const min = props.min !== undefined && Number.isFinite(props.min) ? props.min : -Infinity;
  const max = props.max !== undefined && Number.isFinite(props.max) ? props.max : Infinity;
  if (props.step !== "any") {
    const step = stepOverride ?? increment(props, false);
    const base = Number.isFinite(min) ? min : 0;
    const precision = Math.max(
      String(step).split(".")[1]?.length ?? 0,
      String(base).split(".")[1]?.length ?? 0,
    );
    const offset = base % step ? base : 0;
    const rounded = Math.round((value - offset) / step) * step + offset;
    if (Number.isFinite(rounded)) value = precision ? Number(rounded.toFixed(precision)) : rounded;
  }
  return Math.max(min, Math.min(value, max));
}

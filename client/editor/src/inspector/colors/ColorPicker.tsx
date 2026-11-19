import { WpIcon, __ } from "@netpress/editor-sdk";
import { colord, extend, getFormat } from "colord";
import type { Colord, HslaColor, HsvaColor } from "colord";
import names from "colord/plugins/names";
import type { TargetedPointerEvent } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import type { ColorPickerProps } from "./types";
import "../../tokens/wp-color-picker.css";
import "./color-picker.css";

extend([names]);

type ColorFormat = "hex" | "rgb" | "hsl";
interface PickerState {
  color: Colord;
  hsla: HslaColor;
  hsva: HsvaColor;
}

const clamp = (value: number, max: number) => Math.min(max, Math.max(0, value));

/** 与 WP 一致，在灰色保留色相，在黑白色保留 HSL 饱和度。 */
function mergeHsla(next: HslaColor, previous: HslaColor): HslaColor {
  if (next.s !== 0) return next;
  return {
    ...next,
    h: previous.h,
    s: next.l === 0 || next.l === 100 ? previous.s : next.s,
  };
}

function stateFromHsla(hsla: HslaColor, previous?: PickerState): PickerState {
  const color = colord(hsla);
  const hsva = { ...color.toHsv(), h: hsla.h, a: hsla.a };
  if (hsla.l === 0 && previous) {
    hsva.s = hsla.s === previous.hsla.s ? previous.hsva.s : hsla.s;
  }
  return { color, hsla, hsva };
}

function stateFromColor(color: Colord, previous?: PickerState): PickerState {
  const hsla = previous ? mergeHsla(color.toHsl(), previous.hsla) : color.toHsl();
  // RGB/Hex 原值保留至下一次编辑，避免为展示 HSL 而量化 RGB。
  return { ...stateFromHsla(hsla, previous), color };
}

function initialState(value: string | undefined): PickerState {
  const parsed = parsePickerColor(value ?? "");
  return stateFromColor(parsed.isValid() ? parsed : colord("#fff"));
}

interface PlaneSliderProps {
  label: "Color" | "Hue" | "Alpha";
  x: number;
  y?: number;
  color: string;
  value?: number;
  max?: number;
  text?: string;
  onMove: (x: number, y: number) => void;
  onKey: (x: number, y: number) => void;
  onInteraction: (active: boolean) => void;
}

function PlaneSlider(props: PlaneSliderProps) {
  const pointer = useRef<number | null>(null);
  const move = (event: TargetedPointerEvent<HTMLDivElement>) => {
    const bounds = event.currentTarget.getBoundingClientRect();
    if (!bounds.width || !bounds.height) return;
    props.onMove(
      clamp((event.clientX - bounds.left) / bounds.width, 1),
      clamp((event.clientY - bounds.top) / bounds.height, 1),
    );
  };
  const finish = (event: TargetedPointerEvent<HTMLDivElement>) => {
    if (pointer.current !== event.pointerId) return;
    pointer.current = null;
    props.onInteraction(false);
    if (event.currentTarget.hasPointerCapture(event.pointerId)) {
      event.currentTarget.releasePointerCapture(event.pointerId);
    }
  };
  return (
    <div
      className="npe-color-picker__interactive"
      role="slider"
      tabIndex={0}
      aria-label={props.label}
      aria-valuemin={props.max === undefined ? undefined : 0}
      aria-valuemax={props.max}
      aria-valuenow={props.value}
      aria-valuetext={props.text}
      onPointerDown={(event) => {
        if (event.button !== 0 || event.isPrimary === false || pointer.current !== null) return;
        event.preventDefault();
        event.currentTarget.focus();
        event.currentTarget.setPointerCapture(event.pointerId);
        pointer.current = event.pointerId;
        props.onInteraction(true);
        move(event);
      }}
      onPointerMove={(event) => {
        if (pointer.current === event.pointerId) move(event);
      }}
      onPointerUp={finish}
      onPointerCancel={finish}
      onLostPointerCapture={finish}
      onKeyDown={(event) => {
        if (!["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"].includes(event.key)) return;
        event.preventDefault();
        const x = event.key === "ArrowLeft" ? -0.05 : event.key === "ArrowRight" ? 0.05 : 0;
        const y = event.key === "ArrowUp" ? -0.05 : event.key === "ArrowDown" ? 0.05 : 0;
        props.onKey(x, y);
      }}
    >
      <span
        className="npe-color-picker__pointer"
        style={{ left: `${props.x * 100}%`, top: `${(props.y ?? 0.5) * 100}%` }}
      >
        <span className="npe-color-picker__pointer-fill" style={{ backgroundColor: props.color }} />
      </span>
    </div>
  );
}

interface ChannelInputProps {
  label: string;
  abbreviation: string;
  value: number;
  max: number;
  onChange: (value: number) => void;
  onInteraction: (active: boolean) => void;
}

function ChannelInput({ label, abbreviation, value, max, onChange, onInteraction }: ChannelInputProps) {
  const [draft, setDraft] = useState<string | null>(null);
  const drag = useRef<{ id: number; y: number; value: number; active: boolean } | null>(null);
  const rangePointer = useRef<number | null>(null);
  useLayoutEffect(() => setDraft(null), [value]);
  const commit = (text: string) => {
    const next = text === "" ? 0 : Number.parseInt(text, 10);
    if (Number.isFinite(next)) onChange(clamp(next, max));
  };
  const finish = (event: TargetedPointerEvent<HTMLInputElement>) => {
    const current = drag.current;
    if (current?.id !== event.pointerId) return;
    drag.current = null;
    if (current.active) onInteraction(false);
    if (event.currentTarget.hasPointerCapture(event.pointerId)) {
      event.currentTarget.releasePointerCapture(event.pointerId);
    }
  };
  const finishRange = (event: TargetedPointerEvent<HTMLInputElement>) => {
    if (rangePointer.current !== event.pointerId) return;
    rangePointer.current = null;
    onInteraction(false);
    if (event.currentTarget.hasPointerCapture(event.pointerId)) {
      event.currentTarget.releasePointerCapture(event.pointerId);
    }
  };
  return (
    <div className="npe-color-picker__channel">
      <label className="npe-color-picker__field npe-color-picker__number">
        <span aria-hidden="true">{abbreviation}</span>
        <input
          type="number"
          aria-label={label}
          min={0}
          max={max}
          step={1}
          value={draft ?? value}
          onInput={(event) => {
            setDraft(event.currentTarget.value);
            commit(event.currentTarget.value);
          }}
          onBlur={() => setDraft(null)}
          onKeyDown={(event) => {
            if (event.key === "Enter") {
              if (draft !== null) commit(draft);
              setDraft(null);
            }
            if (event.key !== "ArrowUp" && event.key !== "ArrowDown") return;
            event.preventDefault();
            const direction = event.key === "ArrowUp" ? 1 : -1;
            const step = event.shiftKey ? 10 : 1;
            const next = clamp(Math.round((value + direction * step) / step) * step, max);
            setDraft(null);
            onChange(next);
          }}
          onPointerDown={(event) => {
            if (event.button !== 0 || event.isPrimary === false || drag.current) return;
            drag.current = { id: event.pointerId, y: event.clientY, value, active: false };
            event.currentTarget.setPointerCapture(event.pointerId);
          }}
          onPointerMove={(event) => {
            const start = drag.current;
            if (!start || start.id !== event.pointerId) return;
            let distance = start.y - event.clientY;
            if (!start.active) {
              if (Math.abs(distance) < 10) return;
              start.active = true;
              onInteraction(true);
              distance -= Math.sign(distance) * 10;
            }
            event.preventDefault();
            start.y = event.clientY;
            if (distance === 0) return;
            const step = event.shiftKey ? 10 : 1;
            const delta = Math.ceil(Math.abs(distance)) * Math.sign(distance) * step;
            start.value = clamp(Math.round((start.value + delta) / step) * step, max);
            setDraft(null);
            onChange(start.value);
          }}
          onPointerUp={finish}
          onPointerCancel={finish}
          onLostPointerCapture={finish}
        />
      </label>
      <input
        className="npe-color-picker__range"
        type="range"
        aria-label={label}
        min={0}
        max={max}
        step={1}
        value={value}
        style={{ "--npe-color-picker-progress": `${(value / max) * 100}%` }}
        onPointerDown={(event) => {
          if (event.button !== 0 || event.isPrimary === false || rangePointer.current !== null) return;
          rangePointer.current = event.pointerId;
          event.currentTarget.setPointerCapture(event.pointerId);
          onInteraction(true);
        }}
        onPointerUp={finishRange}
        onPointerCancel={finishRange}
        onLostPointerCapture={finishRange}
        onInput={(event) => {
          setDraft(null);
          onChange(Number(event.currentTarget.value));
        }}
      />
    </div>
  );
}

/** WordPress 二级纯色取色器，只有用户编辑合法颜色时才提交属性。 */
export function ColorPicker({ value, onChange, onPointerInteraction }: ColorPickerProps) {
  const [state, setState] = useState(() => initialState(value));
  const current = useRef(state);
  const interacting = useRef(false);
  const [format, setFormat] = useState<ColorFormat>("hex");
  const [hexDraft, setHexDraft] = useState<string | null>(null);
  const [copied, setCopied] = useState<string | null>(null);
  const copyTimer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const mounted = useRef(true);

  useLayoutEffect(() => {
    if (interacting.current) return;
    const parsed = parsePickerColor(value ?? "");
    const color = parsed.isValid() ? parsed : colord("#fff");
    if (color.toHex() === current.current.color.toHex()) return;
    const next = stateFromColor(color, current.current);
    current.current = next;
    setState(next);
    setHexDraft(null);
  }, [value]);

  useLayoutEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
      clearTimeout(copyTimer.current);
    };
  }, []);

  const update = (next: PickerState, force = false) => {
    const previousHex = current.current.color.toHex();
    current.current = next;
    setState(next);
    const nextHex = next.color.toHex();
    if (force || nextHex !== previousHex) onChange(nextHex);
  };
  const changeColor = (color: Colord) => {
    update(stateFromColor(color, current.current), true);
  };
  const changeHsla = (partial: Partial<HslaColor>) => {
    setHexDraft(null);
    update(stateFromHsla({ ...current.current.hsla, ...partial }, current.current));
  };
  const changeHsva = (partial: Partial<HsvaColor>) => {
    const hsva = { ...current.current.hsva, ...partial };
    const color = colord(hsva);
    const hsla = mergeHsla(color.toHsl(), current.current.hsla);
    // 显式色相和透明度来自当前交互，转换成黑白色时仍保留它们。
    hsla.h = hsva.h;
    hsla.a = hsva.a;
    setHexDraft(null);
    update({ color, hsla, hsva });
  };
  const changeAlpha = (alpha: number) => {
    // 透明度步进保持两位小数，直接修改 alpha 以免重新换算 RGB。
    const a = Math.round(alpha * 100) / 100;
    const { color, hsla, hsva } = current.current;
    setHexDraft(null);
    update({ color: color.alpha(a), hsla: { ...hsla, a }, hsva: { ...hsva, a } });
  };
  const onInteraction = (active: boolean) => {
    interacting.current = active;
    onPointerInteraction?.(active);
  };
  const { color, hsla, hsva } = state;
  const rgb = color.toRgb();
  const hueColor = colord({ h: hsva.h, s: 100, v: 100 }).toHex();
  const copyLabel = copied === color.toHex() ? __("PublishPanel.Copied") : __("PublishPanel.Copy");
  const copyColor = async () => {
    const text =
      format === "rgb"
        ? color.toRgbString()
        : format === "hsl"
          ? color.toHslString()
          : color.toHex();
    try {
      await navigator.clipboard.writeText(text);
    } catch {
      return;
    }
    if (!mounted.current) return;
    clearTimeout(copyTimer.current);
    setCopied(color.toHex());
    copyTimer.current = setTimeout(() => setCopied(null), 3000);
  };

  return (
    <div
      className="npe-color-picker"
      onPasteCapture={(event) => {
        const text = event.clipboardData?.getData("text").trim();
        if (!text) return;
        const parsed = parsePickerColor(text);
        if (!parsed.isValid()) return;
        event.preventDefault();
        event.stopPropagation();
        setHexDraft(null);
        changeColor(parsed);
        const detected = getFormat(text);
        if (detected === "hex" || detected === "rgb" || detected === "hsl") setFormat(detected);
      }}
    >
      <div className="npe-color-picker__plane" style={{ backgroundColor: hueColor }}>
        <PlaneSlider
          label="Color"
          x={hsva.s / 100}
          y={1 - hsva.v / 100}
          color={color.alpha(1).toHex()}
          text={`Saturation ${Math.round(hsva.s)}%, Brightness ${Math.round(hsva.v)}%`}
          onMove={(x, y) => changeHsva({ s: x * 100, v: (1 - y) * 100 })}
          onKey={(x, y) =>
            changeHsva({ s: clamp(hsva.s + x * 100, 100), v: clamp(hsva.v - y * 100, 100) })
          }
          onInteraction={onInteraction}
        />
      </div>
      <div className="npe-color-picker__hue">
        <PlaneSlider
          label="Hue"
          x={hsva.h / 360}
          color={hueColor}
          value={Math.round(hsva.h)}
          max={360}
          onMove={(x) => changeHsva({ h: x * 360 })}
          onKey={(x) => {
            if (x !== 0) changeHsva({ h: clamp(hsva.h + x * 360, 360) });
          }}
          onInteraction={onInteraction}
        />
      </div>
      <div
        className="npe-color-picker__alpha"
        style={{
          "--npe-color-picker-transparent": color.alpha(0).toRgbString(),
          "--npe-color-picker-opaque": color.alpha(1).toRgbString(),
        }}
      >
        <PlaneSlider
          label="Alpha"
          x={hsva.a}
          color={color.toRgbString()}
          value={Math.round(hsva.a * 100)}
          max={100}
          text={`${Math.round(hsva.a * 100)}%`}
          onMove={changeAlpha}
          onKey={(x) => {
            if (x !== 0) changeAlpha(clamp(hsva.a + x, 1));
          }}
          onInteraction={onInteraction}
        />
      </div>
      <div className="npe-color-picker__auxiliary">
        <div className="npe-color-picker__header">
          <div className="npe-color-picker__format">
            <select
              aria-label={__("ColorPicker.ColorFormat")}
              value={format}
              onChange={(event) => {
                setFormat(event.currentTarget.value as ColorFormat);
                setHexDraft(null);
              }}
            >
              <option value="rgb">RGB</option>
              <option value="hsl">HSL</option>
              <option value="hex">Hex</option>
            </select>
            <WpIcon name="chevron-down" size={18} />
          </div>
          <button
            type="button"
            className="npe-color-picker__copy"
            aria-label={copyLabel}
            onClick={() => void copyColor()}
          >
            <WpIcon name={copied === color.toHex() ? "check" : "copy"} />
            <span className="npe-c-tooltip npe-color-picker__tooltip" role="tooltip">
              {copyLabel}
            </span>
          </button>
        </div>
        <div className="npe-color-picker__inputs">
          {format === "hex" ? (
            <label className="npe-color-picker__field npe-color-picker__hex">
              <span aria-hidden="true">#</span>
              <input
                type="text"
                aria-label={__("ColorPicker.HexColor")}
                maxLength={9}
                spellcheck={false}
                autoComplete="off"
                value={hexDraft ?? color.toHex().slice(1).toUpperCase()}
                onInput={(event) => {
                  const text = event.currentTarget.value;
                  setHexDraft(text);
                  const parsed = parsePickerColor(text.startsWith("#") ? text : `#${text}`);
                  if (parsed.isValid()) changeColor(parsed);
                }}
                onBlur={() => setHexDraft(null)}
                onKeyDown={(event) => {
                  if (event.key === "Enter") setHexDraft(null);
                }}
              />
            </label>
          ) : (
            <>
              {format === "rgb"
                ? (
                    [
                      ["r", "Red", "R"],
                      ["g", "Green", "G"],
                      ["b", "Blue", "B"],
                    ] as const
                  ).map(([channel, label, abbreviation]) => (
                    <ChannelInput
                      key={channel}
                      label={label}
                      abbreviation={abbreviation}
                      value={rgb[channel]}
                      max={255}
                      onInteraction={onInteraction}
                      onChange={(next) =>
                        changeColor(colord({ ...current.current.color.toRgb(), [channel]: next }))
                      }
                    />
                  ))
                : (
                    [
                      ["h", "Hue", "H"],
                      ["s", "Saturation", "S"],
                      ["l", "Lightness", "L"],
                    ] as const
                  ).map(([channel, label, abbreviation]) => (
                    <ChannelInput
                      key={channel}
                      label={label}
                      abbreviation={abbreviation}
                      value={Math.round(hsla[channel])}
                      max={channel === "h" ? 359 : 100}
                      onInteraction={onInteraction}
                      onChange={(next) => changeHsla({ [channel]: next })}
                    />
                  ))}
              <ChannelInput
                label="Alpha"
                abbreviation="A"
                value={Math.trunc(hsla.a * 100)}
                max={100}
                onInteraction={onInteraction}
                onChange={(next) => changeAlpha(next / 100)}
              />
            </>
          )}
        </div>
      </div>
    </div>
  );
}


function parsePickerColor(value: string): Colord {
  const parsed = colord(value);
  const hex = /^#(?:[\da-f]{3}([\da-f])|[\da-f]{6}([\da-f]{2}))$/i.exec(value);
  if (!hex) return parsed;
  // Colord 读取 Hex 时将 alpha 四舍五入到两位小数，精确输入需要保留原字节。
  const alpha = hex[2] ?? hex[1]!.repeat(2);
  return parsed.alpha(Number.parseInt(alpha, 16) / 255);
}

import { __, sprintf } from "@netpress/editor-sdk";
import { colord } from "colord";
import type { TargetedPointerEvent } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../../app/components/Button";
import { Popover, type PopoverProps } from "../../app/components/Popover";
import {
  formatGradient,
  gradientStopColor,
  parseGradient,
  type GradientValue,
} from "../../schema/gradient";
import { ColorPicker } from "./ColorPicker";
import type { ColorRowProps } from "./types";
import "../../tokens/wp-color-row.css";
import "../../tokens/wp-gradient.css";
import "./color-row.css";
import "./gradient-row.css";

const fallback: GradientValue = {
  type: "linear",
  angle: 135,
  stops: [
    { color: "rgba(6,147,227,1)", position: 0 },
    { color: "rgb(155,81,224)", position: 100 },
  ],
};
const clamp = (value: number, min = 0, max = 100) => Math.max(min, Math.min(max, value));

/** 已载入预设的令牌位于画布，侧栏不继承它；不能解析时仅显示 WP 默认值。 */
function resolve(
  preset: string | null,
  custom: string | null,
  palette: ColorRowProps["palette"],
): GradientValue {
  if (!preset) return parseGradient(custom) ?? fallback;
  const literal = palette.find((item) => item.slug === preset)?.value;
  const canvas = document.querySelector<HTMLElement>(".npe-doc");
  const token =
    canvas && /^[a-z0-9][a-z0-9-]*$/.test(preset)
      ? getComputedStyle(canvas).getPropertyValue(`--wp--preset--gradient--${preset}`).trim()
      : "";
  return parseGradient(literal) ?? parseGradient(token) ?? fallback;
}

/** 梯度行只有编辑后才提交，纯色属性由调用者独立保存。 */
function GradientSurface(props: PopoverProps & { readonly inline?: boolean | undefined }) {
  return props.inline ? (
    <div class="npe-gradient npe-gradient--inline">{props.children}</div>
  ) : (
    <Popover {...props} />
  );
}

export function GradientRow({
  id,
  preset,
  custom,
  palette,
  disabled,
  onChange,
  inline,
}: ColorRowProps) {
  const anchor = useRef<HTMLButtonElement>(null);
  const track = useRef<HTMLDivElement>(null);
  const [open, setOpen] = useState(inline ?? false);
  const [value, setValue] = useState(() => resolve(preset, custom, palette));
  const current = useRef(value);
  const [selected, setSelected] = useState<number | null>(null);
  const [pending, setPending] = useState<{ color: string; position: number } | null>(null);
  const [hover, setHover] = useState(50);
  const drag = useRef<{ id: number; index: number; x: number; moved: boolean } | null>(null);
  const suppressClick = useRef(false);
  const dialPointer = useRef<number | null>(null);
  const close = () => {
    setOpen(false);
    setSelected(null);
    setPending(null);
  };
  useLayoutEffect(() => {
    const next = resolve(preset, custom, palette);
    current.current = next;
    setValue(next);
  }, [preset, custom, palette]);
  useLayoutEffect(() => {
    if (disabled) close();
  }, [disabled]);
  useLayoutEffect(() => {
    if (open && !disabled && !inline)
      track.current?.querySelector<HTMLButtonElement>(".npe-gradient__stop")?.focus();
  }, [open, disabled, inline]);
  const commit = (next: GradientValue) => {
    if (disabled) return;
    const css = formatGradient({
      ...next,
      stops: next.stops.map((stop) => ({
        ...stop,
        color: gradientStopColor(stop.color),
      })),
    });
    if (!parseGradient(css)) return;
    current.current = next;
    setValue(next);
    onChange(null, css);
  };
  const moveStop = (index: number, position: number) => {
    const next = current.current;
    const minimum = next.stops[index - 1]?.position ?? 0;
    const maximum = next.stops[index + 1]?.position ?? 100;
    commit({
      ...next,
      stops: next.stops.map((stop, i) =>
        i === index ? { ...stop, position: clamp(Math.round(position), minimum, maximum) } : stop,
      ),
    });
  };
  const pointerPosition = (x: number) => {
    const rect = track.current?.getBoundingClientRect();
    return rect?.width
      ? clamp(((x - rect.left - rect.width * 0.1) / (rect.width * 0.8)) * 100)
      : null;
  };
  const removeStop = (index: number) => {
    if (current.current.stops.length <= 2) return;
    commit({ ...current.current, stops: current.current.stops.filter((_, i) => i !== index) });
    setSelected(null);
    requestAnimationFrame(() => track.current?.querySelector<HTMLButtonElement>("button")?.focus());
  };
  const dialMove = (event: TargetedPointerEvent<HTMLDivElement>) => {
    const rect = event.currentTarget.getBoundingClientRect();
    const angle =
      (Math.round(
        (Math.atan2(
          event.clientX - rect.left - rect.width / 2,
          rect.top + rect.height / 2 - event.clientY,
        ) *
          180) /
          Math.PI,
      ) +
        360) %
      360;
    commit({ ...current.current, angle });
  };
  const addAt = (position: number) => {
    if (value.stops.length >= 32) return;
    const rounded = Math.round(position);
    const right = value.stops.findIndex((stop) => stop.position >= rounded);
    const index = right < 0 ? value.stops.length : right;
    const leftStop = value.stops[Math.max(0, index - 1)]!;
    const rightStop = value.stops[Math.min(index, value.stops.length - 1)]!;
    const ratio = clamp(
      (rounded - leftStop.position) / (rightStop.position - leftStop.position || 1),
      0,
      1,
    );
    const left = colord(leftStop.color).toRgb(),
      rightColor = colord(rightStop.color).toRgb();
    const color = colord({
      r: left.r + (rightColor.r - left.r) * ratio,
      g: left.g + (rightColor.g - left.g) * ratio,
      b: left.b + (rightColor.b - left.b) * ratio,
      a: left.a + (rightColor.a - left.a) * ratio,
    }).toHex();
    setSelected(null);
    setPending({ color, position: rounded });
  };
  const hasValue = preset !== null || custom !== null;
  const displayedAngle = hasValue ? value.angle : 0;
  return (
    <div class="npe-color-row npe-gradient-row">
      {!inline && (
        <button
          ref={anchor}
          id={id}
          type="button"
          class={`npe-color-row__button${open ? " is-open" : ""}`}
          disabled={disabled}
          aria-expanded={open && !disabled}
          aria-haspopup="dialog"
          onClick={() => {
            if (open) close();
            else {
              const next = resolve(preset, custom, palette);
              current.current = next;
              setValue(next);
              setOpen(true);
            }
          }}
        >
          <span
            class="npe-color-row__swatch"
            style={
              hasValue
                ? { background: formatGradient(resolve(preset, custom, palette)) }
                : undefined
            }
            aria-hidden="true"
          />
          <span class="npe-color-row__label">{__("GradientRow.Gradient")}</span>
        </button>
      )}
      {!inline && hasValue && (
        <Button
          class="npe-color-row__reset"
          icon="reset"
          size="small"
          label={__("ColorRow.Reset")}
          disabled={disabled}
          onClick={() => {
            onChange(null, null);
            close();
            anchor.current?.focus();
          }}
        />
      )}
      {open && !disabled && (
        <GradientSurface
          inline={inline}
          anchor={anchor.current}
          placement="left-start"
          offset={
            inline
              ? 0
              : Number.parseFloat(
                  getComputedStyle(anchor.current!).getPropertyValue(
                    "--npa-wp-color-row-popover-offset",
                  ),
                ) || 0
          }
          class="npe-gradient"
          role="dialog"
          label={__("GradientRow.Gradient")}
          focusOnMount={false}
          trapFocus
          onClose={close}
        >
          <p id={`${id}-instructions`} class="npe-gradient__instructions">
            {__("GradientRow.Instructions")}
          </p>
          <div
            ref={track}
            class="npe-gradient__track"
            style={{
              "--npe-gradient-preview": formatGradient({ ...value, type: "linear", angle: 90 }),
              "--npe-gradient-opacity": hasValue ? 1 : 0.4,
            }}
            onPointerMove={(event) => {
              if (event.target === event.currentTarget) {
                const next = pointerPosition(event.clientX);
                if (next !== null) setHover(next);
              }
            }}
            onClick={(event) => {
              if (event.target !== event.currentTarget || value.stops.length >= 32) return;
              const position = pointerPosition(event.clientX);
              if (position !== null) addAt(position);
            }}
          >
            {value.stops.length < 32 && (
              <button
                type="button"
                class={`npe-gradient__add${pending ? " is-pending" : ""}`}
                aria-label={__("GradientRow.AddStop")}
                style={{ left: `${10 + (pending?.position ?? hover) * 0.8}%` }}
                onClick={(event) => {
                  event.stopPropagation();
                  addAt(pending?.position ?? hover);
                }}
              >
                +
              </button>
            )}
            {value.stops.map((stop, index) => (
              <button
                key={index}
                type="button"
                class="npe-gradient__stop"
                style={{ left: `${10 + stop.position * 0.8}%`, backgroundColor: stop.color }}
                aria-describedby={`${id}-instructions`}
                aria-label={sprintf(__("GradientRow.Stop"), String(stop.position), stop.color)}
                title={sprintf(__("GradientRow.Stop"), String(stop.position), stop.color)}
                aria-haspopup="dialog"
                aria-expanded={selected === index}
                onClick={() => {
                  if (suppressClick.current) {
                    suppressClick.current = false;
                    return;
                  }
                  setPending(null);
                  setSelected(selected === index ? null : index);
                }}
                onKeyDown={(event) => {
                  const direction =
                    event.key === "ArrowLeft" ? -1 : event.key === "ArrowRight" ? 1 : 0;
                  if (direction) {
                    event.preventDefault();
                    event.stopPropagation();
                    moveStop(index, stop.position + direction * (event.shiftKey ? 1 : 10));
                  }
                  if (event.key === "Delete" || event.key === "Backspace") {
                    event.preventDefault();
                    removeStop(index);
                  }
                }}
                onPointerDown={(event) => {
                  if (event.button !== 0 || event.isPrimary === false) return;
                  drag.current = { id: event.pointerId, index, x: event.clientX, moved: false };
                  suppressClick.current = false;
                  event.currentTarget.setPointerCapture(event.pointerId);
                }}
                onPointerMove={(event) => {
                  const start = drag.current;
                  if (
                    !start ||
                    start.id !== event.pointerId ||
                    (Math.abs(event.clientX - start.x) < 3 && !start.moved)
                  )
                    return;
                  start.moved = true;
                  suppressClick.current = true;
                  setSelected(null);
                  const rect = track.current?.getBoundingClientRect();
                  if (rect?.width)
                    moveStop(
                      index,
                      ((event.clientX - rect.left - rect.width * 0.1) / (rect.width * 0.8)) * 100,
                    );
                }}
                onPointerUp={(event) => {
                  if (drag.current?.id === event.pointerId) drag.current = null;
                }}
                onPointerCancel={() => {
                  drag.current = null;
                  suppressClick.current = true;
                }}
              ></button>
            ))}
          </div>
          <div class="npe-gradient__settings">
            <label class="npe-gradient__type">
              {__("GradientRow.Type")}
              <select
                value={value.type}
                onChange={(event) =>
                  commit({ ...value, type: event.currentTarget.value as GradientValue["type"] })
                }
              >
                <option value="linear">{__("GradientRow.Linear")}</option>
                <option value="radial">{__("GradientRow.Radial")}</option>
              </select>
            </label>
            {value.type === "linear" && (
              <label class="npe-gradient__angle">
                {__("GradientRow.Angle")}
                <span>
                  <input
                    type="number"
                    aria-label={__("GradientRow.Angle")}
                    min={0}
                    max={360}
                    value={hasValue ? value.angle : ""}
                    onInput={(event) => {
                      const next = event.currentTarget.valueAsNumber;
                      if (Number.isFinite(next)) commit({ ...value, angle: clamp(next, 0, 360) });
                    }}
                  />
                  °
                </span>
              </label>
            )}
            {value.type === "linear" && (
              <div
                class="npe-gradient__dial"
                role="slider"
                aria-label={__("GradientRow.Angle")}
                aria-valuemin={0}
                aria-valuemax={360}
                aria-valuenow={displayedAngle}
                tabIndex={0}
                style={{ "--npe-gradient-angle": `${displayedAngle}deg` }}
                onKeyDown={(event) => {
                  const direction = ["ArrowRight", "ArrowUp"].includes(event.key)
                    ? 1
                    : ["ArrowLeft", "ArrowDown"].includes(event.key)
                      ? -1
                      : 0;
                  if (!direction && event.key !== "Home" && event.key !== "End") return;
                  event.preventDefault();
                  commit({
                    ...value,
                    angle:
                      event.key === "Home"
                        ? 0
                        : event.key === "End"
                          ? 360
                          : (displayedAngle + direction * (event.shiftKey ? 10 : 1) + 360) % 360,
                  });
                }}
                onPointerDown={(event) => {
                  if (event.button !== 0) return;
                  dialPointer.current = event.pointerId;
                  event.currentTarget.setPointerCapture(event.pointerId);
                  dialMove(event);
                }}
                onPointerMove={(event) => {
                  if (dialPointer.current === event.pointerId) dialMove(event);
                }}
                onPointerUp={() => {
                  dialPointer.current = null;
                }}
                onPointerCancel={() => {
                  dialPointer.current = null;
                }}
              >
                <span />
              </div>
            )}
          </div>
          {palette.length > 0 && (
            <div class="npe-color-palette__presets">
              <h3 class="npe-color-palette__heading">{__("Catalog.Themes")}</h3>
              <div class="npe-color-palette__swatches">
                {palette.map((item) => (
                  <button
                    type="button"
                    class="npe-color-palette__option npe-gradient__preset"
                    aria-label={item.name || item.slug}
                    aria-pressed={preset === item.slug}
                    style={{ background: parseGradient(item.value) ? item.value : undefined }}
                    onClick={() => {
                      onChange(preset === item.slug ? null : item.slug, null);
                      setSelected(null);
                    }}
                  />
                ))}
              </div>
            </div>
          )}
          {hasValue && (
            <div class="npe-color-palette__actions">
              <Button
                variant="tertiary"
                onClick={() => {
                  onChange(null, null);
                  setSelected(null);
                }}
              >
                {__("RefControl.Clear")}
              </Button>
            </div>
          )}
          {(pending || (selected !== null && value.stops[selected])) && (
            <Popover
              anchor={
                pending
                  ? (track.current?.querySelector<HTMLButtonElement>(".npe-gradient__add") ?? null)
                  : (track.current?.querySelectorAll<HTMLButtonElement>(".npe-gradient__stop")[
                      selected!
                    ] ?? null)
              }
              placement="left-start"
              class="npe-color-palette__picker npe-gradient__picker"
              role="dialog"
              label={__("ColorRow.CustomColorPicker")}
              trapFocus
              onClose={() => {
                setSelected(null);
                setPending(null);
              }}
            >
              <ColorPicker
                value={pending?.color ?? value.stops[selected!]!.color}
                onChange={(color) => {
                  if (pending) {
                    const stops = [...current.current.stops, { ...pending, color }].sort(
                      (a, b) => a.position - b.position,
                    );
                    const index = stops.findIndex(
                      (stop) => stop.position === pending.position && stop.color === color,
                    );
                    commit({ ...current.current, stops });
                    setPending(null);
                    setSelected(index);
                  } else
                    commit({
                      ...current.current,
                      stops: current.current.stops.map((stop, index) =>
                        index === selected ? { ...stop, color } : stop,
                      ),
                    });
                }}
              />
              {pending === null && selected !== null && value.stops.length > 2 && (
                <Button variant="tertiary" onClick={() => removeStop(selected)}>
                  {__("GradientRow.RemoveStop")}
                </Button>
              )}
            </Popover>
          )}
        </GradientSurface>
      )}
    </div>
  );
}

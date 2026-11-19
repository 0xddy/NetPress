/**
 * 颜色控件：主题调色板的一组圆点（E5 的 pg-sw），存的是槽名，第一个「无」给 null。
 * 一组 role=radio：焦点只落在当前项，←→↑↓ 换焦点、空格 / 回车才选（走动不改值）。
 */
import { useRef, useState } from "preact/hooks";
import { __ } from "../i18n.js";
import { describedBy, FieldFrame } from "./FieldFrame.js";
import type { ColorControlProps } from "./types.js";

/** 颜色控件。 */
export function ColorControl(props: ColorControlProps) {
  const dots = useRef<(HTMLSpanElement | null)[]>([]);
  const [focused, setFocused] = useState<number | null>(null);
  const off = props.disabled === true;

  if (props.palette.length === 0) {
    return (
      <FieldFrame id={props.id} label={props.label} help={props.help} htmlFor={false}>
        <span class="np-help">{__("ColorControl.TheThemeHasNoColorPalette")}</span>
      </FieldFrame>
    );
  }

  // 0 是「无」，往后依次是调色板的槽
  const count = props.palette.length + 1;
  const found = props.palette.findIndex((preset) => preset.slug === props.value);
  const current = props.value === null || found < 0 ? 0 : found + 1;
  const active = focused ?? current;

  const pick = (index: number) => {
    if (off) return;
    setFocused(index);
    if (index === 0) {
      props.onChange(null);
      return;
    }
    const preset = props.palette[index - 1];
    if (preset) props.onChange(preset.slug);
  };

  const move = (delta: number) => {
    const next = (active + delta + count) % count;
    setFocused(next);
    dots.current[next]?.focus();
  };

  return (
    <FieldFrame id={props.id} label={props.label} help={props.help} htmlFor={false}>
      <div
        class="npe-sw"
        id={props.id}
        role="radiogroup"
        aria-label={props.label}
        aria-describedby={describedBy(props.id, props.help)}
        aria-disabled={off ? "true" : undefined}
        onKeyDown={(event) => {
          if (event.key === "ArrowRight" || event.key === "ArrowDown") {
            event.preventDefault();
            move(1);
          } else if (event.key === "ArrowLeft" || event.key === "ArrowUp") {
            event.preventDefault();
            move(-1);
          } else if (event.key === " " || event.key === "Enter") {
            event.preventDefault();
            pick(active);
          }
        }}
      >
        <span
          ref={(element) => {
            dots.current[0] = element;
          }}
          class={
            current === 0
              ? "npe-sw__dot npe-sw__dot--none is-current"
              : "npe-sw__dot npe-sw__dot--none"
          }
          role="radio"
          aria-checked={current === 0 ? "true" : "false"}
          aria-label={__("ColorControl.None")}
          title={__("ColorControl.None")}
          tabIndex={active === 0 ? 0 : -1}
          onClick={() => pick(0)}
        ></span>
        {props.palette.map((preset, index) => (
          <span
            key={preset.slug}
            ref={(element) => {
              dots.current[index + 1] = element;
            }}
            class={current === index + 1 ? "npe-sw__dot is-current" : "npe-sw__dot"}
            style={{ background: preset.value }}
            role="radio"
            aria-checked={current === index + 1 ? "true" : "false"}
            aria-label={preset.name}
            title={preset.name}
            tabIndex={active === index + 1 ? 0 : -1}
            onClick={() => pick(index + 1)}
          ></span>
        ))}
      </div>
    </FieldFrame>
  );
}

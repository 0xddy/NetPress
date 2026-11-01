import { WpIcon, __, sprintf } from "@netpress/editor-sdk";
import { colord, extend } from "colord";
import a11y from "colord/plugins/a11y";
import type { TargetedKeyboardEvent } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "../../app/components/Button";
import { Popover } from "../../app/components/Popover";
import { isColorSlug, isCustomColor } from "../../schema/colors";
import { ColorPicker } from "./ColorPicker";
import type { ColorRowProps } from "./types";
import "../../tokens/wp-color-row.css";
import "./color-row.css";

extend([a11y]);

/** Popover 的数值定位参数从颜色控件令牌读取。 */
function popoverOffset(anchor: HTMLElement | null, token: string): number {
  return anchor ? Number.parseFloat(getComputedStyle(anchor).getPropertyValue(token)) || 0 : 0;
}

/** 侧栏颜色行及两级弹层；只有主动选色或清除才提交互斥属性。 */
export function ColorRow(props: ColorRowProps) {
  const { id, preset, custom, palette, disabled, onChange } = props;
  const anchor = useRef<HTMLButtonElement>(null);
  const customAnchor = useRef<HTMLButtonElement>(null);
  const [panel, setPanel] = useState<"palette" | "picker" | null>(null);
  const [focused, setFocused] = useState<number | null>(null);
  const slug = isColorSlug(preset) ? preset : undefined;
  const selectedPreset = palette.find((color) => color.slug === slug);
  const value = slug
    ? (selectedPreset?.value ?? `var(--np-color-${slug})`)
    : isCustomColor(custom)
      ? custom
      : undefined;
  const hasLocalValue = preset !== null || custom !== null;
  const open = panel !== null && !disabled;
  const selectedIndex = palette.findIndex((color) =>
    slug ? color.slug === slug : value === color.value,
  );
  const active = Math.min(focused ?? Math.max(selectedIndex, 0), palette.length - 1);
  // 名称可按颜色归一化匹配，选中及保存仍严格按 slug 或原始字符串匹配。
  const namedColor = slug
    ? selectedPreset
    : palette.find(
        (color) =>
          value &&
          colord(color.value).isValid() &&
          colord(color.value).toHex() === colord(value).toHex(),
      );
  const name = namedColor?.name || __("ColorRow.Custom");
  const displayValue = value?.replace(/^var\((.+)\)$/, "$1");
  const customLabel = displayValue
    ? sprintf(
        __("ColorRow.CustomColorPickerTheCurrentlySelectedColorIsCalledAnd"),
        name,
        displayValue,
      )
    : __("ColorRow.CustomColorPicker");

  useLayoutEffect(() => {
    if (disabled) setPanel(null);
  }, [disabled]);

  const close = () => {
    setPanel(null);
    setFocused(null);
  };
  const changeCustom = (next: string) => {
    if (disabled || !isCustomColor(next)) return;
    const match = palette.find((color) => color.value === next && isColorSlug(color.slug));
    onChange(match?.slug ?? null, match ? null : next);
  };
  const moveFocus = (event: TargetedKeyboardEvent<HTMLDivElement>) => {
    const options = [...event.currentTarget.querySelectorAll<HTMLButtonElement>('[role="option"]')];
    const current = options.indexOf(document.activeElement as HTMLButtonElement);
    let next: number;
    switch (event.key) {
      case "ArrowRight":
      case "ArrowDown":
        next = (current + 1) % options.length;
        break;
      case "ArrowLeft":
      case "ArrowUp":
        next = (current - 1 + options.length) % options.length;
        break;
      case "Home":
        next = 0;
        break;
      case "End":
        next = options.length - 1;
        break;
      default:
        return;
    }
    event.preventDefault();
    event.stopPropagation();
    options[next]?.focus();
  };

  return (
    <div class="npe-color-row">
      <button
        ref={anchor}
        id={id}
        type="button"
        class={`npe-color-row__button${open ? " is-open" : ""}`}
        disabled={disabled}
        aria-expanded={open}
        aria-haspopup="dialog"
        onClick={() => {
          if (open) close();
          else setPanel("palette");
        }}
      >
        <span class="npe-color-row__swatch" style={{ background: value }} aria-hidden="true" />
        <span class="npe-color-row__label">{__("ColorRow.Color")}</span>
      </button>
      {hasLocalValue && (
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
      {open && (
        <Popover
          anchor={anchor.current}
          placement="left-start"
          offset={popoverOffset(anchor.current, "--npa-wp-color-row-popover-offset")}
          class="npe-color-palette"
          role="dialog"
          label={__("ColorRow.Color")}
          trapFocus
          onClose={close}
        >
          <div class="npe-color-palette__custom">
            <button
              ref={customAnchor}
              type="button"
              class="npe-color-palette__preview"
              style={{ background: value }}
              aria-label={customLabel}
              aria-expanded={panel === "picker"}
              aria-haspopup="true"
              onClick={() => setPanel(panel === "picker" ? "palette" : "picker")}
            />
            <div class="npe-color-palette__description">
              <span class="npe-color-palette__name">
                {value ? name : __("ColorRow.NoColorSelected")}
              </span>
              <span class={`npe-color-palette__value${value?.startsWith("#") ? " is-hex" : ""}`}>
                {displayValue}
              </span>
            </div>
          </div>
          {(palette.length > 0 || hasLocalValue) && (
            <div class="npe-color-palette__presets">
              {palette.length > 0 && (
                <>
                  <h3 id={`${id}-theme`} class="npe-color-palette__heading">
                    {__("Catalog.Themes")}
                  </h3>
                  <div
                    role="listbox"
                    aria-label={__("ColorRow.CustomColorPicker")}
                    onKeyDown={moveFocus}
                  >
                    <div
                      class="npe-color-palette__swatches"
                      role="group"
                      aria-labelledby={`${id}-theme`}
                    >
                      {palette.map((color, index) => {
                        const selected = slug ? color.slug === slug : color.value === value;
                        const label = color.name || sprintf(__("ColorRow.ColorCode"), color.value);
                        const parsed = colord(color.value);
                        const lightCheck = parsed.contrast() > parsed.contrast("black");
                        return (
                          <div class="npe-color-palette__option-wrapper" key={color.slug}>
                            <button
                              type="button"
                              class="npe-color-palette__option"
                              role="option"
                              aria-label={label}
                              aria-selected={selected}
                              title={label}
                              tabIndex={active === index ? 0 : -1}
                              style={{ backgroundColor: color.value, color: color.value }}
                              onFocus={() => setFocused(index)}
                              onClick={() => {
                                if (selected) onChange(null, null);
                                else if (isColorSlug(color.slug)) onChange(color.slug, null);
                                else changeCustom(color.value);
                              }}
                            />
                            {selected && (
                              <span
                                class={`npe-color-palette__check${lightCheck ? " is-light" : ""}`}
                              >
                                <WpIcon name="check" />
                              </span>
                            )}
                          </div>
                        );
                      })}
                    </div>
                  </div>
                </>
              )}
              {hasLocalValue && (
                <div class="npe-color-palette__actions">
                  <Button
                    class="npe-color-palette__clear"
                    variant="tertiary"
                    onClick={() => {
                      onChange(null, null);
                      customAnchor.current?.focus();
                    }}
                  >
                    {__("RefControl.Clear")}
                  </Button>
                </div>
              )}
            </div>
          )}
          {panel === "picker" && (
            <Popover
              anchor={customAnchor.current}
              placement="left-start"
              offset={popoverOffset(customAnchor.current, "--npa-wp-color-row-picker-offset")}
              class="npe-color-palette__picker"
              role="dialog"
              label={__("ColorRow.CustomColorPicker")}
              trapFocus
              onClose={() => setPanel("palette")}
            >
              <ColorPicker value={value} onChange={changeCustom} />
            </Popover>
          )}
        </Popover>
      )}
    </div>
  );
}

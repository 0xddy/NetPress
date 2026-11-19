/** 共享阴影作者控件；预览只用主题提供的安全值，存储保留预设引用。 */
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { __, WpIcon, type ThemePreset } from "@netpress/editor-sdk";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { shadowCss, storedShadow } from "../schema/shadow";
import "./ShadowControl.css";

export function ShadowControl({
  value,
  presets,
  disabled,
  prefix,
  onChange,
}: {
  value: unknown;
  presets: readonly ThemePreset[];
  disabled: boolean;
  prefix: string;
  onChange: (value: string | null) => void;
}) {
  const anchor = useRef<HTMLButtonElement>(null);
  const grid = useRef<HTMLDivElement>(null);
  const [open, setOpen] = useState(false);
  const selected = storedShadow(value);
  useLayoutEffect(() => {
    if (disabled) setOpen(false);
  }, [disabled]);
  const options = [
    { slug: "unset", name: __("ImageDuotone.Unset"), value: "none" },
    ...presets.filter((item) => /^[a-z0-9][a-z0-9-]*$/.test(item.slug) && shadowCss(item.value)),
  ];
  useLayoutEffect(() => {
    if (open && !disabled) {
      const list = grid.current;
      (
        list?.querySelector<HTMLElement>('[aria-selected="true"]') ??
        list?.querySelector<HTMLElement>('[role="option"]')
      )?.focus();
    }
  }, [open, disabled]);
  const clear = () => {
    if (disabled) return;
    setOpen(false);
    onChange(null);
    anchor.current?.focus();
  };
  return (
    <div class="npe-shadow">
      <button
        ref={anchor}
        type="button"
        class="npe-shadow__toggle"
        disabled={disabled}
        aria-expanded={open && !disabled}
        aria-haspopup="dialog"
        aria-controls={`${prefix}-shadow-popover`}
        onClick={() => setOpen(!open)}
      >
        <WpIcon name="shadow" size={24} />
        {__("Shadow.DropShadow")}
      </button>
      {value != null && (
        <Button
          class="npe-shadow__remove"
          icon="reset"
          size="small"
          disabled={disabled}
          label={__("MediaControl.Remove")}
          onClick={clear}
        />
      )}
      {open && !disabled && (
        <Popover
          anchor={anchor.current}
          placement="left-start"
          offset={36}
          class="npe-shadow__popover"
          width={262}
          role="dialog"
          label={__("Shadow.DropShadow")}
          trapFocus
          onClose={() => setOpen(false)}
        >
          <div id={`${prefix}-shadow-popover`}>
            <h3>{__("Shadow.DropShadow")}</h3>
            <div
              ref={grid}
              class="npe-shadow__list"
              role="listbox"
              aria-label={__("Shadow.DropShadows")}
              onKeyDown={(event) => {
                const items = [
                  ...(grid.current?.querySelectorAll<HTMLButtonElement>('[role="option"]') ?? []),
                ];
                if (!items.length) return;
                const index = items.indexOf(
                  grid.current?.ownerDocument.activeElement as HTMLButtonElement,
                );
                let next = index;
                const direction =
                  grid.current && getComputedStyle(grid.current).direction === "rtl" ? -1 : 1;
                if (event.key === "ArrowRight") next += direction;
                else if (event.key === "ArrowLeft") next -= direction;
                else if (event.key === "ArrowDown") next += 4;
                else if (event.key === "ArrowUp") next -= 4;
                else if (event.key === "Home") next = 0;
                else if (event.key === "End") next = items.length - 1;
                else return;
                event.preventDefault();
                items[((next % items.length) + items.length) % items.length]?.focus();
              }}
            >
              {options.map((item, index) => {
                const stored = index === 0 ? "none" : `var:preset|shadow|${item.slug}`;
                const active =
                  selected === stored || (index > 0 && selected === shadowCss(item.value));
                const label = item.name;
                return (
                  <Button
                    key={index === 0 ? "none" : `preset-${item.slug}`}
                    class={`npe-shadow__option ${index === 0 ? "is-unset" : ""}`}
                    role="option"
                    aria-selected={active}
                    label={label}
                    showTooltip
                    tabIndex={
                      active ||
                      (!options.some(
                        (option, i) =>
                          selected === (i === 0 ? "none" : `var:preset|shadow|${option.slug}`) ||
                          (i > 0 && selected === shadowCss(option.value)),
                      ) &&
                        index === 0)
                        ? 0
                        : -1
                    }
                    style={{ boxShadow: shadowCss(item.value) ?? undefined }}
                    onClick={() => {
                      if (!disabled) onChange(active ? null : stored);
                    }}
                  >
                    {active && <WpIcon name="check" size={24} />}
                  </Button>
                );
              })}
            </div>
            <div class="npe-shadow__clear">
              <Button
                variant="tertiary"
                disabled={value == null}
                onClick={() => {
                  if (!disabled) onChange(null);
                }}
              >
                {__("RefControl.Clear")}
              </Button>
            </div>
          </div>
        </Popover>
      )}
    </div>
  );
}

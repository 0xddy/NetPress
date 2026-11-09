/** WordPress 静态排版面板；每次属性操作只发出一个补丁。 */
import type { ComponentChildren } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { __, currentLocale, NumberControl, sprintf, WpIcon } from "@netpress/editor-sdk";
import { Button } from "../../app/components/Button";
import { DropdownMenu, type MenuEntry } from "../../app/components/DropdownMenu";
import { Popover } from "../../app/components/Popover";
import { ToggleControl } from "../../app/sidebar/controls/controls";
import { bindingsOf } from "../../bindings/service";
import type { BlockDefinition } from "../../schema/definitions";
import { typographyAttributes } from "../../schema/typography";
import { GradientRow } from "../colors/GradientRow";
import { ColorRow } from "../colors/ColorRow";
import { colorCounterpart, supportsGradient } from "../../schema/colors";
import type { ThemePalette } from "../controls/types";
import "../../tokens/wp-typography.css";
import "./typography.css";
import type { EditorStore } from "../../ui/store";
import { fittedFontSize } from "../../canvas/fit-text";
import { TextIndentControl } from "./TextIndentControl";
import { BackgroundImageRow } from "../BackgroundImageRow";
import { isViewportTypographyAttribute } from "../../schema/viewport-styles";

interface TypographyPanelProps {
  readonly store?: EditorStore | undefined;
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly palette: ThemePalette;
  readonly prefix: string;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
  readonly announce: (text: string) => void;
  /** 设备或伪状态控件接收已投影的节点。 */
  readonly responsive?: boolean | undefined;
  readonly readResponsiveAttrs?: ((attrs: Readonly<Record<string, unknown>>) => Readonly<Record<string, unknown>>) | undefined;
}

interface Choice {
  readonly value: string;
  readonly label: string;
  readonly content?: ComponentChildren;
}

interface ChoiceProps {
  readonly id: string;
  readonly label: string;
  readonly value: string;
  readonly options: readonly Choice[];
  readonly disabled: boolean;
  readonly onChange: (value: string) => void;
}

/** 字体、外观和长预设列表共用按钮式选择器，弹层内按方向键移动焦点。 */
function TypographySelect({ id, label, value, options, disabled, onChange }: ChoiceProps) {
  const [open, setOpen] = useState(false);
  const anchor = useRef<HTMLButtonElement>(null);
  const list = useRef<HTMLDivElement>(null);
  const selected = options.find((option) => option.value === value);
  useLayoutEffect(() => {
    if (open) {
      const current = list.current?.querySelector<HTMLElement>('[aria-selected="true"]');
      const first = list.current?.querySelector<HTMLElement>('[role="option"]');
      (current ?? first)?.focus();
    }
  }, [open]);
  useLayoutEffect(() => {
    if (disabled) setOpen(false);
  }, [disabled]);
  return (
    <>
      <button
        ref={anchor}
        id={id}
        type="button"
        class="npe-typography__select"
        role="combobox"
        aria-label={label}
        aria-haspopup="listbox"
        aria-expanded={open}
        aria-controls={open ? `${id}-list` : undefined}
        disabled={disabled}
        onClick={() => setOpen(!open)}
        onKeyDown={(event) => {
          if (event.key === "ArrowDown" || event.key === "ArrowUp") {
            event.preventDefault();
            setOpen(true);
          }
        }}
      >
        <span>{selected?.label ?? (value || __("Common.Default"))}</span>
        <WpIcon name="chevron-down" size={18} />
      </button>
      {open && !disabled && (
        <Popover
          anchor={anchor.current}
          placement="bottom-start"
          onClose={() => setOpen(false)}
          focusOnMount={false}
          class="npe-typography__popover"
          width={anchor.current?.offsetWidth}
        >
          <div
            ref={list}
            id={`${id}-list`}
            class="npe-typography__list"
            role="listbox"
            aria-label={label}
            onKeyDown={(event) => {
              const buttons = [
                ...event.currentTarget.querySelectorAll<HTMLButtonElement>("button"),
              ];
              const index = buttons.indexOf(document.activeElement as HTMLButtonElement);
              let next = -1;
              if (event.key === "ArrowDown") next = (index + 1) % buttons.length;
              else if (event.key === "ArrowUp")
                next = (index - 1 + buttons.length) % buttons.length;
              else if (event.key === "Home") next = 0;
              else if (event.key === "End") next = buttons.length - 1;
              else if (event.key === "Tab") setOpen(false);
              if (next >= 0) {
                event.preventDefault();
                buttons[next]?.focus();
              }
            }}
          >
            {options.map((option) => (
              <button
                key={option.value}
                type="button"
                class="npe-typography__option"
                role="option"
                aria-selected={value === option.value}
                tabIndex={-1}
                onClick={() => {
                  onChange(option.value);
                  setOpen(false);
                  anchor.current?.focus();
                }}
              >
                <span>{option.label}</span>
                {value === option.value && <WpIcon name="check" size={18} />}
              </button>
            ))}
          </div>
        </Popover>
      )}
    </>
  );
}

/** 分段按钮保留主题名称作为读屏标签，字号复点不取消。 */
function TypographyChoices({
  id,
  label,
  value,
  options,
  disabled,
  onChange,
  icons = false,
}: ChoiceProps & { readonly icons?: boolean }) {
  const selected = options.findIndex((option) => option.value === value);
  return (
    <div
      id={id}
      class={`npe-typography__choices${icons ? " is-icons" : ""}`}
      role={icons ? "group" : "radiogroup"}
      aria-label={label}
      aria-disabled={disabled}
      onKeyDown={(event) => {
        const buttons = [...event.currentTarget.querySelectorAll<HTMLButtonElement>("button")];
        const index = buttons.indexOf(document.activeElement as HTMLButtonElement);
        let next = -1;
        if (event.key === "ArrowRight" || event.key === "ArrowDown")
          next = (index + 1) % options.length;
        else if (event.key === "ArrowLeft" || event.key === "ArrowUp")
          next = (index - 1 + options.length) % options.length;
        else if (event.key === "Home") next = 0;
        else if (event.key === "End") next = options.length - 1;
        if (disabled || next < 0) return;
        event.preventDefault();
        onChange(options[next]!.value);
        buttons[next]?.focus();
      }}
    >
      {options.map((option, index) => (
        <button
          key={option.value}
          type="button"
          role={icons ? undefined : "radio"}
          aria-label={option.label}
          aria-checked={icons ? undefined : option.value === value}
          aria-pressed={icons ? option.value === value : undefined}
          title={option.label}
          disabled={disabled}
          tabIndex={icons || index === Math.max(0, selected) ? 0 : -1}
          onClick={() => onChange(icons && option.value === value ? "" : option.value)}
        >
          {option.content ?? option.label}
        </button>
      ))}
    </div>
  );
}

const SIZE_UNITS = ["px", "em", "rem", "vw", "vh"];
const SPACING_UNITS = ["px", "%", "em", "rem", "vw", "vh"];
const QUANTITY = /^-?(?:\d+(?:\.\d+)?|\.\d+)$/;

/** 单位切换保留数值；空值只记录单位，不生成 CSS 属性。 */
export function LengthControl({
  id,
  label,
  value,
  disabled,
  spacing = false,
  allowedUnits,
  rangeDefault,
  pixelRangeMaximum,
  onChange,
}: {
  readonly id: string;
  readonly label: string;
  readonly value: string;
  readonly disabled: boolean;
  readonly spacing?: boolean;
  readonly allowedUnits?: readonly string[];
  readonly rangeDefault?: number;
  readonly pixelRangeMaximum?: number;
  readonly onChange: (value: string | null) => void;
}) {
  const [emptyUnit, setEmptyUnit] = useState("px");
  const parsed = /^(-?(?:\d+(?:\.\d+)?|\.\d+))(px|%|em|rem|vw|vh)?$/.exec(value);
  const quantity = parsed?.[1] ?? "";
  const unit = parsed?.[2] ?? emptyUnit;
  const units = allowedUnits ?? (spacing ? SPACING_UNITS : SIZE_UNITS);
  const step = unit === "px" ? 1 : ["em", "rem"].includes(unit) ? 0.01 : 0.1;
  const maximum = unit === "px" ? (pixelRangeMaximum ?? 100) : 10;
  return (
    <div class={`npe-typography__length ${spacing ? "" : "has-slider"}`}>
      <div class="npe-typography__unit-input">
        <input
          id={id}
          type="number"
          aria-label={label}
          value={quantity}
          min={spacing ? undefined : 0}
          step={step}
          disabled={disabled}
          onKeyDown={(event) => {
            if (disabled || (event.key !== "ArrowUp" && event.key !== "ArrowDown")) return;
            event.preventDefault();
            const next =
              Math.round(
                (Number(quantity || 0) +
                  (event.key === "ArrowUp" ? 1 : -1) * step * (event.shiftKey ? 10 : 1)) *
                  100,
              ) / 100;
            onChange(`${spacing ? next : Math.max(0, next)}${unit}`);
          }}
          onInput={(event) => {
            const input = event.currentTarget;
            if (input.validity.badInput) return;
            if (input.value === "") onChange(null);
            else if (QUANTITY.test(input.value) && (spacing || !input.value.startsWith("-")))
              onChange(`${input.value}${unit}`);
          }}
        />
        <select
          aria-label={__("UnitInput.SelectUnit")}
          value={unit}
          disabled={disabled}
          onChange={(event) => {
            const nextUnit = event.currentTarget.value;
            setEmptyUnit(nextUnit);
            if (quantity !== "") onChange(`${quantity}${nextUnit}`);
          }}
        >
          {units.map((item) => (
            <option key={item} value={item}>
              {item}
            </option>
          ))}
        </select>
      </div>
      {!spacing && (
        <input
          class="npe-typography__range"
          type="range"
          aria-label={label}
          min={0}
          max={maximum}
          step={unit === "px" ? 1 : 0.1}
          value={quantity === "" ? (rangeDefault ?? maximum / 2) : Number(quantity)}
          disabled={disabled}
          onInput={(event) => onChange(`${event.currentTarget.value}${unit}`)}
        />
      )}
    </div>
  );
}

function FontSizeControl({
  attrs,
  palette,
  prefix,
  disabled,
  onChange,
}: {
  readonly attrs: Node["attrs"];
  readonly palette: ThemePalette;
  readonly prefix: string;
  readonly disabled: boolean;
  readonly onChange: TypographyPanelProps["onChange"];
}) {
  const [custom, setCustom] = useState(!!attrs.customFontSize);
  const preset = palette.fontSizes.find((item) => item.slug === attrs.fontSize);
  const labels = ["S", "M", "L", "XL", "XXL"];
  const options = palette.fontSizes.map((item, index) => ({
    value: item.slug,
    label: item.name || item.slug,
    content: labels[index],
  }));
  const choose = (value: string) => onChange({ fontSize: value || null, customFontSize: null });
  return (
    <div class="npe-typography__full">
      <div class="npe-typography__size-heading">
        <label class="npe-typography__label" for={`${prefix}-fontSize`}>
          {__("TypographyPanel.FontSize")}
        </label>
        <Button
          icon="settings"
          size="small"
          label={custom ? __("TypographyPanel.UseSizePreset") : __("TypographyPanel.SetCustomSize")}
          disabled={disabled}
          pressed={custom}
          onClick={() => setCustom(!custom)}
        />
      </div>
      {custom ? (
        <LengthControl
          id={`${prefix}-fontSize`}
          label={__("TypographyPanel.FontSize")}
          value={attrs.customFontSize ?? preset?.value ?? ""}
          disabled={disabled}
          onChange={(value) => onChange({ customFontSize: value, fontSize: null })}
        />
      ) : palette.fontSizes.length > 5 ? (
        <TypographySelect
          id={`${prefix}-fontSize`}
          label={__("TypographyPanel.FontSize")}
          value={attrs.fontSize ?? ""}
          options={[{ value: "", label: __("Common.Default") }, ...options]}
          disabled={disabled}
          onChange={choose}
        />
      ) : (
        <TypographyChoices
          id={`${prefix}-fontSize`}
          label={__("TypographyPanel.FontSize")}
          value={attrs.customFontSize ? "" : (attrs.fontSize ?? "")}
          options={options}
          disabled={disabled}
          onChange={choose}
        />
      )}
    </div>
  );
}

function LineHeightControl({
  id,
  value,
  disabled,
  onChange,
}: {
  readonly id: string;
  readonly value: string;
  readonly disabled: boolean;
  readonly onChange: (value: string | null) => void;
}) {
  const step = (direction: number) =>
    onChange(
      String(Math.max(0, Math.round((Number(value || 1.5) + direction * 0.01) * 100) / 100)),
    );
  return (
    <div class="npe-typography__number">
      <input
        id={id}
        type="number"
        min={0}
        step={0.01}
        placeholder="1.5"
        value={value}
        disabled={disabled}
        onInput={(event) => {
          const input = event.currentTarget;
          if (input.validity.badInput) return;
          if (input.value === "") onChange(null);
          else if (QUANTITY.test(input.value) && !input.value.startsWith("-"))
            onChange(input.value);
        }}
      />
      <span class="npe-typography__steppers">
        <button
          type="button"
          aria-label={__("TypographyPanel.Increment")}
          disabled={disabled}
          onClick={() => step(1)}
        >
          <WpIcon name="plus" />
        </button>
        <button
          type="button"
          aria-label={__("TypographyPanel.Decrement")}
          disabled={disabled}
          onClick={() => step(-1)}
        >
          <WpIcon name="reset" />
        </button>
      </span>
    </div>
  );
}

/** SDK 图标表尚无这三个图标，路径取自参考站的 WordPress 图标源码。 */
const CASE_PATHS = {
  uppercase:
    "M6.1 6.8L2.1 18h1.6l1.1-3h4.3l1.1 3h1.6l-4-11.2H6.1zm-.8 6.8L7 8.9l1.7 4.7H5.3zm15.1-.7c-.4-.5-.9-.8-1.6-1 .4-.2.7-.5.8-.9.2-.4.3-.9.3-1.4 0-.9-.3-1.6-.8-2-.6-.5-1.3-.7-2.4-.7h-3.5V18h4.2c1.1 0 2-.3 2.6-.8.6-.6 1-1.4 1-2.4-.1-.8-.3-1.4-.6-1.9zm-5.7-4.7h1.8c.6 0 1.1.1 1.4.4.3.2.5.7.5 1.3 0 .6-.2 1.1-.5 1.3-.3.2-.8.4-1.4.4h-1.8V8.2zm4 8c-.4.3-.9.5-1.5.5h-2.6v-3.8h2.6c1.4 0 2 .6 2 1.9.1.6-.1 1-.5 1.4z",
  lowercase:
    "M11 16.8c-.1-.1-.2-.3-.3-.5v-2.6c0-.9-.1-1.7-.3-2.2-.2-.5-.5-.9-.9-1.2-.4-.2-.9-.3-1.6-.3-.5 0-1 .1-1.5.2s-.9.3-1.2.6l.2 1.2c.4-.3.7-.4 1.1-.5.3-.1.7-.2 1-.2.6 0 1 .1 1.3.4.3.2.4.7.4 1.4-1.2 0-2.3.2-3.3.7s-1.4 1.1-1.4 2.1c0 .7.2 1.2.7 1.6.4.4 1 .6 1.8.6.9 0 1.7-.4 2.4-1.2.1.3.2.5.4.7.1.2.3.3.6.4.3.1.6.1 1.1.1h.1l.2-1.2h-.1c-.4.1-.6 0-.7-.1zM9.2 16c-.2.3-.5.6-.9.8-.3.1-.7.2-1.1.2-.4 0-.7-.1-.9-.3-.2-.2-.3-.5-.3-.9 0-.6.2-1 .7-1.3.5-.3 1.3-.4 2.5-.5v2zm10.6-3.9c-.3-.6-.7-1.1-1.2-1.5-.6-.4-1.2-.6-1.9-.6-.5 0-.9.1-1.4.3-.4.2-.8.5-1.1.8V6h-1.4v12h1.3l.2-1c.2.4.6.6 1 .8.4.2.9.3 1.4.3.7 0 1.2-.2 1.8-.5.5-.4 1-.9 1.3-1.5.3-.6.5-1.3.5-2.1-.1-.6-.2-1.3-.5-1.9zm-1.7 4c-.4.5-.9.8-1.6.8s-1.2-.2-1.7-.7c-.4-.5-.7-1.2-.7-2.1 0-.9.2-1.6.7-2.1.4-.5 1-.7 1.7-.7s1.2.3 1.6.8c.4.5.6 1.2.6 2s-.2 1.4-.6 2z",
  capitalize:
    "M7.1 6.8L3.1 18h1.6l1.1-3h4.3l1.1 3h1.6l-4-11.2H7.1zm-.8 6.8L8 8.9l1.7 4.7H6.3zm14.5-1.5c-.3-.6-.7-1.1-1.2-1.5-.6-.4-1.2-.6-1.9-.6-.5 0-.9.1-1.4.3-.4.2-.8.5-1.1.8V6h-1.4v12h1.3l.2-1c.2.4.6.6 1 .8.4.2.9.3 1.4.3.7 0 1.2-.2 1.8-.5.5-.4 1-.9 1.3-1.5.3-.6.5-1.3.5-2.1-.1-.6-.2-1.3-.5-1.9zm-1.7 4c-.4.5-.9.8-1.6.8s-1.2-.2-1.7-.7c-.4-.5-.7-1.2-.7-2.1 0-.9.2-1.6.7-2.1.4-.5 1-.7 1.7-.7s1.2.3 1.6.8c.4.5.6 1.2.6 2 .1.8-.2 1.4-.6 2z",
};

/** 区块切换后重新登记可选项；属性更新仍沿用本次显隐状态。 */
export function TypographyPanel(props: TypographyPanelProps) {
  return (
    <TypographySession
      key={`${props.prefix}-${props.definition.name}-${props.node.attrs.id}`}
      {...props}
    />
  );
}

function TypographySession({
  store,
  definition,
  node,
  palette,
  prefix,
  onChange,
  announce,
  responsive,
  readResponsiveAttrs,
}: TypographyPanelProps) {
  const supports = definition.supports;
  const hasTextColor = supports?.textColor;
  const hasBackgroundColor = supports?.backgroundColor;
  const hasGradient = supportsGradient(definition);
  const hasImage =
    !!definition.attributes.backgroundImage && !!store &&
    (responsive ? !!readResponsiveAttrs : ["core/quote", "core/group", "core/post-content", "core/accordion"].includes(definition.name));
  const supported = typographyAttributes(definition).filter(name => !responsive || isViewportTypographyAttribute(name));
  const dropCap =
    !responsive && definition.name === "core/paragraph" && definition.attributes.dropCap?.type === "boolean";
  const bindings = bindingsOf(node);
  const attrs = node.attrs;
  const text = (name: string): string => attrs[name] ?? "";
  const readOnly = store?.canvas.view.editable === false || (!!responsive && !!bindings.viewportStyles);
  const bound = (names: readonly string[]) => readOnly || names.some((name) => !!bindings[name]);
  const [, setMeasurementTick] = useState(0);
  const warned = useRef(false);
  useLayoutEffect(() => store?.subscribe(() => setMeasurementTick((tick) => tick + 1)), [store]);
  const measuredSize = store ? fittedFontSize(store.state, String(node.attrs.id)) : null;
  const smallFit =
    !responsive && node.attrs.fitText === true && measuredSize !== null && measuredSize > 0 && measuredSize < 12;
  useLayoutEffect(() => {
    if (!smallFit) warned.current = false;
    if (smallFit && !warned.current) {
      warned.current = true;
      announce(__("TypographyPanel.FitTextSmallWarning"));
    }
  }, [smallFit, announce]);
  const [visibility, setVisibility] = useState<Readonly<Record<string, boolean>>>({});

  const optional = [
    { id: "fontFamily", label: __("TypographyPanel.Font"), attrs: ["fontFamily"] },
    {
      id: "appearance",
      label: __("TypographyPanel.Appearance"),
      attrs: ["fontWeight", "fontStyle"],
    },
    { id: "lineHeight", label: __("TypographyPanel.LineHeight"), attrs: ["lineHeight"] },
    { id: "letterSpacing", label: __("TypographyPanel.LetterSpacing"), attrs: ["letterSpacing"] },
    { id: "textDecoration", label: __("TypographyPanel.Decoration"), attrs: ["textDecoration"] },
    { id: "textTransform", label: __("TypographyPanel.LetterCase"), attrs: ["textTransform"] },
    { id: "textIndent", label: __("TypographyPanel.LineIndent"), attrs: ["textIndent"] },
    { id: "textColumns", label: __("TypographyPanel.TextColumns"), attrs: ["textColumns"] },
    { id: "writingMode", label: __("TypographyPanel.Orientation"), attrs: ["writingMode"] },
    { id: "fitText", label: __("TypographyPanel.FitText"), attrs: ["fitText"] },
    { id: "dropCap", label: __("TypographyPanel.DropCap"), attrs: ["dropCap"] },
  ]
    .map((item) => ({
      ...item,
      attrs: item.attrs.filter(
        (name) => supported.includes(name) || (name === "dropCap" && dropCap),
      ),
    }))
    .filter((item) => item.attrs.length > 0);
  const defaults = supports?.defaultControls?.typography;
  const defaultVisible = (id: string, names: readonly string[]) =>
    defaults?.some((key) => key === id || names.includes(key)) ?? false;
  const visible = (item: (typeof optional)[number]) =>
    defaultVisible(item.id, item.attrs) ||
    (visibility[item.id] ??
      item.attrs.some((name) => (name === "dropCap" ? node.attrs[name] === true : !!text(name))));
  const hintedVisible = (id: string, category: string, names: readonly string[]) =>
    (supports?.defaultControls?.[category]?.includes(id === "gradient" ? "background" : id) ??
      true) ||
    (visibility[id] ?? names.some((name) => !!text(name)));
  const hintedItem = (
    id: string,
    label: string,
    category: string,
    names: readonly string[],
  ): MenuEntry => ({
    id,
    label,
    checked: hintedVisible(id, category, names),
    disabled:
      bound(names) ||
      (supports?.defaultControls?.[category]?.includes(id === "gradient" ? "background" : id) ??
        true),
    closeOnSelect: false,
    onSelect: () => {
      if (bound(names)) return;
      const show = !hintedVisible(id, category, names);
      setVisibility((current) => ({ ...current, [id]: show }));
      if (!show) reset(names);
    },
  });
  const reset = (names: readonly string[]) => {
    if (readOnly) return;
    const entries = names
      .filter((name) => {
        const counterpart = colorCounterpart(name);
        return !bindings[name] && !(counterpart && bindings[counterpart]);
      })
      .map((name) => [name, name === "dropCap" ? false : null]);
    if (entries.length) onChange(Object.fromEntries(entries), !!responsive);
  };
  const fixed: MenuEntry[] = [];
  if (hasTextColor)
    fixed.push(hintedItem("text", __("ColorRow.Color"), "color", ["textColor", "customTextColor"]));
  if (supports?.fontSize)
    fixed.push(
      hintedItem("fontSize", __("DimensionsPanel.Size"), "typography", [
        "fontSize",
        "customFontSize",
      ]),
    );
  const hasTypography = fixed.length > 0 || optional.length > 0;
  if (!hasTypography && !hasBackgroundColor && !hasGradient && !hasImage) return null;

  // 主题契约没有字体字面集合，按 WP 系统字体分支提供完整外观表。
  const weights = [
    __("TypographyPanel.Thin"),
    __("TypographyPanel.ExtraLight"),
    __("TypographyPanel.Light"),
    __("TypographyPanel.Regular"),
    __("Sizes.Medium"),
    __("TypographyPanel.SemiBold"),
    __("Main.Bold"),
    __("TypographyPanel.ExtraBold"),
    __("TypographyPanel.Black"),
    __("TypographyPanel.ExtraBlack"),
  ];
  const weightOptions = supports?.fontWeight
    ? weights.map((label, index) => ({ value: String((index + 1) * 100), label }))
    : [{ value: "", label: "" }];
  const styleOptions = supports?.fontStyle ? ["normal", "italic"] : [""];
  const appearanceOptions = [
    { value: "", label: __("Common.Default") },
    ...styleOptions.flatMap((style) =>
      weightOptions.map((weight) => ({
        value: `${style}/${weight.value}`,
        label:
          style === "italic"
            ? [weight.label, __("Main.Italic")].filter(Boolean).join(" ")
            : weight.label || __("TypographyPanel.Regular"),
      })),
    ),
  ];
  const weight = text("fontWeight");
  const style = text("fontStyle");
  const appearanceValue =
    (supports?.fontWeight && weight) || (supports?.fontStyle && style)
      ? `${supports?.fontStyle ? style || "normal" : ""}/${supports?.fontWeight ? ({ normal: "400", bold: "700" }[weight] ?? weight) || "400" : ""}`
      : "";

  const field = (item: (typeof optional)[number]) => {
    const id = `${prefix}-${item.id}`;
    const disabled = bound(item.attrs);
    const change = (value: string | null) => onChange({ [item.id]: value });
    switch (item.id) {
      case "fontFamily":
        return (
          <TypographySelect
            id={id}
            label={item.label}
            value={text("fontFamily")}
            options={[
              { value: "", label: __("Common.Default") },
              ...(palette.fontFamilies ?? []).map((preset) => ({
                value: preset.slug,
                label: preset.name || preset.slug,
              })),
            ]}
            disabled={disabled}
            onChange={(value) => change(value || null)}
          />
        );
      case "appearance":
        return (
          <TypographySelect
            id={id}
            label={item.label}
            value={appearanceValue}
            options={appearanceOptions}
            disabled={disabled}
            onChange={(value) => {
              const [nextStyle, nextWeight] = value.split("/");
              onChange(
                Object.fromEntries(
                  item.attrs.map((name) => [
                    name,
                    (name === "fontWeight" ? nextWeight : nextStyle) || null,
                  ]),
                ),
              );
            }}
          />
        );
      case "lineHeight":
        return (
          <LineHeightControl id={id} value={text(item.id)} disabled={disabled} onChange={change} />
        );
      case "letterSpacing":
        return (
          <LengthControl
            id={id}
            label={item.label}
            value={text(item.id)}
            disabled={disabled}
            spacing
            onChange={change}
          />
        );
      case "textDecoration":
        return (
          <TypographyChoices
            icons
            id={id}
            label={item.label}
            value={text(item.id)}
            disabled={disabled}
            onChange={(value) => change(value || null)}
            options={[
              { value: "none", label: __("ColorControl.None"), content: <WpIcon name="reset" /> },
              {
                value: "underline",
                label: __("TypographyPanel.Underline"),
                content: <WpIcon name="format-underline" />,
              },
              {
                value: "line-through",
                label: __("Main.Strikethrough"),
                content: <WpIcon name="format-strikethrough" />,
              },
            ]}
          />
        );
      case "textTransform":
        return (
          <TypographyChoices
            icons
            id={id}
            label={item.label}
            value={text(item.id)}
            disabled={disabled}
            onChange={(value) => change(value || null)}
            options={[
              { value: "none", label: __("ColorControl.None"), content: <WpIcon name="reset" /> },
              ...(["uppercase", "lowercase", "capitalize"] as const).map((value, index) => ({
                value,
                label: [
                  __("TypographyPanel.Uppercase"),
                  __("TypographyPanel.Lowercase"),
                  __("TypographyPanel.Capitalize"),
                ][index]!,
                content: (
                  <svg
                    width="24"
                    height="24"
                    viewBox="0 0 24 24"
                    fill="currentColor"
                    aria-hidden="true"
                  >
                    <path d={CASE_PATHS[value]} />
                  </svg>
                ),
              })),
            ]}
          />
        );
      case "textIndent":
        return (
          <TextIndentControl
            id={id}
            label={item.label}
            value={text(item.id)}
            disabled={disabled}
            onChange={change}
          />
        );
      case "textColumns":
        return (
          <div class="npe-typography__columns">
            <NumberControl
              id={id}
              label={item.label}
              value={attrs.textColumns ?? null}
              min={1}
              max={6}
              step={1}
              disabled={disabled}
              onChange={(value) => onChange({ textColumns: value })}
            />
            <span class="npe-typography__column-steppers">
              {([1, -1] as const).map((direction) => (
                <button
                  type="button"
                  disabled={disabled}
                  aria-label={(direction === 1 ? __("TypographyPanel.IncreaseColumns") : __("TypographyPanel.DecreaseColumns"))}
                  onClick={(event) => {
                    document.getElementById(id)?.dispatchEvent(
                      new KeyboardEvent("keydown", {
                        key: direction === 1 ? "ArrowUp" : "ArrowDown",
                        shiftKey: event.shiftKey,
                        bubbles: true,
                      }),
                    );
                  }}
                >
                  <WpIcon name={direction === 1 ? "chevron-up" : "chevron-down"} size={18} />
                </button>
              ))}
            </span>
          </div>
        );
      case "writingMode": {
        const direction = document.documentElement.dir || document.body.dir;
        const rtl = direction
          ? direction === "rtl"
          : /^(ar|fa|he|ur|ps|sd|ug|yi)(-|_|$)/i.test(currentLocale());
        return (
          <TypographyChoices
            icons
            id={id}
            label={item.label}
            value={text(item.id)}
            disabled={disabled}
            onChange={(value) => change(value || null)}
            options={[
              {
                value: "horizontal-tb",
                label: __("TypographyPanel.Horizontal"),
                content: <WpIcon name="text-horizontal" />,
              },
              {
                value: rtl ? "vertical-lr" : "vertical-rl",
                label: __("TypographyPanel.Vertical"),
                content: <WpIcon name="text-vertical" />,
              },
            ]}
          />
        );
      }
      case "fitText":
        return (
          <ToggleControl
            label={item.label}
            checked={node.attrs.fitText === true}
            disabled={
              disabled || (node.attrs.fitText !== true && bound(["fontSize", "customFontSize"]))
            }
            help={(node.attrs.fitText === true ? __("TypographyPanel.FitTextHelp") : __("TypographyPanel.FitTextResetHelp"))}
            onChange={(value) =>
              onChange(
                value ? { fitText: true, fontSize: null, customFontSize: null } : { fitText: null },
              )
            }
          />
        );
      case "dropCap":
        return (
          <ToggleControl
            label={item.label}
            checked={node.attrs.dropCap === true}
            disabled={disabled}
            help={
              node.attrs.dropCap === true
                ? __("TypographyPanel.ShowingLargeInitialLetter")
                : __("TypographyPanel.ShowALargeInitialLetter")
            }
            onChange={(value) => onChange({ dropCap: value })}
          />
        );
    }
  };

  return (
    <div class="npe-typography-panels">
      {hasTypography && (
        <section class="npe-typography" aria-labelledby={`${prefix}-typography-heading`}>
          <div class="npe-typography__heading">
            <h2 id={`${prefix}-typography-heading`}>{__("BlockPanel.Typography")}</h2>
            <DropdownMenu
              key={readOnly ? "disabled" : "editable"}
              toggleProps={{ size: "small", disabled: readOnly }}
              icon="more-vertical"
              label={__("TypographyPanel.TypographyOptions")}
              groups={[
                {
                  label: __("BlockPanel.Typography"),
                  items: [
                    ...fixed,
                    ...optional.map((item) => ({
                      id: item.id,
                      label: item.label,
                      ariaLabel: sprintf(
                        visible(item) ? __("BindingsPanel.HideAndReset") : __("BindingsPanel.Show"),
                        item.label,
                      ),
                      checked: visible(item),
                      disabled:
                        bound(item.attrs) ||
                        (defaultVisible(item.id, item.attrs) &&
                          !item.attrs.some((name) => !!text(name))),
                      closeOnSelect: false,
                      onSelect: () => {
                        if (bound(item.attrs)) return;
                        if (defaultVisible(item.id, item.attrs)) {
                          reset(item.attrs);
                          return;
                        }
                        const show = !visible(item);
                        setVisibility((current) => ({ ...current, [item.id]: show }));
                        if (show) announce(sprintf(__("LayoutPanel.IsNowVisible"), item.label));
                        else reset(item.attrs);
                      },
                    })),
                  ],
                },
                {
                  items: [
                    {
                      id: "reset",
                      label: __("BindingsPanel.ResetAll"),
                      disabled:
                        readOnly ||
                        (!optional.some(visible) &&
                          ![
                            ...supported,
                            ...(hasTextColor ? ["textColor", "customTextColor"] : []),
                          ].some((name) => !!text(name) && !bound([name]))),
                      onSelect: () => {
                        reset([
                          ...supported,
                          ...(hasTextColor ? ["textColor", "customTextColor"] : []),
                          ...(dropCap ? ["dropCap"] : []),
                        ]);
                        setVisibility(Object.fromEntries(optional.map((item) => [item.id, false])));
                      },
                    },
                  ],
                },
              ]}
            />
          </div>
          <div class="npe-typography__grid">
            {hasTextColor &&
              hintedVisible("text", "color", ["textColor", "customTextColor"]) && (
                <ColorRow
                  id={`${prefix}-textColor`}
                  preset={node.attrs.textColor ?? null}
                  custom={node.attrs.customTextColor ?? null}
                  palette={palette.colors}
                  disabled={bound(["textColor", "customTextColor"])}
                  onChange={(preset, custom) =>
                    onChange({ textColor: preset, customTextColor: custom })
                  }
                />
              )}
            {supports?.fontSize &&
              hintedVisible("fontSize", "typography", ["fontSize", "customFontSize"]) && (
                <FontSizeControl
                  attrs={attrs}
                  palette={palette}
                  prefix={prefix}
                  disabled={bound(["fontSize", "customFontSize"]) || (!!responsive && node.attrs.fitText === true)}
                  onChange={(patch, separateHistory) => {
                    const changesSize = !!patch.fontSize || !!patch.customFontSize;
                    if (!responsive && changesSize && supports?.fitText && bound(["fitText"])) return;
                    onChange(
                      !responsive && changesSize && supports?.fitText ? { ...patch, fitText: null } : patch,
                      separateHistory,
                    );
                  }}
                />
              )}
            {smallFit && (
              <div class="npe-typography__full npe-typography__warning" role="status">
                {__("TypographyPanel.FitTextSmallWarning")}
              </div>
            )}
            {optional.filter(visible).map((item) => (
              <div
                key={item.id}
                class={
                  [
                    "fontFamily",
                    "appearance",
                    "textDecoration",
                    "textTransform",
                    "dropCap",
                    "textIndent",
                    "writingMode",
                    "fitText",
                  ].includes(item.id)
                    ? "npe-typography__full"
                    : "npe-typography__field"
                }
              >
                {!["dropCap", "fitText", "textColumns"].includes(item.id) && (
                  <label class="npe-typography__label" for={`${prefix}-${item.id}`}>
                    {item.label}
                  </label>
                )}
                {field(item)}
              </div>
            ))}
          </div>
        </section>
      )}
      {(hasBackgroundColor || hasGradient || hasImage) && (
        <section class="npe-typography" aria-labelledby={`${prefix}-background-heading`}>
          <div class="npe-typography__heading">
            <h2 id={`${prefix}-background-heading`}>{__("Supports.Background")}</h2>
            <DropdownMenu
              key={readOnly ? "disabled" : "editable"}
              toggleProps={{ size: "small", disabled: readOnly }}
              icon="more-vertical"
              label={__("TypographyPanel.BackgroundOptions")}
              groups={[
                {
                  label: __("Supports.Background"),
                  items: [
                    ...(hasImage
                      ? [
                          {
                            id: "backgroundImage",
                            label: __("BackgroundImage.Image"),
                            checked: true,
                            disabled: true,
                          },
                        ]
                      : []),
                    ...(supports?.backgroundColor
                      ? [
                          hintedItem("background", __("ColorRow.Color"), "color", [
                            "backgroundColor",
                            "customBackgroundColor",
                          ]),
                        ]
                      : []),
                    ...(hasGradient
                      ? [
                          hintedItem("gradient", __("GradientRow.Gradient"), "color", [
                            "gradient",
                            "customGradient",
                          ]),
                        ]
                      : []),
                  ],
                },
                {
                  items: [
                    {
                      id: "reset",
                      label: __("BindingsPanel.ResetAll"),
                      disabled:
                        readOnly ||
                        ![
                          "backgroundColor",
                          "customBackgroundColor",
                          "gradient",
                          "customGradient",
                        ].some(
                          (name) =>
                            !!node.attrs[name] && !bound([name, colorCounterpart(name) ?? name]),
                        ),
                      onSelect: () =>
                        reset([
                          "backgroundColor",
                          "customBackgroundColor",
                          ...(hasGradient ? ["gradient", "customGradient"] : []),
                        ]),
                    },
                  ],
                },
              ]}
            />
          </div>
          {hasImage && (
            <BackgroundImageRow store={store!} node={node} prefix={prefix} onChange={onChange}
              readResponsiveAttrs={readResponsiveAttrs} disabled={readOnly} />
          )}
          {supports?.backgroundColor &&
            hintedVisible("background", "color", ["backgroundColor", "customBackgroundColor"]) && (
              <ColorRow
                id={`${prefix}-backgroundColor`}
                preset={node.attrs.backgroundColor ?? null}
                custom={node.attrs.customBackgroundColor ?? null}
                palette={palette.colors}
                disabled={bound(["backgroundColor", "customBackgroundColor"])}
                onChange={(preset, custom) =>
                  onChange({ backgroundColor: preset, customBackgroundColor: custom })
                }
              />
            )}
          {hasGradient && hintedVisible("gradient", "color", ["gradient", "customGradient"]) && (
            <GradientRow
              id={`${prefix}-gradient`}
              preset={node.attrs.gradient ?? null}
              custom={node.attrs.customGradient ?? null}
              palette={palette.gradients ?? []}
              disabled={bound(["gradient", "customGradient"])}
              onChange={(preset, custom) => onChange({ gradient: preset, customGradient: custom })}
            />
          )}
        </section>
      )}
    </div>
  );
}

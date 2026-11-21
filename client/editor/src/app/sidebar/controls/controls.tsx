/**
 * 设置侧栏用的表单件（照 WordPress components 的 RadioControl / CheckboxControl / TextControl / TextareaControl /
 * SelectControl / ToggleControl / ToggleGroupControl 与弹出层的 InspectorPopoverHeader）：
 * 标签 11px 600 大写、输入框 40 高 1px #949494 圆角 2、帮助 12px 灰字；单选 / 复选 16px、开关 32×16。
 * 只管样子与无障碍关系，值由调用方给、改了回调。
 */
import type { ComponentChildren } from "preact";
import { useId } from "preact/hooks";
import { __, WpIcon } from "@netpress/editor-sdk";
import { Button } from "../../components/Button";
import "./controls.css";

/** 读屏可见、眼睛看不见。 */
export function VisuallyHidden({
  children,
  as = "span",
  id,
}: {
  readonly children?: ComponentChildren;
  readonly as?: "span" | "legend" | "label";
  readonly id?: string | undefined;
}) {
  const Tag = as;
  return (
    <Tag class="npe-sb-visually-hidden" id={id}>
      {children}
    </Tag>
  );
}

/** 弹出层的标题行（同 WP 的 InspectorPopoverHeader）：标题 + 动作（「现在」）+ ×。 */
export function PopoverHeader({
  title,
  onClose,
  actions,
}: {
  readonly title: string;
  readonly onClose?: () => void;
  readonly actions?: ComponentChildren;
}) {
  return (
    <div class="npe-sb-popover-header">
      <h2 class="npe-sb-popover-header__title">{title}</h2>
      <span class="npe-sb-popover-header__spacer" />
      {actions}
      {onClose && (
        <Button
          class="npe-sb-popover-header__close"
          size="small"
          icon="close-small"
          label={__("Common.Close")}
          onClick={onClose}
        />
      )}
    </div>
  );
}

/** 单选的一项。 */
export interface RadioOption {
  readonly value: string;
  readonly label: string;
  readonly description?: string | undefined;
  readonly disabled?: boolean | undefined;
}

/** 单选组（同 WP 的 RadioControl：每项下面一行灰色说明）。 */
export function RadioControl({
  label,
  hideLabel = true,
  options,
  selected,
  onChange,
  class: className,
}: {
  readonly label: string;
  readonly hideLabel?: boolean | undefined;
  readonly options: readonly RadioOption[];
  readonly selected: string;
  readonly onChange: (value: string) => void;
  readonly class?: string | undefined;
}) {
  const id = useId();
  return (
    <fieldset class={`npe-sb-radio ${className ?? ""}`} role="radiogroup">
      {hideLabel ? (
        <VisuallyHidden as="legend">{label}</VisuallyHidden>
      ) : (
        <legend class="npe-sb-label">{label}</legend>
      )}
      <div class="npe-sb-radio__options">
        {options.map((option, index) => {
          const optionId = `${id}-${index}`;
          return (
            <div class="npe-sb-radio__option" key={option.value}>
              <input
                id={optionId}
                class="npe-sb-radio__input"
                type="radio"
                name={id}
                value={option.value}
                checked={option.value === selected}
                disabled={option.disabled}
                aria-describedby={option.description ? `${optionId}-description` : undefined}
                onChange={() => onChange(option.value)}
              />
              <label class="npe-sb-radio__label" for={optionId}>
                {option.label}
              </label>
              {option.description && (
                <p class="npe-sb-radio__description" id={`${optionId}-description`}>
                  {option.description}
                </p>
              )}
            </div>
          );
        })}
      </div>
    </fieldset>
  );
}

/** 复选框（同 WP 的 CheckboxControl：16px 方框，勾上是主题色底白勾）。 */
export function CheckboxControl({
  label,
  help,
  checked,
  onChange,
  disabled,
  class: className,
}: {
  readonly label: ComponentChildren;
  readonly help?: string | undefined;
  readonly checked: boolean;
  readonly onChange: (checked: boolean) => void;
  readonly disabled?: boolean | undefined;
  readonly class?: string | undefined;
}) {
  const id = useId();
  return (
    <div class={`npe-sb-checkbox ${className ?? ""}`}>
      <div class="npe-sb-checkbox__field">
        <span class="npe-sb-checkbox__box">
          <input
            id={id}
            class="npe-sb-checkbox__input"
            type="checkbox"
            checked={checked}
            disabled={disabled}
            aria-describedby={help ? `${id}-help` : undefined}
            onChange={(event) => onChange(event.currentTarget.checked)}
          />
          {checked && (
            <span class="npe-sb-checkbox__check" aria-hidden="true">
              <WpIcon name="check" size={20} />
            </span>
          )}
        </span>
        <label class="npe-sb-checkbox__label" for={id}>
          {label}
        </label>
      </div>
      {help && (
        <p class="npe-sb-help npe-sb-checkbox__help" id={`${id}-help`}>
          {help}
        </p>
      )}
    </div>
  );
}

/** 开关（同 WP 的 ToggleControl：32×16 轨道、12px 圆点，开的时候主题色）。 */
export function ToggleControl({
  label,
  help,
  checked,
  onChange,
  disabled,
}: {
  readonly label: string;
  readonly help?: string | undefined;
  readonly checked: boolean;
  readonly onChange: (checked: boolean) => void;
  readonly disabled?: boolean | undefined;
}) {
  const id = useId();
  return (
    <div class="npe-sb-toggle">
      <div class="npe-sb-toggle__field">
        <span class={`npe-sb-toggle__switch ${checked ? "is-checked" : ""}`}>
          <input
            id={id}
            class="npe-sb-toggle__input"
            type="checkbox"
            role="switch"
            checked={checked}
            disabled={disabled}
            aria-describedby={help ? `${id}-help` : undefined}
            onChange={(event) => onChange(event.currentTarget.checked)}
          />
          <span class="npe-sb-toggle__track" />
          <span class="npe-sb-toggle__thumb" />
        </span>
        <label class="npe-sb-toggle__label" for={id}>
          {label}
        </label>
      </div>
      {help && (
        <p class="npe-sb-help npe-sb-toggle__help" id={`${id}-help`}>
          {help}
        </p>
      )}
    </div>
  );
}

/** 单行 / 多行文字（同 WP 的 TextControl / TextareaControl）。 */
export function TextControl({
  label,
  hideLabel,
  value,
  onChange,
  onBlur,
  onKeyDown,
  placeholder,
  help,
  type = "text",
  multiline,
  rows = 4,
  maxLength,
  readOnly,
  onFocus,
  class: className,
}: {
  readonly label: string;
  readonly hideLabel?: boolean | undefined;
  readonly value: string;
  readonly onChange?: ((value: string) => void) | undefined;
  readonly onBlur?: ((value: string) => void) | undefined;
  readonly onKeyDown?: ((event: KeyboardEvent) => void) | undefined;
  readonly onFocus?: ((event: FocusEvent) => void) | undefined;
  readonly placeholder?: string | undefined;
  readonly help?: string | undefined;
  readonly type?: "text" | "number" | "url" | undefined;
  readonly multiline?: boolean | undefined;
  readonly rows?: number | undefined;
  readonly maxLength?: number | undefined;
  readonly readOnly?: boolean | undefined;
  readonly class?: string | undefined;
}) {
  const id = useId();
  const shared = {
    id,
    value,
    placeholder,
    maxLength,
    readOnly,
    "aria-describedby": help ? `${id}-help` : undefined,
    onInput: (event: Event) => onChange?.((event.currentTarget as HTMLInputElement).value),
    onBlur: (event: FocusEvent) => onBlur?.((event.currentTarget as HTMLInputElement).value),
    onKeyDown,
    onFocus,
  };
  return (
    <div class={`npe-sb-field ${className ?? ""}`}>
      <label class={hideLabel ? "npe-sb-visually-hidden" : "npe-sb-label"} for={id}>
        {label}
      </label>
      {multiline ? (
        <textarea class="npe-sb-textarea" rows={rows} {...shared} />
      ) : type === "number" ? (
        <input class="npe-sb-input" type="number" {...shared} />
      ) : type === "url" ? (
        <input class="npe-sb-input" type="url" {...shared} />
      ) : (
        <input class="npe-sb-input" type="text" {...shared} />
      )}
      {help && (
        <p class="npe-sb-help" id={`${id}-help`}>
          {help}
        </p>
      )}
    </div>
  );
}

/** 下拉的一项。 */
export interface SelectOption {
  readonly value: string;
  readonly label: string;
  readonly disabled?: boolean | undefined;
}

/** 下拉（同 WP 的 SelectControl：40 高、右边 ⌄）。 */
export function SelectControl({
  id: idProp,
  disabled = false,
  label,
  hideLabel,
  value,
  options,
  onChange,
  help,
  class: className,
}: {
  readonly id?: string | undefined;
  readonly disabled?: boolean | undefined;
  readonly label: string;
  readonly hideLabel?: boolean | undefined;
  readonly value: string;
  readonly options: readonly SelectOption[];
  readonly onChange: (value: string) => void;
  readonly help?: string | undefined;
  readonly class?: string | undefined;
}) {
  const autoId = useId();
  const id = idProp ?? autoId;
  return (
    <div class={`npe-sb-field ${className ?? ""}`}>
      <label class={hideLabel ? "npe-sb-visually-hidden" : "npe-sb-label"} for={id}>
        {label}
      </label>
      <span class="npe-sb-select">
        <select
          id={id}
          class="npe-sb-select__input"
          value={value}
          disabled={disabled}
          aria-describedby={help ? `${id}-help` : undefined}
          onChange={(event) => {
            const next = event.currentTarget.value;
            if (!disabled && !options.find((option) => option.value === next)?.disabled) onChange(next);
          }}
        >
          {options.map((option) => (
            <option key={option.value} value={option.value} disabled={option.disabled}>
              {option.label}
            </option>
          ))}
        </select>
        <span class="npe-sb-select__arrow" aria-hidden="true">
          <WpIcon name="chevron-down" size={18} />
        </span>
      </span>
      {help && (
        <p class="npe-sb-help" id={`${id}-help`}>
          {help}
        </p>
      )}
    </div>
  );
}

/** 分段选择的一项：文字或图标。 */
export interface ToggleGroupOption {
  readonly value: string;
  readonly label: string;
  readonly icon?: string | undefined;
}

/**
 * 分段选择（同 WP 的 ToggleGroupControl）：一排按钮当单选用，选中的一格黑框粗字；←→ 在格子之间走并选中。
 * isBlock 时撑满一行、各格等宽。
 */
export function ToggleGroupControl({
  label,
  hideLabel = true,
  value,
  options,
  onChange,
  isBlock,
  class: className,
}: {
  readonly label: string;
  readonly hideLabel?: boolean | undefined;
  readonly value: string;
  readonly options: readonly ToggleGroupOption[];
  readonly onChange: (value: string) => void;
  readonly isBlock?: boolean | undefined;
  readonly class?: string | undefined;
}) {
  const id = useId();
  const move = (event: KeyboardEvent) => {
    const index = options.findIndex((option) => option.value === value);
    let next = -1;
    if (event.key === "ArrowRight" || event.key === "ArrowDown")
      next = (index + 1) % options.length;
    else if (event.key === "ArrowLeft" || event.key === "ArrowUp")
      next = (index - 1 + options.length) % options.length;
    if (next < 0) return;
    event.preventDefault();
    const option = options[next];
    if (!option) return;
    onChange(option.value);
    const group = event.currentTarget as HTMLElement;
    queueMicrotask(() =>
      group.querySelector<HTMLElement>(`[data-value="${option.value}"]`)?.focus(),
    );
  };
  const hasSelection = options.some((option) => option.value === value);
  return (
    <div class={`npe-sb-field ${className ?? ""}`}>
      {hideLabel ? (
        <VisuallyHidden id={`${id}-label`}>{label}</VisuallyHidden>
      ) : (
        <span class="npe-sb-label" id={`${id}-label`}>
          {label}
        </span>
      )}
      <div
        class={`npe-sb-toggle-group ${isBlock ? "is-block" : ""}`}
        role="radiogroup"
        aria-labelledby={`${id}-label`}
        onKeyDown={move}
      >
        {options.map((option, index) => {
          const checked = option.value === value;
          return (
            <button
              key={option.value}
              type="button"
              role="radio"
              data-value={option.value}
              aria-checked={checked}
              aria-label={option.icon ? option.label : undefined}
              title={option.icon ? option.label : undefined}
              tabIndex={checked || (!hasSelection && index === 0) ? 0 : -1}
              class={`npe-sb-toggle-group__option ${checked ? "is-checked" : ""} ${option.icon ? "has-icon" : ""}`}
              onClick={() => onChange(option.value)}
            >
              {option.icon ? <WpIcon name={option.icon} /> : option.label}
            </button>
          );
        })}
      </div>
    </div>
  );
}

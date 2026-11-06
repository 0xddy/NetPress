/**
 * 按钮（照 WordPress 的 components-button）：主按钮 / 次按钮 / 第三按钮 / 链接 / 纯图标；compact 32 高、small 24 高、缺省 36 高；
 * 按下态（is-pressed，黑底白字，头部的「设置」「文档概览」开着时）、危险（红）、忙（条纹动画）。
 * 纯图标按钮悬停 700ms 出提示（WP 的 Tooltip：深底白字 12px），读屏用 aria-label。
 */
import type { AnchorHTMLAttributes, ButtonHTMLAttributes, ComponentChildren } from "preact";
import { useContext, useEffect, useRef, useState } from "preact/hooks";
import { WpIcon } from "@netpress/editor-sdk";

import { IconLabelsContext } from "../ui";

export interface ButtonProps extends Omit<
  ButtonHTMLAttributes<HTMLButtonElement>,
  "icon" | "size" | "label"
> {
  readonly variant?: "primary" | "secondary" | "tertiary" | "link" | undefined;
  readonly size?: "default" | "compact" | "small" | undefined;
  /** 图标名（@wordpress/icons）。 */
  readonly icon?: string | undefined;
  readonly iconSize?: number | undefined;
  /** 无障碍名；纯图标按钮必给，也是悬停提示。 */
  readonly label?: string | undefined;
  /** 提示里的快捷键（「Ctrl+Z」）。 */
  readonly shortcut?: string | undefined;
  readonly pressed?: boolean | undefined;
  readonly destructive?: boolean | undefined;
  readonly busy?: boolean | undefined;
  /** 看得见但不能点（aria-disabled，焦点还能停）。 */
  readonly accessibleWhenDisabled?: boolean | undefined;
  readonly showTooltip?: boolean | undefined;
  /** 给了就画成链接（返回按钮、「查看文章」）。 */
  readonly href?: string | undefined;
  readonly target?: string | undefined;
  readonly children?: ComponentChildren;
}

/** 按钮。 */
export function Button(props: ButtonProps) {
  const {
    variant,
    size = "default",
    icon,
    iconSize = 24,
    label,
    shortcut,
    pressed,
    destructive,
    busy,
    accessibleWhenDisabled,
    showTooltip,
    children,
    class: className,
    disabled,
    onClick,
    href,
    target,
    ...rest
  } = props;
  const textLabels = useContext(IconLabelsContext);
  const visibleLabel = textLabels && icon && label && (children === undefined || children === null || children === false);
  const displayIcon = visibleLabel ? undefined : icon;
  const content = visibleLabel ? label : children;
  const hasText = content !== undefined && content !== null && content !== false;
  const classes = [
    "npe-c-button",
    variant ? `is-${variant}` : "",
    size === "compact" ? "is-compact" : size === "small" ? "is-small" : "",
    displayIcon ? "has-icon" : "",
    displayIcon && hasText ? "has-text" : "",
    pressed ? "is-pressed" : "",
    destructive ? "is-destructive" : "",
    busy ? "is-busy" : "",
    typeof className === "string" ? className : "",
  ]
    .filter(Boolean)
    .join(" ");
  const softDisabled = Boolean(disabled) && Boolean(accessibleWhenDisabled);
  const tooltip = !visibleLabel && (showTooltip ?? (Boolean(icon) && !hasText)) && label ? label : null;
  const [tip, setTip] = useState(false);
  const timer = useRef<number | undefined>(undefined);
  useEffect(() => () => window.clearTimeout(timer.current), []);
  const showLater = () => {
    window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => setTip(true), 700);
  };
  const hide = () => {
    window.clearTimeout(timer.current);
    setTip(false);
  };
  const tipNode = tip && tooltip && (
    <span class="npe-c-tooltip" role="tooltip">
      {tooltip}
      {shortcut && <span class="npe-c-tooltip__shortcut">{shortcut}</span>}
    </span>
  );
  if (href !== undefined) {
    return (
      <a
        class={classes}
        href={String(href)}
        {...(target ? { target } : {})}
        rel={target === "_blank" ? "noopener" : undefined}
        aria-label={label && !hasText ? label : undefined}
        onMouseEnter={tooltip ? showLater : undefined}
        onMouseLeave={tooltip ? hide : undefined}
        onFocus={tooltip ? showLater : undefined}
        onBlur={tooltip ? hide : undefined}
        {...(rest as unknown as Omit<
          AnchorHTMLAttributes<HTMLAnchorElement>,
          "href" | "target" | "role"
        >)}
      >
        {displayIcon && <WpIcon name={displayIcon} size={iconSize} />}
        {content}
        {tipNode}
      </a>
    );
  }
  return (
    <button
      type="button"
      class={classes}
      aria-label={label && (!hasText || label !== children) ? label : undefined}
      aria-pressed={pressed === undefined ? undefined : pressed}
      aria-disabled={softDisabled ? true : undefined}
      disabled={softDisabled ? undefined : disabled}
      onClick={softDisabled ? (event) => event.preventDefault() : onClick}
      onMouseEnter={tooltip ? showLater : undefined}
      onMouseLeave={tooltip ? hide : undefined}
      onFocus={tooltip ? showLater : undefined}
      onBlur={tooltip ? hide : undefined}
      {...rest}
    >
      {displayIcon && <WpIcon name={displayIcon} size={iconSize} />}
      {content}
      {tipNode}
    </button>
  );
}

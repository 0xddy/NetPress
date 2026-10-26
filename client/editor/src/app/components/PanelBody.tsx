/**
 * 可折叠面板（照 WordPress 的 PanelBody）：标题行高 51（padding 16 48 16 16，13px 600），右边 ⌃ / ⌄；
 * 展开时内容 padding 16；面板上下 1px #e0e0e0。标题行悬停底色 #f0f0f0（background .1s ease-in-out）。
 */
import type { ComponentChildren } from "preact";
import { useId, useState } from "preact/hooks";
import { WpIcon } from "@netpress/editor-sdk";

export interface PanelBodyProps {
  readonly title?: string | undefined;
  readonly initialOpen?: boolean | undefined;
  /** 受控：给了就不自己记开合。 */
  readonly opened?: boolean | undefined;
  readonly onToggle?: ((open: boolean) => void) | undefined;
  readonly class?: string | undefined;
  readonly children?: ComponentChildren;
}

/** 可折叠面板；没有标题就是一块常开的区域。 */
export function PanelBody({
  title,
  initialOpen = true,
  opened,
  onToggle,
  class: className,
  children,
}: PanelBodyProps) {
  const [own, setOwn] = useState(initialOpen);
  const open = opened ?? own;
  const id = useId();
  const toggle = () => {
    const next = !open;
    if (opened === undefined) setOwn(next);
    onToggle?.(next);
  };
  return (
    <div class={`npe-c-panel ${open ? "is-opened" : ""} ${className ?? ""}`}>
      {title && (
        <h2 class="npe-c-panel__title">
          <button
            type="button"
            class="npe-c-panel__toggle"
            aria-expanded={open}
            aria-controls={`${id}-body`}
            onClick={toggle}
          >
            {title}
            <span class="npe-c-panel__arrow" aria-hidden="true">
              <WpIcon name={open ? "chevron-up" : "chevron-down"} />
            </span>
          </button>
        </h2>
      )}
      {open && (
        <div class="npe-c-panel__body" id={`${id}-body`}>
          {children}
        </div>
      )}
    </div>
  );
}

/**
 * 标签（照 WordPress 的 Tabs）：一排文字标签，当前标签下面一条 1.5px 主题色指示条，换标签时指示条滑过去
 * （transform 200ms ease-out，WP 的 tablist 指示条）。←→ / Home / End 切换（自动激活），焦点只停在当前标签上。
 */
import type { ComponentChildren } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";

export interface TabItem {
  readonly id: string;
  readonly label: string;
}

export interface TabsProps {
  readonly tabs: readonly TabItem[];
  readonly selected: string;
  readonly onSelect: (id: string) => void;
  /** tablist 的无障碍名。 */
  readonly label: string;
  /** 每个标签的 id 前缀（tabpanel 用 aria-labelledby 指回来）。 */
  readonly idPrefix: string;
  /** 标签行右边的东西（关闭按钮）。 */
  readonly children?: ComponentChildren;
  readonly class?: string | undefined;
}

/** 标签行。 */
export function Tabs({
  tabs,
  selected,
  onSelect,
  label,
  idPrefix,
  children,
  class: className,
}: TabsProps) {
  const list = useRef<HTMLDivElement>(null);
  const [indicator, setIndicator] = useState<{ left: number; width: number } | null>(null);
  useLayoutEffect(() => {
    const host = list.current;
    const tab = host?.querySelector<HTMLElement>(`[data-tab="${CSS.escape(selected)}"]`);
    if (!host || !tab) return;
    setIndicator({ left: tab.offsetLeft, width: tab.offsetWidth });
  }, [selected, tabs]);
  const move = (event: KeyboardEvent) => {
    const index = tabs.findIndex((t) => t.id === selected);
    let next = index;
    if (event.key === "ArrowRight") next = (index + 1) % tabs.length;
    else if (event.key === "ArrowLeft") next = (index - 1 + tabs.length) % tabs.length;
    else if (event.key === "Home") next = 0;
    else if (event.key === "End") next = tabs.length - 1;
    else return;
    event.preventDefault();
    const tab = tabs[next];
    if (!tab) return;
    onSelect(tab.id);
    list.current?.querySelector<HTMLElement>(`[data-tab="${CSS.escape(tab.id)}"]`)?.focus();
  };
  return (
    <div class={`npe-c-tabs ${className ?? ""}`}>
      <div class="npe-c-tabs__list" role="tablist" aria-label={label} ref={list} onKeyDown={move}>
        {tabs.map((tab) => (
          <button
            key={tab.id}
            type="button"
            role="tab"
            id={`${idPrefix}-${tab.id}`}
            data-tab={tab.id}
            aria-selected={tab.id === selected}
            aria-controls={`${idPrefix}-${tab.id}-panel`}
            tabIndex={tab.id === selected ? 0 : -1}
            class={`npe-c-tabs__tab ${tab.id === selected ? "is-active" : ""}`}
            onClick={() => onSelect(tab.id)}
          >
            {tab.label}
          </button>
        ))}
        {indicator && (
          <span
            class="npe-c-tabs__indicator"
            aria-hidden="true"
            style={{ transform: `translateX(${indicator.left}px)`, width: `${indicator.width}px` }}
          />
        )}
      </div>
      {children}
    </div>
  );
}

/** 标签对应的面板。 */
export function TabPanel({
  idPrefix,
  id,
  children,
  class: className,
}: {
  readonly idPrefix: string;
  readonly id: string;
  readonly children?: ComponentChildren;
  readonly class?: string | undefined;
}) {
  return (
    <div
      role="tabpanel"
      id={`${idPrefix}-${id}-panel`}
      aria-labelledby={`${idPrefix}-${id}`}
      class={className}
    >
      {children}
    </div>
  );
}

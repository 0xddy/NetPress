/**
 * 分类列表（照 WordPress 插入器「区块样板」「媒体」页签里的竖排 Tabs）：每行 40 高、左右 12 内边距，
 * 右边一个 › 平时透明、悬停 / 选中时出现；选中的那行铺一块 #f0f0f0 圆角底，换选中时这块底滑过去（200ms ease-out）。
 * ↑↓ / Home / End 只移焦点，回车 / 空格 / 点击才选中（打开右边的分类面板）。
 * 分类面板（CategoryPanel）从插入器右边滑出：宽 280、#f0f0f0 底、左边 1px #e0e0e0，translateX(-100%)→0，
 * 250ms cubic-bezier(.6,0,.4,1)，收起时反过来，跑完才卸载。
 */
import type { ComponentChildren } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { WpIcon } from "@netpress/editor-sdk";
import { usePresence } from "../app/components/presence";

/** 一个分类。 */
export interface CategoryTab {
  readonly key: string;
  readonly label: string;
}

export interface CategoryTabsProps {
  readonly categories: readonly CategoryTab[];
  /** 选中的分类；null 是还没选。 */
  readonly selected: string | null;
  readonly onSelect: (key: string) => void;
  readonly label: string;
  /** 每个标签的 id 前缀（面板用 aria-labelledby 指回来）。 */
  readonly idPrefix: string;
}

/** 竖排分类列表。 */
export function CategoryTabs({
  categories,
  selected,
  onSelect,
  label,
  idPrefix,
}: CategoryTabsProps) {
  const list = useRef<HTMLDivElement>(null);
  const [indicator, setIndicator] = useState<{ top: number; height: number } | null>(null);
  useLayoutEffect(() => {
    const tab =
      selected === null
        ? undefined
        : [...(list.current?.querySelectorAll<HTMLElement>("[data-cat]") ?? [])].find(
            (element) => element.dataset.cat === selected,
          );
    setIndicator(tab ? { top: tab.offsetTop, height: tab.offsetHeight } : null);
  }, [selected, categories]);

  const onKeyDown = (event: KeyboardEvent) => {
    const tabs = [...(list.current?.querySelectorAll<HTMLElement>('[role="tab"]') ?? [])];
    const index = tabs.indexOf(document.activeElement as HTMLElement);
    if (index < 0) return;
    let next = -1;
    if (event.key === "ArrowDown") next = Math.min(tabs.length - 1, index + 1);
    else if (event.key === "ArrowUp") next = Math.max(0, index - 1);
    else if (event.key === "Home") next = 0;
    else if (event.key === "End") next = tabs.length - 1;
    if (next < 0) return;
    event.preventDefault();
    tabs[next]?.focus();
  };

  const focusable = selected ?? categories[0]?.key;
  return (
    <div
      class="npe-ins-cats"
      role="tablist"
      aria-orientation="vertical"
      aria-label={label}
      ref={list}
      onKeyDown={onKeyDown}
    >
      {indicator && (
        <span
          class="npe-ins-cats__indicator"
          aria-hidden="true"
          style={{ transform: `translateY(${indicator.top}px)`, height: `${indicator.height}px` }}
        />
      )}
      {categories.map((category) => (
        <button
          type="button"
          key={category.key}
          role="tab"
          id={`${idPrefix}-${category.key || "all"}`}
          data-cat={category.key}
          class={`npe-ins-cats__tab ${category.key === selected ? "is-selected" : ""}`}
          aria-selected={category.key === selected}
          aria-controls={category.key === selected ? `${idPrefix}-panel` : undefined}
          tabIndex={category.key === focusable ? 0 : -1}
          onClick={() => onSelect(category.key)}
        >
          <span class="npe-ins-cats__label">{category.label}</span>
          <span class="npe-ins-cats__chevron" aria-hidden="true">
            <WpIcon name="chevron-right" />
          </span>
        </button>
      ))}
    </div>
  );
}

export interface CategoryPanelProps {
  readonly open: boolean;
  readonly id: string;
  /** 指回选中的分类标签。 */
  readonly labelledBy?: string | undefined;
  readonly children?: ComponentChildren;
  /** 挂着（含收起动画期间）时通知外面：次栏的里层要先变宽，面板才不被裁掉。 */
  readonly onMounted?: ((mounted: boolean) => void) | undefined;
}

/** 从插入器右边滑出的分类面板。 */
export function CategoryPanel({ open, id, labelledBy, children, onMounted }: CategoryPanelProps) {
  const root = useRef<HTMLDivElement>(null);
  const { mounted, isOpen } = usePresence(open, 250, root);
  const last = useRef<ComponentChildren>(children);
  if (open) last.current = children;
  useLayoutEffect(() => {
    onMounted?.(mounted);
  }, [mounted, onMounted]);
  if (!mounted) return null;
  return (
    <div
      ref={root}
      class={`npe-ins-panel${isOpen ? " is-open" : ""}`}
      id={id}
      role="tabpanel"
      aria-labelledby={labelledBy}
      tabIndex={-1}
    >
      {open ? children : last.current}
    </div>
  );
}

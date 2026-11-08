/**
 * 区块网格（照 WordPress 的 BlockTypesList）：一个分类一个列表框，每行三格（role=presentation），每格 106×94——
 * 上面 48 高的图标区（24 的图标）、下面 12px 600 的名字。悬停：图标与名字变主题色、底下铺一层 4% 的主题色（50ms）。
 * 每个列表框里只有第一项进 Tab 顺序，方向键在格子之间走（见 gridKeyDown），跨分类接着走。
 */
import { WpIcon } from "@netpress/editor-sdk";
import { useRef } from "preact/hooks";
import { blockIcon, type CatalogItem } from "./catalog";

/** 一行几格。 */
export const GRID_COLUMNS = 3;

export interface BlockTypesListProps {
  readonly items: readonly CatalogItem[];
  /** 列表框的名字（分类名、「区块」）。 */
  readonly label: string;
  readonly onSelect: (item: CatalogItem) => void;
  /** 从网格拖出一个新区块，由画布接管放置。 */
  readonly onDragStart?: ((item: CatalogItem, event: DragEvent) => void) | undefined;
  readonly onDragEnd?: (() => void) | undefined;
  readonly canDrag?: ((item: CatalogItem) => boolean) | undefined;
  /** 鼠标移进 / 移出一项（悬停预览与插入线）。 */
  readonly onHover?: ((item: CatalogItem | null) => void) | undefined;
  /** 同步样板的引用块之类用紫色画。 */
  readonly isSynced?: ((item: CatalogItem) => boolean) | undefined;
  /** 这里放不下的（所在容器限定了子类型）：画淡、不能点，但焦点还能停（同 WP 的 aria-disabled）。 */
  readonly isDisabled?: ((item: CatalogItem) => boolean) | undefined;
}

/** 把一列切成每行 n 个。 */
export function rows<T>(items: readonly T[], size: number): T[][] {
  const out: T[][] = [];
  for (let i = 0; i < items.length; i += size) out.push(items.slice(i, i + size));
  return out;
}

/** 区块网格。 */
export function BlockTypesList({
  items,
  label,
  onSelect,
  onDragStart,
  onDragEnd,
  canDrag,
  onHover,
  isSynced,
  isDisabled,
}: BlockTypesListProps) {
  const dragged = useRef(false);
  return (
    <div
      class="npe-ins-types"
      role="listbox"
      aria-label={label}
      data-ins-list=""
      data-columns={GRID_COLUMNS}
      onMouseLeave={onHover ? () => onHover(null) : undefined}
    >
      {rows(items, GRID_COLUMNS).map((row, r) => (
        <div class="npe-ins-types__row" role="presentation" key={r}>
          {row.map((item, c) => {
            const off = isDisabled?.(item) === true;
            const drag = !off && canDrag?.(item) !== false ? onDragStart : undefined;
            return (
              <div class="npe-ins-types__cell" key={item.key}>
                <button
                  type="button"
                  role="option"
                  aria-selected={false}
                  aria-disabled={off ? true : undefined}
                  class={`npe-ins-item ${isSynced?.(item) ? "is-synced" : ""}`}
                  data-ins-item=""
                  data-key={item.key}
                  tabIndex={r === 0 && c === 0 ? 0 : -1}
                  draggable={!!drag}
                  onPointerDown={() => {
                    dragged.current = false;
                  }}
                  onKeyDown={(event) => {
                    if (event.key === "Enter" || event.key === " ") dragged.current = false;
                  }}
                  onClick={(event) => {
                    // 拖拽结束后的 click 不能再插一次，下次主动点击或键盘激活才恢复。
                    if (off || dragged.current) {
                      event.preventDefault();
                      return;
                    }
                    onSelect(item);
                  }}
                  onDragStart={
                    drag
                      ? (event) => {
                          dragged.current = true;
                          drag(item, event);
                        }
                      : undefined
                  }
                  onDragEnd={onDragStart ? onDragEnd : undefined}
                  onMouseEnter={onHover && !off ? () => onHover(item) : undefined}
                >
                  <span class="npe-ins-item__icon" aria-hidden="true">
                    <WpIcon name={blockIcon(item.icon)} />
                  </span>
                  <span class="npe-ins-item__title">{item.title}</span>
                </button>
              </div>
            );
          })}
        </div>
      ))}
    </div>
  );
}

/**
 * 网格里的方向键：← → 前后一项（跨分类接着走），↑ ↓ 同一列的上下一行；到了分类的最后一行再 ↓ 进下一个分类的同一列，
 * 第一个分类的第一行再 ↑ 回搜索框；Home / End 到头尾。搜索框里按 ↓ 进第一项。处理了返回 true。
 * 各列表框用 data-ins-list 标出、data-columns 给一行几格；格子用 data-ins-item 标出。
 */
export function gridKeyDown(
  event: KeyboardEvent,
  scope: HTMLElement | null,
  search: HTMLInputElement | null,
): boolean {
  if (!scope) return false;
  const items = [...scope.querySelectorAll<HTMLElement>("[data-ins-item]:not([disabled])")];
  if (items.length === 0) return false;
  const focus = (target: HTMLElement | null | undefined): boolean => {
    if (!target) return false;
    event.preventDefault();
    target.focus();
    return true;
  };
  const active = document.activeElement as HTMLElement | null;
  const at = active ? items.indexOf(active) : -1;
  if (at < 0) {
    if (search && event.target === search && event.key === "ArrowDown") return focus(items[0]);
    return false;
  }
  // 按列表框分组
  const lists: HTMLElement[][] = [];
  let current: Element | null = null;
  for (const item of items) {
    const list = item.closest("[data-ins-list]");
    if (list !== current || lists.length === 0) {
      lists.push([]);
      current = list;
    }
    lists[lists.length - 1]!.push(item);
  }
  const columnsOf = (item: HTMLElement | undefined): number =>
    Math.max(1, Number(item?.closest<HTMLElement>("[data-ins-list]")?.dataset.columns) || 1);
  const g = lists.findIndex((list) => list.includes(items[at]!));
  const list = lists[g]!;
  const i = list.indexOf(items[at]!);
  const columns = columnsOf(items[at]);
  const column = i % columns;
  switch (event.key) {
    case "ArrowRight":
      return focus(items[at + 1]);
    case "ArrowLeft":
      return focus(items[at - 1]);
    case "ArrowDown": {
      if (i + columns < list.length) return focus(list[i + columns]);
      // 下一行比这一列短：落到下一行的最后一格
      const lastRow = Math.floor((list.length - 1) / columns);
      if (Math.floor(i / columns) < lastRow) return focus(list[list.length - 1]);
      const next = lists[g + 1];
      if (!next) return false;
      return focus(next[Math.min(column, columnsOf(next[0]) - 1, next.length - 1)]);
    }
    case "ArrowUp": {
      if (i - columns >= 0) return focus(list[i - columns]);
      const previous = lists[g - 1];
      if (previous) {
        const size = columnsOf(previous[0]);
        const start = Math.floor((previous.length - 1) / size) * size;
        return focus(previous[Math.min(start + Math.min(column, size - 1), previous.length - 1)]);
      }
      return focus(search);
    }
    case "Home":
      return focus(items[0]);
    case "End":
      return focus(items[items.length - 1]);
    default:
      return false;
  }
}

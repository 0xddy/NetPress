/**
 * 列表视图的一行（照 WordPress 的 block-editor-list-view-leaf）：一个表格行，
 * 内容格里是「展开箭头（按层缩进）+ 区块图标 + 名字 + 锚点 / 缩略图」，右边 28 宽的菜单格放 ⋮ 选项。
 * 行本身可拖动；选中、分支选中、拖动中、要放进去（is-nesting）各有样式。
 */
import { __, WpIcon } from "@netpress/editor-sdk";
import { useId } from "preact/hooks";
import { DropdownMenu, type MenuGroup } from "../app/components/DropdownMenu";
import { isPatternRef } from "../patterns/commands";
import { INDENT, ROW_HEIGHT } from "./drag";
import type { TreeRow } from "./tree";

/** 一行的状态。 */
export interface RowFlags {
  readonly editingDisabled?: boolean;
  /** 选中的区块。 */
  readonly selected: boolean;
  /** 选中的区块的祖先或子孙（淡色底）。 */
  readonly branch: boolean;
  /** 这一段选中的头一行 / 末一行（圆角）。 */
  readonly first: boolean;
  readonly last: boolean;
  /** 正被拖着（藏起来）。 */
  readonly dragging: boolean;
  /** 东西要放进这一行（描焦点框）。 */
  readonly nesting: boolean;
  /** 拖动时让位几行。 */
  readonly displace: number;
  /** 键盘焦点停在这一行（roving tabindex）。 */
  readonly focused: boolean;
  /** 当前区块的移动或删除受限（含继承的模板锁）。 */
  readonly locked: boolean;
  readonly hidden: boolean;
  /** 当前行或多选范围允许发起拖动。 */
  readonly draggable: boolean;
}

/** 行上要用到的动作。 */
export interface RowActions {
  /** 点一行：选中画布里的区块（按住 Shift 连选）。 */
  readonly select: (index: number, event: MouseEvent) => void;
  /** 展开 / 收起。 */
  readonly toggle: (row: TreeRow) => void;
  /** 行菜单。 */
  readonly menu: (row: TreeRow) => readonly MenuGroup[];
  /** 悬停时高亮画布里的区块，离开时清空。 */
  readonly hover: (pos: number | null) => void;
  readonly dragStart: (index: number, event: DragEvent) => void;
  readonly dragEnd: () => void;
}

export interface RowProps {
  readonly row: TreeRow;
  readonly index: number;
  readonly flags: RowFlags;
  readonly actions: RowActions;
  /** 联合视图先激活另一份文档，当前文档的菜单不改变选区。 */
  readonly activateOnMenuOpen?: boolean;
}

/** 别让按钮把焦点从树上抢走。 */
function keepFocus(event: MouseEvent): void {
  event.preventDefault();
}

/** 列表视图的一行。 */
export function Row({ row, index, flags, actions, activateOnMenuOpen = false }: RowProps) {
  const descriptionId = useId();
  const classes = [
    "npe-lv__leaf",
    isPatternRef(row.node) ? "is-synced" : "",
    flags.selected ? "is-selected" : "",
    flags.branch && !flags.selected ? "is-branch" : "",
    flags.first ? "is-first" : "",
    flags.last ? "is-last" : "",
    flags.dragging ? "is-dragging" : "",
    flags.nesting ? "is-nesting" : "",
    flags.displace !== 0 ? "is-displaced" : "",
  ]
    .filter(Boolean)
    .join(" ");
  return (
    <tr
      class={classes}
      role="row"
      data-row={index}
      data-block-id={row.id ?? undefined}
      data-list-key={row.key}
      data-page-id={row.dynamicPage?.pageId}
      data-page-list-id={row.dynamicPage?.ownerId}
      aria-level={row.depth + 1}
      aria-posinset={row.posInSet}
      aria-setsize={row.setSize}
      aria-selected={flags.selected}
      aria-describedby={flags.locked || flags.hidden ? descriptionId : undefined}
      aria-expanded={row.expandable ? row.expanded : undefined}
      data-expanded={row.expandable ? String(row.expanded) : undefined}
      style={
        flags.displace === 0 ? undefined : `transform: translateY(${flags.displace * ROW_HEIGHT}px)`
      }
      draggable={flags.draggable}
      onMouseEnter={() => actions.hover(row.pos)}
      onMouseLeave={() => actions.hover(null)}
      onDragStart={(event) => actions.dragStart(index, event)}
      onDragEnd={actions.dragEnd}
    >
      <td class="npe-lv__cell" role="gridcell">
        <div class="npe-lv__contents">
          {row.expandable ? (
            <button
              type="button"
              class="npe-lv__expander"
              tabIndex={-1}
              aria-hidden="true"
              style={`margin-left: ${row.depth * INDENT}px`}
              onMouseDown={keepFocus}
              onClick={(event) => {
                event.stopPropagation();
                actions.toggle(row);
              }}
            >
              <WpIcon name="chevron-right-small" />
            </button>
          ) : (
            <span
              class="npe-lv__expander npe-lv__expander--leaf"
              aria-hidden="true"
              style={`margin-left: ${row.depth * INDENT}px`}
            />
          )}
          <button
            type="button"
            class="npe-lv__button"
            tabIndex={flags.focused ? 0 : -1}
            aria-describedby={flags.locked || flags.hidden ? descriptionId : undefined}
            onClick={(event) => actions.select(index, event)}
          >
            <span class="npe-lv__icon" aria-hidden="true">
              <WpIcon name={row.icon} />
            </span>
            <span class="npe-lv__label">
              <span class="npe-lv__title">{row.label}</span>
              {flags.locked && (
                <span class="npe-lv__lock" aria-hidden="true">
                  <WpIcon name="lock-small" size={24} />
                </span>
              )}
              {flags.hidden && (
                <span class="npe-lv__lock" aria-hidden="true">
                  <WpIcon name="unseen" size={24} />
                </span>
              )}
            </span>
            {row.anchor !== "" && <span class="npe-lv__anchor">{row.anchor}</span>}
            {row.image !== "" && (
              <span
                class="npe-lv__image"
                aria-hidden="true"
                style={`background-image: url("${encodeURI(row.image)}")`}
              />
            )}
          </button>
          {(flags.locked || flags.hidden) && (
            <span id={descriptionId} hidden>
              {flags.locked ? __("Row.ThisBlockIsLocked") : ""}
              {flags.hidden ? __("BlockPanel.BlockIsHidden") : ""}
            </span>
          )}
        </div>
      </td>
      <td class="npe-lv__menu-cell" role="gridcell">
        {!row.dynamicPage && !flags.editingDisabled && (
          <DropdownMenu
            icon="more-vertical"
            label={__("MoreMenu.Options")}
            groups={() => actions.menu(row)}
            placement="bottom-end"
            toggleProps={{
              size: "small",
              tabIndex: flags.focused ? 0 : -1,
              onMouseDown: (event) => {
                keepFocus(event);
                if (activateOnMenuOpen && event.button === 0) actions.select(index, event);
              },
            }}
          />
        )}
      </td>
    </tr>
  );
}

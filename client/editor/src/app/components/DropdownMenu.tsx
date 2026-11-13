/**
 * 下拉菜单（照 WordPress 的 DropdownMenu + MenuGroup + MenuItem）：一个图标按钮，点开一个弹出层（Popover），
 * 里面分组的菜单项——组之间 1px 分隔线，组可带 11px 大写灰色小标题；菜单项最少 32 高，右边是快捷键 / 勾 / 图标，
 * 下面一行灰色说明（info）。↑↓ 在项之间走（循环），Home / End 到头尾，Enter / 空格执行，选完关掉。
 */
import type { ComponentChildren } from "preact";
import { Fragment } from "preact";
import { useRef, useState } from "preact/hooks";
import type { BlockContextMenuRequest } from "../../canvas/preferences";
import { WpIcon } from "@netpress/editor-sdk";
import { Button, type ButtonProps } from "./Button";
import { Popover, type Placement, type PopoverProps } from "./Popover";

/** 菜单项。 */
export interface MenuEntry {
  readonly id: string;
  readonly label: string;
  /** 读屏的动作说明；可见标签仍保持简短。 */
  readonly ariaLabel?: string | undefined;
  /** 第二行灰字说明。 */
  readonly info?: string | undefined;
  readonly shortcut?: string | undefined;
  /** 图标：缺省在右边（外链 ↗ 之类）；`iconPosition: "leading"` 放在文字左边（区块切换器那样的「图标 + 名字」）。 */
  readonly icon?: string | undefined;
  readonly iconPosition?: "leading" | "trailing" | undefined;
  /** 单选 / 多选项：勾不勾。 */
  readonly checked?: boolean | undefined;
  /** 选项是单选组里的（role menuitemradio）。 */
  readonly radio?: boolean | undefined;
  readonly disabled?: boolean | undefined;
  /** 默认工具项仍可通过方向键查看，但不能触发或关闭菜单。 */
  readonly accessibleWhenDisabled?: boolean | undefined;
  readonly destructive?: boolean | undefined;
  /** 链接项。 */
  readonly href?: string | undefined;
  readonly target?: string | undefined;
  readonly onSelect?: ((trigger?: HTMLElement, close?: () => void) => void) | undefined;
  readonly hasPopup?: "dialog" | undefined;
  /** 悬停和键盘聚焦共用的预览，随菜单项一起卸载。 */
  readonly preview?: ((anchor: HTMLElement, dismiss: () => void) => ComponentChildren) | undefined;
  /** 多项设置可连续切换；缺省选择后关闭。 */
  readonly closeOnSelect?: boolean | undefined;
}

/** 一组菜单项。 */
export interface MenuGroup {
  readonly label?: string | undefined;
  readonly items: readonly MenuEntry[];
}

/** 菜单的内容（不带开关按钮，给已经有自己弹出层的地方用）。 */
export function MenuContent({
  groups,
  onClose,
}: {
  readonly groups: readonly MenuGroup[];
  readonly onClose: () => void;
}) {
  const box = useRef<HTMLDivElement>(null);
  const onKeyDown = (event: KeyboardEvent) => {
    const items = [
      ...(box.current?.querySelectorAll<HTMLElement>(".npe-c-menu__item:not(:disabled)") ?? []),
    ];
    if (items.length === 0) return;
    const index = items.indexOf(document.activeElement as HTMLElement);
    let next = -1;
    if (event.key === "ArrowDown") next = (index + 1) % items.length;
    else if (event.key === "ArrowUp") next = (index - 1 + items.length) % items.length;
    else if (event.key === "Home") next = 0;
    else if (event.key === "End") next = items.length - 1;
    if (next < 0) return;
    event.preventDefault();
    items[next]?.focus();
  };
  return (
    <div class="npe-c-menu" role="menu" ref={box} onKeyDown={onKeyDown}>
      {groups
        .filter((group) => group.items.length > 0)
        .map((group) => (
          // 模态操作会临时移除前面的菜单组；按命令身份保留来源节点，关闭后才能恢复焦点。
          <div class="npe-c-menu__group" key={group.items[0]!.id} role="group" aria-label={group.label}>
            {group.label && (
              <div class="npe-c-menu__label" aria-hidden="true">
                {group.label}
              </div>
            )}
            {group.items.map((item) => (
              <MenuItemView key={item.id} item={item} onClose={onClose} />
            ))}
          </div>
        ))}
    </div>
  );
}

function MenuItemView({
  item,
  onClose,
}: {
  readonly item: MenuEntry;
  readonly onClose: () => void;
}) {
  const [previewAnchor, setPreviewAnchor] = useState<HTMLElement | null>(null);
  const dismissPreview = () => setPreviewAnchor(null);
  const role =
    item.checked === undefined ? "menuitem" : item.radio ? "menuitemradio" : "menuitemcheckbox";
  const leading = item.icon !== undefined && item.iconPosition === "leading";
  const body = (
    <Fragment>
      {leading && (
        <span class="npe-c-menu__icon is-leading" aria-hidden="true">
          <WpIcon name={item.icon!} />
        </span>
      )}
      <span class="npe-c-menu__text">
        <span>{item.label}</span>
        {item.info && <span class="npe-c-menu__info">{item.info}</span>}
      </span>
      {item.shortcut && <span class="npe-c-menu__shortcut">{item.shortcut}</span>}
      {item.checked && (
        <span class="npe-c-menu__check" aria-hidden="true">
          <WpIcon name="check" />
        </span>
      )}
      {item.icon && !leading && !item.checked && (
        <span class="npe-c-menu__icon" aria-hidden="true">
          <WpIcon name={item.icon} />
        </span>
      )}
    </Fragment>
  );
  const className = `npe-c-menu__item ${item.destructive ? "is-destructive" : ""}`;
  if (item.href) {
    return (
      <a
        class={className}
        role={role}
        aria-label={item.ariaLabel}
        href={item.href}
        target={item.target}
        rel={item.target === "_blank" ? "noopener" : undefined}
        tabIndex={-1}
        onClick={event => {
          item.onSelect?.(event.currentTarget, onClose);
          if (item.closeOnSelect !== false) onClose();
        }}
      >
        {body}
      </a>
    );
  }
  return (
    <Fragment>
      <button
        type="button"
        class={className}
        role={role}
        aria-label={item.ariaLabel}
        aria-checked={item.checked === undefined ? undefined : item.checked}
        aria-disabled={item.disabled || undefined}
        aria-haspopup={item.hasPopup}
        disabled={item.disabled && !item.accessibleWhenDisabled}
        tabIndex={-1}
        onMouseEnter={item.preview ? (event) => setPreviewAnchor(event.currentTarget) : undefined}
        onMouseLeave={item.preview ? dismissPreview : undefined}
        onFocus={item.preview ? (event) => setPreviewAnchor(event.currentTarget) : undefined}
        onBlur={item.preview ? dismissPreview : undefined}
        onClick={event => {
          if (item.disabled) return;
          if (item.closeOnSelect !== false) onClose();
          item.onSelect?.(event.currentTarget, onClose);
        }}
      >
        {body}
      </button>
      {!item.disabled && previewAnchor && item.preview?.(previewAnchor, dismissPreview)}
    </Fragment>
  );
}

/** 指针菜单复用现有菜单内容、定位与焦点控制。 */
export function ContextMenu({ request, groups, label, onClose }: {
  readonly request: BlockContextMenuRequest;
  readonly groups: readonly MenuGroup[];
  readonly label: string;
  readonly onClose: () => void;
}) {
  const close = () => { onClose(); request.returnFocus.focus({ preventScroll: true }); };
  return <Popover anchor={null} anchorRect={() => new DOMRect(request.left, request.top, 0, 0)} placement="bottom-start" offset={0} label={label} role="menu" onEscape={close} onClose={close}>
    <MenuContent groups={groups} onClose={close} />
  </Popover>;
}

export interface DropdownMenuProps {
  /** 外部右键请求只复用当前菜单项，不改变键盘打开行为。 */
  readonly contextRequest?: BlockContextMenuRequest | null | undefined;
  readonly onContextClose?: (() => void) | undefined;
  /** 开关按钮的图标与名字。 */
  readonly icon: string;
  readonly label: string;
  readonly groups: readonly MenuGroup[] | (() => readonly MenuGroup[]);
  readonly placement?: Placement | undefined;
  readonly popoverProps?: Pick<PopoverProps, "offset" | "class" | "width"> | undefined;
  readonly toggleProps?: Partial<ButtonProps> | undefined;
  /** 开关按钮带文字（「预览」下拉在窄屏）。 */
  readonly text?: ComponentChildren;
  readonly class?: string | undefined;
}

/** 图标按钮 + 菜单。 */
export function DropdownMenu({
  icon,
  label,
  groups,
  contextRequest,
  onContextClose,
  placement = "bottom-end",
  popoverProps,
  toggleProps,
  text,
  class: className,
}: DropdownMenuProps) {
  const [open, setOpen] = useState(false);
  const toggle = useRef<HTMLDivElement>(null);
  const close = () => setOpen(false);
  return (
    <div class={`npe-c-dropdown ${className ?? ""}`} ref={toggle}>
      <Button
        size="compact"
        icon={icon}
        label={label}
        aria-haspopup="true"
        aria-expanded={open || !!contextRequest}
        onClick={() => setOpen((value) => !value)}
        {...toggleProps}
      >
        {text}
      </Button>
      {contextRequest && <ContextMenu request={contextRequest} groups={typeof groups === "function" ? groups() : groups} label={label} onClose={() => onContextClose?.()} />}
      {open && !contextRequest && (
        <Popover
          {...popoverProps}
          anchor={toggle.current?.querySelector("button") ?? null}
          placement={placement}
          onClose={close}
          label={label}
        >
          <MenuContent groups={typeof groups === "function" ? groups() : groups} onClose={close} />
        </Popover>
      )}
    </div>
  );
}

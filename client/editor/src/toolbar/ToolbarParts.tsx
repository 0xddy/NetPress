/**
 * 区块工具栏的零件（照 WordPress 的 components-accessible-toolbar）：
 * 一条工具栏由若干「组」拼成，组之间一条 1px 竖线；组里的按钮高 48、最小宽 36，按下时底块（::before）变黑。
 * 按钮与菜单都用外壳的基础部件（Button / Popover / MenuContent），这里只管工具栏特有的几何与分组。
 */
import type { ComponentChildren } from "preact";
import { useRef, useState } from "preact/hooks";
import { WpIcon } from "@netpress/editor-sdk";
import { Button, type ButtonProps } from "../app/components/Button";
import type { BlockContextMenuRequest } from "../canvas/preferences";
import { ContextMenu, MenuContent, type MenuGroup } from "../app/components/DropdownMenu";
import { Popover, type Placement } from "../app/components/Popover";

/** 一组按钮。 */
export function ToolbarGroup({
  children,
  class: className,
  onMouseDownCapture,
}: {
  readonly onMouseDownCapture?: () => void;
  readonly children?: ComponentChildren;
  readonly class?: string | undefined;
}) {
  return (
    <div class={`npe-wbt__group ${className ?? ""}`} onMouseDownCapture={onMouseDownCapture}>
      {children}
    </div>
  );
}

export interface ToolbarButtonProps extends Omit<ButtonProps, "size" | "variant"> {
  readonly label: string;
}

/** 工具栏按钮默认保留画布焦点与选区。 */
export function ToolbarButton(props: ToolbarButtonProps) {
  const { class: className, onMouseDown, tabIndex = -1, ...rest } = props;
  return (
    <Button
      {...rest}
      onMouseDown={onMouseDown ?? ((event: MouseEvent) => event.preventDefault())}
      class={`npe-wbt__btn ${typeof className === "string" ? className : ""}`}
      tabIndex={tabIndex}
      data-npe-tb-item="1"
    />
  );
}

export interface ToolbarMenuProps {
  readonly contextRequest?: BlockContextMenuRequest | null | undefined;
  readonly onContextClose?: (() => void) | undefined;
  readonly popoverClass?: string | undefined;
  readonly label: string;
  readonly icon?: string | undefined;
  /** 按钮上的文字（「宽」「两栏均分」这种带当前值的）。 */
  readonly text?: ComponentChildren;
  readonly groups: readonly MenuGroup[] | (() => readonly MenuGroup[]);
  readonly placement?: Placement | undefined;
  readonly disabled?: boolean | undefined;
  readonly pressed?: boolean | undefined;
  readonly class?: string | undefined;
  readonly tabIndex?: number | undefined;
  readonly returnFocusToButton?: boolean | undefined;
  /** 关掉之后（把焦点交回画布）。 */
  readonly onClose?: (() => void) | undefined;
}

/** 工具栏里的下拉菜单（按钮 + 菜单弹出层）。 */
export function ToolbarMenu(props: ToolbarMenuProps) {
  const [open, setOpen] = useState(false);
  const host = useRef<HTMLDivElement>(null);
  const close = () => {
    setOpen(false);
    if (props.returnFocusToButton) {
      const trigger = host.current?.querySelector("button");
      queueMicrotask(() => {
        if (trigger?.isConnected) trigger.focus({ preventScroll: true });
      });
    } else props.onClose?.();
  };
  return (
    <div class={`npe-wbt__menu ${props.class ?? ""}`} ref={host}>
      <ToolbarButton
        label={props.label}
        icon={props.icon}
        disabled={props.disabled}
        tabIndex={props.tabIndex}
        pressed={props.pressed}
        aria-haspopup="menu"
        aria-expanded={open || !!props.contextRequest}
        onClick={() => (open ? close() : setOpen(true))}
      >
        {props.text && (
          <>
            {props.text}
            <WpIcon name="chevron-down" />
          </>
        )}
      </ToolbarButton>
      {props.contextRequest && <ContextMenu request={props.contextRequest} groups={typeof props.groups === "function" ? props.groups() : props.groups} label={props.label} onClose={() => props.onContextClose?.()} />}
      {open && !props.contextRequest && (
        <Popover
          class={props.popoverClass}
          anchor={host.current?.querySelector("button") ?? null}
          placement={props.placement ?? "bottom-start"}
          onClose={props.returnFocusToButton ? () => setOpen(false) : close}
          onEscape={props.returnFocusToButton ? close : undefined}
          label={props.label}
        >
          <MenuContent
            groups={typeof props.groups === "function" ? props.groups() : props.groups}
            onClose={close}
          />
        </Popover>
      )}
    </div>
  );
}

/**
 * 工具栏的键盘走位（照 WP 的 accessible toolbar）：整条工具栏只有一个按钮能用 Tab 停进来，
 * ← → 在按钮之间走（循环），Home / End 到头尾。调用方把返回的两个东西挂到工具栏根元素上。
 */
export function useToolbarRoving(root: { current: HTMLElement | null }) {
  /** 工具栏里能聚焦的按钮。 */
  const items = (): HTMLElement[] => [
    ...(root.current?.querySelectorAll<HTMLElement>("[data-npe-tb-item]:not(:disabled)") ?? []),
  ];
  /** 每次重画后：没有按钮能 Tab 停进来时，把第一个设成 0。 */
  const sync = () => {
    const all = items();
    if (all.length === 0 || all.some((item) => item.tabIndex === 0)) return;
    all[0]!.tabIndex = 0;
  };
  /** 把焦点放到第一个按钮（Alt F10）。 */
  const focusFirst = () => {
    const all = items();
    for (const item of all) item.tabIndex = -1;
    const first = all[0];
    if (!first) return false;
    first.tabIndex = 0;
    first.focus({ preventScroll: true });
    return first.ownerDocument.activeElement === first;
  };
  const onKeyDown = (event: KeyboardEvent) => {
    if (
      event.key !== "ArrowLeft" &&
      event.key !== "ArrowRight" &&
      event.key !== "Home" &&
      event.key !== "End"
    )
      return;
    const all = items();
    if (all.length === 0) return;
    const index = all.indexOf(document.activeElement as HTMLElement);
    if (index < 0) return;
    const next =
      event.key === "Home"
        ? 0
        : event.key === "End"
          ? all.length - 1
          : (index + (event.key === "ArrowRight" ? 1 : -1) + all.length) % all.length;
    event.preventDefault();
    event.stopPropagation();
    for (const item of all) item.tabIndex = -1;
    const target = all[next];
    if (!target) return;
    target.tabIndex = 0;
    target.focus();
  };
  return { sync, focusFirst, onKeyDown };
}

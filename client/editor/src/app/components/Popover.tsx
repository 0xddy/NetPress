/**
 * 弹出层（照 WordPress 的 Popover）：贴着锚点放（bottom / top / left / right 加 -start / -end），放不下就翻到对面、再挤回视口；
 * 白底、圆角 4、1px #ccc 描边阴影。出现：透明度 0→1 100ms linear，同时朝打开方向滑 4px，200ms cubic-bezier(.25,0,0,1)
 * （WP 的 DROPDOWN_MOTION）。点外面、按 Esc 关，焦点回锚点。可带标题行（标题 + ×，侧栏「状态」「发布」那种）。
 * 渲染到外壳的 .npe-app__popovers（没有就 body），position: fixed。
 */
import { __ } from "@netpress/editor-sdk";
import type { ComponentChildren, RefObject } from "preact";
import { createContext, createPortal } from "preact";
import { useContext, useLayoutEffect, useMemo, useRef, useState } from "preact/hooks";
import { Button } from "./Button";
import { popoverSlot } from "./popover-slot";

export type Placement =
  | "bottom"
  | "bottom-start"
  | "bottom-end"
  | "top"
  | "top-start"
  | "top-end"
  | "left-start"
  | "left"
  | "right-start"
  | "right";

export interface PopoverProps {
  /** 锚点（按钮、行）。 */
  readonly anchor: HTMLElement | null;
  /** 仅替换定位矩形；真实锚点仍用于外部点击判断与 Escape 焦点返回。 */
  readonly anchorRect?: (() => DOMRect) | undefined;
  readonly placement?: Placement | undefined;
  /** 与锚点的距离。 */
  readonly offset?: number | undefined;
  /** 可滚动面板在锚点下方需要的最小高度，空间更小时可翻到上方。 */
  readonly minHeightBelow?: number | undefined;
  readonly onClose: () => void;
  /** 自行处理 Escape 与焦点；例如按钮仍被选中时保留链接预览。 */
  readonly onEscape?: (() => void) | undefined;
  /** 标题行（有就画标题 + 关闭按钮）。 */
  readonly title?: string | undefined;
  /** 打开时把焦点放进第一个可聚焦元素。 */
  readonly focusOnMount?: boolean | undefined;
  /** Tab 在当前弹层内循环；嵌套弹层各自管理焦点。 */
  readonly trapFocus?: boolean | undefined;
  readonly class?: string | undefined;
  /** 内容区宽度（WP 侧栏弹出层是 248 + padding）。 */
  readonly width?: number | undefined;
  readonly role?: "dialog" | "menu" | "listbox" | "tooltip" | undefined;
  readonly label?: string | undefined;
  readonly children?: ComponentChildren;
}

interface Position {
  readonly top: number;
  readonly left: number;
  readonly side: "top" | "bottom" | "left" | "right";
}

const MARGIN = 8;

interface PopoverScope {
  readonly box: RefObject<HTMLDivElement | null>;
  readonly children: Set<PopoverScope>;
}

const ParentPopover = createContext<PopoverScope | null>(null);

/** 子弹层通过 portal 呈现，外部点击仍按组件所属关系判断。 */
function contains(scope: PopoverScope, target: Node): boolean {
  return (
    !!scope.box.current?.contains(target) ||
    [...scope.children].some((child) => contains(child, target))
  );
}

function opposite(side: Position["side"]): Position["side"] {
  return side === "top" ? "bottom" : side === "bottom" ? "top" : side === "left" ? "right" : "left";
}

/** 算位置：同一侧先试另一条对齐边，再翻到对侧，最后限制在视口内。 */
export function place(
  anchor: DOMRect,
  size: { width: number; height: number },
  placement: Placement,
  offset: number,
  viewport = { width: window.innerWidth, height: window.innerHeight },
): Position {
  const [rawSide, align] = placement.split("-") as [Position["side"], "start" | "end" | undefined];
  const at = (side: Position["side"], edge = align): Position => {
    let top = 0;
    let left = 0;
    if (side === "bottom" || side === "top") {
      top = side === "bottom" ? anchor.bottom + offset : anchor.top - offset - size.height;
      left =
        edge === "start"
          ? anchor.left
          : edge === "end"
            ? anchor.right - size.width
            : anchor.left + anchor.width / 2 - size.width / 2;
    } else {
      left = side === "right" ? anchor.right + offset : anchor.left - offset - size.width;
      top =
        edge === "start"
          ? anchor.top
          : edge === "end"
            ? anchor.bottom - size.height
            : anchor.top + anchor.height / 2 - size.height / 2;
    }
    return { top, left, side };
  };
  const fits = (p: Position) =>
    p.top >= MARGIN &&
    p.left >= MARGIN &&
    p.top + size.height <= viewport.height - MARGIN &&
    p.left + size.width <= viewport.width - MARGIN;
  let position = at(rawSide);
  if (!fits(position)) {
    const otherSide = opposite(rawSide);
    const otherEdge = align === "start" ? "end" : "start";
    const candidates = align
      ? [at(rawSide, otherEdge), at(otherSide), at(otherSide, otherEdge)]
      : [at(otherSide)];
    position = candidates.find(fits) ?? position;
  }
  return {
    side: position.side,
    top: Math.max(MARGIN, Math.min(position.top, viewport.height - size.height - MARGIN)),
    left: Math.max(MARGIN, Math.min(position.left, viewport.width - size.width - MARGIN)),
  };
}

/** 弹出层。 */
export function Popover(props: PopoverProps) {
  const {
    anchor,
    placement = "bottom-start",
    offset = 8,
    onClose,
    title,
    focusOnMount = true,
    children,
  } = props;
  const box = useRef<HTMLDivElement>(null);
  const parent = useContext(ParentPopover);
  const scope = useMemo<PopoverScope>(() => ({ box, children: new Set() }), [box]);
  const [position, setPosition] = useState<Position | null>(null);

  useLayoutEffect(() => {
    parent?.children.add(scope);
    return () => {
      parent?.children.delete(scope);
    };
  }, [parent, scope]);

  useLayoutEffect(() => {
    const element = box.current;
    if (!element || (!anchor && !props.anchorRect)) return;
    const update = () => {
      const target = props.anchorRect?.() ?? anchor!.getBoundingClientRect();
      if (props.minHeightBelow !== undefined) {
        const below = window.innerHeight - target.bottom - offset - MARGIN;
        const above = target.top - offset - MARGIN;
        const available = below >= props.minHeightBelow ? below : Math.max(above, below);
        element.style.setProperty("--npe-popover-available-height", `${Math.max(0, available)}px`);
      }
      const rect = element.getBoundingClientRect();
      setPosition(
        place(
          target,
          { width: rect.width, height: rect.height },
          placement,
          offset,
        ),
      );
    };
    update();
    const observer = typeof ResizeObserver !== "undefined" ? new ResizeObserver(update) : null;
    observer?.observe(element);
    window.addEventListener("resize", update);
    window.addEventListener("scroll", update, true);
    return () => {
      observer?.disconnect();
      window.removeEventListener("resize", update);
      window.removeEventListener("scroll", update, true);
    };
  }, [anchor, props.anchorRect, placement, offset, props.minHeightBelow]);

  useLayoutEffect(() => {
    if (!focusOnMount) return;
    const first = box.current?.querySelector<HTMLElement>(
      ':is(input:not([type=hidden]), textarea, select, [role="menuitem"], [role="menuitemradio"], [role="option"], button:not(.npe-c-popover__close), [tabindex="0"]):not(:disabled)',
    );
    (first ?? box.current)?.focus();
  }, [focusOnMount]);

  useLayoutEffect(() => {
    const down = (event: MouseEvent) => {
      const target = event.target as Node | null;
      if (!target || contains(scope, target) || anchor?.contains(target)) return;
      // 菜单打开的模态框接管交互；关闭后返回原菜单项。
      if (target instanceof Element && target.closest(".npe-c-modal")) return;
      onClose();
    };
    const key = (event: KeyboardEvent) => {
      if (event.key === "Escape") {
        event.preventDefault();
        event.stopPropagation();
        if (props.onEscape) props.onEscape();
        else {
          onClose();
          anchor?.focus();
        }
      } else if (event.key === "Tab" && props.trapFocus) {
        const focusable = [
          ...(box.current?.querySelectorAll<HTMLElement>(
            "button, input:not([type=hidden]), select, textarea, a[href], [tabindex]",
          ) ?? []),
        ].filter(
          (element) =>
            element.tabIndex >= 0 &&
            !element.matches(":disabled") &&
            element.getClientRects().length > 0,
        );
        const first = focusable[0],
          last = focusable.at(-1);
        if (!first || !last) {
          event.preventDefault();
          return;
        }
        if (
          (event.shiftKey && document.activeElement === first) ||
          (!event.shiftKey && document.activeElement === last)
        ) {
          event.preventDefault();
          (event.shiftKey ? last : first).focus();
        }
      }
    };
    document.addEventListener("mousedown", down, true);
    box.current?.addEventListener("keydown", key);
    const current = box.current;
    return () => {
      document.removeEventListener("mousedown", down, true);
      current?.removeEventListener("keydown", key);
    };
  }, [anchor, onClose, scope, props.trapFocus, props.onEscape]);

  const side = position?.side ?? (placement.split("-")[0] as Position["side"]);
  return createPortal(
    <div
      ref={box}
      class={`npe-c-popover is-from-${side} ${position ? "is-positioned" : ""} ${props.class ?? ""}`}
      style={{ top: `${position?.top ?? -9999}px`, left: `${position?.left ?? -9999}px` }}
      role={props.role ?? (title ? "dialog" : undefined)}
      aria-label={props.label ?? title}
      tabIndex={-1}
    >
      <div
        class="npe-c-popover__content"
        style={props.width ? { width: `${props.width}px` } : undefined}
      >
        {title && (
          <div class="npe-c-popover__header">
            <h2 class="npe-c-popover__title">{title}</h2>
            <Button
              class="npe-c-popover__close"
              icon="close-small"
              size="small"
              label={__("Common.Close")}
              onClick={onClose}
            />
          </div>
        )}
        <ParentPopover.Provider value={scope}>{children}</ParentPopover.Provider>
      </div>
    </div>,
    popoverSlot(anchor),
  );
}

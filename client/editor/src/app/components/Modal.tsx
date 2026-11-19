/**
 * 对话框（照 WordPress 的 Modal）：遮罩 rgba(0,0,0,.35) 淡入 100ms；框白底圆角 8、多层阴影，从 0.9 缩放到 1、透明度 0→1，
 * 200ms cubic-bezier(.25,0,0,1)；关闭时反过来播完再卸掉。头部 padding 24、标题 20px 600、右上 ×。
 * Esc 与点遮罩关；焦点关在框里（Tab 循环），关掉后回到打开前的元素。
 */
import { __ } from "@netpress/editor-sdk";
import type { ComponentChildren } from "preact";
import { createPortal } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "./Button";

export interface ModalProps {
  readonly title: string;
  readonly onClose: () => void;
  readonly size?: "small" | "medium" | "large" | "fill" | undefined;
  readonly class?: string | undefined;
  readonly children?: ComponentChildren;
  readonly showHeader?: boolean | undefined;
  /** 用作窄屏展开的下拉框时可立即打开和关闭。 */
  readonly animate?: boolean | undefined;
  /** 需要明确确认或取消的编辑流程可关闭隐式退出。 */
  readonly dismissOnEscape?: boolean | undefined;
  readonly dismissOnBackdrop?: boolean | undefined;
  /** 正在提交时保留对话框，避免关闭动画遮住需要重试的错误。 */
  readonly busy?: boolean | undefined;
  /** 指定首次聚焦的子元素；缺省仍聚焦对话框本身。 */
  readonly initialFocus?: string | undefined;
}

const OUT_MS = 200;

/** 对话框。 */
export function Modal({
  title,
  onClose,
  size,
  class: className,
  children,
  showHeader = true,
  animate = true,
  dismissOnEscape = true,
  dismissOnBackdrop = true,
  busy = false,
  initialFocus,
}: ModalProps) {
  const frame = useRef<HTMLDivElement>(null);
  const [leaving, setLeaving] = useState(false);
  const opener = useRef<Element | null>(null);
  useLayoutEffect(() => {
    opener.current = document.activeElement;
    (initialFocus
      ? (frame.current?.querySelector<HTMLElement>(initialFocus) ?? frame.current)
      : frame.current
    )?.focus();
    return () => {
      if (opener.current instanceof HTMLElement) opener.current.focus();
    };
  }, []);
  const close = () => {
    if (leaving || busy) return;
    const reduce = window.matchMedia?.("(prefers-reduced-motion: reduce)").matches;
    if (!animate || reduce) {
      onClose();
      return;
    }
    setLeaving(true);
    window.setTimeout(onClose, OUT_MS);
  };
  // 焦点交还菜单时同步撤掉捕获监听，否则紧接着的 Escape 可能被已关闭的对话框吞掉。
  useLayoutEffect(() => {
    const key = (event: KeyboardEvent) => {
      // 原生媒体窗口位于顶层；关闭它只返回当前编辑草稿。
      if (event.target instanceof Element && event.target.closest("dialog[open]")) return;
      if (event.key === "Escape") {
        event.stopPropagation();
        if (dismissOnEscape) close();
        return;
      }
      if (event.key !== "Tab" || !frame.current) return;
      const focusable = [
        ...frame.current.querySelectorAll<HTMLElement>(
          "button, [href], input, select, textarea, [tabindex]:not([tabindex='-1'])",
        ),
      ].filter((el) => !el.hasAttribute("disabled") && el.tabIndex >= 0);
      if (focusable.length === 0) return;
      const first = focusable[0]!;
      const last = focusable[focusable.length - 1]!;
      if (event.shiftKey && document.activeElement === first) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && document.activeElement === last) {
        event.preventDefault();
        first.focus();
      }
    };
    document.addEventListener("keydown", key, true);
    return () => document.removeEventListener("keydown", key, true);
  });
  return createPortal(
    <div
      class={`npe-c-modal ${!animate ? "is-instant" : leaving ? "is-animating-out" : ""}`}
      onMouseDown={(event) => {
        if (dismissOnBackdrop && event.target === event.currentTarget) close();
      }}
    >
      <div
        ref={frame}
        class={`npe-c-modal__frame ${size ? `has-size-${size}` : ""} ${className ?? ""}`}
        role="dialog"
        aria-modal="true"
        aria-label={title}
        tabIndex={-1}
      >
        {showHeader && (
          <div class="npe-c-modal__header">
            <h1 class="npe-c-modal__title">{title}</h1>
            <Button icon="close" label={__("Common.Close")} disabled={busy} onClick={close} />
          </div>
        )}
        <div class="npe-c-modal__content">{children}</div>
      </div>
    </div>,
    document.body,
  );
}

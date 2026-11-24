/**
 * 提示条（照 WordPress 的 SnackbarList）：画布底部居中，rgba(0,0,0,.85) 底白字 13px、圆角 4、padding 12 20，右边可带链接
 * （「查看预览 ↗」）。出现：高度 0→实际高 300ms、透明度 0→1 250ms（延迟 50ms），cubic-bezier(0,0,.2,1)；
 * 消失淡出 100ms。点一下关掉；普通通知 10 秒后自己走，关键错误持续保留。
 */
import { __ } from "@netpress/editor-sdk";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";

export interface SnackbarNotice {
  readonly id: number;
  readonly key?: string | undefined;
  readonly text: string;
  readonly persistent?: boolean | undefined;
  readonly action?:
    | {
        readonly label: string;
        readonly href: string;
        readonly external?: boolean;
        readonly onClick?: never;
      }
    | {
        readonly label: string;
        readonly onClick: () => void;
        readonly href?: never;
        readonly external?: never;
      }
    | undefined;
}

/** 提示条的发出端。 */
export interface Notices {
  notify(text: string, action?: SnackbarNotice["action"], key?: string, options?: { readonly persistent?: boolean }): void;
  subscribe(listener: (list: readonly SnackbarNotice[]) => void): () => void;
  dismiss(id: number): void;
  dismissKey(key: string): void;
}

const LIFETIME = 10_000;
const MAX = 3;

/** 建发出端。 */
export function createNotices(): Notices {
  let list: SnackbarNotice[] = [];
  let seq = 0;
  const timers = new Map<number, number>();
  const listeners = new Set<(list: readonly SnackbarNotice[]) => void>();
  const clearTimer = (id: number) => {
    const timer = timers.get(id);
    if (timer !== undefined) {
      window.clearTimeout(timer);
      timers.delete(id);
    }
  };
  const emit = () => {
    for (const listener of listeners) listener(list);
  };
  const notices: Notices = {
    notify(text, action, key, options) {
      const notice = { id: ++seq, text, action, key, persistent: options?.persistent };
      // 同类状态替换旧通知；新实例保留完整寿命，不被旧计时器提前关闭。
      const replaced = list.filter((item) => key !== undefined && item.key === key);
      for (const item of replaced) clearTimer(item.id);
      const next = [...list.filter((item) => key === undefined || item.key !== key), notice];
      let ordinary = Math.max(0, MAX - next.filter((item) => item.persistent).length);
      // 新的普通消息不能挤走尚未处理的保存错误。
      const kept: SnackbarNotice[] = [];
      for (const item of next.reverse()) {
        if (item.persistent || ordinary-- > 0) kept.push(item);
        else clearTimer(item.id);
      }
      list = kept.reverse();
      emit();
      if (!notice.persistent) {
        const timer = window.setTimeout(() => {
          timers.delete(notice.id);
          notices.dismiss(notice.id);
        }, LIFETIME);
        timers.set(notice.id, timer);
      }
    },
    subscribe(listener) {
      listeners.add(listener);
      listener(list);
      return () => listeners.delete(listener);
    },
    dismiss(id) {
      clearTimer(id);
      if (!list.some((n) => n.id === id)) return;
      list = list.filter((n) => n.id !== id);
      emit();
    },
    dismissKey(key) {
      const removed = list.filter((notice) => notice.key === key);
      if (removed.length === 0) return;
      for (const notice of removed) clearTimer(notice.id);
      list = list.filter((notice) => notice.key !== key);
      emit();
    },
  };
  return notices;
}

function Snackbar({
  notice,
  onDismiss,
}: {
  readonly notice: SnackbarNotice;
  readonly onDismiss: () => void;
}) {
  const wrap = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const element = wrap.current;
    if (!element || window.matchMedia?.("(prefers-reduced-motion: reduce)").matches) return;
    const height = element.scrollHeight;
    element.animate([{ height: "0px" }, { height: `${height}px` }], {
      duration: 300,
      easing: "cubic-bezier(0, 0, 0.2, 1)",
    });
    element.firstElementChild?.animate([{ opacity: 0 }, { opacity: 1 }], {
      duration: 250,
      delay: 50,
      easing: "cubic-bezier(0, 0, 0.2, 1)",
      fill: "backwards",
    });
  }, []);
  return (
    <div class="npe-c-snackbar-list__notice" ref={wrap}>
      <div class="npe-c-snackbar">
        <div class="npe-c-snackbar__content">
          <button
            type="button"
            class="npe-c-snackbar__dismiss"
            aria-label={`${notice.text} ${__("Snackbars.DismissThisNotice")}`}
            onClick={onDismiss}
          >
            {notice.text}
          </button>
          {notice.action?.onClick ? (
            <button
              type="button"
              class="npe-c-snackbar__action"
              onClick={() => {
                notice.action?.onClick?.();
                onDismiss();
              }}
            >
              {notice.action.label}
            </button>
          ) : (
            notice.action && (
              <a
                class="npe-c-snackbar__action"
                href={notice.action.href}
                target={notice.action.external ? "_blank" : undefined}
                rel={notice.action.external ? "noopener" : undefined}
              >
                {notice.action.label}
                {notice.action.external && (
                  <span aria-label={__("Snackbars.OpensInANewWindow")}> ↗</span>
                )}
              </a>
            )
          )}
        </div>
      </div>
    </div>
  );
}

/** 提示条列表（读屏：polite）。 */
export function Snackbars({ notices }: { readonly notices: Notices }) {
  const [list, setList] = useState<readonly SnackbarNotice[]>([]);
  useEffect(() => notices.subscribe(setList), [notices]);
  return (
    <div class="npe-c-snackbar-list" aria-live="polite">
      {list.map((notice) => (
        <Snackbar key={notice.id} notice={notice} onDismiss={() => notices.dismiss(notice.id)} />
      ))}
    </div>
  );
}

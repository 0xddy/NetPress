/**
 * 提示条（照 WordPress 的 SnackbarList）：画布底部居中，rgba(0,0,0,.85) 底白字 13px、圆角 4、padding 12 20，右边可带链接
 * （「查看预览 ↗」）。出现：高度 0→实际高 300ms、透明度 0→1 250ms（延迟 50ms），cubic-bezier(0,0,.2,1)；
 * 消失淡出 100ms。点一下关掉；10 秒后自己走。最多同时三条。
 */
import { __ } from "@netpress/editor-sdk";
import { useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";

export interface SnackbarNotice {
  readonly id: number;
  readonly text: string;
  readonly action?:
    { readonly label: string; readonly href: string; readonly external?: boolean } | undefined;
}

/** 提示条的发出端。 */
export interface Notices {
  notify(text: string, action?: SnackbarNotice["action"]): void;
  subscribe(listener: (list: readonly SnackbarNotice[]) => void): () => void;
  dismiss(id: number): void;
}

const LIFETIME = 10_000;
const MAX = 3;

/** 建发出端。 */
export function createNotices(): Notices {
  let list: SnackbarNotice[] = [];
  let seq = 0;
  const listeners = new Set<(list: readonly SnackbarNotice[]) => void>();
  const emit = () => {
    for (const listener of listeners) listener(list);
  };
  const notices: Notices = {
    notify(text, action) {
      const notice = { id: ++seq, text, action };
      list = [...list, notice].slice(-MAX);
      emit();
      window.setTimeout(() => notices.dismiss(notice.id), LIFETIME);
    },
    subscribe(listener) {
      listeners.add(listener);
      listener(list);
      return () => listeners.delete(listener);
    },
    dismiss(id) {
      if (!list.some((n) => n.id === id)) return;
      list = list.filter((n) => n.id !== id);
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
      <div
        class="npe-c-snackbar"
        tabIndex={0}
        role="button"
        aria-label={__("忽略此通知")}
        onClick={onDismiss}
        onKeyDown={(event) => {
          if (event.key === "Enter" || event.key === " ") onDismiss();
        }}
      >
        <div class="npe-c-snackbar__content">
          {notice.text}
          {notice.action && (
            <a
              class="npe-c-snackbar__action"
              href={notice.action.href}
              target={notice.action.external ? "_blank" : undefined}
              rel={notice.action.external ? "noopener" : undefined}
              onClick={(event) => event.stopPropagation()}
            >
              {notice.action.label}
              {notice.action.external && <span aria-label={__("（在新窗口中打开）")}> ↗</span>}
            </a>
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

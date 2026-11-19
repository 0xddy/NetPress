// 标题下的提示条（WordPress 的 addAdminNotice）：插在页头后面，同 id 的先替换掉；可关闭的带「忽略此通知。」按钮（关的动效在 dismiss.ts）。
// 没有要挂的属性；别的行为 import { addNotice } 来用。

import { __ } from "@netpress/i18n";

import { make } from "./util";

/** 色调。 */
export type NoticeTone = "success" | "info" | "warning" | "error";

/** 一条提示。 */
export interface NoticeOptions {
  /** 元素 id（同一种提示只留一条）。 */
  id?: string;
  /** 色调。 */
  tone: NoticeTone;
  /** 一句话。 */
  text: string;
  /** 能关掉（WordPress 的 is-dismissible）；缺省能。 */
  dismissible?: boolean;
}

const TONE_CLASS: Record<NoticeTone, string> = {
  success: "np-banner--success",
  info: "np-banner--info",
  warning: "np-banner--warning",
  error: "np-banner--danger",
};

/** 当前页的页头（提示条插在它后面）；没有为 null。 */
export function pageHead(): Element | null {
  return document.querySelector(".np-main .np-page-head");
}

/** 在页头下面插一条提示，返回它。 */
export function addNotice(options: NoticeOptions): HTMLElement {
  const banner = make("div", `np-banner ${TONE_CLASS[options.tone]}`);
  if (options.id !== undefined) {
    banner.id = options.id;
  }

  banner.setAttribute(
    "role",
    options.tone === "error" || options.tone === "warning" ? "alert" : "status",
  );
  const body = make("div", "np-banner__body");
  body.append(make("span", "np-banner__text", options.text));
  banner.append(body);
  if (options.dismissible !== false) {
    banner.setAttribute("data-np-dismiss", "");
    const close = make("button", "np-icon-btn np-icon-btn--sm np-banner__close");
    close.type = "button";
    close.setAttribute("data-np-dismiss-button", "");
    close.setAttribute("aria-label", __("Account.DismissThisNotice"));
    close.innerHTML =
      '<svg data-icon="close" width="16" height="16" viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="M6 6l12 12M18 6L6 18"></path></svg>';
    banner.append(close);
  }

  const existing = options.id === undefined ? null : document.getElementById(options.id);
  const head = pageHead();
  if (existing !== null) {
    existing.replaceWith(banner);
  } else if (head !== null) {
    head.after(banner);
  } else {
    document.querySelector(".np-main")?.prepend(banner);
  }

  return banner;
}

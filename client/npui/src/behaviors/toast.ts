// 轻提示。对外是 window.npui.toast({ tone, text, action })，没有要挂的属性。
// 两个堆叠：polite 的给成功 / 信息 / 警告，assertive 的给错误（规范 C12）。成功与信息 3 秒、警告 5 秒自动消失，
// 悬停或聚焦时暂停计时；错误常驻，带关闭按钮。最多同时 3 条，多的排队。
// 初始化时读 cookie np_flash（URL 编码的 JSON {tone,text}）：静态页表单提交的结果在下一页出来，读完就删 cookie。
// 照 WordPress：经典后台页面上它是标题下一条可关闭的提示条（#np-flash，notice.ts）；区块编辑器（Gutenberg 用 snackbar）与没有页头的页面才弹轻提示。

import { __ } from "@netpress/i18n";

import { addNotice, pageHead } from "./notice";
import { deleteCookie, icon, make, readCookie } from "./util";

/** 色调。 */
export type ToastTone = "success" | "info" | "warning" | "error";

/** 轻提示上的一个操作（「撤销」「查看」）。 */
export interface ToastAction {
  /** 按钮文字。 */
  label: string;

  /** 点击。 */
  onClick?: () => void;
}

/** 一条轻提示。 */
export interface ToastOptions {
  /** 色调；缺省信息。 */
  tone?: ToastTone;

  /** 一句话。 */
  text: string;

  /** 可选操作。 */
  action?: ToastAction;
}

const FLASH_COOKIE = "np_flash";
const LIMIT = 3;
const DURATION: Record<ToastTone, number> = { success: 3000, info: 3000, warning: 5000, error: 0 };

const live = new Set<HTMLElement>();
const queue: ToastOptions[] = [];

/** 弹一条轻提示。 */
export function toast(options: ToastOptions): void {
  if (live.size >= LIMIT) {
    queue.push(options);
    return;
  }

  show(options);
}

/** 读闪存 cookie，有就弹出来（幂等：cookie 读完即删）。 */
export function init(): void {
  const raw = readCookie(FLASH_COOKIE);
  if (raw === null || raw.length === 0) {
    return;
  }

  deleteCookie(FLASH_COOKIE);
  let text = "";
  let tone: ToastTone = "info";
  try {
    const parsed: unknown = JSON.parse(raw);
    if (typeof parsed !== "object" || parsed === null) {
      return;
    }

    const record = parsed as Record<string, unknown>;
    if (typeof record["text"] !== "string" || record["text"].length === 0) {
      return;
    }

    text = record["text"];
    tone = toTone(record["tone"]);
  } catch {
    // cookie 里不是合法 JSON：丢掉
    return;
  }

  if (pageHead() !== null && document.querySelector(".pg-edit") === null) {
    addNotice({ id: "np-flash", tone, text });
    return;
  }

  toast({ tone, text });
}

function toTone(value: unknown): ToastTone {
  return value === "success" || value === "warning" || value === "error" ? value : "info";
}

function stackFor(tone: ToastTone): HTMLElement {
  const assertive = tone === "error";
  const selector = `[data-np-toast-stack="${assertive ? "assertive" : "polite"}"]`;
  const existing = document.querySelector<HTMLElement>(selector);
  if (existing !== null) {
    return existing;
  }

  // 挂在 body 上：np-scope 给它 NP/UI 的字体与字号
  const stack = make("div", "np-scope np-toast-stack");
  stack.dataset["npToastStack"] = assertive ? "assertive" : "polite";
  stack.setAttribute("aria-live", assertive ? "assertive" : "polite");
  document.body.append(stack);
  // 样式表还没给 .np-toast-stack 定位时兜一下；一旦 CSS 定位了就不插手
  if (getComputedStyle(stack).position === "static") {
    stack.style.position = "fixed";
    stack.style.right = "24px";
    stack.style.bottom = "24px";
    stack.style.setProperty("z-index", "var(--npa-z-toast)");
  }

  return stack;
}

function show(options: ToastOptions): void {
  const tone = options.tone ?? "info";
  const element = make("div", `np-toast np-toast--${tone}`);
  element.setAttribute("role", "status");

  const iconHost = make("span", "np-toast__icon");
  iconHost.append(icon(tone, 18));
  element.append(iconHost);

  const body = make("div", "np-toast__body");
  body.append(make("span", undefined, options.text));
  element.append(body);

  const action = options.action;
  if (action !== undefined) {
    const button = make("button", "np-toast__action", action.label);
    button.type = "button";
    button.addEventListener("click", () => {
      action.onClick?.();
      dismiss(element);
    });
    element.append(button);
  }

  let timer = 0;
  const duration = DURATION[tone];
  const start = (): void => {
    if (duration > 0) {
      timer = window.setTimeout(() => {
        dismiss(element);
      }, duration);
    }
  };

  const stop = (): void => {
    window.clearTimeout(timer);
  };

  if (duration === 0) {
    const close = make("button", "np-icon-btn np-icon-btn--sm");
    close.type = "button";
    close.setAttribute("aria-label", __("Common.Close"));
    close.append(icon("close", 16));
    close.addEventListener("click", () => {
      dismiss(element);
    });
    element.append(close);
  } else {
    element.addEventListener("pointerenter", stop);
    element.addEventListener("pointerleave", start);
    element.addEventListener("focusin", stop);
    element.addEventListener("focusout", start);
  }

  element.addEventListener("np:toast-dismiss", stop);
  stackFor(tone).append(element);
  live.add(element);
  start();
}

function dismiss(element: HTMLElement): void {
  if (!live.delete(element)) {
    return;
  }

  element.dispatchEvent(new CustomEvent("np:toast-dismiss"));
  const stack = element.parentElement;
  element.remove();
  if (stack !== null && stack.children.length === 0) {
    stack.remove();
  }

  const next = queue.shift();
  if (next !== undefined) {
    show(next);
  }
}

// 密码框的几样增强，照 WordPress user-profile.js / password-strength-meter.js / wp-login.php：
// - input[data-np-caps]：按下可打印的键时检测大写锁定，开着就在输入框下面出一条「大写锁定已打开。」（并用 assertive 播报一次），关了或失焦就收起。
// - input[data-np-pw-strength="<结果元素 id>"]：输入时算强度，结果元素换成 short / bad / good / strong 与「非常弱 / 弱 / 中等 / 强」，
//   填了 data-np-pw-confirm="<确认框 id>" 且两次不一致时显示「不匹配」。规则与服务端 AccountService.Measure 一样（长度 8 / 12、大小写、数字 + 符号各一分）。
//   同一表单里的 [data-np-pw-weak]（「确认使用弱密码」那一行）在非常弱 / 弱时出现，没勾上之前禁用提交按钮；密码为空时也禁用。
// - [data-np-pw-generate]：密码框是空的就填一个 18 位的随机密码（wp_generate_password(18) 的字符集），明文显示（安装向导）。
// - [data-np-pw-sync="<主密码框 id>"]：「重复密码」框，有脚本时整行藏起来（.np-hide-if-js），随主密码的输入抄过来（提交前再抄一次）。
// - form[data-np-shake]：WordPress 登录失败时整张表单左右抖 3 下（CSS 动画，这里不用管）；[data-np-focus-delay]：200ms 后聚焦并全选（wp_attempt_focus）。
// 显示 / 隐藏按钮在 reveal.ts。

import { __ } from "@netpress/i18n";

import { speak } from "./speak";
import { closestFrom, make } from "./util";

const LABELS: Record<Strength, string> = {
  get short() {
    return __("Passwordfield.VeryWeak");
  },
  get bad() {
    return __("Passwordfield.Weak");
  },
  get good() {
    return __("Sizes.Medium");
  },
  get strong() {
    return __("Passwordfield.Strong");
  },
  get mismatch() {
    return __("Password.Mismatch");
  },
  empty: "",
};
const CHARS = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789!@#$%^&*()";

/** 强度档（WordPress #pass-strength-result 的类名；不匹配也用 short 的颜色）。 */
export type Strength = "short" | "bad" | "good" | "strong" | "mismatch" | "empty";

let installed = false;
const capsState = new WeakMap<HTMLInputElement, boolean>();

/** 装上密码框增强（幂等；DOM 换了之后重跑一次，补生成的密码与强度）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("focusout", onBlur);
    document.addEventListener("input", onInput);
    document.addEventListener("change", onChange);
    document.addEventListener("submit", onSubmit, true);
  }

  for (const field of document.querySelectorAll<HTMLInputElement>("input[data-np-pw-generate]")) {
    if (field.value.length === 0) {
      field.value = generate(18);
      field.type = "text";
      field
        .closest("form")
        ?.querySelector<HTMLElement>(`[data-np-reveal="${CSS.escape(field.id)}"]`)
        ?.setAttribute("aria-pressed", "true");
      syncRevealLabel(field);
    }
  }

  for (const field of document.querySelectorAll<HTMLInputElement>("input[data-np-pw-strength]")) {
    sync(field);
    update(field);
  }

  const focus = document.querySelector<HTMLInputElement>("[data-np-focus-delay]");
  if (focus !== null && !focus.dataset["npFocused"]) {
    focus.dataset["npFocused"] = "1";
    window.setTimeout(() => {
      focus.focus();
      focus.select();
    }, 200);
  }
}

/**
 * 随机密码（crypto.getRandomValues，字符集同 wp_generate_password 的缺省）。WordPress 用 zxcvbn 评分，随机 18 位总是「强」；
 * 这里的评分要求大小写、数字与符号都有，所以抽到缺了哪一类的就重抽，保证一打开就是「强」。
 */
export function generate(length: number): string {
  for (;;) {
    const values = new Uint32Array(length);
    crypto.getRandomValues(values);
    const password = [...values].map((v) => CHARS[v % CHARS.length]).join("");
    if (length < 12 || score(password) === 4) {
      return password;
    }
  }
}

/** 0–4 分（同 AccountService.Measure）；空为 -1。 */
export function score(password: string): number {
  if (password.length === 0) {
    return -1;
  }

  let result = 0;
  if (password.length >= 8) {
    result++;
  }

  if (password.length >= 12) {
    result++;
  }

  if (/[a-z]/.test(password) && /[A-Z]/.test(password)) {
    result++;
  }

  if (/[0-9]/.test(password) && /[^A-Za-z0-9]/.test(password)) {
    result++;
  }

  return result;
}

/** 强度档：0、1 非常弱，2 弱，3 中等，4 强；确认框有内容且不一致为不匹配（password-strength-meter 的 5）。 */
export function strength(password: string, confirm?: string): Strength {
  if (password.trim().length === 0) {
    return "empty";
  }

  if (confirm !== undefined && confirm.length > 0 && confirm !== password) {
    return "mismatch";
  }

  const value = score(password);
  return value <= 1 ? "short" : value === 2 ? "bad" : value === 3 ? "good" : "strong";
}

function update(field: HTMLInputElement): void {
  const result = document.getElementById(field.dataset["npPwStrength"] ?? "");
  if (result === null) {
    return;
  }

  const confirmId = field.dataset["npPwConfirm"];
  const confirm =
    confirmId === undefined
      ? undefined
      : (document.getElementById(confirmId) as HTMLInputElement | null)?.value;
  const level = strength(field.value, confirm);
  const css = level === "mismatch" ? "short" : level;
  for (const name of ["short", "bad", "good", "strong", "empty"]) {
    result.classList.toggle(`is-${name}`, name === css);
    field.classList.toggle(`is-${name}`, name === css && level !== "empty");
  }

  result.textContent = level === "empty" ? " " : LABELS[level];
  weak(field, level);
}

/** 「确认使用弱密码」（showOrHideWeakPasswordCheckbox）：非常弱 / 弱时出现并卡住提交，空密码也卡住。 */
function weak(field: HTMLInputElement, level: Strength): void {
  const form = field.form;
  const row = form?.querySelector<HTMLElement>("[data-np-pw-weak]");
  const box = row?.querySelector<HTMLInputElement>("input[type='checkbox']");
  const submits =
    form === null
      ? []
      : [...form.querySelectorAll<HTMLButtonElement>("button[type='submit'][data-np-pw-submit]")];
  if (row === null || row === undefined || box === null || box === undefined) {
    return;
  }

  const isWeak = level === "short" || level === "bad" || level === "mismatch";
  row.hidden = !isWeak;
  if (level === "empty") {
    box.checked = false;
  }

  for (const submit of submits) {
    submit.disabled = level === "empty" || (isWeak && !box.checked);
  }
}

/** 把主密码抄进藏起来的「重复密码」框（要在浏览器校验 required 之前，所以随输入抄，不等提交）。 */
function sync(field: HTMLInputElement): void {
  for (const copy of document.querySelectorAll<HTMLInputElement>(
    `input[data-np-pw-sync="${CSS.escape(field.id)}"]`,
  )) {
    copy.value = field.value;
  }
}

function onInput(event: Event): void {
  const field = event.target;
  if (!(field instanceof HTMLInputElement)) {
    return;
  }

  sync(field);
  if (field.hasAttribute("data-np-pw-strength")) {
    update(field);
    return;
  }

  // 改确认框也要重算（不匹配）
  const owner = document.querySelector<HTMLInputElement>(
    `input[data-np-pw-confirm="${CSS.escape(field.id)}"]`,
  );
  if (owner !== null) {
    update(owner);
  }
}

function onChange(event: Event): void {
  const box = event.target;
  if (!(box instanceof HTMLInputElement) || box.closest("[data-np-pw-weak]") === null) {
    return;
  }

  for (const submit of box.form?.querySelectorAll<HTMLButtonElement>(
    "button[type='submit'][data-np-pw-submit]",
  ) ?? []) {
    submit.disabled = !box.checked;
  }
}

function onSubmit(event: Event): void {
  const form = event.target;
  if (!(form instanceof HTMLFormElement)) {
    return;
  }

  for (const copy of form.querySelectorAll<HTMLInputElement>("input[data-np-pw-sync]")) {
    const main = document.getElementById(copy.dataset["npPwSync"] ?? "");
    if (main instanceof HTMLInputElement) {
      copy.value = main.value;
    }
  }
}

function syncRevealLabel(field: HTMLInputElement): void {
  const button = document.querySelector<HTMLElement>(`[data-np-reveal="${CSS.escape(field.id)}"]`);
  if (button === null) {
    return;
  }

  const shown = field.type === "text";
  button.setAttribute(
    "aria-label",
    shown ? __("Passwordfield.HidePassword") : __("Passwordfield.ShowPassword"),
  );
  const text = button.querySelector("[data-np-reveal-text]");
  if (text !== null) {
    text.textContent = shown ? __("ListView.Hide") : __("QueryPanel.Show");
  }
}

// ───────────── 大写锁定 ─────────────

function warning(field: HTMLInputElement): HTMLElement {
  const id = `${field.id}-caps`;
  const existing = document.getElementById(id);
  if (existing !== null) {
    return existing;
  }

  const element = make("div", "np-caps-warning");
  element.id = id;
  element.hidden = true;
  const icon = make("span", "np-caps-warning__icon");
  icon.setAttribute("aria-hidden", "true");
  icon.innerHTML =
    '<svg viewBox="0 0 24 26" width="20" height="20" focusable="false"><path d="M12 5L19 15H16V19H8V15H5L12 5Z"></path><rect x="8" y="21" width="8" height="1.5" rx="0.75"></rect></svg>';
  element.append(icon, make("span", "np-caps-warning__text", __("Passwordfield.CapsLockIsOn")));
  const wrap = field.closest("[data-np-caps-host]") ?? field.parentElement;
  wrap?.append(element);
  return element;
}

function onKeyDown(event: KeyboardEvent): void {
  const field = event.target;
  if (!(field instanceof HTMLInputElement) || !field.hasAttribute("data-np-caps")) {
    return;
  }

  // 只看可打印的键（WordPress：key 长度为 1、没按 Ctrl / Meta / Alt）
  if (
    event.ctrlKey ||
    event.metaKey ||
    event.altKey ||
    event.key.length !== 1 ||
    typeof event.getModifierState !== "function"
  ) {
    return;
  }

  const on = event.getModifierState("CapsLock");
  if (on === (capsState.get(field) ?? false)) {
    return;
  }

  capsState.set(field, on);
  warning(field).hidden = !on;
  if (on) {
    speak(__("Passwordfield.CapsLockIsOn"), "assertive");
  }
}

function onBlur(event: FocusEvent): void {
  const field = closestFrom<HTMLInputElement>(event.target, "input[data-np-caps]");
  if (field === null || !document.hasFocus()) {
    return;
  }

  capsState.set(field, false);
  const element = document.getElementById(`${field.id}-caps`);
  if (element !== null) {
    element.hidden = true;
  }
}

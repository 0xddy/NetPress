// 设密码的那几样，照 WordPress user-profile.js + password-strength-meter.js（添加用户、编辑用户、个人资料）。
// 挂载：[data-np-pw="<密码框 id>"] 的容器（服务端组件 PasswordField），里面：
//   [data-np-pw-generate]（「生成密码」/「设置新密码」）、[data-np-pw-wrap]（密码框 + 强度 + 按钮）、[data-np-pw-strength]、
//   [data-np-pw-toggle]（显示 / 隐藏）、[data-np-pw-cancel]（取消，只在可收起时有）。容器上 data-np-pw-reveal="1" 表示一进页面就生成一个并明文显示（添加用户）。
// 同一张表单里另外认：[data-np-pw-confirm="<id>"]（「重复密码」那一行：有脚本时藏起来，提交时自动填成同一个值）、
// [data-np-pw-weak="<id>"]（「确认使用弱密码」那一行：强度是「非常弱 / 弱」时出现，没勾之前 [data-np-pw-submit] 按钮禁用）、
// [data-np-pw-extra="<id>"]（NetPress 才有的「当前密码」行：密码区打开时才出现）。
// 行为：
// - 「生成密码」：密码区露出来（WordPress 用 show()，没有动画），填一个 24 位随机密码（同 wp_generate_password(24) 的字符集，浏览器 crypto 生成），
//   明文显示、按钮是「隐藏」，aria-expanded=true；再点换一个新的。
// - 「隐藏 / 显示」：切明文 / 密文，按钮文字、读屏名与眼睛图标跟着换；提交前一律切回密文。
// - 「取消」：清空、禁用（不提交）、收起，「设置新密码」aria-expanded=false，提交按钮恢复。
// - 强度：非常弱 / 弱 / 中等 / 强，框与密码框的边框跟着变色（WordPress 用 zxcvbn；NetPress 用 estimate() 的简化估算：
//   连续字母数字、重复字符、常见密码与本页的用户名 / 邮箱等算低熵，其余按字符类别累加，分档阈值同 zxcvbn 的 score）。
// - 大写锁定：在密码框里打字时大写锁定开着就出「大写锁定已打开。」（读屏播报），离开密码框收起；macOS 的 Safari / Firefox 自己有提示，不出。
//   （WordPress 7 新加的。）

import { __ } from "@netpress/i18n";

import { closestFrom, make } from "./util";

const CHARS = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789!@#$%^&*()";

/** 强度档：同 WordPress #pass-strength-result 的类名。 */
export type Strength = "empty" | "short" | "bad" | "good" | "strong";

const LABELS: Record<Strength, string> = {
  empty: "",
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
};

const COMMON = [
  "password",
  "passw0rd",
  "admin",
  "administrator",
  "qwerty",
  "qwertyuiop",
  "asdfgh",
  "zxcvbn",
  "letmein",
  "welcome",
  "iloveyou",
  "monkey",
  "dragon",
  "master",
  "sunshine",
  "princess",
  "football",
  "baseball",
  "shadow",
  "superman",
  "trustno1",
  "login",
  "abc123",
  "wordpress",
  "netpress",
  "secret",
  "test",
  "guest",
  "root",
  "user",
  "default",
  "changeme",
  "hello",
  "freedom",
  "whatever",
  "michael",
  "jennifer",
];

let installed = false;

/** 装上（幂等；一进页面要生成密码的容器每次 DOM 换了都看一遍）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
    document.addEventListener("input", onInput);
    document.addEventListener("change", onChange);
    document.addEventListener("submit", onSubmit, true);
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("focusout", onFocusOut);
  }

  for (const box of document.querySelectorAll<HTMLElement>(
    "[data-np-pw]:not([data-np-pw-ready])",
  )) {
    setup(box);
  }
}

/** 24 位随机密码（wp_generate_password(24) 的字符集；拒绝采样避免取模偏差）。 */
export function generate(length = 24): string {
  const out: string[] = [];
  const buffer = new Uint8Array(1);
  const limit = 256 - (256 % CHARS.length);
  while (out.length < length) {
    crypto.getRandomValues(buffer);
    const value = buffer[0]!;
    if (value < limit) {
      out.push(CHARS[value % CHARS.length]!);
    }
  }

  return out.join("");
}

/**
 * 估算猜中所需的位数并分档（zxcvbn score：猜测数 < 10³ 是 0、< 10⁶ 是 1、< 10⁸ 是 2、< 10¹⁰ 是 3，其余 4；
 * WordPress 把 0 和 1 都叫「非常弱」，2「弱」，3「中等」，4「强」）。
 * 拆段：连续递增 / 递减（abc、321）与重复（aaa）三个以上算一段，常见密码与 disallowed（本页的用户名、邮箱等，至少 4 个字符）算一段，
 * 其余每个字符按自己的类别（小写 26、大写 26、数字 10、符号 33、其它 100）算 log2。
 */
export function estimate(password: string, disallowed: readonly string[] = []): Strength {
  if (password.trim() === "") {
    return "empty";
  }

  const lower = password.toLowerCase();
  const words = [
    ...COMMON,
    ...disallowed.map((w) => w.toLowerCase()).filter((w) => w.length >= 4),
  ].sort((a, b) => b.length - a.length);
  let bits = 0;
  let i = 0;
  while (i < password.length) {
    const word = words.find((w) => lower.startsWith(w, i));
    if (word !== undefined) {
      // 字典里的词：约 10 位（千把个常见密码的量级），带大写多 1 位
      bits += 10 + (password.slice(i, i + word.length) !== word ? 1 : 0);
      i += word.length;
      continue;
    }

    const run = runLength(lower, i);
    if (run >= 3) {
      bits +=
        Math.log2(classSize(password[i]!)) +
        Math.log2(run) +
        (password.slice(i, i + run) !== lower.slice(i, i + run) ? 1 : 0);
      i += run;
      continue;
    }

    bits += Math.log2(classSize(password[i]!));
    i += 1;
  }

  const guesses = 2 ** bits;
  const score = guesses < 1e3 ? 0 : guesses < 1e6 ? 1 : guesses < 1e8 ? 2 : guesses < 1e10 ? 3 : 4;
  return score <= 1 ? "short" : score === 2 ? "bad" : score === 3 ? "good" : "strong";
}

/** 从 i 起连续重复、递增或递减（步长 1）的长度。 */
function runLength(text: string, i: number): number {
  const first = text.charCodeAt(i);
  let step: number | null = null;
  let length = 1;
  while (i + length < text.length) {
    const delta = text.charCodeAt(i + length) - text.charCodeAt(i + length - 1);
    if (step === null && (delta === 0 || delta === 1 || delta === -1)) {
      step = delta;
    } else if (delta !== step) {
      break;
    }

    length += 1;
  }

  return Number.isNaN(first) ? 0 : length;
}

function classSize(char: string): number {
  if (/[a-z]/.test(char)) {
    return 26;
  }

  if (/[A-Z]/.test(char)) {
    return 26;
  }

  if (/[0-9]/.test(char)) {
    return 10;
  }

  // 键盘上能打的符号 33 个，其它（中文等）按 100 算
  return char.charCodeAt(0) < 128 ? 33 : 100;
}

// ───────── 页面 ─────────

function input(box: HTMLElement): HTMLInputElement | null {
  const field = document.getElementById(box.dataset["npPw"] ?? "");
  return field instanceof HTMLInputElement ? field : null;
}

function related(field: HTMLInputElement, attribute: string): HTMLElement[] {
  return [...document.querySelectorAll<HTMLElement>(`[${attribute}="${CSS.escape(field.id)}"]`)];
}

function submits(field: HTMLInputElement): HTMLButtonElement[] {
  return field.form === null
    ? []
    : [...field.form.querySelectorAll<HTMLButtonElement>("[data-np-pw-submit]")];
}

function setup(box: HTMLElement): void {
  box.setAttribute("data-np-pw-ready", "");
  const field = input(box);
  if (field === null) {
    return;
  }

  // 「重复密码」行有脚本时藏起来（提交时自动填同一个值）
  for (const row of related(field, "data-np-pw-confirm")) {
    row.hidden = true;
  }

  const wrap = box.querySelector<HTMLElement>("[data-np-pw-wrap]");
  if (wrap !== null && box.hasAttribute("data-np-pw-collapsible")) {
    // 收着的密码区：控件禁用，免得浏览器自动填充后被提交；上次提交密码没通过回到页面时一开始就打开（data-np-pw-open）
    setOpen(box, field, box.hasAttribute("data-np-pw-open"));
  }

  if (box.dataset["npPwReveal"] === "1" && field.value === "") {
    fill(box, field, false);
  } else {
    update(box, field);
  }
}

function setOpen(box: HTMLElement, field: HTMLInputElement, open: boolean): void {
  const wrap = box.querySelector<HTMLElement>("[data-np-pw-wrap]");
  if (wrap !== null) {
    // 服务端给的是 np-hide-if-js（有脚本时先藏着，免得闪一下）；从这里起由 hidden 管
    wrap.classList.remove("np-hide-if-js");
    wrap.hidden = !open;
    wrap.classList.toggle("is-open", open);
  }

  field.disabled = !open;
  for (const row of related(field, "data-np-pw-confirm")) {
    for (const control of row.querySelectorAll<HTMLInputElement>("input")) {
      control.disabled = !open;
    }
  }

  for (const row of related(field, "data-np-pw-extra")) {
    row.hidden = !open;
    for (const control of row.querySelectorAll<HTMLInputElement>("input")) {
      control.disabled = !open;
    }
  }

  box
    .querySelector("[data-np-pw-generate]")
    ?.setAttribute("aria-expanded", open ? "true" : "false");
}

/** 填一个新生成的密码、明文显示。 */
function fill(box: HTMLElement, field: HTMLInputElement, notify = true): void {
  field.value = generate();
  setVisible(box, field, true);
  update(box, field);
  if (notify) {
    field.dispatchEvent(new Event("input", { bubbles: true }));
  }
}

/** 明文 / 密文，按钮跟着换（WordPress resetToggle）。 */
function setVisible(box: HTMLElement, field: HTMLInputElement, visible: boolean): void {
  field.type = visible ? "text" : "password";
  const toggle = box.querySelector<HTMLElement>("[data-np-pw-toggle]");
  if (toggle === null) {
    return;
  }

  toggle.setAttribute(
    "aria-label",
    visible ? __("Passwordfield.HidePassword") : __("Passwordfield.ShowPassword"),
  );
  const text = toggle.querySelector("[data-np-pw-toggle-text]");
  if (text !== null) {
    text.textContent = visible ? __("ListView.Hide") : __("QueryPanel.Show");
  }

  for (const icon of toggle.querySelectorAll<HTMLElement>("[data-np-pw-icon]")) {
    // 明文时画「划掉的眼睛」（点了就藏起来），密文时画「眼睛」
    icon.hidden = icon.dataset["npPwIcon"] !== (visible ? "hide" : "show");
  }
}

/** 本页填过的用户名、邮箱、显示名称、别名（WordPress userInputDisallowedList：取现值与原值，按非单词字符拆开，至少 4 个字符）。 */
function disallowed(field: HTMLInputElement): string[] {
  const controls = [
    ...(field.form?.querySelectorAll<HTMLInputElement>(
      "input[name='userName'], input[name='email'], input[name='displayName'], input[name='slug']",
    ) ?? []),
    ...document.querySelectorAll<HTMLInputElement>("#np-account-login, #np-user-name"),
  ];
  const words: string[] = [];
  for (const control of controls) {
    for (const value of [control.value, control.defaultValue]) {
      words.push(...value.split(/\W+/));
    }
  }

  return words.filter((w) => w.length >= 4);
}

/** 重算强度、弱密码确认与提交按钮（WordPress check_pass_strength + showOrHideWeakPasswordCheckbox）。 */
function update(box: HTMLElement, field: HTMLInputElement): void {
  const strength = field.disabled ? "empty" : estimate(field.value, disallowed(field));
  const result = box.querySelector<HTMLElement>("[data-np-pw-strength]");
  if (result !== null) {
    result.hidden = false;
    result.className = `np-pw__strength is-${strength}`;
    result.textContent = strength === "empty" ? " " : LABELS[strength];
  }

  field.classList.remove("is-short", "is-bad", "is-good", "is-strong", "is-empty");
  field.classList.add(`is-${strength}`);
  const weakRows = related(field, "data-np-pw-weak");
  const weak = weakRows.flatMap((row) => [
    ...row.querySelectorAll<HTMLInputElement>("input[type='checkbox']"),
  ]);
  const confirmed = weak.some((box) => box.checked);
  const open = !field.disabled;
  for (const row of weakRows) {
    row.hidden = !(open && (strength === "short" || strength === "bad"));
  }

  let disable = false;
  if (open && (strength === "short" || strength === "bad")) {
    disable = !confirmed;
  } else if (open && strength === "empty") {
    disable = true;
    for (const check of weak) {
      check.checked = false;
    }
  }

  for (const button of submits(field)) {
    button.disabled = disable;
  }
}

function boxOf(field: EventTarget | null): [HTMLElement, HTMLInputElement] | null {
  if (!(field instanceof HTMLInputElement) || field.id === "") {
    return null;
  }

  const box = document.querySelector<HTMLElement>(`[data-np-pw="${CSS.escape(field.id)}"]`);
  return box === null ? null : [box, field];
}

function onClick(event: MouseEvent): void {
  const box = closestFrom(event.target, "[data-np-pw]");
  const field = box === null ? null : input(box);
  if (box === null || field === null) {
    return;
  }

  if (closestFrom(event.target, "[data-np-pw-generate]") !== null) {
    event.preventDefault();
    setOpen(box, field, true);
    fill(box, field);
    return;
  }

  if (closestFrom(event.target, "[data-np-pw-toggle]") !== null) {
    event.preventDefault();
    setVisible(box, field, field.type === "password");
    return;
  }

  if (closestFrom(event.target, "[data-np-pw-cancel]") !== null) {
    event.preventDefault();
    field.value = "";
    setVisible(box, field, true);
    setOpen(box, field, false);
    update(box, field);
    for (const button of submits(field)) {
      button.disabled = false;
    }

    box.querySelector<HTMLElement>("[data-np-pw-generate]")?.focus();
  }
}

function onInput(event: Event): void {
  const found = boxOf(event.target);
  if (found !== null) {
    update(found[0], found[1]);
    return;
  }

  // 有人往藏着的「重复密码」里填了东西（浏览器自动填充）：搬到第一个框里（WordPress #pass2 的 input）
  const target = event.target;
  if (target instanceof HTMLInputElement && target.value.length > 0) {
    const row = target.closest<HTMLElement>("[data-np-pw-confirm]");
    const first = row === null ? null : document.getElementById(row.dataset["npPwConfirm"] ?? "");
    if (row?.hidden === true && first instanceof HTMLInputElement) {
      first.value = target.value;
      target.value = "";
      const owner = boxOf(first);
      if (owner !== null) {
        update(owner[0], owner[1]);
      }
    }
  }
}

function onChange(event: Event): void {
  const target = event.target;
  if (!(target instanceof HTMLInputElement) || target.type !== "checkbox") {
    return;
  }

  const row = target.closest<HTMLElement>("[data-np-pw-weak]");
  const field = row === null ? null : document.getElementById(row.dataset["npPwWeak"] ?? "");
  if (field instanceof HTMLInputElement) {
    for (const button of submits(field)) {
      button.disabled = !target.checked;
    }
  }
}

/** 提交前：密码切回密文，「重复密码」填成同一个值（WordPress：$pass2.val($pass1.val())）。 */
function onSubmit(event: SubmitEvent): void {
  const form = event.target;
  if (!(form instanceof HTMLFormElement)) {
    return;
  }

  for (const box of form.querySelectorAll<HTMLElement>("[data-np-pw]")) {
    const field = input(box);
    if (field === null) {
      continue;
    }

    if (field.type === "text") {
      setVisible(box, field, false);
    }

    for (const row of related(field, "data-np-pw-confirm")) {
      for (const control of row.querySelectorAll<HTMLInputElement>("input")) {
        if (row.hidden) {
          control.value = field.value;
        }
      }
    }
  }
}

// ───────── 大写锁定 ─────────

function capsSupported(): boolean {
  const platform = navigator.platform ?? "";
  const agent = navigator.userAgent.toLowerCase();
  const safari = typeof (window as { safari?: unknown }).safari === "object";
  return !(platform.includes("Mac") && (safari || agent.includes("firefox")));
}

function capsWarning(field: HTMLInputElement): HTMLElement {
  const holder = field.parentElement ?? field;
  let warning = holder.querySelector<HTMLElement>(".np-pw__caps");
  if (warning === null) {
    warning = make("div", "np-pw__caps");
    warning.hidden = true;
    warning.setAttribute("role", "status");
    warning.append(
      make("span", "np-pw__caps-icon", "⇪"),
      make("span", "np-pw__caps-text", __("Passwordfield.CapsLockIsOn")),
    );
    warning.firstElementChild?.setAttribute("aria-hidden", "true");
    holder.append(warning);
  }

  return warning;
}

function onKeyDown(event: KeyboardEvent): void {
  const field = event.target;
  if (
    !(field instanceof HTMLInputElement) ||
    !field.closest("[data-np-pw], [data-np-pw-caps]") ||
    !capsSupported()
  ) {
    return;
  }

  if (
    event.ctrlKey ||
    event.metaKey ||
    event.altKey ||
    event.key.length !== 1 ||
    typeof event.getModifierState !== "function"
  ) {
    return;
  }

  const warning = capsWarning(field);
  const on = event.getModifierState("CapsLock");
  if (on && warning.hidden) {
    // 重新写一遍文字，读屏才会播报（WordPress 用 wp.a11y.speak）
    warning.hidden = false;
    const text = warning.querySelector(".np-pw__caps-text");
    if (text !== null) {
      text.textContent = "";
      text.textContent = __("Passwordfield.CapsLockIsOn");
    }
  } else if (!on) {
    warning.hidden = true;
  }
}

function onFocusOut(event: FocusEvent): void {
  const field = event.target;
  if (
    field instanceof HTMLInputElement &&
    field.closest("[data-np-pw], [data-np-pw-caps]") &&
    document.hasFocus()
  ) {
    const warning = field.parentElement?.querySelector<HTMLElement>(".np-pw__caps");
    if (warning !== null && warning !== undefined) {
      warning.hidden = true;
    }
  }
}

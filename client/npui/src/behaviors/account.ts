// 个人资料 / 编辑用户页上的就地动作（照 WordPress user-profile.js 的 #destroy-sessions 与 application-passwords.js），都提交到 /admin/_actions/account（ajax=1，回 JSON）：
// - [data-np-sessions]（「注销除此之外的所有会话」/「注销所有会话」；data-np-sessions-user 是别人的 ID）：成了按钮禁用，按钮前面出一条成功提示（role=alert），
//   失败出错误提示；没有脚本时它是普通的提交按钮。
// - section[data-np-tokens]（个人访问令牌 ≈ 应用程序密码）：
//   · form[data-np-token-form] 提交：名称空着就聚焦名称框（不提交）；按钮禁用 + 转圈，成了清空名称、表单下面插「您的新令牌「名」为：[明文][复制]
//     请务必……」（可关闭、聚焦），新行插到表格最上面；没成插错误提示。没有脚本时由页面的命名表单处理（明文在对话框里）。
//   · [data-np-token-revoke]（确认由 lists.ts 的 data-np-confirm 先问）：成了删掉这一行（WordPress 直接 remove，没有动画），表单下面「已吊销令牌。」并聚焦；
//     一行都没了换成空态行、藏起「吊销全部令牌」。[data-np-token-revoke-all]：全部删掉。
//   · 「复制」：写进剪贴板，旁边「已复制！」3 秒后消失（WordPress clipboard.js 的成功反馈）。
//   提示都可关闭（dismiss.ts：淡出 100 再收起 100）。

import { __, sprintf } from "@netpress/i18n";

import { closestFrom, make } from "./util";

/** 回给脚本的 JSON（AccountActionResponse）。 */
interface Result {
  ok: boolean;
  message?: string;
  error?: string;
  name?: string;
  secret?: string;
  row?: string;
}

let installed = false;
let copiedTimer = 0;

/** 装上（幂等；全靠事件委托）。要排在 lists.init 之后（data-np-confirm 先问）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("click", onClick, true);
  document.addEventListener("submit", onSubmit, true);
}

async function post(fields: Record<string, string>, extra?: FormData): Promise<Result> {
  const form = document.getElementById("np-account-actions");
  const body = extra ?? new FormData();
  const token =
    form?.querySelector<HTMLInputElement>("input[name='__RequestVerificationToken']")?.value ?? "";
  body.set("__RequestVerificationToken", token);
  body.set("ajax", "1");
  for (const [key, value] of Object.entries(fields)) {
    body.set(key, value);
  }

  try {
    const response = await fetch(form?.getAttribute("action") ?? "/admin/_actions/account", {
      method: "POST",
      body,
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    return (await response.json()) as Result;
  } catch {
    return { ok: false, error: __("Account.ConnectionFailedPleaseTryAgain") };
  }
}

/** 一条提示（WordPress notice inline / is-dismissible）。 */
function notice(tone: "success" | "danger", text: string, dismissible: boolean): HTMLElement {
  const banner = make("div", `np-banner np-banner--${tone} pg-account__notice`);
  banner.setAttribute("role", "alert");
  banner.tabIndex = -1;
  const body = make("div", "np-banner__body");
  body.append(make("span", "np-banner__text", text));
  banner.append(body);
  if (dismissible) {
    banner.setAttribute("data-np-dismiss", "");
    banner.append(dismissButton());
  }

  return banner;
}

function dismissButton(): HTMLButtonElement {
  const close = make("button", "np-icon-btn np-icon-btn--sm np-banner__close");
  close.type = "button";
  close.setAttribute("data-np-dismiss-button", "");
  close.setAttribute("aria-label", __("Account.DismissThisNotice"));
  close.innerHTML =
    '<svg data-icon="close" width="16" height="16" viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="M6 6l12 12M18 6L6 18"></path></svg>';
  return close;
}

// ───────── 会话 ─────────

async function sessions(button: HTMLButtonElement): Promise<void> {
  const fields: Record<string, string> = { action: "destroy-sessions" };
  const user = button.dataset["npSessionsUser"];
  if (user !== undefined && user !== "") {
    fields["userId"] = user;
  }

  const result = await post(fields);
  const box = button.parentElement;
  for (const old of box?.querySelectorAll(".pg-account__notice") ?? []) {
    old.remove();
  }

  if (result.ok) {
    button.disabled = true;
  }

  button.before(
    notice(
      result.ok ? "success" : "danger",
      (result.ok ? result.message : result.error) ?? "",
      false,
    ),
  );
}

// ───────── 令牌 ─────────

function clearNotices(section: HTMLElement): void {
  for (const old of section.querySelectorAll(".pg-account__notice")) {
    old.remove();
  }
}

function tableBody(section: HTMLElement): HTMLTableSectionElement | null {
  return section.querySelector<HTMLTableSectionElement>("table tbody");
}

/** 表格空了：换成空态行，藏起「吊销全部令牌」。 */
function syncEmpty(section: HTMLElement): void {
  const body = tableBody(section);
  if (body === null) {
    return;
  }

  const rows = body.querySelectorAll("tr[data-np-token]").length;
  const empty = body.querySelector("tr.np-table__empty");
  if (rows === 0 && empty === null) {
    const row = make("tr", "np-table__empty");
    const cell = make("td", undefined, __("Account.NoTokensYet"));
    cell.colSpan = 7;
    row.append(cell);
    body.append(row);
  } else if (rows > 0) {
    empty?.remove();
  }

  const all = section.querySelector<HTMLElement>("[data-np-token-revoke-all]")?.parentElement;
  if (all !== null && all !== undefined) {
    all.hidden = rows === 0;
  }
}

async function create(section: HTMLElement, form: HTMLFormElement): Promise<void> {
  const name = form.querySelector<HTMLInputElement>("[name='tokenName']");
  const button = form.querySelector<HTMLButtonElement>("[data-np-token-create]");
  if (name === null || button === null) {
    return;
  }

  if (name.value.trim() === "") {
    name.focus();
    return;
  }

  if (button.getAttribute("aria-disabled") === "true") {
    return;
  }

  clearNotices(section);
  button.setAttribute("aria-disabled", "true");
  const spinner = form.querySelector<HTMLElement>("[data-np-token-spinner]");
  if (spinner !== null) {
    spinner.hidden = false;
  }

  const data = new FormData(form);
  data.delete("__RequestVerificationToken");
  data.delete("_handler");
  const result = await post({ action: "create-token" }, data);
  button.removeAttribute("aria-disabled");
  if (spinner !== null) {
    spinner.hidden = true;
  }

  if (!result.ok || result.secret === undefined) {
    form.after(notice("danger", result.error ?? __("Account.ItWasNotCreated"), true));
    return;
  }

  name.value = "";
  const created = secretNotice(result.name ?? "", result.secret);
  form.after(created);
  created.focus();
  const body = tableBody(section);
  if (body !== null && result.row !== undefined) {
    const holder = document.createElement("tbody");
    holder.innerHTML = result.row.trim();
    const row = holder.querySelector("tr");
    if (row !== null) {
      body.prepend(row);
    }
  }

  syncEmpty(section);
}

/** 新令牌的提示（WordPress tmpl-new-application-password）。 */
function secretNotice(name: string, secret: string): HTMLElement {
  const banner = make("div", "np-banner np-banner--success pg-account__notice pg-account__created");
  banner.setAttribute("role", "alert");
  banner.setAttribute("data-np-dismiss", "");
  banner.tabIndex = -1;
  const body = make("div", "np-banner__body");
  const line = make("p", "pg-account__display");
  const label = make("label");
  label.htmlFor = "np-new-token-value";
  // 占位符保留名称的强调节点，译文可调整语序；名称和译文都按文本写入。
  const nameMarker = "\u0000";
  // translators: {0} 是带引号、以粗体显示的令牌名称，可按语序移动。
  const [beforeName, ...afterNames] = sprintf(__("Account.YourNewTokenIs"), nameMarker).split(
    nameMarker,
  );
  label.append(beforeName ?? "");
  for (const afterName of afterNames) {
    label.append(make("strong", undefined, sprintf(__("Account.Label"), name)), afterName);
  }
  const value = make("input", "np-input np-input--mono pg-account__secret");
  value.id = "np-new-token-value";
  value.type = "text";
  value.readOnly = true;
  value.value = secret;
  const copy = make("button", "np-btn", __("PublishPanel.Copy"));
  copy.type = "button";
  copy.setAttribute("data-np-token-copy", "");
  const done = make("span", "pg-account__copied", __("PublishPanel.Copied"));
  done.hidden = true;
  done.setAttribute("aria-hidden", "true");
  line.append(label, " ", value, " ", copy, " ", done);
  body.append(line, make("p", undefined, __("Account.BeSureToSaveItInASafePlaceYou")));
  banner.append(body, dismissButton());
  return banner;
}

async function revoke(section: HTMLElement, button: HTMLButtonElement): Promise<void> {
  const row = button.closest("tr");
  clearNotices(section);
  button.disabled = true;
  const result = await post({ action: button.value });
  button.disabled = false;
  const form = section.querySelector("[data-np-token-form]");
  if (!result.ok) {
    form?.after(notice("danger", result.error ?? __("Account.CouldNotRevoke"), true));
    return;
  }

  row?.remove();
  syncEmpty(section);
  const done = notice("success", result.message ?? __("Account.TokenRevoked"), true);
  form?.after(done);
  done.focus();
}

async function revokeAll(section: HTMLElement, button: HTMLButtonElement): Promise<void> {
  clearNotices(section);
  button.disabled = true;
  const result = await post({ action: "revoke-all" });
  button.disabled = false;
  const form = section.querySelector("[data-np-token-form]");
  if (!result.ok) {
    form?.after(notice("danger", result.error ?? __("Account.CouldNotRevoke"), true));
    return;
  }

  for (const row of section.querySelectorAll("tr[data-np-token]")) {
    row.remove();
  }

  syncEmpty(section);
  const done = notice("success", result.message ?? __("Account.AllTokensRevoked"), true);
  form?.after(done);
  done.focus();
}

async function copySecret(button: HTMLElement): Promise<void> {
  const banner = button.closest(".pg-account__created");
  const value = banner?.querySelector<HTMLInputElement>("input")?.value ?? "";
  try {
    await navigator.clipboard.writeText(value);
  } catch {
    // 剪贴板不可用：选中让用户自己复制
    banner?.querySelector<HTMLInputElement>("input")?.select();
    return;
  }

  const done = banner?.querySelector<HTMLElement>(".pg-account__copied");
  if (done !== null && done !== undefined) {
    window.clearTimeout(copiedTimer);
    done.hidden = false;
    copiedTimer = window.setTimeout(() => {
      done.hidden = true;
    }, 3000);
  }

  const live = make("span", "np-sr", __("Account.TokenCopiedToClipboard"));
  live.setAttribute("role", "status");
  banner?.append(live);
  window.setTimeout(() => live.remove(), 3000);
}

function onClick(event: MouseEvent): void {
  if (event.defaultPrevented || event.button !== 0) {
    return;
  }

  const sessionsButton = closestFrom<HTMLButtonElement>(event.target, "[data-np-sessions]");
  if (sessionsButton !== null) {
    event.preventDefault();
    event.stopPropagation();
    void sessions(sessionsButton);
    return;
  }

  const section = closestFrom(event.target, "[data-np-tokens]");
  if (section === null) {
    return;
  }

  const one = closestFrom<HTMLButtonElement>(event.target, "[data-np-token-revoke]");
  if (one !== null) {
    event.preventDefault();
    event.stopPropagation();
    void revoke(section, one);
    return;
  }

  const all = closestFrom<HTMLButtonElement>(event.target, "[data-np-token-revoke-all]");
  if (all !== null) {
    event.preventDefault();
    event.stopPropagation();
    void revokeAll(section, all);
    return;
  }

  const copy = closestFrom(event.target, "[data-np-token-copy]");
  if (copy !== null) {
    event.preventDefault();
    void copySecret(copy);
  }
}

function onSubmit(event: SubmitEvent): void {
  const form = event.target;
  if (!(form instanceof HTMLFormElement) || !form.hasAttribute("data-np-token-form")) {
    return;
  }

  const section = form.closest<HTMLElement>("[data-np-tokens]");
  if (section === null) {
    return;
  }

  event.preventDefault();
  event.stopPropagation();
  void create(section, form);
}

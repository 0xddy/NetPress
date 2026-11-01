// 主题页（照 WordPress themes.php 的 theme.js）。全部主题的卡片与详情浮层都由服务端渲染（浮层先 hidden），脚本只管显示与切换：
// - 搜索框 [data-np-theme-search]：边输入边筛（500ms 防抖），名称 / ID / 说明里含全部关键词的卡片留下（空格分词），
//   标题旁的计数跟着变，没有结果时出「未找到主题，请重新搜索。」，读屏播报「找到的主题数：n」；Esc 清空；回车不提交；地址 ?q= 跟着改。
// - 点卡片（截图、名称条，不含右下的按钮）或在卡片上按回车 / 空格：打开这个主题的浮层（不刷新页面，地址 pushState ?theme=），
//   100ms 后焦点到浮层；Tab 在浮层里循环；Esc 或「关闭」：浮层 130ms 淡出后藏起，地址回到列表，焦点回到那张卡片。
// - 浮层里的 ‹ ›（或 Alt + ← / →，WordPress 7.1 要按住 Alt，免得和读屏的方向键冲突）：在当前看得见的卡片里换上一个 / 下一个，
//   立即重画（没有动画），焦点留在按下的箭头上，500ms 防抖播报「主题详情：名称」；到头的箭头灰掉。浏览器后退 / 前进同步浮层。
// - 浮层的「删除」[data-np-theme-delete]（照 theme.js deleteTheme + updates.js）：window.confirm 确认语 → 按钮「删除中…」→ Ajax（#np-theme-actions 的令牌，ajax=1）
//   → 成功：浮层关上，卡片红底 350ms 淡出后移除，清空搜索、计数重算，菜单「主题」的更新计数（有更新的主题）减一，标题下「主题已删除。」，读屏「已删除！」；
//   失败：说明前插「删除失败：原因」，按钮文字还原。
// - 卡片与浮层上的更新提示 [data-np-theme-update-message]（有包时整条可点，同 'click .update-message'）：两处提示一起变「正在更新…」（浮层的去掉标题）
//   → 成功「已更新！」（浮层的版本号换成新的，计数减一）/ 失败「更新失败：原因」；请求与插件页共用一条队列（一次只跑一个）。
// - 安装页覆盖确认的 [data-np-upload-expires="毫秒"]：到时藏起「使用上传的版本替换已安装版本」，亮出「原上传文件已过期。请返回并重新上传该文件。」并播报（common.js）。
// 没有脚本时卡片与箭头是 ?theme= 的链接、搜索是 GET 表单，删除与更新是普通表单提交，服务端渲染同样的浮层。

import { __, sprintf } from "@netpress/i18n";

import { addNotice } from "./notice";
import { enqueue, post, type PluginResponse } from "./plugins";
import { fadeOut } from "./slide";
import { speak } from "./speak";
import { closestFrom, make } from "./util";

/** 主题动作端点回的 JSON（ThemeActionResponse）。 */
export interface ThemeResponse extends PluginResponse {
  theme?: string;
  themeName?: string;
  code?: string;
}

const ACTIONS_FORM = "np-theme-actions";

const DELETED_COLOR = "--npa-row-deleted";

let installed = false;
let searchTimer = 0;
let announceTimer = 0;
let focusedCard: HTMLElement | null = null;

/** 装上（幂等）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("input", onInput);
    document.addEventListener("keyup", onKeyUp);
    document.addEventListener("submit", onSubmit, true);
    window.addEventListener("popstate", sync);
  }

  armExpiry();
  if (document.querySelector("[data-np-themes]") !== null) {
    document.querySelector("[data-np-themes]")?.classList.add("is-rendered");
    lastTerm =
      document.querySelector<HTMLInputElement>("[data-np-theme-search] input")?.value ?? "";
    const open = currentOverlay();
    if (open !== null) {
      document.body.classList.add("np-modal-open");
      navState(open);
    }
  }
}

function cards(): HTMLElement[] {
  return [...document.querySelectorAll<HTMLElement>("[data-np-themes] [data-np-theme]")];
}

function visibleCards(): HTMLElement[] {
  return cards().filter((card) => !card.hidden);
}

function overlayOf(id: string): HTMLElement | null {
  return document.querySelector<HTMLElement>(`[data-np-theme-overlay="${CSS.escape(id)}"]`);
}

function currentOverlay(): HTMLElement | null {
  return (
    [...document.querySelectorAll<HTMLElement>("[data-np-theme-overlay]")].find((o) => !o.hidden) ??
    null
  );
}

function listUrl(): string {
  const url = new URL(location.href);
  url.searchParams.delete("theme");
  return url.pathname + url.search;
}

function detailUrl(id: string): string {
  const url = new URL(location.href);
  url.searchParams.set("theme", id);
  return url.pathname + url.search;
}

/** 显示某个主题的浮层（不动地址）。 */
function show(id: string, focus: "overlay" | HTMLElement | null): boolean {
  const overlay = overlayOf(id);
  if (overlay === null) {
    return false;
  }

  for (const other of document.querySelectorAll<HTMLElement>("[data-np-theme-overlay]")) {
    if (other !== overlay) {
      other.hidden = true;
    }
  }

  overlay.hidden = false;
  document.body.classList.add("np-modal-open");
  navState(overlay);
  if (focus === "overlay") {
    // WordPress containFocus：_.delay 100ms 后把焦点给浮层
    window.setTimeout(() => overlay.querySelector<HTMLElement>("[role='dialog']")?.focus(), 100);
  } else if (focus !== null) {
    overlay
      .querySelector<HTMLElement>(`[data-np-theme-nav="${focus.dataset["npThemeNav"] ?? ""}"]`)
      ?.focus();
  }

  return true;
}

/** 上一个 / 下一个箭头：按当前看得见的卡片顺序，到头的灰掉。 */
function navState(overlay: HTMLElement): void {
  const id = overlay.dataset["npThemeOverlay"] ?? "";
  const list = visibleCards();
  const index = list.findIndex((card) => card.dataset["npTheme"] === id);
  for (const nav of overlay.querySelectorAll<HTMLElement>("[data-np-theme-nav]")) {
    const step = nav.dataset["npThemeNav"] === "prev" ? -1 : 1;
    const target = index < 0 ? undefined : list[index + step];
    nav.classList.toggle("is-disabled", target === undefined);
    nav.setAttribute("aria-disabled", target === undefined ? "true" : "false");
    nav.tabIndex = target === undefined ? -1 : 0;
    if (target !== undefined && nav instanceof HTMLAnchorElement) {
      nav.href = detailUrl(target.dataset["npTheme"] ?? "");
    }
  }
}

function open(card: HTMLElement): void {
  const id = card.dataset["npTheme"] ?? "";
  focusedCard = card;
  if (show(id, "overlay")) {
    history.pushState({ npTheme: id }, "", detailUrl(id));
  }
}

function step(direction: "prev" | "next", from: HTMLElement | null): void {
  const overlay = currentOverlay();
  if (overlay === null) {
    return;
  }

  const list = visibleCards();
  const index = list.findIndex(
    (card) => card.dataset["npTheme"] === overlay.dataset["npThemeOverlay"],
  );
  const target = list[index + (direction === "prev" ? -1 : 1)];
  if (index < 0 || target === undefined) {
    return;
  }

  // 焦点回去的卡片仍是最初打开的那张（WordPress 的 themes.focusedTheme 只在点卡片时记）
  const id = target.dataset["npTheme"] ?? "";
  show(id, from ?? overlay.querySelector<HTMLElement>(`[data-np-theme-nav="${direction}"]`));
  history.pushState({ npTheme: id }, "", detailUrl(id));
  window.clearTimeout(announceTimer);
  const name = target.dataset["name"] ?? id;
  announceTimer = window.setTimeout(() => speak(sprintf(__("Themes.ThemeDetails"), name)), 500);
}

/** 关闭：淡出 130ms 再藏起（WordPress collapse），地址回到列表，焦点回到卡片的「主题详情」。 */
async function close(push: boolean): Promise<void> {
  const overlay = currentOverlay();
  if (overlay === null) {
    return;
  }

  window.clearTimeout(announceTimer);
  // 只有一个主题时不让关（WordPress 同样）
  if (cards().length <= 1) {
    return;
  }

  const id = overlay.dataset["npThemeOverlay"] ?? "";
  document.body.classList.add("is-closing-overlay");
  await fadeOut(overlay, 130);
  document.body.classList.remove("is-closing-overlay", "np-modal-open");
  if (push) {
    history.pushState({}, "", listUrl());
  }

  const card = focusedCard ?? cards().find((c) => c.dataset["npTheme"] === id) ?? null;
  card?.querySelector<HTMLElement>("[data-np-theme-more]")?.focus();
}

/** 浏览器后退 / 前进：照地址开关浮层（不要动画）。 */
function sync(): void {
  if (document.querySelector("[data-np-themes]") === null) {
    return;
  }

  const id = new URL(location.href).searchParams.get("theme");
  if (id !== null && id.length > 0) {
    show(id, null);
    return;
  }

  for (const overlay of document.querySelectorAll<HTMLElement>("[data-np-theme-overlay]")) {
    overlay.hidden = true;
  }

  document.body.classList.remove("np-modal-open");
}

function onClick(event: MouseEvent): void {
  if (
    event.defaultPrevented ||
    event.button !== 0 ||
    event.ctrlKey ||
    event.metaKey ||
    event.shiftKey ||
    event.altKey
  ) {
    return;
  }

  const remove = closestFrom(event.target, "[data-np-theme-delete]");
  if (remove !== null) {
    event.preventDefault();
    deleteTheme(remove);
    return;
  }

  // 卡片上有包（提示里有「立即更新」）时整条提示都是更新的按钮（theme.js 的 'click .update-message'）；没有包时照常（打开浮层）。
  // 浮层的「更新可用」框只认「立即更新」本身（'click #update-theme'）：点标题或那句话不更新
  const cardNotice = closestFrom(
    event.target,
    "[data-np-themes] [data-np-theme] [data-np-theme-update-message]",
  );
  const update =
    cardNotice !== null
      ? cardNotice.querySelector<HTMLElement>("[data-np-theme-update]")
      : closestFrom(event.target, "[data-np-theme-overlay] [data-np-theme-update]");
  if (update !== null) {
    event.preventDefault();
    void updateTheme(update.dataset["npThemeUpdate"] ?? "");
    return;
  }

  const nav = closestFrom(event.target, "[data-np-theme-overlay] [data-np-theme-nav]");
  if (nav !== null) {
    event.preventDefault();
    if (nav.getAttribute("aria-disabled") !== "true") {
      step(nav.dataset["npThemeNav"] === "prev" ? "prev" : "next", nav);
    }

    return;
  }

  const closer = closestFrom(event.target, "[data-np-theme-overlay] [data-np-theme-close]");
  if (closer !== null) {
    event.preventDefault();
    void close(true);
    return;
  }

  const card = closestFrom(event.target, "[data-np-themes] [data-np-theme]");
  if (card === null || closestFrom(event.target, ".pg-theme__actions") !== null) {
    return;
  }

  event.preventDefault();
  open(card);
}

function onKeyDown(event: KeyboardEvent): void {
  const overlay = currentOverlay();
  if (overlay !== null) {
    overlayKeys(event, overlay);
    return;
  }

  // 「主题详情」（卡片截图链接）上按空格也打开（WordPress 的 .more-details 是按钮；回车走 click）
  const more = closestFrom(event.target, "[data-np-themes] [data-np-theme-more]");
  const card = more?.closest<HTMLElement>("[data-np-theme]") ?? null;
  if (card !== null && event.key === " ") {
    event.preventDefault();
    open(card);
  }
}

function overlayKeys(event: KeyboardEvent, overlay: HTMLElement): void {
  if (event.isComposing || document.querySelector("dialog[open]") !== null) {
    return;
  }

  if (event.key === "Escape") {
    event.preventDefault();
    void close(true);
    return;
  }

  if (event.altKey && (event.key === "ArrowLeft" || event.key === "ArrowRight")) {
    event.preventDefault();
    step(event.key === "ArrowLeft" ? "prev" : "next", null);
    return;
  }

  if (event.key !== "Tab") {
    return;
  }

  // 焦点在浮层里循环：第一个是头部第一个能用的箭头 / 关闭，最后一个是底部最后一个按钮
  const first = [
    ...overlay.querySelectorAll<HTMLElement>(".pg-overlay__header a, .pg-overlay__header button"),
  ].find((el) => el.getAttribute("aria-disabled") !== "true");
  const actions = [
    ...overlay.querySelectorAll<HTMLElement>(".pg-overlay__actions a, .pg-overlay__actions button"),
  ].filter((el) => el.getClientRects().length > 0);
  const last = actions[actions.length - 1];
  if (first === undefined || last === undefined) {
    return;
  }

  if (
    event.shiftKey &&
    (document.activeElement === first ||
      document.activeElement === overlay.querySelector("[role='dialog']"))
  ) {
    event.preventDefault();
    last.focus();
  } else if (!event.shiftKey && document.activeElement === last) {
    event.preventDefault();
    first.focus();
  }
}

function searchInput(target: EventTarget | null): HTMLInputElement | null {
  return target instanceof HTMLInputElement && target.closest("[data-np-theme-search]") !== null
    ? target
    : null;
}

function onInput(event: Event): void {
  const input = searchInput(event.target);
  if (input !== null) {
    scheduleSearch(input);
  }
}

function onKeyUp(event: KeyboardEvent): void {
  const input = searchInput(event.target);
  if (input !== null && event.key === "Escape") {
    input.value = "";
    scheduleSearch(input);
  }
}

function onSubmit(event: SubmitEvent): void {
  if (
    event.target instanceof HTMLFormElement &&
    event.target.querySelector("[data-np-theme-search]") !== null
  ) {
    event.preventDefault();
    const input = event.target.querySelector<HTMLInputElement>("[data-np-theme-search] input");
    if (input !== null) {
      window.clearTimeout(searchTimer);
      search(input.value);
    }
  }
}

function scheduleSearch(input: HTMLInputElement): void {
  window.clearTimeout(searchTimer);
  searchTimer = window.setTimeout(() => search(input.value), 500);
}

/** 关键词都出现在卡片的检索文字里才算匹配（WordPress 的 (?=.*词) 组合）。 */
export function matches(haystack: string, term: string): boolean {
  const words = term
    .trim()
    .toLowerCase()
    .split(/\s+/)
    .filter((w) => w.length > 0);
  const text = haystack.toLowerCase();
  return words.every((word) => text.includes(word));
}

let lastTerm: string | null = null;

/** 按关键词筛卡片、改计数、出 / 收「未找到主题」、播报、改地址。 */
export function search(value: string): void {
  const term = value.replace(/\+/g, " ");
  if (term === lastTerm) {
    return;
  }

  lastTerm = term;
  let count = 0;
  for (const card of cards()) {
    const visible = term.trim().length === 0 || matches(card.dataset["search"] ?? "", term);
    card.hidden = !visible;
    if (visible) {
      count++;
    }
  }

  const counter = document.querySelector("[data-np-theme-count]");
  if (counter !== null) {
    counter.textContent = String(count);
    counter.setAttribute("aria-label", sprintf(__("Themes.ThemesInTotal"), count));
  }

  const none = document.querySelector<HTMLElement>("[data-np-theme-none]");
  if (none !== null) {
    none.hidden = count > 0;
  }

  speak(
    count === 0
      ? __("Themes.NoThemesFoundTryADifferentSearch")
      : sprintf(__("Themes.NumberOfThemesFound"), count),
  );
  const url = new URL(location.href);
  if (term.trim().length > 0) {
    url.searchParams.set("q", term);
  } else {
    url.searchParams.delete("q");
  }

  history.replaceState(history.state, "", url.pathname + url.search);
}

/** 卡片（主题页网格里的那张）。 */
function cardOf(id: string): HTMLElement | null {
  return document.querySelector<HTMLElement>(
    `[data-np-themes] [data-np-theme="${CSS.escape(id)}"]`,
  );
}

/** 计数与「未找到主题」按现在看得见的卡片重算（不播报）。 */
function recount(): void {
  const count = visibleCards().length;
  const counter = document.querySelector("[data-np-theme-count]");
  if (counter !== null) {
    counter.textContent = String(count);
    counter.setAttribute("aria-label", sprintf(__("Themes.ThemesInTotal"), count));
  }

  const none = document.querySelector<HTMLElement>("[data-np-theme-none]");
  if (none !== null) {
    none.hidden = count > 0;
  }
}

/** 清空搜索（删除后 WordPress 的 $( '.wp-filter-search' ).val( '' ) + doSearch( '' )）：全部卡片回来、地址去掉 ?q=。 */
function clearSearch(): void {
  const input = document.querySelector<HTMLInputElement>("[data-np-theme-search] input");
  if (input !== null) {
    input.value = "";
  }

  lastTerm = "";
  for (const card of cards()) {
    card.hidden = false;
  }

  recount();
  const url = new URL(location.href);
  url.searchParams.delete("q");
  history.replaceState(history.state, "", url.pathname + url.search);
}

/** 菜单「外观 → 主题」后面的更新计数减一（updates.js decrementCount( 'theme' )），减到 0 去掉。 */
function decrementThemeUpdates(): void {
  const bubble = document.querySelector<HTMLElement>("[data-np-nav='themes'] .np-bubble");
  if (bubble === null) {
    return;
  }

  const next = Math.max(0, (Number(bubble.textContent?.trim()) || 0) - 1);
  if (next > 0) {
    bubble.textContent = String(next);
    return;
  }

  // 连同名字后面那个空格一起去掉（侧栏渲染成「主题 <span class="np-bubble">」）
  const previous = bubble.previousSibling;
  if (previous !== null && previous.nodeType === Node.TEXT_NODE) {
    previous.textContent = (previous.textContent ?? "").replace(/\s+$/u, "");
  }

  bubble.remove();
}

function deleteTheme(button: HTMLElement): void {
  const id = button.dataset["npThemeDelete"] ?? "";
  if (id.length === 0 || button.dataset["npDeleting"] === "1") {
    return;
  }

  if (
    !window.confirm(
      button.dataset["npThemeConfirm"] ?? __("Themes.AreYouSureYouWantToDeleteThisThemeCancel"),
    )
  ) {
    return;
  }

  void runDelete(button, id);
}

async function runDelete(button: HTMLElement, id: string): Promise<void> {
  const original = button.textContent ?? __("Common.Delete");
  button.dataset["npDeleting"] = "1";
  button.textContent = __("Plugins.Deleting");
  speak(__("Plugins.Deleting"));
  const overlay = button.closest<HTMLElement>("[data-np-theme-overlay]");
  // 先清掉上一次的错误提示（updates.js 的 $( '.theme-info .update-message' ).remove()）
  for (const old of overlay?.querySelectorAll("[data-np-theme-error]") ?? []) {
    old.remove();
  }

  const body = (await enqueue(() =>
    post({ action: `delete:${id}` }, ACTIONS_FORM),
  )) as ThemeResponse;
  delete button.dataset["npDeleting"];
  if (!body.success) {
    button.textContent = original;
    const message = sprintf(
      __("Themes.DeleteFailed"),
      body.error ?? __("Plugininstall.TheRequestCouldNotBeCompleted"),
    );
    errorNotice(overlay, message);
    speak(message, "assertive");
    return;
  }

  const card = cardOf(id);
  const hadUpdate = card?.dataset["npThemeHasUpdate"] === "1";
  // 浮层关上（同 _this.$el.find( '.close' ).trigger( 'click' )），再把卡片红底淡出、拿掉
  await close(true);
  overlay?.remove();
  if (card !== null) {
    card.style.backgroundColor = getComputedStyle(document.documentElement)
      .getPropertyValue(DELETED_COLOR)
      .trim();
    await fadeOut(card, 350, (element) => element.remove());
  }

  clearSearch();
  if (hadUpdate) {
    decrementThemeUpdates();
  }

  addNotice({
    id: "np-flash",
    tone: "success",
    text: body.message ?? __("Themes.TheThemeHasBeenDeleted"),
  });
  speak(__("Plugins.Deleted"));
  document.dispatchEvent(new CustomEvent("np:theme-delete", { detail: { ...body, theme: id } }));
}

/** 删除失败的提示：插在浮层说明前面（$( '.theme-info .theme-description' ).before( $message )），没有说明就接在信息栏末尾。 */
function errorNotice(overlay: HTMLElement | null, message: string): void {
  const info = overlay?.querySelector<HTMLElement>(".pg-overlay__info");
  if (info === null || info === undefined) {
    return;
  }

  const notice = make("div", "pg-plugins__notice pg-plugins__notice--error pg-overlay__notice");
  notice.setAttribute("role", "alert");
  notice.setAttribute("data-np-theme-error", "");
  notice.append(make("p", undefined, message));
  const description = info.querySelector(".pg-overlay__desc");
  if (description !== null) {
    description.before(notice);
  } else {
    info.append(notice);
  }
}

function setNotice(
  notice: HTMLElement,
  tone: "warning" | "success" | "error",
  state: string | null,
  text: string,
): void {
  notice.classList.remove(
    "pg-plugins__notice--warning",
    "pg-plugins__notice--success",
    "pg-plugins__notice--error",
    "is-updating",
    "is-updated",
  );
  notice.classList.add(`pg-plugins__notice--${tone}`);
  if (state !== null) {
    notice.classList.add(state);
  }

  const slot =
    notice.querySelector<HTMLElement>("[data-np-notice-text]") ?? notice.querySelector("p");
  if (slot !== null) {
    slot.textContent = text;
  }
}

/** 从源更新一个主题：卡片上与浮层里的提示一起变（wp.updates.updateTheme 的 $notice 是两处的并集）。 */
async function updateTheme(id: string): Promise<void> {
  const notices = [
    ...document.querySelectorAll<HTMLElement>(`[data-np-theme-update-message="${CSS.escape(id)}"]`),
  ];
  if (
    id.length === 0 ||
    notices.length === 0 ||
    notices.some((n) => n.classList.contains("is-updating") || n.classList.contains("is-updated"))
  ) {
    return;
  }

  for (const notice of notices) {
    // 浮层里的大提示去掉标题、变成普通提示（removeClass( 'notice-large' ) + find( 'h3' ).remove()）
    notice.classList.add("is-compact");
    setNotice(notice, "warning", "is-updating", __("Plugins.Updating"));
  }

  speak(__("Themes.UpdatingPleaseWait"));
  const body = (await enqueue(() =>
    post({ action: `update:${id}` }, ACTIONS_FORM),
  )) as ThemeResponse;
  if (body.success) {
    for (const notice of notices) {
      setNotice(notice, "success", "is-updated", __("Plugins.Updated"));
    }

    const version = document.querySelector(
      `[data-np-theme-overlay="${CSS.escape(id)}"] [data-np-theme-version]`,
    );
    if (version !== null && body.newVersion !== undefined) {
      version.textContent = sprintf(__("Themes.Version"), body.newVersion);
    }

    const card = cardOf(id);
    if (card !== null) {
      delete card.dataset["npThemeHasUpdate"];
    }

    speak(__("Plugins.UpdateCompletedSuccessfully"));
    decrementThemeUpdates();
  } else {
    const message = sprintf(
      __("Errors.UpdateFailedWithReason"),
      body.error ?? __("Plugininstall.TheRequestCouldNotBeCompleted"),
    );
    for (const notice of notices) {
      setNotice(notice, "error", null, message);
    }

    speak(message, "assertive");
  }

  document.dispatchEvent(new CustomEvent("np:theme-update", { detail: { ...body, theme: id } }));
}

/** 覆盖确认页：暂存的包过期前藏起替换按钮、亮出过期提示（common.js 119 分钟的定时器）。 */
function armExpiry(): void {
  for (const holder of document.querySelectorAll<HTMLElement>("[data-np-upload-expires]")) {
    if (holder.dataset["npExpiryArmed"] === "1") {
      continue;
    }

    const delay = Number(holder.dataset["npUploadExpires"]);
    const warning = document.querySelector<HTMLElement>("[data-np-upload-expired]");
    if (
      !Number.isFinite(delay) ||
      warning === null ||
      holder.querySelector("[data-np-upload-overwrite]") === null
    ) {
      continue;
    }

    holder.dataset["npExpiryArmed"] = "1";
    window.setTimeout(
      () => {
        for (const button of holder.querySelectorAll<HTMLElement>("[data-np-upload-overwrite]")) {
          button.hidden = true;
        }

        warning.hidden = false;
        speak(warning.textContent ?? "");
      },
      Math.max(0, delay),
    );
  }
}

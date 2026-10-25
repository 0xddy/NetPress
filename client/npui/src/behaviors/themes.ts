// 主题页（照 WordPress themes.php 的 theme.js）。全部主题的卡片与详情浮层都由服务端渲染（浮层先 hidden），脚本只管显示与切换：
// - 搜索框 [data-np-theme-search]：边输入边筛（500ms 防抖），名称 / ID / 说明里含全部关键词的卡片留下（空格分词），
//   标题旁的计数跟着变，没有结果时出「未找到主题，请重新搜索。」，读屏播报「找到的主题数：n」；Esc 清空；回车不提交；地址 ?q= 跟着改。
// - 点卡片（截图、名称条，不含右下的按钮）或在卡片上按回车 / 空格：打开这个主题的浮层（不刷新页面，地址 pushState ?theme=），
//   100ms 后焦点到浮层；Tab 在浮层里循环；Esc 或「关闭」：浮层 130ms 淡出后藏起，地址回到列表，焦点回到那张卡片。
// - 浮层里的 ‹ ›（或 Alt + ← / →，WordPress 7.1 要按住 Alt，免得和读屏的方向键冲突）：在当前看得见的卡片里换上一个 / 下一个，
//   立即重画（没有动画），焦点留在按下的箭头上，500ms 防抖播报「主题详情：名称」；到头的箭头灰掉。浏览器后退 / 前进同步浮层。
// 没有脚本时卡片与箭头是 ?theme= 的链接、搜索是 GET 表单，服务端渲染同样的浮层。

import { fadeOut } from "./slide";
import { speak } from "./speak";
import { closestFrom } from "./util";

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

  if (document.querySelector("[data-np-themes]") !== null) {
    document.querySelector("[data-np-themes]")?.classList.add("is-rendered");
    lastTerm = document.querySelector<HTMLInputElement>("[data-np-theme-search] input")?.value ?? "";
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
  return [...document.querySelectorAll<HTMLElement>("[data-np-theme-overlay]")].find((o) => !o.hidden) ?? null;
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
    overlay.querySelector<HTMLElement>(`[data-np-theme-nav="${focus.dataset["npThemeNav"] ?? ""}"]`)?.focus();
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
  const index = list.findIndex((card) => card.dataset["npTheme"] === overlay.dataset["npThemeOverlay"]);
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
  announceTimer = window.setTimeout(() => speak(`主题详情：${name}`), 500);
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
  if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) {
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
  const first = [...overlay.querySelectorAll<HTMLElement>(".pg-overlay__header a, .pg-overlay__header button")].find((el) => el.getAttribute("aria-disabled") !== "true");
  const actions = [...overlay.querySelectorAll<HTMLElement>(".pg-overlay__actions a, .pg-overlay__actions button")].filter((el) => el.getClientRects().length > 0);
  const last = actions[actions.length - 1];
  if (first === undefined || last === undefined) {
    return;
  }

  if (event.shiftKey && (document.activeElement === first || document.activeElement === overlay.querySelector("[role='dialog']"))) {
    event.preventDefault();
    last.focus();
  } else if (!event.shiftKey && document.activeElement === last) {
    event.preventDefault();
    first.focus();
  }
}

function searchInput(target: EventTarget | null): HTMLInputElement | null {
  return target instanceof HTMLInputElement && target.closest("[data-np-theme-search]") !== null ? target : null;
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
  if (event.target instanceof HTMLFormElement && event.target.querySelector("[data-np-theme-search]") !== null) {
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
  const words = term.trim().toLowerCase().split(/\s+/).filter((w) => w.length > 0);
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
    counter.setAttribute("aria-label", `共 ${count} 个主题`);
  }

  const none = document.querySelector<HTMLElement>("[data-np-theme-none]");
  if (none !== null) {
    none.hidden = count > 0;
  }

  speak(count === 0 ? "未找到主题，请重新搜索。" : `找到的主题数：${count}`);
  const url = new URL(location.href);
  if (term.trim().length > 0) {
    url.searchParams.set("q", term);
  } else {
    url.searchParams.delete("q");
  }

  history.replaceState(history.state, "", url.pathname + url.search);
}

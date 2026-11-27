// 媒体库页的增强（照 WordPress upload.php 网格模式的 media-grid.js / media-views.js，与 media-new.php 的 plupload handlers.js）。
// 服务端渲染的页面没有脚本也能用（状态都在查询串里）；有脚本时：
// - 网格 [data-np-media-grid]：类型下拉与「全部日期」下拉改了、搜索框停 500ms（2 个字起）就地换结果，地址跟着改（replaceState）；往下滚动离底不到 2 屏时
//   取下一页接在后面（7.1 缺省的无限滚动，离底不到 1/3 屏时工具条上转圈）；方向键在格子间移焦点；搜索结果念给读屏。
// - 点缩略图就地开「附件详情」：从 ?media={id} 那一页取回 [data-np-media-detail] 换上，地址 pushState；上一个 / 下一个按网格里的顺序
//   （到头就灰掉），Alt + ← / → 也行（7.1：要按 Alt，免得和读屏冲突），切换后念「正在查看媒体项目：…」；Esc、关闭、点遮罩关掉，
//   地址 replaceState 回去，焦点回到那一格；Tab 关在窗口里。字段改了就存（转圈，「已保存。」2 秒）；标题改了网格里那一格跟着变；
//   音频的特色图片用媒体选择器设置、更换或移除，与其他字段按顺序保存；
//   「永久删除」确认后 DELETE，窗口关掉、格子去掉、焦点到前一格（没有就后一格）。
// - 「批量选择」就地切换：别的筛选藏起来，出现「永久删除」（选了才可点），按钮字变「取消」，点格子是选中 / 取消，Shift 选一段，Esc 退出；
//   删除确认后逐个 DELETE、格子去掉、退出批量选择；滚过筛选条时它吸顶。
// - 「添加媒体文件」在网格上方开合上传区（aria-expanded，关闭后焦点回到按钮）；文件拖进窗口整屏淡入「拖文件至此可上传」（250ms）；
//   传的时候网格最前面是带进度条的占位格，传完换成真的一格；失败的列在网格上方，「忽略错误」清掉。
// - 「上传媒体」页 form[data-np-media-upload]：选了或拖进文件就逐个上传，下面每个文件一行：文件名 + 进度条（百分比），传完显示「处理中…」，
//   再换成缩略图、标题、文件名、「编辑」「复制网址至剪贴板」（旁边「已复制！」3 秒）；失败的一行「不再显示」可关（淡出 200ms）。
// - 列表的查找浮层 [data-np-media-find]（照 js/media.js 的 findPosts）：行里的「现在附加到文章或页面」与批量「附加」就地打开（不跳 ?attach=），
//   记下要附加哪几项（[data-np-media-affected]，同 WordPress 的 #affected），候选从 /admin/_actions/media/find-posts 取；
//   点整行就选中那一行的 radio，没选就不许提交「选择」；Esc、×、点遮罩关掉，Tab 关在浮层里。

import { __, sprintf } from "@netpress/i18n";

import { ApiError, apiFetch, apiJson, problemText } from "../api";
import { disposeMediaPreviews, mountMediaPreviews } from "../media/preview";
import {
  SAVED_MS,
  cancelMetadataWrites,
  displayName,
  hasFiles,
  hideDrop,
  icon,
  isImage,
  message,
  neighbor,
  pickMedia,
  placeholder,
  queueMetadataWrite,
  saveState,
  setProgress,
  showDrop,
  upload,
  type Item,
} from "./media-picker";
import { fadeOut } from "./slide";
import { speak } from "./speak";
import { toast } from "./toast";
import { closestFrom, make } from "./util";

/** 搜索的停顿（media-views.js Search 的 _.debounce(…, 500)）。 */
const SEARCH_DELAY = 500;

/** 滚动检查的节流（Attachments 的 refreshSensitivity）。 */
const SCROLL_THROTTLE = 200;

/** 切换上一个 / 下一个后念标题的停顿（announceMediaItemDebounced）。 */
const ANNOUNCE_DELAY = 500;

/** 失败行「不再显示」的淡出（handlers.js 的 fadeOut(200)）。 */
const DISMISS_MS = 200;

/** 网格的翻页状态。 */
interface GridState {
  page: number;
  pages: number;
  total: number;
  loading: boolean;
}

let installed = false;
const grid: GridState = { page: 1, pages: 1, total: 0, loading: false };
let gridResizeObserver: ResizeObserver | null = null;
let selecting = false;
const selection = new Set<HTMLElement>();
let searchTimer = 0;
let scrollTimer = 0;
let announceTimer = 0;
let savedTimer = 0;
const fieldVersions = new WeakMap<HTMLElement, number>();
let metadataRequest = 0;
let lastSearch = "";
let leaveTimer = 0;
let opener: string | null = null;
/** 关闭、切换或增强导航后丢弃旧详情请求。 */
let detailRequest = 0;

/** 装上（幂等；事件全部委托到 document / window）。 */
export function init(): void {
  detailRequest += 1;
  if (!installed) {
    installed = true;
    // 延迟加载可能在 Blazor.start() 之后安装；click / submit 走捕获阶段，先于 Blazor 增强导航拦截。
    document.addEventListener("click", onClick, true);
    document.addEventListener("change", onChange);
    document.addEventListener("input", onInput);
    document.addEventListener("submit", onSubmit, true);
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("dragover", onDragOver);
    document.addEventListener("dragleave", onDragLeave);
    document.addEventListener("drop", onDrop);
    window.addEventListener("scroll", onScroll, { passive: true });
    window.addEventListener("resize", () => updateGridColumns(tilesOf()));
  }

  gridResizeObserver?.disconnect();
  gridResizeObserver = null;
  const tiles = tilesOf();
  if (tiles !== null) {
    updateGridColumns(tiles);
    if (typeof ResizeObserver !== "undefined") {
      gridResizeObserver = new ResizeObserver(() => updateGridColumns(tiles));
      gridResizeObserver.observe(tiles);
    }
  }

  if (selecting) {
    setSelecting(false);
  }

  const browser = browserOf();
  if (browser !== null) {
    grid.page = number(browser.dataset["npMediaPage"], 1);
    grid.pages = number(browser.dataset["npMediaPages"], 1);
    grid.total = number(browser.dataset["npMediaTotal"], 0);
    grid.loading = false;
    for (const pager of document.querySelectorAll<HTMLElement>("[data-np-media-pager]")) {
      pager.hidden = true;
    }

    // 类型与「全部日期」下拉改了不再整页提交，就地换
    document.getElementById("np-filter-mime")?.removeAttribute("data-np-autosubmit");
    document.getElementById("np-filter-date")?.removeAttribute("data-np-autosubmit");
    lastSearch = searchTerm();
    checkScroll();
  }

  const modal = document.querySelector<HTMLElement>("[data-np-media-modal]");
  if (modal !== null) {
    enhanceModal(modal, false);
  }

  // 延迟加载完成前若用户已选好文件（change 已触发），初始化时立即补处理。
  for (const input of document.querySelectorAll<HTMLInputElement>(
    "form[data-np-media-upload] input[type='file'], input[type='file'][data-np-media-files]",
  )) {
    if (input.files !== null && input.files.length > 0) {
      const files = [...input.files];
      const form = uploadFormOf(input);
      input.value = "";
      if (form !== null) {
        void uploadToPage(form, files);
      } else {
        void uploadToGrid(files);
      }
    }
  }
}

// ───────── 网格：筛选、搜索、往下滚动接下一页 ─────────

function browserOf(): HTMLElement | null {
  return document.querySelector<HTMLElement>("[data-np-media-grid]");
}

function tilesOf(): HTMLElement | null {
  return document.querySelector<HTMLElement>("[data-np-media-grid] [data-np-media-tiles]");
}

/** 原站按网格内容宽度四舍五入取列数，隐藏时保留现有列数或 CSS 的默认布局。 */
function updateGridColumns(tiles: HTMLElement | null): void {
  if (tiles === null) {
    return;
  }

  const style = getComputedStyle(tiles);
  const edges = [style.paddingLeft, style.paddingRight, style.borderLeftWidth, style.borderRightWidth]
    .reduce((total, value) => total + (Number.parseFloat(value) || 0), 0);
  const width = tiles.getBoundingClientRect().width - edges;
  if (width > 0) {
    const ideal = window.innerWidth < 640 ? 135 : 150;
    const columns = Math.max(1, Math.min(Math.round(width / ideal), 12));
    tiles.style.setProperty("grid-template-columns", `repeat(${String(columns)}, minmax(0, 1fr))`);
  }
}

function number(raw: string | undefined, fallback: number): number {
  const value = Number.parseInt(raw ?? "", 10);
  return Number.isNaN(value) ? fallback : value;
}

/** 搜索词：2 个字起才算（Search 视图：searchTerm.length > 1）。 */
function searchTerm(): string {
  const input = document.getElementById("np-filter-q");
  const value = input instanceof HTMLInputElement ? input.value.trim() : "";
  return value.length > 1 ? value : "";
}

/** 当前筛选的地址（去掉附件详情、上传、批量选择与页码）。 */
function filterUrl(): URL {
  const url = new URL(location.href);
  for (const key of ["media", "upload", "select", "attach", "ps", "page", "error"]) {
    url.searchParams.delete(key);
  }

  const mime = document.getElementById("np-filter-mime");
  if (mime instanceof HTMLSelectElement) {
    if (mime.value.length > 0) {
      url.searchParams.set("mime", mime.value);
    } else {
      url.searchParams.delete("mime");
    }
  }

  const date = document.getElementById("np-filter-date");
  if (date instanceof HTMLSelectElement) {
    if (date.value.length > 0 && date.value !== "0") {
      url.searchParams.set("m", date.value);
    } else {
      url.searchParams.delete("m");
    }
  }

  const search = searchTerm();
  if (search.length > 0) {
    url.searchParams.set("q", search);
  } else {
    url.searchParams.delete("q");
  }

  return url;
}

interface Fetched {
  doc: Document;
  tiles: HTMLLIElement[];
  page: number;
  pages: number;
  total: number;
}

async function fetchPage(url: URL): Promise<Fetched | null> {
  const response = await fetch(url, {
    credentials: "same-origin",
    headers: { Accept: "text/html" },
  });
  if (!response.ok) {
    throw new ApiError(response.status, problemText(null, response.status));
  }

  const doc = new DOMParser().parseFromString(await response.text(), "text/html");
  const browser = doc.querySelector<HTMLElement>("[data-np-media-grid]");
  if (browser === null) {
    return null;
  }

  const tiles = [...browser.querySelectorAll<HTMLLIElement>("[data-np-media-tiles] > li")].map(
    (li) => document.importNode(li, true),
  );
  return {
    doc,
    tiles,
    page: number(browser.dataset["npMediaPage"], 1),
    pages: number(browser.dataset["npMediaPages"], 1),
    total: number(browser.dataset["npMediaTotal"], 0),
  };
}

function spinner(on: boolean): void {
  const element = document.querySelector<HTMLElement>("[data-np-media-spinner]");
  if (element !== null) {
    element.hidden = !on;
  }
}

/** 筛选或搜索变了：从第一页重取（不整页刷新）。 */
async function requery(): Promise<void> {
  const tiles = tilesOf();
  const none = document.querySelector<HTMLElement>("[data-np-media-none]");
  if (tiles === null) {
    return;
  }

  const url = filterUrl();
  history.replaceState(history.state, "", url);
  grid.loading = true;
  spinner(true);
  try {
    const result = await fetchPage(url);
    if (result === null || !tiles.isConnected) {
      return;
    }

    tiles.replaceChildren(...result.tiles);
    selection.clear();
    grid.page = result.page;
    grid.pages = result.pages;
    grid.total = result.total;
    tiles.hidden = result.tiles.length === 0;
    if (none !== null) {
      none.hidden = result.tiles.length > 0;
    }

    if (selecting) {
      markSelectable();
    }

    announce();
  } catch (error) {
    toast({ tone: "error", text: message(error) });
  } finally {
    grid.loading = false;
    spinner(false);
    checkScroll();
  }
}

/** 搜索结果念给读屏（announceSearchResults，只在有搜索词时念）。 */
function announce(): void {
  if (searchTerm().length === 0) {
    return;
  }

  const count = tilesOf()?.querySelectorAll("li").length ?? 0;
  if (count === 0) {
    speak(__("Medialibrary.NoMediaItemsFoundPleaseSearchAgain"));
  } else if (grid.page < grid.pages) {
    speak(
      sprintf(
        __("Medialibrary.NumberOfMediaItemsDisplayedScrollDownForMoreResults"),
        String(count),
      ),
    );
  } else {
    speak(sprintf(__("Medialibrary.NumberOfMediaItemsFound"), String(count)));
  }
}

/** Attachments.scroll：离底不到 1/3 屏时转圈，剩不到 2 屏（scrollHeight < 已滚 + 3 屏）时取下一页。 */
function checkScroll(): void {
  if (browserOf() === null || grid.loading || grid.page >= grid.pages) {
    return;
  }

  const root = document.documentElement;
  const top = window.scrollY;
  const height = window.innerHeight;
  if (root.scrollHeight - (top + height) < height / 3) {
    spinner(true);
  }

  if (root.scrollHeight < top + height * 3) {
    void loadMore();
  }
}

async function loadMore(): Promise<void> {
  const tiles = tilesOf();
  if (tiles === null || grid.loading || grid.page >= grid.pages) {
    return;
  }

  grid.loading = true;
  spinner(true);
  const url = filterUrl();
  url.searchParams.set("page", String(grid.page + 1));
  try {
    const result = await fetchPage(url);
    if (result === null) {
      return;
    }

    for (const li of result.tiles) {
      const id = li.querySelector<HTMLElement>("[data-np-media-id]")?.dataset["npMediaId"];
      if (
        id === undefined ||
        tiles.querySelector(`[data-np-media-id="${CSS.escape(id)}"]`) === null
      ) {
        tiles.append(li);
      }
    }

    // 服务端没翻到下一页（比如这期间删了东西）：别再取了，免得一直重复请求
    grid.pages = result.page > grid.page ? result.pages : grid.page;
    grid.page = Math.max(grid.page, result.page);
    grid.total = result.total;
    if (selecting) {
      markSelectable();
    }
  } catch {
    // 网络不通：下次滚动再试
  } finally {
    grid.loading = false;
    spinner(false);
    window.setTimeout(checkScroll, 0);
  }
}

function onScroll(): void {
  if (scrollTimer !== 0) {
    return;
  }

  scrollTimer = window.setTimeout(() => {
    scrollTimer = 0;
    checkScroll();
    fixToolbar();
  }, SCROLL_THROTTLE);
}

// ───────── 批量选择 ─────────

function setSelecting(on: boolean): void {
  selecting = on;
  if (!on) {
    selection.clear();
  }

  const browser = browserOf();
  const toolbar = document.querySelector<HTMLElement>(".pg-media__toolbar");
  const bulk = document.querySelector<HTMLElement>("[data-np-media-bulk]");
  const remove = document.querySelector<HTMLButtonElement>("[data-np-media-delete-selected]");
  if (browser === null || toolbar === null || bulk === null || remove === null) {
    return;
  }

  toolbar.classList.toggle("is-selecting", on);
  browser.classList.toggle("is-selecting", on);
  remove.hidden = !on;
  remove.disabled = true;
  bulk.textContent = on ? __("Common.Cancel") : __("Medialibrary.BulkSelect");
  bulk.setAttribute("aria-pressed", on ? "true" : "false");
  if (on) {
    markSelectable();
  } else {
    for (const tile of browser.querySelectorAll<HTMLElement>("[data-np-media-id]")) {
      tile.removeAttribute("role");
      tile.removeAttribute("aria-checked");
      tile.removeAttribute("aria-current");
    }

    fixToolbar();
  }
}

function markSelectable(): void {
  for (const tile of browserOf()?.querySelectorAll<HTMLElement>("[data-np-media-id]") ?? []) {
    tile.setAttribute("role", "checkbox");
    if (!tile.hasAttribute("aria-checked")) {
      tile.setAttribute("aria-checked", "false");
    }
  }

  syncDeleteSelected();
}

function selectedTiles(): HTMLElement[] {
  return [
    ...(browserOf()?.querySelectorAll<HTMLElement>("[data-np-media-id][aria-checked='true']") ??
      []),
  ];
}

function toggleTile(tile: HTMLElement, shift: boolean): void {
  const browser = browserOf();
  if (browser === null) {
    return;
  }

  // 从当前网格取范围起点，筛选换掉网格项后不会沿用旧起点。
  const current = browser.querySelector<HTMLElement>("[data-np-media-id][aria-current='true']");
  const between = shift && current !== null;
  if (between) {
    const tiles = [...browser.querySelectorAll<HTMLElement>("[data-np-media-id]")];
    const start = tiles.indexOf(current);
    const end = tiles.indexOf(tile);
    for (const item of tiles.slice(Math.min(start, end), Math.max(start, end) + 1)) {
      item.setAttribute("aria-checked", "true");
      selection.add(item);
    }
  }

  const on = between || tile.getAttribute("aria-checked") !== "true";
  tile.setAttribute("aria-checked", on ? "true" : "false");
  if (on) {
    selection.add(tile);
  } else {
    selection.delete(tile);
  }

  // 取消选中后，按加入顺序回退到最近选中的一格（Selection.single）。
  current?.removeAttribute("aria-current");
  const next = on ? tile : [...selection].reverse().find(
    (item) => browser.contains(item) && item.getAttribute("aria-checked") === "true",
  );
  next?.setAttribute("aria-current", "true");
  syncDeleteSelected();
}

function syncDeleteSelected(): void {
  const remove = document.querySelector<HTMLButtonElement>("[data-np-media-delete-selected]");
  if (remove !== null) {
    remove.disabled = selectedTiles().length === 0;
  }
}

async function deleteSelected(): Promise<void> {
  const tiles = selectedTiles();
  if (tiles.length === 0) {
    return;
  }

  spinner(true);
  const results = await Promise.all(
    tiles.map(async (tile) => ({ tile, ok: await destroy(tile.dataset["npMediaId"] ?? "") })),
  );
  spinner(false);
  for (const { tile, ok } of results) {
    if (ok) {
      removeTile(tile);
    }
  }

  if (results.some((result) => !result.ok)) {
    window.alert(__("Medialibrary.AnErrorOccurredWhileDeletingTheAttachment"));
  }

  setSelecting(false);
}

/** 批量选择时筛选条滚过管理栏就吸顶（Manage.fixPosition）。 */
function fixToolbar(): void {
  const toolbar = document.querySelector<HTMLElement>(".pg-media__toolbar");
  const browser = browserOf();
  if (toolbar === null || browser === null) {
    return;
  }

  const bar =
    Number.parseFloat(
      getComputedStyle(document.documentElement).getPropertyValue("--npa-adminbar-h"),
    ) || 32;
  const fixed = selecting && browser.getBoundingClientRect().top < bar + 16 + toolbar.offsetHeight;
  if (fixed && !toolbar.classList.contains("is-fixed")) {
    toolbar.style.setProperty("width", `${String(toolbar.getBoundingClientRect().width)}px`);
  }

  toolbar.classList.toggle("is-fixed", fixed);
  if (!fixed) {
    toolbar.style.removeProperty("width");
  }
}

// ───────── 附件详情窗口 ─────────

/** 就地开一项：取回那一页的 [data-np-media-detail] 换上。 */
async function openDetail(id: string, push: boolean): Promise<void> {
  const request = ++detailRequest;
  const browser = browserOf();
  const url = filterUrl();
  url.searchParams.set("media", id);
  let fresh: HTMLElement | null = null;
  try {
    const response = await fetch(url, {
      credentials: "same-origin",
      headers: { Accept: "text/html" },
    });
    const doc = new DOMParser().parseFromString(await response.text(), "text/html");
    fresh = doc.querySelector<HTMLElement>("[data-np-media-detail]");
  } catch {
    fresh = null;
  }

  if (request !== detailRequest || (browser !== null && !browser.isConnected)) return;
  if (fresh === null) {
    location.assign(url);
    return;
  }

  const node = document.importNode(fresh, true);
  const existing = document.querySelector<HTMLElement>("[data-np-media-detail]");
  if (existing !== null) {
    disposeMediaPreviews(existing);
    existing.replaceWith(node);
  } else {
    (document.getElementById("np-filters") ?? document.body).after(node);
  }

  if (push) {
    history.pushState(history.state, "", url);
  }

  const modal = node.querySelector<HTMLElement>("[data-np-media-modal]");
  if (modal !== null) {
    enhanceModal(modal, true);
  }
}

function enhanceModal(modal: HTMLElement, focus: boolean): void {
  mountMediaPreviews(modal);
  document.documentElement.classList.add("np-modal-open");
  // 有脚本时字段改了就存，「保存更改」按钮用不着
  for (const button of modal.querySelectorAll<HTMLElement>("[data-np-media-save]")) {
    button.hidden = true;
  }

  syncNav(modal);
  const frame = modal.querySelector<HTMLElement>(".pg-media__frame");
  frame?.setAttribute("tabindex", "-1");
  if (focus || document.activeElement === document.body || document.activeElement === null) {
    frame?.focus();
  }
}

function currentId(): string | null {
  return document.querySelector<HTMLElement>("[data-np-media-modal]")?.dataset["npMediaId"] ?? null;
}

function tileFor(id: string): HTMLElement | null {
  return browserOf()?.querySelector<HTMLElement>(`[data-np-media-id="${CSS.escape(id)}"]`) ?? null;
}

/** 网格里的前一格 / 后一格。 */
function neighborOf(id: string, direction: "prev" | "next"): HTMLElement | null {
  const li = tileFor(id)?.closest("li");
  const other = direction === "prev" ? li?.previousElementSibling : li?.nextElementSibling;
  return other?.querySelector<HTMLElement>("[data-np-media-id]") ?? null;
}

/** 上一个 / 下一个按网格里的顺序重画（toggleNav）：没有就灰掉。网格里找不到这一项时保留服务端给的。 */
function syncNav(modal: HTMLElement): void {
  const id = modal.dataset["npMediaId"];
  if (id === undefined || tileFor(id) === null) {
    return;
  }

  for (const direction of ["prev", "next"] as const) {
    const current = modal.querySelector<HTMLElement>(`[data-np-media-nav="${direction}"]`);
    if (current === null) {
      continue;
    }

    const target = neighborOf(id, direction);
    const label =
      direction === "prev"
        ? __("Medialibrary.EditPreviousMediaItem")
        : __("Medialibrary.EditNextMediaItem");
    const svg = current.querySelector("svg")?.cloneNode(true) ?? icon("close", 24);
    let replacement: HTMLElement;
    if (target === null) {
      replacement = make("span", "pg-media__navbtn is-disabled");
      replacement.setAttribute("aria-hidden", "true");
    } else {
      const link = make("a", "pg-media__navbtn");
      link.href = target.getAttribute("href") ?? "#";
      replacement = link;
    }

    replacement.dataset["npMediaNav"] = direction;
    replacement.append(make("span", "np-sr", label), svg);
    current.replaceWith(replacement);
  }
}

async function step(direction: "prev" | "next"): Promise<void> {
  const id = currentId();
  const target = id === null ? null : neighborOf(id, direction);
  const nextId = target?.dataset["npMediaId"];
  if (nextId === undefined) {
    return;
  }

  await openDetail(nextId, true);
  // 焦点留在同一个方向的按钮上；那边到头了就换到另一个（focusNavButton）
  const modal = document.querySelector<HTMLElement>("[data-np-media-modal]");
  if (modal?.dataset["npMediaId"] !== nextId) return;
  const same = modal?.querySelector<HTMLElement>(`a[data-np-media-nav="${direction}"]`);
  const other = modal?.querySelector<HTMLElement>(
    `a[data-np-media-nav="${direction === "prev" ? "next" : "prev"}"]`,
  );
  (same ?? other ?? modal?.querySelector<HTMLElement>(".pg-media__frame"))?.focus();
  window.clearTimeout(announceTimer);
  const title = target?.getAttribute("aria-label") ?? nextId;
  announceTimer = window.setTimeout(
    () => speak(sprintf(__("Medialibrary.ViewingMediaItem"), title)),
    ANNOUNCE_DELAY,
  );
}

function closeDetail(): void {
  detailRequest += 1;
  const detail = document.querySelector<HTMLElement>("[data-np-media-detail]");
  const id = currentId();
  window.clearTimeout(announceTimer);
  if (detail !== null) {
    disposeMediaPreviews(detail);
    detail.remove();
  }
  document.documentElement.classList.remove("np-modal-open");
  const url = new URL(location.href);
  url.searchParams.delete("media");
  history.replaceState(history.state, "", url);
  const back = (id === null ? null : tileFor(id)) ?? (opener === null ? null : tileFor(opener));
  opener = null;
  back?.focus();
}

function showMetadataStatus(modal: HTMLElement, state: Parameters<typeof saveState>[2]): void {
  const status = modal.querySelector<HTMLElement>("[data-np-media-status]");
  const saving = status?.querySelector<HTMLElement>(".np-spinner");
  const saved = status?.querySelector<HTMLElement>(".pg-media__saved");
  window.clearTimeout(savedTimer);
  if (!saving || !saved) return;

  saveState(saving, saved, state);
  if (state === "complete") {
    savedTimer = window.setTimeout(() => saveState(saving, saved, "ready"), SAVED_MS);
  }
}

/** 字段改了就存（Attachment.updateSetting / save）。 */
async function autosave(field: HTMLInputElement | HTMLTextAreaElement): Promise<void> {
  const modal = field.closest<HTMLElement>("[data-np-media-modal]");
  const id = modal?.dataset["npMediaId"];
  const name = field.dataset["npMediaField"];
  // 值没变不存（Attachment.updateSetting：model.get(setting) !== value 才 save）；回车与失焦的 change 也不会存两次
  const checkbox = field instanceof HTMLInputElement && field.type === "checkbox" ? field : null;
  const value = checkbox?.checked ?? field.value;
  const before = field.dataset["npSaved"] ?? String(checkbox?.defaultChecked ?? field.defaultValue);
  if (
    modal === null ||
    id === undefined ||
    name === undefined ||
    before === String(value)
  ) {
    return;
  }

  const request = ++metadataRequest;
  fieldVersions.set(field, request);
  const current = () =>
    modal.isConnected && currentId() === id && fieldVersions.get(field) === request;
  field.dataset["npSaved"] = String(value);
  showMetadataStatus(modal, "waiting");

  try {
    const written = await queueMetadataWrite(
      id,
      () => modal.isConnected && currentId() === id,
      async () => {
        await apiJson<unknown>(
          `/api/v1/media/${id}${name === "description" ? "/description" : ""}`,
          {
            method: name === "description" ? "PUT" : "PATCH",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ [name]: value }),
          },
        );
        if (checkbox !== null) checkbox.defaultChecked = value === true;
      },
    );
    if (!written) return;
  } catch (error) {
    if (!current()) return;
    // 没存上：下次改了照样存
    field.dataset["npSaved"] = checkbox === null ? before : String(checkbox.defaultChecked);
    if (request === metadataRequest) showMetadataStatus(modal, "error");

    toast({ tone: "error", text: message(error) });
    return;
  }

  if (!current()) return;
  if (request === metadataRequest) showMetadataStatus(modal, "complete");

  // 标题改了，网格里那一格的名字条与读屏名跟着变（_syncTitle）
  if (name === "title") {
    const tile = tileFor(id);
    const label = field.value.trim();
    if (tile !== null && label.length > 0) {
      tile.setAttribute("aria-label", label);
      const strip = tile.querySelector(".np-media-tile__name");
      if (strip !== null && tile.querySelector("img") !== null) {
        strip.textContent = label;
      }
    }
  }
}

/** 只在选图确认或移除时保存；异步完成后只更新原来的详情窗口。 */
async function updateArtwork(modal: HTMLElement, action: HTMLElement): Promise<void> {
  const panel = action.closest("[data-np-media-artwork]");
  const pick = panel?.querySelector<HTMLButtonElement>("[data-np-media-artwork-pick]");
  const remove = panel?.querySelector<HTMLButtonElement>("[data-np-media-artwork-remove]");
  const preview = panel?.querySelector<HTMLImageElement>("[data-np-media-artwork-preview]");
  const empty = panel?.querySelector<HTMLElement>("[data-np-media-artwork-empty]");
  const hint = panel?.querySelector<HTMLElement>("[data-np-media-artwork-hint]");
  const id = modal.dataset["npMediaId"];
  if (!pick || !remove || !preview || !empty || !hint || id === undefined) return;
  if (action.getAttribute("aria-disabled") === "true") return;

  action.focus();
  const current = () => modal.isConnected && currentId() === id;
  const image =
    action === remove
      ? null
      : (
          await pickMedia({
            mime: "image/",
            multiple: false,
            title: __("PostSummary.FeaturedImage"),
            button: __("Content.SetFeaturedImage"),
          })
        )?.[0];
  if (image === undefined || !current()) return;

  pick.setAttribute("aria-disabled", "true");
  remove.setAttribute("aria-disabled", "true");
  const request = ++metadataRequest;
  showMetadataStatus(modal, "waiting");
  let returnFocus = false;
  try {
    const written = await queueMetadataWrite(id, current, async () => {
      await apiJson<unknown>(`/api/v1/media/${id}/artwork`, {
        method: "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ mediaId: image?.id ?? null }),
      });
    });
    if (!current()) return;
    if (!written) {
      if (request === metadataRequest) showMetadataStatus(modal, "ready");
      return;
    }

    returnFocus = image === null && document.activeElement === remove;
    if (image === null) {
      preview.removeAttribute("src");
      preview.alt = "";
      pick.removeAttribute("aria-label");
    } else {
      preview.src = image.url;
      preview.alt = image.alt;
      pick.setAttribute("aria-label", pick.dataset["npMediaArtworkEdit"] ?? "");
    }
    preview.hidden = image === null;
    empty.hidden = image !== null;
    hint.hidden = image === null;
    remove.hidden = image === null;
    if (request === metadataRequest) showMetadataStatus(modal, "complete");
  } catch (error) {
    if (!current()) return;
    if (request === metadataRequest) showMetadataStatus(modal, "error");
    toast({ tone: "error", text: message(error) });
  } finally {
    pick.removeAttribute("aria-disabled");
    remove.removeAttribute("aria-disabled");
  }
  if (returnFocus) pick.focus();
}

/** DELETE 一项；成功给 true。 */
async function destroy(id: string): Promise<boolean> {
  cancelMetadataWrites(id);
  try {
    const response = await apiFetch(`/api/v1/media/${id}`, { method: "DELETE" });
    return response.ok;
  } catch {
    return false;
  }
}

function removeTile(tile: HTMLElement): void {
  tile.closest("li")?.remove();
  grid.total = Math.max(0, grid.total - 1);
  const tiles = tilesOf();
  const none = document.querySelector<HTMLElement>("[data-np-media-none]");
  if (tiles !== null && tiles.children.length === 0) {
    tiles.hidden = true;
    if (none !== null) {
      none.hidden = false;
    }
  }
}

/** 窗口里的「永久删除」（Details.deleteAttachment）：已在捕获阶段确认过（lists.ts 的 data-np-confirm）。 */
async function deleteCurrent(): Promise<void> {
  const id = currentId();
  if (id === null) {
    return;
  }

  if (!(await destroy(id))) {
    window.alert(__("Medialibrary.AnErrorOccurredWhileDeletingTheAttachment"));
    return;
  }

  const tile = tileFor(id);
  const focusTarget = neighborOf(id, "prev") ?? neighborOf(id, "next");
  if (tile !== null) {
    removeTile(tile);
  }

  opener = null;
  closeDetail();
  focusTarget?.focus();
}

/** Tab 关在窗口里（FocusManager.constrainTabbing）。 */
function trapTab(event: KeyboardEvent, modal: HTMLElement): void {
  const focusable = [
    ...modal.querySelectorAll<HTMLElement>(
      "a[href], button:not([disabled]), input:not([disabled]), textarea:not([disabled]), select:not([disabled])",
    ),
  ].filter((element) => !element.hidden && element.offsetParent !== null);
  const first = focusable[0];
  const last = focusable.at(-1);
  if (first === undefined || last === undefined) {
    return;
  }

  if (
    event.shiftKey &&
    (document.activeElement === first || !modal.contains(document.activeElement))
  ) {
    event.preventDefault();
    last.focus();
  } else if (!event.shiftKey && document.activeElement === last) {
    event.preventDefault();
    first.focus();
  }
}

// ───────── 列表的查找浮层（findPosts） ─────────

/** 查找浮层里的一条候选内容（/admin/_actions/media/find-posts 回的形状）。 */
interface Found {
  id: number;
  title: string;
  typeLabel: string;
  date: string;
  status: string;
}

function findBox(): HTMLElement | null {
  return document.querySelector<HTMLElement>("[data-np-media-find]");
}

/** 打开浮层：记下要附加哪几项（同 findPosts.open 写 #affected），再把候选取回来。 */
function openFind(ids: string): void {
  const box = findBox();
  if (box === null || ids.length === 0) {
    return;
  }

  const affected = document.querySelector<HTMLInputElement>("[data-np-media-affected]");
  if (affected !== null) {
    affected.value = ids;
  }

  box.hidden = false;
  document.documentElement.classList.add("np-modal-open");
  const input = document.getElementById("np-media-find-input");
  if (input instanceof HTMLInputElement) {
    input.focus();
  }

  void findSend();
}

/** 关掉浮层并清掉结果（findPosts.close）。 */
function closeFind(): void {
  const box = findBox();
  if (box === null) {
    return;
  }

  box.hidden = true;
  document.documentElement.classList.remove("np-modal-open");
  box.querySelector("[data-np-media-find-results] tbody")?.replaceChildren();
}

/** 按搜索框里的词取候选，结果表就地换掉（findPosts.send）。 */
async function findSend(): Promise<void> {
  const box = findBox();
  const results = box?.querySelector<HTMLElement>("[data-np-media-find-results]");
  if (box === null || results === null || results === undefined) {
    return;
  }

  const input = document.getElementById("np-media-find-input");
  const ps = input instanceof HTMLInputElement ? input.value.trim() : "";
  const spinner = box.querySelector<HTMLElement>("[data-np-media-find-spinner]");
  if (spinner !== null) {
    spinner.hidden = false;
  }

  try {
    const rows = await apiJson<Found[]>(
      `/admin/_actions/media/find-posts?ps=${encodeURIComponent(ps)}`,
    );
    results.replaceChildren(foundTable(rows));
  } catch (error) {
    results.replaceChildren(make("p", undefined, message(error)));
  } finally {
    if (spinner !== null) {
      spinner.hidden = true;
    }
  }
}

/** 候选表（和服务端画的一样）：每行一个挂在附加表单上的 radio。 */
function foundTable(rows: readonly Found[]): HTMLElement {
  const table = make("table", "np-table pg-media__find-table");
  const headRow = make("tr");
  const radioHead = make("th", "pg-media__found-radio");
  radioHead.setAttribute("scope", "col");
  radioHead.append(make("span", "np-sr", __("MediaControl.Select")));
  headRow.append(radioHead);
  for (const label of [
    __("Decorations.Title"),
    __("PatternsPanel.Type"),
    __("DateTimePicker.Date"),
    __("Rows.Status"),
  ]) {
    const cell = make("th", undefined, label);
    cell.setAttribute("scope", "col");
    headRow.append(cell);
  }

  const head = make("thead");
  head.append(headRow);
  const body = make("tbody");
  if (rows.length === 0) {
    const empty = make("tr");
    const cell = make("td", undefined, __("Medialibrary.NoEntriesFound"));
    cell.setAttribute("colspan", "5");
    empty.append(cell);
    body.append(empty);
  }

  for (const row of rows) {
    const id = `np-found-${String(row.id)}`;
    const radio = document.createElement("input");
    radio.type = "radio";
    radio.id = id;
    radio.name = "found_post_id";
    radio.value = String(row.id);
    radio.setAttribute("form", "np-media-attach");
    const radioCell = make("td", "pg-media__found-radio");
    radioCell.append(radio);
    const label = make("label", undefined, row.title);
    label.setAttribute("for", id);
    const titleCell = make("td");
    titleCell.append(label);
    const tr = make("tr");
    tr.dataset["npMediaFound"] = "";
    tr.append(
      radioCell,
      titleCell,
      make("td", undefined, row.typeLabel),
      make("td", undefined, row.date),
      make("td", undefined, row.status),
    );
    body.append(tr);
  }

  table.append(head, body);
  return table;
}

/** 浮层里有没有选中一条内容（#find-posts-submit 没选就不提交）。 */
function foundChecked(): boolean {
  return (
    document.querySelector("[data-np-media-find] input[name='found_post_id']:checked") !== null
  );
}

// ───────── 上传：网格上方的上传区、整屏蒙层、上传媒体页 ─────────

function toggleUploader(open?: boolean): void {
  const uploader = document.querySelector<HTMLElement>("[data-np-media-uploader]");
  const button = document.querySelector<HTMLElement>("[data-np-media-add]");
  if (uploader === null) {
    return;
  }

  const show = open ?? uploader.hidden;
  uploader.hidden = !show;
  button?.setAttribute("aria-expanded", show ? "true" : "false");
  if (!show) {
    button?.focus();
  }
}

/** 网格页：逐个上传，网格最前面是占位格（进度条），传完换成真的一格。 */
async function uploadToGrid(files: readonly File[]): Promise<void> {
  const tiles = tilesOf();
  if (tiles === null || files.length === 0) {
    return;
  }

  tiles.hidden = false;
  const none = document.querySelector<HTMLElement>("[data-np-media-none]");
  if (none !== null) {
    none.hidden = true;
  }

  const slots = files.map(() => {
    const slot = placeholder();
    const li = make("li");
    li.append(slot.tile);
    tiles.prepend(li);
    return { ...slot, li };
  });
  for (const [index, file] of files.entries()) {
    const slot = slots[index];
    if (slot === undefined) {
      continue;
    }

    try {
      const item = await upload(file, (ratio) => setProgress(slot.bar, slot.fill, null, ratio));
      slot.tile.replaceWith(gridTile(item));
      grid.total += 1;
    } catch (error) {
      slot.li.remove();
      uploadError(file.name, message(error));
    }
  }

  if (tiles.children.length === 0) {
    tiles.hidden = true;
    if (none !== null) {
      none.hidden = false;
    }
  }
}

/** 传完的一格（和服务端画的一样：链到 ?media={id}）。 */
function gridTile(item: Item): HTMLElement {
  const url = filterUrl();
  url.searchParams.set("media", String(item.id));
  const link = make("a", "np-media-tile");
  link.href = url.pathname + url.search;
  link.setAttribute("aria-label", displayName(item));
  link.dataset["npMediaId"] = String(item.id);
  const thumb = make("span", "np-media-tile__thumb");
  if (isImage(item.mimeType)) {
    const img = document.createElement("img");
    img.src = item.url;
    img.alt = "";
    img.loading = "lazy";
    img.draggable = false;
    thumb.append(img);
  } else {
    const box = make("span", "np-media-tile__icon");
    box.append(icon("media", 48));
    thumb.append(box);
  }

  const strip = make(
    "span",
    "np-media-tile__name",
    isImage(item.mimeType) ? displayName(item) : item.fileName,
  );
  strip.setAttribute("aria-hidden", "true");
  thumb.append(strip);
  const check = make("span", "np-media-tile__check");
  check.setAttribute("aria-hidden", "true");
  check.append(icon("check", 16));
  link.append(thumb, check);
  if (selecting) {
    link.setAttribute("role", "checkbox");
    link.setAttribute("aria-checked", "false");
  }

  return link;
}

/** 失败的上传列在网格上方（媒体网格的错误侧栏 .upload-errors），「忽略错误」一起清掉。 */
function uploadError(name: string, text: string): void {
  let box = document.querySelector<HTMLElement>("[data-np-media-errors]");
  if (box === null) {
    box = make("div", "np-banner np-banner--danger pg-media__errors");
    box.dataset["npMediaErrors"] = "";
    const list = make("ul", "pg-media__error-list");
    const dismiss = make("button", "np-btn np-btn--sm", __("Medialibrary.DismissError"));
    dismiss.setAttribute("type", "button");
    dismiss.addEventListener("click", () => {
      box?.remove();
      speak(__("Medialibrary.ErrorDismissed"));
    });
    box.append(list, dismiss);
    browserOf()?.before(box);
  }

  const item = make("li");
  item.append(make("strong", undefined, name), ` ${text}`);
  box.querySelector("ul")?.append(item);
  window.setTimeout(() => speak(text), 1500);
}

function uploadFormOf(target: EventTarget | null): HTMLFormElement | null {
  return closestFrom<HTMLFormElement>(target, "form[data-np-media-upload]");
}

/** 上传媒体页：每个文件一行（fileQueued → uploadProgress → uploadSuccess / wpFileError）。 */
async function uploadToPage(form: HTMLFormElement, files: readonly File[]): Promise<void> {
  const list = form.querySelector<HTMLElement>("[data-np-upload-list]");
  if (list === null || files.length === 0) {
    return;
  }

  list.hidden = false;
  const rows = files.map((file) => pageRow(list, file));
  for (const [index, file] of files.entries()) {
    const row = rows[index];
    if (row === undefined) {
      continue;
    }

    try {
      const item = await upload(
        file,
        (ratio) => setProgress(row.bar, row.fill, row.percent, ratio),
        () => {
          row.percent.textContent = __("Medialibrary.Processing");
        },
      );
      pageDone(row.element, item);
    } catch (error) {
      pageFailed(row.element, file.name, message(error));
    }
  }
}

function pageRow(
  list: HTMLElement,
  file: File,
): { element: HTMLElement; bar: HTMLElement; fill: HTMLElement; percent: HTMLElement } {
  const row = make("li", "np-upload-item");
  row.dataset["state"] = "uploading";
  const name = make("span", "np-upload-item__filename", file.name);
  const bar = make("div", "np-upload-item__progress");
  bar.setAttribute("role", "progressbar");
  bar.setAttribute("aria-valuemin", "0");
  bar.setAttribute("aria-valuemax", "100");
  bar.setAttribute("aria-valuenow", "0");
  bar.setAttribute("aria-label", sprintf(__("Medialibrary.UploadProgressFor"), file.name));
  const percent = make("span", "np-upload-item__percent", "0%");
  const fill = make("span", "np-upload-item__bar");
  fill.style.setProperty("width", "0%");
  bar.append(percent, fill);
  row.append(name, bar);
  list.append(row);
  return { element: row, bar, fill, percent };
}

function pageDone(row: HTMLElement, item: Item): void {
  row.dataset["state"] = "done";
  const thumb = make("span", "np-upload-item__icon");
  if (isImage(item.mimeType)) {
    const img = document.createElement("img");
    img.src = item.url;
    img.alt = "";
    thumb.append(img);
  } else {
    thumb.append(icon("media", 24));
  }

  const main = make("span", "np-upload-item__main");
  const edit = make("a", "np-upload-item__edit", __("Common.Edit"));
  edit.href = `/admin/media?media=${String(item.id)}`;
  const copy = make("span", "np-copy np-upload-item__copy");
  const button = make("button", "np-btn np-btn--xs", __("Medialibrary.CopyURLToClipboard"));
  button.setAttribute("type", "button");
  button.dataset["npCopy"] = item.url;
  button.dataset["npCopySpeak"] = __("Medialibrary.FileURLCopiedToClipboard");
  const success = make("span", "np-copy__success", __("PublishPanel.Copied"));
  success.hidden = true;
  success.setAttribute("aria-hidden", "true");
  copy.append(button, success);
  const tools = make("span", "np-upload-item__meta");
  tools.append(edit, copy);
  main.append(
    make("strong", "np-upload-item__name", displayName(item)),
    make("span", "np-upload-item__file", item.fileName),
    tools,
  );
  row.replaceChildren(thumb, main);
}

function pageFailed(row: HTMLElement, name: string, text: string): void {
  row.dataset["state"] = "failed";
  const dismiss = make("button", "np-upload-item__dismiss", __("Medialibrary.Dismiss"));
  dismiss.setAttribute("type", "button");
  dismiss.dataset["npUploadDismiss"] = "";
  const box = make("div", "np-upload-item__error");
  box.append(
    dismiss,
    make("strong", undefined, sprintf(__("Medialibrary.UploadFailedFor"), name)),
    make("br"),
    text,
  );
  row.replaceChildren(box);
}

// ───────── 事件 ─────────

function onClick(event: MouseEvent): void {
  if (event.defaultPrevented || event.button !== 0) {
    return;
  }

  const plain = !(event.metaKey || event.ctrlKey || event.shiftKey || event.altKey);
  const target = event.target;

  const dismiss = closestFrom(target, "[data-np-upload-dismiss]");
  const row = dismiss?.closest<HTMLElement>(".np-upload-item");
  if (row !== null && row !== undefined) {
    void fadeOut(row, DISMISS_MS).then(() => row.remove());
    return;
  }

  const add = closestFrom(target, "[data-np-media-add]");
  if (add !== null && plain && document.querySelector("[data-np-media-uploader]") !== null) {
    event.preventDefault();
    toggleUploader();
    return;
  }

  if (closestFrom(target, "[data-np-media-uploader-close]") !== null) {
    event.preventDefault();
    toggleUploader(false);
    return;
  }

  if (findBox() !== null) {
    if (
      closestFrom(target, "[data-np-media-find-close], .pg-media__find-overlay") !== null &&
      plain
    ) {
      event.preventDefault();
      closeFind();
      return;
    }

    const attach = closestFrom<HTMLElement>(target, "[data-np-media-attach]");
    if (attach !== null && plain) {
      event.preventDefault();
      openFind(attach.dataset["npMediaAttach"] ?? "");
      return;
    }

    if (closestFrom(target, "[data-np-media-find-search]") !== null) {
      event.preventDefault();
      void findSend();
      return;
    }

    // 点整行就选中那一行（.find-box-inside 上的 tr 点击）
    const found = closestFrom<HTMLElement>(target, "[data-np-media-found]");
    if (found !== null) {
      const radio = found.querySelector<HTMLInputElement>("input[name='found_post_id']");
      if (radio !== null) {
        radio.checked = true;
      }

      return;
    }

    if (closestFrom(target, "[data-np-media-find-submit]") !== null && !foundChecked()) {
      event.preventDefault();
      return;
    }

    // 批量「附加」：点「应用」时打开浮层，不提交（media.js 的 #doaction）
    if (closestFrom(target, "[data-np-bulk-apply]") !== null) {
      const bulk = document.getElementById("np-bulk-action");
      if (bulk instanceof HTMLSelectElement && bulk.value === "attach") {
        const ids = [
          ...document.querySelectorAll<HTMLInputElement>("input[name='ids']:checked"),
        ].map((box) => box.value);
        if (ids.length > 0) {
          event.preventDefault();
          openFind(ids.join(","));
        }

        return;
      }
    }
  }

  const modal = closestFrom(target, "[data-np-media-modal]");
  if (modal !== null) {
    const nav = closestFrom<HTMLElement>(target, "a[data-np-media-nav]");
    if (nav !== null && plain && tileFor(modal.dataset["npMediaId"] ?? "") !== null) {
      event.preventDefault();
      void step(nav.dataset["npMediaNav"] === "prev" ? "prev" : "next");
      return;
    }

    if (closestFrom(target, "[data-np-media-close], .pg-media__backdrop") !== null && plain) {
      event.preventDefault();
      closeDetail();
      return;
    }

    const artwork = closestFrom(
      target,
      "[data-np-media-artwork-pick], [data-np-media-artwork-remove]",
    );
    if (artwork !== null) {
      event.preventDefault();
      void updateArtwork(modal, artwork);
      return;
    }

    if (closestFrom(target, "[data-np-media-delete]") !== null) {
      event.preventDefault();
      void deleteCurrent();
    }

    return;
  }

  if (browserOf() === null) {
    return;
  }

  const bulk = closestFrom(target, "[data-np-media-bulk]");
  if (bulk !== null && plain) {
    event.preventDefault();
    setSelecting(!selecting);
    return;
  }

  if (closestFrom(target, "[data-np-media-delete-selected]") !== null) {
    event.preventDefault();
    void deleteSelected();
    return;
  }

  const tile = closestFrom<HTMLElement>(target, "[data-np-media-grid] [data-np-media-id]");
  if (tile !== null && (selecting ? !event.altKey : plain)) {
    event.preventDefault();
    if (selecting) {
      toggleTile(tile, event.shiftKey);
    } else {
      opener = tile.dataset["npMediaId"] ?? null;
      void openDetail(tile.dataset["npMediaId"] ?? "", true);
    }
  }
}

function onChange(event: Event): void {
  const target = event.target;
  if (target instanceof HTMLInputElement && target.type === "file") {
    const files = [...(target.files ?? [])];
    const form = uploadFormOf(target);
    if (form !== null) {
      target.value = "";
      void uploadToPage(form, files);
    } else if (target.matches("[data-np-media-files]")) {
      target.value = "";
      void uploadToGrid(files);
    }

    return;
  }

  const field = closestFrom<HTMLInputElement | HTMLTextAreaElement>(
    target,
    "[data-np-media-modal] [data-np-media-field]",
  );
  if (field !== null) {
    void autosave(field);
    return;
  }

  if (
    target instanceof HTMLSelectElement &&
    (target.id === "np-filter-mime" || target.id === "np-filter-date") &&
    browserOf() !== null
  ) {
    void requery();
  }
}

function onInput(event: Event): void {
  const target = event.target;
  if (
    !(target instanceof HTMLInputElement) ||
    target.id !== "np-filter-q" ||
    browserOf() === null
  ) {
    return;
  }

  window.clearTimeout(searchTimer);
  searchTimer = window.setTimeout(() => {
    const term = searchTerm();
    if (term !== lastSearch) {
      lastSearch = term;
      void requery();
    }
  }, SEARCH_DELAY);
}

function onSubmit(event: SubmitEvent): void {
  // 查找浮层的搜索（回车或「搜索」）：就地取候选，不整页提交
  if (
    event.target instanceof HTMLFormElement &&
    event.target.getAttribute("id") === "np-media-find-form" &&
    findBox() !== null
  ) {
    event.preventDefault();
    void findSend();
    return;
  }

  // 表单的 id 用 getAttribute 读：表单里有 name="id" 的控件时 form.id 拿到的是那个控件
  // 附件详情里的输入框回车：就地存这一项（WordPress 的字段不在表单里，回车不提交），不整页提交
  if (
    event.target instanceof HTMLFormElement &&
    event.target.getAttribute("id") === "np-media-update" &&
    document.querySelector("[data-np-media-modal]") !== null
  ) {
    event.preventDefault();
    const field = closestFrom<HTMLInputElement | HTMLTextAreaElement>(
      document.activeElement,
      "[data-np-media-modal] [data-np-media-field]",
    );
    if (field !== null) {
      void autosave(field);
    }

    return;
  }

  // 网格的筛选表单（回车）：就地搜，不整页提交
  if (
    event.target instanceof HTMLFormElement &&
    event.target.getAttribute("id") === "np-filters" &&
    browserOf() !== null
  ) {
    event.preventDefault();
    window.clearTimeout(searchTimer);
    lastSearch = searchTerm();
    void requery();
  }
}

function onKeyDown(event: KeyboardEvent): void {
  const find = findBox();
  if (find !== null && !find.hidden && !event.defaultPrevented) {
    if (event.key === "Escape") {
      event.preventDefault();
      closeFind();
    } else if (event.key === "Tab") {
      trapTab(event, find);
    }

    return;
  }

  const modal = document.querySelector<HTMLElement>("[data-np-media-modal]");
  if (
    modal !== null &&
    !event.defaultPrevented &&
    document.querySelector("dialog[open]") === null
  ) {
    const typing = closestFrom(event.target, "input, textarea, select, [contenteditable]") !== null;
    if (event.key === "Escape") {
      event.preventDefault();
      closeDetail();
    } else if (event.key === "Tab") {
      trapTab(event, modal);
    } else if (
      !typing &&
      event.altKey &&
      (event.key === "ArrowLeft" || event.key === "ArrowRight")
    ) {
      // 7.1：Alt + 方向键才切换（EditAttachments.keyEvent），免得和读屏的方向键冲突
      event.preventDefault();
      void step(event.key === "ArrowLeft" ? "prev" : "next");
    }

    return;
  }

  if (selecting && event.key === "Escape") {
    event.preventDefault();
    setSelecting(false);
    return;
  }

  const tile = closestFrom<HTMLElement>(event.target, "[data-np-media-grid] [data-np-media-id]");
  if (tile === null) {
    return;
  }

  if (event.key === " " || event.key === "Enter") {
    if (selecting && !event.altKey) {
      event.preventDefault();
      // Ctrl / ⌘ + 回车保留选中状态（Attachment.toggleSelectionHandler）。
      if (event.key === " " || !(event.ctrlKey || event.metaKey)) {
        toggleTile(tile, event.shiftKey);
      }
    } else if (
      event.key === " " && !(event.altKey || event.ctrlKey || event.metaKey || event.shiftKey)
    ) {
      event.preventDefault();
      tile.click();
    }

    return;
  }

  if (["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"].includes(event.key) && !event.altKey) {
    const tiles = [...(browserOf()?.querySelectorAll<HTMLElement>("[data-np-media-id]") ?? [])];
    event.preventDefault();
    tiles[neighbor(tiles, tiles.indexOf(tile), event.key)]?.focus();
  }
}

/** 文件拖进窗口：整屏蒙层淡入（网格页），或上传区描边变色（上传媒体页）。 */
function onDragOver(event: DragEvent): void {
  if (!hasFiles(event)) {
    return;
  }

  const form = uploadFormOf(event.target);
  if (form !== null) {
    event.preventDefault();
    form.querySelector("[data-np-dropzone]")?.classList.add("is-over");
    return;
  }

  const drop = document.querySelector<HTMLElement>("[data-np-media-drop]");
  if (drop !== null && document.querySelector("dialog[open]") === null) {
    event.preventDefault();
    window.clearTimeout(leaveTimer);
    showDrop(drop);
  }
}

function onDragLeave(event: DragEvent): void {
  const zone = closestFrom(event.target, "form[data-np-media-upload] [data-np-dropzone]");
  if (
    zone !== null &&
    (event.relatedTarget === null || !zone.contains(event.relatedTarget as Node))
  ) {
    zone.classList.remove("is-over");
  }

  const drop = document.querySelector<HTMLElement>("[data-np-media-drop]");
  if (drop !== null) {
    // 立即定时：拖过蒙层里的元素时不闪（wp-plupload.js 的 instant timer）
    window.clearTimeout(leaveTimer);
    leaveTimer = window.setTimeout(() => hideDrop(drop), 0);
  }
}

function onDrop(event: DragEvent): void {
  if (!hasFiles(event)) {
    return;
  }

  const files = [...(event.dataTransfer?.files ?? [])];
  const form = uploadFormOf(event.target);
  if (form !== null) {
    event.preventDefault();
    form.querySelector("[data-np-dropzone]")?.classList.remove("is-over");
    void uploadToPage(form, files);
    return;
  }

  const drop = document.querySelector<HTMLElement>("[data-np-media-drop]");
  if (drop !== null && document.querySelector("dialog[open]") === null) {
    event.preventDefault();
    hideDrop(drop);
    void uploadToGrid(files);
  }
}

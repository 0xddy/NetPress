// 媒体：选择器弹窗（照 WordPress 的媒体窗口）与媒体库页面的增强（照 upload.php / media-new.php）。
//
// 选择器：对外是 window.npui.pickMedia({ mime, multiple, title, button }) → Promise<MediaChoice[] | null>：取消、Esc、点遮罩给 null。
// 弹窗 DOM 由脚本按需建一次（<dialog class="np-scope np-picker">，showModal 打开）：四边留 30 的白窗口，
// 标题栏（缺省「选择或上传媒体」）+ 右上角关闭；「上传文件 / 媒体库」两个标签；媒体库是左边工具条（按类型筛选、搜索媒体，300ms 防抖）
// + 方形缩略图网格 + 分页（NpPagination 的结构），右边 267 宽的「附件详情」（缩略、文件信息、永久删除、替代文本 / 标题 / 说明，改了走 PATCH）；
// 底部工具条左边是已选数量，右边主按钮（缺省「选择」）。上传：拖进来或「选择文件」，切到媒体库、网格最前面出现带进度条的占位格，
// 传完换成真的一格并选中；失败弹 toast。关掉后焦点回到打开前的元素。
//
// 页面增强（媒体库页服务端已经能用，这里只让它更顺手）：
// - [data-np-media-upload]（上传媒体页的表单）：选了或拖进文件就逐个 POST /api/v1/media，下面列出进度与结果（「编辑」「复制网址至剪贴板」），不整页提交；
// - [data-np-media-modal]（附件详情窗口）：Esc 关、← → 上一个 / 下一个；字段改了自动保存（隐藏「保存更改」按钮），状态写在右上角。

import {
  ApiError,
  CSRF_HEADER,
  apiFetch,
  apiJson,
  csrfToken,
  problemText,
  readPaging,
} from "../api";
import { closestFrom, make } from "./util";
import { toast } from "./toast";

const PAGE_SIZE = 40;
const SEARCH_DELAY = 300;
const SKELETON_COUNT = 12;
const SVG_NS = "http://www.w3.org/2000/svg";

/** 这个文件要画的图标（与 NpIconPaths.g.cs 同源，改图标时一起改）。 */
const PATHS: Record<string, string> = {
  close: "M6 6l12 12M18 6L6 18",
  check: "M5 12.5l4.5 4.5L19 7.5",
  media:
    "M5.5 4h13a2.5 2.5 0 0 1 2.5 2.5v11a2.5 2.5 0 0 1 -2.5 2.5h-13a2.5 2.5 0 0 1 -2.5 -2.5v-11a2.5 2.5 0 0 1 2.5 -2.5zM7 9.5a1.5 1.5 0 1 0 3 0a1.5 1.5 0 1 0 -3 0M21 15l-4.9-4.9a1.5 1.5 0 0 0-2.1 0L6 20",
};

/** 调用方拿到的一项。 */
export interface MediaChoice {
  /** 媒体 ID。 */
  id: number;

  /** 原文件地址。 */
  url: string;

  /** 缩略图地址；派生尺寸还没做，图片就是原图，非图片没有。 */
  thumbUrl?: string | undefined;

  /** 宽（像素，图片才有）。 */
  width?: number | undefined;

  /** 高（像素，图片才有）。 */
  height?: number | undefined;

  /** 替代文本。 */
  alt: string;

  /** 标题。 */
  title: string;

  /** MIME 类型。 */
  mimeType: string;
}

/** 打开选择器的参数。 */
export interface PickOptions {
  /** 只给某类：MIME 前缀（如 `image/`）；给了就锁定类型筛选。 */
  mime?: string | undefined;

  /** 多选；缺省单选。 */
  multiple?: boolean | undefined;

  /** 窗口标题；缺省「选择或上传媒体」（WordPress 的说法，如「特色图片」由调用方给）。 */
  title?: string | undefined;

  /** 主按钮文字；缺省「选择」（如「设置特色图片」由调用方给）。 */
  button?: string | undefined;
}

/** 媒体库里的一项（从 MediaResponse 收窄）。 */
interface Item {
  id: number;
  url: string;
  title: string;
  alt: string;
  caption: string;
  fileName: string;
  mimeType: string;
  size: number;
  width: number | null;
  height: number | null;
  createdAt: string;
}

/** 弹窗里要反复用到的节点。 */
interface Parts {
  dialog: HTMLDialogElement;
  title: HTMLElement;
  tabLibrary: HTMLButtonElement;
  tabUpload: HTMLButtonElement;
  panelLibrary: HTMLElement;
  panelUpload: HTMLElement;
  kind: HTMLSelectElement;
  search: HTMLInputElement;
  grid: HTMLElement;
  pager: HTMLElement;
  side: HTMLElement;
  sideBody: HTMLElement;
  thumb: HTMLElement;
  facts: HTMLElement;
  altRow: HTMLElement;
  alt: HTMLTextAreaElement;
  name: HTMLInputElement;
  captionLabel: HTMLElement;
  caption: HTMLTextAreaElement;
  url: HTMLInputElement;
  copy: HTMLButtonElement;
  remove: HTMLButtonElement;
  count: HTMLElement;
  clear: HTMLButtonElement;
  confirm: HTMLButtonElement;
  file: HTMLInputElement;
}

const KINDS: readonly { readonly value: string; readonly label: string }[] = [
  { value: "", label: "所有多媒体项目" },
  { value: "image/", label: "图片" },
  { value: "audio/", label: "音频" },
  { value: "video/", label: "视频" },
  { value: "application/", label: "文档" },
];

let parts: Parts | null = null;
let resolver: ((value: MediaChoice[] | null) => void) | null = null;
let opener: HTMLElement | null = null;
let multiple = false;
let lockedMime: string | null = null;
let page = 1;
let totalPages = 0;
let total = 0;
let items: Item[] = [];
const selected = new Map<number, Item>();
let activeId: number | null = null;
let searchTimer = 0;
let loadSeq = 0;
let installed = false;

/** 装上选择器与页面增强（幂等）。增强导航换掉 body 时弹窗会跟着没了，这里丢掉缓存并结束等待中的调用。 */
export function init(): void {
  if (parts !== null && !parts.dialog.isConnected) {
    parts = null;
    finish(null);
  }

  if (!installed) {
    installed = true;
    document.addEventListener("change", onDocumentChange);
    document.addEventListener("dragover", onDragOver);
    document.addEventListener("dragleave", onDragLeave);
    document.addEventListener("drop", onDrop);
    document.addEventListener("keydown", onModalKeyDown);
  }

  enhanceModal();
}

/** 打开选择器；取消或 Esc 给 null，主按钮给选中项（单选时一项）。 */
export function pickMedia(options: PickOptions = {}): Promise<MediaChoice[] | null> {
  finish(null);
  const ui = parts ?? (parts = build());
  multiple = options.multiple === true;
  lockedMime = options.mime !== undefined && options.mime.length > 0 ? options.mime : null;
  opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
  selected.clear();
  activeId = null;
  items = [];
  page = 1;
  totalPages = 0;
  total = 0;
  ui.title.textContent = options.title ?? "选择或上传媒体";
  ui.confirm.textContent = options.button ?? "选择";
  ui.search.value = "";
  fillKinds(ui);
  showTab(true);
  renderSide(ui);
  renderFoot(ui);
  ui.dialog.showModal();
  void load();
  return new Promise((resolve) => {
    resolver = resolve;
  });
}

// ───────── 建 DOM ─────────

function build(): Parts {
  const dialog = document.createElement("dialog");
  dialog.className = "np-scope np-picker";
  dialog.setAttribute("aria-labelledby", "np-picker-title");

  const head = make("div", "np-picker__head");
  const title = make("h1", "np-picker__title");
  title.id = "np-picker-title";
  const close = document.createElement("button");
  close.type = "button";
  close.className = "np-picker__close";
  close.append(make("span", "np-sr", "关闭对话框"), icon("close", 24));
  head.append(title, close);

  const router = make("div", "np-picker__router");
  router.setAttribute("role", "tablist");
  router.setAttribute("aria-label", "操作");
  const tabUpload = tab("np-picker-tab-upload", "np-picker-panel-upload", "上传文件");
  const tabLibrary = tab("np-picker-tab-library", "np-picker-panel-library", "媒体库");
  router.append(tabUpload, tabLibrary);

  // 上传
  const panelUpload = make("div", "np-picker__panel np-picker__upload");
  panelUpload.id = "np-picker-panel-upload";
  panelUpload.setAttribute("role", "tabpanel");
  panelUpload.setAttribute("aria-labelledby", "np-picker-tab-upload");
  const zone = make("div", "np-dropzone np-dropzone--plain");
  const file = document.createElement("input");
  file.type = "file";
  file.multiple = true;
  file.id = "np-picker-file";
  file.className = "np-sr np-dropzone__input";
  const browse = make("label", "np-btn np-btn--lg", "选择文件");
  browse.htmlFor = "np-picker-file";
  zone.append(
    make("p", "np-dropzone__title", "拖文件至此可上传"),
    make("p", "np-dropzone__or", "或"),
    file,
    browse,
  );
  panelUpload.append(zone);

  // 媒体库：左边工具条 + 网格 + 分页，右边附件详情
  const kindField = make("div", "np-picker__filter");
  const kindLabel = make("label", undefined, "按类型筛选");
  kindLabel.htmlFor = "np-picker-kind";
  const kind = document.createElement("select");
  kind.className = "np-select";
  kind.id = "np-picker-kind";
  kindField.append(kindLabel, kind);
  const searchField = make("div", "np-picker__filter np-picker__search");
  const searchLabel = make("label", undefined, "搜索媒体");
  searchLabel.htmlFor = "np-picker-q";
  const search = document.createElement("input");
  search.className = "np-input";
  search.id = "np-picker-q";
  search.type = "search";
  searchField.append(searchLabel, search);
  const toolbar = make("div", "np-picker__toolbar");
  toolbar.append(kindField, searchField);

  const grid = make("div", "np-picker__grid");
  grid.setAttribute("tabindex", "-1");
  const pager = make("div", "np-pager np-picker__pager");
  const main = make("div", "np-picker__main");
  main.append(toolbar, grid, pager);

  const side = make("aside", "np-picker__side");
  side.setAttribute("aria-labelledby", "np-picker-details");
  const sideTitle = make("h2", "np-picker__side-title", "附件详情");
  sideTitle.id = "np-picker-details";
  const sideBody = make("div", "np-picker__details");
  const info = make("div", "np-picker__info");
  const thumb = make("div", "np-picker__thumb");
  const factsWrap = make("div", "np-picker__facts");
  const facts = make("div");
  const remove = document.createElement("button");
  remove.type = "button";
  remove.className = "np-picker__remove";
  remove.textContent = "永久删除";
  factsWrap.append(facts, remove);
  info.append(thumb, factsWrap);

  const altRow = make("div");
  const alt = document.createElement("textarea");
  alt.className = "np-textarea np-picker__alt";
  alt.id = "np-picker-alt";
  alt.setAttribute("aria-describedby", "np-picker-alt-desc");
  altRow.append(
    setting("替代文本", alt),
    make("p", "np-picker__desc", "描述此图片的用途。如此图片仅作装饰用，请留空。"),
  );
  altRow.lastElementChild?.setAttribute("id", "np-picker-alt-desc");
  const name = document.createElement("input");
  name.className = "np-input";
  name.id = "np-picker-name";
  const caption = document.createElement("textarea");
  caption.className = "np-textarea";
  caption.id = "np-picker-cap";
  const captionRow = setting("说明", caption);
  const captionLabel = captionRow.querySelector("label") ?? make("label");
  const url = document.createElement("input");
  url.className = "np-input";
  url.id = "np-picker-url";
  url.readOnly = true;
  const copy = document.createElement("button");
  copy.type = "button";
  copy.className = "np-btn np-btn--xs";
  copy.textContent = "复制网址至剪贴板";
  const copyRow = make("div", "np-picker__desc");
  copyRow.append(copy);
  const settings = make("div", "np-picker__settings");
  settings.append(altRow, setting("标题", name), captionRow, setting("文件 URL：", url), copyRow);
  sideBody.append(info, settings);
  side.append(sideTitle, sideBody);

  const panelLibrary = make("div", "np-picker__panel np-picker__browser");
  panelLibrary.id = "np-picker-panel-library";
  panelLibrary.setAttribute("role", "tabpanel");
  panelLibrary.setAttribute("aria-labelledby", "np-picker-tab-library");
  panelLibrary.append(main, side);

  const content = make("div", "np-picker__content");
  content.append(panelUpload, panelLibrary);

  const foot = make("div", "np-picker__foot");
  const selection = make("div", "np-picker__selection");
  const count = make("span");
  const clear = document.createElement("button");
  clear.type = "button";
  clear.className = "np-picker__clear";
  clear.textContent = "清除";
  selection.append(count, clear);
  const confirm = document.createElement("button");
  confirm.type = "button";
  confirm.className = "np-btn np-btn--primary";
  confirm.disabled = true;
  foot.append(selection, confirm);

  dialog.append(head, router, content, foot);
  document.body.append(dialog);

  const ui: Parts = {
    dialog,
    title,
    tabLibrary,
    tabUpload,
    panelLibrary,
    panelUpload,
    kind,
    search,
    grid,
    pager,
    side,
    sideBody,
    thumb,
    facts,
    altRow,
    alt,
    name,
    captionLabel,
    caption,
    url,
    copy,
    remove,
    count,
    clear,
    confirm,
    file,
  };

  wire(ui, close, zone);
  return ui;
}

/** 附件详情里的一行：右对齐的小号标签 + 控件。 */
function setting(label: string, control: HTMLElement): HTMLElement {
  const row = make("div", "np-picker__setting");
  const name = make("label", "np-picker__name", label);
  name.htmlFor = control.id;
  row.append(name, control);
  return row;
}

function wire(ui: Parts, close: HTMLButtonElement, zone: HTMLElement): void {
  close.addEventListener("click", () => finish(null));
  ui.confirm.addEventListener("click", () => finish([...selected.values()].map(toChoice)));
  ui.clear.addEventListener("click", () => {
    selected.clear();
    activeId = null;
    syncTiles(ui);
    renderSide(ui);
    renderFoot(ui);
  });
  // Esc：原生 dialog 的 cancel
  ui.dialog.addEventListener("cancel", (event) => {
    event.preventDefault();
    finish(null);
  });
  // 点遮罩（事件目标就是 dialog 本身）
  ui.dialog.addEventListener("click", (event) => {
    if (event.target === ui.dialog) {
      finish(null);
    }
  });

  ui.tabLibrary.addEventListener("click", () => showTab(true));
  ui.tabUpload.addEventListener("click", () => showTab(false));

  ui.kind.addEventListener("change", () => {
    page = 1;
    void load();
  });
  ui.search.addEventListener("input", () => {
    window.clearTimeout(searchTimer);
    searchTimer = window.setTimeout(() => {
      page = 1;
      void load();
    }, SEARCH_DELAY);
  });

  ui.pager.addEventListener("click", (event) => {
    const button = closestFrom<HTMLButtonElement>(event.target, "button[data-np-page]");
    const target = Number.parseInt(button?.dataset["npPage"] ?? "", 10);
    if (button !== null && !Number.isNaN(target) && target !== page) {
      page = target;
      void load();
    }
  });
  ui.pager.addEventListener("keydown", (event) => {
    const input = closestFrom<HTMLInputElement>(event.target, ".np-pager__current");
    if (input === null || event.key !== "Enter") {
      return;
    }

    event.preventDefault();
    const target = Number.parseInt(input.value, 10);
    if (!Number.isNaN(target)) {
      page = Math.min(Math.max(target, 1), Math.max(totalPages, 1));
      void load();
    }
  });

  ui.grid.addEventListener("click", (event) => {
    const button = closestFrom(event.target, ".np-media-tile:not(.is-uploading)");
    if (button !== null) {
      choose(button);
    }
  });
  ui.grid.addEventListener("keydown", onGridKeyDown);

  ui.alt.addEventListener("change", () => void saveMeta("alt", ui.alt.value));
  ui.name.addEventListener("change", () => void saveMeta("title", ui.name.value));
  ui.caption.addEventListener("change", () => void saveMeta("caption", ui.caption.value));
  ui.copy.addEventListener("click", () => void copyUrl(ui));
  ui.remove.addEventListener("click", () => void removeActive());

  ui.file.addEventListener("change", () => {
    const list = [...(ui.file.files ?? [])];
    ui.file.value = "";
    void send(list);
  });
  // 整个窗口都能接拖进来的文件（同 WordPress）
  ui.dialog.addEventListener("dragover", (event) => {
    if (hasFiles(event)) {
      event.preventDefault();
      zone.classList.add("is-over");
    }
  });
  ui.dialog.addEventListener("dragleave", (event) => {
    if (event.target === zone || event.relatedTarget === null) {
      zone.classList.remove("is-over");
    }
  });
  ui.dialog.addEventListener("drop", (event) => {
    if (!hasFiles(event)) {
      return;
    }

    event.preventDefault();
    event.stopPropagation();
    zone.classList.remove("is-over");
    void send([...(event.dataTransfer?.files ?? [])]);
  });
}

// ───────── 媒体库 ─────────

function fillKinds(ui: Parts): void {
  ui.kind.textContent = "";
  const entries =
    lockedMime === null
      ? KINDS
      : [{ value: lockedMime, label: KINDS.find((k) => k.value === lockedMime)?.label ?? kindName(lockedMime) }];
  for (const entry of entries) {
    const option = document.createElement("option");
    option.value = entry.value;
    option.textContent = entry.label;
    ui.kind.append(option);
  }

  ui.kind.value = lockedMime ?? "";
  ui.file.accept = lockedMime !== null ? `${lockedMime}*` : "";
}

async function load(): Promise<void> {
  const ui = parts;
  if (ui === null) {
    return;
  }

  const seq = ++loadSeq;
  renderLoading(ui);
  const query = new URLSearchParams();
  const search = ui.search.value.trim();
  if (search.length > 0) {
    query.set("search", search);
  }

  const mime = lockedMime ?? ui.kind.value;
  if (mime.length > 0) {
    query.set("mime", mime);
  }

  query.set("page", String(page));
  query.set("pageSize", String(PAGE_SIZE));

  try {
    const response = await apiFetch(`/api/v1/media?${query.toString()}`);
    if (!response.ok) {
      throw new ApiError(response.status, problemText(null, response.status));
    }

    const paging = readPaging(response);
    const payload: unknown = await response.json();
    if (seq !== loadSeq) {
      return;
    }

    items = readItems(payload);
    totalPages = paging.totalPages;
    total = paging.total;
    renderGrid(ui);
  } catch (error) {
    if (seq !== loadSeq) {
      return;
    }

    renderFailed(ui, message(error));
  }
}

function renderLoading(ui: Parts): void {
  ui.grid.textContent = "";
  ui.grid.setAttribute("aria-busy", "true");
  const grid = make("ul", "np-media-grid");
  for (let i = 0; i < SKELETON_COUNT; i++) {
    const cell = make("li");
    const tile = make("span", "np-media-tile is-uploading");
    tile.append(make("span", "np-media-tile__thumb np-skel"));
    cell.append(tile);
    grid.append(cell);
  }

  ui.grid.append(grid);
  ui.pager.hidden = true;
}

function renderFailed(ui: Parts, text: string): void {
  ui.grid.textContent = "";
  ui.grid.removeAttribute("aria-busy");
  const box = make("div", "np-picker__none");
  const retry = textButton("重试", "np-btn np-btn--sm");
  retry.addEventListener("click", () => void load());
  box.append(make("p", undefined, `没能加载媒体库：${text}`), retry);
  ui.grid.append(box);
  ui.pager.hidden = true;
}

function renderGrid(ui: Parts): void {
  ui.grid.textContent = "";
  ui.grid.removeAttribute("aria-busy");
  if (items.length === 0) {
    ui.grid.append(make("p", "np-picker__none", "未找到媒体项目。"));
  } else {
    const grid = make("ul", "np-media-grid");
    grid.setAttribute("role", "listbox");
    grid.setAttribute("aria-label", "媒体列表");
    grid.setAttribute("aria-multiselectable", multiple ? "true" : "false");
    for (const item of items) {
      grid.append(cell(tile(item)));
    }

    ui.grid.append(grid);
  }

  renderPager(ui);
}

/** 分页：与服务端 NpPagination 一样的结构（「N 项  « ‹ 第 [n] 页，共 m 页 › »」），按钮带 data-np-page。 */
function renderPager(ui: Parts): void {
  ui.pager.textContent = "";
  // 只有一页时不画（WordPress 的媒体窗口没有页码条）
  ui.pager.hidden = totalPages <= 1;
  ui.pager.classList.toggle("np-pager--one", totalPages <= 1);
  const pages = Math.max(totalPages, 1);
  const nav = make("span", "np-pager__nav");
  const input = document.createElement("input");
  input.className = "np-input np-pager__current";
  input.id = "np-picker-page";
  input.type = "text";
  input.inputMode = "numeric";
  input.size = 1;
  input.value = String(page);
  input.setAttribute("aria-describedby", "np-picker-page-of");
  const label = make("label", "np-sr", "当前页");
  label.htmlFor = input.id;
  const of = make("span", undefined, `页，共 ${String(pages)} 页`);
  of.id = "np-picker-page-of";
  const box = make("span", "np-pager__input");
  box.append(label, "第", input, of);
  nav.append(
    pageButton(1, "«", "首页", page > 1),
    pageButton(page - 1, "‹", "上一页", page > 1),
    box,
    pageButton(page + 1, "›", "下一页", page < pages),
    pageButton(pages, "»", "尾页", page < pages),
  );
  ui.pager.append(make("span", "np-pager__total", `${String(total)} 项`), nav);
}

function pageButton(target: number, glyph: string, label: string, enabled: boolean): HTMLElement {
  if (!enabled) {
    const span = make("span", "np-pager__btn", glyph);
    span.setAttribute("aria-hidden", "true");
    return span;
  }

  const button = document.createElement("button");
  button.type = "button";
  button.className = "np-pager__btn";
  button.dataset["npPage"] = String(target);
  button.append(make("span", "np-sr", label));
  const mark = make("span", undefined, glyph);
  mark.setAttribute("aria-hidden", "true");
  button.append(mark);
  return button;
}

function cell(content: HTMLElement): HTMLLIElement {
  const li = make("li");
  li.append(content);
  return li;
}

function tile(item: Item): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "np-media-tile";
  button.setAttribute("role", "option");
  button.setAttribute("aria-label", displayName(item));
  button.dataset["npPickerId"] = String(item.id);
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

  const strip = make("span", "np-media-tile__name", isImage(item.mimeType) ? displayName(item) : item.fileName);
  strip.setAttribute("aria-hidden", "true");
  thumb.append(strip);
  const check = make("span", "np-media-tile__check");
  check.setAttribute("aria-hidden", "true");
  check.append(icon("check", 16));
  button.append(thumb, check);
  stateOf(button);
  return button;
}

/** 上传中的占位格：缩略位置放一根进度条。 */
function placeholder(): { tile: HTMLElement; fill: HTMLElement; bar: HTMLElement } {
  const box = make("div", "np-media-tile is-uploading");
  const thumb = make("div", "np-media-tile__thumb");
  const bar = make("div", "np-progress np-media-tile__progress");
  bar.setAttribute("role", "progressbar");
  bar.setAttribute("aria-valuemin", "0");
  bar.setAttribute("aria-valuemax", "100");
  bar.setAttribute("aria-valuenow", "0");
  bar.setAttribute("aria-label", "上传进度");
  const fill = make("div", "np-progress__bar");
  fill.style.setProperty("width", "0%");
  bar.append(fill);
  thumb.append(bar);
  box.append(thumb);
  return { tile: box, fill, bar };
}

function stateOf(button: HTMLElement): void {
  const id = Number.parseInt(button.dataset["npPickerId"] ?? "", 10);
  const on = selected.has(id);
  button.setAttribute("aria-checked", on ? "true" : "false");
  button.setAttribute("aria-selected", on ? "true" : "false");
  if (on && id === activeId) {
    button.setAttribute("aria-current", "true");
  } else {
    button.removeAttribute("aria-current");
  }
}

function choose(button: HTMLElement): void {
  const ui = parts;
  const raw = button.dataset["npPickerId"];
  if (ui === null || raw === undefined) {
    return;
  }

  const id = Number.parseInt(raw, 10);
  const item = items.find((entry) => entry.id === id) ?? selected.get(id);
  if (item === undefined) {
    return;
  }

  if (selected.has(id) && (activeId === id || multiple)) {
    // 再点一次当前项（或多选里的已选项）取消选中（WordPress 点右上角的勾）
    selected.delete(id);
    activeId = multiple ? ([...selected.keys()].at(-1) ?? null) : null;
  } else {
    if (!multiple) {
      selected.clear();
    }

    selected.set(id, item);
    activeId = id;
  }

  syncTiles(ui);
  renderSide(ui);
  renderFoot(ui);
}

function syncTiles(ui: Parts): void {
  for (const button of ui.grid.querySelectorAll<HTMLElement>(".np-media-tile[data-np-picker-id]")) {
    stateOf(button);
  }
}

function onGridKeyDown(event: KeyboardEvent): void {
  const ui = parts;
  if (ui === null || !["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"].includes(event.key)) {
    return;
  }

  const tiles = [...ui.grid.querySelectorAll<HTMLElement>(".np-media-tile[data-np-picker-id]")];
  const current = closestFrom(event.target, ".np-media-tile");
  if (current === null || tiles.length === 0) {
    return;
  }

  event.preventDefault();
  // 上下按一行的列数跳
  const first = tiles[0]?.getBoundingClientRect().top ?? 0;
  const columns = Math.max(1, tiles.filter((t) => t.getBoundingClientRect().top === first).length);
  const step =
    event.key === "ArrowLeft" ? -1 : event.key === "ArrowRight" ? 1 : event.key === "ArrowUp" ? -columns : columns;
  const index = tiles.indexOf(current);
  const target = tiles[Math.min(Math.max(index + step, 0), tiles.length - 1)];
  target?.focus();
}

// ───────── 附件详情 ─────────

function active(): Item | null {
  if (activeId !== null) {
    return selected.get(activeId) ?? null;
  }

  return null;
}

function renderSide(ui: Parts): void {
  const item = active();
  ui.sideBody.hidden = item === null;
  ui.side.classList.toggle("is-empty", item === null);
  if (item === null) {
    return;
  }

  ui.thumb.textContent = "";
  if (isImage(item.mimeType)) {
    const img = document.createElement("img");
    img.src = item.url;
    img.alt = "";
    ui.thumb.append(img);
  } else {
    ui.thumb.append(icon("media", 48));
  }

  ui.facts.textContent = "";
  ui.facts.append(make("div", "np-picker__filename", item.fileName));
  if (item.createdAt.length > 0) {
    ui.facts.append(make("div", undefined, dateText(item.createdAt)));
  }

  ui.facts.append(make("div", undefined, sizeText(item.size)));
  if (item.width !== null && item.height !== null) {
    ui.facts.append(make("div", undefined, `${String(item.width)}×${String(item.height)} 像素`));
  }

  const image = isImage(item.mimeType);
  ui.altRow.hidden = !image;
  ui.alt.value = item.alt;
  ui.name.value = item.title;
  ui.captionLabel.textContent = image ? "图片说明" : "说明";
  ui.caption.value = item.caption;
  ui.url.value = item.url;
}

function renderFoot(ui: Parts): void {
  ui.count.textContent = multiple && selected.size > 0 ? `已选择 ${String(selected.size)} 项` : "";
  ui.clear.hidden = !multiple || selected.size === 0;
  ui.confirm.disabled = selected.size === 0;
}

async function saveMeta(field: "alt" | "title" | "caption", value: string): Promise<void> {
  const item = active();
  if (item === null) {
    return;
  }

  try {
    await apiJson<unknown>(`/api/v1/media/${String(item.id)}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ [field]: value }),
    });
  } catch (error) {
    toast({ tone: "error", text: message(error) });
    return;
  }

  item[field] = value;
  if (field === "title" && parts !== null) {
    const strip = parts.grid.querySelector(`[data-np-picker-id="${String(item.id)}"] .np-media-tile__name`);
    if (strip !== null && isImage(item.mimeType)) {
      strip.textContent = displayName(item);
    }
  }
}

async function copyUrl(ui: Parts): Promise<void> {
  try {
    await navigator.clipboard.writeText(ui.url.value);
    toast({ tone: "success", text: "已复制。" });
  } catch {
    ui.url.select();
  }
}

async function removeActive(): Promise<void> {
  const item = active();
  if (item === null || !window.confirm("永久删除后不能恢复。")) {
    return;
  }

  try {
    const response = await apiFetch(`/api/v1/media/${String(item.id)}`, { method: "DELETE" });
    if (!response.ok) {
      throw new ApiError(response.status, problemText(null, response.status));
    }
  } catch (error) {
    toast({ tone: "error", text: message(error) });
    return;
  }

  selected.delete(item.id);
  activeId = null;
  void load();
  if (parts !== null) {
    renderSide(parts);
    renderFoot(parts);
  }
}

// ───────── 上传 ─────────

async function send(files: readonly File[]): Promise<void> {
  const ui = parts;
  if (ui === null || files.length === 0) {
    return;
  }

  showTab(true);
  let list = ui.grid.querySelector<HTMLElement>(".np-media-grid");
  if (list === null) {
    ui.grid.textContent = "";
    list = make("ul", "np-media-grid");
    ui.grid.append(list);
  }

  const slots = files.map(() => {
    const slot = placeholder();
    list.prepend(cell(slot.tile));
    return slot;
  });
  for (const [index, file] of files.entries()) {
    const slot = slots[index];
    if (slot === undefined) {
      continue;
    }

    try {
      const item = await upload(file, (ratio) => setProgress(slot.bar, slot.fill, null, ratio));
      if (!multiple) {
        selected.clear();
      }

      selected.set(item.id, item);
      activeId = item.id;
      items.unshift(item);
      total += 1;
      slot.tile.replaceWith(tile(item));
    } catch (error) {
      slot.tile.parentElement?.remove();
      toast({ tone: "error", text: `“${file.name}”上传失败：${message(error)}` });
    }
  }

  if (parts !== null) {
    syncTiles(parts);
    renderSide(parts);
    renderFoot(parts);
  }
}

function upload(file: File, onProgress: (ratio: number) => void): Promise<Item> {
  return new Promise<Item>((resolve, reject) => {
    const token = csrfToken();
    if (token === null) {
      reject(new ApiError(0, "页面缺少防伪令牌，刷新后再试"));
      return;
    }

    const form = new FormData();
    form.append("file", file);
    const request = new XMLHttpRequest();
    request.open("POST", "/api/v1/media");
    request.setRequestHeader("Accept", "application/json");
    request.setRequestHeader(CSRF_HEADER, token);
    request.upload.addEventListener("progress", (event) => {
      if (event.lengthComputable && event.total > 0) {
        onProgress(event.loaded / event.total);
      }
    });
    request.addEventListener("load", () => {
      let payload: unknown = null;
      try {
        payload = JSON.parse(request.responseText);
      } catch {
        // 不是 JSON：按状态码给话
      }

      if (request.status >= 200 && request.status < 300) {
        const item = toItem(payload);
        if (item === null) {
          reject(new ApiError(request.status, "上传成功，但响应读不出媒体 ID"));
          return;
        }

        resolve(item);
        return;
      }

      reject(new ApiError(request.status, problemText(payload, request.status)));
    });
    request.addEventListener("error", () => reject(new ApiError(0, "网络不通，稍后再试")));
    request.addEventListener("abort", () => reject(new ApiError(0, "上传已取消")));
    request.send(form);
  });
}

function setProgress(bar: HTMLElement, fill: HTMLElement, text: HTMLElement | null, ratio: number): void {
  const percent = Math.round(Math.min(Math.max(ratio, 0), 1) * 100);
  // 走 CSSOM 改宽度（不是行内 style 属性，CSP 的 style-src 不拦）
  fill.style.setProperty("width", `${String(percent)}%`);
  bar.setAttribute("aria-valuenow", String(percent));
  if (text !== null) {
    text.textContent = `${String(percent)}%`;
  }
}

// ───────── 媒体库页：上传媒体（media-new.php） ─────────

function uploadFormOf(target: EventTarget | null): HTMLFormElement | null {
  return closestFrom<HTMLFormElement>(target, "form[data-np-media-upload]");
}

function onDocumentChange(event: Event): void {
  const target = event.target;
  if (target instanceof HTMLInputElement && target.type === "file") {
    const form = uploadFormOf(target);
    if (form !== null) {
      const files = [...(target.files ?? [])];
      target.value = "";
      void sendPage(form, files);
    }

    return;
  }

  const field = closestFrom<HTMLInputElement | HTMLTextAreaElement>(target, "[data-np-media-modal] [data-np-media-field]");
  if (field !== null) {
    void autosave(field);
  }
}

function hasFiles(event: DragEvent): boolean {
  return event.dataTransfer?.types.includes("Files") === true;
}

function onDragOver(event: DragEvent): void {
  const form = uploadFormOf(event.target);
  if (form === null || !hasFiles(event)) {
    return;
  }

  event.preventDefault();
  form.querySelector("[data-np-dropzone]")?.classList.add("is-over");
}

function onDragLeave(event: DragEvent): void {
  const zone = closestFrom(event.target, "form[data-np-media-upload] [data-np-dropzone]");
  if (zone !== null && (event.relatedTarget === null || !zone.contains(event.relatedTarget as Node))) {
    zone.classList.remove("is-over");
  }
}

function onDrop(event: DragEvent): void {
  const form = uploadFormOf(event.target);
  if (form === null || !hasFiles(event)) {
    return;
  }

  event.preventDefault();
  form.querySelector("[data-np-dropzone]")?.classList.remove("is-over");
  void sendPage(form, [...(event.dataTransfer?.files ?? [])]);
}

async function sendPage(form: HTMLFormElement, files: readonly File[]): Promise<void> {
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
      const item = await upload(file, (ratio) => setProgress(row.bar, row.fill, row.percent, ratio));
      pageDone(row.element, item);
    } catch (error) {
      row.element.dataset["state"] = "failed";
      const meta = row.element.querySelector(".np-upload-item__meta");
      if (meta !== null) {
        meta.textContent = `“${file.name}”上传失败：${message(error)}`;
      }
    }
  }
}

function pageRow(
  list: HTMLElement,
  file: File,
): { element: HTMLElement; bar: HTMLElement; fill: HTMLElement; percent: HTMLElement } {
  const row = make("li", "np-upload-item");
  row.dataset["state"] = "uploading";
  const box = make("span", "np-upload-item__icon");
  box.append(icon("media", 24));
  const main = make("span", "np-upload-item__main");
  const meta = make("span", "np-upload-item__meta");
  const bar = make("div", "np-progress");
  const fill = make("div", "np-progress__bar");
  fill.style.setProperty("width", "0%");
  bar.append(fill);
  bar.setAttribute("role", "progressbar");
  bar.setAttribute("aria-valuemin", "0");
  bar.setAttribute("aria-valuemax", "100");
  bar.setAttribute("aria-valuenow", "0");
  bar.setAttribute("aria-label", `${file.name} 的上传进度`);
  const percent = make("span", undefined, "0%");
  meta.append(bar, percent);
  main.append(make("strong", "np-upload-item__name", file.name), meta);
  row.append(box, main);
  list.append(row);
  return { element: row, bar, fill, percent };
}

function pageDone(row: HTMLElement, item: Item): void {
  row.dataset["state"] = "done";
  const box = row.querySelector(".np-upload-item__icon");
  if (box !== null && isImage(item.mimeType)) {
    const img = document.createElement("img");
    img.src = item.url;
    img.alt = "";
    box.replaceChildren(img);
  }

  const main = row.querySelector(".np-upload-item__main");
  if (main === null) {
    return;
  }

  const edit = make("a", undefined, "编辑");
  edit.href = `/admin/media?media=${String(item.id)}`;
  const copy = textButton("复制网址至剪贴板", "np-btn np-btn--xs");
  copy.dataset["npCopy"] = item.url;
  const meta = make("span", "np-upload-item__meta");
  meta.append(edit, copy);
  main.replaceChildren(
    make("strong", "np-upload-item__name", displayName(item)),
    make("span", "np-upload-item__file", item.fileName),
    meta,
  );
}

// ───────── 媒体库页：附件详情窗口 ─────────

function enhanceModal(): void {
  const modal = document.querySelector<HTMLElement>("[data-np-media-modal]");
  if (modal === null) {
    return;
  }

  // 有脚本时字段改了就存，「保存更改」按钮用不着
  for (const button of modal.querySelectorAll<HTMLElement>("[data-np-media-save]")) {
    button.hidden = true;
  }

  if (document.activeElement === document.body || document.activeElement === null) {
    modal.querySelector<HTMLElement>("[data-np-media-close]")?.focus();
  }
}

function onModalKeyDown(event: KeyboardEvent): void {
  const modal = document.querySelector<HTMLElement>("[data-np-media-modal]");
  if (modal === null || event.defaultPrevented || document.querySelector("dialog[open]") !== null) {
    return;
  }

  const typing = closestFrom(event.target, "input, textarea, select, [contenteditable]") !== null;
  let link: HTMLElement | null = null;
  if (event.key === "Escape") {
    link = modal.querySelector("[data-np-media-close]");
  } else if (!typing && event.key === "ArrowLeft") {
    link = modal.querySelector("[data-np-media-nav='prev']");
  } else if (!typing && event.key === "ArrowRight") {
    link = modal.querySelector("[data-np-media-nav='next']");
  }

  if (link !== null) {
    event.preventDefault();
    link.click();
  }
}

async function autosave(field: HTMLInputElement | HTMLTextAreaElement): Promise<void> {
  const modal = field.closest<HTMLElement>("[data-np-media-modal]");
  const id = modal?.dataset["npMediaId"];
  const name = field.dataset["npMediaField"];
  if (modal === null || id === undefined || name === undefined) {
    return;
  }

  const status = modal.querySelector<HTMLElement>("[data-np-media-status]");
  if (status !== null) {
    status.textContent = "正在保存…";
  }

  try {
    await apiJson<unknown>(`/api/v1/media/${id}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ [name]: field.value }),
    });
    if (status !== null) {
      status.textContent = "已保存。";
    }
  } catch (error) {
    if (status !== null) {
      status.textContent = "";
    }

    toast({ tone: "error", text: message(error) });
  }
}

// ───────── 开关与收尾 ─────────

function showTab(library: boolean): void {
  const ui = parts;
  if (ui === null) {
    return;
  }

  ui.tabLibrary.setAttribute("aria-selected", library ? "true" : "false");
  ui.tabUpload.setAttribute("aria-selected", library ? "false" : "true");
  ui.tabLibrary.tabIndex = library ? 0 : -1;
  ui.tabUpload.tabIndex = library ? -1 : 0;
  ui.panelLibrary.hidden = !library;
  ui.panelUpload.hidden = library;
}

function finish(value: MediaChoice[] | null): void {
  const resolve = resolver;
  resolver = null;
  window.clearTimeout(searchTimer);
  if (parts !== null && parts.dialog.open) {
    parts.dialog.close();
  }

  const back = opener;
  opener = null;
  if (resolve !== null) {
    resolve(value);
  }

  if (back !== null && back.isConnected) {
    back.focus();
  }
}

// ───────── 小工具 ─────────

function toChoice(item: Item): MediaChoice {
  return {
    id: item.id,
    url: item.url,
    thumbUrl: isImage(item.mimeType) ? item.url : undefined,
    width: item.width ?? undefined,
    height: item.height ?? undefined,
    alt: item.alt,
    title: displayName(item),
    mimeType: item.mimeType,
  };
}

function displayName(item: Item): string {
  return item.title.length > 0 ? item.title : item.fileName;
}

function readItems(payload: unknown): Item[] {
  const raw = (payload as { items?: unknown } | null)?.items;
  if (!Array.isArray(raw)) {
    return [];
  }

  const found: Item[] = [];
  for (const entry of raw) {
    const item = toItem(entry);
    if (item !== null) {
      found.push(item);
    }
  }

  return found;
}

function toItem(entry: unknown): Item | null {
  if (typeof entry !== "object" || entry === null) {
    return null;
  }

  const record = entry as Record<string, unknown>;
  const id = record["id"];
  const url = record["url"];
  if (typeof id !== "number" || typeof url !== "string") {
    return null;
  }

  return {
    id,
    url,
    title: text(record["title"]),
    alt: text(record["alt"]),
    caption: text(record["caption"]),
    fileName: text(record["fileName"]),
    mimeType: text(record["mimeType"]),
    size: typeof record["size"] === "number" ? record["size"] : 0,
    width: typeof record["width"] === "number" ? record["width"] : null,
    height: typeof record["height"] === "number" ? record["height"] : null,
    createdAt: text(record["createdAt"]),
  };
}

function text(value: unknown): string {
  return typeof value === "string" ? value : "";
}

function isImage(mimeType: string): boolean {
  return mimeType.startsWith("image/");
}

function kindName(mimeType: string): string {
  if (mimeType.startsWith("image/")) {
    return "图片";
  }

  if (mimeType.startsWith("video/")) {
    return "视频";
  }

  if (mimeType.startsWith("audio/")) {
    return "音频";
  }

  return "文档";
}

/** 「2026年10月25日」（WordPress 中文的日期写法，按浏览器时区）。 */
function dateText(iso: string): string {
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) {
    return "";
  }

  return `${String(date.getFullYear())}年${String(date.getMonth() + 1)}月${String(date.getDate())}日`;
}

function sizeText(size: number): string {
  if (size >= 1024 * 1024) {
    return `${(size / (1024 * 1024)).toFixed(1)} MB`;
  }

  if (size >= 1024) {
    return `${String(Math.round(size / 1024))} KB`;
  }

  return `${String(size)} B`;
}

function message(error: unknown): string {
  return error instanceof Error && error.message.length > 0 ? error.message : "请求失败";
}

function tab(id: string, panelId: string, label: string): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "np-picker__tab";
  button.id = id;
  button.textContent = label;
  button.setAttribute("role", "tab");
  button.setAttribute("aria-controls", panelId);
  button.setAttribute("aria-selected", "false");
  return button;
}

function textButton(label: string, className: string): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.className = className;
  button.textContent = label;
  return button;
}

/** 画一个图标（装饰性，aria-hidden）。 */
function icon(name: string, size: number): SVGSVGElement {
  const svg = document.createElementNS(SVG_NS, "svg");
  svg.setAttribute("data-icon", name);
  svg.setAttribute("width", String(size));
  svg.setAttribute("height", String(size));
  svg.setAttribute("viewBox", "0 0 24 24");
  svg.setAttribute("aria-hidden", "true");
  svg.setAttribute("focusable", "false");
  const path = document.createElementNS(SVG_NS, "path");
  path.setAttribute("d", PATHS[name] ?? "");
  svg.appendChild(path);
  return svg;
}

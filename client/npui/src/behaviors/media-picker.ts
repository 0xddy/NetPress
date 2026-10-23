// 媒体选择器弹窗（规范 P11）。
// 对外是 window.npui.pickMedia({ mime, multiple }) → Promise<MediaChoice[] | null>：取消或 Esc 给 null。
// 弹窗 DOM 由脚本按需建一次（<dialog class="np-dialog np-dialog--xl np-picker">，showModal 打开），
// 左右两栏：左边媒体库（搜索 300ms 防抖、类型筛选、网格、分页、骨架 / 空态 / 失败重试），右边选中项的替代文本与说明（改了走 PATCH）。
// 「上传」标签页逐个 POST /api/v1/media，每个文件显示进度 / 成功 / 失败原因，成功的自动加入选中。
// 关掉后焦点回到打开前的元素。

import {
  ApiError,
  CSRF_HEADER,
  apiFetch,
  apiJson,
  csrfToken,
  problemText,
  readPaging,
} from "../api";
import { make } from "./util";
import { toast } from "./toast";

const PAGE_SIZE = 24;
const SEARCH_DELAY = 300;
const SKELETON_COUNT = 12;
const SVG_NS = "http://www.w3.org/2000/svg";

/** 这个文件要画的图标（与 NpIconPaths.g.cs 同源，改图标时一起改）。 */
const PATHS: Record<string, string> = {
  close: "M6 6l12 12M18 6L6 18",
  check: "M5 12.5l4.5 4.5L19 7.5",
  search: "M4 11a7 7 0 1 0 14 0a7 7 0 1 0 -14 0M20.5 20.5L16 16",
  media:
    "M5.5 4h13a2.5 2.5 0 0 1 2.5 2.5v11a2.5 2.5 0 0 1 -2.5 2.5h-13a2.5 2.5 0 0 1 -2.5 -2.5v-11a2.5 2.5 0 0 1 2.5 -2.5zM7 9.5a1.5 1.5 0 1 0 3 0a1.5 1.5 0 1 0 -3 0M21 15l-4.9-4.9a1.5 1.5 0 0 0-2.1 0L6 20",
  upload: "M12 15V4M7.5 8.5L12 4l4.5 4.5M4 15v3a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-3",
  lock: "M7.5 10.5h9a2.5 2.5 0 0 1 2.5 2.5v5a2.5 2.5 0 0 1 -2.5 2.5h-9a2.5 2.5 0 0 1 -2.5 -2.5v-5a2.5 2.5 0 0 1 2.5 -2.5zM8 10.5V8a4 4 0 0 1 8 0v2.5M12 14.5v2",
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
}

/** 弹窗里要反复用到的节点。 */
interface Parts {
  dialog: HTMLDialogElement;
  tabLibrary: HTMLButtonElement;
  tabUpload: HTMLButtonElement;
  panelLibrary: HTMLElement;
  panelUpload: HTMLElement;
  kind: HTMLSelectElement;
  kindLock: HTMLElement;
  search: HTMLInputElement;
  grid: HTMLElement;
  pageInfo: HTMLElement;
  prev: HTMLButtonElement;
  next: HTMLButtonElement;
  side: HTMLElement;
  sideEmpty: HTMLElement;
  sideBody: HTMLElement;
  preview: HTMLElement;
  facts: HTMLElement;
  alt: HTMLInputElement;
  caption: HTMLTextAreaElement;
  count: HTMLElement;
  confirm: HTMLButtonElement;
  file: HTMLInputElement;
  queue: HTMLElement;
}

const KINDS: readonly { readonly value: string; readonly label: string }[] = [
  { value: "", label: "全部类型" },
  { value: "image/", label: "图片" },
  { value: "video/", label: "视频" },
  { value: "audio/", label: "音频" },
  { value: "application/", label: "文档" },
];

let parts: Parts | null = null;
let resolver: ((value: MediaChoice[] | null) => void) | null = null;
let opener: HTMLElement | null = null;
let multiple = false;
let lockedMime: string | null = null;
let page = 1;
let totalPages = 0;
let items: Item[] = [];
const selected = new Map<number, Item>();
let activeId: number | null = null;
let searchTimer = 0;
let loadSeq = 0;

/** 装上选择器（幂等）。增强导航换掉 body 时弹窗会跟着没了，这里丢掉缓存并结束等待中的调用。 */
export function init(): void {
  if (parts !== null && !parts.dialog.isConnected) {
    parts = null;
    finish(null);
  }
}

/** 打开选择器；取消或 Esc 给 null，「使用所选」给选中项（单选时一项）。 */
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
  ui.search.value = "";
  ui.queue.textContent = "";
  showTab(true);
  applyLock(ui);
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
  dialog.className = "np-scope np-dialog np-dialog--xl np-picker";
  dialog.setAttribute("aria-labelledby", "np-picker-title");

  const head = make("div", "np-dialog__head");
  const titles = make("div", "np-dialog__titles");
  const title = make("h2", "np-dialog__title", "选择媒体");
  title.id = "np-picker-title";
  titles.append(title);
  const close = iconButton("close", "关闭");
  head.append(titles, close);

  const tabs = make("div", "np-tabs np-tabs--card np-picker__tabs");
  tabs.setAttribute("role", "tablist");
  tabs.setAttribute("aria-label", "来源");
  const tabLibrary = tab("np-picker-tab-library", "np-picker-panel-library", "媒体库", null);
  const tabUpload = tab("np-picker-tab-upload", "np-picker-panel-upload", "上传文件", "upload");
  tabs.append(tabLibrary, tabUpload);

  // 左：媒体库
  const toolbar = make("div", "np-toolbar");
  const kindLock = make("span", "np-chip np-chip--static");
  kindLock.append(icon("lock", 14), make("span", "np-chip__key", "类型"), make("span"));
  const kindLabel = make("label", "np-sr", "类型");
  kindLabel.htmlFor = "np-picker-kind";
  const kind = document.createElement("select");
  kind.className = "np-select np-select--auto";
  kind.id = "np-picker-kind";
  for (const entry of KINDS) {
    const option = document.createElement("option");
    option.value = entry.value;
    option.textContent = entry.label;
    kind.append(option);
  }

  const end = make("div", "np-toolbar__end");
  const wrap = make("div", "np-input-wrap np-input-wrap--icon np-toolbar__search");
  const wrapIcon = make("span", "np-input-wrap__icon");
  wrapIcon.append(icon("search", 16));
  const searchLabel = make("label", "np-sr", "搜索媒体");
  searchLabel.htmlFor = "np-picker-q";
  const search = document.createElement("input");
  search.className = "np-input";
  search.id = "np-picker-q";
  search.type = "search";
  search.placeholder = "搜索标题、文件名";
  wrap.append(wrapIcon, searchLabel, search);
  end.append(wrap);
  toolbar.append(kindLock, kindLabel, kind, end);

  const grid = make("div", "np-picker__grid");
  const pager = make("div", "np-pager");
  const pageInfo = make("span");
  const nav = make("div", "np-pager__nav");
  const prev = textButton("上一页", "np-btn np-btn--sm");
  const next = textButton("下一页", "np-btn np-btn--sm");
  nav.append(prev, next);
  pager.append(pageInfo, nav);

  const main = make("div", "np-picker__main");
  main.append(toolbar, grid, pager);

  // 右：选中项
  const side = make("aside", "np-picker__side");
  side.setAttribute("aria-labelledby", "np-picker-sel");
  const sideTitle = make("h3", "np-h4", "已选");
  sideTitle.id = "np-picker-sel";
  const sideEmpty = make("span", "np-help", "先在左边选一项。");
  const sideBody = make("div", "np-stack");
  const preview = make("div", "np-picker__preview");
  const facts = make("dl", "np-dl");
  const altField = make("div", "np-field");
  const altLabel = make("label", "np-label", "替代文本");
  altLabel.htmlFor = "np-picker-alt";
  const alt = document.createElement("input");
  alt.className = "np-input";
  alt.id = "np-picker-alt";
  altField.append(altLabel, alt, make("span", "np-help", "描述画面内容；装饰图可留空。"));
  const capField = make("div", "np-field");
  const capLabel = make("label", "np-label", "说明");
  capLabel.htmlFor = "np-picker-cap";
  const caption = document.createElement("textarea");
  caption.className = "np-textarea";
  caption.id = "np-picker-cap";
  caption.rows = 2;
  capField.append(capLabel, caption);
  sideBody.append(
    preview,
    facts,
    altField,
    capField,
    make("span", "np-help", "改动会同步到媒体库。"),
  );
  side.append(sideTitle, sideEmpty, sideBody);

  const panelLibrary = make("div", "np-dialog__body np-dialog__body--flush");
  panelLibrary.id = "np-picker-panel-library";
  panelLibrary.setAttribute("role", "tabpanel");
  panelLibrary.setAttribute("aria-labelledby", "np-picker-tab-library");
  const split = make("div", "np-picker__split");
  split.append(main, side);
  panelLibrary.append(split);

  // 上传
  const panelUpload = make("div", "np-dialog__body np-dialog__body--flush np-picker__upload");
  panelUpload.id = "np-picker-panel-upload";
  panelUpload.setAttribute("role", "tabpanel");
  panelUpload.setAttribute("aria-labelledby", "np-picker-tab-upload");
  panelUpload.hidden = true;
  const zone = make("div", "np-dropzone");
  const zoneText = make("div", "np-dropzone__text");
  zoneText.append(
    make("span", "np-dropzone__title", "把文件拖到这里"),
    make("span", "np-dropzone__hint", "一次可以选多个；大小上限由服务器设置。"),
  );
  const browse = textButton("选择文件", "np-btn");
  const file = document.createElement("input");
  file.type = "file";
  file.multiple = true;
  file.className = "np-sr";
  zone.append(zoneText, browse, file);
  const queue = make("ul", "np-upload-list");
  panelUpload.append(zone, queue);

  const foot = make("div", "np-dialog__foot");
  const count = make("span", "np-dialog__foot-start");
  const cancel = textButton("取消", "np-btn");
  const confirm = textButton("使用所选", "np-btn np-btn--primary");
  confirm.disabled = true;
  foot.append(count, cancel, confirm);

  dialog.append(head, tabs, panelLibrary, panelUpload, foot);
  document.body.append(dialog);

  const ui: Parts = {
    dialog,
    tabLibrary,
    tabUpload,
    panelLibrary,
    panelUpload,
    kind,
    kindLock,
    search,
    grid,
    pageInfo,
    prev,
    next,
    side,
    sideEmpty,
    sideBody,
    preview,
    facts,
    alt,
    caption,
    count,
    confirm,
    file,
    queue,
  };

  wire(ui, { close, cancel, browse, zone });
  return ui;
}

function wire(
  ui: Parts,
  extra: {
    close: HTMLButtonElement;
    cancel: HTMLButtonElement;
    browse: HTMLButtonElement;
    zone: HTMLElement;
  },
): void {
  extra.close.addEventListener("click", () => finish(null));
  extra.cancel.addEventListener("click", () => finish(null));
  ui.confirm.addEventListener("click", () => finish([...selected.values()].map(toChoice)));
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

  ui.prev.addEventListener("click", () => {
    if (page > 1) {
      page -= 1;
      void load();
    }
  });
  ui.next.addEventListener("click", () => {
    if (page < totalPages) {
      page += 1;
      void load();
    }
  });

  ui.grid.addEventListener("click", (event) => {
    const button =
      event.target instanceof Element ? event.target.closest<HTMLElement>(".np-media-tile") : null;
    if (button !== null) {
      choose(button);
    }
  });
  ui.grid.addEventListener("keydown", onGridKeyDown);

  ui.alt.addEventListener("change", () => void saveMeta("alt", ui.alt.value));
  ui.caption.addEventListener("change", () => void saveMeta("caption", ui.caption.value));

  extra.browse.addEventListener("click", () => ui.file.click());
  ui.file.addEventListener("change", () => {
    const list = [...(ui.file.files ?? [])];
    ui.file.value = "";
    void send(list);
  });
  extra.zone.addEventListener("dragover", (event) => {
    event.preventDefault();
  });
  extra.zone.addEventListener("drop", (event) => {
    event.preventDefault();
    void send([...(event.dataTransfer?.files ?? [])]);
  });
}

// ───────── 媒体库 ─────────

function applyLock(ui: Parts): void {
  const locked = lockedMime !== null;
  ui.kindLock.hidden = !locked;
  ui.kind.hidden = locked;
  ui.kind.disabled = locked;
  const label = ui.kindLock.lastElementChild;
  if (label !== null) {
    label.textContent = locked ? kindName(lockedMime ?? "") : "";
  }

  ui.kind.value = "";
  ui.file.accept = locked ? `${lockedMime ?? ""}*` : "";
}

function mimeFilter(ui: Parts): string {
  return lockedMime ?? ui.kind.value;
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

  const mime = mimeFilter(ui);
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
    renderGrid(ui, paging.total);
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
  const grid = make("div", "np-media-grid");
  for (let i = 0; i < SKELETON_COUNT; i++) {
    grid.append(make("span", "np-skel np-skel--box"));
  }

  ui.grid.append(grid);
  ui.pageInfo.textContent = "正在加载…";
  ui.prev.disabled = true;
  ui.next.disabled = true;
}

function renderFailed(ui: Parts, text: string): void {
  ui.grid.textContent = "";
  ui.grid.removeAttribute("aria-busy");
  const empty = make("div", "np-empty np-empty--compact");
  const box = make("span", "np-empty__icon");
  box.append(icon("media", 24));
  const retry = textButton("重试", "np-btn np-btn--sm");
  retry.addEventListener("click", () => void load());
  const actions = make("div", "np-empty__actions");
  actions.append(retry);
  empty.append(
    box,
    make("div", "np-empty__title", "没能加载媒体库"),
    make("p", "np-empty__text", text),
    actions,
  );
  ui.grid.append(empty);
  ui.pageInfo.textContent = "";
  ui.prev.disabled = true;
  ui.next.disabled = true;
}

function renderGrid(ui: Parts, total: number): void {
  ui.grid.textContent = "";
  ui.grid.removeAttribute("aria-busy");
  if (items.length === 0) {
    const empty = make("div", "np-empty np-empty--compact");
    const box = make("span", "np-empty__icon");
    box.append(icon("media", 24));
    empty.append(
      box,
      make("div", "np-empty__title", "没有匹配的媒体"),
      make("p", "np-empty__text", "换个关键词，或者去「上传文件」。"),
    );
    ui.grid.append(empty);
  } else {
    const grid = make("div", "np-media-grid");
    grid.setAttribute("role", multiple ? "group" : "radiogroup");
    grid.setAttribute("aria-label", "媒体");
    for (const item of items) {
      grid.append(tile(item));
    }

    ui.grid.append(grid);
  }

  ui.pageInfo.textContent =
    total > 0
      ? `共 ${String(total)} 条 · 第 ${String(page)} / ${String(Math.max(totalPages, 1))} 页`
      : "";
  ui.prev.disabled = page <= 1;
  ui.next.disabled = page >= totalPages;
}

function tile(item: Item): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "np-media-tile";
  button.setAttribute("role", multiple ? "checkbox" : "radio");
  button.setAttribute("aria-checked", selected.has(item.id) ? "true" : "false");
  button.dataset["npPickerId"] = String(item.id);
  const thumb = make("span", "np-media-tile__thumb");
  if (isImage(item.mimeType)) {
    const img = document.createElement("img");
    img.src = item.url;
    img.alt = "";
    img.loading = "lazy";
    thumb.append(img);
  } else {
    thumb.append(icon("media", 24));
    const extension = extensionOf(item.fileName);
    if (extension.length > 0) {
      thumb.append(make("span", "np-media-tile__type np-badge np-badge--outline", extension));
    }
  }

  if (selected.has(item.id)) {
    const check = make("span", "np-media-tile__check");
    check.append(icon("check", 14));
    thumb.append(check);
  }

  button.append(
    thumb,
    make("span", "np-media-tile__name", item.title.length > 0 ? item.title : item.fileName),
    make("span", "np-media-tile__meta", `${kindName(item.mimeType)} · ${sizeText(item.size)}`),
  );
  return button;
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

  if (multiple) {
    if (selected.has(id)) {
      selected.delete(id);
      activeId = activeId === id ? null : activeId;
    } else {
      selected.set(id, item);
      activeId = id;
    }
  } else {
    selected.clear();
    selected.set(id, item);
    activeId = id;
  }

  syncTiles(ui);
  renderSide(ui);
  renderFoot(ui);
}

function syncTiles(ui: Parts): void {
  for (const button of ui.grid.querySelectorAll<HTMLElement>(".np-media-tile")) {
    const raw = button.dataset["npPickerId"];
    const on = raw !== undefined && selected.has(Number.parseInt(raw, 10));
    button.setAttribute("aria-checked", on ? "true" : "false");
    const thumb = button.querySelector(".np-media-tile__thumb");
    const mark = button.querySelector(".np-media-tile__check");
    if (on && mark === null && thumb !== null) {
      const check = make("span", "np-media-tile__check");
      check.append(icon("check", 14));
      thumb.append(check);
    } else if (!on && mark !== null) {
      mark.remove();
    }
  }
}

function onGridKeyDown(event: KeyboardEvent): void {
  const ui = parts;
  if (ui === null || !["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"].includes(event.key)) {
    return;
  }

  const tiles = [...ui.grid.querySelectorAll<HTMLElement>(".np-media-tile")];
  const current =
    event.target instanceof Element ? event.target.closest<HTMLElement>(".np-media-tile") : null;
  if (current === null || tiles.length === 0) {
    return;
  }

  event.preventDefault();
  const step = event.key === "ArrowLeft" || event.key === "ArrowUp" ? -1 : 1;
  const index = tiles.indexOf(current);
  const target = tiles[(index + step + tiles.length) % tiles.length];
  if (target === undefined) {
    return;
  }

  target.focus();
  // 单选的网格是 radiogroup：方向键跟着选
  if (!multiple) {
    choose(target);
  }
}

// ───────── 选中项 ─────────

function active(): Item | null {
  if (activeId !== null) {
    return selected.get(activeId) ?? null;
  }

  const first = [...selected.values()][0];
  return first ?? null;
}

function renderSide(ui: Parts): void {
  const item = active();
  ui.sideEmpty.hidden = item !== null;
  ui.sideBody.hidden = item === null;
  if (item === null) {
    return;
  }

  ui.preview.textContent = "";
  if (isImage(item.mimeType)) {
    const img = document.createElement("img");
    img.src = item.url;
    img.alt = "";
    ui.preview.append(img);
  } else {
    ui.preview.append(icon("media", 24));
  }

  ui.facts.textContent = "";
  fact(ui.facts, "文件名", item.fileName, true);
  fact(
    ui.facts,
    "尺寸",
    item.width !== null && item.height !== null
      ? `${String(item.width)} × ${String(item.height)} · ${sizeText(item.size)}`
      : sizeText(item.size),
    false,
  );
  ui.alt.value = item.alt;
  ui.caption.value = item.caption;
}

function fact(list: HTMLElement, key: string, value: string, mono: boolean): void {
  list.append(make("dt", undefined, key), make("dd", mono ? "np-mono" : undefined, value));
}

function renderFoot(ui: Parts): void {
  ui.count.textContent = "";
  if (selected.size > 0) {
    const mark = make("span", "np-ico");
    mark.append(icon("check", 16));
    ui.count.append(mark, make("span", undefined, `已选 ${String(selected.size)} 项`));
  }

  ui.confirm.disabled = selected.size === 0;
}

async function saveMeta(field: "alt" | "caption", value: string): Promise<void> {
  const ui = parts;
  const item = active();
  if (ui === null || item === null) {
    return;
  }

  const body = field === "alt" ? { alt: value } : { caption: value };
  try {
    await apiJson<unknown>(`/api/v1/media/${String(item.id)}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    });
  } catch (error) {
    toast({ tone: "error", text: message(error) });
    return;
  }

  if (field === "alt") {
    item.alt = value;
  } else {
    item.caption = value;
  }
}

// ───────── 上传 ─────────

async function send(files: readonly File[]): Promise<void> {
  const ui = parts;
  if (ui === null || files.length === 0) {
    return;
  }

  showTab(false);
  const rows = files.map((file) => queueRow(ui, file));
  for (const [index, file] of files.entries()) {
    const row = rows[index];
    if (row === undefined) {
      continue;
    }

    try {
      const item = await upload(file, (ratio) => progress(row, ratio));
      done(row, "已上传");
      if (!multiple) {
        selected.clear();
      }

      selected.set(item.id, item);
      activeId = item.id;
    } catch (error) {
      failed(row, message(error));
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
    form.append("title", file.name);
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

function queueRow(ui: Parts, file: File): HTMLElement {
  const row = make("li", "np-upload-item");
  row.dataset["state"] = "uploading";
  const box = make("span", "np-upload-item__icon");
  box.append(icon("media", 20));
  const main = make("span", "np-upload-item__main");
  const meta = make("span", "np-upload-item__meta");
  const bar = make("div", "np-progress");
  const fill = make("div", "np-progress__bar");
  bar.append(fill);
  bar.setAttribute("role", "progressbar");
  bar.setAttribute("aria-valuemin", "0");
  bar.setAttribute("aria-valuemax", "100");
  bar.setAttribute("aria-valuenow", "0");
  bar.setAttribute("aria-label", `${file.name} 的上传进度`);
  const percent = make("span", undefined, "0%");
  percent.dataset["npPct"] = "";
  meta.append(bar, percent);
  main.append(make("span", "np-upload-item__name", file.name), meta);
  row.append(box, main);
  ui.queue.append(row);
  return row;
}

function progress(row: HTMLElement, ratio: number): void {
  const percent = Math.round(Math.min(Math.max(ratio, 0), 1) * 100);
  const bar = row.querySelector<HTMLElement>(".np-progress");
  const fill = row.querySelector<HTMLElement>(".np-progress__bar");
  const text = row.querySelector<HTMLElement>("[data-np-pct]");
  // 走 CSSOM 改宽度（不是行内 style 属性，CSP 的 style-src 不拦）
  fill?.style.setProperty("width", `${String(percent)}%`);
  bar?.setAttribute("aria-valuenow", String(percent));
  if (text !== null) {
    text.textContent = `${String(percent)}%`;
  }
}

function done(row: HTMLElement, text: string): void {
  row.dataset["state"] = "done";
  replaceMeta(row, text);
}

function failed(row: HTMLElement, text: string): void {
  row.dataset["state"] = "failed";
  replaceMeta(row, text);
}

function replaceMeta(row: HTMLElement, text: string): void {
  const meta = row.querySelector<HTMLElement>(".np-upload-item__meta");
  if (meta === null) {
    return;
  }

  meta.textContent = text;
}

// ───────── 开关与收尾 ─────────

function showTab(library: boolean): void {
  const ui = parts;
  if (ui === null) {
    return;
  }

  ui.tabLibrary.setAttribute("aria-selected", library ? "true" : "false");
  ui.tabUpload.setAttribute("aria-selected", library ? "false" : "true");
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
    title: item.title.length > 0 ? item.title : item.fileName,
    mimeType: item.mimeType,
  };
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

function extensionOf(fileName: string): string {
  const dot = fileName.lastIndexOf(".");
  return dot > 0 ? fileName.slice(dot + 1).toUpperCase() : "";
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

function tab(
  id: string,
  panelId: string,
  label: string,
  iconName: string | null,
): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "np-tabs__item";
  button.id = id;
  button.setAttribute("role", "tab");
  button.setAttribute("aria-controls", panelId);
  button.setAttribute("aria-selected", "false");
  if (iconName !== null) {
    button.append(icon(iconName, 16));
  }

  button.append(make("span", undefined, label));
  return button;
}

function textButton(label: string, className: string): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.className = className;
  button.textContent = label;
  return button;
}

function iconButton(name: string, label: string): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "np-icon-btn";
  button.setAttribute("aria-label", label);
  button.append(icon(name, 18));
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

// 媒体选择器弹窗（照 WordPress 的媒体窗口 wp.media：MediaFrame.Select / Post 的「媒体库」与「上传文件」）。
//
// 对外是 window.npui.pickMedia({ mime, multiple, title, button }) → Promise<MediaChoice[] | null>：取消、Esc、点遮罩给 null。
// 弹窗 DOM 由脚本按需建一次（<dialog class="np-scope np-picker">，showModal 打开，焦点关在里面）：四边留 30 的白窗口，
// 标题栏（缺省「选择或上传媒体」）+ 右上角关闭；「上传文件 / 媒体库」两个标签；媒体库是左边工具条（按类型、日期筛选，搜索媒体：停 500ms、
// 2 个字起才搜）+ 方形缩略图网格（往下滚动自动接下一页，WordPress 7.1 缺省的无限滚动；转圈在工具条上）+ 右边「附件详情」
// （缩略、文件信息、永久删除、替代文本 / 标题 / 说明，改了就存：转圈、「已保存。」2 秒；「复制网址至剪贴板」后旁边「已复制！」3 秒）；
// 底部工具条左边「已选 N 个 / 清除」（多选时），右边主按钮（缺省「选择」）。
// 选法（media-views.js 的 toggleSelection）：单选时点别的就换成它、再点当前这一项取消；多选（WordPress 的 'add'）时点一下加进来并成为当前项，
// 已选的点一下只是变成当前项；Ctrl / ⌘ + 点是切换，Shift + 点选中一段；缩略右上角的勾点了取消选中。方向键在格子间移焦点，
// 回车 / 空格同点击，Ctrl / ⌘ + 回车直接确认。上传：拖进窗口（整个窗口淡入「拖文件至此可上传」）或「选择文件」，切到媒体库、网格最前面出现
// 带进度条的占位格，传完换成真的一格并选中；失败弹 toast。关掉后焦点回到打开前的元素。
// 媒体库页（upload.php / media-new.php）的增强在 media-library.ts，上传与 MediaItem 的读法共用这里导出的几个函数。

import { __, sprintf, currentLocale } from "@netpress/i18n";
import { readString, writeString } from "./util";

import {
  ApiError,
  apiFetch,
  apiJson,
  csrfHeader,
  csrfToken,
  problemText,
  readPaging,
} from "../api";
import { createMediaPreview, disposeMediaPreviews, mountMediaPreviews } from "../media/preview";
import { speak } from "./speak";
import { closestFrom, make } from "./util";
import { toast } from "./toast";

/** 一次取几项（WordPress 媒体 Query 的 posts_per_page）。 */
const PAGE_SIZE = 80;

/** 搜索的停顿（media-views.js Search 的 _.debounce(…, 500)）。 */
const SEARCH_DELAY = 500;

/** 滚动检查的节流（Attachments 的 refreshSensitivity）。 */
const SCROLL_THROTTLE = 200;

/** 「已保存。」显示多久（Attachment.save 的 savedTimer）。 */
export const SAVED_MS = 2000;

/** 「已复制！」显示多久。 */
export const COPIED_MS = 3000;

/** 拖进来的蒙层淡入淡出（.uploader-window 的 transition: opacity 250ms）。 */
export const DROP_FADE_MS = 250;

const SKELETON_COUNT = 12;
/** 首次加载快于此阈值时不渲染骨架屏，避免本地秒回时多跑一轮 shimmer 动画重绘。 */
const SKELETON_DELAY = 120;
const SVG_NS = "http://www.w3.org/2000/svg";

/** 这个文件要画的图标（与 NpIconPaths.g.cs 同源，改图标时一起改）。 */
const PATHS: Record<string, string> = {
  close: "M6 6l12 12M18 6L6 18",
  check: "M5 12.5l4.5 4.5L19 7.5",
  media:
    "M5.5 4h13a2.5 2.5 0 0 1 2.5 2.5v11a2.5 2.5 0 0 1 -2.5 2.5h-13a2.5 2.5 0 0 1 -2.5 -2.5v-11a2.5 2.5 0 0 1 2.5 -2.5zM7 9.5a1.5 1.5 0 1 0 3 0a1.5 1.5 0 1 0 -3 0M21 15l-4.9-4.9a1.5 1.5 0 0 0-2.1 0L6 20",
};

/** 一档派生尺寸（`GET /api/v1/media/{id}` 的 variants 的一项）。 */
export interface MediaVariant {
  url: string;
  width: number;
  height: number;
}

/** 可选的一档尺寸（`GET /api/v1/media/defaults` 的 sizes 的一项）。 */
export interface MediaSize {
  name: string;
  label: string;
  width: number;
  height: number;
  crop: boolean;
}

/** 「附件显示设置」的站点缺省与可选档（`GET /api/v1/media/defaults`）。 */
export interface MediaDefaults {
  align: string;
  link: string;
  size: string;
  sizes: MediaSize[];
}

/** 调用方拿到的一项。 */
export interface MediaArtwork {
  readonly id: number;
  readonly url: string;
  readonly alt: string;
  readonly width?: number | undefined;
  readonly height?: number | undefined;
}

export interface MediaChoice {
  artist?: string | undefined;
  album?: string | undefined;
  year?: number | undefined;
  trackNumber?: string | undefined;
  genre?: string | undefined;
  durationSeconds?: number | undefined;
  artwork?: MediaArtwork | undefined;
  attachmentUrl?: string | undefined;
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

  /** 说明（caption）。 */
  caption: string;

  /** MIME 类型。 */
  mimeType: string;

  /** 真生成了的派生档，按档名索引（`thumbnail` / `medium` / `large`……）；非图片是空的。 */
  variants: Record<string, MediaVariant>;

  /** 「附件显示设置」选的对齐（`left` / `center` / `right` / `none`）。 */
  align: string;

  /** 「附件显示设置」选的链接到（`none` / `file` / `post` / `custom`）。 */
  link: string;

  /** 链接到 `custom` 时用户填的地址，`post` 时是附件页的地址；其他时候空。 */
  linkUrl: string;

  /** 「附件显示设置」选的尺寸档名（`thumbnail` / `medium` / `large` / `full`）。 */
  size: string;
}

/** 打开选择器的参数。 */
export interface PickOptions {
  /** 只给某类：MIME 前缀（如 `image/`）；给了就锁定类型筛选。 */
  mime?: string | undefined;

  /** 允许的 MIME 前缀列表；按任一前缀查询并限制选择和上传。 */
  mimePrefixes?: readonly string[] | undefined;

  /** 多选；缺省单选。 */
  multiple?: boolean | undefined;

  /** 窗口标题；缺省「选择或上传媒体」（如「特色图片」「添加媒体」由调用方给）。 */
  title?: string | undefined;

  /** 主按钮文字；缺省「选择」（如「设置特色图片」「插入至文章」由调用方给）。 */
  button?: string | undefined;

  /** 窗口里上传的文件挂到哪篇内容（照 WordPress 的「上传至」post_parent）；新建还没有 ID 就不给。 */
  attachedTo?: number | undefined;
}

/** 媒体库里的一项（从 MediaResponse 收窄）。 */
export interface Item {
  artist?: string | undefined;
  album?: string | undefined;
  year?: number | undefined;
  trackNumber?: string | undefined;
  genre?: string | undefined;
  durationSeconds?: number | undefined;
  artwork?: MediaArtwork | undefined;
  id: number;
  url: string;
  title: string;
  alt: string;
  caption: string;
  description: string;
  fileName: string;
  mimeType: string;
  size: number;
  width: number | null;
  height: number | null;
  createdAt: string;
  /** 附件页的地址（`/attachment/{slug}`）；旧服务端没有这一项时为空。 */
  link: string;
  /** 真生成了的派生档（列表项与 `GET /media/{id}` 都带）。 */
  variants: Record<string, MediaVariant>;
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
  month: HTMLSelectElement;
  search: HTMLInputElement;
  spinner: HTMLElement;
  grid: HTMLElement;
  side: HTMLElement;
  sideBody: HTMLElement;
  status: HTMLElement;
  saving: HTMLElement;
  saved: HTMLElement;
  thumb: HTMLElement;
  facts: HTMLElement;
  altRow: HTMLElement;
  alt: HTMLTextAreaElement;
  name: HTMLInputElement;
  artist: HTMLInputElement;
  album: HTMLInputElement;
  artistRow: HTMLElement;
  albumRow: HTMLElement;
  caption: HTMLTextAreaElement;
  description: HTMLTextAreaElement;
  url: HTMLInputElement;
  copy: HTMLButtonElement;
  copied: HTMLElement;
  remove: HTMLButtonElement;
  count: HTMLElement;
  clear: HTMLButtonElement;
  confirm: HTMLButtonElement;
  file: HTMLInputElement;
  drop: HTMLElement;
  /** 「附件显示设置」整块（AttachmentDisplay）。 */
  display: HTMLElement;
  alignRow: HTMLElement;
  align: HTMLSelectElement;
  linkRow: HTMLElement;
  linkTo: HTMLSelectElement;
  linkUrlRow: HTMLElement;
  linkUrl: HTMLInputElement;
  sizeRow: HTMLElement;
  size: HTMLSelectElement;
}

/** 「对齐方式」的选项（DOM 顺序照 media-template.php 的 tmpl-attachment-display-settings）。 */
const ALIGNS: readonly { readonly value: string; readonly label: string }[] = [
  {
    value: "left",
    get label() {
      return __("Labels.Left");
    },
  },
  {
    value: "center",
    get label() {
      return __("Labels.Middle");
    },
  },
  {
    value: "right",
    get label() {
      return __("Labels.Right");
    },
  },
  {
    value: "none",
    get label() {
      return __("ColorControl.None");
    },
  },
];

/** 「链接到」的选项（顺序照 media-template.php：无、媒体文件、附件页面、自定义 URL）。 */
const LINKS: readonly { readonly value: string; readonly label: string }[] = [
  {
    value: "none",
    get label() {
      return __("ColorControl.None");
    },
  },
  {
    value: "file",
    get label() {
      return __("Mediapicker.MediaFile");
    },
  },
  {
    value: "post",
    get label() {
      return __("Mediapicker.AttachmentPage");
    },
  },
  {
    value: "custom",
    get label() {
      return __("Mediapicker.CustomURL");
    },
  },
];

/** 记住用户选择用的 localStorage 键（WordPress 用 setUserSetting 的 align / urlbutton / imgsize）。 */
const ALIGN_KEY = "np-media-align";
const LINK_KEY = "np-media-urlbutton";
const SIZE_KEY = "np-media-imgsize";

/** 原件那一档的档名与文案（WordPress 的 image_size_names_choose 里的 full）。 */
const FULL = "full";

const KINDS: readonly { readonly value: string; readonly label: string }[] = [
  {
    value: "",
    get label() {
      return __("Mediapicker.AllMediaItems");
    },
  },
  {
    value: "image/",
    get label() {
      return __("Image.Image");
    },
  },
  {
    value: "audio/",
    get label() {
      return __("Media.Audio");
    },
  },
  {
    value: "video/",
    get label() {
      return __("Video.Video");
    },
  },
  {
    value: "application/",
    get label() {
      return __("Inspector.Documents");
    },
  },
];

let parts: Parts | null = null;
let resolver: ((value: MediaChoice[] | null) => void) | null = null;
let opener: HTMLElement | null = null;
let multiple = false;
let lockedMime: string | null = null;
let lockedMimes: readonly string[] = [];
let page = 0;
let totalPages = 0;
let items: Item[] = [];
let lastQuery = "";
const selected = new Map<number, Item>();
let activeId: number | null = null;
let searchTimer = 0;
let loadingTimer = 0;
let scrollTimer = 0;
let savedTimer = 0;
let lifecycleInstalled = false;
const metadataVersions = new WeakMap<Item, Map<string, number>>();
const metadataValues = new WeakMap<Item, Map<string, string>>();
const metadataQueues = new Map<string, Promise<void>>();
const metadataGenerations = new Map<string, number>();
let metadataRequest = 0;
let copiedTimer = 0;
let loadSeq = 0;
let monthsSeq = 0;
let loading = false;
let attachedTo: number | null = null;
/** 站点缺省与可选档，按当前语言缓存服务端提供的尺寸标签。 */
let defaults: MediaDefaults | null = null;
let defaultsPending: Promise<MediaDefaults | null> | null = null;
let defaultsLocale: string | null = null;
/** 「附件显示设置」当前的选择，插入时按它算；缺省取 localStorage，没记过用站点缺省。 */
let display = { align: "none", link: "none", linkUrl: "", size: FULL };

/** 模块自注册增强导航清理监听，避免直接导入 media-picker 的调用方绕过入口懒加载后遗漏清理。 */
function ensureLifecycle(): void {
  if (lifecycleInstalled || typeof document === "undefined") {
    return;
  }

  lifecycleInstalled = true;
  const sync = (): void => {
    init();
  };
  document.addEventListener("blazor:enhancedload", sync);
  window.Blazor?.addEventListener?.("enhancedload", sync);
}

/** 装上选择器（幂等）。增强导航换掉 body 时弹窗会跟着没了，这里丢掉缓存并结束等待中的调用。 */
export function init(): void {
  ensureLifecycle();
  if (parts !== null && !parts.dialog.isConnected) {
    disposeMediaPreviews(parts.dialog);
    parts = null;
    finish(null);
  }
}

/** 打开选择器；取消或 Esc 给 null，主按钮给选中项（单选时一项）。 */
export function pickMedia(options: PickOptions = {}): Promise<MediaChoice[] | null> {
  init();
  finish(null);
  const ui = parts ?? (parts = build());
  multiple = options.multiple === true;
  lockedMime = options.mime !== undefined && options.mime.length > 0 ? options.mime : null;
  lockedMimes = [...new Set(options.mimePrefixes?.filter((mime) => mime.length > 0) ?? [])];
  if (lockedMimes.length === 0 && lockedMime !== null) {
    lockedMimes = [lockedMime];
  }
  lockedMime = lockedMimes.length === 1 ? (lockedMimes[0] ?? null) : null;
  attachedTo =
    options.attachedTo !== undefined && options.attachedTo > 0 ? options.attachedTo : null;
  opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
  selected.clear();
  activeId = null;
  items = [];
  page = 0;
  totalPages = 0;
  lastQuery = "";
  ui.title.textContent = options.title ?? __("Mediapicker.SelectOrUploadMedia");
  ui.confirm.textContent = options.button ?? __("MediaControl.Select");
  ui.search.value = "";
  ui.month.value = "";
  fillKinds(ui);
  showTab(true);
  resetDisplay();
  renderSide(ui);
  renderFoot(ui);
  ui.dialog.showModal();
  void load(false);
  void refreshMonths(ui);
  void loadDefaults().then(() => {
    if (parts !== null && parts.dialog.open) {
      resetDisplay();
      renderDisplay(parts);
    }
  });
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
  close.append(make("span", "np-sr", __("Mediapicker.CloseDialog")), icon("close", 24));
  head.append(title, close);

  const router = make("div", "np-picker__router");
  router.setAttribute("role", "tablist");
  router.setAttribute("aria-label", __("PostSummary.Actions"));
  const tabUpload = tab(
    "np-picker-tab-upload",
    "np-picker-panel-upload",
    __("Mediapicker.UploadingFiles"),
  );
  const tabLibrary = tab(
    "np-picker-tab-library",
    "np-picker-panel-library",
    __("Mediapicker.MediaLibrary"),
  );
  router.append(tabUpload, tabLibrary);
  // 对齐媒体窗口：方向键只移焦，Enter 与空格沿用按钮的原生激活。
  router.addEventListener("keydown", (event) => {
    if (event.target !== tabUpload && event.target !== tabLibrary) return;
    let next: HTMLButtonElement;
    switch (event.key) {
      case "Home":
        next = tabUpload;
        break;
      case "End":
        next = tabLibrary;
        break;
      case "ArrowLeft":
      case "ArrowRight":
        next = event.target === tabUpload ? tabLibrary : tabUpload;
        break;
      default:
        return;
    }
    event.preventDefault();
    next.focus();
  });

  // 上传
  const panelUpload = make("div", "np-picker__panel np-picker__upload");
  panelUpload.id = "np-picker-panel-upload";
  panelUpload.setAttribute("role", "tabpanel");
  panelUpload.setAttribute("aria-labelledby", "np-picker-tab-upload");
  const file = document.createElement("input");
  file.type = "file";
  file.multiple = true;
  file.id = "np-picker-file";
  file.className = "np-sr np-dropzone__input";
  panelUpload.append(dropzone(file));

  // 媒体库：左边工具条 + 网格，右边附件详情
  const kindField = make("div", "np-picker__filter");
  const kindLabel = make("label", undefined, __("Mediapicker.FilterByType"));
  kindLabel.htmlFor = "np-picker-kind";
  const kind = document.createElement("select");
  kind.className = "np-select";
  kind.id = "np-picker-kind";
  kindField.append(kindLabel, kind);
  const monthField = make("div", "np-picker__filter");
  const monthLabel = make("label", undefined, __("Mediapicker.FilterByDate"));
  const month = document.createElement("select");
  month.id = "np-mp-date";
  monthLabel.htmlFor = month.id;
  month.className = "np-select";
  month.add(new Option(__("Mediapicker.AllDates"), ""));
  monthField.append(monthLabel, month);
  const spinner = make("span", "np-spinner np-picker__spinner");
  spinner.hidden = true;
  const searchField = make("div", "np-picker__filter np-picker__search");
  const searchLabel = make("label", undefined, __("Mediapicker.SearchMedia"));
  searchLabel.htmlFor = "np-picker-q";
  const search = document.createElement("input");
  search.className = "np-input";
  search.id = "np-picker-q";
  search.type = "search";
  searchField.append(searchLabel, search);
  const toolbar = make("div", "np-picker__toolbar");
  const filters = make("div", "np-picker__filters");
  filters.append(kindField, monthField, spinner);
  toolbar.append(filters, searchField);

  const grid = make("div", "np-picker__grid");
  grid.setAttribute("tabindex", "-1");
  const main = make("div", "np-picker__main");
  main.append(toolbar, grid);

  const side = make("aside", "np-picker__side");
  side.setAttribute("aria-labelledby", "np-picker-details");
  const sideHead = make("div", "np-picker__side-head");
  const sideTitle = make("h2", "np-picker__side-title", __("Mediapicker.AttachmentDetails"));
  sideTitle.id = "np-picker-details";
  const status = make("span", "np-picker__status");
  status.setAttribute("role", "status");
  const saving = make("span", "np-spinner");
  saving.hidden = true;
  const saved = make("span", "np-picker__saved", __("Mediapicker.Saved"));
  saved.hidden = true;
  status.append(saving, saved);
  sideHead.append(sideTitle, status);
  const sideBody = make("div", "np-picker__details");
  const info = make("div", "np-picker__info");
  const thumb = make("div", "np-picker__thumb");
  const factsWrap = make("div", "np-picker__facts");
  const facts = make("div");
  const remove = document.createElement("button");
  remove.type = "button";
  remove.className = "np-picker__remove";
  remove.textContent = __("Mediapicker.DeletePermanently");
  factsWrap.append(facts, remove);
  info.append(thumb, factsWrap);

  const altRow = make("div");
  const alt = document.createElement("textarea");
  alt.className = "np-textarea np-picker__alt";
  alt.id = "np-picker-alt";
  alt.setAttribute("aria-describedby", "np-picker-alt-desc");
  altRow.append(
    setting(__("Common.AlternativeText"), alt),
    make("p", "np-picker__desc", __("Mediapicker.DescribeThePurposeOfTheImageLeaveEmptyIfThe")),
  );
  altRow.lastElementChild?.setAttribute("id", "np-picker-alt-desc");
  const name = document.createElement("input");
  name.className = "np-input";
  name.id = "np-picker-name";
  const artist = document.createElement("input");
  artist.className = "np-input";
  artist.id = "np-picker-artist";
  const artistRow = setting(__("Media.Artist"), artist);
  const album = document.createElement("input");
  album.className = "np-input";
  album.id = "np-picker-album";
  const albumRow = setting(__("Media.Album"), album);
  const caption = document.createElement("textarea");
  caption.className = "np-textarea";
  caption.id = "np-picker-cap";
  const captionRow = setting(__("Mediapicker.Caption"), caption);
  const description = document.createElement("textarea");
  description.className = "np-textarea";
  description.id = "np-picker-description";
  const url = document.createElement("input");
  url.className = "np-input";
  url.id = "np-picker-url";
  url.readOnly = true;
  const copy = document.createElement("button");
  copy.type = "button";
  copy.className = "np-btn np-btn--xs";
  copy.textContent = __("Medialibrary.CopyURLToClipboard");
  const copied = make("span", "np-copy__success", __("PublishPanel.Copied"));
  copied.hidden = true;
  copied.setAttribute("aria-hidden", "true");
  const copyRow = make("div", "np-picker__desc np-copy");
  copyRow.append(copy, copied);
  const settings = make("div", "np-picker__settings");
  settings.append(
    altRow,
    setting(__("Decorations.Title"), name),
    artistRow,
    albumRow,
    captionRow,
    setting(__("Media.AttachmentDescription"), description),
    setting(__("Mediapicker.FileURL"), url),
    copyRow,
  );
  sideBody.append(info, settings);

  // 「附件显示设置」（AttachmentDisplay）：对齐方式 / 链接到 / URL / 尺寸，在「附件详情」下面
  const align = document.createElement("select");
  align.className = "np-select";
  align.id = "np-picker-align";
  align.dataset["setting"] = "align";
  fillOptions(align, ALIGNS);
  const alignRow = setting(__("Mediapicker.Alignment"), align);
  const linkTo = document.createElement("select");
  linkTo.className = "np-select";
  linkTo.id = "np-picker-link";
  linkTo.dataset["setting"] = "link";
  fillOptions(linkTo, LINKS);
  const linkRow = setting(__("Mediapicker.LinkTo"), linkTo);
  const linkUrl = document.createElement("input");
  linkUrl.className = "np-input";
  linkUrl.id = "np-picker-link-url";
  linkUrl.type = "text";
  linkUrl.dataset["setting"] = "linkUrl";
  const linkUrlRow = setting(__("Linkoptions.URL"), linkUrl);
  const size = document.createElement("select");
  size.className = "np-select";
  size.id = "np-picker-size";
  size.dataset["setting"] = "size";
  const sizeRow = setting(__("DimensionsPanel.Size"), size);
  const displayPanel = make("div", "np-picker__display");
  displayPanel.append(
    make("h2", "np-picker__side-title", __("Mediapicker.AttachmentDisplaySettings")),
    alignRow,
    linkRow,
    linkUrlRow,
    sizeRow,
  );
  side.append(sideHead, sideBody, displayPanel);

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
  clear.textContent = __("RefControl.Clear");
  selection.append(count, clear);
  const confirm = document.createElement("button");
  confirm.type = "button";
  confirm.className = "np-btn np-btn--primary";
  confirm.disabled = true;
  foot.append(selection, confirm);

  // 拖文件进窗口时盖住整个窗口的蒙层（.uploader-window）
  const drop = make("div", "np-drop-overlay");
  drop.hidden = true;
  drop.setAttribute("aria-hidden", "true");
  const dropFrame = make("div", "np-drop-overlay__frame");
  dropFrame.append(make("div", "np-drop-overlay__title", __("Mediapicker.DropFilesHereToUpload")));
  drop.append(dropFrame);

  dialog.append(head, router, content, foot, drop);
  document.body.append(dialog);

  const ui: Parts = {
    dialog,
    title,
    tabLibrary,
    tabUpload,
    panelLibrary,
    panelUpload,
    kind,
    month,
    search,
    spinner,
    grid,
    side,
    sideBody,
    status,
    saving,
    saved,
    thumb,
    facts,
    altRow,
    alt,
    name,
    caption,
    artist,
    album,
    artistRow,
    albumRow,
    description,
    url,
    copy,
    copied,
    remove,
    count,
    clear,
    confirm,
    file,
    drop,
    display: displayPanel,
    alignRow,
    align,
    linkRow,
    linkTo,
    linkUrlRow,
    linkUrl,
    sizeRow,
    size,
  };

  wire(ui, close);
  return ui;
}

/** 「拖文件至此可上传 / 或 / 选择文件」。 */
function dropzone(file: HTMLInputElement, message?: string): HTMLElement {
  const zone = make("div", "np-dropzone np-dropzone--plain");
  if (message !== undefined) {
    zone.append(make("h2", "np-dropzone__message", message));
  }

  const browse = make("label", "np-btn np-btn--lg", __("Mediapicker.SelectFiles"));
  browse.htmlFor = file.id;
  zone.append(
    make("p", "np-dropzone__title", __("Mediapicker.DropFilesHereToUpload")),
    make("p", "np-dropzone__or", __("Mediapicker.Or")),
    file,
    browse,
  );
  return zone;
}

/** 往 select 里填一组固定选项。 */
function fillOptions(
  select: HTMLSelectElement,
  entries: readonly { readonly value: string; readonly label: string }[],
): void {
  select.textContent = "";
  for (const entry of entries) {
    const option = document.createElement("option");
    option.value = entry.value;
    option.textContent = entry.label;
    select.append(option);
  }
}

/** 附件详情里的一行：右对齐的小号标签 + 控件。 */
function setting(label: string, control: HTMLElement): HTMLElement {
  const row = make("div", "np-picker__setting");
  const name = make("label", "np-picker__name", label);
  name.htmlFor = control.id;
  row.append(name, control);
  return row;
}

function wire(ui: Parts, close: HTMLButtonElement): void {
  close.addEventListener("click", () => finish(null));
  ui.confirm.addEventListener("click", () => confirmSelection());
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
  // Ctrl / ⌘ + 回车：直接确认（Modal 的 selectHandler，WordPress 6.7）
  ui.dialog.addEventListener("keydown", (event) => {
    if (event.key === "Enter" && (event.ctrlKey || event.metaKey) && selected.size > 0) {
      event.preventDefault();
      event.stopPropagation();
      confirmSelection();
    }
  });

  // 桌面鼠标/触控板按下即切换，避免等松手（down→up 通常 90–140ms）才响应带来的迟滞感；键盘回车/空格与触屏仍走 click。
  const onTabPointerDown = (library: boolean) => (event: PointerEvent): void => {
    if (event.button === 0 && event.pointerType !== "touch") {
      showTab(library);
    }
  };
  ui.tabLibrary.addEventListener("pointerdown", onTabPointerDown(true));
  ui.tabUpload.addEventListener("pointerdown", onTabPointerDown(false));
  ui.tabLibrary.addEventListener("click", () => showTab(true));
  ui.tabUpload.addEventListener("click", () => showTab(false));

  ui.kind.addEventListener("change", () => {
    void load(false);
  });
  ui.month.addEventListener("change", () => {
    void load(false);
  });
  ui.search.addEventListener("input", () => {
    window.clearTimeout(searchTimer);
    searchTimer = window.setTimeout(() => {
      if (query() !== lastQuery) {
        void load(false);
      }
    }, SEARCH_DELAY);
  });

  // 往下滚动自动接下一页（Attachments.scroll：离底不到 1/3 屏时转圈，剩不到 2 屏时取）
  ui.grid.addEventListener("scroll", () => {
    if (scrollTimer !== 0) {
      return;
    }

    scrollTimer = window.setTimeout(() => {
      scrollTimer = 0;
      checkScroll();
    }, SCROLL_THROTTLE);
  });

  ui.grid.addEventListener("click", (event) => {
    const check = closestFrom(event.target, ".np-media-tile__check");
    const button = closestFrom(event.target, ".np-media-tile:not(.is-uploading)");
    if (button === null) {
      return;
    }

    if (check !== null) {
      // 右上角的勾：已选的取消，没选的加上（checkClickHandler）
      event.stopPropagation();
      toggleCheck(button);
      return;
    }

    choose(
      button,
      event.shiftKey ? "between" : event.ctrlKey || event.metaKey ? "toggle" : undefined,
    );
  });
  ui.grid.addEventListener("keydown", onGridKeyDown);

  ui.alt.addEventListener("change", () => void saveMeta("alt", ui.alt.value));
  ui.name.addEventListener("change", () => void saveMeta("title", ui.name.value));
  ui.artist.addEventListener("change", () => void saveMeta("artist", ui.artist.value));
  ui.album.addEventListener("change", () => void saveMeta("album", ui.album.value));
  ui.caption.addEventListener("change", () => void saveMeta("caption", ui.caption.value));
  ui.description.addEventListener(
    "change",
    () => void saveMeta("description", ui.description.value),
  );
  ui.copy.addEventListener("click", () => void copyUrl(ui));
  ui.remove.addEventListener("click", () => void removeActive());

  // 「附件显示设置」：改了就记住（Settings.updateHandler 的 data-user-setting）
  ui.align.addEventListener("change", () => {
    display.align = ui.align.value;
    remember(ALIGN_KEY, display.align);
  });
  ui.linkTo.addEventListener("change", () => {
    display.link = ui.linkTo.value;
    remember(LINK_KEY, display.link);
    updateLinkTo(ui);
  });
  ui.linkUrl.addEventListener("input", () => {
    if (display.link === "custom") {
      display.linkUrl = ui.linkUrl.value;
    }
  });
  ui.size.addEventListener("change", () => {
    display.size = ui.size.value;
    remember(SIZE_KEY, display.size);
  });

  ui.dialog.addEventListener("change", (event) => {
    const input = event.target;
    if (input instanceof HTMLInputElement && input.type === "file") {
      const list = [...(input.files ?? [])];
      input.value = "";
      void send(list);
    }
  });
  // 整个窗口都能接拖进来的文件（UploaderWindow：dragover 淡入蒙层，离开 / 放下淡出）
  let leaveTimer = 0;
  ui.dialog.addEventListener("dragover", (event) => {
    if (!hasFiles(event)) {
      return;
    }

    event.preventDefault();
    window.clearTimeout(leaveTimer);
    showDrop(ui.drop);
  });
  ui.dialog.addEventListener("dragleave", () => {
    window.clearTimeout(leaveTimer);
    leaveTimer = window.setTimeout(() => hideDrop(ui.drop), 0);
  });
  ui.dialog.addEventListener("drop", (event) => {
    if (!hasFiles(event)) {
      return;
    }

    event.preventDefault();
    event.stopPropagation();
    hideDrop(ui.drop);
    void send([...(event.dataTransfer?.files ?? [])]);
  });
}

// ───────── 拖进来的蒙层（页面与选择器共用） ─────────

/** 文件拖进来：显示蒙层，下一帧把不透明度拉到 1（CSS 过渡 250ms）。 */
export function showDrop(drop: HTMLElement): void {
  if (!drop.hidden && drop.classList.contains("is-shown")) {
    return;
  }

  drop.hidden = false;
  // 先让透明的蒙层画出来，过渡才会发生（UploaderWindow.show 的 _.defer）
  void drop.offsetWidth;
  drop.classList.add("is-shown");
}

/** 离开 / 放下：淡出，过渡完再藏（UploaderWindow.hide，含 500ms 的兜底）。 */
export function hideDrop(drop: HTMLElement): void {
  if (drop.hidden) {
    return;
  }

  drop.classList.remove("is-shown");
  const done = (): void => {
    if (!drop.classList.contains("is-shown")) {
      drop.hidden = true;
    }
  };
  drop.addEventListener("transitionend", done, { once: true });
  window.setTimeout(done, DROP_FADE_MS * 2);
}

export function hasFiles(event: DragEvent): boolean {
  return event.dataTransfer?.types.includes("Files") === true;
}

// ───────── 媒体库 ─────────

function fillKinds(ui: Parts): void {
  ui.kind.textContent = "";
  const types =
    lockedMimes.length > 1
      ? KINDS.filter((kind) => kind.value === "")
      : lockedMime === null
        ? KINDS
        : [
            {
              value: lockedMime,
              label: KINDS.find((k) => k.value === lockedMime)?.label ?? kindName(lockedMime),
            },
          ];
  const entries = [
    ...types,
    ...(lockedMimes.length > 0
      ? [
          ...(attachedTo !== null
            ? [{ value: "uploaded", label: __("Mediapicker.UploadedToThisPost") }]
            : []),
          { value: "unattached", label: __("MediaList.Orphaned") },
          { value: "mine", label: __("MediaList.Mine") },
        ]
      : []),
  ];
  for (const entry of entries) {
    const option = document.createElement("option");
    option.value = entry.value;
    option.textContent = entry.label;
    ui.kind.append(option);
  }

  ui.kind.value = lockedMime ?? "";
  ui.file.accept = lockedMimes.map((mime) => (mime.endsWith("/") ? `${mime}*` : mime)).join(",");
}

/** 类型限制独立于可见下拉框，拖放上传和服务端回包也必须满足它。 */
function allowsMime(mime: string, prefixes: readonly string[] = lockedMimes): boolean {
  return prefixes.length === 0 || prefixes.some((prefix) => mime.startsWith(prefix));
}

/** 搜索词：2 个字起才算（Search 视图：searchTerm.length > 1）。 */
function searchTerm(): string {
  const value = parts?.search.value.trim() ?? "";
  return value.length > 1 ? value : "";
}

/** 月份来自整库的站点时区统计，独立于当前筛选和网格已加载的页。 */
async function refreshMonths(ui: Parts): Promise<void> {
  const seq = ++monthsSeq;
  try {
    const months = await apiJson<{ year: number; month: number }[]>("/api/v1/media/months");
    if (seq !== monthsSeq || !ui.dialog.open) {
      return;
    }

    const current = ui.month.value;
    fillOptions(ui.month, [
      { value: "", label: __("Mediapicker.AllDates") },
      ...months.map(({ year, month }) => ({
        value: String(year * 100 + month),
        label:
          currentLocale() === "zh-CN"
            ? sprintf(__("Datepicker.Label"), year, month)
            : new Date(year, month - 1, 1).toLocaleDateString(currentLocale(), {
                year: "numeric",
                month: "long",
              }),
      })),
    ]);
    ui.month.value = current;
    if (ui.month.selectedIndex < 0) {
      ui.month.value = "";
      void load(false);
    }
  } catch {
    // 月份暂不可用时保留现有选项，媒体列表仍可使用。
  }
}

function query(): string {
  const params = new URLSearchParams();
  const search = searchTerm();
  if (search.length > 0) {
    params.set("search", search);
  }

  const mimes = lockedMimes.length > 0 ? lockedMimes : [parts?.kind.value ?? ""];
  for (const mime of mimes) {
    if (mime.length > 0) {
      params.append("mime", mime);
    }
  }
  if (lockedMimes.length > 0) {
    const scope = parts?.kind.value;
    if (scope === "uploaded" && attachedTo !== null) {
      params.set("attachedTo", String(attachedTo));
    } else if (scope === "unattached") {
      params.set("unattached", "1");
    } else if (scope === "mine") {
      params.set("mine", "1");
    }
  }
  const month = parts?.month.value;
  if (month) {
    params.set("month", month);
  }

  return params.toString();
}

/** 取一页：more=false 从头换掉，true 接在后面。 */
async function load(more: boolean): Promise<void> {
  const ui = parts;
  if (ui === null || (more && (loading || page >= totalPages))) {
    return;
  }

  const seq = ++loadSeq;
  const filters = query();
  loading = true;
  if (!more) {
    lastQuery = filters;
    page = 0;
    window.clearTimeout(loadingTimer);
    ui.grid.textContent = "";
    ui.grid.setAttribute("aria-busy", "true");
    loadingTimer = window.setTimeout(() => {
      loadingTimer = 0;
      if (seq === loadSeq && parts === ui && ui.dialog.open) {
        renderLoading(ui);
      }
    }, SKELETON_DELAY);
  } else {
    ui.spinner.hidden = false;
  }

  const params = new URLSearchParams(filters);
  params.set("page", String(page + 1));
  params.set("pageSize", String(PAGE_SIZE));
  try {
    const response = await apiFetch(`/api/v1/media?${params.toString()}`);
    if (!response.ok) {
      throw new ApiError(response.status, problemText(null, response.status));
    }

    const paging = readPaging(response);
    const payload: unknown = await response.json();
    if (seq !== loadSeq) {
      return;
    }

    window.clearTimeout(loadingTimer);
    loadingTimer = 0;
    const fresh = readItems(payload).filter((item) => allowsMime(item.mimeType));
    items = more
      ? [...items, ...fresh.filter((item) => !items.some((known) => known.id === item.id))]
      : fresh;
    page += 1;
    totalPages = paging.totalPages;
    if (more) {
      appendTiles(ui, fresh);
    } else {
      renderGrid(ui);
    }

    if (searchTerm().length > 0 && !more) {
      announce();
    }
  } catch (error) {
    if (seq === loadSeq && !more) {
      window.clearTimeout(loadingTimer);
      loadingTimer = 0;
      renderFailed(ui, message(error));
    }
  } finally {
    if (seq === loadSeq) {
      window.clearTimeout(loadingTimer);
      loadingTimer = 0;
      loading = false;
      ui.spinner.hidden = true;
      checkScroll();
    }
  }
}

/** 搜索结果念给读屏（announceSearchResults）。 */
function announce(): void {
  if (items.length === 0) {
    speak(__("Medialibrary.NoMediaItemsFoundPleaseSearchAgain"));
  } else if (page < totalPages) {
    speak(
      sprintf(
        __("Medialibrary.NumberOfMediaItemsDisplayedScrollDownForMoreResults"),
        String(items.length),
      ),
    );
  } else {
    speak(sprintf(__("Medialibrary.NumberOfMediaItemsFound"), String(items.length)));
  }
}

function checkScroll(): void {
  const ui = parts;
  if (ui === null || ui.panelLibrary.inert || loading || page >= totalPages) {
    return;
  }

  const el = ui.grid;
  if (el.scrollHeight - (el.scrollTop + el.clientHeight) < el.clientHeight / 3) {
    ui.spinner.hidden = false;
  }

  if (el.scrollHeight < el.scrollTop + el.clientHeight * 3) {
    void load(true);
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
}

function renderFailed(ui: Parts, text: string): void {
  ui.grid.textContent = "";
  ui.grid.removeAttribute("aria-busy");
  const box = make("div", "np-picker__none");
  const retry = textButton(__("Preview.Retry"), "np-btn np-btn--sm");
  retry.addEventListener("click", () => void load(false));
  box.append(
    make("p", undefined, sprintf(__("Mediapicker.CouldNotLoadTheMediaLibrary"), text)),
    retry,
  );
  ui.grid.append(box);
}

function renderGrid(ui: Parts): void {
  ui.grid.textContent = "";
  ui.grid.removeAttribute("aria-busy");
  if (items.length === 0) {
    // 媒体窗口里没东西时直接给上传区（AttachmentsBrowser 的 noItemsView = uploader，带「找不到条目。」）
    const file = document.createElement("input");
    file.type = "file";
    file.multiple = true;
    file.id = "np-picker-file-empty";
    file.className = "np-sr np-dropzone__input";
    file.accept = ui.file.accept;
    const empty = make("div", "np-picker__none");
    empty.append(dropzone(file, __("Medialibrary.NoEntriesFound")));
    ui.grid.append(empty);
    return;
  }

  const grid = make("ul", "np-media-grid");
  grid.setAttribute("role", "listbox");
  grid.setAttribute("aria-label", __("Mediapicker.MediaList"));
  grid.setAttribute("aria-multiselectable", multiple ? "true" : "false");
  for (const item of items) {
    grid.append(cell(tile(item)));
  }

  ui.grid.append(grid);
}

function appendTiles(ui: Parts, fresh: readonly Item[]): void {
  const grid = ui.grid.querySelector(".np-media-grid");
  if (grid === null) {
    renderGrid(ui);
    return;
  }

  for (const item of fresh) {
    if (grid.querySelector(`[data-np-picker-id="${String(item.id)}"]`) === null) {
      grid.append(cell(tile(item)));
    }
  }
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
  const title = displayName(item);
  const visibleName = isImage(item.mimeType) ? title : item.fileName;
  button.setAttribute(
    "aria-label",
    visibleName.includes(title) ? visibleName : `${visibleName} — ${title}`,
  );
  button.dataset["npPickerId"] = String(item.id);
  const thumb = make("span", "np-media-tile__thumb");
  if (isImage(item.mimeType)) {
    const img = document.createElement("img");
    img.src = item.variants["thumbnail"]?.url ?? item.variants["medium"]?.url ?? item.url;
    img.alt = "";
    img.loading = "lazy";
    img.decoding = "async";
    img.draggable = false;
    thumb.append(img);
  } else {
    const box = make("span", "np-media-tile__icon");
    box.append(icon("media", 48));
    thumb.append(box);
  }

  const strip = make("span", "np-media-tile__name", visibleName);
  strip.setAttribute("aria-hidden", "true");
  thumb.append(strip);
  const check = make("span", "np-media-tile__check");
  check.setAttribute("aria-hidden", "true");
  check.title = __("Mediapicker.Deselect");
  check.append(icon("check", 16));
  button.append(thumb, check);
  stateOf(button);
  return button;
}

/** 上传中的占位格：缩略位置放一根进度条（.media-progress-bar）。 */
export function placeholder(): { tile: HTMLElement; fill: HTMLElement; bar: HTMLElement } {
  const box = make("div", "np-media-tile is-uploading");
  box.setAttribute("aria-label", __("Chrome.Uploading"));
  const thumb = make("div", "np-media-tile__thumb");
  const bar = make("div", "np-media-progress np-media-tile__progress");
  bar.setAttribute("role", "progressbar");
  bar.setAttribute("aria-valuemin", "0");
  bar.setAttribute("aria-valuemax", "100");
  bar.setAttribute("aria-valuenow", "0");
  bar.setAttribute("aria-label", __("Mediapicker.UploadProgress"));
  const fill = make("div", "np-media-progress__bar");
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

function idOf(button: HTMLElement): number | null {
  const id = Number.parseInt(button.dataset["npPickerId"] ?? "", 10);
  return Number.isNaN(id) ? null : id;
}

function itemOf(id: number): Item | undefined {
  return items.find((entry) => entry.id === id) ?? selected.get(id);
}

/**
 * 点一格（Attachment.toggleSelection）：method 不给时单选是「换成它 / 再点当前项取消」，多选是「加进来并成为当前项」；
 * toggle 切换；between 把上一个当前项到这一格之间都选上（多选才有）。
 */
export function choose(button: HTMLElement, method?: "toggle" | "between"): void {
  const ui = parts;
  const id = idOf(button);
  const item = id === null ? undefined : itemOf(id);
  if (ui === null || id === null || item === undefined) {
    return;
  }

  if (method === "between" && multiple && activeId !== null && activeId !== id) {
    const from = items.findIndex((entry) => entry.id === activeId);
    const to = items.findIndex((entry) => entry.id === id);
    if (from >= 0 && to >= 0) {
      for (const entry of items.slice(Math.min(from, to), Math.max(from, to) + 1)) {
        selected.set(entry.id, entry);
      }

      activeId = id;
    }
  } else if (method === "toggle") {
    if (selected.has(id)) {
      selected.delete(id);
      activeId = [...selected.keys()].at(-1) ?? null;
    } else {
      if (!multiple) {
        selected.clear();
      }

      selected.set(id, item);
      activeId = id;
    }
  } else if (multiple) {
    selected.set(id, item);
    activeId = id;
  } else if (selected.has(id)) {
    // 单选：点当前这一项取消
    selected.delete(id);
    activeId = null;
  } else {
    selected.clear();
    selected.set(id, item);
    activeId = id;
  }

  syncTiles(ui);
  renderSide(ui);
  renderFoot(ui);
}

function toggleCheck(button: HTMLElement): void {
  const ui = parts;
  const id = idOf(button);
  const item = id === null ? undefined : itemOf(id);
  if (ui === null || id === null || item === undefined) {
    return;
  }

  if (selected.has(id)) {
    selected.delete(id);
    if (activeId === id) {
      activeId = [...selected.keys()].at(-1) ?? null;
    }

    button.focus();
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

/** 方向键在格子间移焦点（Attachments.arrowEvent：按每行几格跳，不绕回）。 */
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
  const target = tiles[neighbor(tiles, tiles.indexOf(current), event.key)];
  target?.focus();
}

/** 网格里按方向键该去第几格（出界就留在原地）。 */
export function neighbor(tiles: readonly HTMLElement[], index: number, key: string): number {
  const first = tiles[0]?.getBoundingClientRect().top ?? 0;
  const columns = Math.max(1, tiles.filter((t) => t.getBoundingClientRect().top === first).length);
  const step =
    key === "ArrowLeft" ? -1 : key === "ArrowRight" ? 1 : key === "ArrowUp" ? -columns : columns;
  const target = index + step;
  return target < 0 || target >= tiles.length ? index : target;
}

// ───────── 附件详情 ─────────

function active(): Item | null {
  if (activeId !== null) {
    return selected.get(activeId) ?? null;
  }

  return null;
}

function renderSide(ui: Parts): void {
  window.clearTimeout(savedTimer);
  saveState(ui.saving, ui.saved, "ready");
  const item = active();
  ui.sideBody.hidden = item === null;
  ui.status.hidden = item === null;
  ui.side.classList.toggle("is-empty", item === null);
  if (item === null) {
    disposeMediaPreviews(ui.thumb);
    ui.thumb.replaceChildren();
    delete ui.thumb.dataset["previewKey"];
    ui.thumb.classList.remove("has-player");
    ui.display.hidden = true;
    return;
  }

  // 资料自动保存或重复选中同一附件时保留播放器和播放位置。
  const previewKey = JSON.stringify([item.id, item.url, item.mimeType]);
  if (ui.thumb.dataset["previewKey"] !== previewKey) {
    disposeMediaPreviews(ui.thumb);
    ui.thumb.replaceChildren();
    ui.thumb.dataset["previewKey"] = previewKey;
    const preview = createMediaPreview({ url: item.url, mimeType: item.mimeType, title: displayName(item) });
    ui.thumb.classList.toggle("has-player", preview !== null);
    if (preview !== null) {
      ui.thumb.append(preview);
      mountMediaPreviews(ui.thumb);
    } else if (isImage(item.mimeType)) {
      const img = document.createElement("img");
      img.src = item.variants["medium"]?.url ?? item.variants["thumbnail"]?.url ?? item.url;
      img.alt = "";
      img.decoding = "async";
      ui.thumb.append(img);
    } else {
      ui.thumb.append(icon("media", 48));
    }
  }
  ui.thumb.querySelector("audio,video")?.setAttribute("aria-label", displayName(item));

  ui.facts.textContent = "";
  ui.facts.append(make("div", "np-picker__filename", item.fileName));
  if (item.createdAt.length > 0) {
    ui.facts.append(make("div", undefined, dateText(item.createdAt)));
  }

  ui.facts.append(make("div", undefined, sizeText(item.size)));
  if (item.durationSeconds !== undefined) {
    ui.facts.append(
      make("div", undefined, `${__("Media.Duration")}: ${durationText(item.durationSeconds)}`),
    );
  }
  if (item.width !== null && item.height !== null) {
    ui.facts.append(
      make(
        "div",
        undefined,
        sprintf(__("Mediapicker.Pixels"), String(item.width), String(item.height)),
      ),
    );
  }

  const image = isImage(item.mimeType);
  ui.altRow.hidden = !image;
  ui.alt.value = item.alt;
  ui.name.value = item.title;
  const audio = item.mimeType.startsWith("audio/");
  ui.artistRow.hidden = !audio;
  ui.albumRow.hidden = !audio;
  ui.artist.value = item.artist ?? "";
  ui.album.value = item.album ?? "";
  ui.caption.value = item.caption;
  ui.description.value = item.description;
  ui.url.value = item.url;
  renderDisplay(ui);
}

// ───────── 附件显示设置 ─────────

/** 取站点缺省与可选档（每种当前语言只取一次；取不到就用内置缺省）。 */
async function loadDefaults(): Promise<MediaDefaults | null> {
  const locale = currentLocale();
  if (defaultsLocale !== locale) {
    defaultsLocale = locale;
    defaults = null;
    defaultsPending = null;
  }

  if (defaults !== null) {
    return defaults;
  }

  // 取不到时用内置缺省；语言切换前发出的请求不能覆盖新的缓存。
  const pending = (defaultsPending ??= apiJson<unknown>("/api/v1/media/defaults").then(
    toDefaults,
    () => null,
  ));
  const loaded = await pending;
  if (defaultsPending === pending) {
    defaults = loaded;
  }
  return loaded;
}

function toDefaults(payload: unknown): MediaDefaults | null {
  if (typeof payload !== "object" || payload === null) {
    return null;
  }

  const record = payload as Record<string, unknown>;
  const raw = Array.isArray(record["sizes"]) ? record["sizes"] : [];
  const sizes: MediaSize[] = [];
  for (const entry of raw) {
    if (typeof entry !== "object" || entry === null) {
      continue;
    }

    const size = entry as Record<string, unknown>;
    if (typeof size["name"] !== "string") {
      continue;
    }

    sizes.push({
      name: size["name"],
      label: text(size["label"]),
      width: typeof size["width"] === "number" ? size["width"] : 0,
      height: typeof size["height"] === "number" ? size["height"] : 0,
      crop: size["crop"] === true,
    });
  }

  return {
    align: text(record["align"]) || "none",
    link: text(record["link"]) || "none",
    size: text(record["size"]) || FULL,
    sizes,
  };
}

/** 记一条用户选择；隐私模式下 localStorage 会抛，忽略。 */
function remember(key: string, value: string): void {
  writeString(key, value);
}

function recalled(key: string): string | null {
  return readString(key);
}

/** 打开窗口时的缺省：记过的用记的，没记过用站点缺省。 */
function resetDisplay(): void {
  const allowed = (
    entries: readonly { readonly value: string }[],
    value: string | null,
  ): string | null =>
    value !== null && entries.some((entry) => entry.value === value) ? value : null;
  display = {
    align:
      allowed(ALIGNS, recalled(ALIGN_KEY)) ?? allowed(ALIGNS, defaults?.align ?? null) ?? "none",
    link: allowed(LINKS, recalled(LINK_KEY)) ?? allowed(LINKS, defaults?.link ?? null) ?? "none",
    linkUrl: "",
    size: recalled(SIZE_KEY) ?? defaults?.size ?? FULL,
  };
}

/** 这张图能选的尺寸档：只列真生成了的派生档（按 defaults 的顺序），最后是全尺寸。 */
export function sizeChoices(
  item: Item,
  sizes: readonly MediaSize[],
): { value: string; label: string }[] {
  const choices: { value: string; label: string }[] = [];
  for (const size of sizes) {
    const variant = item.variants[size.name];
    if (variant === undefined) {
      continue;
    }

    choices.push({
      value: size.name,
      label: `${size.label} – ${String(variant.width)} × ${String(variant.height)}`,
    });
  }

  if (item.width !== null && item.height !== null) {
    choices.push({
      value: FULL,
      label: sprintf(__("Mediapicker.FullSize"), String(item.width), String(item.height)),
    });
  } else {
    choices.push({ value: FULL, label: __("Labels.FullSize") });
  }

  return choices;
}

/** 画面板：非图片不出（对齐 / 尺寸没有意义，插入时按标题链接）。 */
function renderDisplay(ui: Parts): void {
  const item = active();
  const image = item !== null && isImage(item.mimeType);
  ui.display.hidden = !image;
  if (item === null || !image) {
    return;
  }

  ui.alignRow.hidden = false;
  ui.align.value = display.align;
  ui.linkTo.value = display.link;
  const choices = sizeChoices(item, defaults?.sizes ?? []);
  fillOptions(ui.size, choices);
  // 记住的那一档这张图没有（没生成）：退回全尺寸，不改记住的值
  ui.size.value = choices.some((choice) => choice.value === display.size) ? display.size : FULL;
  updateLinkTo(ui);
}

/** 链接到变了：none 藏起 URL 框，file / post 只读显示文件 / 附件页地址，custom 可填（AttachmentDisplay.updateLinkTo）。 */
function updateLinkTo(ui: Parts): void {
  const item = active();
  if (display.link === "none") {
    ui.linkUrlRow.hidden = true;
    return;
  }

  ui.linkUrlRow.hidden = false;
  if (display.link === "file" || display.link === "post") {
    ui.linkUrl.value = (display.link === "file" ? item?.url : item?.link) ?? "";
    ui.linkUrl.readOnly = true;
    return;
  }

  ui.linkUrl.readOnly = false;
  ui.linkUrl.value = display.linkUrl;
}

function renderFoot(ui: Parts): void {
  ui.count.textContent =
    multiple && selected.size > 0 ? sprintf(__("Mediapicker.Selected"), String(selected.size)) : "";
  ui.clear.hidden = !multiple || selected.size === 0;
  ui.confirm.disabled = selected.size === 0;
}

/** 存状态（Attachment.updateSave）：waiting 转圈，complete 显示「已保存。」2 秒后回到 ready。 */
export function saveState(
  saving: HTMLElement,
  saved: HTMLElement,
  state: "waiting" | "complete" | "error" | "ready",
): void {
  saving.hidden = state !== "waiting";
  saved.hidden = state !== "complete";
}

async function saveMeta(
  field: "alt" | "title" | "caption" | "description" | "artist" | "album",
  value: string,
): Promise<void> {
  const item = active();
  const ui = parts;
  if (
    item === null ||
    ui === null ||
    (metadataValues.get(item)?.get(field) ?? item[field]) === value
  ) {
    return;
  }

  const session = resolver;
  const values = metadataValues.get(item) ?? new Map<string, string>();
  metadataValues.set(item, values);
  values.set(field, value);
  const versions = metadataVersions.get(item) ?? new Map<string, number>();
  metadataVersions.set(item, versions);
  const request = ++metadataRequest;
  versions.set(field, request);
  const alive = () => resolver === session && session !== null && selected.get(item.id) === item;
  const current = () => alive() && versions.get(field) === request;
  const visible = () => current() && active() === item && metadataRequest === request;

  window.clearTimeout(savedTimer);
  saveState(ui.saving, ui.saved, "waiting");
  try {
    const written = await queueMetadataWrite(item.id, alive, async () => {
      await apiJson<unknown>(
        `/api/v1/media/${String(item.id)}${field === "description" ? "/description" : ""}`,
        {
          method: field === "description" ? "PUT" : "PATCH",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ [field]: value }),
        },
      );
    });
    if (!written) return;
  } catch (error) {
    if (current()) values.delete(field);
    if (!visible()) return;
    saveState(ui.saving, ui.saved, "error");
    toast({ tone: "error", text: message(error) });
    return;
  }

  if (!alive()) return;
  item[field] = value;
  if (!current()) return;
  if (field === "title") {
    const button = ui.grid.querySelector<HTMLElement>(`[data-np-picker-id="${String(item.id)}"]`);
    button?.setAttribute("aria-label", displayName(item));
    const strip = button?.querySelector(".np-media-tile__name");
    if (strip !== null && strip !== undefined && isImage(item.mimeType)) {
      strip.textContent = displayName(item);
    }
  }
  if (!visible()) return;
  saveState(ui.saving, ui.saved, "complete");
  savedTimer = window.setTimeout(() => saveState(ui.saving, ui.saved, "ready"), SAVED_MS);
}

/** 同一附件的字段与描述共用写队列，失败只结束本次写入，不阻塞后续。 */
export function queueMetadataWrite(
  id: string | number,
  alive: () => boolean,
  write: () => Promise<void>,
): Promise<boolean> {
  const key = String(id);
  const previous = metadataQueues.get(key);
  const generation = metadataGenerations.get(key) ?? 0;
  const pending = (async () => {
    if (previous) await previous;
    if (!alive() || (metadataGenerations.get(key) ?? 0) !== generation) return false;
    await write();
    return true;
  })();
  const tail = pending.then(
    () => {},
    () => {},
  );
  metadataQueues.set(key, tail);
  void tail.then(() => {
    if (metadataQueues.get(key) === tail) metadataQueues.delete(key);
  });
  return pending;
}

/** 删除开始后，未发送的旧资料写入全部作废。 */
export function cancelMetadataWrites(id: string | number): void {
  const key = String(id);
  metadataGenerations.set(key, (metadataGenerations.get(key) ?? 0) + 1);
}

async function copyUrl(ui: Parts): Promise<void> {
  try {
    await navigator.clipboard.writeText(ui.url.value);
  } catch {
    ui.url.select();
    return;
  }

  window.clearTimeout(copiedTimer);
  ui.copied.hidden = false;
  copiedTimer = window.setTimeout(() => {
    ui.copied.hidden = true;
  }, COPIED_MS);
  speak(__("Medialibrary.FileURLCopiedToClipboard"));
}

async function removeActive(): Promise<void> {
  const item = active();
  const ui = parts;
  if (
    item === null ||
    ui === null ||
    !window.confirm(__("Mediapicker.YouAreAboutToPermanentlyDeleteThisItemFromYour"))
  ) {
    return;
  }

  cancelMetadataWrites(item.id);
  try {
    const response = await apiFetch(`/api/v1/media/${String(item.id)}`, { method: "DELETE" });
    if (!response.ok) {
      throw new ApiError(response.status, problemText(null, response.status));
    }
  } catch {
    window.alert(__("Medialibrary.AnErrorOccurredWhileDeletingTheAttachment"));
    return;
  }

  // 焦点挪到前一格（没有就后一格），格子与详情就地去掉（Details.moveFocus）
  const button = ui.grid.querySelector<HTMLElement>(`[data-np-picker-id="${String(item.id)}"]`);
  const cellItem = button?.closest("li");
  const next =
    cellItem?.previousElementSibling?.querySelector<HTMLElement>(".np-media-tile") ??
    cellItem?.nextElementSibling?.querySelector<HTMLElement>(".np-media-tile") ??
    null;
  cellItem?.remove();
  items = items.filter((entry) => entry.id !== item.id);
  selected.delete(item.id);
  activeId = null;
  renderSide(ui);
  renderFoot(ui);
  if (items.length === 0) {
    renderGrid(ui);
  }

  (next ?? ui.grid).focus();
  void refreshMonths(ui);
}

function confirmSelection(): void {
  const choices = [...selected.values()].filter((item) => allowsMime(item.mimeType));
  if (choices.length > 0) {
    finish(choices.map(toChoice));
  }
}

// ───────── 上传 ─────────

async function send(files: readonly File[]): Promise<void> {
  const ui = parts;
  if (ui === null || files.length === 0) {
    return;
  }

  const allowed = lockedMimes;
  const session = resolver;
  // 浏览器可能不给 MIME；此时交给服务端识别，再检查返回的实际类型。
  files = files.filter((file) => {
    if (file.type.length === 0 || allowsMime(file.type, allowed)) {
      return true;
    }
    toast({
      tone: "error",
      text: sprintf(
        __("Mediapicker.FailedToUpload"),
        file.name,
        __("Mediapicker.FileTypeNotAllowed"),
      ),
    });
    return false;
  });
  if (files.length === 0) {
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
  let uploaded = false;
  for (const [index, file] of files.entries()) {
    const slot = slots[index];
    if (slot === undefined) {
      continue;
    }

    try {
      const item = await upload(
        file,
        (ratio) => setProgress(slot.bar, slot.fill, null, ratio),
        undefined,
        attachedTo,
      );
      if (session !== resolver) {
        slot.tile.parentElement?.remove();
        return;
      }
      if (!allowsMime(item.mimeType, allowed)) {
        throw new Error(__("Mediapicker.FileTypeNotAllowed"));
      }
      uploaded = true;
      if (!multiple) {
        selected.clear();
      }

      selected.set(item.id, item);
      activeId = item.id;
      items.unshift(item);
      slot.tile.replaceWith(tile(item));
    } catch (error) {
      slot.tile.parentElement?.remove();
      toast({
        tone: "error",
        text: sprintf(__("Mediapicker.FailedToUpload"), file.name, message(error)),
      });
    }
  }

  if (parts !== null) {
    syncTiles(parts);
    renderSide(parts);
    renderFoot(parts);
    if (uploaded && ui.dialog.open) {
      if (ui.month.value) {
        ui.month.value = "";
        void load(false);
      }
      void refreshMonths(ui);
    }
  }
}

/** 上传一个文件（XHR 才有上传进度）：POST /api/v1/media，带防伪头；`parent` 是「上传至」的内容 ID。 */
export function upload(
  file: File,
  onProgress: (ratio: number) => void,
  onSent?: () => void,
  parent?: number | null,
): Promise<Item> {
  return new Promise<Item>((resolve, reject) => {
    const token = csrfToken();
    if (token === null) {
      reject(new ApiError(0, __("Api.ThePageIsMissingAnAntiForgeryTokenPleaseReload")));
      return;
    }

    const form = new FormData();
    form.append("file", file);
    form.append("generateAudioDescription", "true");
    if (parent !== undefined && parent !== null && parent > 0) {
      form.append("attachedTo", String(parent));
    }

    const request = new XMLHttpRequest();
    request.open("POST", "/api/v1/media");
    request.setRequestHeader("Accept", "application/json");
    request.setRequestHeader(csrfHeader(), token);
    request.upload.addEventListener("progress", (event) => {
      if (event.lengthComputable && event.total > 0) {
        onProgress(event.loaded / event.total);
      }
    });
    request.upload.addEventListener("load", () => onSent?.());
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
          reject(
            new ApiError(
              request.status,
              __("Mediapicker.UploadSucceededButTheMediaIDCouldNotBeRead"),
            ),
          );
          return;
        }

        resolve(item);
        return;
      }

      reject(new ApiError(request.status, problemText(payload, request.status)));
    });
    request.addEventListener("error", () =>
      reject(new ApiError(0, __("Service.NetworkUnavailablePleaseTryAgainLater"))),
    );
    request.addEventListener("abort", () =>
      reject(new ApiError(0, __("Mediapicker.UploadCanceled"))),
    );
    request.send(form);
  });
}

/** 写进度（宽度走 CSSOM，CSP 的 style-src 不拦）。 */
export function setProgress(
  bar: HTMLElement,
  fill: HTMLElement,
  text: HTMLElement | null,
  ratio: number,
): void {
  const percent = Math.round(Math.min(Math.max(ratio, 0), 1) * 100);
  fill.style.setProperty("width", `${String(percent)}%`);
  bar.setAttribute("aria-valuenow", String(percent));
  if (text !== null) {
    text.textContent = `${String(percent)}%`;
  }
}

// ───────── 开关与收尾 ─────────

function showTab(library: boolean): void {
  const ui = parts;
  if (ui === null) {
    return;
  }

  const inactiveLibrary = !library;
  if (
    ui.tabLibrary.getAttribute("aria-selected") === (library ? "true" : "false") &&
    ui.panelLibrary.inert === inactiveLibrary &&
    ui.panelUpload.inert === library
  ) {
    return;
  }

  ui.tabLibrary.setAttribute("aria-selected", library ? "true" : "false");
  ui.tabUpload.setAttribute("aria-selected", library ? "false" : "true");
  ui.tabLibrary.tabIndex = library ? 0 : -1;
  ui.tabUpload.tabIndex = library ? -1 : 0;
  ui.panelLibrary.classList.toggle("is-hidden", inactiveLibrary);
  ui.panelUpload.classList.toggle("is-hidden", library);
  ui.panelLibrary.setAttribute("aria-hidden", inactiveLibrary ? "true" : "false");
  ui.panelUpload.setAttribute("aria-hidden", library ? "true" : "false");
  ui.panelLibrary.inert = inactiveLibrary;
  ui.panelUpload.inert = library;
}

function finish(value: MediaChoice[] | null): void {
  const resolve = resolver;
  resolver = null;
  window.clearTimeout(searchTimer);
  window.clearTimeout(loadingTimer);
  loadingTimer = 0;
  if (parts !== null) {
    disposeMediaPreviews(parts.dialog);
    delete parts.thumb.dataset["previewKey"];
  }
  if (parts !== null && parts.dialog.open) {
    parts.dialog.close();
  }

  const back = opener;
  opener = null;
  if (resolve !== null) {
    resolve(value);
  }

  if (back !== null && back.isConnected) {
    back.focus({ preventScroll: true });
  }
}

// ───────── 小工具 ─────────

function toChoice(item: Item): MediaChoice {
  return {
    id: item.id,
    url: item.url,
    thumbUrl: isImage(item.mimeType) ? (item.variants["thumbnail"]?.url ?? item.url) : undefined,
    width: item.width ?? undefined,
    height: item.height ?? undefined,
    alt: item.alt,
    title: displayName(item),
    caption: item.caption,
    artist: item.artist,
    album: item.album,
    year: item.year,
    trackNumber: item.trackNumber,
    genre: item.genre,
    durationSeconds: item.durationSeconds,
    artwork: item.artwork,
    mimeType: item.mimeType,
    ...(item.link ? { attachmentUrl: item.link } : {}),
    variants: item.variants,
    // 「附件显示设置」是整窗口一份，多选时每一项都按它插入（同 WordPress）
    align: display.align,
    link: display.link,
    linkUrl: display.link === "custom" ? display.linkUrl : display.link === "post" ? item.link : "",
    size: display.size,
  };
}

export function displayName(item: Item): string {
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

export function toItem(entry: unknown): Item | null {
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
    artist: typeof record["artist"] === "string" ? record["artist"] : undefined,
    album: typeof record["album"] === "string" ? record["album"] : undefined,
    year: audioYear(record["year"]),
    trackNumber: typeof record["trackNumber"] === "string" ? record["trackNumber"] : undefined,
    genre: typeof record["genre"] === "string" ? record["genre"] : undefined,
    durationSeconds: positiveNumber(record["durationSeconds"]),
    artwork: toArtwork(record["artwork"]),
    description: text(record["description"]),
    fileName: text(record["fileName"]),
    mimeType: text(record["mimeType"]),
    size: typeof record["size"] === "number" ? record["size"] : 0,
    width: typeof record["width"] === "number" ? record["width"] : null,
    height: typeof record["height"] === "number" ? record["height"] : null,
    createdAt: text(record["createdAt"]),
    link: text(record["link"]),
    variants: toVariants(record["variants"]),
  };
}

/** 读 variants：只收齐了地址与宽高的档。 */
function toVariants(value: unknown): Record<string, MediaVariant> {
  const variants: Record<string, MediaVariant> = {};
  if (typeof value !== "object" || value === null) {
    return variants;
  }

  for (const [name, entry] of Object.entries(value as Record<string, unknown>)) {
    if (typeof entry !== "object" || entry === null) {
      continue;
    }

    const variant = entry as Record<string, unknown>;
    if (
      typeof variant["url"] !== "string" ||
      typeof variant["width"] !== "number" ||
      typeof variant["height"] !== "number"
    ) {
      continue;
    }

    variants[name] = { url: variant["url"], width: variant["width"], height: variant["height"] };
  }

  return variants;
}

/** 封面是独立附件，不能把额外的类型或音频资料带回编辑器。 */
function toArtwork(value: unknown): MediaArtwork | undefined {
  if (typeof value !== "object" || value === null) return undefined;
  const cover = value as Record<string, unknown>;
  const id = positiveNumber(cover["id"]);
  if (
    id === undefined ||
    !Number.isSafeInteger(id) ||
    typeof cover["url"] !== "string" ||
    cover["url"].length === 0
  )
    return undefined;
  return {
    id,
    url: cover["url"],
    alt: text(cover["alt"]),
    width: positiveNumber(cover["width"]),
    height: positiveNumber(cover["height"]),
  };
}

/** 音频年份只接受有效范围内的有限整数。 */
function audioYear(value: unknown): number | undefined {
  return typeof value === "number" &&
    Number.isFinite(value) &&
    Number.isInteger(value) &&
    value >= 1 &&
    value <= 9999
    ? value
    : undefined;
}

function positiveNumber(value: unknown): number | undefined {
  return typeof value === "number" && Number.isFinite(value) && value > 0 ? value : undefined;
}

/** 与原生媒体资料一致，以分秒显示只读时长。 */
function durationText(value: number): string {
  const seconds = Math.round(value);
  const minutes = Math.floor(seconds / 60);
  const tail = `${String(seconds % 60).padStart(2, "0")}`;
  return minutes >= 60
    ? `${String(Math.floor(minutes / 60))}:${String(minutes % 60).padStart(2, "0")}:${tail}`
    : `${String(minutes)}:${tail}`;
}

function text(value: unknown): string {
  return typeof value === "string" ? value : "";
}

export function isImage(mimeType: string): boolean {
  return mimeType.startsWith("image/");
}

function kindName(mimeType: string): string {
  if (mimeType.startsWith("image/")) {
    return __("Image.Image");
  }

  if (mimeType.startsWith("video/")) {
    return __("Video.Video");
  }

  if (mimeType.startsWith("audio/")) {
    return __("Media.Audio");
  }

  return __("Inspector.Documents");
}

/** 「2026年10月25日」（WordPress 中文的日期写法，按浏览器时区）。 */
function dateText(iso: string): string {
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) {
    return "";
  }

  return currentLocale() === "zh-CN"
    ? sprintf(
        __("Mediapicker.Label"),
        String(date.getFullYear()),
        String(date.getMonth() + 1),
        String(date.getDate()),
      )
    : date.toLocaleDateString(currentLocale(), { year: "numeric", month: "long", day: "numeric" });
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

export function message(error: unknown): string {
  return error instanceof Error && error.message.length > 0
    ? error.message
    : __("MediaPanel.RequestFailed");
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
export function icon(name: string, size: number): SVGSVGElement {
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

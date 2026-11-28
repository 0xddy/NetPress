// 媒体字段（特色图、字段类型 media；规范 35「特色图」与字段表里的 media 一行）。
// 挂载：[data-np-media-field]（外层，data-np-media-mime 给 MIME 前缀）；里面
// 一个 hidden input 存媒体 ID、[data-np-media-thumb] 放缩略、[data-np-media-name] 放文件名、
// [data-np-media-pick] 选择 / 更换、[data-np-media-clear] 移除。
// 点「选择 / 更换」开媒体选择器（单选），选完写 hidden 的值、换缩略与名字，并在 hidden input 上派发
// input 事件（冒泡）——离开确认与自动保存听这个。「移除」清空。
// 事件委托挂在 document 上，服务端重新渲染这块也不用再初始化。
// WordPress「特色图片」那种写法：[data-np-media-when="empty" | "set"] 按有没有值显隐；选择按钮带 data-np-media-keep-label 时不改它的字；
// 缩略框带 data-np-media-no-placeholder 时清空后不放占位图标；外层的 data-np-media-title / data-np-media-button 给选择器窗口的标题与主按钮。

import { __ } from "@netpress/i18n";

import { closestFrom } from "./util";
import { chooseSiteIcon } from "./site-icon";

const SVG_NS = "http://www.w3.org/2000/svg";

/** 没选时缩略里的占位图标（与 NpIconPaths.g.cs 的 media 同源）。 */
const MEDIA_PATH =
  "M5.5 4h13a2.5 2.5 0 0 1 2.5 2.5v11a2.5 2.5 0 0 1 -2.5 2.5h-13a2.5 2.5 0 0 1 -2.5 -2.5v-11a2.5 2.5 0 0 1 2.5 -2.5zM7 9.5a1.5 1.5 0 1 0 3 0a1.5 1.5 0 1 0 -3 0M21 15l-4.9-4.9a1.5 1.5 0 0 0-2.1 0L6 20";

type MediaFieldValue = { id: number; url?: string | undefined; name: string; alt?: string | undefined } | null;

let installed = false;

/** 装上媒体字段行为（幂等：document 级委托只装一次）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("click", onClick);
  document.addEventListener("input", onUrlInput);
  document.addEventListener("keydown", onUrlKeyDown);
  document.addEventListener("toggle", onUrlBoxToggle, true);
  // 编辑器恢复共享草稿时，只更新字段显示，不触发录入事件。
  document.addEventListener("np:media-field-hydrate", (event) => {
    const field = event.target;
    if (event instanceof CustomEvent && field instanceof HTMLElement && field.matches("[data-np-media-field]")) {
      write(field, (event as CustomEvent<MediaFieldValue>).detail, false);
    }
  });
}

function onClick(event: MouseEvent): void {
  const apply = closestFrom(event.target, "[data-np-media-url-apply]");
  if (apply !== null) {
    const field = apply.closest<HTMLElement>("[data-np-media-field]");
    if (field !== null) {
      event.preventDefault();
      applyUrl(field, true);
    }

    return;
  }

  const clear = closestFrom(event.target, "[data-np-media-clear]");
  if (clear !== null) {
    const field = clear.closest<HTMLElement>("[data-np-media-field]");
    if (field !== null) {
      event.preventDefault();
      write(field, null);
      if (field.hasAttribute("data-np-site-icon")) {
        field.querySelector<HTMLElement>('[data-np-media-when="empty"][data-np-media-pick]')?.focus();
      }
    }

    return;
  }

  const pick = closestFrom(event.target, "[data-np-media-pick]");
  if (pick === null) {
    return;
  }

  const field = pick.closest<HTMLElement>("[data-np-media-field]");
  if (field === null) {
    return;
  }

  event.preventDefault();
  const mime = field.getAttribute("data-np-media-mime") ?? "";
  void choose(field, mime);
}

async function choose(field: HTMLElement, mime: string): Promise<void> {
  // 窗口标题与主按钮可由字段给（WordPress 特色图片：「特色图片」「设置特色图片」）
  const title = field.dataset["npMediaTitle"];
  const button = field.dataset["npMediaButton"];
  const { pickMedia } = await import("./media-picker");
  const chosen = await pickMedia({
    multiple: false,
    ...(mime.length > 0 ? { mime } : {}),
    ...(title !== undefined && title.length > 0 ? { title } : {}),
    ...(button !== undefined && button.length > 0 ? { button } : {}),
  });
  const first = chosen?.[0];
  if (first !== undefined) {
    const siteIcon = field.hasAttribute("data-np-site-icon");
    const selected = siteIcon ? await chooseSiteIcon(field, first) : first;
    if (selected === null) return;
    // 避免用 150×150 正方形裁切缩略图（thumbUrl）当预览，按原比例优先取等比派生档或原图；非图片不渲染 <img>。
    const previewUrl = siteIcon
      ? selected.url
      : first.mimeType.startsWith("image/")
        ? (first.variants["medium_large"]?.url ?? first.variants["large"]?.url ?? first.url)
        : undefined;
    write(field, { id: selected.id, url: previewUrl, name: selected.title, alt: first.alt });
    // 打开选择器的入口随之藏起来：焦点落到当前可见的更换入口或移除链接上，别丢到 body
    if (document.activeElement === document.body || document.activeElement === null) {
      ([...field.querySelectorAll<HTMLElement>("[data-np-media-pick]")]
        .find((pick) => pick.getClientRects().length > 0)
        ?? field.querySelector<HTMLElement>("[data-np-media-clear]"))
        ?.focus();
    }
  }
}

function isSafeImageUrl(value: string): boolean {
  if (!value || value.length > 4096 || value !== value.trim() || /[\p{Cc}\\"<>]/u.test(value)) {
    return false;
  }
  if (value.startsWith("/")) return !value.startsWith("//");
  try {
    const parsed = new URL(value);
    return (parsed.protocol === "http:" || parsed.protocol === "https:") && !!parsed.hostname && !parsed.username && !parsed.password;
  } catch {
    return false;
  }
}

function onUrlBoxToggle(event: Event): void {
  const box = event.target;
  if (!(box instanceof HTMLDetailsElement) || !box.hasAttribute("data-np-media-url-box") || !box.open) {
    return;
  }

  const input = box.querySelector<HTMLInputElement>("[data-np-media-url]");
  if (input !== null && input.value.trim().length === 0) {
    input.focus({ preventScroll: true });
  }
}

function onUrlKeyDown(event: KeyboardEvent): void {
  if (event.key !== "Enter" || event.isComposing) {
    return;
  }

  const target = event.target;
  if (!(target instanceof HTMLInputElement)) {
    return;
  }

  const field = target.closest<HTMLElement>("[data-np-media-field]");
  if (field === null || field.querySelector("[data-np-media-url-confirm]") === null) {
    return;
  }

  if (!target.matches("[data-np-media-url-confirm], [data-np-media-alt]")) {
    return;
  }

  event.preventDefault();
  applyUrl(field, true);
}

function onUrlInput(event: Event): void {
  const target = event.target;
  if (!(target instanceof HTMLInputElement)) {
    return;
  }

  if (target.matches("[data-np-media-alt]")) {
    const field = target.closest<HTMLElement>("[data-np-media-field]");
    if (field !== null) {
      const alt = target.value.trim();
      for (const img of field.querySelectorAll<HTMLImageElement>("[data-np-media-thumb] > img")) {
        img.alt = alt;
      }
    }

    return;
  }

  if (!target.matches("[data-np-media-url]")) {
    return;
  }

  target.setCustomValidity("");
  // 带 data-np-media-url-confirm 的字段只在点「确定」或按回车时确认加载，输入过程中不提前拉图。
  if (target.hasAttribute("data-np-media-url-confirm")) {
    return;
  }

  const field = target.closest<HTMLElement>("[data-np-media-field]");
  if (field !== null) {
    applyUrl(field, false);
  }
}

function applyUrl(field: HTMLElement, interactive: boolean): void {
  const urlInput = field.querySelector<HTMLInputElement>("[data-np-media-url]");
  if (urlInput === null) {
    return;
  }

  const hidden = field.querySelector<HTMLInputElement>("input[type='hidden']");
  const altInput = field.querySelector<HTMLInputElement>("[data-np-media-alt]");
  const altRow = field.querySelector<HTMLElement>("[data-np-media-alt-row]");
  const url = urlInput.value.trim();

  if (interactive && url.length > 0 && !isSafeImageUrl(url)) {
    if (!urlInput.checkValidity()) {
      urlInput.reportValidity();
    } else {
      urlInput.focus({ preventScroll: true });
    }

    return;
  }

  if (interactive && urlInput.value !== url) {
    urlInput.value = url;
  }

  if (url.length > 0 && hidden !== null && hidden.value !== "" && hidden.value !== "0") {
    hidden.value = field.hasAttribute("data-np-site-icon") || hidden.dataset["npClearZero"] === "true" ? "0" : "";
    hidden.dispatchEvent(new Event("input", { bubbles: true }));
  }

  const hasExternal = url.length > 0;
  const hasMedia = hidden !== null && hidden.value !== "" && hidden.value !== "0";
  const hasAny = hasExternal || hasMedia;
  for (const part of field.querySelectorAll<HTMLElement>("[data-np-media-when]")) {
    part.hidden = (part.dataset["npMediaWhen"] === "set") !== hasAny;
  }

  const clear = field.querySelector<HTMLElement>("[data-np-media-clear]");
  if (clear !== null) {
    clear.hidden = !hasAny;
  }

  if (altRow !== null) {
    altRow.hidden = !hasExternal;
  }

  if (!hasExternal && !hasMedia && altInput !== null && altInput.value.length > 0) {
    altInput.value = "";
  }

  if (hasExternal || !hasMedia) {
    for (const thumb of field.querySelectorAll<HTMLElement>("[data-np-media-thumb]")) {
      thumb.textContent = "";
      if (isSafeImageUrl(url)) {
        const img = document.createElement("img");
        img.src = url;
        img.alt = altInput?.value.trim() ?? "";
        thumb.append(img);
      } else if (!thumb.hasAttribute("data-np-media-no-placeholder")) {
        thumb.append(placeholder());
      }
    }
  }

  if (interactive) {
    if (!hasAny) {
      urlInput.focus({ preventScroll: true });
    } else if (urlInput.getClientRects().length === 0) {
      clear?.focus({ preventScroll: true });
    }
  }
}

/** 写字段：给 null 是清空。 */
function write(field: HTMLElement, value: MediaFieldValue, notify = true): void {
  const hidden = field.querySelector<HTMLInputElement>("input[type='hidden']");
  const urlInput = field.querySelector<HTMLInputElement>("[data-np-media-url]");
  const altInput = field.querySelector<HTMLInputElement>("[data-np-media-alt]");
  const altRow = field.querySelector<HTMLElement>("[data-np-media-alt-row]");
  const urlWrap = field.querySelector<HTMLElement>("[data-np-media-url-wrap]");
  const urlBox = field.querySelector<HTMLDetailsElement>("details[data-np-media-url-box]");
  const name = field.querySelector<HTMLElement>("[data-np-media-name]");
  const pick = field.querySelector<HTMLElement>("[data-np-media-pick]");
  const clear = field.querySelector<HTMLElement>("[data-np-media-clear]");

  if (urlInput !== null && urlInput.value.length > 0) {
    urlInput.value = "";
    if (notify) urlInput.dispatchEvent(new Event("input", { bubbles: true }));
  }

  if (altInput !== null && altInput.value.length > 0) {
    altInput.value = "";
    if (notify) altInput.dispatchEvent(new Event("input", { bubbles: true }));
  }

  if (altRow !== null) {
    altRow.hidden = true;
  }

  if (urlWrap !== null) {
    urlWrap.hidden = value !== null;
  }

  if (urlBox !== null) {
    urlBox.open = false;
  }

  for (const part of field.querySelectorAll<HTMLElement>("[data-np-media-when]")) {
    part.hidden = (part.dataset["npMediaWhen"] === "set") !== (value !== null);
  }

  for (const thumb of field.querySelectorAll<HTMLElement>("[data-np-media-thumb]")) {
    thumb.textContent = "";
    if (value?.url !== undefined) {
      const img = document.createElement("img");
      img.src = value.url;
      img.alt = value.alt ?? "";
      thumb.append(img);
    } else if (!thumb.hasAttribute("data-np-media-no-placeholder")) {
      thumb.append(placeholder());
    }
  }

  if (name !== null) {
    name.textContent = value?.name ?? "";
  }

  if (pick !== null && !pick.hasAttribute("data-np-media-keep-label")) {
    pick.textContent = value === null ? __("MediaControl.Select") : __("MediaControl.Replace");
  }

  if (clear !== null) {
    clear.hidden = value === null;
  }

  if (hidden === null) {
    return;
  }

  hidden.value = value === null
    ? (field.hasAttribute("data-np-site-icon") || hidden.dataset["npClearZero"] === "true" ? "0" : "")
    : String(value.id);
  // 给离开确认与自动保存：和用户手敲一样派发冒泡的 input
  if (notify) hidden.dispatchEvent(new Event("input", { bubbles: true }));
}

function placeholder(): SVGSVGElement {
  const svg = document.createElementNS(SVG_NS, "svg");
  svg.setAttribute("data-icon", "media");
  svg.setAttribute("width", "24");
  svg.setAttribute("height", "24");
  svg.setAttribute("viewBox", "0 0 24 24");
  svg.setAttribute("aria-hidden", "true");
  svg.setAttribute("focusable", "false");
  const path = document.createElementNS(SVG_NS, "path");
  path.setAttribute("d", MEDIA_PATH);
  svg.appendChild(path);
  return svg;
}

// 内容编辑页（35 P05 / P06）的增强。挂载：form[data-np-editor]。整页是一张静态表单，没有 JS 也能保存；这里补（照 WordPress post.js / autosave.js）：
// - 自动保存：页面打开后每 60 秒看一眼，标题 / 正文 / 摘要比上次保存时变了才把整张表单 POST 到 data-np-autosave（只有已存在的内容才有）；
//   发出去时 [data-np-autosave-status] 写「草稿保存中…」、「发布」框的按钮暂时禁用，回来写服务端给的「草稿保存于 下午5:30:12。」。
//   代码视图里 Ctrl / ⌘ + S、点「预览」都会立刻保存一次。
//   区块编辑器挂上后在表单上标 data-np-autosave-owner="editor" 并自己只发区块树（阶段 7 第 9 周），这里就不发了；切到「纯文本」时恢复。
// - 浏览器里的备份（autosave.js 的 wp.autosave.local）：每 15 秒把标题 / 正文 / 摘要存进 sessionStorage（[data-np-local-backup] 给键），提交时也存；
//   打开页面时备份和页面上的不一样就滑出（200ms）那条「此文章在您浏览器中的备份与以下版本不同。」，点「恢复此备份」填回去，提示淡出（250ms）再收起（150ms）。
// - 「预览」[data-np-preview]：有改动时先自动保存，再在 np-preview-{id} 窗口里打开 ?autosave=1 的预览（先同步开好窗口，免得被拦）。
// - 提交：照 post.js，「发布」框里的按钮标成禁用（aria-disabled，值照常提交），点过的按钮旁边转圈，防止连点。
// - 正文模式切换：name=mode 的单选从「区块」切到「纯文本」时，纯文本框为空就用区块压成的文字填上（显示 / 隐藏由 CSS :has 处理）。
// - 固定链接行内编辑（[data-np-slug]）：「编辑」把显示态换成输入框（全选）；「确定」或回车：行上有 data-np-slug-sample（经典编辑器）时
//   POST 到那里拿干净、不重复的别名（WordPress 的 sample-permalink），写回输入框与显示态，焦点回「编辑」并播报「固定链接已保存」；没改就等于取消。
//   「取消」或 Esc 还原。新建时行先藏着（data-np-slug-pending），标题框失焦 200ms 后按标题问一次再露出来。
// - [data-np-dialog-close]：关掉最近的 <dialog>（服务端渲染的冲突对话框「取消」）。

import { __, sprintf } from "@netpress/i18n";

import { toText } from "../editor/model";
import { fadeTo, resetFade, slideDown, slideUp } from "./slide";
import { speak } from "./speak";
import { closestFrom } from "./util";

const FORM = "form[data-np-editor]";
const SLUG = "[data-np-slug]";

/** WordPress autosaveL10n.autosaveInterval：60 秒。 */
export const AUTOSAVE_INTERVAL = 60_000;

/** 本地备份的间隔（autosave.js 的 setInterval(save, 15000)）。 */
export const LOCAL_INTERVAL = 15_000;

let installed = false;
let timer: number | undefined;
let nextRun = 0;
let committedCompare: string | null = null;
let autosavedCompare: string | null = null;
let saving: Promise<boolean> | null = null;
let localTimer: number | undefined;
let localForm: HTMLFormElement | null = null;
let pendingBackup: LocalBackup | null = null;

/** 装上编辑页行为（幂等；事件委托装一次，换页后重新对齐本地备份与计时）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("input", onInput);
    document.addEventListener("change", onChange);
    document.addEventListener("click", onClick);
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("submit", onSubmit);
    document.addEventListener("focusout", onFocusOut);
  }

  adopt(document.querySelector<HTMLFormElement>(FORM));
}

/** 换了一张编辑表单（打开页面、增强导航换页）：从这一刻起算 60 秒，记下比较的起点，看一眼浏览器里的备份。 */
function adopt(form: HTMLFormElement | null): void {
  if (form === localForm) {
    return;
  }

  localForm = form;
  window.clearTimeout(timer);
  timer = undefined;
  window.clearInterval(localTimer);
  nextRun = Date.now() + AUTOSAVE_INTERVAL;
  committedCompare = form === null ? null : compareString(form);
  autosavedCompare = null;
  pendingBackup = null;
  if (form !== null) {
    checkLocal(form);
    localTimer = window.setInterval(() => saveLocal(form), LOCAL_INTERVAL);
  }
}

// ───────── 自动保存 ─────────

/** 比较用的串：标题、正文（经典 / 纯文本 / 区块）、摘要（autosave.js 的 getCompareString）。 */
export function compareString(form: HTMLFormElement): string {
  const data = new FormData(form);
  const keys = ["title", "content", "text", "body", "excerpt"];
  if (data.has("protectedBody")) keys.push("convertBody");
  return keys
    .map((key) => String(data.get(key) ?? ""))
    .join("::");
}

function onInput(event: Event): void {
  const form = closestFrom(event.target, FORM) as HTMLFormElement | null;
  if (
    form === null ||
    !form.hasAttribute("data-np-autosave") ||
    form.dataset["npAutosaveOwner"] === "editor"
  ) {
    return;
  }

  // 有改动才排一次：到 nextRun（打开页面 / 上次保存后 60 秒）时看一眼
  if (timer === undefined) {
    timer = window.setTimeout(
      () => {
        timer = undefined;
        void autosave(form);
      },
      Math.max(0, nextRun - Date.now()),
    );
  }
}

/** 立刻保存一次（Ctrl+S、预览）；等待在途请求后若内容仍有变化会再存一次。 */
export async function triggerSave(form: HTMLFormElement): Promise<boolean> {
  window.clearTimeout(timer);
  timer = undefined;
  while (true) {
    if (saving !== null) {
      const prevOk = await saving;
      if (compareString(form) === (autosavedCompare ?? committedCompare)) {
        return prevOk;
      }
      continue;
    }

    const ok = await autosave(form, true);
    if (!ok || compareString(form) === (autosavedCompare ?? committedCompare)) {
      return ok;
    }
  }
}

async function autosave(form: HTMLFormElement, force = false): Promise<boolean> {
  const url = form.getAttribute("data-np-autosave");
  if (
    url === null ||
    url.length === 0 ||
    form.dataset["npAutosaveOwner"] === "editor" ||
    form.dataset["npSubmitting"] !== undefined
  ) {
    return false;
  }

  if (saving !== null) {
    return saving;
  }

  // 没变就不存（定时检查时顺延到下一个 60 秒）
  const compare = compareString(form);
  const baseline = autosavedCompare ?? committedCompare;
  if (compare === baseline) {
    if (!force) {
      nextRun = Date.now() + AUTOSAVE_INTERVAL;
    }

    return true;
  }

  const status = form.querySelector<HTMLElement>("[data-np-autosave-status]");
  const run = async (): Promise<boolean> => {
    if (status !== null) {
      status.textContent = __("Editor.SavingDraft");
      status.hidden = false;
    }

    setButtonsDisabled(form, true);
    let ok = false;
    let message = __("Editor.AnErrorOccurredWhileSaving");
    try {
      const response = await fetch(url, {
        method: "POST",
        body: new FormData(form),
        headers: { Accept: "application/json" },
        credentials: "same-origin",
      });
      const result = (await response.json()) as {
        savedAt?: string;
        message?: string;
        error?: string;
      };
      if (response.ok) {
        ok = true;
        autosavedCompare = compare;
        message =
          result.message ??
          (result.savedAt !== undefined
            ? sprintf(__("Autosave.Autosaved"), result.savedAt)
            : message);
      } else if (typeof result.error === "string") {
        message = result.error;
      }
    } catch (error) {
      console.warn("自动保存失败", error); // i18n: ignore 开发诊断日志
    }

    if (status !== null) {
      status.textContent = message;
      status.hidden = false;
    }

    setButtonsDisabled(form, false);
    nextRun = Date.now() + AUTOSAVE_INTERVAL;
    return ok;
  };

  saving = run().finally(() => {
    saving = null;
  });
  return saving;
}

/** 「发布」框的按钮与预览：自动保存进行中、表单提交中都标成禁用（autosave-disable-buttons）。 */
function setButtonsDisabled(form: HTMLFormElement, disabled: boolean): void {
  for (const button of form.querySelectorAll<HTMLElement>(
    "[data-np-publish] button[type='submit'], [data-np-preview]",
  )) {
    if (disabled) {
      button.setAttribute("aria-disabled", "true");
    } else {
      button.removeAttribute("aria-disabled");
    }
  }
}

// ───────── 浏览器里的备份 ─────────

interface LocalBackup {
  title: string;
  content: string;
  excerpt: string;
  conversionVersion?: string;
  time: number;
}

function backupKey(form: HTMLFormElement): string | null {
  return (
    form.querySelector<HTMLElement>("[data-np-local-backup]")?.dataset["npLocalBackup"] ?? null
  );
}

function fields(form: HTMLFormElement): LocalBackup {
  const data = new FormData(form);
  return {
    title: String(data.get("title") ?? ""),
    content: String(data.get("content") ?? ""),
    excerpt: String(data.get("excerpt") ?? ""),
    ...(data.get("convertBody") === "1" ? { conversionVersion: String(data.get("version")) } : {}),
    time: Date.now(),
  };
}

/** 去掉空白后再比（autosave.js 的 compare）。 */
function same(a: string, b: string): boolean {
  const strip = (value: string): string => value.replace(/[\x20\t\r\n\f]+/g, "");
  return strip(a) === strip(b);
}

function readLocal(key: string): LocalBackup | null {
  try {
    const raw = sessionStorage.getItem(key);
    return raw === null ? null : (JSON.parse(raw) as LocalBackup);
  } catch {
    return null;
  }
}

function saveLocal(form: HTMLFormElement): void {
  const key = backupKey(form);
  // 待恢复提示仍在展示时不得用当前页面旧正文覆写 sessionStorage 中的备份。
  if (
    key === null ||
    pendingBackup !== null ||
    !form.isConnected ||
    form.dataset["npAutosaveOwner"] === "editor"
  ) {
    return;
  }

  const now = fields(form);
  const stored = readLocal(key);
  if (
    stored !== null &&
    same(stored.title, now.title) &&
    same(stored.content, now.content) &&
    same(stored.excerpt, now.excerpt) &&
    stored.conversionVersion === now.conversionVersion
  ) {
    return;
  }

  try {
    sessionStorage.setItem(key, JSON.stringify(now));
  } catch {
    // 存储不可用：不备份
  }
}

function checkLocal(form: HTMLFormElement): void {
  const key = backupKey(form);
  const notice = form.querySelector<HTMLElement>("[data-np-local-backup]");
  if (key === null || notice === null) {
    return;
  }

  const stored = readLocal(key);
  if (stored === null) {
    return;
  }

  const now = fields(form);
  if (
    same(stored.title, now.title) &&
    same(stored.content, now.content) &&
    same(stored.excerpt, now.excerpt) &&
    stored.conversionVersion === now.conversionVersion
  ) {
    // 和页面一样（保存成功了）：备份没用了
    try {
      sessionStorage.removeItem(key);
    } catch {
      // 忽略
    }

    return;
  }

  pendingBackup = stored;
  void slideDown(notice, 200);
}

function restoreLocal(form: HTMLFormElement, notice: HTMLElement): void {
  const key = backupKey(form);
  const stored = pendingBackup ?? (key === null ? null : readLocal(key));
  if (stored === null) {
    return;
  }

  pendingBackup = null;

  const title = form.querySelector<HTMLInputElement>("[name='title']");
  if (title !== null && title.value !== stored.title) {
    title.focus();
    title.value = stored.title;
    title.dispatchEvent(new Event("input", { bubbles: true }));
  }

  const excerpt = form.querySelector<HTMLTextAreaElement>("[name='excerpt']");
  if (excerpt !== null) {
    excerpt.value = stored.excerpt;
    excerpt.dispatchEvent(new Event("input", { bubbles: true }));
  }

  const conversion = form.querySelector<HTMLInputElement>("[name='convertBody']");
  if (conversion && stored.conversionVersion !== undefined && stored.conversionVersion === form.querySelector<HTMLInputElement>("[name='version']")?.value)
    conversion.checked = true;

  // 正文：先切到「代码」视图（可视化视图从文本框重新解析），再写回文本框
  form.querySelector<HTMLElement>("[data-np-classic-mode='html']")?.click();
  const content = form.querySelector<HTMLTextAreaElement>("textarea[name='content']");
  if (content !== null) {
    content.focus();
    content.value = stored.content;
    content.dispatchEvent(new Event("input", { bubbles: true }));
  }

  void fadeTo(notice, 250, 0).then(() =>
    slideUp(notice, 150).then(() => {
      resetFade(notice);
    }),
  );
}

// ───────── 提交、预览、快捷键 ─────────

function onSubmit(event: SubmitEvent): void {
  const form = closestFrom(event.target, FORM) as HTMLFormElement | null;
  if (form === null || event.defaultPrevented) {
    return;
  }

  window.clearTimeout(timer);
  timer = undefined;
  pendingBackup = null;
  saveLocal(form);
  form.dataset["npSubmitting"] = "";
  // 照 post.js：按钮全部标成禁用（值照常提交），点的那个旁边转圈
  setButtonsDisabled(form, true);
  const submitter = event.submitter;
  if (
    submitter !== null &&
    submitter.closest("[data-np-publish]") !== null &&
    submitter.parentElement?.querySelector(".pg-publish__spinner") == null
  ) {
    const spinner = document.createElement("span");
    spinner.className = "np-spinner pg-publish__spinner";
    spinner.setAttribute("aria-hidden", "true");
    submitter.before(spinner);
  }
}

function onKeyDown(event: KeyboardEvent): void {
  // 代码视图里 Ctrl / ⌘ + S：立刻自动保存，不弹浏览器的「另存为」（post.js）
  if (
    (event.key === "s" || event.key === "S") &&
    (event.ctrlKey || event.metaKey) &&
    !event.shiftKey &&
    !event.altKey
  ) {
    const area = closestFrom(event.target, "textarea[name='content']");
    const form = area === null ? null : (closestFrom(area, FORM) as HTMLFormElement | null);
    if (form !== null) {
      event.preventDefault();
      void triggerSave(form);
      return;
    }
  }

  if (event.isComposing || (event.key !== "Enter" && event.key !== "Escape")) {
    return;
  }

  const input = closestFrom(event.target, "[data-np-slug-field] input");
  if (input === null) {
    return;
  }

  // 回车别提交整张表单：等同「确定」；Esc 等同「取消」
  event.preventDefault();
  if (event.key === "Enter") {
    void confirmSlug(input);
  } else {
    closeSlug(input, null);
  }
}

function onChange(event: Event): void {
  const target = event.target;
  if (
    !(target instanceof HTMLInputElement) ||
    target.name !== "mode" ||
    target.value !== "text" ||
    !target.checked
  ) {
    return;
  }

  const form = closestFrom(target, FORM) as HTMLFormElement | null;
  if (form === null) {
    return;
  }

  const text = form.querySelector<HTMLTextAreaElement>("textarea[name='text']");
  const body = form.querySelector<HTMLTextAreaElement>("textarea[name='body']");
  if (
    text !== null &&
    body !== null &&
    text.value.trim().length === 0 &&
    body.value.trim().length > 0
  ) {
    text.value = toText(body.value);
  }

  text?.focus();
}

function onClick(event: MouseEvent): void {
  // 禁用中的「发布」框按钮与预览：不响应（post.js 的 .disabled）
  const blocked = closestFrom(
    event.target,
    "[data-np-publish] button[aria-disabled='true'], [data-np-preview][aria-disabled='true']",
  );
  if (blocked !== null) {
    event.preventDefault();
    event.stopPropagation();
    return;
  }

  const preview = closestFrom<HTMLAnchorElement>(event.target, "a[data-np-preview]");
  if (
    preview !== null &&
    event.button === 0 &&
    !event.ctrlKey &&
    !event.metaKey &&
    !event.shiftKey
  ) {
    const form = closestFrom(preview, FORM) as HTMLFormElement | null;
    if (
      form !== null &&
      form.hasAttribute("data-np-autosave") &&
      form.dataset["npAutosaveOwner"] !== "editor"
    ) {
      const current = compareString(form);
      if (current !== committedCompare) {
        event.preventDefault();
        const target = preview.target.length > 0 ? preview.target : "_blank";
        const url = preview.href + (preview.href.includes("?") ? "&" : "?") + "autosave=1";
        if (current === autosavedCompare) {
          window.open(url, target);
          return;
        }

        const win = window.open("", target);
        void triggerSave(form).then((ok) => {
          if (ok && compareString(form) === autosavedCompare) {
            if (win !== null) {
              if (!win.closed) {
                win.location.href = url;
              }
            } else {
              window.open(url, target);
            }
            return;
          }

          win?.close();
          const status = form.querySelector<HTMLElement>("[data-np-autosave-status]");
          if (status !== null && status.textContent) {
            speak(status.textContent, "assertive");
          }
        });
      }
    }

    return;
  }

  const dismissBackup = closestFrom(
    event.target,
    "[data-np-local-backup] [data-np-dismiss-button]",
  );
  if (dismissBackup !== null) {
    const form = closestFrom(dismissBackup, FORM) as HTMLFormElement | null;
    const key = form === null ? null : backupKey(form);
    pendingBackup = null;
    if (key !== null) {
      try {
        sessionStorage.removeItem(key);
      } catch {
        // 忽略
      }
    }
  }

  const restore = closestFrom(event.target, "[data-np-restore-backup]");
  if (restore !== null) {
    event.preventDefault();
    const notice = restore.closest<HTMLElement>("[data-np-local-backup]");
    const form = closestFrom(restore, FORM) as HTMLFormElement | null;
    if (notice !== null && form !== null) {
      restoreLocal(form, notice);
    }

    return;
  }

  const slugEdit = closestFrom(event.target, "[data-np-slug-edit]");
  if (slugEdit !== null) {
    event.preventDefault();
    openSlug(slugEdit);
    return;
  }

  const slugOk = closestFrom(event.target, "[data-np-slug-ok]");
  if (slugOk !== null) {
    event.preventDefault();
    void confirmSlug(slugOk);
    return;
  }

  const slugCancel = closestFrom(event.target, "[data-np-slug-cancel]");
  if (slugCancel !== null) {
    event.preventDefault();
    closeSlug(slugCancel, null);
    return;
  }

  const close = closestFrom(event.target, "[data-np-dialog-close]");
  if (close !== null) {
    const dialog = closestFrom(close, "dialog") as HTMLDialogElement | null;
    if (dialog !== null) {
      event.preventDefault();
      dialog.close();
      (dialog.parentElement?.matches("[data-np-scrim]")
        ? dialog.parentElement
        : null
      )?.setAttribute("hidden", "");
    }
  }
}

// ───────── 固定链接 ─────────

/** 永久链接行里的几块。 */
interface SlugParts {
  row: HTMLElement;
  view: HTMLElement;
  field: HTMLElement;
  input: HTMLInputElement;
}

function slugParts(from: Element): SlugParts | null {
  const row = from.closest<HTMLElement>(SLUG);
  const view = row?.querySelector<HTMLElement>("[data-np-slug-view]") ?? null;
  const field = row?.querySelector<HTMLElement>("[data-np-slug-field]") ?? null;
  const input = field?.querySelector<HTMLInputElement>("input") ?? null;
  return row && view && field && input ? { row, view, field, input } : null;
}

function openSlug(from: Element): void {
  const parts = slugParts(from);
  if (parts === null) {
    return;
  }

  // 新建时按标题问来的别名只是显示着（保存时服务端照标题生成）；打开编辑时先填进去（post.js 用 #editable-post-name-full）
  const sampled = parts.row.dataset["npSlugSampled"];
  if (parts.input.value.length === 0 && sampled !== undefined) {
    parts.input.value = sampled;
  }

  parts.input.dataset["npSlugWas"] = parts.input.value;
  parts.view.hidden = true;
  parts.field.hidden = false;
  parts.input.focus();
  parts.input.select();
}

/** 问服务端要干净、不重复的别名（sample-permalink）；失败给 null。 */
async function sample(row: HTMLElement, slug: string, title: string): Promise<string | null> {
  const url = row.dataset["npSlugSample"];
  const form = closestFrom(row, FORM) as HTMLFormElement | null;
  if (url === undefined || url.length === 0 || form === null) {
    return null;
  }

  const data = new FormData();
  data.append("type", String(new FormData(form).get("type") ?? ""));
  data.append("id", String(new FormData(form).get("id") ?? ""));
  data.append("slug", slug);
  data.append("title", title);
  const token = form.querySelector<HTMLInputElement>(
    "input[name='__RequestVerificationToken']",
  )?.value;
  if (token !== undefined) {
    data.append("__RequestVerificationToken", token);
  }

  try {
    const response = await fetch(url, {
      method: "POST",
      body: data,
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    if (!response.ok) {
      return null;
    }

    const result = (await response.json()) as { slug?: string };
    return typeof result.slug === "string" ? result.slug : null;
  } catch {
    return null;
  }
}

/** 「确定」：有 data-np-slug-sample 就先问服务端；没改就当取消（post.js editPermalink 的 save）。 */
async function confirmSlug(from: Element): Promise<void> {
  const parts = slugParts(from);
  if (parts === null) {
    return;
  }

  const typed = parts.input.value.trim();
  const was = parts.input.dataset["npSlugWas"] ?? parts.input.value;
  if (parts.row.dataset["npSlugSample"] === undefined) {
    closeSlug(from, typed);
    return;
  }

  if (typed === was) {
    closeSlug(from, null);
    return;
  }

  const title =
    (closestFrom(parts.row, FORM) as HTMLFormElement | null)?.querySelector<HTMLInputElement>(
      "[name='title']",
    )?.value ?? "";
  const clean = await sample(parts.row, typed, title);
  closeSlug(from, clean ?? typed);
  speak(__("Editor.PermalinkSaved"));
}

/** 收起编辑态：value 为 null 时还原成打开前的别名，否则写回这个值。 */
function closeSlug(from: Element, value: string | null): void {
  const parts = slugParts(from);
  if (parts === null) {
    return;
  }

  const { row, view, field, input } = parts;
  const was = input.dataset["npSlugWas"] ?? input.value;
  const next = value ?? was;
  if (input.value !== next) {
    input.value = next;
    input.dispatchEvent(new Event("input", { bubbles: true }));
  }

  const text = row.querySelector<HTMLElement>("[data-np-slug-text]");
  if (text !== null) {
    text.textContent = next.length > 0 ? next : (text.dataset["npSlugEmpty"] ?? "");
  }

  field.hidden = true;
  view.hidden = false;
  row.querySelector<HTMLElement>("[data-np-slug-edit]")?.focus();
}

/** 新建：标题框失焦（不是为了提交）200ms 后，按标题问一次固定链接，露出那一行（post.js 的 #title blur → 自动草稿 → sample-permalink）。 */
function onFocusOut(event: FocusEvent): void {
  const title = event.target;
  if (
    !(title instanceof HTMLInputElement) ||
    title.name !== "title" ||
    title.value.trim().length === 0
  ) {
    return;
  }

  const form = closestFrom(title, FORM) as HTMLFormElement | null;
  const row = form?.querySelector<HTMLElement>("[data-np-slug][data-np-slug-pending]") ?? null;
  if (form === null || row === null) {
    return;
  }

  window.setTimeout(() => {
    if (form.dataset["npSubmitting"] !== undefined || !row.hasAttribute("data-np-slug-pending")) {
      return;
    }

    void sample(row, "", title.value).then((slug) => {
      if (slug === null || slug.length === 0 || !row.hasAttribute("data-np-slug-pending")) {
        return;
      }

      const text = row.querySelector<HTMLElement>("[data-np-slug-text]");
      if (text !== null) {
        text.textContent = slug;
      }

      row.dataset["npSlugSampled"] = slug;
      row.removeAttribute("data-np-slug-pending");
      row.hidden = false;
    });
  }, 200);
}

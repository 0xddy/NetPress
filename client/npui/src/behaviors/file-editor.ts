// 模板编辑器（照 WordPress theme-plugin-editor.js）。
// - [data-np-file-warning="键"]（服务端渲染、hidden）：第一次来时弹「小心！」对话框（挪到 body 末尾、背后内容 aria-hidden、焦点在「返回」、
//   Tab 在两个按钮间循环、1 秒后读屏播报全文）；点「我明白」记进 localStorage、以后不再弹（WordPress 记在用户的 dismissed_wp_pointers 里）。
// - form[data-np-file-editor]：「更新文件」与 Ctrl / ⌘ + S 都拦下来 Ajax 保存（data-np-save-url），保存中按钮旁转圈、代码框只读；
//   结果在 [data-np-file-notices] 里出一条提示（slideDown('fast')；同一种只留一条），成功的那条在再次改动时 slideUp 收起；
//   改过没存时离开页面要确认（leave.ts 的 data-np-confirm-leave）。保存后用新页面换掉标题行、文件树与「上次保存」那几块。
// - 行号：[data-np-gutter] 跟着内容的行数重画，代码框滚动时一起滚。

import { __, sprintf } from "@netpress/i18n";

import { swap } from "./live-search";
import { slideDown, slideUp } from "./slide";
import { speak } from "./speak";
import { make, readList, writeList } from "./util";

const DISMISSED = "np.dismissed";

let installed = false;

/** 装上（幂等）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("submit", onSubmit, true);
    document.addEventListener("input", onInput);
    document.addEventListener("keydown", onKeyDown);
  }

  for (const warning of document.querySelectorAll<HTMLElement>("[data-np-file-warning]")) {
    showWarning(warning);
  }

  for (const area of document.querySelectorAll<HTMLTextAreaElement>(
    "form[data-np-file-editor] textarea",
  )) {
    syncGutter(area);
    if (!area.hasAttribute("data-np-gutter-ready")) {
      area.setAttribute("data-np-gutter-ready", "");
      area.addEventListener("scroll", () => syncScroll(area));
    }
  }
}

// ── 第一次来时的警告 ──

function showWarning(warning: HTMLElement): void {
  const key = warning.dataset["npFileWarning"] ?? "";
  if (warning.dataset["npShown"] === "1") {
    return;
  }

  if (key.length === 0 || readList(DISMISSED).includes(key)) {
    warning.remove();
    return;
  }

  warning.dataset["npShown"] = "1";
  const app =
    document.querySelector<HTMLElement>(".np-app") ??
    document.querySelector<HTMLElement>("body > div");
  document.body.append(warning);
  app?.setAttribute("aria-hidden", "true");
  document.body.classList.add("np-modal-open");
  warning.hidden = false;
  const buttons = [...warning.querySelectorAll<HTMLElement>("a[href], button")];
  warning.querySelector<HTMLElement>("[data-np-file-warning-back]")?.focus();
  warning.addEventListener("keydown", (event) => {
    if (event.key !== "Tab" || buttons.length === 0) {
      return;
    }

    const first = buttons[0]!;
    const last = buttons[buttons.length - 1]!;
    if (!event.shiftKey && document.activeElement === last) {
      event.preventDefault();
      first.focus();
    } else if (event.shiftKey && document.activeElement === first) {
      event.preventDefault();
      last.focus();
    }
  });
  warning.querySelector("[data-np-file-warning-dismiss]")?.addEventListener("click", () => {
    const kept = readList(DISMISSED).filter((value) => value !== key);
    kept.push(key);
    writeList(DISMISSED, kept, 100);
    warning.remove();
    app?.removeAttribute("aria-hidden");
    document.body.classList.remove("np-modal-open");
  });
  // 有的读屏要等一会儿才读得出来（WordPress 延迟 1 秒播报）
  const message = warning.querySelector("[data-np-file-warning-message]")?.textContent ?? "";
  window.setTimeout(() => speak(message.replace(/\s+/g, " "), "assertive"), 1000);
}

// ── 行号 ──

function lineCount(text: string): number {
  return text.length === 0 ? 1 : text.split("\n").length;
}

/** 行号跟着内容走：数字画到 max(行数, 可见行数)。 */
export function syncGutter(area: HTMLTextAreaElement): void {
  const gutter = area.closest("form")?.querySelector<HTMLElement>("[data-np-gutter]");
  if (gutter === null || gutter === undefined) {
    return;
  }

  // 文本域跟着内容长高（最多 60 行，和服务端给的 rows 上限一致），再多就在框里滚
  const count = lineCount(area.value);
  if (count > area.rows && area.rows < 60) {
    area.rows = Math.min(count, 60);
  }

  const lines = Math.max(count, area.rows);
  if (gutter.childElementCount === 0 && gutter.textContent?.split("\n").length === lines) {
    return;
  }

  gutter.textContent = Array.from({ length: lines }, (_, i) => String(i + 1)).join("\n");
  syncScroll(area);
}

function syncScroll(area: HTMLTextAreaElement): void {
  const gutter = area.closest("form")?.querySelector<HTMLElement>("[data-np-gutter]");
  if (gutter !== null && gutter !== undefined) {
    gutter.scrollTop = area.scrollTop;
  }
}

// ── 提示 ──

const notices = new WeakMap<HTMLElement, Map<string, HTMLElement>>();

function noticesOf(container: HTMLElement): Map<string, HTMLElement> {
  let map = notices.get(container);
  if (map === undefined) {
    map = new Map();
    notices.set(container, map);
  }

  return map;
}

/** 收起并拿掉某一种提示（slideUp('fast')）。 */
function removeNotice(container: HTMLElement, code: string): void {
  const map = noticesOf(container);
  const notice = map.get(code);
  if (notice === undefined) {
    return;
  }

  map.delete(code);
  void slideUp(notice, 200, (el) => el.remove());
}

/** 加一条提示（同一种只留一条），slideDown('fast') 出来，读屏读它的话。 */
function addNotice(
  container: HTMLElement,
  code: string,
  tone: "success" | "danger" | "warning",
  message: string,
  issues: readonly Issue[] = [],
): HTMLElement {
  removeNotice(container, code);
  const notice = make("div", `np-banner np-banner--${tone} pg-templates__notice`);
  notice.setAttribute("role", tone === "danger" ? "alert" : "status");
  const body = make("div", "np-banner__body");
  body.append(make("p", "np-banner__text", message));
  if (issues.length > 0) {
    const list = make("ul", "pg-templates__issues pg-templates__issues--inline");
    for (const issue of issues) {
      const item = make("li", "pg-templates__issue");
      item.append(
        make(
          "span",
          `pg-templates__level ${tone === "danger" ? "is-error" : "is-warning"}`,
          tone === "danger" ? __("Fileeditor.Errors") : __("Fileeditor.Warning"),
        ),
        make(
          "span",
          "pg-templates__line",
          issue.line === null || issue.line === undefined
            ? "—"
            : sprintf(__("Fileeditor.Line"), issue.line),
        ),
        make("span", undefined, issue.message),
      );
      list.append(item);
    }

    body.append(list);
  }

  const close = make("button", "np-icon-btn np-icon-btn--sm np-banner__close");
  close.type = "button";
  close.setAttribute("aria-label", __("Account.DismissThisNotice"));
  close.innerHTML =
    '<svg data-icon="close" width="16" height="16" viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="M6 6l12 12M18 6L6 18"></path></svg>';
  close.addEventListener("click", () => removeNotice(container, code));
  notice.append(body, close);
  notice.hidden = true;
  container.append(notice);
  noticesOf(container).set(code, notice);
  speak(message);
  void slideDown(notice, 200);
  return notice;
}

// ── 保存 ──

interface Issue {
  line?: number | null;
  message: string;
}

interface SaveResponse {
  success: boolean;
  message?: string;
  error?: string;
  errors?: Issue[];
  warnings?: Issue[];
}

const saving = new WeakSet<HTMLFormElement>();
let lastCode: string | null = null;

function onInput(event: Event): void {
  const area = event.target;
  if (!(area instanceof HTMLTextAreaElement)) {
    return;
  }

  const form = area.closest<HTMLFormElement>("form[data-np-file-editor]");
  if (form === null) {
    return;
  }

  syncGutter(area);
  // 改了就收起「文件修改成功。」（WordPress onChange → removeNotice('file_saved')）
  const container = form.querySelector<HTMLElement>("[data-np-file-notices]");
  if (container !== null) {
    removeNotice(container, "file_saved");
  }
}

function onKeyDown(event: KeyboardEvent): void {
  if (!(event.ctrlKey || event.metaKey) || event.altKey || event.key.toLowerCase() !== "s") {
    return;
  }

  const form = document.querySelector<HTMLFormElement>("form[data-np-file-editor]");
  if (form === null) {
    return;
  }

  event.preventDefault();
  form.requestSubmit();
}

function onSubmit(event: SubmitEvent): void {
  const form = event.target;
  if (!(form instanceof HTMLFormElement) || !form.hasAttribute("data-np-file-editor")) {
    return;
  }

  const url = form.dataset["npSaveUrl"];
  if (url === undefined) {
    return;
  }

  event.preventDefault();
  if (!saving.has(form)) {
    void save(form, url);
  }
}

async function save(form: HTMLFormElement, url: string): Promise<void> {
  const container = form.querySelector<HTMLElement>("[data-np-file-notices]");
  const area = form.querySelector<HTMLTextAreaElement>("textarea");
  const spinner = form.querySelector<HTMLElement>("[data-np-file-spinner]");
  if (container === null || area === null) {
    return;
  }

  saving.add(form);
  area.readOnly = true;
  spinner?.classList.add("is-active");
  // 先收起上一次保存的提示
  if (lastCode !== null) {
    removeNotice(container, lastCode);
  }

  const data = new FormData(form);
  let body: SaveResponse;
  try {
    const response = await fetch(new URL(url, location.href), {
      method: "POST",
      body: data,
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    body = (response.headers.get("content-type") ?? "").includes("json")
      ? ((await response.json()) as SaveResponse)
      : { success: false };
  } catch {
    body = { success: false };
  }

  saving.delete(form);
  area.readOnly = false;
  spinner?.classList.remove("is-active");
  const errors = body.errors ?? [];
  if (body.success) {
    lastCode = "file_saved";
    addNotice(
      container,
      "file_saved",
      "success",
      body.message ?? __("Fileeditor.FileEditedSuccessfully"),
    );
    if ((body.warnings ?? []).length > 0) {
      addNotice(
        container,
        "warnings",
        "warning",
        sprintf(__("Fileeditor.Warnings"), body.warnings!.length),
        body.warnings,
      );
    } else {
      removeNotice(container, "warnings");
    }

    form.removeAttribute("data-np-dirty");
    await refresh(form);
    return;
  }

  // 没存上：仍算有未保存的改动
  form.setAttribute("data-np-dirty", "");
  if (errors.length > 0) {
    lastCode = "lint_errors";
    addNotice(
      container,
      "lint_errors",
      "danger",
      sprintf(__("Fileeditor.ErrorsThatMustBeFixedBeforeYouCanUpdateThis"), errors.length),
      errors,
    );
    const first = errors.find((e) => typeof e.line === "number");
    if (first !== undefined && typeof first.line === "number") {
      moveToLine(area, first.line);
    }

    return;
  }

  lastCode = "save_error";
  addNotice(
    container,
    "save_error",
    "danger",
    body.error ?? __("Fileeditor.AnErrorOccurredWhileSavingYourChangesPleaseTryAgain"),
  );
}

/** 把光标放到某一行开头（WordPress 有校验错误时 setCursor 到第一处）。 */
function moveToLine(area: HTMLTextAreaElement, line: number): void {
  const lines = area.value.split("\n");
  const offset = lines
    .slice(0, Math.max(0, line - 1))
    .reduce((sum, text) => sum + text.length + 1, 0);
  area.focus();
  area.setSelectionRange(offset, offset);
}

/** 保存后取回这一页，换掉标题行、文件树与「上次保存」（覆盖中、版本号、还原链接这些服务端说了算的）。 */
async function refresh(form: HTMLFormElement): Promise<void> {
  const parts = (form.dataset["npRefresh"] ?? "").split("|").filter((s) => s.length > 0);
  if (parts.length === 0) {
    return;
  }

  try {
    const response = await fetch(location.href, {
      credentials: "same-origin",
      headers: { Accept: "text/html" },
    });
    swap(new DOMParser().parseFromString(await response.text(), "text/html"), parts);
  } catch {
    // 换不了就算了：内容已经存上
  }
}

/** 测试用：当前表单是否在保存中。 */
export function isSaving(form: HTMLFormElement): boolean {
  return saving.has(form);
}

/** 测试用：读出某个提示容器里现在的提示文字。 */
export function noticeTexts(container: HTMLElement): string[] {
  return [...noticesOf(container).values()].map(
    (n) => n.querySelector(".np-banner__text")?.textContent ?? "",
  );
}

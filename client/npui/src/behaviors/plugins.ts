// 插件列表（照 WordPress plugins.php + updates.js）的 Ajax 动作，就地完成、不整页刷新；没有脚本时按钮与链接照常提交 / 跳转。
// 挂载（都在 #np-plugin-actions 这张隐藏表单所在的页面上，请求带着它的防伪令牌 POST 到它的 action，加 ajax=1，回 JSON）：
// - [data-np-plugin-update="id"]（「立即更新」）：行下的提示变成「正在更新…」（图标转圈、管理栏的更新图标也转），
//   成功「已更新！」（行里的版本号换成新的、更新计数减一）、失败「更新失败：原因」；读屏播报。
// - [data-np-plugin-delete="id"]（「删除」）：confirm「您确定要删除 X 及其数据吗？」→ 链接变「删除中…」→ 成功后整行红底、350ms 淡出，
//   换成一行「X 被成功删除。」，视图计数减一；失败在行下出一条错误提示。data-np-delete-data="1" 连数据一起删、data-np-version 只删这个版本。
// - [data-np-auto-update="id"]（「启用 / 禁用自动更新」）：标签变「正在启用… / 正在禁用…」并露出转圈图标，成功后翻过来，失败在格子里出错误提示。
// - 批量操作选「更新」「删除」：勾选的逐个排进队列（一次只跑一个，同 wp.updates.queue），更新做完在标题下出汇总提示（失败的可展开详情）。
// 队列里还有活时离开页面，浏览器会先问一句（beforeunload）。

import { __, sprintf } from "@netpress/i18n";

import { fadeOut, scrollToTop } from "./slide";
import { speak } from "./speak";
import { closestFrom, make } from "./util";

/** 动作端点回的 JSON（PluginActionResponse）。 */
export interface PluginResponse {
  success: boolean;
  message?: string;
  error?: string;
  plugin?: string;
  pluginName?: string;
  oldVersion?: string;
  newVersion?: string;
  observationUntil?: string;
  autoUpdate?: boolean;
  canForce?: boolean;
}

const FORM_ID = "np-plugin-actions";
const DELETED_COLOR = "--npa-row-deleted";

let installed = false;
let chain: Promise<unknown> = Promise.resolve();
let pending = 0;
let updating = 0;

/** 装上（幂等，全靠事件委托）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("click", onClick, true);
  document.addEventListener("keydown", onKeyDown);
  window.addEventListener("beforeunload", onBeforeUnload);
}

/** 正在跑或排着的 Ajax 动作数。 */
export function busy(): number {
  return pending;
}

/** 排进队列：一次只跑一个（同 wp.updates.ajaxLocked + queue）。 */
export function enqueue<T>(job: () => Promise<T>): Promise<T> {
  pending++;
  const run = chain.then(job, job);
  chain = run
    .catch(() => undefined)
    .finally(() => {
      pending--;
    });
  return run;
}

/** 用某张表单（缺省 #np-plugin-actions）的防伪令牌与地址，POST 一个动作，回 JSON。 */
export async function post(
  fields: Record<string, string>,
  formId = FORM_ID,
): Promise<PluginResponse> {
  const form = document.getElementById(formId);
  if (!(form instanceof HTMLFormElement)) {
    return { success: false, error: __("Plugininstall.TheRequestCouldNotBeCompleted") };
  }

  const data = new FormData();
  for (const input of form.querySelectorAll<HTMLInputElement>("input[type='hidden']")) {
    data.set(input.name, input.value);
  }

  for (const [key, value] of Object.entries(fields)) {
    data.set(key, value);
  }

  data.set("ajax", "1");
  try {
    // 用 getAttribute：表单上挂着 name="action" 的按钮，form.action 会被它们顶掉
    const url = new URL(form.getAttribute("action") ?? location.pathname, location.href);
    const response = await fetch(url, {
      method: "POST",
      body: data,
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    const type = response.headers.get("content-type") ?? "";
    if (!type.includes("json")) {
      return { success: false, error: __("Plugininstall.TheRequestCouldNotBeCompleted") };
    }

    const body = (await response.json()) as PluginResponse;
    return body.success
      ? body
      : {
          ...body,
          success: false,
          error: body.error ?? __("Plugininstall.TheRequestCouldNotBeCompleted"),
        };
  } catch {
    return { success: false, error: __("Plugininstall.TheRequestCouldNotBeCompleted") };
  }
}

function onBeforeUnload(event: BeforeUnloadEvent): void {
  if (pending > 0) {
    // 「如果您离开此页，插件更新或不会完成。」——现代浏览器只显示自己的说法
    event.preventDefault();
  }
}

function onKeyDown(event: KeyboardEvent): void {
  // 空格按在「启用自动更新」上不要滚页面（WordPress 5.5）
  if (
    event.key === " " &&
    closestFrom(event.target, "[data-np-auto-update]") !== null &&
    !(event.target instanceof HTMLButtonElement)
  ) {
    event.preventDefault();
  }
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

  const update = closestFrom(event.target, "[data-np-plugin-update]");
  const updateId = update?.dataset["npPluginUpdate"] ?? "";
  // 本页上有这个插件的「有新版本」提示行才就地更新（插件列表、列表上开的详情窗）；独立的详情页照常整页提交
  if (update !== null && updateMessage(updateId) !== null) {
    event.preventDefault();
    event.stopPropagation();
    void updatePlugin(
      updateId,
      update.closest("[data-np-plugin-row]") === null && update.closest("tr") === null
        ? update
        : null,
    );
    return;
  }

  const remove = closestFrom(event.target, "[data-np-plugin-delete]");
  if (remove !== null) {
    event.preventDefault();
    event.stopPropagation();
    deletePlugin(remove);
    return;
  }

  const auto = closestFrom(event.target, "[data-np-auto-update]");
  if (auto !== null) {
    event.preventDefault();
    event.stopPropagation();
    void toggleAutoUpdate(auto);
    return;
  }

  const apply = closestFrom<HTMLButtonElement>(event.target, "[data-np-bulk-apply]");
  if (apply !== null && apply.form?.id === FORM_ID) {
    bulk(event, apply);
  }
}

/** 一个插件的主行（不是提示行、不是别的版本那一行）。 */
function mainRow(id: string): HTMLTableRowElement | null {
  return document.querySelector<HTMLTableRowElement>(
    `tr[data-plugin="${CSS.escape(id)}"]:not([data-plugin-notice]):not([data-plugin-other])`,
  );
}

function nameOf(id: string): string {
  return mainRow(id)?.dataset["name"] ?? id;
}

function updateMessage(id: string): HTMLElement | null {
  return document.querySelector<HTMLElement>(
    `tr[data-plugin="${CSS.escape(id)}"] [data-np-update-message]`,
  );
}

function setNotice(
  notice: HTMLElement,
  tone: "warning" | "success" | "error",
  state: string | null,
  text: string,
  label: string | null,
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

  const p = notice.querySelector("p");
  const slot = notice.querySelector<HTMLElement>("[data-np-notice-text]") ?? p;
  if (slot !== null) {
    slot.textContent = text;
  }

  if (p !== null) {
    if (label === null) {
      p.removeAttribute("aria-label");
    } else {
      p.setAttribute("aria-label", label);
    }
  }
}

function adminBarUpdates(): HTMLElement | null {
  return document.querySelector<HTMLElement>(".np-ab__item--updates");
}

/** 标记一次进行中的插件更新（用于驱动顶部管理栏更新图标旋转）。 */
export function beginUpdating(): void {
  updating++;
  adminBarUpdates()?.classList.add("is-spinning");
}

/** 结束一次进行中的插件更新。 */
export function endUpdating(): void {
  updating = Math.max(0, updating - 1);
  if (updating === 0) {
    adminBarUpdates()?.classList.remove("is-spinning");
  }
}

/** 更新数减一（管理栏、视图「有更新」；同 wp.updates.decrementCount）。 */
export function decrementUpdates(): void {
  const bar = adminBarUpdates();
  const label = bar?.querySelector(".np-ab__label");
  if (bar !== null && label !== null && label !== undefined) {
    const next = Math.max(0, (Number(label.textContent) || 0) - 1);
    if (next === 0) {
      bar.remove();
    } else {
      label.textContent = String(next);
      const sr = bar.querySelector(".np-sr");
      if (sr !== null) {
        sr.textContent = sprintf(__("Plugins.PluginUpdates"), next);
      }
    }
  }

  changeViewCount("updates", -1);
}

/** 视图链接的计数加减（filter=key；key 为空是「全部」）；减到 0 的视图去掉（同 WordPress）。 */
export function changeViewCount(key: string, delta: number): void {
  for (const link of document.querySelectorAll<HTMLAnchorElement>(".np-views a")) {
    const filter = new URL(link.href, location.href).searchParams.get("filter") ?? "";
    if (filter !== key) {
      continue;
    }

    const count = link.querySelector(".np-views__count");
    if (count === null) {
      continue;
    }

    const next = Math.max(0, (Number(count.textContent?.replace(/\D+/g, "")) || 0) + delta);
    if (next === 0 && key.length > 0) {
      link.closest("li")?.remove();
    } else {
      count.textContent = sprintf(__("Comments.Label"), next);
    }
  }
}

/** 详情窗底部的「更新到 x」按钮跟着行里的提示变（WordPress #plugin-information-footer 的 .update-now）。 */
function setFooterButton(
  button: HTMLElement | null,
  state: "is-updating" | "is-updated" | "is-failed",
  text: string,
): void {
  if (button === null) {
    return;
  }

  button.classList.remove("is-updating", "is-updated", "is-failed");
  button.classList.add(state);
  button.textContent = text;
  if (state === "is-updated" && button instanceof HTMLButtonElement) {
    button.disabled = true;
  }
}

/**
 * 更新一个插件。单独点「立即更新」时提示马上变「正在更新…」，请求排进队列；
 * 批量更新（queued）照 wp.updates.queue：轮到这一项时才变「正在更新…」，之前那一行只标 is-enqueued。
 */
async function updatePlugin(
  id: string,
  footer: HTMLElement | null = null,
  queued = false,
): Promise<void> {
  const notice = updateMessage(id);
  if (
    id.length === 0 ||
    notice === null ||
    notice.classList.contains("is-updating") ||
    notice.classList.contains("is-updated") ||
    notice.classList.contains("is-enqueued")
  ) {
    return;
  }

  const name = nameOf(id);
  const start = (): void => {
    notice.classList.remove("is-enqueued");
    setFooterButton(footer, "is-updating", __("Plugins.Updating"));
    setNotice(
      notice,
      "warning",
      "is-updating",
      __("Plugins.Updating"),
      sprintf(__("Plugins.UpdatingNamed"), name),
    );
    adminBarUpdates()?.classList.add("is-spinning");
  };

  updating++;
  let body: PluginResponse;
  if (queued) {
    notice.classList.add("is-enqueued");
    body = await enqueue(() => {
      start();
      return post({ action: `update:${id}` });
    });
  } else {
    start();
    body = await enqueue(() => post({ action: `update:${id}` }));
  }

  updating--;
  if (updating === 0) {
    adminBarUpdates()?.classList.remove("is-spinning");
  }

  if (body.success) {
    setNotice(
      notice,
      "success",
      "is-updated",
      __("Plugins.Updated"),
      sprintf(__("Plugins.UpdatedSuccessfully"), body.pluginName ?? name),
    );
    setFooterButton(footer, "is-updated", __("Plugins.Updated"));
    const version = mainRow(id)?.querySelector("[data-np-plugin-version]");
    if (version !== null && version !== undefined && body.newVersion !== undefined) {
      version.textContent = body.newVersion;
    }

    if (body.observationUntil !== undefined) {
      observationRow(id, body.observationUntil);
    }

    speak(__("Plugins.UpdateCompletedSuccessfully"));
    decrementUpdates();
    document.dispatchEvent(
      new CustomEvent("np:plugin-update", { detail: { ...body, plugin: id } }),
    );
  } else {
    const message = sprintf(
      __("Errors.UpdateFailedWithReason"),
      body.error ?? __("Plugininstall.TheRequestCouldNotBeCompleted"),
    );
    setNotice(
      notice,
      "error",
      null,
      message,
      sprintf(__("Plugins.UpdateFailedFor"), body.pluginName ?? name),
    );
    setFooterButton(footer, "is-failed", __("Plugins.UpdateFailed"));
    speak(message, "assertive");
    document.dispatchEvent(
      new CustomEvent("np:plugin-update", { detail: { ...body, plugin: id } }),
    );
  }
}

/** 更新后的观察期（NetPress 特有）：照服务端渲染的那一行补上。 */
function observationRow(id: string, until: string): void {
  const rows = document.querySelectorAll<HTMLTableRowElement>(
    `tr[data-plugin="${CSS.escape(id)}"][data-plugin-notice]`,
  );
  const last = rows.length > 0 ? rows[rows.length - 1] : mainRow(id);
  if (
    last === null ||
    last === undefined ||
    document.querySelector(
      `tr[data-plugin="${CSS.escape(id)}"][data-plugin-notice="observation"]`,
    ) !== null
  ) {
    return;
  }

  const row = noticeRow(
    id,
    "observation",
    "info",
    sprintf(__("Plugins.JustUpdatedUnderObservationUntilIfErrorsOccurDuringThat"), until),
  );
  row.className = last.className.includes("is-active")
    ? "pg-plugins__update is-active"
    : "pg-plugins__update";
  last.after(row);
  mainRow(id)?.classList.add("has-notice");
}

function noticeRow(id: string, kind: string, tone: string, text: string): HTMLTableRowElement {
  const row = make("tr", "pg-plugins__update");
  row.dataset["plugin"] = id;
  row.dataset["pluginNotice"] = kind;
  const cell = make("td");
  cell.colSpan = columnCount();
  const notice = make("div", `pg-plugins__notice pg-plugins__notice--${tone}`);
  notice.append(make("p", undefined, text));
  cell.append(notice);
  row.append(cell);
  return row;
}

function columnCount(): number {
  return (
    document.querySelectorAll(".pg-plugins__table thead th, .pg-plugins__table thead td").length ||
    4
  );
}

function deletePlugin(link: HTMLElement): void {
  const id = link.dataset["npPluginDelete"] ?? "";
  if (id.length === 0 || link.dataset["npDeleting"] === "1") {
    return;
  }

  const name = link.dataset["name"] ?? nameOf(id);
  const withData = link.dataset["npDeleteData"] === "1";
  if (
    !window.confirm(
      withData
        ? sprintf(__("Plugins.AreYouSureYouWantToDeleteAndItsData"), name)
        : sprintf(__("Plugins.AreYouSureYouWantToDelete"), name),
    )
  ) {
    return;
  }

  void runDelete(link, id, name);
}

async function runDelete(link: HTMLElement, id: string, name: string): Promise<boolean> {
  const original = link.textContent ?? __("Common.Delete");
  link.dataset["npDeleting"] = "1";
  link.textContent = __("Plugins.Deleting");
  speak(__("Plugins.Deleting"));
  const version = link.dataset["npVersion"];
  const body = await enqueue(() =>
    post({
      action: `uninstall:${id}`,
      confirm: "1",
      deleteData: link.dataset["npDeleteData"] === "1" ? "1" : "0",
      version: version ?? "all",
    }),
  );
  delete link.dataset["npDeleting"];
  if (!body.success) {
    link.textContent = original;
    deleteError(link, id, body.error ?? __("Plugininstall.TheRequestCouldNotBeCompleted"));
    return false;
  }

  // 只删一个版本时只动那一行；整个插件删掉时，主行、提示行与别的版本都走
  const own = link.closest<HTMLTableRowElement>("tr");
  const rows =
    version !== undefined && own !== null
      ? [own]
      : [...document.querySelectorAll<HTMLTableRowElement>(`tr[data-plugin="${CSS.escape(id)}"]`)];
  void removeRows(rows, body.pluginName ?? name);
  speak(__("Plugins.Deleted"));

  document.dispatchEvent(new CustomEvent("np:plugin-delete", { detail: { ...body, plugin: id } }));
  return true;
}

/** 整行红底、淡出 350ms，主行换成「X 被成功删除。」（WordPress deletePluginSuccess）。 */
export function removeRows(rows: readonly HTMLTableRowElement[], name: string): Promise<void> {
  const color = getComputedStyle(document.documentElement).getPropertyValue(DELETED_COLOR).trim();
  const done = rows.map((row) => {
    for (const cell of row.querySelectorAll<HTMLElement>(":scope > td, :scope > th")) {
      cell.style.backgroundColor = color;
      cell.style.boxShadow = "none";
    }

    return fadeOut(row, 350, (element) => {
      if (!element.hasAttribute("data-plugin-notice")) {
        element.after(deletedRow(name));
      }

      element.remove();
    });
  });
  const removed = rows.filter((r) => !r.hasAttribute("data-plugin-notice"));
  return Promise.all(done).then(() => {
    countItems(-removed.length);
    // 视图计数：「全部」与这一行算进去的那些视图（data-views）各减一
    for (const row of removed) {
      changeViewCount("", -1);
      for (const key of (row.dataset["views"] ?? "").split(" ").filter((k) => k.length > 0)) {
        changeViewCount(key, -1);
      }
    }
  });
}

function deletedRow(name: string): HTMLTableRowElement {
  const row = make("tr", "pg-plugins__deleted is-inactive");
  const cell = make("td");
  cell.colSpan = columnCount();
  const strong = make("strong", undefined, name);
  cell.append(strong, __("Plugins.WasSuccessfullyDeleted"));
  row.append(cell);
  return row;
}

/** tablenav 右边的「n 项」。 */
function countItems(delta: number): void {
  for (const label of document.querySelectorAll<HTMLElement>(".pg-plugins .np-pager__total")) {
    const n = Math.max(0, (Number(label.textContent?.replace(/\D+/g, "")) || 0) + delta);
    label.textContent = sprintf(__("PatternsPanel.Items"), n);
  }
}

function deleteError(link: HTMLElement, id: string, message: string): void {
  const own = link.closest<HTMLTableRowElement>("tr");
  if (own === null) {
    return;
  }

  // 已经有提示行就接在提示行里，没有就在主行下面加一行（WordPress deletePluginError）
  let anchor: HTMLTableRowElement = own;
  for (
    let next = own.nextElementSibling;
    next instanceof HTMLTableRowElement &&
    next.dataset["plugin"] === id &&
    next.hasAttribute("data-plugin-notice");
    next = next.nextElementSibling
  ) {
    anchor = next;
  }

  document
    .querySelector(`tr[data-plugin="${CSS.escape(id)}"][data-plugin-notice="delete-error"]`)
    ?.remove();
  const row = noticeRow(id, "delete-error", "error", message);
  row.className = own.className.includes("is-paused")
    ? "pg-plugins__update is-paused"
    : "pg-plugins__update";
  anchor.after(row);
  own.classList.add("has-notice");
  speak(message, "assertive");
}

async function toggleAutoUpdate(toggle: HTMLElement): Promise<void> {
  if (toggle.dataset["npDoingAjax"] === "yes") {
    return;
  }

  const id = toggle.dataset["npAutoUpdate"] ?? "";
  const enable = toggle.dataset["npAutoEnabled"] !== "1";
  const cell = toggle.parentElement;
  const error = cell?.querySelector<HTMLElement>("[data-np-auto-error]") ?? null;
  const label = toggle.querySelector<HTMLElement>("[data-np-auto-label]") ?? toggle;
  const spin = toggle.querySelector<HTMLElement>("[data-np-auto-spin]");
  toggle.dataset["npDoingAjax"] = "yes";
  if (error !== null) {
    error.hidden = true;
  }

  label.textContent = enable ? __("Plugins.Activating") : __("Plugins.Deactivating");
  if (spin !== null) {
    spin.hidden = false;
  }

  const body = await post({ action: `auto-update:${id}`, enabled: enable ? "1" : "0" });
  delete toggle.dataset["npDoingAjax"];
  if (spin !== null) {
    spin.hidden = true;
  }

  const now = body.success ? enable : !enable;
  label.textContent = now ? __("Plugins.DisableAutoUpdates") : __("Plugins.EnableAutoUpdates");
  if (!body.success) {
    const message = body.error ?? __("Plugininstall.TheRequestCouldNotBeCompleted");
    if (error !== null) {
      error.hidden = false;
      const p = error.querySelector("p") ?? error;
      p.textContent = message;
    }

    speak(message, "assertive");
    return;
  }

  toggle.dataset["npAutoEnabled"] = now ? "1" : "0";
  const name = toggle.dataset["name"] ?? nameOf(id);
  toggle.setAttribute(
    "aria-label",
    sprintf(
      now ? __("Plugins.DisableAutoUpdatesFor") : __("Plugins.EnableAutomaticUpdatesFor"),
      name,
    ),
  );
  // 没有脚本时提交的那张小表单也跟着翻过来
  const formId = toggle.getAttribute("form");
  const enabledInput =
    formId === null
      ? null
      : document.querySelector<HTMLInputElement>(`#${CSS.escape(formId)} input[name='enabled']`);
  if (enabledInput !== null) {
    enabledInput.value = now ? "0" : "1";
  }

  speak(now ? __("Plugins.AutoUpdatesEnabled") : __("Plugins.AutoUpdatesDisabled"));
}

/** 批量更新 / 删除：排队逐个做（WordPress bulkActionForm 的 [type=submit] 处理）。其余批量操作照常提交。 */
function bulk(event: MouseEvent, apply: HTMLButtonElement): void {
  const form = apply.form;
  const select = document.querySelector<HTMLSelectElement>(
    `select[name='action'][form='${FORM_ID}']`,
  );
  const action = select?.value ?? "";
  if (form === null || (action !== "bulk-update" && action !== "bulk-delete")) {
    return;
  }

  const boxes = [
    ...document.querySelectorAll<HTMLInputElement>(
      `input[type='checkbox'][name='ids'][form='${FORM_ID}']:checked`,
    ),
  ];
  if (boxes.length === 0) {
    return;
  }

  if (
    action === "bulk-delete" &&
    !window.confirm(__("Plugins.AreYouSureYouWantToDeleteTheSelectedPlugins"))
  ) {
    event.preventDefault();
    event.stopPropagation();
    return;
  }

  event.preventDefault();
  event.stopPropagation();
  for (const all of document.querySelectorAll<HTMLInputElement>(
    `[data-np-check-all='${FORM_ID}']`,
  )) {
    all.checked = false;
    all.removeAttribute("aria-checked");
  }

  if (action === "bulk-update") {
    bulkUpdate(boxes);
  } else {
    for (const box of boxes) {
      const link = box.closest("tr")?.querySelector<HTMLElement>("[data-np-plugin-delete]");
      box.checked = false;
      if (link !== null && link !== undefined) {
        void runDelete(
          link,
          link.dataset["npPluginDelete"] ?? "",
          link.dataset["name"] ?? box.value,
        );
      }
    }
  }
}

function bulkUpdate(boxes: HTMLInputElement[]): void {
  let success = 0;
  let failed = 0;
  const errors: string[] = [];
  const ids: string[] = [];
  for (const box of boxes) {
    const id = box.value;
    const notice = updateMessage(id);
    // 只排有更新、还没出错、没在排队的
    if (
      notice === null ||
      notice.classList.contains("pg-plugins__notice--error") ||
      notice.classList.contains("is-updating") ||
      notice.classList.contains("is-updated")
    ) {
      box.checked = false;
      continue;
    }

    ids.push(id);
  }

  if (ids.length === 0) {
    return;
  }

  const onDone = (event: Event): void => {
    const detail = (event as CustomEvent<PluginResponse>).detail;
    if (detail.plugin === undefined || !ids.includes(detail.plugin)) {
      return;
    }

    const box = boxes.find((b) => b.value === detail.plugin);
    if (box !== undefined) {
      box.checked = false;
    }

    if (detail.success) {
      success++;
    } else {
      failed++;
      errors.push(
        sprintf(
          __("Announce.Label"),
          detail.pluginName ?? nameOf(detail.plugin),
          detail.error ?? __("Plugininstall.TheRequestCouldNotBeCompleted"),
        ),
      );
    }

    bulkNotice(success, failed, errors);
    if (success + failed === ids.length) {
      document.removeEventListener("np:plugin-update", onDone);
      if (failed > 0) {
        scrollToTop();
      }
    }
  };

  document.addEventListener("np:plugin-update", onDone);
  for (const id of ids) {
    void updatePlugin(id, null, true);
  }
}

/** 标题下面的批量汇总提示（WordPress #bulk-action-notice）：成功几个；失败几个，点开看详情。 */
function bulkNotice(success: number, failed: number, errors: readonly string[]): void {
  const id = "np-bulk-action-notice";
  const existing = document.getElementById(id);
  const expanded = existing?.querySelector("button")?.getAttribute("aria-expanded") === "true";
  const banner = make(
    "div",
    `np-banner np-banner--${failed > 0 ? "danger" : "success"} pg-plugins__bulk-notice`,
  );
  banner.id = id;
  const body = make("div", "np-banner__body");
  const p = make("p", "np-banner__text");
  if (success > 0) {
    p.append(sprintf(__("Plugins.PluginsUpdatedSuccessfully"), success));
  }

  if (failed > 0) {
    const toggle = make("button", "np-btn np-btn--link pg-plugins__errors-toggle");
    toggle.type = "button";
    toggle.setAttribute("aria-expanded", expanded ? "true" : "false");
    toggle.append(
      sprintf(__("Plugins.FailedUpdates"), failed),
      make("span", "np-sr", __("Plugins.ShowDetails")),
      make("span", "pg-plugins__toggle-indicator"),
    );
    p.append(success > 0 ? " " : "", toggle);
  }

  body.append(p);
  if (errors.length > 0) {
    const list = make("ul", "pg-plugins__bulk-errors");
    list.hidden = !expanded;
    for (const error of errors) {
      list.append(make("li", undefined, error));
    }

    body.append(list);
  }

  banner.append(body);
  banner.addEventListener("click", (event) => {
    const toggle = closestFrom<HTMLButtonElement>(event.target, ".pg-plugins__errors-toggle");
    if (toggle === null) {
      return;
    }

    const open = toggle.getAttribute("aria-expanded") !== "true";
    toggle.setAttribute("aria-expanded", open ? "true" : "false");
    const list = banner.querySelector<HTMLElement>(".pg-plugins__bulk-errors");
    if (list !== null) {
      list.hidden = !open;
    }
  });

  const head = document.querySelector(
    ".np-main > .np-page-head, .np-wrap > .np-page-head, .np-page-head",
  );
  if (existing !== null) {
    existing.replaceWith(banner);
  } else if (head !== null) {
    head.after(banner);
  }
}

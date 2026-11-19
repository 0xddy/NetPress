// 仪表盘（WordPress index.php）的交互，照 postbox.js、dashboard.js、edit-comments.js / wp-lists.js：
// - 小工具（[data-np-dashboard] 里各列 [data-np-dash-sortables] 的 [data-np-dash-box]）：点「显示或隐藏面板」或点标题开合（立刻，没有动画）；
//   「上移 / 下移」在可见的框之间挪，到了列的边上就挪进相邻的列（前一列的末尾 / 后一列的开头），焦点留在按钮上；
//   首个框的「上移」、最后一个框的「下移」是 aria-disabled，点了只播报「模块已位于顶端 / 尾端位置」。
// - 拖标题排序（jQuery UI sortable 的 distance 2、tolerance pointer）：原框藏起，半透明（0.65）的副本跟着指针走，
//   原位置换成同高的虚线占位；拖动时各列浅色底、最小 100 高，空列出现虚线框「拖动模块至此」；指针靠近窗口上下沿时自动滚动。只认鼠标（触屏用按钮）。
// - 排布（各列顺序、收起的框）POST 到 data-np-dashboard 的地址（写 cookie），存好播报「模块顺序已保存。」/「屏幕选项已更新。」。
//   「显示选项」里的勾选由 postbox.ts 当场显隐并存下来，这里补上空列标记、按钮状态与播报。
// - 快速草稿 form[data-np-quick-draft]：脚本提交（ajax=1，回 JSON），按钮先禁用；表单顶上出提示（成功 / 出错），
//   成功时清空表单、重画「您最近的草稿」并把第一条高亮 1 秒，焦点回到标题；内容框随输入长高（最高到窗口高减 100）。
// - 近期评论 [data-np-dash-comment] 的 [data-np-dash-act]：批准 / 驳回先把底色闪到 dim 色（fast）再切状态、缓回去；
//   垃圾 / 回收站先红底淡出（350），前面插一行「某某的评论已移动至回收站。撤销」淡入（300）；撤销绿底淡出、原评论淡入。
//   请求回来按 JSON 更新各处计数；失败时恢复原样。

import { __, sprintf } from "@netpress/i18n";

import { FAST, NORMAL, SWING, fadeIn, fadeOut, reducedMotion } from "./slide";
import { speak } from "./speak";
import { closestFrom, isShown, make } from "./util";

/** 拖动开始前要移动的距离（jQuery UI sortable 的 distance: 2）。 */
const DISTANCE = 2;

/** 靠近窗口上下沿多少像素时自动滚动、每次滚多少（jQuery UI 的 scrollSensitivity / scrollSpeed）。 */
const SCROLL_EDGE = 20;
const SCROLL_STEP = 20;

interface Drag {
  box: HTMLElement;
  root: HTMLElement;
  pointerId: number;
  startX: number;
  startY: number;
  offsetX: number;
  offsetY: number;
  started: boolean;
  helper: HTMLElement | null;
  placeholder: HTMLElement | null;
}

let installed = false;
let drag: Drag | null = null;
let suppressClick = false;

/** 装上仪表盘行为（幂等；DOM 换了之后重跑一次，重算空列与按钮状态）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
    document.addEventListener("change", onScreenChange);
    document.addEventListener("pointerdown", onPointerDown);
    document.addEventListener("submit", onSubmit);
    document.addEventListener("input", onInput);
    document.addEventListener("focusin", onInput);
  }

  const root = document.querySelector<HTMLElement>("[data-np-dashboard]");
  if (root !== null) {
    markAreas(root);
    updateOrderButtons(root);
  }
}

// ───────────── 小工具：开合、上下挪、空列 ─────────────

function areas(root: HTMLElement): HTMLElement[] {
  return [...root.querySelectorAll<HTMLElement>("[data-np-dash-sortables]")];
}

function boxesIn(area: HTMLElement): HTMLElement[] {
  return [...area.querySelectorAll<HTMLElement>(":scope > [data-np-dash-box]")];
}

function visibleBoxes(root: HTMLElement): HTMLElement[] {
  return [...root.querySelectorAll<HTMLElement>("[data-np-dash-box]")].filter(
    (box) => !box.hidden && !box.classList.contains("is-drag-source"),
  );
}

/** 空列标记（postboxes._mark_area）：只有一个可见框时哪列都不算空；全都空着时提示改成「自显示选项菜单中新增模块」。 */
export function markAreas(root: HTMLElement): void {
  const total = visibleBoxes(root).length;
  let allEmpty = true;
  for (const area of areas(root)) {
    const has = boxesIn(area).some(
      (box) => !box.hidden && !box.classList.contains("is-drag-source"),
    );
    const empty = total !== 1 && !has;
    area.classList.toggle("is-empty", empty);
    if (!empty) {
      allEmpty = false;
    }
  }

  for (const area of areas(root)) {
    area.dataset["empty"] = allEmpty
      ? __("Dashboard.AddModulesFromTheScreenOptionsMenu")
      : __("Dashboard.DragWidgetsHere");
  }
}

/**
 * 按钮状态（postboxes.updateOrderButtonsProperties）：第一个可见框在第一个可见列里时不能上移，最后一个可见框在最后一个可见列里时不能下移
 * （后面还有空列时还能下移，挪进空列）。
 */
export function updateOrderButtons(root: HTMLElement): void {
  const boxes = visibleBoxes(root);
  const shown = areas(root).filter((a) => isShown(a));
  const first = boxes[0];
  const last = boxes[boxes.length - 1];
  for (const box of root.querySelectorAll<HTMLElement>("[data-np-dash-box]")) {
    const upDisabled = box === first && first.parentElement === shown[0];
    const downDisabled = box === last && last.parentElement === shown[shown.length - 1];
    box
      .querySelector<HTMLElement>("[data-np-dash-up]")
      ?.setAttribute("aria-disabled", upDisabled ? "true" : "false");
    box
      .querySelector<HTMLElement>("[data-np-dash-down]")
      ?.setAttribute("aria-disabled", downDisabled ? "true" : "false");
  }
}

function setClosed(box: HTMLElement, closed: boolean): void {
  box.classList.toggle("is-closed", closed);
  box
    .querySelector<HTMLElement>("[data-np-dash-toggle]")
    ?.setAttribute("aria-expanded", closed ? "false" : "true");
}

function onClick(event: MouseEvent): void {
  const act = closestFrom(event.target, "[data-np-dash-act]");
  if (act !== null) {
    onCommentAction(event, act);
    return;
  }

  const undo = closestFrom(event.target, "[data-np-dash-undo]");
  if (undo !== null) {
    event.preventDefault();
    onUndo(undo);
    return;
  }

  const target = closestFrom(
    event.target,
    "[data-np-dash-toggle], [data-np-dash-up], [data-np-dash-down], .pg-dash__handle",
  );
  const box = target?.closest<HTMLElement>("[data-np-dash-box]") ?? null;
  const root = box?.closest<HTMLElement>("[data-np-dashboard]") ?? null;
  if (target === null || box === null || root === null) {
    return;
  }

  event.preventDefault();
  if (target.matches(".pg-dash__handle, [data-np-dash-toggle]")) {
    // 拖完松手时浏览器也会派发一次 click：那次不算开合
    if (suppressClick) {
      suppressClick = false;
      return;
    }

    setClosed(box, !box.classList.contains("is-closed"));
    save(root, __("Columns.ScreenOptionsUpdated"));
    return;
  }

  const up = target.hasAttribute("data-np-dash-up");
  if (target.getAttribute("aria-disabled") === "true") {
    speak(
      up ? __("Dashboard.ThePanelIsAlreadyAtTheTop") : __("Dashboard.PanelIsAlreadyAtTheBottom"),
    );
    return;
  }

  move(root, box, up);
  target.focus();
  updateOrderButtons(root);
  markAreas(root);
  save(root, __("Dashboard.PanelOrderSaved"));
}

/** 上移 / 下移（postboxes.handleOrder）：同一列里越过前 / 后一个可见框；到了列边就挪进相邻的可见列。 */
function move(root: HTMLElement, box: HTMLElement, up: boolean): void {
  const area = box.parentElement;
  if (area === null) {
    return;
  }

  const siblings = boxesIn(area).filter((b) => !b.hidden);
  const i = siblings.indexOf(box);
  const neighbour = up ? siblings[i - 1] : siblings[i + 1];
  if (neighbour !== undefined) {
    if (up) {
      neighbour.before(box);
    } else {
      neighbour.after(box);
    }

    return;
  }

  const shown = areas(root).filter((a) => isShown(a));
  const index = shown.indexOf(area);
  const next = up ? shown[index - 1] : shown[index + 1];
  if (next === undefined) {
    return;
  }

  if (up) {
    next.append(box);
  } else {
    next.prepend(box);
  }
}

function onScreenChange(event: Event): void {
  const input = event.target;
  if (!(input instanceof HTMLInputElement) || !input.hasAttribute("data-np-screen-box")) {
    return;
  }

  const root = document.querySelector<HTMLElement>("[data-np-dashboard]");
  const box = document.getElementById(input.dataset["npScreenBox"] ?? "");
  if (root === null || box === null || !root.contains(box)) {
    return;
  }

  // postbox.ts 已经显隐并存下来了（它先装、先跑）；这里补空列、按钮与播报
  box.hidden = !input.checked;
  markAreas(root);
  updateOrderButtons(root);
  speak(__("Columns.ScreenOptionsUpdated"));
}

/** 存排布：各列的键与收起的框。 */
function save(root: HTMLElement, message: string): void {
  const url = root.dataset["npDashboard"];
  if (url === undefined || url.length === 0) {
    return;
  }

  const data = new FormData();
  areas(root).forEach((area, i) => {
    data.append(
      String(i + 1),
      boxesIn(area)
        .map((box) => box.dataset["npDashBox"] ?? "")
        .join(","),
    );
  });
  data.append(
    "closed",
    [...root.querySelectorAll<HTMLElement>("[data-np-dash-box].is-closed")]
      .map((box) => box.dataset["npDashBox"] ?? "")
      .join(","),
  );
  appendToken(data);
  void fetch(url, { method: "POST", body: data, credentials: "same-origin", keepalive: true }).then(
    (response) => {
      if (response.ok) {
        speak(message);
      }
    },
    () => {
      // 存不上只影响下次打开
    },
  );
}

function appendToken(data: FormData): void {
  const token = document.querySelector<HTMLInputElement>(
    "input[name='__RequestVerificationToken']",
  )?.value;
  if (token !== undefined) {
    data.append("__RequestVerificationToken", token);
  }
}

// ───────────── 拖动排序 ─────────────

function onPointerDown(event: PointerEvent): void {
  if (event.button !== 0 || (event.pointerType !== "mouse" && event.pointerType !== "pen")) {
    return;
  }

  const handle = closestFrom(event.target, ".pg-dash__handle");
  const box = handle?.closest<HTMLElement>("[data-np-dash-box]") ?? null;
  const root = box?.closest<HTMLElement>("[data-np-dashboard]") ?? null;
  if (handle === null || box === null || root === null) {
    return;
  }

  const rect = box.getBoundingClientRect();
  drag = {
    box,
    root,
    pointerId: event.pointerId,
    startX: event.clientX,
    startY: event.clientY,
    offsetX: event.clientX - rect.left,
    offsetY: event.clientY - rect.top,
    started: false,
    helper: null,
    placeholder: null,
  };
  document.addEventListener("pointermove", onPointerMove);
  document.addEventListener("pointerup", onPointerUp);
  document.addEventListener("pointercancel", onPointerUp);
}

function start(state: Drag): void {
  const { box } = state;
  const rect = box.getBoundingClientRect();
  const placeholder = make("div", "pg-dash__placeholder");
  placeholder.setAttribute("aria-hidden", "true");
  placeholder.style.setProperty("height", `${String(box.offsetHeight)}px`);
  // 副本：去掉 id 与表单控件的 name，免得和原框重复
  const helper = box.cloneNode(true) as HTMLElement;
  helper.removeAttribute("id");
  for (const el of helper.querySelectorAll("[id]")) {
    el.removeAttribute("id");
  }

  for (const el of helper.querySelectorAll("[name]")) {
    el.removeAttribute("name");
  }

  helper.classList.add("pg-dash__helper");
  helper.setAttribute("aria-hidden", "true");
  helper.style.setProperty("width", `${String(rect.width)}px`);
  helper.style.setProperty("left", `${String(rect.left)}px`);
  helper.style.setProperty("top", `${String(rect.top)}px`);
  box.before(placeholder);
  box.classList.add("is-drag-source");
  // 副本放在仪表盘里（jQuery UI 的 appendTo: 'parent'），字号等跟着页面走；用 fixed 定位，按视口坐标跟着指针
  state.root.append(helper);
  document.documentElement.classList.add("np-is-dragging-boxes");
  state.helper = helper;
  state.placeholder = placeholder;
  state.started = true;
}

function onPointerMove(event: PointerEvent): void {
  const state = drag;
  if (state === null || event.pointerId !== state.pointerId) {
    return;
  }

  if (!state.started) {
    if (
      Math.abs(event.clientX - state.startX) < DISTANCE &&
      Math.abs(event.clientY - state.startY) < DISTANCE
    ) {
      return;
    }

    start(state);
  }

  event.preventDefault();
  const helper = state.helper;
  const placeholder = state.placeholder;
  if (helper === null || placeholder === null) {
    return;
  }

  helper.style.setProperty("left", `${String(event.clientX - state.offsetX)}px`);
  helper.style.setProperty("top", `${String(event.clientY - state.offsetY)}px`);
  place(state.root, placeholder, event.clientX, event.clientY);
  if (event.clientY < SCROLL_EDGE) {
    window.scrollBy(0, -SCROLL_STEP);
  } else if (window.innerHeight - event.clientY < SCROLL_EDGE) {
    window.scrollBy(0, SCROLL_STEP);
  }
}

/** 占位跟着指针走：先按横坐标找列，再在列里按各框的中线找位置（jQuery UI 的 tolerance: pointer）。 */
function place(root: HTMLElement, placeholder: HTMLElement, x: number, y: number): void {
  const shown = areas(root).filter((a) => isShown(a));
  if (shown.length === 0) {
    return;
  }

  let target = shown[0]!;
  let best = Number.POSITIVE_INFINITY;
  for (const area of shown) {
    const rect = area.getBoundingClientRect();
    const distance = x < rect.left ? rect.left - x : x > rect.right ? x - rect.right : 0;
    if (distance < best) {
      best = distance;
      target = area;
    }
  }

  const boxes = boxesIn(target).filter((b) => !b.hidden && !b.classList.contains("is-drag-source"));
  let before: HTMLElement | null = null;
  for (const box of boxes) {
    const rect = box.getBoundingClientRect();
    if (y < rect.top + rect.height / 2) {
      before = box;
      break;
    }
  }

  if (before !== null) {
    if (placeholder.nextElementSibling !== before) {
      before.before(placeholder);
    }
  } else if (target.lastElementChild !== placeholder) {
    target.append(placeholder);
  }
}

function onPointerUp(event: PointerEvent): void {
  const state = drag;
  if (state === null || event.pointerId !== state.pointerId) {
    return;
  }

  drag = null;
  document.removeEventListener("pointermove", onPointerMove);
  document.removeEventListener("pointerup", onPointerUp);
  document.removeEventListener("pointercancel", onPointerUp);
  if (!state.started) {
    return;
  }

  suppressClick = true;
  // 没有 click 跟上来（指针在别处松开）时也要复位
  setTimeout(() => {
    suppressClick = false;
  }, 0);
  const { box, root, helper, placeholder } = state;
  placeholder?.replaceWith(box);
  helper?.remove();
  box.classList.remove("is-drag-source");
  document.documentElement.classList.remove("np-is-dragging-boxes");
  markAreas(root);
  updateOrderButtons(root);
  save(root, __("Dashboard.PanelOrderSaved"));
}

// ───────────── 快速草稿 ─────────────

interface QuickDraftItem {
  title: string;
  editUrl: string;
  date: string;
  at: string;
  excerpt?: string | null;
}

interface QuickDraftResponse {
  ok?: boolean;
  message?: string;
  drafts?: QuickDraftItem[];
}

function onSubmit(event: SubmitEvent): void {
  const form = event.target;
  if (
    !(form instanceof HTMLFormElement) ||
    !form.hasAttribute("data-np-quick-draft") ||
    typeof fetch !== "function"
  ) {
    return;
  }

  event.preventDefault();
  const button = form.querySelector<HTMLButtonElement>(
    "button[type='submit'], input[type='submit']",
  );
  if (button !== null) {
    button.disabled = true;
  }

  const data = new FormData(form);
  data.append("ajax", "1");
  void fetch(form.action, {
    method: "POST",
    body: data,
    credentials: "same-origin",
    headers: { Accept: "application/json" },
  })
    .then(async (response) => (await response.json()) as QuickDraftResponse)
    .then(
      (result) => {
        showQuickDraft(form, result);
      },
      () => {
        showQuickDraft(form, {
          ok: false,
          message: __("Dashboard.ThisFormCannotBeSubmittedPleaseReloadThePageAnd"),
        });
      },
    )
    .finally(() => {
      if (button !== null) {
        button.disabled = false;
      }
    });
}

function showQuickDraft(form: HTMLFormElement, result: QuickDraftResponse): void {
  form.querySelector(".pg-dash__quick-notice")?.remove();
  const notice = make(
    "div",
    `np-banner np-banner--${result.ok === true ? "success" : "danger"} pg-dash__quick-notice`,
  );
  notice.setAttribute("role", "alert");
  const body = make("div", "np-banner__body");
  body.append(make("span", "np-banner__text", result.message ?? ""));
  notice.append(body);
  const first = form.querySelector(".pg-dash__field");
  if (first !== null) {
    first.before(notice);
  } else {
    form.prepend(notice);
  }

  if (result.ok === true) {
    for (const field of form.querySelectorAll<HTMLInputElement | HTMLTextAreaElement>(
      "input[type='text'], textarea",
    )) {
      field.value = "";
      field.style.removeProperty("height");
    }

    renderDrafts(result.drafts ?? []);
  }

  form.querySelector<HTMLInputElement>("input[type='text']")?.focus();
}

function renderDrafts(drafts: QuickDraftItem[]): void {
  const holder = document.getElementById("np-quick-drafts");
  const list = holder?.querySelector("ul");
  if (holder === null || list === null || list === undefined) {
    return;
  }

  list.replaceChildren(
    ...drafts.map((draft) => {
      const li = make("li");
      const title = make("div", "pg-dash__draft-title");
      const link = make("a", undefined, draft.title);
      link.href = draft.editUrl;
      link.setAttribute("aria-label", sprintf(__("Dashboard.Edit"), draft.title));
      const time = make("time", undefined, draft.date);
      time.dateTime = draft.at;
      title.append(link, time);
      li.append(title);
      if (draft.excerpt !== undefined && draft.excerpt !== null) {
        li.append(make("p", "pg-dash__draft-content", draft.excerpt));
      }

      return li;
    }),
  );
  holder.hidden = drafts.length === 0;
  // 新的那条高亮 1 秒（highlightLatestPost：#fffbe5，1 秒后直接去掉）
  const latest = list.firstElementChild;
  if (latest instanceof HTMLElement) {
    latest.classList.add("is-new");
    setTimeout(() => {
      latest.classList.remove("is-new");
    }, 1000);
  }
}

/** 内容框随输入长高（autoResizeTextarea）：最高到窗口高减 100，超过就出滚动条。 */
function onInput(event: Event): void {
  const area = event.target;
  if (!(area instanceof HTMLTextAreaElement) || area.closest("[data-np-quick-draft]") === null) {
    return;
  }

  const max = window.innerHeight - 100;
  const current = area.offsetHeight;
  area.style.setProperty("height", "auto");
  const wanted = area.scrollHeight + 2;
  if (wanted === current || (wanted >= max && current >= max)) {
    area.style.setProperty("height", `${String(current)}px`);
    return;
  }

  area.style.setProperty("height", `${String(Math.min(wanted, max))}px`);
  area.style.setProperty("overflow-y", wanted > max ? "auto" : "hidden");
}

// ───────────── 近期评论 ─────────────

interface CommentCounts {
  all: number;
  pending: number;
  approved: number;
  spam: number;
  trashed: number;
}

interface CommentResponse {
  status?: string;
  counts?: CommentCounts;
  error?: string;
}

function commentUrl(): string | null {
  return (
    document.querySelector<HTMLElement>("[data-np-dashboard-comment]")?.dataset[
      "npDashboardComment"
    ] ?? null
  );
}

async function post(fields: Record<string, string>): Promise<CommentResponse> {
  const url = commentUrl();
  if (url === null) {
    throw new Error("no endpoint");
  }

  const data = new FormData();
  for (const [key, value] of Object.entries(fields)) {
    data.append(key, value);
  }

  appendToken(data);
  const response = await fetch(url, {
    method: "POST",
    body: data,
    credentials: "same-origin",
    headers: { Accept: "application/json" },
  });
  const json = (await response.json()) as CommentResponse;
  if (!response.ok || json.error !== undefined) {
    throw new Error(json.error ?? String(response.status));
  }

  return json;
}

function onCommentAction(event: MouseEvent, act: HTMLElement): void {
  const item = act.closest<HTMLElement>("[data-np-dash-comment]");
  const action = act.dataset["npDashAct"];
  if (
    item === null ||
    action === undefined ||
    commentUrl() === null ||
    typeof fetch !== "function"
  ) {
    return;
  }

  event.preventDefault();
  const id = item.dataset["npDashComment"] ?? "";
  if (action === "approve" || action === "pending") {
    dim(item, action === "pending");
    post({ action, id }).then(updateCounts, (error: unknown) => {
      // 失败：退回原状态（wp-lists 的 #ff3333 底色之后复原）
      setPending(item, action !== "pending");
      speak(error instanceof Error ? error.message : String(error), "assertive");
    });
    return;
  }

  const was = item.classList.contains("is-pending") ? "pending" : "approved";
  const undo = undoRow(item, id, action === "spam" ? "spam" : "trash", was);
  item.before(undo);
  void remove(item).then(() => fadeIn(undo, 300));
  post({ action, id }).then(updateCounts, (error: unknown) => {
    undo.remove();
    item.hidden = false;
    speak(error instanceof Error ? error.message : String(error), "assertive");
  });
}

function setPending(item: HTMLElement, pending: boolean): void {
  item.classList.toggle("is-pending", pending);
  item.classList.toggle("is-approved", !pending);
}

/**
 * 批准 / 驳回（wpList.dim）：底色 fast（200）闪到 dim 色，这时才切状态（行操作、「[待审]」、左边红条跟着换），
 * 再用 400 缓回新状态的底色。两段各自是 swing。
 */
function dim(item: HTMLElement, pending: boolean): void {
  const before = getComputedStyle(item).backgroundColor;
  setPending(item, pending);
  const after = getComputedStyle(item).backgroundColor;
  if (reducedMotion() || typeof item.animate !== "function") {
    return;
  }

  setPending(item, !pending);
  const flash =
    getComputedStyle(document.documentElement).getPropertyValue("--npa-flash-dim").trim() || after;
  const first = item.animate([{ backgroundColor: before }, { backgroundColor: flash }], {
    duration: FAST,
    easing: SWING,
    fill: "forwards",
  });
  void first.finished.then(
    () => {
      setPending(item, pending);
      const second = item.animate([{ backgroundColor: flash }, { backgroundColor: after }], {
        duration: NORMAL,
        easing: SWING,
      });
      first.cancel();
      return second.finished;
    },
    () => {
      setPending(item, pending);
    },
  );
}

/** 删掉的行（wpList.del）：红底淡出 350 后藏起来。 */
async function remove(item: HTMLElement): Promise<void> {
  item.classList.add("is-deleting");
  await fadeOut(item, 350);
  item.classList.remove("is-deleting");
}

function undoRow(item: HTMLElement, id: string, kind: "spam" | "trash", was: string): HTMLElement {
  const row = make("li", "pg-dash__undo");
  row.id = `np-dash-undo-${id}`;
  row.hidden = true;
  const inside = make("div", "pg-dash__undo-inside");
  const avatar = item.querySelector(".np-avatar")?.cloneNode(true);
  if (avatar instanceof HTMLElement) {
    avatar.classList.remove("pg-dash__avatar");
    avatar.classList.add("pg-dash__undo-avatar");
    inside.append(avatar);
  }

  const template = document.getElementById(`np-dash-undo-${kind}`);
  if (template instanceof HTMLTemplateElement) {
    inside.append(template.content.cloneNode(true));
    const author = inside.querySelector("strong");
    if (author !== null) {
      author.textContent = item.querySelector(".pg-dash__comment-author")?.textContent ?? "";
    }
  }

  const link = make("span", "pg-dash__undo-link");
  const button = make("button", "np-btn np-btn--link", __("Header.Undo"));
  button.type = "button";
  button.dataset["npDashUndo"] = id;
  button.dataset["npDashWas"] = was;
  link.append(button);
  inside.append(" ", link);
  row.append(inside);
  return row;
}

/** 撤销（untrash / unspam）：撤销行绿底淡出 350 后拿掉，原评论淡入 300。 */
function onUndo(button: HTMLElement): void {
  const id = button.dataset["npDashUndo"] ?? "";
  const row = button.closest<HTMLElement>(".pg-dash__undo");
  const item = document.getElementById(`np-dash-comment-${id}`);
  if (row === null || item === null) {
    return;
  }

  post({ action: "restore", id, status: button.dataset["npDashWas"] ?? "pending" }).then(
    updateCounts,
    (error: unknown) => {
      speak(error instanceof Error ? error.message : String(error), "assertive");
    },
  );
  row.classList.add("is-undoing");
  void fadeOut(row, 350).then(() => {
    row.remove();
    void fadeIn(item, 300);
  });
}

/** 按响应更新「全部 / 待审 / 已批准 / 垃圾 / 回收站」、概览里的评论数、管理栏的待审数。 */
function updateCounts(response: CommentResponse): void {
  const counts = response.counts;
  if (counts === undefined) {
    return;
  }

  for (const el of document.querySelectorAll<HTMLElement>("[data-np-dash-count]")) {
    const key = el.dataset["npDashCount"] as keyof CommentCounts;
    if (key in counts) {
      el.textContent = String(counts[key]);
    }
  }

  for (const row of document.querySelectorAll<HTMLElement>("[data-np-dash-pending-row]")) {
    row.hidden = counts.pending === 0;
  }

  const bar = document.querySelector<HTMLElement>(
    ".np-ab a[href='/admin/comments?status=pending']",
  );
  const label = bar?.querySelector(".np-ab__label");
  const sr = bar?.querySelector(".np-sr");
  if (label !== null && label !== undefined) {
    label.textContent = String(counts.pending);
  }

  if (sr !== null && sr !== undefined) {
    sr.textContent = sprintf(__("Comments.CommentsPendingReview"), String(counts.pending));
  }
}

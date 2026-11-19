// 评论页的就地操作，照 WordPress edit-comments.js + wp-lists.js（挂载：section[data-np-comments="<当前列表地址>"]）。
// 没有脚本时这些按钮都是提交到 /admin/_actions/comments 的表单按钮，照常能用；这里接过来改成 fetch（ajax=1，回 JSON），不整页刷新：
//
// 1) 行操作 [data-np-comment-act]：
//    - dim（「全部」视图里的批准 / 驳回，wpList.ajaxDim）：底色 200ms 到 --npa-flash-dim，换状态（is-warn / is-unapproved，CSS 跟着换显示批准或驳回），
//      再 400ms 回到原底色；待审行的浅黄格子本来就盖在行底色上面，所以批准时前 200ms 看不见变化、驳回时后 400ms 看不见（同 WordPress：
//      底色在 tr 上、待审的黄在 td 上）。没做成：状态换回去，格子标 --npa-flash-error。
//    - remove（其余，wpList.ajaxDel）：格子先上底色（--npa-flash-delete / dim / restore，待审行被黄格子盖住），整行 350ms 淡出；
//      移到回收站 / 标为垃圾的在原处插一行「某某 的评论已移动至回收站。撤销」，行淡出完后它 300ms 淡入（wpListDelEnd）。
//      没做成：行停下、回来，格子标 --npa-flash-failed。
//    - 「撤销」：撤销行底色 --npa-flash-success，350ms 淡出后拿掉，原来那行去掉底色 300ms 淡入；请求把原状态带回去（from.{id}），
//      响应回来按服务端给的状态换行的待审底色（服务端没认 from 时回到评论记着的原状态或待审）。
//    动画一点击就开始（不等响应），响应回来再更新计数：视图链接（全部 / 待审 / 已批准 / 垃圾 / 回收站）、左侧菜单「评论」的气泡、
//    管理栏的待审数、这篇内容的评论数气泡、tablenav 的「N 项」；整页都没行了补一行「无评论。」。
// 2) 回复 / 快速编辑 [data-np-comment-inline="replyto|edit"]（commentReply）：从 #np-replyrow-template 克隆一行插在这行下面，
//    回复：300ms 淡入（待审的按钮是「批准并回复」）；快速编辑：这一行 200ms 淡出后回复行 300ms 淡入，填好原文 / 名字 / 邮箱 / 网址，
//    正文框高度跟原行（120–500）。600ms 后滚到看得见并聚焦正文框。取消或在正文框按 Esc（输入法组字、右键菜单开着时不算）：
//    200ms 淡出后拿掉，快速编辑的原行 300ms 淡回来，焦点回到触发按钮（aria-expanded 复位）。名字 / 邮箱 / 网址框里回车等于提交。
//    提交：转圈，成功后回复行淡出，新行（服务端用同一个组件画的）插在原处，底色 300ms 到 --npa-flash-success 再 300ms 回去；
//    回复的是待审评论时它被一起批准：新行动画完后它也闪一下、换成已批准（「待审」视图里则 400ms 变色后淡出离开）。
//    失败：回复行里出错误提示（role=alert）。另开一行、批量「应用」、双击正文（= 快速编辑）时，改过没提交的先 confirm。

import { __, sprintf } from "@netpress/i18n";

import * as quicktags from "./quicktags";
import { FAST, NORMAL, SWING, fadeIn, fadeOut, reducedMotion } from "./slide";
import { toast } from "./toast";
import { closestFrom, make } from "./util";

const ROOT = "[data-np-comments]";

/** wpList 删除时的淡出（jQuery fadeOut(350)）。 */
export const DEL_FADE = 350;

/** 回复框淡入、行淡回来（fadeIn(300)）。 */
export const REPLY_FADE = 300;

const BG = "np-row-bg";

let installed = false;

/** 回复 / 快速编辑的当前状态（同 WordPress 的 commentReply.cid / act / originalContent）。 */
interface Editing {
  id: string;
  act: "replyto" | "edit";
  original: string;
  row: HTMLTableRowElement;
  replyRow: HTMLTableRowElement;
  trigger: HTMLElement;
}

let editing: Editing | null = null;

/** 回给脚本的 JSON（CommentActionResponse）。 */
export interface ActionResult {
  ok: boolean;
  id?: number;
  status?: string;
  error?: string;
  counts?: Counts;
  post?: { id: number; approved: number; pending: number };
  row?: string;
  parentApproved?: number;
}

/** 计数（CommentCounts）。 */
export interface Counts {
  all: number;
  pending: number;
  approved: number;
  spam: number;
  trashed: number;
  pendingTotal: number;
  total: number;
}

/** 装上（幂等；全靠事件委托）。要排在 lists.init 之后：它先处理 data-np-confirm，取消了就 preventDefault。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("click", onClick, true);
  document.addEventListener("dblclick", onDblClick);
  document.addEventListener("keydown", onKeyDown);
}

// ───────── 请求 ─────────

/** 发一个动作（与表单同样的字段，加 ajax=1）。网络错误也给 { ok: false }。 */
export async function post(
  root: HTMLElement,
  fields: Record<string, string>,
): Promise<ActionResult> {
  const form = document.getElementById("np-actions");
  const body = new FormData();
  const token =
    form?.querySelector<HTMLInputElement>("input[name='__RequestVerificationToken']")?.value ?? "";
  body.set("__RequestVerificationToken", token);
  body.set("returnUrl", root.dataset["npComments"] ?? "/admin/comments");
  body.set("ajax", "1");
  for (const [key, value] of Object.entries(fields)) {
    body.set(key, value);
  }

  try {
    const response = await fetch(form?.getAttribute("action") ?? "/admin/_actions/comments", {
      method: "POST",
      body,
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    const data = (await response.json()) as ActionResult;
    return response.ok ? data : { ...data, ok: false };
  } catch {
    return { ok: false, error: __("Account.ConnectionFailedPleaseTryAgain") };
  }
}

// ───────── 底色与淡入淡出 ─────────

function token(name: string): string {
  return (
    getComputedStyle(document.documentElement).getPropertyValue(`--npa-flash-${name}`).trim() ||
    "transparent"
  );
}

/** 行底色被待审的浅黄格子盖住（WordPress：底色在 tr，待审的黄在 td）。 */
function masked(row: HTMLElement): boolean {
  return row.classList.contains("is-warn");
}

function cells(row: HTMLElement): HTMLElement[] {
  return [...row.children].filter((c): c is HTMLElement => c instanceof HTMLElement);
}

function stopBg(row: HTMLElement): void {
  for (const cell of cells(row)) {
    for (const animation of cell.getAnimations?.() ?? []) {
      if (animation.id === BG) {
        animation.cancel();
      }
    }
  }
}

/** 格子现在（没有动画时）的底色。 */
function natural(row: HTMLElement): string[] {
  stopBg(row);
  return cells(row).map((cell) => getComputedStyle(cell).backgroundColor);
}

/** 行底色立即设成某色（css('backgroundColor', …)）；被黄格子盖住时不动。null 撤掉。 */
function paint(row: HTMLElement, color: string | null): void {
  stopBg(row);
  for (const cell of cells(row)) {
    cell.style.backgroundColor = color === null || masked(row) ? "" : color;
  }
}

/** 行底色从 from 动到 to（null = 格子原本的颜色），swing。被黄格子盖住时只等时间。动完停在终点（直到下一次 paint / animateBg）。 */
async function animateBg(
  row: HTMLElement,
  from: string | null,
  to: string | null,
  duration: number,
): Promise<void> {
  if (reducedMotion() || duration <= 0 || typeof row.animate !== "function") {
    paint(row, to);
    return;
  }

  if (masked(row)) {
    // 看不见也照样占这段时间（后面的换状态、下一段动画按 WordPress 的时序走）
    paint(row, null);
    await wait(duration);
    return;
  }

  const base = natural(row);
  const list = cells(row);
  const animations = list.map((cell, i) => {
    cell.style.backgroundColor = "";
    const start = from ?? base[i] ?? "transparent";
    const end = to ?? base[i] ?? "transparent";
    try {
      return cell.animate([{ backgroundColor: start }, { backgroundColor: end }], {
        duration,
        easing: SWING,
        fill: "forwards",
        id: BG,
      });
    } catch {
      return cell.animate([{ backgroundColor: start }, { backgroundColor: end }], {
        duration,
        fill: "forwards",
        id: BG,
      });
    }
  });
  try {
    await Promise.all(animations.map((a) => a.finished));
  } catch {
    // 被新的底色动画取消了
  }
}

function wait(ms: number): Promise<void> {
  return new Promise((resolve) => {
    window.setTimeout(resolve, ms);
  });
}

// ───────── 状态与计数 ─────────

/** 行换成待审 / 已批准（WordPress 只切 unapproved 类）。 */
function setPending(row: HTMLElement, pending: boolean): void {
  row.classList.toggle("is-warn", pending);
  row.classList.toggle("is-unapproved", pending);
  row.dataset["npStatus"] = pending ? "pending" : "approved";
  const label =
    editing?.row === row ? editing.replyRow.querySelector("[data-np-reply-label]") : null;
  if (label !== null && label !== undefined) {
    label.textContent = pending ? __("Comments.ApproveAndReply") : __("Comments.Reply");
  }
}

/** 视图链接的状态：href 里的 status 参数，没有是「全部」。 */
function viewKey(link: HTMLAnchorElement): string {
  try {
    return new URL(link.href, location.href).searchParams.get("status") ?? "all";
  } catch {
    return "all";
  }
}

/** 用服务端算好的数更新页面上所有的计数。 */
export function applyCounts(root: HTMLElement, result: ActionResult): void {
  const counts = result.counts;
  if (counts !== undefined) {
    const byKey: Record<string, number> = {
      all: counts.all,
      pending: counts.pending,
      approved: counts.approved,
      spam: counts.spam,
      trashed: counts.trashed,
    };
    for (const link of root.querySelectorAll<HTMLAnchorElement>("[data-np-comment-views] a")) {
      const count = link.querySelector(".np-views__count");
      const value = byKey[viewKey(link)];
      if (count !== null && value !== undefined) {
        count.textContent = sprintf(__("Comments.Label"), value);
      }
    }

    for (const total of root.querySelectorAll(".np-pager__total")) {
      total.textContent = sprintf(__("PatternsPanel.Items"), counts.total);
    }

    updateMenuBubble(counts.pendingTotal);
    updateAdminBar(counts.pendingTotal);
  }

  const tally = result.post;
  if (tally !== undefined) {
    for (const box of document.querySelectorAll<HTMLElement>(
      `[data-np-post-count="${tally.id}"]`,
    )) {
      setText(box, "[data-np-count='approved']", String(tally.approved));
      setText(
        box,
        "[data-np-count-sr='approved']",
        sprintf(__("Comments.ApprovedComments"), tally.approved),
      );
      setText(box, "[data-np-count='pending']", String(tally.pending));
      setText(
        box,
        "[data-np-count-sr='pending']",
        sprintf(__("Comments.PendingComments"), tally.pending),
      );
      const pending = box.querySelector<HTMLElement>(".np-comment-count__pending");
      if (pending !== null) {
        pending.hidden = tally.pending === 0;
      }
    }
  }
}

function setText(root: ParentNode, selector: string, text: string): void {
  const el = root.querySelector(selector);
  if (el !== null) {
    el.textContent = text;
  }
}

/** 左侧菜单「评论」后面的待审气泡（0 时拿掉，同 WordPress 的 count-0）。 */
function updateMenuBubble(pending: number): void {
  const name = document.querySelector<HTMLElement>(
    "[data-np-nav='comments'] > .np-menu__link .np-menu__name",
  );
  if (name === null) {
    return;
  }

  let bubble = name.querySelector<HTMLElement>(".np-bubble");
  if (pending <= 0) {
    bubble?.remove();
    return;
  }

  if (bubble === null) {
    name.append(" ");
    bubble = make("span", "np-bubble np-bubble--alert");
    name.append(bubble);
  }

  bubble.textContent = String(pending);
}

/** 管理栏的待审数（数字 + 读屏的一句）。 */
function updateAdminBar(pending: number): void {
  const link = document.querySelector<HTMLElement>(
    ".np-ab__link[href='/admin/comments?status=pending']",
  );
  if (link === null) {
    return;
  }

  setText(link, ".np-ab__label", String(pending));
  setText(link, ".np-sr", sprintf(__("Comments.CommentsPendingReview"), pending));
}

/** 整页都没有看得见的行了：补一行空态（WordPress 从备用列表里拿 no-items 行）。 */
function fillEmpty(root: HTMLElement): void {
  const body = root.querySelector<HTMLTableSectionElement>("table tbody");
  if (body === null) {
    return;
  }

  const visible = [...body.rows].some((row) => !row.hidden && row.style.display !== "none");
  if (visible) {
    return;
  }

  const row = make("tr", "np-table__empty");
  const cell = make("td", undefined, root.dataset["npCommentsEmpty"] ?? __("Comments.NoComments"));
  cell.colSpan = 5;
  row.append(cell);
  body.append(row);
}

// ───────── 行操作 ─────────

function onClick(event: MouseEvent): void {
  if (event.defaultPrevented || event.button !== 0) {
    return;
  }

  const root = closestFrom(event.target, ROOT);
  if (root === null) {
    return;
  }

  const undo = closestFrom<HTMLButtonElement>(event.target, "[data-np-comment-undo]");
  if (undo !== null) {
    event.preventDefault();
    event.stopPropagation();
    void undoRemove(root, undo);
    return;
  }

  const act = closestFrom<HTMLButtonElement>(event.target, "[data-np-comment-act]");
  if (act !== null) {
    event.preventDefault();
    event.stopPropagation();
    const row = act.closest<HTMLTableRowElement>("tr[data-np-comment]");
    if (row !== null) {
      void (act.dataset["npCommentAct"] === "dim" ? dim(root, row, act) : remove(root, row, act));
    }

    return;
  }

  const inline = closestFrom(event.target, "[data-np-comment-inline]");
  if (inline !== null) {
    event.preventDefault();
    event.stopPropagation();
    open(inline, inline.dataset["npCommentInline"] === "edit" ? "edit" : "replyto");
    return;
  }

  if (closestFrom(event.target, "[data-np-reply-cancel]") !== null) {
    event.preventDefault();
    revert();
    return;
  }

  if (closestFrom(event.target, "[data-np-reply-save]") !== null) {
    event.preventDefault();
    void send(root);
    return;
  }

  // 批量「应用」：回复框直接收起（WordPress #doaction 点击时 commentReply.close()）
  if (closestFrom(event.target, "[data-np-bulk-apply]") !== null && editing !== null) {
    close(false);
  }
}

/** 「全部」视图里的批准 / 驳回：行留在原处，换状态。 */
async function dim(
  root: HTMLElement,
  row: HTMLTableRowElement,
  button: HTMLButtonElement,
): Promise<void> {
  const wasPending = row.classList.contains("is-unapproved");
  const request = post(root, { action: button.value });
  const color = token("dim");
  await animateBg(row, null, color, FAST);
  setPending(row, !wasPending);
  const back = animateBg(row, color, null, NORMAL);
  const result = await request;
  if (!result.ok) {
    await back;
    setPending(row, wasPending);
    paint(row, token("error"));
    toast({ tone: "error", text: result.error ?? __("Comments.ThatDidNotWork") });
    return;
  }

  applyCounts(root, result);
  await back;
  paint(row, null);
}

/** 让行离开当前视图：上底色、淡出，回收站 / 垃圾的留一行撤销。 */
async function remove(
  root: HTMLElement,
  row: HTMLTableRowElement,
  button: HTMLButtonElement,
): Promise<void> {
  if (row.dataset["npBusy"] === "1") {
    return;
  }

  row.dataset["npBusy"] = "1";
  const id = row.dataset["npComment"] ?? "";
  const from = row.dataset["npStatus"] ?? "";
  const box = row.querySelector<HTMLInputElement>("input[name='ids']");
  if (box !== null) {
    box.checked = false;
  }

  if (editing?.row === row) {
    close(false);
  }

  const request = post(root, { action: button.value });
  paint(row, token(button.dataset["npFlash"] ?? "delete"));
  const fading = fadeOut(row, DEL_FADE);
  const result = await request;
  if (!result.ok) {
    // 停下、回来，标上失败的底色（wpList：stop().css('backgroundColor', '#faa').show()）
    for (const animation of row.getAnimations?.() ?? []) {
      animation.cancel();
    }

    await fading;
    row.hidden = false;
    paint(row, token("failed"));
    delete row.dataset["npBusy"];
    toast({ tone: "error", text: result.error ?? __("Comments.ThatDidNotWork") });
    return;
  }

  applyCounts(root, result);
  await fading;
  // 旧页面上的“永久删除”也可能实际移入回收站。撤销应使用服务端记录的前态。
  const deleteAction = button.value.startsWith("delete:");
  const kind = deleteAction
    ? result.status === "trashed"
      ? "trash"
      : null
    : button.dataset["npUndo"];
  if (kind === "trash" || kind === "spam") {
    const undoRow = buildUndo(row, id, deleteAction ? "" : from, kind);
    row.before(undoRow);
    // wpListDelEnd：行淡出完，撤销行淡入
    await fadeIn(undoRow, REPLY_FADE);
  } else {
    row.remove();
  }

  fillEmpty(root);
}

/** 撤销行（WordPress 的 #trash-undo-holder / #spam-undo-holder）。 */
function buildUndo(
  row: HTMLTableRowElement,
  id: string,
  from: string,
  kind: string,
): HTMLTableRowElement {
  const undoRow = make("tr", `pg-comments__undo-row is-un${kind}`);
  undoRow.id = `undo-${id}`;
  undoRow.hidden = true;
  const cell = make("td");
  cell.colSpan = cells(row).length;
  const inside = make("div", "pg-comments__undo-inside");
  const avatar = row.querySelector(".pg-comments__avatar");
  if (avatar !== null) {
    inside.append(avatar.cloneNode(true));
  }

  const author = row.querySelector(".pg-comments__name")?.textContent?.trim() ?? "";
  inside.append(make("strong", undefined, author));
  inside.append(
    kind === "trash"
      ? __("Comments.SCommentHasBeenMovedToTheTrash")
      : __("Comments.SCommentHasBeenMarkedAsSpam"),
  );
  const button = make("button", "pg-comments__undo", __("Header.Undo"));
  button.type = "button";
  button.dataset["npCommentUndo"] = kind === "trash" ? "untrash" : "unspam";
  button.dataset["npCommentId"] = id;
  button.dataset["npCommentFrom"] = from;
  inside.append(button);
  cell.append(inside);
  undoRow.append(cell);
  return undoRow;
}

async function undoRemove(root: HTMLElement, button: HTMLButtonElement): Promise<void> {
  const undoRow = button.closest<HTMLTableRowElement>("tr");
  const id = button.dataset["npCommentId"] ?? "";
  const row = document.getElementById(`comment-${id}`);
  if (undoRow === null || !(row instanceof HTMLTableRowElement)) {
    return;
  }

  const request = post(root, {
    action: `${button.dataset["npCommentUndo"] ?? "untrash"}:${id}`,
    [`from.${id}`]: button.dataset["npCommentFrom"] ?? "",
  });
  paint(undoRow, token("success"));
  await fadeOut(undoRow, DEL_FADE);
  undoRow.remove();
  paint(row, null);
  delete row.dataset["npBusy"];
  const showing = fadeIn(row, REPLY_FADE);
  const result = await request;
  if (!result.ok) {
    toast({ tone: "error", text: result.error ?? __("Comments.CouldNotUndo") });
  } else {
    applyCounts(root, result);
    // 回到哪个状态以服务端为准（from.{id} → 评论记着的原状态 → 待审）：行的待审底色跟着它
    if (result.status === "pending" || result.status === "approved") {
      setPending(row, result.status === "pending");
    } else if (result.status !== undefined) {
      row.dataset["npStatus"] = result.status;
    }
  }

  await showing;
}

// ───────── 回复 / 快速编辑 ─────────

function textarea(replyRow: HTMLElement): HTMLTextAreaElement | null {
  return replyRow.querySelector<HTMLTextAreaElement>("textarea");
}

/** 改过没提交的回复 / 编辑：问一下（WordPress discardCommentChanges）。 */
function discardChanges(): boolean {
  if (editing === null) {
    return true;
  }

  const value = textarea(editing.replyRow)?.value ?? "";
  if (value === "" || value === editing.original) {
    return true;
  }

  return window.confirm(__("Comments.AreYouSureYouWantToDoThisTheChanges"));
}

function open(trigger: HTMLElement, act: "replyto" | "edit"): void {
  const row = trigger.closest<HTMLTableRowElement>("tr[data-np-comment]");
  const template = document.getElementById("np-replyrow-template");
  if (row === null || !(template instanceof HTMLTemplateElement) || !discardChanges()) {
    return;
  }

  close(false);
  const replyRow = template.content.firstElementChild?.cloneNode(true);
  if (!(replyRow instanceof HTMLTableRowElement)) {
    return;
  }

  for (const part of replyRow.querySelectorAll<HTMLElement>("[data-np-reply-when]")) {
    part.hidden = part.dataset["npReplyWhen"] !== act;
  }

  const cell = replyRow.querySelector("td");
  if (cell !== null) {
    cell.colSpan = cells(row).filter((c) => !c.hidden).length;
  }

  const area = textarea(replyRow);
  const raw = row.querySelector<HTMLTextAreaElement>(".pg-comments__raw");
  if (act === "edit" && area !== null) {
    area.value = raw?.value ?? "";
    const name = replyRow.querySelector<HTMLInputElement>("#np-author-name");
    const email = replyRow.querySelector<HTMLInputElement>("#np-author-email");
    const url = replyRow.querySelector<HTMLInputElement>("#np-author-url");
    const guest = raw?.dataset["npGuest"] === "1";
    if (name !== null && email !== null && url !== null) {
      name.value = raw?.dataset["npAuthor"] ?? "";
      email.value = raw?.dataset["npEmail"] ?? "";
      url.value = raw?.dataset["npUrl"] ?? "";
      // 登录用户的名字、邮箱、网址跟着账户走（NetPress 存评论时用账户的值），只读
      name.readOnly = !guest;
      email.readOnly = !guest;
      url.readOnly = !guest;
    }

    const height = row.getBoundingClientRect().height;
    if (height > 120) {
      area.style.height = `${Math.min(height, 500)}px`;
    }
  }

  const label = replyRow.querySelector("[data-np-reply-label]");
  if (label !== null) {
    label.textContent = row.classList.contains("is-unapproved")
      ? __("Comments.ApproveAndReply")
      : __("Comments.Reply");
  }

  editing = {
    id: row.dataset["npComment"] ?? "",
    act,
    original: area?.value ?? "",
    row,
    replyRow,
    trigger,
  };
  replyRow.hidden = true;
  row.after(replyRow);
  trigger.setAttribute("aria-expanded", "true");
  for (const qt of replyRow.querySelectorAll<HTMLElement>("[data-np-qt]")) {
    quicktags.ensure(qt);
  }

  if (act === "edit") {
    void fadeOut(row, FAST).then(() => fadeIn(replyRow, REPLY_FADE));
  } else {
    void fadeIn(replyRow, REPLY_FADE);
  }

  const current = editing;
  window.setTimeout(() => {
    if (editing !== current) {
      return;
    }

    reveal(replyRow);
    area?.focus();
  }, 600);
}

/** 回复行露在视口里（WordPress：底边出了视口就让底边 + 35 对齐视口底；顶边在视口上方就让顶边 − 35 对齐视口顶）。 */
function reveal(replyRow: HTMLElement): void {
  const rect = replyRow.getBoundingClientRect();
  const top = rect.top + window.scrollY;
  const bottom = top + rect.height;
  const viewport = document.documentElement.clientHeight || window.innerHeight;
  if (window.scrollY + viewport - 20 < bottom) {
    window.scrollTo(0, bottom - viewport + 35);
  } else if (top - 20 < window.scrollY) {
    window.scrollTo(0, top - 35);
  }
}

/** 取消：回复行淡出（fast），再收起。 */
function revert(): void {
  if (editing === null) {
    return;
  }

  const current = editing;
  void fadeOut(current.replyRow, FAST).then(() => {
    if (editing === current) {
      close(true);
    }
  });
}

/** 收起回复行：快速编辑的原行淡回来，焦点回到触发按钮。 */
function close(focus: boolean): void {
  if (editing === null) {
    return;
  }

  const { act, row, replyRow, trigger } = editing;
  editing = null;
  const qt = replyRow.querySelector<HTMLElement>("[data-np-qt]");
  const area = textarea(replyRow);
  if (qt !== null && area !== null) {
    quicktags.closeAll(area, qt);
  }

  replyRow.remove();
  trigger.setAttribute("aria-expanded", "false");
  if (act === "edit" && row.isConnected && row.hidden) {
    paint(row, null);
    void fadeIn(row, REPLY_FADE).then(() => {
      if (focus) {
        focusTrigger(trigger);
      }
    });
  } else if (focus) {
    focusTrigger(trigger);
  }
}

/** 焦点回到「回复」「快速编辑」：行操作平时 visibility: hidden（悬停、聚焦才出现），先露出来再聚焦，之后靠 :focus-within 留着。 */
function focusTrigger(trigger: HTMLElement): void {
  const actions = trigger.closest(".np-row-actions");
  actions?.classList.add("is-visible");
  trigger.focus();
  actions?.classList.remove("is-visible");
}

async function send(root: HTMLElement): Promise<void> {
  const current = editing;
  if (current === null) {
    return;
  }

  const { replyRow, row, act, id } = current;
  const error = replyRow.querySelector<HTMLElement>("[data-np-reply-error]");
  const spinner = replyRow.querySelector<HTMLElement>("[data-np-reply-spinner]");
  if (error !== null) {
    error.hidden = true;
    error.removeAttribute("role");
  }

  if (spinner !== null) {
    spinner.hidden = false;
  }

  const fields: Record<string, string> = {
    action: `${act === "edit" ? "edit" : "reply"}:${id}`,
    body: textarea(replyRow)?.value ?? "",
  };
  if (act === "edit") {
    const name = replyRow.querySelector<HTMLInputElement>("#np-author-name");
    const email = replyRow.querySelector<HTMLInputElement>("#np-author-email");
    const url = replyRow.querySelector<HTMLInputElement>("#np-author-url");
    if (name !== null && !name.readOnly) {
      fields["authorName"] = name.value;
    }

    if (email !== null && !email.readOnly) {
      fields["authorEmail"] = email.value;
    }

    if (url !== null && !url.readOnly) {
      fields["authorUrl"] = url.value;
    }
  }

  const result = await post(root, fields);
  if (spinner !== null) {
    spinner.hidden = true;
  }

  if (editing !== current) {
    return;
  }

  if (!result.ok || result.row === undefined) {
    if (error !== null) {
      const text = error.querySelector(".np-banner__text") ?? error;
      text.textContent = result.error ?? __("Comments.NothingWasSaved");
      error.setAttribute("role", "alert");
      error.hidden = false;
    }

    return;
  }

  applyCounts(root, result);
  revert();
  const parentPending = act === "replyto" && result.parentApproved !== undefined;
  const view = root.dataset["npCommentsView"] ?? "all";
  if (parentPending && view === "pending") {
    // 「待审」视图：被回复的那条批准后离开当前视图，新回复（已批准）不插进来
    await animateBg(row, null, token("success"), NORMAL);
    await fadeOut(row, NORMAL);
    row.remove();
    fillEmpty(root);
    return;
  }

  const holder = document.createElement("tbody");
  holder.innerHTML = result.row.trim();
  const fresh = holder.querySelector<HTMLTableRowElement>("tr");
  if (fresh === null) {
    return;
  }

  if (act === "edit") {
    row.replaceWith(fresh);
    current.row = fresh;
    current.trigger =
      fresh.querySelector<HTMLElement>("[data-np-comment-inline='edit']") ?? current.trigger;
  } else {
    replyRow.after(fresh);
  }

  const success = token("success");
  await animateBg(fresh, null, success, REPLY_FADE);
  await animateBg(fresh, success, null, REPLY_FADE);
  paint(fresh, null);
  if (parentPending) {
    setPending(row, false);
    await animateBg(row, null, success, REPLY_FADE);
    await animateBg(row, success, null, REPLY_FADE);
    paint(row, null);
  }
}

function onKeyDown(event: KeyboardEvent): void {
  const target = event.target;
  if (editing === null || !(target instanceof HTMLElement) || !editing.replyRow.contains(target)) {
    return;
  }

  // 名字 / 邮箱 / 网址框里回车 = 提交（commentReply.init 的 keypress 13）
  if (event.key === "Enter" && target instanceof HTMLInputElement) {
    event.preventDefault();
    const root = target.closest<HTMLElement>(ROOT);
    if (root !== null) {
      void send(root);
    }

    return;
  }

  // 正文框里 Esc = 取消（输入法组字时不算）
  if (event.key === "Escape" && target instanceof HTMLTextAreaElement && !event.isComposing) {
    event.preventDefault();
    revert();
  }
}

/** 双击正文 = 快速编辑（回复框开着、改过东西时先问）。 */
function onDblClick(event: MouseEvent): void {
  const text = closestFrom(event.target, `${ROOT} .pg-comments__text`);
  const row = text?.closest<HTMLTableRowElement>("tr[data-np-comment]") ?? null;
  const button = row?.querySelector<HTMLElement>("[data-np-comment-inline='edit']") ?? null;
  if (row === null || button === null || row.hidden) {
    return;
  }

  if (editing === null || window.confirm(__("Comments.AreYouSureYouWantToEditThisCommentThe"))) {
    button.click();
  }
}

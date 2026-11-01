// 编辑框（NpPostbox，WordPress 的 postbox.js）的开合、上下挪与拖放。
// 容器 [data-np-postboxes="键"] 里的 [data-np-postbox]：[data-np-postbox-toggle] 或点标题切 is-closed、[data-np-postbox-up] / -down 与相邻的框换位置。
// 顺序与收起的框按「键」记在 localStorage（np.postboxes.键 = { order: [...], closed: [...] }），初始化时恢复。
// 同一页里带同一个 data-np-sortable 的几个容器是一组（编辑页的侧栏 index 1 与正文下方 index 2，照 WordPress 的 #side-sortables / #normal-sortables）：
// - 框在一列的头 / 尾时「上移 / 下移」挪到上一列的末尾 / 下一列的开头；整组第一个的「上移」、最后一个的「下移」标 aria-disabled，
//   再点就播报「模块已位于顶端位置 / 尾端位置」；只有一个框时两个按钮都藏起来。挪完播报「模块顺序已保存。」，开合后播报「屏幕选项已更新。」。
// - 标题可以拖（jQuery UI sortable：移动 2px 才开始；原框藏起来、原处放一个同高的虚线占位、跟手的是 65% 不透明的副本；
//   指针压过某个框的一半就把占位挪到它前 / 后；拖动期间 body 带 is-dragging-metaboxes，各列显出可放的底色）。松手后落在占位处并保存。
// 编辑页「显示选项」里的 [data-np-screen-box="框 id"] 勾选框：当场显隐那个框；[data-np-screen-columns] 单选切 1 / 2 栏（[data-np-post-body] 的 is-columns-1）；
// 两样都 POST 到外层 [data-np-screen-boxes="键"] 的 data-np-screen-save（ajax=1，带页面上表单里的防伪令牌），成功后播报「屏幕选项已更新。」。

import { __ } from "@netpress/i18n";

import { speak } from "./speak";
import { closestFrom } from "./util";

interface Saved {
  order?: string[];
  closed?: string[];
}

let installed = false;

/** 刚拖完：吞掉松手后那一下 click（不然点标题会开合）。 */
let justDragged = false;

/** 装上编辑框行为（幂等；DOM 换了之后重跑一次恢复顺序与收起状态）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
    document.addEventListener("change", onScreenChange);
    document.addEventListener("pointerdown", onPointerDown);
  }

  const done = new Set<HTMLElement>();
  for (const holder of document.querySelectorAll<HTMLElement>("[data-np-postboxes]")) {
    if (!done.has(holder)) {
      const group = groupOf(holder);
      group.forEach((h) => done.add(h));
      restore(group);
    }
  }

  applyScreenBoxes();
}

/** 和这个容器一组的容器（同一个 data-np-sortable），按 data-np-postboxes-index 排；没有就是它自己。 */
export function groupOf(holder: HTMLElement): HTMLElement[] {
  const key = holder.dataset["npSortable"];
  if (key === undefined || key === "") {
    return [holder];
  }

  return [
    ...document.querySelectorAll<HTMLElement>(
      `[data-np-postboxes][data-np-sortable="${CSS.escape(key)}"]`,
    ),
  ].sort(
    (a, b) =>
      Number(a.dataset["npPostboxesIndex"] ?? "0") - Number(b.dataset["npPostboxesIndex"] ?? "0"),
  );
}

function boxes(holder: HTMLElement): HTMLElement[] {
  return Array.from(holder.querySelectorAll<HTMLElement>(":scope > [data-np-postbox]"));
}

function visibleBoxes(group: HTMLElement[]): HTMLElement[] {
  return group.flatMap((holder) =>
    boxes(holder).filter((box) => !box.hidden && box.style.display !== "none"),
  );
}

function restore(group: HTMLElement[]): void {
  const byId = new Map(
    group.flatMap((holder) => boxes(holder).map((box) => [box.id, box] as const)),
  );
  for (const holder of group) {
    const saved = load(holder);
    for (const id of saved.order ?? []) {
      const box = byId.get(id);
      if (box !== undefined) {
        holder.append(box);
      }
    }
  }

  for (const holder of group) {
    const closed = new Set(load(holder).closed ?? []);
    for (const box of boxes(holder)) {
      setClosed(box, closed.has(box.id));
    }
  }

  syncMoves(group);
}

function setClosed(box: HTMLElement, closed: boolean): void {
  box.classList.toggle("is-closed", closed);
  box
    .querySelector<HTMLElement>("[data-np-postbox-toggle]")
    ?.setAttribute("aria-expanded", closed ? "false" : "true");
}

/** 上移 / 下移按钮的 aria-disabled（postboxes.updateOrderButtonsProperties）。 */
export function syncMoves(group: HTMLElement[]): void {
  const list = visibleBoxes(group);
  const all = group.flatMap((holder) => boxes(holder));
  for (const box of all) {
    const up = box.querySelector<HTMLElement>("[data-np-postbox-up]");
    const down = box.querySelector<HTMLElement>("[data-np-postbox-down]");
    up?.setAttribute("aria-disabled", box === list[0] ? "true" : "false");
    down?.setAttribute("aria-disabled", box === list[list.length - 1] ? "true" : "false");
    up?.toggleAttribute("hidden", list.length === 1);
    down?.toggleAttribute("hidden", list.length === 1);
  }
}

function onClick(event: MouseEvent): void {
  if (justDragged) {
    justDragged = false;
    if (closestFrom(event.target, "[data-np-postbox]") !== null) {
      event.preventDefault();
      return;
    }
  }

  const button = closestFrom(
    event.target,
    "[data-np-postbox-toggle], [data-np-postbox-up], [data-np-postbox-down], [data-np-postbox] > .np-postbox__head > .np-postbox__title",
  );
  const box = button?.closest<HTMLElement>("[data-np-postbox]") ?? null;
  const holder = box?.parentElement?.closest<HTMLElement>("[data-np-postboxes]") ?? null;
  if (button === null || box === null) {
    return;
  }

  // 标题里的链接照常走（postbox.js：.hndle a 不触发开合）
  if (closestFrom(event.target, "a") !== null) {
    return;
  }

  event.preventDefault();
  const group = holder === null ? [] : groupOf(holder);
  if (
    button.hasAttribute("data-np-postbox-toggle") ||
    button.classList.contains("np-postbox__title")
  ) {
    setClosed(box, !box.classList.contains("is-closed"));
    if (holder !== null) {
      save(holder);
    }

    speak(__("Columns.ScreenOptionsUpdated"));
    return;
  }

  if (holder === null) {
    return;
  }

  const up = button.hasAttribute("data-np-postbox-up");
  if (button.getAttribute("aria-disabled") === "true") {
    speak(
      up ? __("Dashboard.ThePanelIsAlreadyAtTheTop") : __("Dashboard.PanelIsAlreadyAtTheBottom"),
    );
    return;
  }

  const list = visibleBoxes([holder]);
  const index = list.indexOf(box);
  const at = group.indexOf(holder);
  if (up && index > 0) {
    list[index - 1]!.before(box);
  } else if (!up && index >= 0 && index < list.length - 1) {
    list[index + 1]!.after(box);
  } else if (up && at > 0) {
    // 这一列的第一个：挪到上一列的末尾（handleOrderBetweenSortables）
    group[at - 1]!.append(box);
  } else if (!up && at >= 0 && at < group.length - 1) {
    group[at + 1]!.prepend(box);
  } else {
    return;
  }

  button.focus();
  syncMoves(group);
  for (const each of group) {
    save(each);
  }

  speak(__("Dashboard.PanelOrderSaved"));
}

function key(holder: HTMLElement): string {
  return "np.postboxes." + (holder.dataset["npPostboxes"] ?? "");
}

function load(holder: HTMLElement): Saved {
  try {
    return (JSON.parse(localStorage.getItem(key(holder)) ?? "{}") as Saved) ?? {};
  } catch {
    return {};
  }
}

/** 记下一个容器里的顺序与收起的框。 */
export function save(holder: HTMLElement): void {
  const list = boxes(holder);
  const value: Saved = {
    order: list.map((b) => b.id),
    closed: list.filter((b) => b.classList.contains("is-closed")).map((b) => b.id),
  };
  try {
    localStorage.setItem(key(holder), JSON.stringify(value));
  } catch {
    // 存储不可用：只在本页生效
  }
}

// ───────── 显示选项 ─────────

/** 勾选框没勾的框藏起来（服务端没法给每个框都加 hidden 时兜底）。 */
function applyScreenBoxes(): void {
  for (const box of document.querySelectorAll<HTMLInputElement>("[data-np-screen-box]")) {
    const target = document.getElementById(box.dataset["npScreenBox"] ?? "");
    if (target !== null && !box.checked) {
      target.hidden = true;
    }
  }
}

function onScreenChange(event: Event): void {
  const control = event.target;
  if (!(control instanceof HTMLInputElement)) {
    return;
  }

  if (control.hasAttribute("data-np-screen-columns")) {
    // 布局：1 栏时侧栏排到编辑器下面（postboxes._pb_edit）
    for (const body of document.querySelectorAll<HTMLElement>("[data-np-post-body]")) {
      body.classList.toggle("is-columns-1", control.value === "1");
    }

    saveScreen();
    return;
  }

  if (!control.hasAttribute("data-np-screen-box")) {
    return;
  }

  const target = document.getElementById(control.dataset["npScreenBox"] ?? "");
  if (target !== null) {
    target.hidden = !control.checked;
    const holder = target.parentElement?.closest<HTMLElement>("[data-np-postboxes]");
    if (holder !== null && holder !== undefined) {
      syncMoves(groupOf(holder));
    }
  }

  saveScreen();
}

function saveScreen(): void {
  const group = document.querySelector<HTMLElement>("[data-np-screen-boxes]");
  const url = group?.dataset["npScreenSave"];
  if (group === null || url === undefined) {
    return;
  }

  const data = new FormData();
  data.append("list", group.dataset["npScreenBoxes"] ?? "");
  data.append("ajax", "1");
  for (const each of group.querySelectorAll<HTMLInputElement>("[data-np-screen-box]")) {
    data.append("columns", each.value);
    if (each.checked) {
      data.append("show", each.value);
    }
  }

  const layout = document.querySelector<HTMLInputElement>("[data-np-screen-columns]:checked");
  if (layout !== null) {
    data.append("layout", layout.value);
  }

  const token = document.querySelector<HTMLInputElement>(
    "input[name='__RequestVerificationToken']",
  )?.value;
  if (token !== undefined) {
    data.append("__RequestVerificationToken", token);
  }

  void fetch(url, { method: "POST", body: data, credentials: "same-origin", keepalive: true })
    .then((response) => {
      if (response.ok) {
        speak(__("Columns.ScreenOptionsUpdated"));
      }
    })
    .catch(() => {
      // 存不上只影响下次打开，不打扰
    });
}

// ───────── 拖放（jQuery UI sortable 的等价） ─────────

interface Drag {
  box: HTMLElement;
  group: HTMLElement[];
  startX: number;
  startY: number;
  pointerId: number;
  started: boolean;
  offsetX: number;
  offsetY: number;
  helper: HTMLElement | null;
  placeholder: HTMLElement | null;
}

let drag: Drag | null = null;

function onPointerDown(event: PointerEvent): void {
  if (event.button !== 0 || event.ctrlKey || event.metaKey) {
    return;
  }

  const title = closestFrom(
    event.target,
    "[data-np-postbox] > .np-postbox__head > .np-postbox__title",
  );
  const box = title?.closest<HTMLElement>("[data-np-postbox]") ?? null;
  const holder = box?.parentElement ?? null;
  if (
    title === null ||
    box === null ||
    holder === null ||
    !holder.matches("[data-np-postboxes][data-np-sortable]")
  ) {
    return;
  }

  drag = {
    box,
    group: groupOf(holder),
    startX: event.clientX,
    startY: event.clientY,
    pointerId: event.pointerId,
    started: false,
    offsetX: 0,
    offsetY: 0,
    helper: null,
    placeholder: null,
  };
  document.addEventListener("pointermove", onPointerMove);
  document.addEventListener("pointerup", onPointerUp);
  document.addEventListener("pointercancel", onPointerUp);
}

function begin(state: Drag, event: PointerEvent): void {
  const rect = state.box.getBoundingClientRect();
  state.started = true;
  state.offsetX = event.clientX - rect.left;
  state.offsetY = event.clientY - rect.top;
  // 占位：与原框同高（forcePlaceholderSize），虚线框
  const placeholder = document.createElement("div");
  placeholder.className = "np-postbox-placeholder";
  placeholder.style.height = `${rect.height}px`;
  state.box.before(placeholder);
  state.placeholder = placeholder;
  // 跟手的副本：65% 不透明，表单控件去掉 name / id，免得混进提交
  const helper = state.box.cloneNode(true) as HTMLElement;
  for (const each of helper.querySelectorAll("[id], [name]")) {
    each.removeAttribute("id");
    each.removeAttribute("name");
  }

  helper.removeAttribute("id");
  helper.removeAttribute("data-np-postbox");
  helper.classList.add("np-postbox--helper");
  helper.setAttribute("aria-hidden", "true");
  helper.style.width = `${rect.width}px`;
  helper.style.left = `${rect.left}px`;
  helper.style.top = `${rect.top}px`;
  document.body.append(helper);
  state.helper = helper;
  state.box.style.display = "none";
  document.body.classList.add("is-dragging-metaboxes");
}

function onPointerMove(event: PointerEvent): void {
  const state = drag;
  if (state === null || event.pointerId !== state.pointerId) {
    return;
  }

  if (!state.started) {
    // distance: 2
    if (Math.abs(event.clientX - state.startX) < 2 && Math.abs(event.clientY - state.startY) < 2) {
      return;
    }

    begin(state, event);
  }

  event.preventDefault();
  if (state.helper !== null) {
    state.helper.style.left = `${event.clientX - state.offsetX}px`;
    state.helper.style.top = `${event.clientY - state.offsetY}px`;
  }

  // 靠近窗口上下沿时自动滚（scrollSensitivity 20 / scrollSpeed 20）
  if (event.clientY < 20) {
    window.scrollBy(0, -20);
  } else if (event.clientY > window.innerHeight - 20) {
    window.scrollBy(0, 20);
  }

  movePlaceholder(state, event.clientX, event.clientY);
}

/** 指针在哪一列、压过哪个框的一半，就把占位挪过去（tolerance: pointer）。 */
function movePlaceholder(state: Drag, x: number, y: number): void {
  const placeholder = state.placeholder;
  if (placeholder === null) {
    return;
  }

  for (const holder of state.group) {
    const rect = holder.getBoundingClientRect();
    if (x < rect.left || x > rect.right || y < rect.top - 10 || y > rect.bottom + 10) {
      continue;
    }

    const items = boxes(holder).filter((box) => box !== state.box && !box.hidden);
    if (items.length === 0) {
      if (placeholder.parentElement !== holder) {
        holder.append(placeholder);
      }

      return;
    }

    for (const item of items) {
      const box = item.getBoundingClientRect();
      if (y >= box.top && y <= box.bottom) {
        if (y < box.top + box.height / 2) {
          if (placeholder.nextElementSibling !== item) {
            item.before(placeholder);
          }
        } else if (item.nextElementSibling !== placeholder) {
          item.after(placeholder);
        }

        return;
      }
    }

    const last = items[items.length - 1]!;
    if (y > last.getBoundingClientRect().bottom && last.nextElementSibling !== placeholder) {
      last.after(placeholder);
    }

    return;
  }
}

function onPointerUp(event: PointerEvent): void {
  const state = drag;
  document.removeEventListener("pointermove", onPointerMove);
  document.removeEventListener("pointerup", onPointerUp);
  document.removeEventListener("pointercancel", onPointerUp);
  drag = null;
  if (state === null || !state.started) {
    return;
  }

  if (event.type === "pointerup") {
    state.placeholder?.replaceWith(state.box);
  } else {
    state.placeholder?.remove();
  }

  state.box.style.display = "";
  state.helper?.remove();
  document.body.classList.remove("is-dragging-metaboxes");
  justDragged = true;
  window.setTimeout(() => {
    justDragged = false;
  }, 0);
  syncMoves(state.group);
  for (const holder of state.group) {
    save(holder);
  }

  speak(__("Dashboard.PanelOrderSaved"));
}

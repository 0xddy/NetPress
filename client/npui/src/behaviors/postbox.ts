// 编辑框（NpPostbox，WordPress 的 postbox）的开合与上下挪。
// 容器 [data-np-postboxes="键"] 里的 [data-np-postbox]：[data-np-postbox-toggle] 切 is-closed、[data-np-postbox-up] / -down 与相邻的框换位置。
// 顺序与收起的框按「键」记在 localStorage（np.postboxes.键 = { order: [...], closed: [...] }），初始化时恢复；
// 每列第一个框的「上移」、最后一个的「下移」标 aria-disabled（同 WordPress）。
// 编辑页「显示选项」里的 [data-np-screen-box="框 id"] 勾选框：当场显隐那个框，并把勾选状态 POST 到外层
// [data-np-screen-boxes="键"] 的 data-np-screen-save（ajax=1，带页面上表单里的防伪令牌）。

import { closestFrom } from "./util";

interface Saved {
  order?: string[];
  closed?: string[];
}

let installed = false;

/** 装上编辑框行为（幂等；DOM 换了之后重跑一次恢复顺序与收起状态）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
    document.addEventListener("change", onScreenChange);
  }

  for (const holder of document.querySelectorAll<HTMLElement>("[data-np-postboxes]")) {
    restore(holder);
  }
}

function boxes(holder: HTMLElement): HTMLElement[] {
  return Array.from(holder.querySelectorAll<HTMLElement>(":scope > [data-np-postbox]"));
}

function restore(holder: HTMLElement): void {
  const saved = load(holder);
  const present = new Map(boxes(holder).map((box) => [box.id, box]));
  for (const id of saved.order ?? []) {
    const box = present.get(id);
    if (box !== undefined) {
      holder.append(box);
    }
  }

  const closed = new Set(saved.closed ?? []);
  for (const box of boxes(holder)) {
    setClosed(box, closed.has(box.id));
  }

  syncMoves(holder);
}

function setClosed(box: HTMLElement, closed: boolean): void {
  box.classList.toggle("is-closed", closed);
  box.querySelector<HTMLElement>("[data-np-postbox-toggle]")?.setAttribute("aria-expanded", closed ? "false" : "true");
}

function syncMoves(holder: HTMLElement): void {
  const list = boxes(holder);
  list.forEach((box, i) => {
    box.querySelector<HTMLElement>("[data-np-postbox-up]")?.setAttribute("aria-disabled", i === 0 ? "true" : "false");
    box.querySelector<HTMLElement>("[data-np-postbox-down]")?.setAttribute("aria-disabled", i === list.length - 1 ? "true" : "false");
  });
}

function onClick(event: MouseEvent): void {
  const button = closestFrom(event.target, "[data-np-postbox-toggle], [data-np-postbox-up], [data-np-postbox-down]");
  const box = button?.closest<HTMLElement>("[data-np-postbox]") ?? null;
  const holder = box?.parentElement?.closest<HTMLElement>("[data-np-postboxes]") ?? null;
  if (button === null || box === null) {
    return;
  }

  event.preventDefault();
  if (button.hasAttribute("data-np-postbox-toggle")) {
    setClosed(box, !box.classList.contains("is-closed"));
  } else if (holder !== null && button.getAttribute("aria-disabled") !== "true") {
    const up = button.hasAttribute("data-np-postbox-up");
    const sibling = up ? box.previousElementSibling : box.nextElementSibling;
    if (sibling instanceof HTMLElement && sibling.hasAttribute("data-np-postbox")) {
      if (up) {
        sibling.before(box);
      } else {
        sibling.after(box);
      }

      button.focus();
      syncMoves(holder);
    }
  }

  if (holder !== null) {
    save(holder);
  }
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

function save(holder: HTMLElement): void {
  const list = boxes(holder);
  const value: Saved = { order: list.map((b) => b.id), closed: list.filter((b) => b.classList.contains("is-closed")).map((b) => b.id) };
  try {
    localStorage.setItem(key(holder), JSON.stringify(value));
  } catch {
    // 存储不可用：只在本页生效
  }
}

function onScreenChange(event: Event): void {
  const box = event.target;
  if (!(box instanceof HTMLInputElement) || !box.hasAttribute("data-np-screen-box")) {
    return;
  }

  const target = document.getElementById(box.dataset["npScreenBox"] ?? "");
  if (target !== null) {
    target.hidden = !box.checked;
  }

  const group = box.closest<HTMLElement>("[data-np-screen-boxes]");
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

  const token = document.querySelector<HTMLInputElement>("input[name='__RequestVerificationToken']")?.value;
  if (token !== undefined) {
    data.append("__RequestVerificationToken", token);
  }

  void fetch(url, { method: "POST", body: data, credentials: "same-origin", keepalive: true }).catch(() => {
    // 存不上只影响下次打开，不打扰
  });
}

// 横幅关闭与通知区折叠。
// 挂载：[data-np-dismiss-button]（点它关掉最近的 [data-np-dismiss] 祖先，值记进 localStorage np.dismissed，上限 100 条；
// 初始化时把记过的直接隐藏）；[data-np-notices]（容器里可见横幅超过 3 条时只显示前 3 条，末尾插一个「还有 n 条」按钮，点了展开全部）。

import { __, sprintf } from "@netpress/i18n";

import { fadeTo, resetFade, slideUp } from "./slide";
import { closestFrom, make, readList, writeList } from "./util";

const KEY = "np.dismissed";
const MAX = 100;

/** 被折叠起来的横幅（和用户自己关掉的区分开）。 */
const FOLDED = "data-np-folded";

/** 容器已经展开过，重新初始化时不要再折回去。 */
const EXPANDED = "data-np-expanded";

const VISIBLE_LIMIT = 3;

let installed = false;

/** 装上关闭与折叠行为（幂等；DOM 换了之后重跑一次，把记过的隐藏、重算折叠）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("click", onClick);
  }

  applyDismissed();
  collapseAll();
}

function onClick(event: MouseEvent): void {
  const more = closestFrom(event.target, ".np-notices__more");
  if (more !== null) {
    event.preventDefault();
    expand(more);
    return;
  }

  const button = closestFrom(event.target, "[data-np-dismiss-button]");
  if (button === null) {
    return;
  }

  const banner = button.closest<HTMLElement>("[data-np-dismiss]");
  if (banner === null) {
    return;
  }

  event.preventDefault();
  // 照 WordPress common.js 的 .notice-dismiss：先淡到透明（100ms），再收起（100ms）
  void fadeTo(banner, 100, 0).then(() =>
    slideUp(banner, 100).then(() => {
      resetFade(banner);
      collapseAll();
    }),
  );
  const id = banner.getAttribute("data-np-dismiss");
  if (id !== null && id.length > 0) {
    const kept = readList(KEY).filter((value) => value !== id);
    kept.push(id);
    writeList(KEY, kept, MAX);
  }
}

function applyDismissed(): void {
  const dismissed = readList(KEY);
  if (dismissed.length === 0) {
    return;
  }

  for (const id of dismissed) {
    for (const banner of document.querySelectorAll<HTMLElement>(
      `[data-np-dismiss="${CSS.escape(id)}"]`,
    )) {
      banner.hidden = true;
    }
  }
}

function collapseAll(): void {
  for (const container of document.querySelectorAll<HTMLElement>("[data-np-notices]")) {
    collapse(container);
  }
}

function collapse(container: HTMLElement): void {
  const banners = [...container.children].filter(
    (child): child is HTMLElement => child instanceof HTMLElement && !child.matches("button"),
  );

  // 用户自己关掉的不算；之前被折叠的要算回来（可能已经不到 4 条了）
  const candidates = banners.filter(
    (banner) => !banner.hidden || banner.hasAttribute(FOLDED),
  );

  for (const banner of candidates) {
    banner.removeAttribute(FOLDED);
    banner.hidden = false;
  }

  const existing = container.querySelector<HTMLButtonElement>(".np-notices__more");
  if (container.hasAttribute(EXPANDED) || candidates.length <= VISIBLE_LIMIT) {
    existing?.remove();
    return;
  }

  for (const banner of candidates.slice(VISIBLE_LIMIT)) {
    banner.hidden = true;
    banner.setAttribute(FOLDED, "");
  }

  const rest = candidates.length - VISIBLE_LIMIT;
  const label = sprintf(__("还有 {0} 条"), rest);
  if (existing !== null) {
    existing.textContent = label;
    container.append(existing);
    return;
  }

  const button = make("button", "np-btn np-btn--link np-btn--sm np-notices__more", label);
  button.type = "button";
  button.setAttribute("aria-expanded", "false");
  container.append(button);
}

function expand(button: HTMLElement): void {
  const container = button.closest<HTMLElement>("[data-np-notices]");
  if (container === null) {
    return;
  }

  container.setAttribute(EXPANDED, "");
  for (const banner of container.querySelectorAll<HTMLElement>(`[${FOLDED}]`)) {
    banner.hidden = false;
    banner.removeAttribute(FOLDED);
  }

  button.remove();
}

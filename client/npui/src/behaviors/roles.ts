// 角色页列表里「删除」没有用户的自定义角色，照 WordPress edit-tags.php 删标签（tags.js）就地完成：
// 挂载：a[data-np-role-delete="<角色名>"]（没有脚本时是去删除确认页的链接），所在 section[data-np-roles="<动作地址>"]。
// confirm（「您即将从您的站点永久删除这个项目。…」）→ 这一行的格子标 --npa-flash-delete、行里的链接与控件停用 → POST（ajax=1）→
// 成了：整行 400ms 淡出后拿掉，tablenav 的「N 项」减一，焦点移到下一行（没有就上一行，都没有就到「名称」框），读屏播报；
// 没成：底色与停用都撤回，表格上面出一条错误提示。

import { __, sprintf } from "@netpress/i18n";

import { NORMAL, fadeOut } from "./slide";
import { closestFrom, make } from "./util";

let installed = false;

/** 装上（幂等；全靠事件委托）。 */
export function init(): void {
  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("click", onClick, true);
}

function onClick(event: MouseEvent): void {
  if (
    event.defaultPrevented ||
    event.button !== 0 ||
    event.metaKey ||
    event.ctrlKey ||
    event.shiftKey
  ) {
    return;
  }

  const link = closestFrom<HTMLAnchorElement>(event.target, "[data-np-role-delete]");
  const root = link?.closest<HTMLElement>("[data-np-roles]") ?? null;
  if (link === null || root === null) {
    return;
  }

  event.preventDefault();
  event.stopPropagation();
  if (!window.confirm(__("Mediapicker.YouAreAboutToPermanentlyDeleteThisItemFromYour"))) {
    return;
  }

  void remove(root, link);
}

function setBusy(row: HTMLTableRowElement, busy: boolean, color: string): void {
  for (const cell of row.cells) {
    cell.style.backgroundColor = busy ? color : "";
  }

  row.style.pointerEvents = busy ? "none" : "";
  for (const control of row.querySelectorAll<HTMLElement>("a, button, input")) {
    if (busy) {
      control.setAttribute("tabindex", "-1");
      control.setAttribute("aria-disabled", "true");
    } else {
      control.removeAttribute("tabindex");
      control.removeAttribute("aria-disabled");
    }
  }
}

async function remove(root: HTMLElement, link: HTMLAnchorElement): Promise<void> {
  const row = link.closest("tr");
  if (row === null) {
    return;
  }

  const color = getComputedStyle(document.documentElement)
    .getPropertyValue("--npa-flash-delete")
    .trim();
  setBusy(row, true, color);
  const body = new FormData();
  body.set(
    "__RequestVerificationToken",
    document.querySelector<HTMLInputElement>("input[name='__RequestVerificationToken']")?.value ??
      "",
  );
  body.set("action", "delete");
  body.set("role", link.dataset["npRoleDelete"] ?? "");
  body.set("ajax", "1");
  let result: { ok?: boolean; message?: string; error?: string };
  try {
    const response = await fetch(root.dataset["npRoles"] ?? "/admin/_actions/roles", {
      method: "POST",
      body,
      credentials: "same-origin",
      headers: { Accept: "application/json" },
    });
    result = (await response.json()) as typeof result;
  } catch {
    result = {
      ok: false,
      error: __("Roles.AnErrorOccurredWhileProcessingYourRequestPleaseTryAgain"),
    };
  }

  root.querySelector(".pg-roles__error")?.remove();
  if (result.ok !== true) {
    setBusy(row, false, color);
    const banner = make("div", "np-banner np-banner--danger pg-roles__error");
    banner.setAttribute("role", "alert");
    const text = make("div", "np-banner__body");
    text.append(
      make(
        "span",
        "np-banner__text",
        result.error ?? __("Roles.AnErrorOccurredWhileProcessingYourRequestPleaseTryAgain"),
      ),
    );
    banner.append(text);
    root.prepend(banner);
    return;
  }

  // 焦点：下一行的标题，没有就上一行，都没有就「名称」框（tags.js 的 nextFocus）
  const next =
    (row.nextElementSibling ?? row.previousElementSibling)?.querySelector<HTMLElement>(
      "a.np-cell-title",
    ) ?? null;
  const target =
    next ?? document.querySelector<HTMLElement>(".pg-terms__form input:not([type='hidden'])");
  target?.focus();
  speak(root, result.message ?? __("Roles.Deleted"));
  await fadeOut(row, NORMAL);
  row.remove();
  for (const total of root.querySelectorAll(".np-pager__total")) {
    const count = Math.max(
      0,
      (Number.parseInt(total.textContent?.replace(/\D/g, "") ?? "", 10) || 0) - 1,
    );
    total.textContent = sprintf(__("PatternsPanel.Items"), count);
  }
}

/** 读屏播报（wp.a11y.speak 的 polite 区）。 */
function speak(root: HTMLElement, text: string): void {
  let live = root.querySelector<HTMLElement>(".pg-roles__live");
  if (live === null) {
    live = make("div", "np-sr pg-roles__live");
    live.setAttribute("aria-live", "assertive");
    root.append(live);
  }

  live.textContent = text;
}

// 命名视图只存在本机；存储中不包含令牌、回跳地址或导航目标。
import { __ } from "@netpress/i18n";

import { closestFrom } from "./util";

interface Preferences {
  perPage: number;
  hidden: string[];
  mode: "list" | "excerpt" | null;
}

interface View {
  name: string;
  query: [string, string][];
  preferences: Preferences | null;
}

let installed = false;
const busy = new WeakSet<HTMLDialogElement>();

/** 事件委托只装一次，增强导航后的对话框仍可直接使用。 */
export function init(): void {
  if (installed) return;
  installed = true;
  document.addEventListener("click", onClick);
  document.addEventListener("change", (event) => {
    const choice = closestFrom<HTMLSelectElement>(event.target, "[data-view-choice]");
    const dialog = choice?.closest<HTMLDialogElement>("dialog[data-np-saved-list-views]");
    const name = dialog?.querySelector<HTMLInputElement>("[data-view-name]");
    if (choice && name) name.value = choice.selectedOptions[0]?.textContent ?? "";
  });
}

/** 每次打开都重读当前账号与资源的记录。 */
export function open(dialog: HTMLDialogElement): void {
  init();
  status(dialog, "");
  refresh(dialog);
  if (!dialog.open) dialog.showModal();
}

function key(dialog: HTMLDialogElement): string {
  const { site, user, list } = dialog.dataset;
  if (!site || !user || !list) throw new Error("scope");
  return `np:saved-list-views:v1:${JSON.stringify([site, user, list, location.pathname])}`;
}

function normalize(name: string): string {
  return name.normalize("NFKC").replace(/\s+/gu, " ").trim();
}

function allowed(dialog: HTMLDialogElement, name: string): boolean {
  // 即使组件配置错误也不保存分页和导航信息；动作筛选仅允许组件明确列出的键。
  if (/^(page|returnurl|return_url|redirect|ajax|handler|token|__.*)$/iu.test(name)) return false;
  return (dialog.dataset["keys"] ?? "")
    .split(/\s+/u)
    .some((entry) => {
      if (entry === "term.*") {
        return name.startsWith("term.") && name.length > 5;
      }

      if (entry === "uf.*") {
        return name.length <= 180 && /^uf\.[a-z][a-z0-9-]*(?:\.[a-z][a-z0-9-]*)+$/u.test(name);
      }

      return entry === name;
    });
}

function status(dialog: HTMLDialogElement, message: string): void {
  const target = dialog.querySelector<HTMLElement>("[data-view-status]");
  if (target) target.textContent = message;
}

function validView(value: unknown, dialog: HTMLDialogElement): value is View {
  if (!value || typeof value !== "object") return false;
  const view = value as View;
  if (
    typeof view.name !== "string" ||
    !view.name ||
    normalize(view.name) !== view.name ||
    view.name.length > 80
  )
    return false;
  if (
    !Array.isArray(view.query) ||
    !view.query.every(
      (pair) =>
        Array.isArray(pair) &&
        pair.length === 2 &&
        typeof pair[0] === "string" &&
        typeof pair[1] === "string" &&
        allowed(dialog, pair[0]),
    )
  )
    return false;
  const p = view.preferences;
  return (
    p === null ||
    (!!p &&
      typeof p === "object" &&
      Number.isSafeInteger(p.perPage) &&
      p.perPage >= 1 &&
      Array.isArray(p.hidden) &&
      p.hidden.every((column) => typeof column === "string") &&
      (p.mode === null || p.mode === "list" || p.mode === "excerpt"))
  );
}

function read(dialog: HTMLDialogElement): View[] | null {
  try {
    const raw = localStorage.getItem(key(dialog));
    if (raw === null) return [];
    let parsed: unknown;
    try {
      parsed = JSON.parse(raw);
    } catch {
      status(dialog, __("SavedViews.InvalidData"));
      return [];
    }
    if (!Array.isArray(parsed)) {
      status(dialog, __("SavedViews.InvalidData"));
      return [];
    }
    const views: View[] = [];
    for (const item of parsed) {
      if (!validView(item, dialog) || views.some((view) => view.name === item.name)) {
        status(dialog, __("SavedViews.InvalidData"));
        continue;
      }
      // 只取已知字段，不把历史扩展字段重新写回存储。
      views.push({
        name: item.name,
        query: item.query,
        preferences:
          item.preferences === null
            ? null
            : {
                perPage: item.preferences.perPage,
                hidden: item.preferences.hidden,
                mode: item.preferences.mode,
              },
      });
    }
    return views;
  } catch {
    status(dialog, __("SavedViews.StorageUnavailable"));
    return null;
  }
}

function write(dialog: HTMLDialogElement, views: View[]): boolean {
  try {
    localStorage.setItem(key(dialog), JSON.stringify(views));
    return true;
  } catch {
    status(dialog, __("SavedViews.StorageUnavailable"));
    return false;
  }
}

function refresh(dialog: HTMLDialogElement, selected?: string): void {
  const choice = dialog.querySelector<HTMLSelectElement>("[data-view-choice]");
  if (!choice) return;
  const views = read(dialog);
  choice.replaceChildren();
  for (const view of views ?? []) choice.add(new Option(view.name, view.name));
  if (selected !== undefined) choice.value = selected;
  for (const button of dialog.querySelectorAll<HTMLButtonElement>(
    "[data-view-apply], [data-view-delete]",
  )) {
    button.disabled = !views?.length;
  }
  const name = dialog.querySelector<HTMLInputElement>("[data-view-name]");
  if (name) name.value = choice.selectedOptions[0]?.textContent ?? "";
  if (views?.length === 0 && !dialog.querySelector("[data-view-status]")?.textContent)
    status(dialog, __("SavedViews.Empty"));
}

function formOf(dialog: HTMLDialogElement): HTMLFormElement | null {
  return (
    [...document.querySelectorAll<HTMLFormElement>("form.np-screen-meta__form")].find(
      (form) =>
        form.querySelector<HTMLInputElement>("input[name='list']")?.value ===
        dialog.dataset["list"],
    ) ?? null
  );
}

function capture(dialog: HTMLDialogElement, name: string): View {
  const form = formOf(dialog);
  const perPage = form?.querySelector<HTMLInputElement>("input[name='perPage']");
  const mode = form?.querySelector<HTMLInputElement>("input[name='mode'][checked]")?.value;
  return {
    name,
    query: [...new URL(location.href).searchParams].filter(([k]) => allowed(dialog, k)),
    preferences: perPage
      ? {
          perPage: Number(perPage.defaultValue),
          hidden: [...form!.querySelectorAll<HTMLInputElement>("input[name='show']")]
            .filter((box) => !box.checked)
            .map((box) => box.value),
          mode: mode === "list" || mode === "excerpt" ? mode : null,
        }
      : null,
  };
}

function onClick(event: MouseEvent): void {
  const button = closestFrom<HTMLButtonElement>(
    event.target,
    "[data-view-save], [data-view-delete], [data-view-apply]",
  );
  const dialog = button?.closest<HTMLDialogElement>("dialog[data-np-saved-list-views]");
  if (!button || !dialog || busy.has(dialog)) return;
  event.preventDefault();
  status(dialog, "");
  const views = read(dialog);
  if (views === null) return;
  if (button.hasAttribute("data-view-save")) {
    const name = normalize(dialog.querySelector<HTMLInputElement>("[data-view-name]")?.value ?? "");
    if (!name || name.length > 80) {
      status(dialog, __("SavedViews.InvalidName"));
      return;
    }
    const view = capture(dialog, name);
    if (!validView(view, dialog)) {
      status(dialog, __("SavedViews.InvalidData"));
      return;
    }
    const next = views.filter((item) => item.name !== name);
    next.push(view);
    if (write(dialog, next)) {
      refresh(dialog, name);
      status(dialog, __("SavedViews.Saved"));
    }
    return;
  }
  const name = dialog.querySelector<HTMLSelectElement>("[data-view-choice]")?.value;
  const view = views.find((item) => item.name === name);
  if (!view) {
    refresh(dialog);
    return;
  }
  if (button.hasAttribute("data-view-delete")) {
    if (
      write(
        dialog,
        views.filter((item) => item !== view),
      )
    ) {
      refresh(dialog);
      status(dialog, __("SavedViews.Deleted"));
    }
  } else {
    void apply(dialog, view);
  }
}

async function apply(dialog: HTMLDialogElement, view: View): Promise<void> {
  const scope = key(dialog);
  busy.add(dialog);
  try {
    // 导航目标只由当前路径和允许的查询键组成，永远不信任存储内的 URL。
    const target = new URL(location.href);
    target.search = "";
    target.hash = "";
    for (const [name, value] of view.query)
      if (allowed(dialog, name)) target.searchParams.append(name, value);
    const form = formOf(dialog);
    if (form && view.preferences) {
      const endpoint = new URL(form.action, location.href);
      const token = form.querySelector<HTMLInputElement>(
        "input[name='__RequestVerificationToken']",
      )?.value;
      if (endpoint.origin !== location.origin || !token) throw new Error("form");
      const data = new FormData();
      data.set("list", dialog.dataset["list"]!);
      data.set("ajax", "1");
      data.set("__RequestVerificationToken", token);
      const input = form.querySelector<HTMLInputElement>("input[name='perPage']");
      const min = Number(input?.min || 1);
      const max = Number(input?.max || Number.MAX_SAFE_INTEGER);
      data.set("perPage", String(Math.min(max, Math.max(min, view.preferences.perPage))));
      for (const column of form.querySelectorAll<HTMLInputElement>("input[name='columns']")) {
        data.append("columns", column.value);
        if (!view.preferences.hidden.includes(column.value)) data.append("show", column.value);
      }
      if (
        view.preferences.mode &&
        form.querySelector(`input[name='mode'][value='${view.preferences.mode}']`)
      )
        data.set("mode", view.preferences.mode);
      const response = await fetch(endpoint.href, {
        method: "POST",
        body: data,
        credentials: "same-origin",
        redirect: "error",
      });
      if (response.status !== 204) throw new Error("save");
    }
    // 异步保存期间增强导航或账号切换，不再替旧页面导航。
    if (!dialog.isConnected || scope !== key(dialog)) return;
    if (window.Blazor?.navigateTo) window.Blazor.navigateTo(target.href);
    else location.assign(target.href);
  } catch {
    if (dialog.isConnected) status(dialog, __("SavedViews.ApplyFailed"));
  } finally {
    busy.delete(dialog);
  }
}

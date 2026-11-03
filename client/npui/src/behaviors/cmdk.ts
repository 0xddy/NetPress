// 命令面板（规范 P03）。
// 挂载：[data-np-cmdk]（面板外层遮罩，初始 hidden）、[data-np-cmdk-input]、[data-np-cmdk-list]、
// [data-np-cmdk-open]（顶栏入口）、#np-cmdk-data（嵌在页面里的命令 JSON）。
// Ctrl+K / ⌘K 或点入口打开，Esc 或点遮罩本身关闭，焦点回触发按钮；Tab 在面板里循环。
// 过滤：去首尾空白、不分大小写，label 或 keywords 命中即算；空串时先「最近使用」（localStorage np.cmdk.recent，5 条）再全部命令。
// 输入 ≥ 2 字且停顿 300ms 后查 /api/v1/search，命中作「内容」分组追加在命令之后；请求失败静默。

import { __ } from "@netpress/i18n";

import { open as openSavedListViews } from "./saved-list-views";
import { closestFrom, make, readList, writeList } from "./util";

const RECENT_KEY = "np.cmdk.recent";
const RECENT_MAX = 5;
const SEARCH_MIN = 2;
const SEARCH_DELAY = 300;
const SAVED_VIEWS_ID = "netpress:saved-list-views";

interface Command {
  id: string;
  label: string;
  url: string;
  group: string;
  keywords: string[];
}

interface Hit {
  title: string;
  url: string;
  type: string;
}

let installed = false;
let commands: Command[] = [];
let commandsSource: Element | null = null;
let items: HTMLAnchorElement[] = [];
let activeIndex = -1;
let trigger: HTMLElement | null = null;
let searchTimer = 0;
let searchSeq = 0;
let hits: Hit[] = [];
let hitsQuery = "";

/** 装上命令面板（幂等；DOM 换了之后重读一次命令 JSON）。 */
export function init(): void {
  if (!installed) {
    installed = true;
    document.addEventListener("keydown", onKeyDown);
    document.addEventListener("click", onClick);
    document.addEventListener("input", onInput);
  }

  loadCommands();
}

function root(): HTMLElement | null {
  return document.querySelector<HTMLElement>("[data-np-cmdk]");
}

function panel(): HTMLElement | null {
  return root()?.querySelector<HTMLElement>(".np-cmdk") ?? null;
}

function input(): HTMLInputElement | null {
  return root()?.querySelector<HTMLInputElement>("[data-np-cmdk-input]") ?? null;
}

function list(): HTMLElement | null {
  return root()?.querySelector<HTMLElement>("[data-np-cmdk-list]") ?? null;
}

function isOpen(): boolean {
  const element = root();
  return element !== null && !element.hidden;
}

function loadCommands(): void {
  const script = document.getElementById("np-cmdk-data");
  if (script === null) {
    commands = [];
    commandsSource = null;
    return;
  }

  if (script === commandsSource) {
    return;
  }

  commandsSource = script;
  commands = [];
  let parsed: unknown;
  try {
    parsed = JSON.parse(script.textContent ?? "[]");
  } catch {
    // 嵌的 JSON 坏了：当作没有命令
    return;
  }

  if (!Array.isArray(parsed)) {
    return;
  }

  for (const entry of parsed) {
    if (typeof entry !== "object" || entry === null) {
      continue;
    }

    const record = entry as Record<string, unknown>;
    const id = record["id"];
    const label = record["label"];
    const url = record["url"];
    if (typeof id !== "string" || typeof label !== "string" || typeof url !== "string") {
      continue;
    }

    const rawKeywords = record["keywords"];
    commands.push({
      id,
      label,
      url,
      group: typeof record["group"] === "string" ? record["group"] : __("CommandPalette.Command"),
      keywords: Array.isArray(rawKeywords)
        ? rawKeywords.filter((value): value is string => typeof value === "string")
        : [],
    });
  }
}

function open(from: HTMLElement | null): void {
  const element = root();
  const field = input();
  if (element === null || field === null) {
    return;
  }

  trigger = from;
  loadCommands();
  element.hidden = false;
  field.value = "";
  hits = [];
  hitsQuery = "";
  render("");
  field.focus();
}

function close(): void {
  const element = root();
  if (element === null || element.hidden) {
    return;
  }

  window.clearTimeout(searchTimer);
  element.hidden = true;
  items = [];
  activeIndex = -1;
  const back = trigger;
  trigger = null;
  if (back !== null && back.isConnected) {
    back.focus();
  }
}

// ───────── 渲染 ─────────

function matches(command: Command, query: string): boolean {
  if (query.length === 0) {
    return true;
  }

  if (command.label.toLowerCase().includes(query)) {
    return true;
  }

  return command.keywords.some((keyword) => keyword.toLowerCase().includes(query));
}

function render(rawQuery: string): void {
  const container = list();
  const field = input();
  if (container === null || field === null) {
    return;
  }

  const query = rawQuery.trim().toLowerCase();
  const available = document.querySelector("dialog[data-np-saved-list-views]")
    ? [
        ...commands,
        {
          id: SAVED_VIEWS_ID,
          label: __("SavedViews.Title"),
          url: "#np-saved-list-views",
          group: __("CommandPalette.Command"),
          keywords: [],
        },
      ]
    : commands;
  container.textContent = "";
  items = [];
  activeIndex = -1;

  if (query.length === 0) {
    const recent = readList(RECENT_KEY)
      .slice()
      .reverse()
      .map((id) => available.find((command) => command.id === id))
      .filter((command): command is Command => command !== undefined)
      .slice(0, RECENT_MAX);
    addGroup(container, __("InserterLibrary.RecentlyUsed"), recent);
  }

  const found = available.filter((command) => matches(command, query));
  const groups = new Map<string, Command[]>();
  for (const command of found) {
    const bucket = groups.get(command.group);
    if (bucket === undefined) {
      groups.set(command.group, [command]);
      continue;
    }

    bucket.push(command);
  }

  for (const [group, entries] of groups) {
    addGroup(container, group, entries);
  }

  if (hits.length > 0 && hitsQuery === query) {
    container.append(groupTitle(__("CommandPalette.Content")));
    for (const hit of hits) {
      container.append(item(hit.url, hit.title, hit.type, null));
    }
  }

  if (items.length === 0) {
    container.append(make("div", "np-cmdk__empty", __("Cmdk.NoMatchingCommands")));
    field.removeAttribute("aria-activedescendant");
    return;
  }

  setActive(0);
}

function addGroup(container: HTMLElement, title: string, entries: readonly Command[]): void {
  if (entries.length === 0) {
    return;
  }

  container.append(groupTitle(title));
  for (const command of entries) {
    container.append(item(command.url, command.label, null, command.id));
  }
}

function groupTitle(title: string): HTMLElement {
  const element = make("div", "np-cmdk__group", title);
  element.setAttribute("role", "presentation");
  return element;
}

function item(
  url: string,
  label: string,
  meta: string | null,
  id: string | null,
): HTMLAnchorElement {
  const link = make("a", "np-cmdk__item");
  link.id = `np-cmdk-i-${String(items.length)}`;
  link.href = url;
  link.setAttribute("role", "option");
  link.setAttribute("aria-selected", "false");
  if (id !== null) {
    link.dataset["npCmdkId"] = id;
  }

  // 图标容器先留空：行为层不画 svg，等命令带上图标名再补
  link.append(make("span", "np-cmdk__item-icon"));
  const main = make("span", "np-cmdk__item-main");
  main.append(make("span", undefined, label));
  link.append(main);
  if (meta !== null) {
    link.append(make("span", "np-cmdk__item-meta", meta));
  }

  items.push(link);
  return link;
}

function setActive(index: number): void {
  const field = input();
  if (items.length === 0 || field === null) {
    return;
  }

  const next = (index + items.length) % items.length;
  for (const [i, element] of items.entries()) {
    element.setAttribute("aria-selected", i === next ? "true" : "false");
  }

  activeIndex = next;
  const active = items[next];
  if (active === undefined) {
    return;
  }

  field.setAttribute("aria-activedescendant", active.id);
  active.scrollIntoView({ block: "nearest" });
}

function remember(id: string): void {
  const kept = readList(RECENT_KEY).filter((value) => value !== id);
  kept.push(id);
  writeList(RECENT_KEY, kept, RECENT_MAX);
}

function go(link: HTMLAnchorElement): void {
  const id = link.dataset["npCmdkId"];
  if (id !== undefined) {
    remember(id);
  }

  const url = link.getAttribute("href");
  close();
  if (id === SAVED_VIEWS_ID) {
    const dialog = document.querySelector<HTMLDialogElement>("dialog[data-np-saved-list-views]");
    if (dialog) openSavedListViews(dialog);
    return;
  }
  if (url !== null && url.length > 0) {
    location.assign(url);
  }
}

// ───────── 内容搜索 ─────────

function scheduleSearch(rawQuery: string): void {
  window.clearTimeout(searchTimer);
  const query = rawQuery.trim();
  if (query.length < SEARCH_MIN) {
    if (hits.length > 0) {
      hits = [];
      hitsQuery = "";
      render(rawQuery);
    }

    return;
  }

  searchTimer = window.setTimeout(() => {
    void search(query);
  }, SEARCH_DELAY);
}

async function search(query: string): Promise<void> {
  const seq = ++searchSeq;
  let payload: unknown;
  try {
    const response = await fetch(`/api/v1/search?q=${encodeURIComponent(query)}`, {
      headers: { Accept: "application/json" },
    });
    if (!response.ok) {
      return;
    }

    payload = await response.json();
  } catch {
    // 离线或端点不可用：静默，只留命令
    return;
  }

  if (seq !== searchSeq || !isOpen()) {
    return;
  }

  const found: Hit[] = [];
  const rawItems = (payload as { items?: unknown } | null)?.items;
  if (Array.isArray(rawItems)) {
    for (const entry of rawItems) {
      if (typeof entry !== "object" || entry === null) {
        continue;
      }

      const record = entry as Record<string, unknown>;
      const title = record["title"];
      const url = record["url"];
      if (typeof title !== "string" || typeof url !== "string" || url.length === 0) {
        continue;
      }

      found.push({ title, url, type: typeof record["type"] === "string" ? record["type"] : "" });
    }
  }

  hits = found;
  hitsQuery = query.toLowerCase();
  render(input()?.value ?? query);
}

// ───────── 事件 ─────────

function onInput(event: Event): void {
  if (!isOpen() || closestFrom(event.target, "[data-np-cmdk-input]") === null) {
    return;
  }

  const value = input()?.value ?? "";
  render(value);
  scheduleSearch(value);
}

function onClick(event: MouseEvent): void {
  const opener = closestFrom(event.target, "[data-np-cmdk-open]");
  if (opener !== null) {
    event.preventDefault();
    open(opener);
    return;
  }

  if (!isOpen()) {
    return;
  }

  if (event.target === root()) {
    close();
    return;
  }

  const link = closestFrom<HTMLAnchorElement>(event.target, "a.np-cmdk__item");
  if (link !== null) {
    const id = link.dataset["npCmdkId"];
    if (id === SAVED_VIEWS_ID) {
      event.preventDefault();
      go(link);
      return;
    }
    if (id !== undefined) {
      remember(id);
    }
  }
}

function onKeyDown(event: KeyboardEvent): void {
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k") {
    event.preventDefault();
    if (isOpen()) {
      close();
      return;
    }

    open(document.querySelector<HTMLElement>("[data-np-cmdk-open]"));
    return;
  }

  if (!isOpen()) {
    return;
  }

  if (event.key === "Escape") {
    event.preventDefault();
    close();
    return;
  }

  if (event.key === "ArrowDown") {
    event.preventDefault();
    setActive(activeIndex + 1);
    return;
  }

  if (event.key === "ArrowUp") {
    event.preventDefault();
    setActive(activeIndex - 1);
    return;
  }

  if (event.key === "Enter") {
    const active = items[activeIndex];
    if (active !== undefined) {
      event.preventDefault();
      go(active);
    }

    return;
  }

  if (event.key === "Tab") {
    trapTab(event);
  }
}

function trapTab(event: KeyboardEvent): void {
  const box = panel();
  if (box === null) {
    return;
  }

  // 列表项用 aria-activedescendant 走，不参与 Tab 循环
  const stops = [...box.querySelectorAll<HTMLElement>("input, button")].filter(
    (element) => !element.matches(".np-cmdk__item") && !element.hasAttribute("disabled"),
  );
  if (stops.length === 0) {
    return;
  }

  const first = stops[0];
  const last = stops[stops.length - 1];
  if (first === undefined || last === undefined) {
    return;
  }

  const active = document.activeElement;
  if (event.shiftKey ? active === first || !box.contains(active) : active === last) {
    event.preventDefault();
    (event.shiftKey ? last : first).focus();
  }
}

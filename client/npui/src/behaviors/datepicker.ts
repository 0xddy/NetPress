// 日期 / 日期时间选择器（规范 C11）。挂载：.np-app 里的 input[type="date"] 与 input[type="datetime-local"]。
// 没有脚本时就是原生输入框；有脚本时换成文本框（2026-10-25、2026-10-25 08:00）+ 左侧日历图标 + 有值时右侧清除，
// 点一下或按 ↓ 弹 NP/UI 面板（挂在打开的原生 dialog 或 body 上，np-scope）：
// - 日期面板：周一开头，今天加粗带圆点，选中石墨实心；不在本月的日子也能点（跳到那个月）；点标题切到月份；点日子就写回并关闭。
// - 日期时间面板：左日历、右时 / 分两列（分钟步长默认 5，已有值不在步长上也列出来），点「确定」才写回；「现在」按站点时区填入。
// 直接键入也行：认 2026-10-23、2026/10/23、20261023（日期时间再跟 08:00），失焦后统一写法；写错保留原文并标 aria-invalid。
// 提交的仍是这个输入框本身：服务端 yyyy-MM-ddTHH:mm 与 yyyy-MM-dd HH:mm 都认。
// 站点时区的偏移从 <meta name="np-utc-offset">（分钟）读，读不到用浏览器的。

import { __, sprintf, currentLocale } from "@netpress/i18n";

import { closestFrom, icon, make } from "./util";

type Kind = "date" | "datetime";

/** 一个日子（月份 1–12）。 */
interface Day {
  y: number;
  m: number;
  d: number;
}

/** 日子加时分。 */
interface Value extends Day {
  h: number;
  min: number;
}

interface State {
  input: HTMLInputElement;
  kind: Kind;
  panel: HTMLElement;
  dialog: HTMLDialogElement | null;
  /** 正在看的月份。 */
  view: { y: number; m: number };
  mode: "days" | "months";
  /** 面板里的选择；日期时间面板点「确定」才写回输入框。 */
  sel: Value | null;
  /** 键盘焦点所在的日子（方向键移动的是它）。 */
  focus: Day;
}

const KINDS: Record<string, Kind> = { date: "date", "datetime-local": "datetime" };
const GAP = 4;
const EDGE = 8;

let installed = false;
let open: State | null = null;
let serial = 0;

/** 把还没增强的日期输入框换成选择器（每次换页都跑；document 级事件只装一次）。 */
export function init(): void {
  if (open !== null && !open.input.isConnected) {
    close(false);
  }

  for (const input of document.querySelectorAll<HTMLInputElement>(
    '.np-app input[type="date"], .np-app input[type="datetime-local"]',
  )) {
    enhance(input);
  }

  if (installed) {
    return;
  }

  installed = true;
  document.addEventListener("click", onClick);
  document.addEventListener("keydown", onDialogEscape, true);
  document.addEventListener("keydown", onKeyDown);
  document.addEventListener("close", onDialogClose, true);
  document.addEventListener("focusin", onFocusIn);
  document.addEventListener("change", onChange);
  document.addEventListener("input", onInput);
  window.addEventListener("resize", place, { passive: true });
  window.addEventListener("scroll", place, { passive: true, capture: true });
}

function enhance(input: HTMLInputElement): void {
  const kind = KINDS[input.type];
  if (kind === undefined) {
    return;
  }

  // 服务端回显的原文：原生 datetime-local 不认带空格的值，input.value 会是空串
  const raw = input.getAttribute("value") ?? input.value;
  input.type = "text";
  input.dataset["npDate"] = kind;
  const parsed = parse(raw, kind);
  input.value = parsed === null ? raw : format(parsed, kind);
  input.autocomplete = "off";
  input.classList.add("np-num");
  input.setAttribute("role", "combobox");
  input.setAttribute("aria-haspopup", "dialog");
  input.setAttribute("aria-expanded", "false");
  if (input.placeholder.length === 0) {
    input.placeholder = kind === "date" ? __("Datepicker.YYYYMMDD") : __("Datepicker.YYYYMMDDHHMm");
  }

  // 工具条里的日期范围（np-range）自己有图标与外框，只换输入框
  if (input.closest(".np-range") === null && !input.disabled && !input.readOnly) {
    wrap(input);
  }
}

function wrap(input: HTMLInputElement): void {
  const box = make("span", "np-input-wrap np-input-wrap--icon np-input-wrap--end");
  input.before(box);
  const lead = make("span", "np-input-wrap__icon");
  lead.append(svg("calendar", 16));
  const end = make("span", "np-input-wrap__end");
  const clear = make("button", "np-icon-btn np-icon-btn--xs");
  clear.type = "button";
  clear.dataset["npDateClear"] = "";
  clear.setAttribute(
    "aria-label",
    input.dataset["npDate"] === "date" ? __("Datepicker.ClearDate") : __("Datepicker.ClearTime"),
  );
  clear.append(icon("close", 14));
  end.append(clear);
  box.append(lead, input, end);
  syncClear(input);
}

function syncClear(input: HTMLInputElement): void {
  const clear = input.parentElement?.querySelector<HTMLElement>("[data-np-date-clear]");
  if (clear !== undefined && clear !== null) {
    clear.hidden = input.value.trim().length === 0;
  }
}

// ── 事件 ──

function onClick(event: MouseEvent): void {
  const clear = closestFrom(event.target, "[data-np-date-clear]");
  if (clear !== null) {
    const input = clear
      .closest(".np-input-wrap")
      ?.querySelector<HTMLInputElement>("input[data-np-date]");
    if (input !== null && input !== undefined) {
      event.preventDefault();
      close(false);
      write(input, null);
      input.focus();
    }

    return;
  }

  if (open !== null && open.panel.contains(event.target as Node)) {
    const target = closestFrom(event.target, "[data-key]");
    if (target !== null && !(target as HTMLButtonElement).disabled) {
      event.preventDefault();
      act(target.dataset["key"] ?? "");
    }

    return;
  }

  const input = closestFrom<HTMLInputElement>(event.target, "input[data-np-date]");
  if (input !== null) {
    if (open?.input !== input && !input.disabled && !input.readOnly) {
      show(input, false);
    }

    return;
  }

  if (open !== null) {
    close(false);
  }
}

/** 日期面板先于外层弹窗及其内部弹层处理 Escape。 */
function onDialogEscape(event: KeyboardEvent): void {
  if (event.key !== "Escape" || open === null || open.dialog === null) {
    return;
  }

  const { input, panel } = open;
  if (event.target !== input && !panel.contains(event.target as Node)) {
    return;
  }

  event.preventDefault();
  event.stopPropagation();
  if (event.target === input) {
    normalize(input);
  }

  close(true);
}

function onDialogClose(event: Event): void {
  const dialog = open?.dialog;
  if (dialog && dialog === event.target && !dialog.open) {
    close(false);
  }
}

function onKeyDown(event: KeyboardEvent): void {
  const input = closestFrom<HTMLInputElement>(event.target, "input[data-np-date]");
  if (input !== null) {
    if (event.key === "ArrowDown" && !input.readOnly && !input.disabled) {
      event.preventDefault();
      show(input, true);
    } else if (open?.input === input && (event.key === "Escape" || event.key === "Enter")) {
      event.preventDefault();
      normalize(input);
      close(false);
    }

    return;
  }

  if (open === null || !open.panel.contains(event.target as Node)) {
    return;
  }

  if (event.key === "Escape") {
    event.preventDefault();
    close(true);
    return;
  }

  const target = event.target as HTMLElement;
  if (target.classList.contains("np-day") && open.mode === "days") {
    const step = dayStep(event);
    if (step !== null) {
      event.preventDefault();
      moveFocus(step);
    }
  } else if (
    target.classList.contains("np-timecell") &&
    (event.key === "ArrowUp" || event.key === "ArrowDown")
  ) {
    event.preventDefault();
    const cells = [...(target.parentElement?.querySelectorAll<HTMLElement>(".np-timecell") ?? [])];
    const next = cells[cells.indexOf(target) + (event.key === "ArrowUp" ? -1 : 1)];
    next?.focus();
  }
}

function onFocusIn(event: FocusEvent): void {
  if (open === null) {
    return;
  }

  const target = event.target as Node;
  if (!open.panel.contains(target) && target !== open.input) {
    close(false);
  }
}

function onChange(event: Event): void {
  const input = closestFrom<HTMLInputElement>(event.target, "input[data-np-date]");
  if (input !== null) {
    normalize(input);
  }
}

function onInput(event: Event): void {
  const input = closestFrom<HTMLInputElement>(event.target, "input[data-np-date]");
  if (input !== null) {
    syncClear(input);
  }
}

// ── 面板 ──

function show(input: HTMLInputElement, focusGrid: boolean): void {
  close(false);
  const kind = input.dataset["npDate"] === "date" ? "date" : "datetime";
  const sel = parse(input.value, kind);
  const base: Day = sel ?? siteNow();
  const dialog = input.closest<HTMLDialogElement>("dialog[open]");
  const panel = make("div", "np-scope np-picker np-picker--float");
  panel.id = `np-date-panel-${String(++serial)}`;
  panel.setAttribute("role", "dialog");
  panel.setAttribute(
    "aria-label",
    kind === "date" ? __("Datepicker.SelectDate") : __("Datepicker.SelectDateAndTime"),
  );
  open = {
    input,
    kind,
    panel,
    dialog,
    view: { y: base.y, m: base.m },
    mode: "days",
    sel,
    focus: dayOf(base),
  };
  render();
  (dialog ?? document.body).append(panel);
  if (dialog !== null && typeof panel.showPopover === "function") {
    // 留在 dialog 的交互范围内，同时避免受抽屉的动画变换和 overflow 裁剪。
    panel.setAttribute("popover", "manual");
    panel.style.inset = "auto";
    panel.style.margin = "0";
    panel.style.border = "0";
    panel.style.padding = "0";
    panel.showPopover();
  }

  input.setAttribute("aria-expanded", "true");
  input.setAttribute("aria-controls", panel.id);
  place();
  centerTimes();
  if (focusGrid) {
    panel.querySelector<HTMLElement>('.np-day[tabindex="0"]')?.focus();
  }
}

function close(refocus: boolean): void {
  const state = open;
  if (state === null) {
    return;
  }

  open = null;
  state.panel.remove();
  state.input.setAttribute("aria-expanded", "false");
  state.input.removeAttribute("aria-controls");
  if (refocus) {
    state.input.focus();
  }
}

function place(): void {
  if (open === null) {
    return;
  }

  const anchor = open.input.closest<HTMLElement>(".np-input-wrap, .np-range") ?? open.input;
  const rect = anchor.getBoundingClientRect();
  // 可视区不含页面滚动条：贴右边时别压到滚动条下面
  const { clientWidth: width, clientHeight: height } = document.documentElement;
  if (open.dialog !== null) {
    open.panel.style.maxHeight = `${String(Math.max(0, height - EDGE * 2))}px`;
  }

  const box = open.panel.getBoundingClientRect();
  let top = rect.bottom + GAP;
  if (top + box.height > height - EDGE && rect.top - GAP - box.height >= EDGE) {
    top = rect.top - GAP - box.height;
  }

  if (open.dialog !== null) {
    top = Math.max(EDGE, Math.min(top, height - EDGE - box.height));
  }

  const left = Math.max(EDGE, Math.min(rect.left, width - EDGE - box.width));
  open.panel.style.setProperty("top", `${String(Math.round(top))}px`);
  open.panel.style.setProperty("left", `${String(Math.round(left))}px`);
}

/** 打开时把选中的时、分滚到列中间。 */
function centerTimes(): void {
  for (const column of open?.panel.querySelectorAll<HTMLElement>(".np-timecol") ?? []) {
    const cell = column.querySelector<HTMLElement>('[aria-selected="true"]');
    if (cell !== null) {
      column.scrollTop = cell.offsetTop - column.clientHeight / 2 + cell.offsetHeight / 2;
    }
  }
}

/** 重画面板：保住焦点所在的那个键与时分列的滚动位置。 */
function render(): void {
  const state = open;
  if (state === null) {
    return;
  }

  const active = document.activeElement;
  const key =
    active instanceof HTMLElement && state.panel.contains(active)
      ? active.dataset["key"]
      : undefined;
  const scrolls = [...state.panel.querySelectorAll<HTMLElement>(".np-timecol")].map(
    (c) => c.scrollTop,
  );

  const main = make("div", "np-picker__main");
  const body = make("div", "np-picker__body");
  body.append(state.mode === "days" ? calendar(state) : months(state));
  if (state.kind === "datetime") {
    body.append(times(state));
  }

  main.append(body, foot(state));
  state.panel.replaceChildren(main);
  state.panel.querySelectorAll<HTMLElement>(".np-timecol").forEach((column, i) => {
    column.scrollTop = scrolls[i] ?? 0;
  });

  if (key !== undefined) {
    const again = state.panel.querySelector<HTMLElement>(`[data-key="${CSS.escape(key)}"]`);
    (again ?? state.panel.querySelector<HTMLElement>('.np-day[tabindex="0"]'))?.focus();
  }
}

/** 中文保留原有日期写法，其他语言按当前区域排列；UTC 只承载日历字段。 */
function calendarDate(date: Date, options: Intl.DateTimeFormatOptions, source: string): string {
  return currentLocale() === "zh-CN"
    ? source
    : new Intl.DateTimeFormat(currentLocale(), { ...options, timeZone: "UTC" }).format(date);
}

function calendar(state: State): HTMLElement {
  const { y, m } = state.view;
  const month = calendarDate(
    new Date(Date.UTC(y, m - 1, 1)),
    { year: "numeric", month: "long" },
    sprintf(__("Datepicker.Label"), y, m),
  );
  const cal = make("div", "np-calendar");
  const head = make("div", "np-calendar__head");
  const title = make("div", "np-calendar__title");
  const titleButton = button("np-btn np-btn--ghost np-btn--sm", "title", month);
  titleButton.setAttribute("aria-label", sprintf(__("Datepicker.SwitchToMonthSelection"), month));
  title.append(titleButton);
  head.append(
    nav("prev-year", __("Datepicker.PreviousYear"), "chevron-left", true),
    nav("prev-month", __("DateTimePicker.PreviousMonth"), "chevron-left", false),
    title,
    nav("next-month", __("DateTimePicker.NextMonth"), "chevron-right", false),
    nav("next-year", __("Datepicker.NextYear"), "chevron-right", true),
  );

  const grid = make("div", "np-calendar__grid");
  grid.setAttribute("role", "group");
  grid.setAttribute("aria-label", month);
  const weekday = new Intl.DateTimeFormat(currentLocale(), { weekday: "narrow", timeZone: "UTC" });
  for (let i = 0; i < 7; i++) {
    const dow = weekday.format(new Date(Date.UTC(2026, 0, 5 + i)));
    const cell = make("span", "np-calendar__dow", dow);
    cell.setAttribute("aria-hidden", "true");
    grid.append(cell);
  }

  const today = siteNow();
  const min = bound(state.input, "min");
  const max = bound(state.input, "max");
  const first = new Date(Date.UTC(y, m - 1, 1));
  const lead = (first.getUTCDay() + 6) % 7;
  for (let i = 0; i < 42; i++) {
    const date = new Date(Date.UTC(y, m - 1, 1 - lead + i));
    const day: Day = { y: date.getUTCFullYear(), m: date.getUTCMonth() + 1, d: date.getUTCDate() };
    const cell = button(
      day.m === m ? "np-day" : "np-day is-outside",
      `d:${iso(day)}`,
      String(day.d),
    );
    cell.setAttribute(
      "aria-label",
      calendarDate(
        date,
        { year: "numeric", month: "long", day: "numeric", weekday: "long" },
        sprintf(
          __("Format.At"),
          day.y,
          day.m,
          day.d,
          new Intl.DateTimeFormat(currentLocale(), { weekday: "long", timeZone: "UTC" }).format(
            date,
          ),
        ),
      ),
    );
    cell.setAttribute(
      "aria-pressed",
      state.sel !== null && same(day, state.sel) ? "true" : "false",
    );
    cell.tabIndex = same(day, state.focus) ? 0 : -1;
    if (same(day, today)) {
      cell.setAttribute("aria-current", "date");
    }

    if ((min !== null && key(day) < key(min)) || (max !== null && key(day) > key(max))) {
      cell.disabled = true;
    }

    grid.append(cell);
  }

  cal.append(head, grid);
  return cal;
}

function months(state: State): HTMLElement {
  const { y } = state.view;
  const year = calendarDate(
    new Date(Date.UTC(y, 0, 1)),
    { year: "numeric" },
    sprintf(__("Time.YearCount"), y),
  );
  const cal = make("div", "np-calendar");
  const head = make("div", "np-calendar__head");
  const title = make("div", "np-calendar__title");
  const titleButton = button("np-btn np-btn--ghost np-btn--sm", "title", year);
  titleButton.setAttribute("aria-label", sprintf(__("Datepicker.ReturnToDateSelection"), year));
  title.append(titleButton);
  head.append(
    nav("prev-year", __("Datepicker.PreviousYear"), "chevron-left", false),
    title,
    nav("next-year", __("Datepicker.NextYear"), "chevron-right", false),
  );

  const grid = make("div", "np-calendar__months");
  grid.setAttribute("role", "group");
  grid.setAttribute("aria-label", sprintf(__("Datepicker.MonthsIn"), year));
  const now = siteNow();
  for (let m = 1; m <= 12; m++) {
    const cell = button(
      "np-day",
      `mo:${String(m)}`,
      calendarDate(
        new Date(Date.UTC(y, m - 1, 1)),
        { month: "short" },
        sprintf(__("Datepicker.Month"), m),
      ),
    );
    cell.setAttribute("aria-pressed", m === state.view.m ? "true" : "false");
    if (y === now.y && m === now.m) {
      cell.setAttribute("aria-current", "date");
    }

    grid.append(cell);
  }

  cal.append(head, grid);
  return cal;
}

function times(state: State): HTMLElement {
  const columns = make("div", "np-timecols");
  const hours = Array.from({ length: 24 }, (_, i) => i);
  const step = minuteStep(state.input);
  const minutes = Array.from({ length: Math.ceil(60 / step) }, (_, i) => i * step);
  if (state.sel !== null && !minutes.includes(state.sel.min)) {
    minutes.push(state.sel.min);
    minutes.sort((a, b) => a - b);
  }

  columns.append(
    column(__("Datepicker.Hour"), "h", hours, state.sel?.h ?? null),
    column(__("Datepicker.Minute"), "m", minutes, state.sel?.min ?? null),
  );
  return columns;
}

function column(
  label: string,
  prefix: string,
  values: number[],
  selected: number | null,
): HTMLElement {
  const list = make("div", "np-timecol");
  list.setAttribute("role", "listbox");
  list.setAttribute("aria-label", label);
  const head = make("div", "np-timecol__head", label);
  head.setAttribute("aria-hidden", "true");
  list.append(head);
  const focusable = selected ?? values[0];
  for (const value of values) {
    const cell = button("np-timecell", `${prefix}:${String(value)}`, pad(value));
    cell.setAttribute("role", "option");
    cell.setAttribute("aria-selected", value === selected ? "true" : "false");
    cell.tabIndex = value === focusable ? 0 : -1;
    list.append(cell);
  }

  return list;
}

function foot(state: State): HTMLElement {
  const bar = make("div", "np-picker__foot");
  const end = make("span", "np-picker__foot-end");
  if (state.kind === "date") {
    bar.append(button("np-btn np-btn--link np-btn--sm", "today", __("Datepicker.Today")));
    end.append(button("np-btn np-btn--ghost np-btn--sm", "clear", __("RefControl.Clear")));
  } else {
    bar.append(make("span", undefined, zoneLabel()));
    const ok = button("np-btn np-btn--primary np-btn--sm", "ok", __("Common.Confirm"));
    ok.disabled = state.sel === null;
    end.append(button("np-btn np-btn--sm", "now", __("Rows.Now")), ok);
  }

  bar.append(end);
  return bar;
}

/** 面板里的按钮被点了。 */
function act(name: string): void {
  const state = open;
  if (state === null) {
    return;
  }

  const [kind, arg = ""] = name.split(":");
  switch (kind) {
    case "prev-month":
    case "next-month":
      state.view = shift(state.view, kind === "prev-month" ? -1 : 1);
      state.focus = clampDay({ ...state.view, d: state.focus.d });
      break;
    case "prev-year":
    case "next-year":
      state.view = shift(state.view, kind === "prev-year" ? -12 : 12);
      state.focus = clampDay({ ...state.view, d: state.focus.d });
      break;
    case "title":
      state.mode = state.mode === "days" ? "months" : "days";
      break;
    case "mo":
      state.view = { y: state.view.y, m: Number(arg) };
      state.focus = clampDay({ ...state.view, d: state.focus.d });
      state.mode = "days";
      break;
    case "d": {
      const day = fromIso(arg);
      if (day === null) {
        return;
      }

      if (state.kind === "date") {
        write(state.input, { ...day, h: 0, min: 0 });
        close(true);
        return;
      }

      const time = state.sel ?? defaultTime(state.input);
      state.sel = { ...day, h: time.h, min: time.min };
      state.focus = day;
      state.view = { y: day.y, m: day.m };
      break;
    }

    case "h":
    case "m": {
      const base = state.sel ?? { ...state.focus, ...defaultTime(state.input) };
      state.sel = kind === "h" ? { ...base, h: Number(arg) } : { ...base, min: Number(arg) };
      break;
    }

    case "today": {
      const today = siteNow();
      write(state.input, today);
      close(true);
      return;
    }

    case "clear":
      write(state.input, null);
      close(true);
      return;
    case "now": {
      const now = siteNow();
      state.sel = now;
      state.focus = dayOf(now);
      state.view = { y: now.y, m: now.m };
      render();
      centerTimes();
      return;
    }

    case "ok":
      if (state.sel !== null) {
        write(state.input, state.sel);
      }

      close(true);
      return;
    default:
      return;
  }

  render();
}

/** 方向键、PageUp / PageDown、Home / End 在日历里移动焦点。 */
function dayStep(event: KeyboardEvent): ((day: Day) => Day) | null {
  switch (event.key) {
    case "ArrowLeft":
      return (day) => addDays(day, -1);
    case "ArrowRight":
      return (day) => addDays(day, 1);
    case "ArrowUp":
      return (day) => addDays(day, -7);
    case "ArrowDown":
      return (day) => addDays(day, 7);
    case "PageUp":
      return (day) => clampDay({ ...shift(day, event.shiftKey ? -12 : -1), d: day.d });
    case "PageDown":
      return (day) => clampDay({ ...shift(day, event.shiftKey ? 12 : 1), d: day.d });
    case "Home":
      return (day) => addDays(day, -weekIndex(day));
    case "End":
      return (day) => addDays(day, 6 - weekIndex(day));
    default:
      return null;
  }
}

function moveFocus(step: (day: Day) => Day): void {
  const state = open;
  if (state === null) {
    return;
  }

  state.focus = step(state.focus);
  state.view = { y: state.focus.y, m: state.focus.m };
  render();
  state.panel.querySelector<HTMLElement>(`[data-key="d:${iso(state.focus)}"]`)?.focus();
}

// ── 写回与解析 ──

function write(input: HTMLInputElement, value: Value | Day | null): void {
  const kind = input.dataset["npDate"] === "date" ? "date" : "datetime";
  input.value = value === null ? "" : format({ h: 0, min: 0, ...value }, kind);
  input.removeAttribute("aria-invalid");
  input.dispatchEvent(new Event("input", { bubbles: true }));
  input.dispatchEvent(new Event("change", { bubbles: true }));
}

/** 失焦后统一写法；认不出来就保留原文标红。 */
function normalize(input: HTMLInputElement): void {
  const kind = input.dataset["npDate"] === "date" ? "date" : "datetime";
  const text = input.value.trim();
  if (text.length === 0) {
    input.removeAttribute("aria-invalid");
  } else {
    const value = parse(text, kind);
    if (value === null) {
      input.setAttribute("aria-invalid", "true");
    } else {
      input.value = format(value, kind);
      input.removeAttribute("aria-invalid");
    }
  }

  syncClear(input);
}

/** 解析：2026-10-23、2026/10/23、2026.10.23、20261023；日期时间可再跟（空格或 T）08:00 / 08:00:00，没写时间按 00:00。 */
export function parse(text: string, kind: Kind): Value | null {
  const match =
    /^(\d{4})[-/.]?(\d{1,2})[-/.]?(\d{1,2})(?:[T\s]+(\d{1,2}):(\d{2})(?::\d{2})?)?$/.exec(
      text.trim(),
    );
  if (match === null || (kind === "date" && match[4] !== undefined)) {
    return null;
  }

  const [y, m, d, h, min] = [match[1], match[2], match[3], match[4] ?? "0", match[5] ?? "0"].map(
    Number,
  ) as [number, number, number, number, number];
  const date = new Date(Date.UTC(y, m - 1, d));
  if (
    date.getUTCFullYear() !== y ||
    date.getUTCMonth() !== m - 1 ||
    date.getUTCDate() !== d ||
    h > 23 ||
    min > 59
  ) {
    return null;
  }

  return { y, m, d, h, min };
}

/** 统一写法：2026-10-25 或 2026-10-25 08:00。 */
export function format(value: Value, kind: Kind): string {
  const date = iso(value);
  return kind === "date" ? date : `${date} ${pad(value.h)}:${pad(value.min)}`;
}

// ── 小工具 ──

function button(className: string, key: string, text: string): HTMLButtonElement {
  const element = make("button", className, text);
  element.type = "button";
  element.dataset["key"] = key;
  return element;
}

function nav(key: string, label: string, name: string, double: boolean): HTMLButtonElement {
  const element = button("np-icon-btn np-icon-btn--sm", key, "");
  element.setAttribute("aria-label", label);
  element.append(svg(name, 16));
  if (double) {
    const second = make("span");
    second.style.setProperty("display", "flex");
    second.style.setProperty("margin-left", "-11px");
    second.append(svg(name, 16));
    element.append(second);
  }

  return element;
}

const PATHS: Record<string, string> = {
  calendar:
    "M6 5h12a2.5 2.5 0 0 1 2.5 2.5v10.5a2.5 2.5 0 0 1 -2.5 2.5h-12a2.5 2.5 0 0 1 -2.5 -2.5v-10.5a2.5 2.5 0 0 1 2.5 -2.5zM3.5 10h17M8 3v4M16 3v4",
  "chevron-left": "M14.5 6l-6 6 6 6",
  "chevron-right": "M9.5 6l6 6-6 6",
};

/** 这个模块要用、util 里没有的图标（与 NpIconPaths.g.cs 同源）。 */
function svg(name: string, size: number): SVGSVGElement {
  const element = icon(name, size);
  element.querySelector("path")?.setAttribute("d", PATHS[name] ?? "");
  return element;
}

function minuteStep(input: HTMLInputElement): number {
  const seconds = Number(input.getAttribute("step"));
  const minutes = Number.isFinite(seconds) && seconds >= 60 ? Math.round(seconds / 60) : 5;
  return minutes >= 1 && minutes <= 30 ? minutes : 5;
}

/** 没选过时间时点了日子：用现在（站点时区）的时，分钟按步长往上取整。 */
function defaultTime(input: HTMLInputElement): { h: number; min: number } {
  const now = siteNow();
  const step = minuteStep(input);
  const min = Math.ceil(now.min / step) * step;
  return min >= 60 ? { h: (now.h + 1) % 24, min: 0 } : { h: now.h, min };
}

function offsetMinutes(): number {
  const meta = document.querySelector<HTMLMetaElement>('meta[name="np-utc-offset"]');
  const value = meta === null ? Number.NaN : Number(meta.content);
  return Number.isFinite(value) ? value : -new Date().getTimezoneOffset();
}

/** 站点时区的现在。 */
function siteNow(): Value {
  const date = new Date(Date.now() + offsetMinutes() * 60_000);
  return {
    y: date.getUTCFullYear(),
    m: date.getUTCMonth() + 1,
    d: date.getUTCDate(),
    h: date.getUTCHours(),
    min: date.getUTCMinutes(),
  };
}

function zoneLabel(): string {
  const offset = offsetMinutes();
  const abs = Math.abs(offset);
  return `UTC${offset < 0 ? "-" : "+"}${pad(Math.floor(abs / 60))}:${pad(abs % 60)}`;
}

function bound(input: HTMLInputElement, name: "min" | "max"): Day | null {
  const text = input.getAttribute(name);
  return text === null ? null : parse(text.replace(/T.*$/, ""), "date");
}

function dayOf(value: Day): Day {
  return { y: value.y, m: value.m, d: value.d };
}

function same(a: Day, b: Day): boolean {
  return a.y === b.y && a.m === b.m && a.d === b.d;
}

function key(day: Day): number {
  return day.y * 10_000 + day.m * 100 + day.d;
}

function iso(day: Day): string {
  return `${String(day.y)}-${pad(day.m)}-${pad(day.d)}`;
}

function fromIso(text: string): Day | null {
  const value = parse(text, "date");
  return value === null ? null : dayOf(value);
}

function pad(value: number): string {
  return String(value).padStart(2, "0");
}

function addDays(day: Day, delta: number): Day {
  const date = new Date(Date.UTC(day.y, day.m - 1, day.d + delta));
  return { y: date.getUTCFullYear(), m: date.getUTCMonth() + 1, d: date.getUTCDate() };
}

function shift(month: { y: number; m: number }, delta: number): { y: number; m: number } {
  const index = month.y * 12 + (month.m - 1) + delta;
  return { y: Math.floor(index / 12), m: (index % 12) + 1 };
}

/** 换月后日子越界（31 → 30）就落到月底。 */
function clampDay(day: Day): Day {
  const last = new Date(Date.UTC(day.y, day.m, 0)).getUTCDate();
  return { y: day.y, m: day.m, d: Math.min(day.d, last) };
}

function weekIndex(day: Day): number {
  return (new Date(Date.UTC(day.y, day.m - 1, day.d)).getUTCDay() + 6) % 7;
}

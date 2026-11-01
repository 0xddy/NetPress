/**
 * 「文章」标签里的文案与换算（纯函数，好测）：状态的名字与图标、站点时区里的年月日时分、
 * 「发布」那一行的说法（同 WordPress 的 getPostScheduleLabel：立即 / 今天 10:30 / 10 月 27 日 10:30）、
 * 「上次编辑 4 分钟 前。」的相对时间（同 WP 的 humanTimeDiff）、别名的清理（同 WP 的 cleanForSlug）。
 */

import { __, _n, currentLocale, sprintf } from "@netpress/editor-sdk";

/** 状态（REST 的值）→ 名字、图标、说明（同 WP 的 STATUS_OPTIONS），读取时才翻译。 */
export const STATUS_INFO: Readonly<
  Record<string, { readonly label: string; readonly icon: string; readonly description: string }>
> = {
  get draft() {
    return {
      label: __("Format.Draft"),
      icon: "drafts",
      description: __("Format.NotReadyToPublish"),
    };
  },
  get pending() {
    return {
      label: __("Format.PendingReview"),
      icon: "pending",
      description: __("Format.WaitingForReviewBeforePublishing"),
    };
  },
  get private() {
    return {
      label: __("Format.Private"),
      icon: "not-allowed",
      description: __("Format.OnlyVisibleToSiteAdminsAndEditors"),
    };
  },
  get scheduled() {
    return {
      label: __("PublishPanel.Scheduled"),
      icon: "scheduled",
      description: __("Format.PublishAutomaticallyOnTheSelectedDate"),
    };
  },
  get published() {
    return {
      label: __("PublishPanel.Published"),
      icon: "published",
      description: __("Format.VisibleToEveryone"),
    };
  },
  get trashed() {
    return { label: __("Format.Trash"), icon: "trash", description: __("Format.MovedToTheTrash") };
  },
};

/** 状态弹出层里的单选顺序（同 WP）。 */
export const STATUS_ORDER = ["draft", "pending", "private", "scheduled", "published"] as const;

/** 状态的名字（不认识的原样）。 */
export function statusLabel(status: string): string {
  return STATUS_INFO[status]?.label ?? status;
}

/** 可见性（同 WP 的 getPostVisibility：私密 / 密码保护 / 公开）。 */
export function visibilityLabel(status: string, password: string | null): string {
  if (status === "private") return __("Format.Private");
  if (password) return __("Format.PasswordProtected");
  return __("Format.Public");
}

/** 日历头上的月份。 */
export function monthLabels(): readonly string[] {
  return [
    __("Format.January"),
    __("Format.February"),
    __("Format.March"),
    __("Format.April"),
    __("Format.May"),
    __("Format.June"),
    __("Format.July"),
    __("Format.August"),
    __("Format.September"),
    __("Format.October"),
    __("Format.November"),
    __("Format.December"),
  ];
}

/** 日历头上的星期（0 = 周日）。 */
export function weekdayLabels(): readonly string[] {
  return [
    __("Format.Sun"),
    __("Format.Mon"),
    __("Format.Tue"),
    __("Format.Wed"),
    __("Format.Thu"),
    __("Format.Fri"),
    __("Format.Sat"),
  ];
}

/** 一周里的七天，按站点的「一周从周几开始」排（给的不是 0–6 时按周日算）。 */
export function weekOrder(weekStart: number): readonly number[] {
  const start = Number.isInteger(weekStart) ? ((weekStart % 7) + 7) % 7 : 0;
  return [0, 1, 2, 3, 4, 5, 6].map((index) => (start + index) % 7);
}

/** 某年某月 1 号是周几（0 = 周日）。 */
export function firstWeekday(year: number, month: number): number {
  return new Date(Date.UTC(year, month - 1, 1)).getUTCDay();
}

/** 日历网格：第一行前面的空格数 + 这个月的天数。 */
export function monthGrid(
  year: number,
  month: number,
  weekStart: number,
): { readonly blanks: number; readonly days: number } {
  const first = firstWeekday(year, month);
  const start = Number.isInteger(weekStart) ? ((weekStart % 7) + 7) % 7 : 0;
  return { blanks: (first - start + 7) % 7, days: daysInMonth(year, month) };
}

/** 固定链接预览（前缀 + 别名 + 后缀）；别名空着时用「标题清理后的样子」。 */
export function permalinkPreview(
  permalink: { readonly prefix: string; readonly suffix: string } | null | undefined,
  slug: string,
): string | null {
  if (!permalink) return null;
  return `${permalink.prefix}${slug}${permalink.suffix}`;
}

/** 站点时区里的一个时刻。 */
export interface ZonedParts {
  readonly year: number;
  /** 1–12。 */
  readonly month: number;
  readonly day: number;
  /** 0–23。 */
  readonly hours: number;
  readonly minutes: number;
}

/** 浏览器认得的时区名；认不得（Windows 时区名之类）给 undefined，按浏览器本地时区算。 */
export function safeZone(timeZone: string | null | undefined): string | undefined {
  if (!timeZone) return undefined;
  try {
    new Intl.DateTimeFormat("en-US", { timeZone });
    return timeZone;
  } catch {
    return undefined;
  }
}

/** 某个时刻在时区里的年月日时分。 */
export function zonedParts(date: Date, timeZone: string | undefined): ZonedParts {
  const format = new Intl.DateTimeFormat("en-US", {
    timeZone,
    hourCycle: "h23",
    year: "numeric",
    month: "numeric",
    day: "numeric",
    hour: "numeric",
    minute: "numeric",
  });
  const parts: Record<string, number> = {};
  for (const part of format.formatToParts(date)) {
    if (part.type !== "literal") parts[part.type] = Number(part.value);
  }
  return {
    year: parts.year ?? date.getFullYear(),
    month: parts.month ?? date.getMonth() + 1,
    day: parts.day ?? date.getDate(),
    hours: (parts.hour ?? 0) % 24,
    minutes: parts.minute ?? 0,
  };
}

/** 时区在某个时刻比 UTC 快多少分钟。 */
export function zoneOffset(date: Date, timeZone: string | undefined): number {
  const p = zonedParts(date, timeZone);
  const wall = Date.UTC(p.year, p.month - 1, p.day, p.hours, p.minutes);
  const exact = Math.floor(date.getTime() / 60000) * 60000;
  return Math.round((wall - exact) / 60000);
}

/** 时区里的年月日时分 → 时刻（夏令时切换处再校一次）。 */
export function fromZoned(parts: ZonedParts, timeZone: string | undefined): Date {
  const wall = Date.UTC(parts.year, parts.month - 1, parts.day, parts.hours, parts.minutes);
  let at = wall - zoneOffset(new Date(wall), timeZone) * 60000;
  at = wall - zoneOffset(new Date(at), timeZone) * 60000;
  return new Date(at);
}

/** 一个月有几天（month 1–12）。 */
export function daysInMonth(year: number, month: number): number {
  return new Date(Date.UTC(year, month, 0)).getUTCDate();
}

const pad = (value: number) => String(value).padStart(2, "0");

/** 「UTC+8」这样的时区说法。 */
export function offsetLabel(minutes: number): string {
  const sign = minutes < 0 ? "-" : "+";
  const abs = Math.abs(minutes);
  const hours = Math.floor(abs / 60);
  const rest = abs % 60;
  return `UTC${sign}${hours}${rest ? `:${pad(rest)}` : ""}`;
}

/** 完整的日期时间（「2026 年 10 月 27 日 10:30」）。 */
export function fullDateLabel(parts: ZonedParts): string {
  const time = new Intl.DateTimeFormat(currentLocale(), {
    timeZone: "UTC",
    hourCycle: "h23",
    hour: "2-digit",
    minute: "2-digit",
  }).format(new Date(Date.UTC(parts.year, parts.month - 1, parts.day, parts.hours, parts.minutes)));
  return sprintf(__("Format.At"), parts.year, parts.month, parts.day, time);
}

/**
 * 「发布」一行的值（同 WP 的 getPostScheduleLabel）：没有发布时间是「立即」；
 * 浏览器时区与站点时区不同时给完整日期加时区；同一天「今天 10:30」、第二天「明天 10:30」、同一年省掉年份。
 */
export function scheduleLabel(
  publishedAt: string | null,
  timeZone: string | undefined,
  now: Date = new Date(),
): string {
  if (!publishedAt) return __("Format.Immediately");
  const date = new Date(publishedAt);
  if (Number.isNaN(date.getTime())) return __("Format.Immediately");
  const parts = zonedParts(date, timeZone);
  const siteOffset = zoneOffset(now, timeZone);
  if (siteOffset !== -now.getTimezoneOffset())
    return `${fullDateLabel(parts)} ${offsetLabel(siteOffset)}`;
  const time = new Intl.DateTimeFormat(currentLocale(), {
    timeZone,
    hourCycle: "h23",
    hour: "2-digit",
    minute: "2-digit",
  }).format(date);
  const today = zonedParts(now, timeZone);
  const same = (a: ZonedParts, b: ZonedParts) =>
    a.year === b.year && a.month === b.month && a.day === b.day;
  if (same(parts, today)) return sprintf(__("Format.Today"), time);
  const tomorrow = zonedParts(new Date(now.getTime() + 86400000), timeZone);
  if (same(parts, tomorrow)) return sprintf(__("Format.TomorrowAt"), time);
  if (parts.year === today.year) return sprintf(__("Format.Label"), parts.month, parts.day, time);
  return fullDateLabel(parts);
}

/** 时间格式是不是 12 小时制（.NET 格式里有 h 或 tt）。 */
export function is12Hour(timeFormat: string): boolean {
  return /h/.test(timeFormat) || /t/.test(timeFormat);
}

/** 两个时刻之间的说法（同 WP 的 humanTimeDiff，zh_CN）：「一秒」「4 分钟」「2 小时」「3 天」…… */
export function humanTimeDiff(from: number, to: number): string {
  const seconds = Math.abs(to - from) / 1000;
  const minutes = seconds / 60;
  const hours = minutes / 60;
  const days = hours / 24;
  if (seconds < 45) return __("Format.ASecond");
  if (seconds < 90) return __("Time.OneMinute");
  if (minutes < 45)
    return sprintf(
      _n("Time.MinuteCount", "Time.MinuteCount", Math.round(minutes)),
      Math.round(minutes),
    );
  if (minutes < 90) return __("Time.OneHour");
  if (hours < 22)
    return sprintf(_n("Time.HourCount", "Time.HourCount", Math.round(hours)), Math.round(hours));
  if (hours < 36) return __("Time.OneDay");
  if (days < 26)
    return sprintf(_n("Time.DayCount", "Time.DayCount", Math.round(days)), Math.round(days));
  if (days < 45) return __("Time.OneMonth");
  if (days < 320)
    return sprintf(
      _n("Time.MonthCount", "Time.MonthCount", Math.round(days / 30.4)),
      Math.round(days / 30.4),
    );
  if (days < 548) return __("Time.OneYear");
  return sprintf(
    _n("Time.YearCount", "Time.YearCount", Math.round(days / 365)),
    Math.round(days / 365),
  );
}

/** 「上次编辑 4 分钟 前。」 */
export function lastEditedLabel(updatedAt: string | number, now: number = Date.now()): string {
  const at = typeof updatedAt === "number" ? updatedAt : Date.parse(updatedAt);
  return sprintf(__("Format.LastEditedAgo"), humanTimeDiff(at, now));
}

/** 别名的清理（同 WP 的 cleanForSlug）：去掉重音、空白与点换成连字符、只留字母数字与连字符、小写、并掉重复连字符。 */
export function cleanForSlug(text: string): string {
  return text
    .normalize("NFKD")
    .replace(/[̀-ͯ]/g, "")
    .replace(/[\s.]+/g, "-")
    .replace(/[^\p{L}\p{N}_-]+/gu, "")
    .toLowerCase()
    .replace(/-+/g, "-")
    .replace(/^-+|-+$/g, "");
}

/** 别名显示：URL 编码过的解回来（中文别名）。 */
export function decodeSlug(slug: string): string {
  try {
    return decodeURIComponent(slug);
  } catch {
    return slug;
  }
}

/** 「28 字，阅读时间 1 分钟。」；没字给 null。 */
export function contentInfoLabel(words: number, minutes: number): string | null {
  if (words <= 0) return null;
  return sprintf(__("Format.WordsMinuteRead"), words, Math.max(1, minutes));
}

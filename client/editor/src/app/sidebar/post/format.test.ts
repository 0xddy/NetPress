import { afterEach, describe, expect, it } from "vitest";
import { setTranslations } from "@netpress/editor-sdk";
import {
  cleanForSlug,
  contentInfoLabel,
  daysInMonth,
  decodeSlug,
  fromZoned,
  humanTimeDiff,
  is12Hour,
  lastEditedLabel,
  monthGrid,
  offsetLabel,
  permalinkPreview,
  safeZone,
  scheduleLabel,
  statusLabel,
  visibilityLabel,
  weekOrder,
  zonedParts,
} from "./format";

describe("「文章」标签的文案与换算", () => {
  afterEach(() => setTranslations(undefined));
  it("状态、可见性、字数与上次编辑都照 WordPress 的说法", () => {
    expect(statusLabel("scheduled")).toBe("已计划");
    expect(statusLabel("什么")).toBe("什么");
    expect(visibilityLabel("published", null)).toBe("公开");
    expect(visibilityLabel("published", "abc")).toBe("密码保护");
    expect(visibilityLabel("private", null)).toBe("私密");
    expect(contentInfoLabel(28, 1)).toBe("28 字，阅读时间 1 分钟。");
    expect(contentInfoLabel(0, 0)).toBeNull();
    expect(humanTimeDiff(0, 4 * 60 * 1000)).toBe("4 分钟");
    expect(humanTimeDiff(0, 3 * 86400000)).toBe("3 天");
    const now = Date.parse("2026-10-27T10:00:00Z");
    expect(lastEditedLabel("2026-10-27T09:56:00Z", now)).toBe("上次编辑 4 分钟 前。");

    setTranslations({
      locale: "en-US",
      domains: {
        netpress: {
          messages: { "Format.LastEditedAgo": "Last edited {0} ago." },
          plurals: {
            "Time.MinuteCount": { forms: ["{0} minute", "{0} minutes"], rule: "n != 1" },
            "Time.HourCount": { forms: ["{0} hour", "{0} hours"], rule: "n != 1" },
            "Time.DayCount": { forms: ["{0} day", "{0} days"], rule: "n != 1" },
            "Time.MonthCount": { forms: ["{0} month", "{0} months"], rule: "n != 1" },
            "Time.YearCount": { forms: ["{0} year", "{0} years"], rule: "n != 1" },
          },
        },
      },
    });
    expect(lastEditedLabel("2026-10-27T09:56:00Z", now)).toBe("Last edited 4 minutes ago.");
    expect(humanTimeDiff(0, 2 * 3600000)).toBe("2 hours");
    expect(humanTimeDiff(0, 3 * 86400000)).toBe("3 days");
    expect(humanTimeDiff(0, 60 * 86400000)).toBe("2 months");
    expect(humanTimeDiff(0, 730 * 86400000)).toBe("2 years");
  });

  it("站点时区里的年月日时分能来回换算，日历格子按一周起始排", () => {
    const zone = safeZone("Asia/Shanghai");
    expect(zone).toBe("Asia/Shanghai");
    expect(safeZone("China Standard Time")).toBeUndefined();
    const parts = zonedParts(new Date("2026-10-27T02:30:00Z"), zone);
    expect(parts).toEqual({ year: 2026, month: 10, day: 27, hours: 10, minutes: 30 });
    expect(fromZoned(parts, zone).toISOString()).toBe("2026-10-27T02:30:00.000Z");
    expect(daysInMonth(2026, 2)).toBe(28);
    expect(daysInMonth(2024, 2)).toBe(29);
    expect(offsetLabel(480)).toBe("UTC+8");
    expect(offsetLabel(-330)).toBe("UTC-5:30");
    expect(weekOrder(1)).toEqual([1, 2, 3, 4, 5, 6, 0]);
    // 2026-10-01 是周四；一周从周一起时前面空三格
    expect(monthGrid(2026, 10, 1)).toEqual({ blanks: 3, days: 31 });
    expect(monthGrid(2026, 10, 0)).toEqual({ blanks: 4, days: 31 });
  });

  it("「发布」那一行：没时间是立即，同一天是今天，跨年给完整日期", () => {
    // 站点时区与浏览器一样时不带时区，所以这一组按机器自己的时区算
    const here = Intl.DateTimeFormat().resolvedOptions().timeZone;
    const now = new Date("2026-10-27T03:00:00Z");
    const today = zonedParts(now, here);
    const tomorrow = zonedParts(new Date(now.getTime() + 86400000), here);
    const at = (parts: ReturnType<typeof zonedParts>) => fromZoned(parts, here).toISOString();
    expect(scheduleLabel(null, here, now)).toBe("立即");
    expect(scheduleLabel(at({ ...today, hours: 10, minutes: 30 }), here, now)).toBe("今天 10:30");
    expect(scheduleLabel(at({ ...tomorrow, hours: 10, minutes: 30 }), here, now)).toBe(
      "明天 10:30",
    );
    const later = { year: today.year, month: 12, day: 1, hours: 8, minutes: 5 };
    expect(scheduleLabel(at(later), here, now)).toBe("12 月 1 日 08:05");
    const nextYear = { year: today.year + 1, month: 1, day: 2, hours: 8, minutes: 5 };
    expect(scheduleLabel(at(nextYear), here, now)).toBe(`${today.year + 1} 年 1 月 2 日 08:05`);
    // 站点时区与浏览器不同时带上时区
    const elsewhere = here === "Asia/Tokyo" ? "Asia/Shanghai" : "Asia/Tokyo";
    const offset = elsewhere === "Asia/Tokyo" ? "UTC+9" : "UTC+8";
    expect(scheduleLabel(at(today), elsewhere, now)).toContain(offset);
  });

  it("别名与固定链接", () => {
    expect(cleanForSlug(" Hello World. ")).toBe("hello-world");
    expect(cleanForSlug("研究用文章")).toBe("研究用文章");
    expect(decodeSlug("%E7%A0%94%E7%A9%B6")).toBe("研究");
    expect(permalinkPreview({ prefix: "http://x/", suffix: "/" }, "a")).toBe("http://x/a/");
    expect(permalinkPreview(null, "a")).toBeNull();
    expect(is12Hour("h:mm tt")).toBe(true);
    expect(is12Hour("HH:mm")).toBe(false);
  });
});

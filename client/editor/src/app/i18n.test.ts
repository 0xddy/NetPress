import { afterEach, expect, it } from "vitest";
import {
  __,
  _n,
  _nx,
  _x,
  createLocalizer,
  currentLocale,
  setTranslations,
  sprintf,
  type Translations,
} from "@netpress/editor-sdk";

afterEach(() => {
  setTranslations(undefined);
  document.getElementById("np-i18n")?.remove();
});

it("站点随页面表切换语言，按域隔离语义键、语境与多形复数并回退中文", () => {
  const plugin = createLocalizer("sample");
  const other = createLocalizer("other");
  expect(__("Common.Save")).toBe("保存");
  expect(_x("单个区块", "Sidebar.Block")).toBe("区块");
  expect(_x("其他", "Sidebar.Block")).toBe("Sidebar.Block");
  expect(plugin.__("Common.Save")).toBe("Common.Save");
  expect(currentLocale()).toBe("zh-CN");
  expect(sprintf(_n("Time.MinuteCount", "Time.MinuteCount", 0), 0)).toBe("0 分钟");

  const script = document.createElement("script");
  script.type = "application/json";
  script.id = "np-i18n";
  document.head.append(script);
  const update = (table: Translations): void => {
    script.textContent = JSON.stringify(table);
  };
  update({
    locale: "en-US",
    domains: {
      netpress: {
        messages: { "Common.Save": "Save", "单个区块\u0004Sidebar.Block": "Block" },
        plurals: {
          "Time.MinuteCount": { forms: ["{0} minute", "{0} minutes"], rule: "n != 1" },
        },
      },
      sample: {
        messages: { "Common.Save": "Plugin save", "Context\u0004Action": "Context action" },
        plurals: {
          Count: { forms: ["zero", "one", "{0} many"], rule: "n == 0 ? 0 : n == 1 ? 1 : 2" },
          "Context\u0004Count": { forms: ["{0} item", "{0} items"], rule: "n != 1" },
        },
      },
      other: { messages: { Exclusive: "Other only" } },
    },
  });
  setTranslations(null);
  expect(__("Common.Save")).toBe("保存");
  setTranslations(undefined);
  expect(currentLocale()).toBe("en-US");
  expect(__("Common.Save")).toBe("Save");
  expect(__("Common.Cancel")).toBe("取消");
  expect(_x("单个区块", "Sidebar.Block")).toBe("Block");
  expect(sprintf(_n("Time.MinuteCount", "Time.MinuteCount", 2), 2)).toBe("2 minutes");
  expect(__("Time.MinuteCount")).toBe("{0} minute");
  expect(plugin.__("Common.Save")).toBe("Plugin save");
  expect(other.__("Common.Save")).toBe("Common.Save");
  expect(plugin.__("Exclusive")).toBe("Exclusive");
  expect(plugin._x("Context", "Action")).toBe("Context action");
  expect(plugin._x("Missing", "Action")).toBe("Action");
  expect([0, 1, 2].map((n) => sprintf(plugin._n("Count", "Counts", n), n))).toEqual([
    "zero",
    "one",
    "2 many",
  ]);
  expect(plugin._x("Context", "Count")).toBe("{0} item");
  expect(sprintf(plugin._nx("Context", "Count", "Counts", 2), 2)).toBe("2 items");
  expect(_nx("Context", "Count", "Counts", 2)).toBe("Counts");
  expect(sprintf("{0} / {1}", "a")).toBe("a / {1}");

  update({
    locale: "en-GB",
    domains: { netpress: { messages: { "Common.Save": "Save changes" } } },
  });
  expect(__("Common.Save")).toBe("Save changes");
  expect(plugin.__("Common.Save")).toBe("Common.Save");
  update({
    locale: "ru-RU",
    domains: {
      netpress: {
        messages: {},
        plurals: {
          "Time.MinuteCount": {
            forms: ["{0} минута", "{0} минуты", "{0} минут"],
            rule: "n%10==1 && n%100!=11 ? 0 : n%10>=2 && n%10<=4 && (n%100<12 || n%100>14) ? 1 : 2",
          },
        },
      },
    },
  });
  expect(
    [0, 1, 2, 5, 11, 21].map((n) => sprintf(_n("Time.MinuteCount", "Time.MinuteCount", n), n)),
  ).toEqual(["0 минут", "1 минута", "2 минуты", "5 минут", "11 минут", "21 минута"]);
  update({
    locale: "en-US",
    domains: {
      netpress: {
        messages: {},
        plurals: {
          "Time.MinuteCount": { forms: ["wrong"], rule: "bad()" },
        },
      },
    },
  });
  expect(sprintf(_n("Time.MinuteCount", "Time.MinuteCount", 3), 3)).toBe("3 分钟");
  // 损坏页面和旧版平铺表都不能作为新契约的翻译数据。
  script.textContent = "{";
  expect(__("Common.Save")).toBe("保存");
  script.textContent = JSON.stringify({ locale: "en-US", messages: { "Common.Save": "Old" } });
  expect(__("Common.Save")).toBe("保存");
  update({ locale: "zh-CN", domains: {} });
  expect(currentLocale()).toBe("zh-CN");
  expect(__("Common.Save")).toBe("保存");
  expect(plugin.__("Common.Save")).toBe("Common.Save");
  script.remove();
  expect(__("Common.Save")).toBe("保存");
});

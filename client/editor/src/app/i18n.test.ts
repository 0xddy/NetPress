import { afterEach, describe, expect, it } from "vitest";
import { __, _n, _nx, _x, currentLocale, setTranslations, sprintf } from "@netpress/editor-sdk";

describe("浏览器端翻译", () => {
  afterEach(() => {
    setTranslations(undefined);
    document.getElementById("np-i18n")?.remove();
  });

  it("从页面读取与更新译文，按 PO 规则选择复数并恢复中文", () => {
    expect(__("保存")).toBe("保存");
    expect(currentLocale()).toBe("zh-CN");

    const script = document.createElement("script");
    script.type = "application/json";
    script.id = "np-i18n";
    script.textContent = JSON.stringify({
      locale: "en-US",
      messages: {
        保存: "Save",
        "动词\u0004发布": "Publish",
        "{0} 项": "{0} items",
        "1 项": "1 item",
      },
    });
    document.head.append(script);
    setTranslations(null);
    expect(__("保存")).toBe("保存");
    setTranslations(undefined);

    expect(currentLocale()).toBe("en-US");
    expect(__("保存")).toBe("Save");
    expect(__("取消")).toBe("取消");
    expect(_x("动词", "发布")).toBe("Publish");
    expect(_x("名词", "发布")).toBe("发布");
    expect(_n("1 项", "{0} 项", 1)).toBe("1 item");
    expect(sprintf(_n("1 项", "{0} 项", 3), 3)).toBe("3 items");
    expect(sprintf("{0} / {1}", "a")).toBe("a / {1}");

    // 增强导航更新同一个脚本节点后，下一次翻译自动读取新表。
    script.textContent = JSON.stringify({ locale: "en-GB", messages: { 保存: "Save changes" } });
    expect(currentLocale()).toBe("en-GB");
    expect(__("保存")).toBe("Save changes");

    // 中文单复数源相同，英文仍按 PO 的 forms 与 rule 选形。
    script.textContent = JSON.stringify({
      locale: "en-US",
      messages: {},
      plurals: {
        "{0} 条评论": { forms: ["{0} comment", "{0} comments"], rule: "n != 1" },
        "待审\u0004{0} 条评论": {
          forms: ["{0} pending comment", "{0} pending comments"],
          rule: "n != 1",
        },
      },
    });
    expect(sprintf(_n("{0} 条评论", "{0} 条评论", 1), 1)).toBe("1 comment");
    expect(__("{0} 条评论")).toBe("{0} comment");
    expect(_x("待审", "{0} 条评论")).toBe("{0} pending comment");
    expect(sprintf(_n("{0} 条评论", "{0} 条评论", 2), 2)).toBe("2 comments");
    expect(sprintf(_nx("待审", "{0} 条评论", "{0} 条评论", 1), 1)).toBe("1 pending comment");
    expect(sprintf(_nx("待审", "{0} 条评论", "{0} 条评论", 2), 2)).toBe("2 pending comments");

    script.textContent = JSON.stringify({
      locale: "ru-RU",
      messages: {},
      plurals: {
        "{0} 条评论": {
          forms: ["{0} комментарий", "{0} комментария", "{0} комментариев"],
          rule: "n%10==1 && n%100!=11 ? 0 : n%10>=2 && n%10<=4 && (n%100<12 || n%100>14) ? 1 : 2",
        },
      },
    });
    expect(
      [1, 2, 5, 11, 21].map((count) => sprintf(_n("{0} 条评论", "{0} 条评论", count), count)),
    ).toEqual([
      "1 комментарий",
      "2 комментария",
      "5 комментариев",
      "11 комментариев",
      "21 комментарий",
    ]);

    script.textContent = JSON.stringify({ locale: "zh-CN", messages: {} });
    expect(currentLocale()).toBe("zh-CN");
    expect(__("保存")).toBe("保存");
    expect(sprintf(_n("{0} 条评论", "{0} 条评论", 2), 2)).toBe("2 条评论");
  });
});

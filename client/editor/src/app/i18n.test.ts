import { afterEach, describe, expect, it } from "vitest";
import { __, _n, _x, currentLocale, setTranslations, sprintf } from "@netpress/editor-sdk";

describe("浏览器端翻译", () => {
  afterEach(() => {
    setTranslations(null);
    document.getElementById("np-i18n")?.remove();
  });

  it("从页面的 np-i18n 读译文，缺省原样返回", () => {
    expect(__("保存")).toBe("保存");
    expect(currentLocale()).toBe("zh-CN");

    const script = document.createElement("script");
    script.type = "application/json";
    script.id = "np-i18n";
    script.textContent = JSON.stringify({
      locale: "en-US",
      messages: { 保存: "Save", "动词\u0004发布": "Publish", "{0} 项": "{0} items", "1 项": "1 item" },
    });
    document.head.append(script);
    setTranslations(null);
    // setTranslations(null) 表示「没有翻译」，再读页面要重新装载：模拟页面刚打开的状态
    setTranslations(undefined as unknown as null);

    expect(currentLocale()).toBe("en-US");
    expect(__("保存")).toBe("Save");
    expect(__("取消")).toBe("取消");
    expect(_x("动词", "发布")).toBe("Publish");
    expect(_x("名词", "发布")).toBe("发布");
    expect(_n("1 项", "{0} 项", 1)).toBe("1 item");
    expect(sprintf(_n("1 项", "{0} 项", 3), 3)).toBe("3 items");
    expect(sprintf("{0} / {1}", "a")).toBe("a / {1}");
  });
});

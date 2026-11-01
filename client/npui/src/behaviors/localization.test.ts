import { afterEach, expect, it, vi } from "vitest";

import { problemText } from "../api";
import { init as initAccount } from "./account";
import { applyCounts } from "./comments";
import { init as initDates } from "./datepicker";
import { init as initLists } from "./lists";
import { init as initMedia, pickMedia } from "./media-picker";
import { mountModules } from "./module";
import { init as initPassword } from "./password";
import { changeViewCount } from "./plugins";
import { ensure as ensureQuicktags } from "./quicktags";
import { init as initTagSuggest, lastPiece, replaceLast } from "./tag-suggest";

/** 通过表单提交创建令牌提示，检查实际 DOM 渲染。 */
async function createTokenNotice(): Promise<HTMLLabelElement> {
  const section = document.createElement("section");
  section.setAttribute("data-np-tokens", "");
  section.innerHTML = `<form data-np-token-form>
    <input name="tokenName" value="token"><button type="submit" data-np-token-create></button>
  </form>`;
  document.body.append(section);
  section
    .querySelector("form")!
    .dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
  await vi.waitFor(() =>
    expect(section.querySelector(".pg-account__created label")).not.toBeNull(),
  );
  return section.querySelector<HTMLLabelElement>(".pg-account__created label")!;
}

afterEach(() => {
  document.body.click();
  document.body.replaceChildren();
  document.head.replaceChildren();
  initDates();
  initMedia();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

it("站点经增强导航切换英文后，动态控件、无障碍提示、日期及错误跟随当前翻译表", async () => {
  HTMLDialogElement.prototype.showModal = function (this: HTMLDialogElement): void {
    this.open = true;
  };
  HTMLDialogElement.prototype.close = function (this: HTMLDialogElement): void {
    this.open = false;
  };
  const media = {
    id: 7,
    title: "云海 <img src=x>",
    alt: "云海",
    caption: "山顶的云海",
    fileName: "cover.webp",
    url: "/media/cover.webp",
    mimeType: "image/webp",
    size: 40960,
    width: 1600,
    height: 900,
    createdAt: "2026-10-26T08:00:00+08:00",
    variants: { thumbnail: { url: "/media/thumb.webp", width: 150, height: 150 } },
  };
  const tokenName = '<img src=x> {0} & "token"';
  vi.stubGlobal(
    "fetch",
    vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url === "/admin/_actions/account") {
        return new Response(JSON.stringify({ ok: true, name: tokenName, secret: "test-secret" }));
      }
      if (url.startsWith("/admin/_actions/tag-search")) {
        return new Response(JSON.stringify(["香蕉"]));
      }
      const body = url.includes("/months")
        ? [{ year: 2026, month: 10 }]
        : url.includes("/defaults")
          ? {
              align: "none",
              link: "none",
              size: "full",
              sizes: [
                {
                  name: "thumbnail",
                  label: document.getElementById("np-i18n") ? "Thumbnail" : "缩略图",
                  width: 150,
                  height: 150,
                  crop: true,
                },
              ],
            }
          : { items: [media] };
      return new Response(JSON.stringify(body), { headers: { "X-Total-Pages": "1" } });
    }),
  );

  document.body.innerHTML =
    '<div class="np-app"><input id="date" type="date" value="2026-10-25"><textarea id="comment"></textarea><div id="tags" data-np-qt="comment"></div></div>';
  initLists();
  initAccount();
  initDates();
  document.querySelector<HTMLInputElement>("#date")!.click();
  expect(document.querySelector(".np-calendar__title")?.textContent).toBe("2026 年 10 月");
  document.body.click();
  const chinese = pickMedia();
  expect(document.querySelector("#np-picker-title")?.textContent).toBe("选择或上传媒体");
  await vi.waitFor(() => expect(document.querySelector("[data-np-picker-id]")).not.toBeNull());
  document.querySelector<HTMLElement>("[data-np-picker-id]")!.click();
  await vi.waitFor(() =>
    expect(document.querySelector('#np-picker-size option[value="thumbnail"]')?.textContent).toBe(
      "缩略图 – 150 × 150",
    ),
  );
  document.querySelector<HTMLButtonElement>(".np-picker__close")!.click();
  await chinese;
  const chineseToken = await createTokenNotice();
  expect(chineseToken.textContent).toBe(`您的新令牌「${tokenName}」为：`);
  expect(chineseToken.querySelector("strong")?.textContent).toBe(`「${tokenName}」`);
  expect(chineseToken.querySelector("img")).toBeNull();
  ensureQuicktags(document.querySelector<HTMLElement>("#tags")!);
  expect(document.querySelector('[data-np-qt-tag="strong"]')?.getAttribute("aria-label")).toBe(
    "b（粗体）",
  );
  expect(replaceLast("苹果、 香", "香蕉")).toBe("苹果、 香蕉、 ");

  const catalog = document.createElement("script");
  catalog.id = "np-i18n";
  catalog.type = "application/json";
  catalog.textContent = JSON.stringify({
    locale: "en-US",
    messages: {
      "年-月-日 时:分": "YYYY-MM-DD HH:mm",
      清除时间: "Clear time",
      选择日期和时间: "Choose date and time",
      "{0}，切换到月份选择": "{0}, choose month",
      "{0}，回到日期": "{0}, return to dates",
      "{0}的月份": "Months in {0}",
      上一年: "Previous year",
      下一年: "Next year",
      上个月: "Previous month",
      下个月: "Next month",
      时: "Hour",
      分: "Minute",
      确定: "OK",
      现在: "Now",
      选择或上传媒体: "Select or upload media",
      选择: "Select",
      关闭对话框: "Close dialog",
      左: "Left",
      中: "Center",
      右: "Right",
      无: "None",
      媒体文件: "Media file",
      附件页面: "Attachment page",
      "自定义 URL": "Custom URL",
      全尺寸: "Full size",
      "全尺寸 – {0} × {1}": "Full size – {0} × {1}",
      所有多媒体项目: "All media items",
      图片: "Images",
      音频: "Audio",
      视频: "Video",
      文档: "Documents",
      全部日期: "All dates",
      "{0}×{1} 像素": "{0}×{1} pixels",
      "已选{0} 个": "{0} selected",
      粗体: "Bold",
      关闭粗体标签: "Close bold tag",
      关闭标签: "Close tags",
      关闭所有打开的标签: "Close all open tags",
      非常弱: "Very weak",
      "请求失败（{0}）": "Request failed ({0})",
      "您的新令牌{0}为：": "{0} is your new token:",
      "「{0}」": "“{0}”",
      "（{0}）": "({0})",
      "{0}：{1}": "{0}: {1}",
      "{0}（{1}）": "{0} ({1})",
      "标签分隔符\u0004、": ",",
      页面脚本没有加载: "The page script did not load",
      挂载点没有模块地址: "The mount point has no module URL",
      "挂载点的 ctx 不是合法 JSON": "The mount context is not valid JSON",
      "模块 {0} 没有默认导出的 mount(el, ctx)": "Module {0} has no default mount(el, ctx) export",
      "云海 <img src=x>": "This content must remain unchanged",
    },
  });
  document.head.replaceChildren(catalog);
  document.body.innerHTML = `<div class="np-app">
    <input id="date" type="datetime-local" value="2026-10-25T12:55">
    <textarea id="comment"></textarea><div id="tags" data-np-qt="comment"></div>
    <input id="password" type="password" data-np-pw-strength="strength"><div id="strength"></div>
    <input id="suggest" data-np-tag-suggest="tag" value="apple, ba">
  </div>`;
  initDates();
  initMedia();
  initPassword();
  const date = document.querySelector<HTMLInputElement>("#date")!;
  expect(date.placeholder).toBe("YYYY-MM-DD HH:mm");
  expect(document.querySelector("[data-np-date-clear]")?.getAttribute("aria-label")).toBe(
    "Clear time",
  );
  date.click();
  const calendar = document.querySelector<HTMLElement>(".np-picker--float")!;
  expect(calendar.getAttribute("aria-label")).toBe("Choose date and time");
  expect(calendar.querySelector('[data-key="title"]')?.textContent).toBe("October 2026");
  expect(calendar.querySelector(".np-calendar__dow")?.textContent).toBe("M");
  expect(calendar.querySelector('[data-key="d:2026-10-25"]')?.getAttribute("aria-label")).toBe(
    "Sunday, October 25, 2026",
  );
  calendar.querySelector<HTMLElement>('[data-key="title"]')!.click();
  expect(calendar.querySelector('[data-key="mo:3"]')?.textContent).toBe("Mar");
  calendar.querySelector<HTMLElement>('[data-key="mo:3"]')!.click();
  expect(calendar.querySelector('[data-key="title"]')?.textContent).toBe("March 2026");
  document.body.click();
  expect(date.value).toBe("2026-10-25 12:55");

  ensureQuicktags(document.querySelector<HTMLElement>("#tags")!);
  const bold = document.querySelector<HTMLButtonElement>('[data-np-qt-tag="strong"]')!;
  expect(bold.getAttribute("aria-label")).toBe("b (Bold)");
  bold.click();
  expect(bold.getAttribute("aria-label")).toBe("/b (Close bold tag)");
  const password = document.querySelector<HTMLInputElement>("#password")!;
  password.value = "abc";
  password.dispatchEvent(new Event("input", { bubbles: true }));
  expect(document.querySelector("#strength")?.textContent).toBe("Very weak");
  expect(problemText(null, 503)).toBe("Request failed (503)");
  expect(problemText({ detail: "Server error" }, 503)).toBe("Server error");

  const english = pickMedia({ multiple: true });
  await vi.waitFor(() => expect(document.querySelector("[data-np-picker-id]")).not.toBeNull());
  const dialog = document.querySelector<HTMLDialogElement>("dialog.np-picker")!;
  expect(dialog.querySelector("#np-picker-title")?.textContent).toBe("Select or upload media");
  expect(dialog.querySelector(".np-picker__close")?.textContent).toBe("Close dialog");
  expect(dialog.querySelector('#np-picker-align option[value="left"]')?.textContent).toBe("Left");
  expect(dialog.querySelector('#np-picker-link option[value="file"]')?.textContent).toBe(
    "Media file",
  );
  await vi.waitFor(() =>
    expect(dialog.querySelector('#np-mp-date option[value="202610"]')?.textContent).toBe(
      "October 2026",
    ),
  );
  dialog.querySelector<HTMLElement>("[data-np-picker-id]")!.click();
  await vi.waitFor(() =>
    expect(dialog.querySelector('#np-picker-size option[value="thumbnail"]')?.textContent).toBe(
      "Thumbnail – 150 × 150",
    ),
  );
  expect(dialog.querySelector('#np-picker-size option[value="full"]')?.textContent).toBe(
    "Full size – 1600 × 900",
  );
  expect(dialog.querySelector<HTMLInputElement>("#np-picker-name")?.value).toBe(media.title);
  expect(dialog.querySelector(".np-picker__facts")?.textContent).toContain("1600×900 pixels");
  expect(dialog.querySelector(".np-picker__facts")?.textContent).toContain(
    new Date(media.createdAt).toLocaleDateString("en-US", {
      year: "numeric",
      month: "long",
      day: "numeric",
    }),
  );
  expect(dialog.querySelector(".np-picker__selection")?.textContent).toContain("1 selected");
  expect(dialog.querySelector("img[src=x]")).toBeNull();
  dialog.querySelector<HTMLButtonElement>(".np-picker__close")!.click();
  await expect(english).resolves.toBeNull();

  const englishToken = await createTokenNotice();
  expect(englishToken.textContent).toBe(`“${tokenName}” is your new token:`);
  expect(englishToken.querySelector("strong")?.textContent).toBe(`“${tokenName}”`);
  expect(englishToken.querySelector("img")).toBeNull();

  const actions = document.createElement("section");
  actions.innerHTML = `<div data-np-comment-views><a href="?status=pending"><span class="np-views__count"></span></a></div>
    <div class="np-views"><a href="?filter=updates"><span class="np-views__count">(3)</span></a></div>
    <form id="bulk"><select name="action"><option value="delete" data-np-danger="This is permanent">Delete</option></select>
      <button type="button" data-np-bulk-apply>Apply</button></form>
    <input type="checkbox" name="ids" form="bulk" value="7" checked>`;
  document.body.append(actions);
  applyCounts(actions, {
    ok: true,
    counts: { all: 3, pending: 2, approved: 1, spam: 0, trashed: 0, total: 3, pendingTotal: 2 },
  });
  expect(actions.querySelector("[data-np-comment-views] .np-views__count")?.textContent).toBe(
    "(2)",
  );
  changeViewCount("updates", -1);
  expect(actions.querySelector(".np-views .np-views__count")?.textContent).toBe("(2)");
  const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
  actions.querySelector<HTMLButtonElement>("[data-np-bulk-apply]")!.click();
  expect(confirm).toHaveBeenCalledWith("Delete: This is permanent");

  initTagSuggest();
  const suggest = document.querySelector<HTMLInputElement>("#suggest")!;
  suggest.focus();
  await vi.waitFor(() =>
    expect(document.querySelector(".np-suggest__item")?.textContent).toBe("香蕉"),
  );
  suggest.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
  suggest.dispatchEvent(new KeyboardEvent("keydown", { key: "Tab", bubbles: true }));
  expect(suggest.value).toBe("apple, 香蕉, ");
  expect(lastPiece("apple, 苹果， 香蕉、 梨")).toBe("梨");
  expect(replaceLast("apple, 苹果， 香", "香蕉")).toBe("apple, 苹果， 香蕉, ");
  suggest.blur();

  const modules = document.createElement("section");
  modules.innerHTML = `<div data-np-mount="module"></div>
    <div data-np-mount="module" data-np-module="/invalid.js"><script data-np-ctx type="application/json">{</script></div>
    <div data-np-mount="module" data-np-module="/missing.js"><script data-np-ctx type="application/json">{}</script></div>`;
  document.body.append(modules);
  const errors = vi.spyOn(console, "error").mockImplementation(() => undefined);
  await mountModules(() => Promise.resolve({}));
  expect([...modules.querySelectorAll('[role="alert"]')].map((alert) => alert.textContent)).toEqual(
    [
      "The page script did not load",
      "The page script did not load",
      "The page script did not load",
    ],
  );
  expect(errors.mock.calls.map((call) => call[1])).toEqual([
    "The mount point has no module URL",
    "The mount context is not valid JSON",
    "Module /missing.js has no default mount(el, ctx) export",
  ]);
});

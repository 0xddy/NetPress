import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// jsdom 没有 Element.animate：淡入淡出与底色动画直接到终态。这里测的是就地操作的 DOM 结果：请求的字段、行换状态 / 淡出、撤销行、计数更新、回复行的开合。
const lists = await import("./lists");
const comments = await import("./comments");
const quicktags = await import("./quicktags");

lists.init();
comments.init();

function click(el: Element): void {
  el.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, button: 0 }));
}

const flush = (): Promise<void> => new Promise((resolve) => setTimeout(resolve, 0));

function page(): void {
  document.body.innerHTML = `
    <nav><ul><li data-np-nav="comments"><a class="np-menu__link" href="/admin/comments"><span class="np-menu__name">评论 <span class="np-bubble np-bubble--alert">2</span></span></a></li></ul></nav>
    <a class="np-ab__link" href="/admin/comments?status=pending"><span class="np-ab__label">2</span><span class="np-sr">2 条评论待审</span></a>
    <form id="np-actions" action="/admin/_actions/comments"><input name="__RequestVerificationToken" value="tok" /></form>
    <section data-np-comments="/admin/comments" data-np-comments-view="all">
      <ul data-np-comment-views>
        <li><a href="/admin/comments">全部<span class="np-views__count">（3）</span></a></li>
        <li><a href="/admin/comments?status=pending">待审<span class="np-views__count">（2）</span></a></li>
        <li><a href="/admin/comments?status=approved">已批准<span class="np-views__count">（1）</span></a></li>
        <li><a href="/admin/comments?status=trashed">回收站<span class="np-views__count">（0）</span></a></li>
      </ul>
      <span class="np-pager__total">3 项</span>
      <table><tbody>
        <tr id="comment-7" class="is-warn is-unapproved" data-np-comment="7" data-np-post="3" data-np-status="pending">
          <th><input type="checkbox" name="ids" value="7" form="np-actions" checked /></th>
          <td><span class="pg-comments__avatar"></span><strong class="pg-comments__name">王磊</strong></td>
          <td><div class="pg-comments__text">登山杖选哪种？</div>
            <textarea class="pg-comments__raw" hidden data-np-author="王磊" data-np-email="w@example.com" data-np-url="https://wanglei.example" data-np-guest="1">登山杖选哪种？</textarea>
            <div class="np-row-actions">
              <span><button type="submit" value="approve:7" data-np-comment-act="dim" data-np-flash="dim">批准</button></span>
              <span><a href="?reply=7" data-np-comment-inline="replyto" aria-expanded="false">回复</a></span>
              <span><button type="button" data-np-comment-inline="edit" aria-expanded="false">快速编辑</button></span>
              <span><button type="submit" value="trash:7" data-np-comment-act="remove" data-np-flash="delete" data-np-undo="trash">移至回收站</button></span>
            </div></td>
          <td><span data-np-post-count="3"><span data-np-count="approved">1</span><span data-np-count-sr="approved">1 条已批准的评论</span>
            <a class="np-comment-count__pending"><span data-np-count="pending">2</span><span data-np-count-sr="pending">2 条待审评论</span></a></span></td>
        </tr>
      </tbody></table>
    </section>
    <template id="np-replyrow-template"><tr id="np-replyrow"><td colspan="4"><fieldset>
      <legend><span data-np-reply-when="edit">编辑评论</span><span data-np-reply-when="replyto">回复评论</span></legend>
      <div data-np-qt="np-replycontent"></div><textarea id="np-replycontent"></textarea>
      <div data-np-reply-when="edit"><input id="np-author-name" /><input id="np-author-email" /><input id="np-author-url" /></div>
      <button type="button" data-np-reply-save><span data-np-reply-when="edit">更新评论</span><span data-np-reply-when="replyto" data-np-reply-label>回复</span></button>
      <button type="button" data-np-reply-cancel>取消</button><span hidden data-np-reply-spinner></span>
      <div hidden data-np-reply-error><span class="np-banner__text"></span></div>
    </fieldset></td></tr></template>`;
}

let sent: Array<Record<string, string>> = [];

function respond(body: object): void {
  vi.stubGlobal(
    "fetch",
    vi.fn(async (_url: string, init: RequestInit) => {
      sent.push(Object.fromEntries((init.body as FormData).entries()) as Record<string, string>);
      return new Response(JSON.stringify(body), {
        status: 200,
        headers: { "content-type": "application/json" },
      });
    }),
  );
}

const counts = { all: 2, pending: 1, approved: 1, spam: 0, trashed: 1, pendingTotal: 1, total: 2 };

beforeEach(() => {
  sent = [];
  page();
});

afterEach(() => {
  vi.unstubAllGlobals();
});

describe("行操作", () => {
  it("批准（dim）：带 ajax=1 与防伪令牌发出去，行换成已批准，计数全更新", async () => {
    respond({ ok: true, status: "approved", counts, post: { id: 3, approved: 2, pending: 1 } });
    click(document.querySelector("[data-np-comment-act='dim']")!);
    await flush();
    await flush();
    expect(sent[0]).toMatchObject({
      action: "approve:7",
      ajax: "1",
      __RequestVerificationToken: "tok",
      returnUrl: "/admin/comments",
    });
    const row = document.getElementById("comment-7")!;
    expect(row.classList.contains("is-unapproved")).toBe(false);
    expect(row.dataset["npStatus"]).toBe("approved");
    const views = [...document.querySelectorAll(".np-views__count")].map((n) => n.textContent);
    expect(views).toEqual(["（2）", "（1）", "（1）", "（1）"]);
    expect(document.querySelector(".np-bubble")!.textContent).toBe("1");
    expect(document.querySelector(".np-ab__label")!.textContent).toBe("1");
    expect(document.querySelector(".np-ab__link .np-sr")!.textContent).toBe("1 条评论待审");
    expect(document.querySelector(".np-pager__total")!.textContent).toBe("2 项");
    expect(document.querySelector("[data-np-count='approved']")!.textContent).toBe("2");
    expect(document.querySelector("[data-np-count-sr='pending']")!.textContent).toBe(
      "1 条待审评论",
    );
  });

  it("移至回收站：行藏起来、勾选去掉，前面插撤销行；撤销把原状态带回去", async () => {
    respond({ ok: true, status: "trashed", counts, post: { id: 3, approved: 1, pending: 1 } });
    click(document.querySelector("[data-np-undo='trash']")!);
    await flush();
    await flush();
    const row = document.getElementById("comment-7") as HTMLTableRowElement;
    expect(row.hidden).toBe(true);
    expect((row.querySelector("input[name='ids']") as HTMLInputElement).checked).toBe(false);
    const undo = document.getElementById("undo-7")!;
    expect(undo.hidden).toBe(false);
    expect(undo.textContent).toContain("王磊 的评论已移动至回收站。");

    sent = [];
    respond({ ok: true, status: "pending", counts, post: { id: 3, approved: 1, pending: 2 } });
    click(undo.querySelector("[data-np-comment-undo]")!);
    await flush();
    await flush();
    expect(sent[0]).toMatchObject({ action: "untrash:7", "from.7": "pending" });
    expect(document.getElementById("undo-7")).toBeNull();
    expect(row.hidden).toBe(false);
  });

  it("撤销后按服务端给的状态换行的待审底色", async () => {
    // 列表绘制时允许永久删除，发请求时评论已恢复正常：按实际结果显示撤销。
    const stale = document.querySelector<HTMLButtonElement>("[data-np-undo='trash']")!;
    delete stale.dataset["npUndo"];
    stale.value = "delete:7";
    respond({ ok: true, status: "trashed", counts, post: { id: 3, approved: 1, pending: 1 } });
    click(stale);
    await flush();
    await flush();

    // 服务端回到的是已批准（比如评论记着的原状态），不是撤销行里记的 pending：行去掉待审底色
    respond({ ok: true, status: "approved", counts, post: { id: 3, approved: 2, pending: 1 } });
    click(document.getElementById("undo-7")!.querySelector("[data-np-comment-undo]")!);
    await flush();
    await flush();
    const row = document.getElementById("comment-7")!;
    expect(row.hidden).toBe(false);
    expect(row.classList.contains("is-unapproved")).toBe(false);
    expect(row.dataset["npStatus"]).toBe("approved");
    expect(sent.at(-1)).toMatchObject({ action: "untrash:7", "from.7": "" });
  });

  it("没做成：行回来、出错误提示", async () => {
    respond({ ok: false, error: "这条评论已不存在。" });
    click(document.querySelector("[data-np-undo='trash']")!);
    await flush();
    await flush();
    expect(document.getElementById("comment-7")!.hidden).toBe(false);
    expect(document.getElementById("undo-7")).toBeNull();
    expect(document.body.textContent).toContain("这条评论已不存在。");
  });
});

describe("回复 / 快速编辑", () => {
  it("回复：插在这一行下面，待审的是「批准并回复」，带快捷标签；取消后拿掉、aria-expanded 复位", async () => {
    const trigger = document.querySelector<HTMLElement>("[data-np-comment-inline='replyto']")!;
    click(trigger);
    const reply = document.getElementById("np-replyrow")!;
    expect(document.getElementById("comment-7")!.nextElementSibling).toBe(reply);
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    expect(reply.querySelector("[data-np-reply-label]")!.textContent).toBe("批准并回复");
    expect(reply.querySelector<HTMLElement>("[data-np-reply-when='edit']")!.hidden).toBe(true);
    expect(reply.querySelectorAll(".np-qt__button")).toHaveLength(7);
    click(reply.querySelector("[data-np-reply-cancel]")!);
    await flush();
    expect(document.getElementById("np-replyrow")).toBeNull();
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
  });

  it("快速编辑：填好原文与名字邮箱；提交后用服务端画的行换掉原行", async () => {
    click(document.querySelector("[data-np-comment-inline='edit']")!);
    await flush();
    const reply = document.getElementById("np-replyrow")!;
    expect((reply.querySelector("textarea") as HTMLTextAreaElement).value).toBe("登山杖选哪种？");
    expect((reply.querySelector("#np-author-name") as HTMLInputElement).value).toBe("王磊");
    expect((reply.querySelector("#np-author-url") as HTMLInputElement).value).toBe(
      "https://wanglei.example",
    );
    (reply.querySelector("textarea") as HTMLTextAreaElement).value = "改过的正文";
    respond({
      ok: true,
      status: "pending",
      counts,
      post: { id: 3, approved: 1, pending: 2 },
      row: '<tr id="comment-7" data-np-comment="7"><td class="pg-comments__text">改过的正文</td></tr>',
    });
    click(reply.querySelector("[data-np-reply-save]")!);
    await flush();
    await flush();
    expect(sent[0]).toMatchObject({
      action: "edit:7",
      body: "改过的正文",
      authorName: "王磊",
      authorEmail: "w@example.com",
      authorUrl: "https://wanglei.example",
    });
    expect(document.getElementById("comment-7")!.textContent).toContain("改过的正文");
  });

  it("空正文：回复行里出错误提示（role=alert）", async () => {
    click(document.querySelector("[data-np-comment-inline='replyto']")!);
    respond({ ok: false, error: "请输入您的评论文字。" });
    click(document.querySelector("[data-np-reply-save]")!);
    await flush();
    await flush();
    const error = document.querySelector<HTMLElement>("[data-np-reply-error]")!;
    expect(error.hidden).toBe(false);
    expect(error.getAttribute("role")).toBe("alert");
    expect(error.textContent).toBe("请输入您的评论文字。");
  });
});

describe("快捷标签", () => {
  it("没有选区时一次开一次关，有选区就包起来，「关闭标签」倒着关", () => {
    document.body.innerHTML = `<div data-np-qt="t"></div><textarea id="t"></textarea>`;
    const bar = document.querySelector<HTMLElement>("[data-np-qt]")!;
    quicktags.ensure(bar);
    const area = document.getElementById("t") as HTMLTextAreaElement;
    const b = bar.querySelector<HTMLButtonElement>("[data-np-qt-tag='strong']")!;
    const i = bar.querySelector<HTMLButtonElement>("[data-np-qt-tag='em']")!;
    click(b);
    expect(area.value).toBe("<strong>");
    expect(b.textContent).toBe("/b");
    area.setSelectionRange(area.value.length, area.value.length);
    click(i);
    expect(area.value).toBe("<strong><em>");
    quicktags.closeAll(area, bar);
    expect(area.value).toBe("<strong><em></em></strong>");
    expect(b.textContent).toBe("b");

    area.value = "你好";
    area.setSelectionRange(0, 2);
    click(bar.querySelector("[data-np-qt-tag='code']")!);
    expect(area.value).toBe("<code>你好</code>");
  });
});

import type { BlockTree } from "@netpress/editor-sdk";
import { h, render } from "preact";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { MountContext } from "../context";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { blockLines, diffLines } from "./lines";
import {
  RevisionsApp,
  buildPositions,
  initialSelection,
  type RevisionsAppProps,
  type RevisionsPayload,
} from "./RevisionsApp";

const CTX: MountContext = {
  apiBase: "/api/v1",
  csrf: { header: "X-CSRF-Token", token: "tok" },
  user: { id: 1, name: "管理员", capabilities: [] },
  locale: "zh-CN",
  page: { url: "/admin/content/post/7/revisions", title: "修订", pluginId: "netpress.core" },
};

const PAYLOAD: RevisionsPayload = {
  current: {
    title: "新标题",
    author: "管理员",
    at: "17:03",
    atFull: "2026-10-25 17:03",
    version: 3,
    userId: 1,
    ago: "1 分 前",
    dateShort: "2026年10月25日 @ 17:03",
  },
  revisions: [
    {
      id: 11,
      kind: "autosave",
      kindLabel: "自动保存",
      author: "管理员",
      authorId: 1,
      createdAt: "2026-10-25T17:02:00+08:00",
      at: "17:02",
      atFull: "",
      title: "自动保存的标题",
      ago: "2 分 前",
      dateShort: "2026年10月25日 @ 17:02",
    },
    {
      id: 12,
      kind: "manual",
      kindLabel: "修订",
      author: "管理员",
      authorId: 1,
      createdAt: "2026-10-25T17:03:00+08:00",
      at: "17:03",
      atFull: "",
      title: "新标题",
      isCurrent: true,
      ago: "1 分 前",
      dateShort: "2026年10月25日 @ 17:03",
    },
    {
      id: 10,
      kind: "manual",
      kindLabel: "修订",
      author: "小编",
      authorId: 2,
      createdAt: "2026-10-25T16:00:00+08:00",
      at: "16:00",
      atFull: "",
      title: "旧标题",
      ago: "1 小时 前",
      dateShort: "2026年10月25日 @ 16:00",
    },
    {
      id: 9,
      kind: "publish",
      kindLabel: "发布",
      author: "小编",
      authorId: 2,
      createdAt: "2026-10-24T09:00:00+08:00",
      at: "昨天 09:00",
      atFull: "",
      title: "更早",
      ago: "1 天 前",
      dateShort: "2026年10月24日 @ 09:00",
    },
  ],
};

const paragraph = (id: string, text: string) => ({ id, type: "core/paragraph", attrs: { text } });
const CURRENT: BlockTree = {
  v: 1,
  blocks: [paragraph("a", "你好世界"), paragraph("b", "第二段不变"), paragraph("d", "新加的一段")],
};
const OLD: BlockTree = { v: 1, blocks: [paragraph("a", "你好"), paragraph("b", "第二段不变")] };

function fakeFetch(restoreStatus: number) {
  const calls: { url: string; method: string; ifMatch: string | null }[] = [];
  const fetcher: typeof fetch = (input, init) => {
    const url = String(input);
    calls.push({
      url,
      method: init?.method ?? "GET",
      ifMatch: new Headers(init?.headers).get("If-Match"),
    });
    const json = (body: unknown, status = 200) =>
      new Response(JSON.stringify(body), {
        status,
        headers: { "Content-Type": "application/json" },
      });
    if (url.endsWith("/restore"))
      return Promise.resolve(
        restoreStatus === 200
          ? json({ id: 7, version: 4 })
          : json({ title: "版本已更新" }, restoreStatus),
      );
    if (url.endsWith("/content/post/7"))
      return Promise.resolve(json({ id: 7, title: "新标题", excerpt: "摘要", body: CURRENT }));
    if (url.endsWith("/revisions/9"))
      return Promise.resolve(json({ id: 9, title: "更早", excerpt: "摘要", body: OLD }));
    if (url.endsWith("/revisions/10"))
      return Promise.resolve(json({ id: 10, title: "旧标题", excerpt: "摘要", body: OLD }));
    if (url.endsWith("/revisions/11"))
      return Promise.resolve(
        json({ id: 11, title: "自动保存的标题", excerpt: "摘要", body: CURRENT }),
      );
    if (url.endsWith("/revisions/12"))
      return Promise.resolve(json({ id: 12, title: "新标题", excerpt: "摘要", body: CURRENT }));
    return Promise.resolve(new Response(JSON.stringify({ title: "没有" }), { status: 404 }));
  };
  return { fetcher, calls };
}

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));
async function settle(): Promise<void> {
  for (let i = 0; i < 6; i++) await tick();
}

let hosts: HTMLElement[] = [];
afterEach(() => {
  for (const host of hosts) {
    render(null, host);
    host.remove();
  }
  hosts = [];
  vi.restoreAllMocks();
  vi.useRealTimers();
});

function mount(props: Partial<RevisionsAppProps> = {}, restoreStatus = 200) {
  const host = document.createElement("div");
  document.body.appendChild(host);
  hosts.push(host);
  const { fetcher, calls } = fakeFetch(restoreStatus);
  const navigate = vi.fn();
  const replaceUrl = vi.fn();
  render(
    h(RevisionsApp, {
      context: CTX,
      contentType: "post",
      contentId: 7,
      editUrl: "/admin/content/post/7",
      payload: PAYLOAD,
      definitions: CORE_BLOCKS,
      fetcher,
      navigate,
      replaceUrl,
      ...props,
    }),
    host,
  );
  return { host, calls, navigate, replaceUrl };
}

const text = (host: HTMLElement, selector: string) =>
  host.querySelector(selector)?.textContent?.replace(/\s+/g, " ").trim() ?? "";

describe("刻度与缺省选中（WordPress revisions.js）", () => {
  it("修订按时间从旧到新排，含自动保存；最新那条与当前一样的是「当前修订版本」", () => {
    const positions = buildPositions(PAYLOAD);
    expect(positions.map((p) => p.key)).toEqual(["9", "10", "11", "12"]);
    expect(positions.map((p) => p.current)).toEqual([false, false, false, true]);
    expect(positions[2]!.autosave).toBe(true);
  });

  it("没有和当前一样的修订时，最后补一格「当前修订版本」直接取内容", () => {
    const positions = buildPositions({
      ...PAYLOAD,
      revisions: PAYLOAD.revisions.filter((r) => r.id !== 12),
    });
    expect(positions.map((p) => p.key)).toEqual(["9", "10", "11", "current"]);
    expect(positions[3]!.current).toBe(true);
    expect(positions[3]!.revisionId).toBeNull();
  });

  it("?revision= 选那一版、?from=&to= 是两版模式、compare=mine 选我的自动保存、缺省最后一个", () => {
    const positions = buildPositions(PAYLOAD);
    expect(initialSelection(positions, PAYLOAD, "?revision=10")).toEqual({
      compareTwo: false,
      from: 0,
      to: 1,
    });
    expect(initialSelection(positions, PAYLOAD, "?from=9&to=12")).toEqual({
      compareTwo: true,
      from: 0,
      to: 3,
    });
    expect(initialSelection(positions, PAYLOAD, "", "mine")).toEqual({
      compareTwo: false,
      from: 1,
      to: 2,
    });
    expect(initialSelection(positions, PAYLOAD, "")).toEqual({ compareTwo: false, from: 2, to: 3 });
  });
});

describe("对比的行（lines.ts）", () => {
  it("区块一块一行，经典区块按 HTML 分行", () => {
    const definitions = indexDefinitions(CORE_BLOCKS);
    const tree: BlockTree = {
      v: 1,
      blocks: [
        paragraph("a", "第一段"),
        { id: "f", type: "core/freeform", attrs: { html: "<p>甲</p>\n\n<p>乙</p>" } },
      ],
    };
    expect(blockLines(tree, definitions)).toEqual(["第一段", "<p>甲</p>", "<p>乙</p>"]);
  });

  it("连着的删除与添加两两配对做字级对比，多的单独成行，没变的两边都有", () => {
    const rows = diffLines(["你好", "不变", "删掉的"], ["你好世界", "不变"]);
    expect(rows.map((r) => r.kind)).toEqual(["changed", "context", "deleted"]);
    expect(rows[0]!.right!.map((s) => `${s.kind}:${s.text}`)).toEqual(["same:你好", "ins:世界"]);
    expect(rows[2]!.right).toBeNull();
  });
});

describe("对比页", () => {
  it("打开时指着当前修订版本：作者卡片、恢复灰掉、下一个灰掉，标题改了出两栏对比", async () => {
    const { host, calls } = mount();
    await settle();
    expect(calls.map((c) => c.url)).toEqual([
      "/api/v1/content/post/7/revisions/11",
      "/api/v1/content/post/7/revisions/12",
    ]);
    expect(text(host, ".npe-revs__diff-meta--to .npe-revs__byline")).toBe(
      "当前修订版本由 管理员 作出",
    );
    expect(text(host, ".npe-revs__diff-meta--to .npe-revs__date")).toBe("(2026年10月25日 @ 17:03)");
    expect(host.querySelector<HTMLButtonElement>(".npe-revs__restore")!.disabled).toBe(true);
    expect(host.querySelector<HTMLButtonElement>(".npe-revs__next button")!.disabled).toBe(true);
    expect(host.querySelector<HTMLButtonElement>(".npe-revs__prev button")!.disabled).toBe(false);
    const headings = [...host.querySelectorAll(".npe-revs__fields > h2")].map((e) => e.textContent);
    expect(headings).toEqual(["标题"]);
    expect(text(host, ".npe-revs__table .npe-revs__deleted del")).toBe("自动保存的");
    expect(text(host, ".npe-revs__table .npe-revs__added ins")).toBe("新");
    expect(host.querySelector(".npe-revs__handle")!.getAttribute("style")).toContain("left: 100%");
  });

  it("「上一个」到自动保存：红字卡片「管理员 的自动保存」、「恢复此自动保存」可点，地址栏换成 ?revision=11", async () => {
    const { host, replaceUrl } = mount();
    await settle();
    host.querySelector<HTMLButtonElement>(".npe-revs__prev button")!.click();
    await settle();
    expect(text(host, ".npe-revs__diff-meta--to .npe-revs__byline")).toBe("管理员 的自动保存");
    expect(
      host
        .querySelector(".npe-revs__diff-meta--to .npe-revs__card")!
        .classList.contains("is-autosave"),
    ).toBe(true);
    const restore = host.querySelector<HTMLButtonElement>(".npe-revs__restore")!;
    expect(restore.textContent).toBe("恢复此自动保存");
    expect(restore.disabled).toBe(false);
    await new Promise((resolve) => setTimeout(resolve, 300));
    expect(replaceUrl).toHaveBeenLastCalledWith("?revision=11");
  });

  it("把手上按 Home 到最早一版（和空的比，全是添加），→ 往后一版", async () => {
    const { host } = mount();
    await settle();
    const handle = host.querySelector<HTMLElement>(".npe-revs__handle")!;
    handle.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Home", bubbles: true, cancelable: true }),
    );
    await settle();
    expect(handle.getAttribute("style")).toContain("left: 0%");
    expect([...host.querySelectorAll(".npe-revs__fields > h2")].map((e) => e.textContent)).toEqual([
      "标题",
      "内容",
      "摘要",
    ]);
    expect(host.querySelectorAll(".npe-revs__deleted").length).toBe(0);
    handle.dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true, cancelable: true }),
    );
    await settle();
    expect(text(host, ".npe-revs__diff-meta--to .npe-revs__byline")).toBe("由 小编 作出的版本");
  });

  it("「比较任意两个版本」：两个把手、「从：」那一行露出来，上一个 / 下一个收起，地址栏 ?from=&to=", async () => {
    const { host, replaceUrl } = mount();
    await settle();
    const box = host.querySelector<HTMLInputElement>(".npe-revs__toggle input")!;
    box.click();
    await settle();
    expect(host.querySelectorAll(".npe-revs__handle").length).toBe(2);
    expect(host.querySelector(".npe-revs__buttons")).toBeNull();
    expect(text(host, ".npe-revs__diff-meta--from strong")).toBe("从：");
    await new Promise((resolve) => setTimeout(resolve, 300));
    expect(replaceUrl).toHaveBeenLastCalledWith("?from=11&to=12");
    // 「从」不能越过「到」
    const fromHandle = host.querySelector<HTMLElement>(".npe-revs__handle.is-from")!;
    fromHandle.dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true, cancelable: true }),
    );
    await settle();
    expect(fromHandle.getAttribute("style")).toContain(`left: ${(2 / 3) * 100}%`);
  });

  it("触摸拖动两个版本的把手，取消后释放活动指针并保留各自刻度", async () => {
    const { host } = mount({ search: "?from=10&to=11" });
    await settle();
    const slider = host.querySelector<HTMLElement>(".npe-revs__slider")!;
    const from = slider.querySelector<HTMLElement>(".is-from")!;
    const to = slider.querySelector<HTMLElement>(".is-to")!;
    slider.setPointerCapture = vi.fn();
    slider.hasPointerCapture = vi.fn(() => true);
    slider.releasePointerCapture = vi.fn();
    slider.getBoundingClientRect = () => new DOMRect(100, 0, 300, 10);

    const send = (target: HTMLElement, type: string, clientX: number, pointerId = 9) => {
      target.dispatchEvent(new PointerEvent(type, { bubbles: true, cancelable: true, pointerType: "touch", pointerId, clientX }));
    };
    send(to, "pointerdown", 300);
    send(slider, "pointermove", 400);
    await settle();
    expect(slider.setPointerCapture).toHaveBeenCalledWith(9);
    expect(document.activeElement).toBe(to);
    expect(to.style.left).toBe("300px");
    send(slider, "pointercancel", 400);
    send(slider, "pointermove", 200);
    await settle();
    expect(slider.releasePointerCapture).toHaveBeenCalledWith(9);
    expect(to.style.left).toBe("100%");

    send(from, "pointerdown", 200, 10);
    send(slider, "pointermove", 420, 10);
    await settle();
    expect(from.style.left).toBe("200px");
    expect(to.style.left).toBe("100%");
    send(slider, "pointerup", 420, 10);
    await settle();
    expect(from.style.left).toBe(`${(2 / 3) * 100}%`);
  });

  it("恢复：POST …/revisions/{id}/restore 后回编辑页", async () => {
    const { host, calls, navigate } = mount({ search: "?revision=10" });
    await settle();
    host.querySelector<HTMLButtonElement>(".npe-revs__restore")!.click();
    await settle();
    expect(
      calls.some(
        (c) =>
          c.method === "POST" &&
          c.url.endsWith("/revisions/10/restore") &&
          c.ifMatch === `W/"${PAYLOAD.current.version}"`,
      ),
    ).toBe(true);
    expect(navigate).toHaveBeenCalledWith("/admin/content/post/7");
  });

  it("经典修订链接失效时等待选择，恢复遇到 412 后保留比较并提示重新加载", async () => {
    vi.useFakeTimers();
    const alert = '[role="alert"]';
    const openMissing = async (search: string) => {
      const compare = new URLSearchParams(search).get("compare");
      const mounted = mount({ search, compare }, 412);
      await vi.advanceTimersByTimeAsync(400);
      expect(text(mounted.host, `${alert} p`), search).toBe("此修订版本不可用。");
      expect(mounted.host.querySelector<HTMLButtonElement>(".npe-revs__restore")!.disabled).toBe(true);
      expect(mounted.calls).toEqual([]);
      expect(mounted.replaceUrl).not.toHaveBeenCalled();
      return mounted;
    };

    for (const search of ["?from=999&to=10", "?from=9&to=999&compare=mine"]) {
      const { host } = await openMissing(search);
      render(null, host);
    }

    const { host, calls, navigate, replaceUrl } = await openMissing("?revision=999");
    host.querySelector<HTMLElement>(".npe-revs__handle")!.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Home", bubbles: true, cancelable: true }),
    );
    await vi.advanceTimersByTimeAsync(400);
    expect(host.querySelector(alert)).toBeNull();
    expect(replaceUrl).toHaveBeenCalledExactlyOnceWith("?revision=9");
    const comparison = text(host, ".npe-revs__fields");
    expect(comparison).toContain("更早");
    const restore = host.querySelector<HTMLButtonElement>(".npe-revs__restore")!;
    expect(restore.disabled).toBe(false);

    restore.click();
    await vi.advanceTimersByTimeAsync(400);
    expect(text(host, `${alert} p`)).toBe("这篇内容已更新。请重新加载比较后再恢复。");
    expect(text(host, `${alert} button`)).toBe("重新加载比较");
    expect(text(host, ".npe-revs__fields")).toBe(comparison);
    expect(replaceUrl).toHaveBeenCalledExactlyOnceWith("?revision=9");
    expect(restore.disabled).toBe(true);
    restore.click();
    await vi.advanceTimersByTimeAsync(400);
    expect(calls).toEqual([
      { url: "/api/v1/content/post/7/revisions/9", method: "GET", ifMatch: null },
      { url: "/api/v1/content/post/7/revisions/9/restore", method: "POST", ifMatch: 'W/"3"' },
    ]);
    expect(navigate).not.toHaveBeenCalled();
  });
});

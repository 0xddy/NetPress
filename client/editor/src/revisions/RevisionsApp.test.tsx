import type { BlockTree } from "@netpress/editor-sdk";
import { h, render } from "preact";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { MountContext } from "../context";
import { CORE_BLOCKS } from "../schema/definitions";
import type { BlockRow } from "./diff";
import {
  RevisionsApp,
  defaultSelection,
  groupRows,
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
      atFull: "2026-10-25 17:02",
      title: "自动保存的标题",
    },
    {
      id: 12,
      kind: "manual",
      kindLabel: "修订",
      author: "管理员",
      authorId: 1,
      createdAt: "2026-10-25T17:03:00+08:00",
      at: "17:03",
      atFull: "2026-10-25 17:03",
      title: "新标题",
      isCurrent: true,
    },
    {
      id: 10,
      kind: "manual",
      kindLabel: "修订",
      author: "小编",
      authorId: 2,
      createdAt: "2026-10-25T16:00:00+08:00",
      at: "16:00",
      atFull: "2026-10-25 16:00",
      title: "旧标题",
    },
    {
      id: 9,
      kind: "publish",
      kindLabel: "发布",
      author: "小编",
      authorId: 2,
      createdAt: "2026-10-24T09:00:00+08:00",
      at: "昨天 09:00",
      atFull: "2026-10-24 09:00",
      title: "更早",
    },
  ],
};

const paragraph = (id: string, text: string) => ({ id, type: "core/paragraph", attrs: { text } });
const CURRENT: BlockTree = {
  v: 1,
  blocks: [
    paragraph("a", "你好世界"),
    paragraph("b", "第二段不变"),
    paragraph("c", "第三段不变"),
    paragraph("d", "新加的一段"),
  ],
};
const OLD: BlockTree = {
  v: 1,
  blocks: [paragraph("a", "你好"), paragraph("b", "第二段不变"), paragraph("c", "第三段不变")],
};

function fakeFetch() {
  const calls: { url: string; method: string }[] = [];
  const fetcher: typeof fetch = (input, init) => {
    const url = String(input);
    calls.push({ url, method: init?.method ?? "GET" });
    const json = (body: unknown) =>
      new Response(JSON.stringify(body), {
        status: 200,
        headers: { "Content-Type": "application/json" },
      });
    if (url.endsWith("/restore")) return Promise.resolve(json({ id: 7, version: 4 }));
    if (url.endsWith("/content/post/7"))
      return Promise.resolve(json({ id: 7, title: "新标题", excerpt: "摘要", body: CURRENT }));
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
});

function mount(props: Partial<RevisionsAppProps> = {}) {
  const host = document.createElement("div");
  document.body.appendChild(host);
  hosts.push(host);
  const { fetcher, calls } = fakeFetch();
  const navigate = vi.fn();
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
      ...props,
    }),
    host,
  );
  return { host, calls, navigate };
}

describe("缺省选中", () => {
  it("冲突对话框过来（compare=mine）选我的自动保存，否则第一条不是当前快照的正式修订", () => {
    expect(defaultSelection(PAYLOAD, "mine")).toBe(11);
    expect(defaultSelection(PAYLOAD, null)).toBe(10);
    expect(
      defaultSelection({ current: PAYLOAD.current, revisions: [PAYLOAD.revisions[1]!] }, null),
    ).toBe(12);
    expect(
      defaultSelection({ ...PAYLOAD, current: { ...PAYLOAD.current, userId: 99 } }, "mine"),
    ).toBe(10);
    expect(
      defaultSelection({ current: PAYLOAD.current, revisions: [PAYLOAD.revisions[0]!] }, null),
    ).toBe(11);
    expect(defaultSelection({ current: PAYLOAD.current, revisions: [] }, null)).toBeNull();
  });
});

describe("无变化的行合并", () => {
  const row = (id: string, kind: BlockRow["kind"], depth = 0): BlockRow => ({
    kind,
    id,
    type: "core/paragraph",
    title: "段落",
    depth,
    indexBefore: 1,
    indexAfter: 1,
    summary: "",
    attrs: [],
  });

  it("连续两个以上顶层无变化合成一组；单个与子行照旧", () => {
    const groups = groupRows([
      row("a", "changed"),
      row("b", "same"),
      row("c", "same"),
      row("d", "same"),
      row("e", "added"),
      row("f", "same"),
      row("g", "same", 1),
    ]);
    expect(groups.map((g) => (g.kind === "run" ? `run:${g.rows.length}` : `${g.row.id}`))).toEqual([
      "a",
      "run:3",
      "e",
      "f",
      "g",
    ]);
  });
});

describe("修订对比页", () => {
  it("列出修订、取两版正文，标题与改过的段落带字级 diff，不变的合成一组", async () => {
    const { host, calls } = mount();
    await settle();

    const items = [...host.querySelectorAll<HTMLElement>(".npe-rev__item[role=option]")];
    expect(items.map((i) => i.textContent?.includes("旧标题"))).toContain(true);
    expect(items.find((i) => i.getAttribute("aria-selected") === "true")?.textContent).toContain(
      "旧标题",
    );
    expect(calls.map((c) => c.url).sort()).toEqual([
      "/api/v1/content/post/7",
      "/api/v1/content/post/7/revisions/10",
    ]);

    const title = host.querySelector<HTMLElement>('[data-field="标题"]')!;
    expect(title.querySelector("del")?.textContent).toBe("旧");
    expect(title.querySelector("ins")?.textContent).toBe("新");
    expect(host.querySelector<HTMLElement>('[data-field="摘要"]')!.textContent).toContain("相同");

    expect(host.querySelector("[data-summary]")!.textContent).toContain("1 处改动");
    expect(host.querySelector("[data-summary]")!.textContent).toContain("1 处新增");
    const changed = host.querySelector<HTMLElement>('.npe-cmp__row[data-kind="changed"]')!;
    expect(changed.querySelector("ins")?.textContent).toBe("世界");
    expect(host.querySelector('.npe-cmp__row[data-kind="added"]')?.textContent).toContain(
      "新加的一段",
    );
    const run = host.querySelector<HTMLElement>("[data-run]")!;
    expect(run.textContent).toContain("第 2–3 个区块");
    expect(run.textContent).toContain("2 个区块无变化");

    // 展开那一组
    run.querySelector("button")!.click();
    await tick();
    expect(host.querySelector("[data-run]")).toBeNull();
    expect(host.querySelectorAll('.npe-cmp__row[data-kind="same"]')).toHaveLength(2);
  });

  it("只看差异隐藏无变化；不含自动保存就不列自动保存；换一版再取一次正文", async () => {
    const { host, calls } = mount();
    await settle();
    const onlyDiff = [...host.querySelectorAll("button")].find(
      (b) => b.textContent === "只看差异",
    )!;
    onlyDiff.click();
    await tick();
    expect(onlyDiff.getAttribute("aria-pressed")).toBe("true");
    expect(host.querySelector("[data-run]")).toBeNull();
    expect(host.querySelector('.npe-cmp__row[data-kind="same"]')).toBeNull();
    expect(host.querySelector('.npe-cmp__row[data-kind="changed"]')).not.toBeNull();

    const check = host.querySelector<HTMLInputElement>(".npe-rev__head input[type=checkbox]")!;
    expect(host.querySelectorAll(".npe-rev__item[role=option]")).toHaveLength(4);
    expect(host.querySelector(".npe-rev__same")?.closest(".npe-rev__item")?.textContent).toContain(
      "17:03",
    );
    check.checked = false;
    check.dispatchEvent(new Event("change", { bubbles: true }));
    await tick();
    expect(host.querySelectorAll(".npe-rev__item[role=option]")).toHaveLength(3);

    const publish = [...host.querySelectorAll<HTMLElement>(".npe-rev__item[role=option]")].find(
      (i) => i.textContent?.includes("更早"),
    )!;
    publish.click();
    await settle();
    expect(calls.map((c) => c.url)).toContain("/api/v1/content/post/7/revisions/9");
    expect(host.querySelector(".npe-notice--error")?.textContent).toContain("没有");
  });

  it("compare=mine 先选我的自动保存；恢复先确认，成功后回编辑页", async () => {
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
    const { host, calls, navigate } = mount({ compare: "mine" });
    await settle();
    expect(host.querySelector('.npe-rev__item[aria-selected="true"]')?.textContent).toContain(
      "自动保存的标题",
    );
    expect(host.querySelector("[data-summary]")!.textContent).toContain("正文没有改动");

    const restore = [...host.querySelectorAll("button")].find(
      (b) => b.textContent === "恢复此版本",
    )!;
    restore.click();
    await settle();
    expect(confirm).toHaveBeenCalled();
    expect(calls.some((c) => c.url.endsWith("/restore"))).toBe(false);
    expect(navigate).not.toHaveBeenCalled();

    confirm.mockReturnValue(true);
    restore.click();
    await settle();
    expect(calls.find((c) => c.url.endsWith("/restore"))).toEqual({
      url: "/api/v1/content/post/7/revisions/11/restore",
      method: "POST",
    });
    expect(navigate).toHaveBeenCalledWith("/admin/content/post/7");
  });

  it("没有修订时提示，列表框也不画（空的 listbox 对读屏没意义）", async () => {
    const { host } = mount({ payload: { current: PAYLOAD.current, revisions: [] } });
    await settle();
    expect(host.querySelector(".npe-rev__note")?.textContent).toBe("还没有修订。");
    expect(host.querySelector(".npe-rev__empty")).not.toBeNull();
    expect(host.querySelector("[role=listbox]")).toBeNull();
  });

  it("列表框里只有 role=option，当前版本那行在它外面", async () => {
    const { host } = mount();
    await settle();
    const listbox = host.querySelector(".npe-rev__opts[role=listbox]")!;
    expect(listbox).not.toBeNull();
    for (const child of listbox.children) expect(child.getAttribute("role")).toBe("option");
    const current = host.querySelector(".npe-rev__item--current")!;
    expect(current.closest("[role=listbox]")).toBeNull();
    expect(current.getAttribute("aria-current")).toBe("true");
  });

  it("右栏比出来了播报概要，恢复前播「已恢复」", async () => {
    vi.spyOn(window, "confirm").mockReturnValue(true);
    const said: string[] = [];
    const { host } = mount({ announce: (text) => said.push(text) });
    await settle();
    expect(said).toEqual(["已载入对比：1 处改动，1 处新增"]);

    const restore = [...host.querySelectorAll("button")].find(
      (b) => b.textContent === "恢复此版本",
    )!;
    restore.click();
    await settle();
    expect(said).toContain("已恢复");
  });
});

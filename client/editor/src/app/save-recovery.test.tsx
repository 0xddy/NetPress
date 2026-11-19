import { __ } from "@netpress/editor-sdk";
import { act } from "preact/test-utils";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { MountContext } from "../context";
import { CORE_BLOCKS } from "../schema/definitions";
import { update } from "./actions";
import type { EditorPageData } from "./data";
import { startApp, type MountedApp } from "./mount";
import { emptyPost } from "./post";

const context: MountContext = {
  apiBase: "/api/v1", csrf: { header: "X-Csrf", token: "token" },
  user: { id: 1, name: "作者", capabilities: [] }, locale: "zh-CN",
  page: { url: "/admin/content/post/7", title: "编辑", pluginId: "netpress" },
};
const data: EditorPageData = {
  type: { name: "post", label: "文章", icon: "posts", supports: ["title", "body", "revisions"] },
  contentId: 7, can: { publish: true, delete: true, editOthers: true, unfilteredHtml: true },
  taxonomies: [], templates: [], authors: [],
  site: { name: "测试站", url: "http://np.test", dateFormat: "yyyy-MM-dd", timeFormat: "HH:mm",
    timeZone: "Asia/Shanghai", weekStart: 1 },
  urls: { list: "/admin/content/post", new: "/admin/content/post/new", edit: "/admin/content/post/{id}",
    classic: null, revisions: "/admin/content/post/{id}/revisions", patterns: null },
  newerAutosave: null, metaBoxes: null,
};
const initial = { ...emptyPost("post"), id: 7, version: 4, title: "原始标题", status: "published",
  body: { v: 1 as const, blocks: [{ id: "a", type: "core/paragraph", attrs: { text: "原文" } }] } };
let mounted: MountedApp;
let host: HTMLElement;

beforeEach(async () => {
  vi.useFakeTimers();
  vi.stubGlobal("matchMedia", (query: string) => ({ matches: query.includes("prefers-reduced-motion"),
    addEventListener() {}, removeEventListener() {} }));
  vi.stubGlobal("fetch", vi.fn<typeof fetch>(async () => Response.json({})));
  vi.spyOn(console, "warn").mockImplementation(() => undefined);
  host = document.createElement("div");
  document.body.append(host);
  await act(async () => { mounted = startApp(host, context, data, CORE_BLOCKS, initial); });
});

afterEach(() => {
  act(() => mounted?.destroy());
  host?.remove();
  window.localStorage.clear();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

async function editTitle(value: string) {
  await act(async () => {
    const title = host.querySelector<HTMLElement>(".npe-post-title")!;
    title.textContent = value;
    title.dispatchEvent(new Event("input", { bubbles: true }));
    await vi.advanceTimersByTimeAsync(0);
  });
}

function button(root: ParentNode, label: string): HTMLButtonElement {
  const found = [...root.querySelectorAll<HTMLButtonElement>("button")]
    .find((item) => item.textContent?.trim() === label);
  expect(found).toBeDefined();
  return found!;
}

async function click(target: HTMLButtonElement) {
  await act(async () => { target.click(); await vi.advanceTimersByTimeAsync(0); });
}

it("已发布文章自动保存失败持续可见，作者重试后恢复，正式保存错误直到成功才消失", async () => {
  const app = mounted.services;
  let autosaves = 0;
  let saves = 0;
  let complete!: (response: Response) => void;
  vi.mocked(fetch).mockImplementation(async (url, init) => {
    const path = new URL(String(url), "http://np.test").pathname;
    if (path.endsWith("/autosave")) {
      if (++autosaves === 1) return Response.json({ detail: "自动保存服务暂时不可用", traceId: "auto-503" }, { status: 503 });
      return new Promise<Response>((resolve) => { complete = resolve; });
    }
    if (path === "/api/v1/content/post/7" && init?.method === "PUT") {
      if (++saves === 1) return Response.json({ detail: "正式保存服务暂时不可用", traceId: "save-503" }, { status: 503 });
      return Response.json({ ...initial, ...JSON.parse(String(init.body)), version: 5 });
    }
    return Response.json({});
  });
  await editTitle("失败后不能丢失的标题");
  await act(async () => { await vi.advanceTimersByTimeAsync(10_000); });
  expect(app.autosave.get()).toMatchObject({ saving: false, retrying: false, error: expect.stringContaining("auto-503") });
  expect(host.querySelector(".npe-notice--error")?.textContent).toContain("自动保存服务暂时不可用");
  expect(app.autosave.current!.pending).toBe(true);
  expect(app.post.isDirty()).toBe(true);
  await act(async () => { await vi.advanceTimersByTimeAsync(20_000); });
  expect(autosaves).toBe(1);
  await click(button(host.querySelector(".npe-app__header")!, __("Autosave.Retry")));
  expect(app.autosave.get()).toMatchObject({ saving: true, retrying: true, error: expect.stringContaining("auto-503") });
  expect(host.querySelector(".npe-notice--error")?.textContent).toContain(__("Autosave.Retrying"));
  await act(async () => { complete(Response.json({})); await vi.advanceTimersByTimeAsync(0); });
  expect(app.autosave.get()).toMatchObject({ saving: false, retrying: false, error: null });
  expect(host.querySelector(".npe-notice--error")).toBeNull();
  expect(app.autosave.current!.pending).toBe(false);
  expect(app.post.current().title).toBe("失败后不能丢失的标题");

  await act(async () => { expect(await update(app)).toBe(false); });
  await act(async () => { await vi.advanceTimersByTimeAsync(11_000); });
  expect(host.querySelector(".npe-c-snackbar")?.textContent).toContain("save-503");
  expect(app.post.isDirty()).toBe(true);
  await act(async () => { expect(await update(app)).toBe(true); });
  expect(host.querySelector(".npe-c-snackbar")?.textContent).not.toContain("save-503");
  expect(host.querySelectorAll(".npe-c-snackbar")).toHaveLength(1);
  expect(app.post.isDirty()).toBe(false);
  expect(app.post.current().title).toBe("失败后不能丢失的标题");

  await editTitle("正式保存已经包含的新标题");
  await act(async () => { await vi.advanceTimersByTimeAsync(10_000); });
  const earlierAutosave = app.autosave.current;
  expect(app.autosave.get().saving).toBe(true);
  await act(async () => { expect(await update(app)).toBe(true); });
  expect(app.autosave.current).not.toBe(earlierAutosave);
  await act(async () => {
    complete(Response.json({ detail: "旧备份请求稍后失败", traceId: "old-503" }, { status: 503 }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(app.autosave.get()).toMatchObject({ saving: false, retrying: false, error: null });
  expect(app.autosave.current!.pending).toBe(false);
  expect(app.post.isDirty()).toBe(false);
  expect(app.post.current().title).toBe("正式保存已经包含的新标题");
  expect(host.querySelector(".npe-notice--error")).toBeNull();
  await act(async () => { await vi.advanceTimersByTimeAsync(10_000); });
  expect(host.querySelector(".npe-c-snackbar")).toBeNull();
});

it("冲突备份延迟或失败不承诺成功，重试备份后读取版本失败仍保留弹窗与输入并可覆盖", async () => {
  const app = mounted.services;
  let saves = 0;
  let reads = 0;
  let autosaves = 0;
  let completeBackup!: (response: Response) => void;
  let completeRead!: (response: Response) => void;
  let saved: Record<string, unknown> | undefined;
  vi.mocked(fetch).mockImplementation(async (url, init) => {
    const path = new URL(String(url), "http://np.test").pathname;
    if (path.endsWith("/autosave")) {
      autosaves++;
      return new Promise<Response>((resolve) => { completeBackup = resolve; });
    }
    if (path === "/api/v1/content/post/7") {
      if (init?.method === "PUT") {
        if (++saves === 1) return Response.json({ detail: "此文章已有新版本" }, { status: 409 });
        saved = JSON.parse(String(init.body)) as Record<string, unknown>;
        return Response.json({ ...initial, ...saved, version: 9 });
      }
      if (++reads === 1) return new Promise<Response>((resolve) => { completeRead = resolve; });
      return Response.json({ ...initial, version: 8, title: "其他作者的标题" });
    }
    return Response.json({});
  });
  await editTitle("冲突时保留的输入");
  await act(async () => { expect(await update(app)).toBe(false); await vi.advanceTimersByTimeAsync(0); });
  const dialog = () => document.querySelector<HTMLElement>(".npe-conflict")!;
  expect(dialog()).not.toBeNull();
  expect(dialog().textContent).toContain(__("ConflictDialog.BackupSaving"));
  expect(dialog().querySelector("a")).toBeNull();
  expect(button(dialog(), __("ConflictDialog.Reload")).disabled).toBe(true);
  await act(async () => { await vi.advanceTimersByTimeAsync(11_000); });
  expect(autosaves).toBe(1);
  expect(dialog().textContent).not.toContain(__("ConflictDialog.BackupSaved"));
  await act(async () => {
    completeBackup(Response.json({ detail: "备份暂时不可用", traceId: "backup-503" }, { status: 503 }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(dialog().textContent).toContain(__("ConflictDialog.BackupFailed"));
  expect(dialog().textContent).toContain("backup-503");
  expect(dialog().querySelector("a")).toBeNull();
  expect(button(dialog(), __("ConflictDialog.Reload")).disabled).toBe(true);
  expect(app.post.current().title).toBe("冲突时保留的输入");
  expect(app.autosave.current!.pending).toBe(true);
  await click(button(dialog(), __("ConflictDialog.BackupRetry")));
  expect(dialog().textContent).toContain(__("ConflictDialog.BackupSaving"));
  expect(button(dialog(), __("ConflictDialog.Reload")).disabled).toBe(true);
  await act(async () => { completeBackup(Response.json({})); await vi.advanceTimersByTimeAsync(0); });
  expect(dialog().querySelector("a")?.getAttribute("href")).toBe("/admin/content/post/7/revisions?compare=mine");
  expect(button(dialog(), __("ConflictDialog.Reload")).disabled).toBe(false);

  await click(button(dialog(), __("ConflictDialog.Overwrite")));
  expect(button(dialog(), __("ConflictDialog.Overwrite")).disabled).toBe(true);
  await act(async () => {
    completeRead(Response.json({ detail: "最新版本暂时无法读取", traceId: "read-503" }, { status: 503 }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(dialog().textContent).toContain("read-503");
  expect(button(dialog(), __("ConflictDialog.Overwrite")).disabled).toBe(false);
  expect(app.post.get().conflict).toBe(true);
  expect(app.post.get().record.version).toBe(4);
  expect(app.post.current().title).toBe("冲突时保留的输入");
  expect(app.post.isDirty()).toBe(true);
  expect(saves).toBe(1);
  await click(button(dialog(), __("ConflictDialog.Overwrite")));
  expect(document.querySelector(".npe-conflict")).toBeNull();
  expect(saved).toMatchObject({ title: "冲突时保留的输入", version: 8 });
  expect(app.post.get().record.version).toBe(9);
  expect(app.post.isDirty()).toBe(false);
  expect(host.querySelector(".npe-c-snackbar")?.textContent).not.toContain("此文章已有新版本");
});

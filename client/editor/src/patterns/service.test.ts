import { expect, it, vi } from "vitest";
import type { MountContext } from "../context";
import { createPatternService, type NewPattern } from "./service";

const context: MountContext = {
  apiBase: "/api/v1",
  csrf: { header: "X-CSRF", token: "test" },
  user: { id: 1, name: "编辑", capabilities: [] },
  locale: "zh-CN",
  page: { url: "/edit", title: "编辑", pluginId: "netpress" },
};
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status });

it("本地样板先显示，远程结果补入刷新后的列表且只取一次", async () => {
  let finish!: (response: Response) => void;
  const directory = new Promise<Response>((resolve) => { finish = resolve; });
  const local = (canEdit: boolean) => json({ directoryAvailable: true, items: [
    { name: "theme/hero", source: "theme" }, { name: "user/8", source: "user", id: 8, canEdit },
  ] });
  const fetcher = vi.fn<typeof fetch>().mockResolvedValueOnce(local(true)).mockReturnValueOnce(directory).mockResolvedValueOnce(local(false));
  const service = createPatternService(context, { fetcher });

  expect((await service.list()).items.map((item) => item.name)).toEqual(["theme/hero", "user/8"]);
  service.refresh(8);
  expect((await service.list()).items.at(-1)?.canEdit).toBe(false);
  finish(json({ items: [
    { name: "core/directory-hero", source: "pattern-directory/core", viewportWidth: 800 },
    { name: "directory-featured", source: "pattern-directory/featured", id: 9, synced: true, canEdit: true },
  ] }));

  await vi.waitFor(() => expect(service.loaded()?.items.map((item) => item.name))
    .toEqual(["theme/hero", "core/directory-hero", "directory-featured", "user/8"]));
  expect(service.loaded()?.items[2]).toMatchObject({ source: "pattern-directory/featured", synced: false, canEdit: false });
  expect(service.loaded()?.items.at(-1)?.canEdit).toBe(false);
  expect(fetcher.mock.calls.filter(([url]) => url === "/api/v1/patterns/directory")).toHaveLength(1);
});

it("区域样板刷新预览和授权，迟到的列表不恢复旧编辑权限", async () => {
  const pattern = { name: "user/8", source: "user", id: 8, synced: true };
  const editable = { ...pattern, canEdit: true };
  let resolveOlderList!: (response: Response) => void;
  const olderResponse = new Promise<Response>((resolve) => { resolveOlderList = resolve; });
  const originalHtml = "<p>Field Notes</p>";
  const updatedHtml = "<p>Latest Field Notes</p>";
  const fetcher = vi.fn<typeof fetch>()
    .mockResolvedValueOnce(json({ items: [editable] }))
    .mockResolvedValueOnce(json({ html: originalHtml }))
    .mockReturnValueOnce(olderResponse)
    .mockResolvedValueOnce(json({ detail: "无法读取样板" }, 403))
    .mockResolvedValueOnce(json({ items: [{ ...pattern, canEdit: false }] }))
    .mockResolvedValueOnce(json({ html: updatedHtml }));
  const service = createPatternService(context, {
    contentType: "region",
    previewContext: { templateSlug: "header" },
    fetcher,
  });
  const tree = { v: 1 as const, blocks: [{ id: "title", type: "core/site-title" }] };

  expect((await service.list()).items[0]?.canEdit).toBe(true);
  expect(await service.preview(tree)).toBe(originalHtml);
  expect(await service.preview(tree)).toBe(originalHtml);
  const changes = vi.fn((id?: number) => ({ id, canEdit: service.loaded()?.items[0]?.canEdit }));
  service.subscribe(changes);

  service.refresh(pattern.id);
  const olderList = service.list();
  service.refresh(pattern.id);
  expect(service.loaded()).toBeNull();
  await expect(service.list()).rejects.toMatchObject({ status: 403 });
  expect(service.loaded()).toBeNull();
  expect((await service.list()).items[0]?.canEdit).toBe(false);

  resolveOlderList(json({ items: [editable] }));
  expect((await olderList).items[0]?.canEdit).toBe(false);
  expect(service.loaded()?.items[0]?.canEdit).toBe(false);
  expect(changes.mock.results.map(({ value }) => value)).toEqual([
    { id: pattern.id, canEdit: undefined },
    { id: pattern.id, canEdit: undefined },
    { id: undefined, canEdit: false },
  ]);
  expect(await service.preview(tree)).toBe(updatedHtml);
  expect(fetcher.mock.calls.map(([url]) => url)).toEqual([
    "/api/v1/patterns?type=region",
    "/api/v1/blocks/render",
    "/api/v1/patterns?type=region",
    "/api/v1/patterns?type=region",
    "/api/v1/patterns?type=region",
    "/api/v1/blocks/render",
  ]);
  for (const index of [1, 5]) {
    expect(JSON.parse(String(fetcher.mock.calls[index]![1]!.body))).toEqual({ tree, context: { templateSlug: "header" } });
  }
});

it("目录缩略图的动态占位与普通预览分别缓存", async () => {
  const fetcher = vi.fn<typeof fetch>()
    .mockResolvedValueOnce(json({ html: "" }))
    .mockResolvedValueOnce(json({ html: '<div class="np-site-logo"></div>' }));
  const service = createPatternService(context, { fetcher });
  const tree = { v: 1 as const, blocks: [{ id: "logo", type: "core/site-logo" }] };

  expect(await service.preview(tree)).toBe("");
  expect(await service.preview(tree, true)).toContain("np-site-logo");
  expect(await service.preview(tree, true)).toContain("np-site-logo");
  expect(await service.preview(tree)).toBe("");
  expect(fetcher).toHaveBeenCalledTimes(2);
  expect(JSON.parse(String(fetcher.mock.calls[1]![1]!.body))).toMatchObject({ tree, patternThumbnail: true });
});

it("添加样板解析已有分类和新名称，创建失败重试时复用已建术语", async () => {
  const fetcher = vi
    .fn<typeof fetch>()
    .mockResolvedValueOnce(
      json({ items: [{ name: "core/navigation-overlay", blockTypes: ["core/template-part/navigation-overlay"] }], categories: [{ name: "text", label: "文字", termId: 1 }] }),
    )
    .mockResolvedValueOnce(json({ id: 2, slug: "news", name: "新闻" }))
    .mockResolvedValueOnce(json({ detail: "暂时无法保存" }, 503))
    .mockResolvedValueOnce(json({ id: 8, title: "我的样板" }))
    .mockResolvedValueOnce(json({ items: [{ name: "user/8", source: "user", id: 8, canEdit: true }] }));
  const service = createPatternService(context, { fetcher });
  const pattern: NewPattern = {
    title: "我的样板",
    synced: true,
    blocks: [],
    categories: ["text", "文字", "新闻"],
  };
  await expect(service.create(pattern)).rejects.toThrow();
  const created = await service.create(pattern);
  expect(fetcher.mock.calls.map(([url]) => url)).toEqual([
    "/api/v1/patterns",
    "/api/v1/terms/pattern-category",
    "/api/v1/content/pattern",
    "/api/v1/content/pattern",
    "/api/v1/patterns",
  ]);
  expect(JSON.parse(String(fetcher.mock.calls[1]![1]!.body))).toEqual({ name: "新闻" });
  expect(JSON.parse(String(fetcher.mock.calls[3]![1]!.body)).terms).toEqual({
    "pattern-category": [1, 2],
  });
  expect(created.categories).toEqual(["text", "news"]);
  expect(created.canEdit).toBe(true);
  expect(service.loaded()!.items.find((item) => item.name === "core/navigation-overlay")?.blockTypes).toEqual(["core/template-part/navigation-overlay"]);
  expect(service.loaded()!.categories).toContainEqual({ name: "news", label: "新闻", termId: 2 });
  // 授权读取失败时创建已成功，返回对象但不显示原文入口，不自动再次创建。
  fetcher.mockResolvedValueOnce(json({ id: 9, title: "另一样板" })).mockRejectedValueOnce(new Error("离线"));
  const unverified = await service.create({ ...pattern, title: "另一样板", categories: [] });
  expect(unverified.id).toBe(9);
  expect(unverified.canEdit).not.toBe(true);
  expect(fetcher.mock.calls.filter(([url]) => url === "/api/v1/content/pattern")).toHaveLength(3);
});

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

it("区域保留样板类型筛选，并以站点上下文渲染区块", async () => {
  const html = "<p>Field Notes</p>";
  const fetcher = vi.fn<typeof fetch>()
    .mockResolvedValueOnce(json({ items: [] }))
    .mockResolvedValueOnce(json({ html }));
  const service = createPatternService(context, {
    contentType: "region",
    previewContext: { templateSlug: "header" },
    fetcher,
  });
  const tree = { v: 1 as const, blocks: [{ id: "title", type: "core/site-title" }] };

  await service.list();
  expect(await service.preview(tree)).toBe(html);
  expect(fetcher.mock.calls.map(([url]) => url)).toEqual(["/api/v1/patterns?type=region", "/api/v1/blocks/render"]);
  expect(JSON.parse(String(fetcher.mock.calls[1]![1]!.body))).toEqual({ tree, context: { templateSlug: "header" } });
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

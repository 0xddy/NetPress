import { expect, it, vi } from "vitest";
import type { MountContext } from "../context";
import { createPatternService, type NewPattern } from "./service";

it("添加样板解析已有分类和新名称，创建失败重试时复用已建术语", async () => {
  const context: MountContext = {
    apiBase: "/api/v1",
    csrf: { header: "X-CSRF", token: "test" },
    user: { id: 1, name: "编辑", capabilities: [] },
    locale: "zh-CN",
    page: { url: "/edit", title: "编辑", pluginId: "netpress" },
  };
  const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status });
  const fetcher = vi
    .fn<typeof fetch>()
    .mockResolvedValueOnce(
      json({ items: [{ name: "core/navigation-overlay", blockTypes: ["core/template-part/navigation-overlay"] }], categories: [{ name: "text", label: "文字", termId: 1 }] }),
    )
    .mockResolvedValueOnce(json({ id: 2, slug: "news", name: "新闻" }))
    .mockResolvedValueOnce(json({ detail: "暂时无法保存" }, 503))
    .mockResolvedValueOnce(json({ id: 8, title: "我的样板" }));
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
  ]);
  expect(JSON.parse(String(fetcher.mock.calls[1]![1]!.body))).toEqual({ name: "新闻" });
  expect(JSON.parse(String(fetcher.mock.calls[3]![1]!.body)).terms).toEqual({
    "pattern-category": [1, 2],
  });
  expect(created.categories).toEqual(["text", "news"]);
  expect(service.loaded()!.items.find((item) => item.name === "core/navigation-overlay")?.blockTypes).toEqual(["core/template-part/navigation-overlay"]);
  expect(service.loaded()!.categories).toContainEqual({ name: "news", label: "新闻", termId: 2 });
});

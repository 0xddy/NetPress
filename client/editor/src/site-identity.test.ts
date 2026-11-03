import { expect, it, vi } from "vitest";
import { SiteIdentityStore } from "./site-identity";
import type { MountContext } from "./context";

it("部分保存保留未选字段与在途输入，冲突保留草稿，普通作者只能读取", async () => {
  const context: MountContext = {
    apiBase: "/api/v1", csrf: { header: "X-CSRF", token: "test" },
    user: { id: 1, name: "管理员", capabilities: ["site:settings"] }, locale: "zh-CN",
    page: { url: "/edit", title: "编辑", pluginId: "netpress" },
  };
  const json = (name: string) => Response.json({ name, description: "原副标题", url: "https://np.test" });
  let respond!: (response: Response) => void;
  const fetcher = vi.fn<typeof fetch>()
    .mockResolvedValueOnce(json("原标题"))
    .mockImplementationOnce(() => new Promise((resolve) => { respond = resolve; }))
    .mockResolvedValueOnce(new Response(null, { status: 409 }))
    .mockResolvedValueOnce(json("已保存标题"));
  vi.stubGlobal("fetch", fetcher);
  try {
    const store = new SiteIdentityStore(context);
    await Promise.all([store.load(), store.load()]);
    expect(fetcher).toHaveBeenCalledTimes(1);
    store.edit("name", "已保存标题");
    store.edit("description", "未选副标题");
    const saving = store.save(["name"]);
    store.edit("name", "保存中继续输入");
    expect(JSON.parse(String(fetcher.mock.calls[1]![1]!.body))).toEqual({ name: "已保存标题", previousName: "原标题" });
    respond(json("已保存标题"));
    await saving;
    expect(store.get()).toMatchObject({ name: "保存中继续输入", description: "未选副标题" });
    await expect(store.save(["description"])).rejects.toThrow();
    expect(store.pending).toEqual(["name", "description"]);
    store.edit("name", "已保存标题");
    expect(store.pending).toEqual(["description"]);
    const viewer = new SiteIdentityStore({ ...context, user: { ...context.user, capabilities: [] } });
    await viewer.load();
    viewer.edit("name", "越权修改");
    await viewer.save(["name"]);
    expect(viewer.get().name).toBe("已保存标题");
    expect(fetcher).toHaveBeenCalledTimes(4);
  } finally { vi.unstubAllGlobals(); }
});

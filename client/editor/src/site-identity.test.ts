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
    const anotherSave = store.save(["description"]);
    const conflict = expect(anotherSave).rejects.toThrow();
    expect(fetcher).toHaveBeenCalledTimes(2);
    expect(JSON.parse(String(fetcher.mock.calls[1]![1]!.body))).toEqual({ name: "已保存标题", previousName: "原标题" });
    respond(json("已保存标题"));
    await saving;
    expect(store.get()).toMatchObject({ name: "保存中继续输入", description: "未选副标题" });
    await conflict;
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

it("Logo与图标独立保存、保留在途编辑与未选版本，兼容旧响应并拒绝越权", async () => {
  const context: MountContext = {
    apiBase: "/api/v1", csrf: { header: "X-CSRF", token: "test" },
    user: { id: 1, name: "管理员", capabilities: ["site:settings"] }, locale: "zh-CN",
    page: { url: "/edit", title: "编辑", pluginId: "netpress" },
  };
  const row = { name: "站点", description: null, url: "https://np.test" };
  let respond!: (response: Response) => void;
  const fetcher = vi.fn<typeof fetch>()
    .mockResolvedValueOnce(Response.json(row))
    .mockImplementationOnce(() => new Promise((resolve) => { respond = resolve; }))
    .mockResolvedValueOnce(new Response(null, { status: 409 }))
    .mockResolvedValueOnce(Response.json({ ...row, logoId: 21, iconId: 10 }))
    .mockResolvedValueOnce(Response.json({ ...row, logoId: 21, iconId: 0 }))
    .mockResolvedValueOnce(Response.json({ ...row, logoId: 21, iconId: 0 }));
  vi.stubGlobal("fetch", fetcher);
  try {
    const store = new SiteIdentityStore(context);
    await store.load();
    expect(store.get()).toMatchObject({ logoId: 0, iconId: 0 });
    store.edit("logoId", 20); store.edit("iconId", 10);
    const saving = store.save(["logoId"]);
    store.edit("logoId", 21);
    expect(JSON.parse(String(fetcher.mock.calls[1]![1]!.body))).toEqual({ logoId: 20, previousLogoId: 0 });
    respond(Response.json({ ...row, logoId: 20, iconId: 99 }));
    await saving;
    expect(store.get()).toMatchObject({ logoId: 21, iconId: 10 });
    await expect(store.save(["iconId"])).rejects.toThrow();
    expect(store.pending).toEqual(["logoId", "iconId"]);
    await store.save(["logoId", "iconId"]);
    expect(JSON.parse(String(fetcher.mock.calls[3]![1]!.body))).toEqual({ logoId: 21, previousLogoId: 20, iconId: 10, previousIconId: 0 });
    expect(store.pending).toEqual([]);
    store.edit("iconId", 0);
    await store.save(["iconId"]);
    expect(JSON.parse(String(fetcher.mock.calls[4]![1]!.body))).toEqual({ iconId: 0, previousIconId: 10 });
    const viewer = new SiteIdentityStore({ ...context, user: { ...context.user, capabilities: [] } });
    await viewer.load(); viewer.edit("logoId", 40); viewer.edit("iconId", 40);
    await viewer.save(["logoId", "iconId"]);
    expect(viewer.get()).toMatchObject({ logoId: 21, iconId: 0 });
    expect(fetcher).toHaveBeenCalledTimes(6);
  } finally { vi.unstubAllGlobals(); }
});

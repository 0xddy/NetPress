import { __, sprintf, type BlockTree } from "@netpress/editor-sdk";
import { act } from "preact/test-utils";
import { expect, it, vi } from "vitest";
import { registerWorkspaceChange, siteWorkspace } from "../../../site-workspace";
import type { MountContext } from "../context";
import { CORE_BLOCKS } from "../schema/definitions";
import type { EditorPageData, RegionInfo } from "./data";
import { mountApp } from "./mount";
import { createRegionStore, loadRegion, readRegionEntityVersion } from "./region";

const context: MountContext = {
  apiBase: "/api/v1",
  csrf: { header: "X-Csrf", token: "token" },
  user: { id: 1, name: "作者", capabilities: [] },
  locale: "zh-CN",
  page: { url: "/admin/themes/current/design/templates/edit", title: "模板", pluginId: "netpress" },
};
const empty: BlockTree = { v: 1, blocks: [] };
const draft: BlockTree = {
  v: 1,
  blocks: [{ id: "a", type: "core/paragraph", attrs: { text: "草稿" } }],
};
const template: RegionInfo = {
  theme: "aurora",
  themeName: "Aurora",
  name: "template",
  label: "模板",
  apiPath: "/admin/template-workbench?path=templates%2Fcustom.html",
  saved: false,
  defaultBody: empty,
  versioned: true,
};

it("站点模板单独直接保存，其他实体有草稿时先复核", async () => {
  const region = { ...template, newTemplate: true };
  const data: EditorPageData = {
    region,
    siteEditor: true,
    type: { name: "region", label: "模板", icon: "posts", supports: ["body"] },
    contentId: null,
    can: { publish: true, delete: false, editOthers: true, unfilteredHtml: true },
    taxonomies: [],
    templates: [],
    authors: [],
    site: {
      name: "测试站",
      url: "https://np.test",
      dateFormat: "yyyy-MM-dd",
      timeFormat: "HH:mm",
      timeZone: "Asia/Shanghai",
      weekStart: 1,
    },
    urls: {
      list: "/admin/themes/current/design/templates",
      new: "",
      edit: context.page.url,
      classic: null,
      revisions: null,
      patterns: null,
    },
    newerAutosave: null,
    metaBoxes: null,
  };
  const requests: unknown[] = [];
  vi.stubGlobal("matchMedia", (query: string) => ({
    matches: query.includes("prefers-reduced-motion"),
    addEventListener() {},
    removeEventListener() {},
  }));
  vi.stubGlobal(
    "fetch",
    vi.fn<typeof fetch>(async (url, init) => {
      if (url !== `${context.apiBase}${region.apiPath}`) return Response.json({});
      if (init?.method !== "PUT")
        return Response.json({ body: empty, entityVersion: null, version: 0, updatedAt: null });
      const request = JSON.parse(String(init.body)) as { body: BlockTree };
      requests.push(request);
      return Response.json({
        body: request.body,
        entityVersion: { id: 12, version: 1 },
        version: 1,
        updatedAt: null,
      });
    }),
  );
  const host = document.createElement("div");
  document.body.append(host);
  const previousUrl = location.href;
  history.replaceState(null, "", "/admin/site-editor/templates/edit");
  const review = vi.fn();
  siteWorkspace().events.addEventListener("review", review);
  let removeOther: (() => void) | undefined;
  let unmount: (() => void) | undefined;
  try {
    await act(async () => {
      unmount = mountApp(host, context, data, async () => ({ items: CORE_BLOCKS }));
    });
    const save = () => host.querySelector<HTMLButtonElement>(".npe-header__publish");
    await vi.waitFor(() => expect(save()).not.toBeNull());
    expect(save()?.getAttribute("aria-disabled")).toBeNull();
    await act(() => {
      removeOther = registerWorkspaceChange({
        key: "footer",
        label: "模板部件",
        title: () => "页脚",
        dirty: () => true,
        save: async () => true,
      });
    });
    expect(save()?.getAttribute("aria-haspopup")).toBe("dialog");
    await act(() => save()?.click());
    expect(review).toHaveBeenCalledOnce();
    expect(requests).toEqual([]);
    await act(() => removeOther?.());
    expect(save()?.hasAttribute("aria-haspopup")).toBe(false);
    await act(async () => save()?.click());
    expect(requests).toEqual([
      {
        body: { v: 1, blocks: [{ id: expect.any(String), type: "core/paragraph" }] },
        entityVersion: null,
      },
    ]);
    await vi.waitFor(() =>
      expect(host.querySelector(".npe-c-snackbar__dismiss")?.textContent).toBe(
        sprintf(__("Notices.ItemUpdated"), data.type.label),
      ),
    );
    expect(save()?.getAttribute("aria-disabled")).toBe("true");
    expect(review).toHaveBeenCalledOnce();
  } finally {
    removeOther?.();
    act(() => unmount?.());
    siteWorkspace().events.removeEventListener("review", review);
    history.replaceState(null, "", previousUrl);
    host.remove();
    vi.unstubAllGlobals();
  }
});

it("新模板可以保存空白画布，后续保存使用服务端版本并保留冲突草稿", async () => {
  const region = { ...template, newTemplate: true };
  const entityVersion = { id: 12, version: 1 };
  const updatedAt = "2026-11-08T03:00:00Z";
  const fetcher = vi
    .fn<typeof fetch>()
    .mockResolvedValueOnce(
      Response.json({ body: empty, entityVersion: null, version: 0, updatedAt: null }),
    )
    .mockResolvedValueOnce(Response.json({ body: empty, entityVersion, version: 1, updatedAt }))
    .mockResolvedValueOnce(new Response(null, { status: 409 }));
  const initial = await loadRegion(context, region, fetcher);
  let body = empty;
  const store = createRegionStore({ context, region, initial, getBody: () => body, fetcher });

  expect(fetcher).toHaveBeenNthCalledWith(
    1,
    `${context.apiBase}${region.apiPath}`,
    expect.objectContaining({ method: "GET" }),
  );
  expect(store.isDirty()).toBe(true);
  expect(await store.save("save")).toMatchObject({ ok: true });
  expect(JSON.parse(String(fetcher.mock.calls[1]?.[1]?.body))).toEqual({
    body: empty,
    entityVersion: null,
  });
  expect(store.get().record).toMatchObject({ body: empty, version: 1, updatedAt });
  expect(readRegionEntityVersion(store.current())).toEqual(entityVersion);
  expect(store.isDirty()).toBe(false);

  body = draft;
  store.markBodyChanged();
  expect(await store.save("save")).toMatchObject({ ok: false });
  expect(JSON.parse(String(fetcher.mock.calls[2]?.[1]?.body))).toEqual({
    body: draft,
    entityVersion,
  });
  expect(store.get()).toMatchObject({ bodyDirty: true, conflict: true, saving: null });
  expect(readRegionEntityVersion(store.get().record)).toEqual(entityVersion);
  store.clearConflict();
  expect(store.get()).toMatchObject({ bodyDirty: true, conflict: false });
});

it("使用已加载的组件版本保存组件，旧区域仍只发送区块树", async () => {
  const region = { ...template, apiPath: "/admin/template-workbench/parts/header" };
  const legacy = { ...region, apiPath: "/admin/themes/aurora/regions/header", versioned: false };
  const entityVersion = { id: 27, version: 3 };
  const next = { id: 27, version: 4 };
  const fetcher = vi
    .fn<typeof fetch>()
    .mockResolvedValueOnce(
      Response.json({ body: empty, entityVersion, version: 3, updatedAt: null }),
    )
    .mockResolvedValueOnce(
      Response.json({ body: draft, entityVersion: next, version: 4, updatedAt: null }),
    )
    .mockResolvedValueOnce(Response.json({ body: draft, version: 1 }));

  const initial = await loadRegion(context, region, fetcher);
  const store = createRegionStore({ context, region, initial, getBody: () => draft, fetcher });
  expect(await store.save("save")).toMatchObject({ ok: true });
  expect(JSON.parse(String(fetcher.mock.calls[1]?.[1]?.body))).toEqual({
    body: draft,
    entityVersion,
  });
  expect(readRegionEntityVersion(store.current())).toEqual(next);

  const legacyInitial = await loadRegion(context, legacy, fetcher);
  const legacyStore = createRegionStore({
    context,
    region: legacy,
    initial: legacyInitial,
    getBody: () => draft,
    fetcher,
  });
  expect(fetcher).toHaveBeenCalledTimes(2);
  expect(await legacyStore.save("save")).toMatchObject({ ok: true });
  expect(JSON.parse(String(fetcher.mock.calls[2]?.[1]?.body))).toEqual({ body: draft });
});

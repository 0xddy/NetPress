import { expect, it, vi } from "vitest";
import { pendingWorkspaceChanges, registerWorkspaceSource } from "../../../site-workspace";
import { QueryFieldDrafts, type QueryFieldTarget } from "../bindings/query-field-drafts";
import type { MountContext } from "../context";
import { RelatedDiscussions } from "../related-discussions";
import { WorkspaceQueryFields } from "./workspace-query-fields";

it("站点审阅按文章合并查询字段和讨论，保留未选文章、冲突草稿和保存期间的撤销", async () => {
  const context: MountContext = {
    apiBase: "/api/workspace",
    csrf: { header: "X-Csrf", token: "token" },
    user: { id: 1, name: "作者", capabilities: [] },
    locale: "zh-CN",
    page: { url: "/admin/site-editor/templates/edit", title: "编辑模板", pluginId: "netpress" },
  };
  const drafts = new QueryFieldDrafts();
  const discussions = new RelatedDiscussions(context);
  const workspace = new WorkspaceQueryFields(context, drafts, discussions);
  const first = { id: 21, type: "post", version: 3, title: "文章甲", commentsOpen: false, editable: true };
  const second = { ...first, id: 22, title: "文章乙" };
  const field = (owner: typeof first, name: string, value: string): QueryFieldTarget => ({
    ...owner,
    name,
    value,
    label: name,
    typeLabel: "文章",
    multiline: false,
    richText: false,
  });
  const subtitle = drafts.seed(field(first, "subtitle", "原标题"));
  const kicker = drafts.seed(field(first, "kicker", "原引题"));
  const unchecked = drafts.seed(field(second, "subtitle", "乙原标题"));
  drafts.write(subtitle, "原标题", "新副标题");
  drafts.write(kicker, "原引题", null);
  drafts.write(unchecked, "乙原标题", "乙副标题");
  const firstDiscussion = RelatedDiscussions.key(first);
  const secondDiscussion = RelatedDiscussions.key(second);
  discussions.seed(first);
  discussions.seed(second);
  discussions.write(firstDiscussion, false, true);
  discussions.write(secondDiscussion, false, true);

  const url = `${context.apiBase}/content/post/${first.id}`;
  const remote = {
    ...first,
    status: "published",
    version: 4,
    format: "aside",
    fields: { subtitle: "服务端副标题", kicker: "原引题", category: "服务端分类" },
  };
  const latest = { ...remote, version: 5, fields: { ...remote.fields, category: "最新分类" } };
  const fields = { subtitle: "新副标题", category: "最新分类" };
  let finishPut!: (response: Response) => void;
  const put = new Promise<Response>((resolve) => { finishPut = resolve; });
  const fetch = vi.fn<typeof globalThis.fetch>()
    .mockResolvedValueOnce(Response.json(remote))
    .mockResolvedValueOnce(Response.json(latest))
    .mockReturnValueOnce(put);
  vi.stubGlobal("fetch", fetch);
  const unregister = registerWorkspaceSource(() => workspace.changes());

  try {
    const rows = pendingWorkspaceChanges();
    expect(rows.map((row) => row.title())).toEqual([first.title, second.title]);
    const selected = rows[0]!;
    expect(selected.conflictResolution?.available()).toBe(false);
    await expect(selected.save()).rejects.toMatchObject({ status: 409 });
    expect(fetch.mock.calls.map(([input, init]) => [input, init?.method])).toEqual([[url, "GET"]]);
    expect(selected.conflictResolution?.available()).toBe(true);
    expect(drafts.pending.map(({ key }) => key)).toEqual([subtitle, kicker, unchecked]);
    expect(discussions.pending.map(({ key }) => key)).toEqual([firstDiscussion, secondDiscussion]);

    const saving = selected.conflictResolution!.overwrite();
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledTimes(3));
    expect(fetch.mock.calls.map(([input, init]) => [input, init?.method])).toEqual([
      [url, "GET"], [url, "GET"], [url, "PUT"],
    ]);
    const request = fetch.mock.calls[2]![1]!;
    expect(new Headers(request.headers).get("If-Match")).toBe('W/"5"');
    expect(JSON.parse(String(request.body))).toEqual({ version: 5, format: "aside", fields, commentsOpen: true });

    drafts.write(kicker, null, "原引题");
    discussions.write(firstDiscussion, true, false);
    finishPut(Response.json({ ...latest, version: 6, fields, commentsOpen: true }));
    await expect(saving).resolves.toBe(true);

    expect(drafts.pending).toMatchObject([
      { key: kicker, target: { version: 6, value: null }, value: "原引题" },
      { key: unchecked, target: { version: 3, value: "乙原标题" }, value: "乙副标题" },
    ]);
    expect(discussions.pending).toMatchObject([
      { key: firstDiscussion, owner: { version: 6, commentsOpen: true }, commentsOpen: false },
      { key: secondDiscussion, owner: { version: 3 }, commentsOpen: true },
    ]);
    expect(pendingWorkspaceChanges().map((row) => row.title())).toEqual([first.title, second.title]);
    expect(selected.conflictResolution?.available()).toBe(false);
  } finally {
    unregister();
    discussions.dispose();
    vi.unstubAllGlobals();
  }
});

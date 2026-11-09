import { __ } from "@netpress/editor-sdk";
import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, expect, it, vi } from "vitest";
import type { MountContext } from "../../context";
import type { EditorPageData } from "../data";
import { createPostStore, emptyPost } from "../post";
import type { AppServices } from "../services";
import { createUiStore } from "../ui";
import { CustomFields } from "./CustomFields";

let app: Pick<AppServices, "context" | "data" | "post" | "ui">;
vi.mock("../services", async (original) => ({
  ...await original<typeof import("../services")>(),
  useApp: () => app,
}));

const host = document.createElement("div");

afterEach(() => {
  act(() => render(null, host));
  host.remove();
  vi.unstubAllGlobals();
});

it("保留名称建议加载期间的输入，往返新建后仍可复用已保存的名称", async () => {
  const context: MountContext = {
    apiBase: "/api/v1",
    csrf: { header: "X-Csrf", token: "token" },
    user: { id: 1, name: "作者", capabilities: [] },
    locale: "zh-CN",
    page: { url: "/admin/content/posts/7", title: "编辑", pluginId: "netpress" },
  };
  const data: EditorPageData = {
    type: { name: "posts", label: "文章", icon: "posts", supports: ["customFields"] },
    contentId: 7,
    can: { publish: true, delete: true, editOthers: false, unfilteredHtml: false },
    taxonomies: [], templates: [], authors: [],
    site: { name: "测试站", url: "http://np.test", dateFormat: "Y-m-d", timeFormat: "H:i", timeZone: "UTC", weekStart: 1 },
    urls: { list: "/posts", new: "/posts/new", edit: "/posts/{id}", classic: null, revisions: null, patterns: null },
    newerAutosave: null,
    metaBoxes: null,
  };
  const initial = { ...emptyPost("posts"), id: 7, version: 2, fields: { rating: 1 } };
  let reply!: (response: Response) => void;
  const keysFetch = vi.fn<typeof fetch>(() => new Promise((resolve) => { reply = resolve; }));
  const saveFetch = vi.fn<typeof fetch>(async (_url, options) => {
    const { customFields } = JSON.parse(options?.body as string);
    return Response.json({ ...initial, version: 3, customFields });
  });
  vi.stubGlobal("fetch", keysFetch);
  app = {
    context, data,
    post: createPostStore({ context, data, initial, fetcher: saveFetch, getBody: () => ({ v: 1, blocks: [] }) }),
    ui: createUiStore({ customFieldsEnabled: true }),
  };
  document.body.append(host);
  act(() => render(<CustomFields />, host));
  expect(keysFetch).toHaveBeenCalledExactlyOnceWith("/api/v1/content/posts/custom-field-keys?id=7", expect.objectContaining({ credentials: "same-origin" }));

  const input = host.querySelector<HTMLInputElement>(".npe-custom-fields__new input")!;
  const value = host.querySelector<HTMLTextAreaElement>(".npe-custom-fields__new textarea")!;
  const toggle = () => host.querySelector<HTMLButtonElement>(".npe-custom-fields__name-toggle")!;
  const select = () => host.querySelector<HTMLSelectElement>(".npe-custom-fields__new select")!;
  const edit = (element: HTMLInputElement | HTMLTextAreaElement, text: string) => {
    element.value = text;
    element.dispatchEvent(new Event("input", { bubbles: true }));
  };
  act(() => {
    edit(value, "正文之外的值😀");
    input.focus();
    edit(input, "  own-key\u0085");
  });
  await act(async () => reply(Response.json(["z", "a", "a", "_private", "rating"])));
  await vi.waitFor(() => expect(toggle()).not.toBeNull());
  expect(document.activeElement).toBe(input);
  expect(input.value).toBe("  own-key\u0085");

  act(() => toggle().click());
  expect(document.activeElement).toBe(select());
  expect([...select().options].map((option) => option.value)).toEqual(["", "a", "z"]);
  act(() => {
    select().value = "z";
    select().dispatchEvent(new Event("change", { bubbles: true }));
  });
  act(() => toggle().click());
  expect(document.activeElement).toBe(host.querySelector(".npe-custom-fields__new input"));
  expect((document.activeElement as HTMLInputElement).value).toBe("  own-key\u0085");
  act(() => toggle().click());
  expect(select().value).toBe("z");
  expect(value.value).toBe("正文之外的值😀");

  act(() => toggle().click());
  await act(async () => [...host.querySelectorAll("button")].find((button) => button.textContent === __("CustomFields.Add"))!.click());
  await vi.waitFor(() => expect(app.post.get().record.customFields).toEqual({ "own-key": ["正文之外的值😀"] }));
  act(() => {
    select().value = "own-key";
    select().dispatchEvent(new Event("change", { bubbles: true }));
    edit(value, "同名的第二个值");
  });
  await act(async () => [...host.querySelectorAll("button")].find((button) => button.textContent === __("CustomFields.Add"))!.click());
  await vi.waitFor(() => expect(app.post.get().record.customFields).toEqual({ "own-key": ["正文之外的值😀", "同名的第二个值"] }));
  act(() => edit(host.querySelector<HTMLInputElement>("tbody input")!, "unsaved-rename"));
  expect([...select().options].map((option) => option.value)).toEqual(["", "a", "own-key", "z"]);
});

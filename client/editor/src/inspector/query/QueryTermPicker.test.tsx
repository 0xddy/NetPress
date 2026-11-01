import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, expect, it, vi } from "vitest";
import type { MountContext } from "../../context";
import { QueryTermPicker, type QueryTermSelection } from "./QueryTermPicker";

const context: MountContext = {
  apiBase: "/api/v1/",
  csrf: { header: "X-Csrf", token: "test" },
  user: { id: 1, name: "作者", capabilities: [] },
  locale: "zh-CN",
  page: { url: "/admin", title: "编辑", pluginId: "netpress" },
};

interface Term {
  id: number;
  name: string;
  slug: string;
  parentId: number | null;
}

interface Request {
  url: URL;
  init: RequestInit | undefined;
  reply: (body: unknown, status?: number) => void;
}

let host: HTMLDivElement | undefined;

afterEach(() => {
  if (host) {
    act(() => render(null, host!));
    host.remove();
    host = undefined;
  }
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

async function tick(milliseconds = 0) {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(milliseconds);
  });
}

it("一个站点搜索并多选术语，保留旧筛选，处理键盘、取消、分类法竞态与失败恢复", async () => {
  vi.useFakeTimers();
  const terms: Term[] = [
    { id: 1, name: "新闻", slug: "news", parentId: null },
    { id: 2, name: "技术", slug: "tech", parentId: null },
    { id: 3, name: "技术周刊", slug: "weekly", parentId: 2 },
    { id: 4, name: "旧标签", slug: "old", parentId: null },
  ];
  const calls: Request[] = [];
  let holdNames = false;
  const fetcher = vi.fn(
    (url: string, init?: RequestInit) =>
      new Promise<Response>((resolve) => {
        const request: Request = {
          url: new URL(url, "http://localhost"),
          init,
          reply: (body, status = 200) =>
            resolve({
              ok: status < 400,
              status,
              json: async () => body,
            } as Response),
        };
        calls.push(request);
        const search = request.url.searchParams.get("search");
        if (search?.startsWith("延迟")) return;
        if (search === "失败") {
          request.reply({ title: "暂时失败" }, 503);
          return;
        }
        const termId = Number(request.url.pathname.split("/").at(-1));
        if (termId) {
          if (holdNames) return;
          const term = terms.find((item) => item.id === termId);
          request.reply(term ?? {}, term ? 200 : 404);
          return;
        }
        const slugs = request.url.searchParams.get("slug")?.split(",");
        if (slugs && holdNames) return;
        const found = terms.filter((term) =>
          slugs ? slugs.includes(term.slug) : term.name.includes(search ?? ""),
        );
        // 重复的接口候选也只能显示一次。
        request.reply({ items: [...found, ...found.slice(0, 1)] });
      }),
  );
  vi.stubGlobal("fetch", fetcher);
  host = document.createElement("div");
  document.body.append(host);
  let taxonomy = "category";
  let mountContext: MountContext | undefined = context;
  let value: QueryTermSelection = { ids: [1, 99, 1], slugs: ["old", "missing", "old", "news"] };
  const changes: QueryTermSelection[] = [];
  const draw = () =>
    render(
      <QueryTermPicker
        id="query-terms"
        context={mountContext}
        taxonomy={taxonomy}
        label="分类目录"
        value={{ ids: [...value.ids], slugs: [...value.slugs] }}
        onChange={(next) => {
          changes.push(next);
          value = next;
          draw();
        }}
      />,
      host!,
    );
  act(draw);
  await tick();
  const input = host.querySelector<HTMLInputElement>("[role=combobox]")!;
  const tokens = () =>
    [...host!.querySelectorAll('.npe-query-terms__name > [aria-hidden="true"]')].map(
      (item) => item.textContent,
    );
  const options = () => [...host!.querySelectorAll<HTMLElement>("[role=option]")];
  const optionNames = () => options().map((item) => item.textContent);
  const type = (text: string) =>
    act(() => {
      input.value = text;
      input.dispatchEvent(new Event("input", { bubbles: true }));
    });
  const key = (key: string, isComposing = false) => {
    const event = new KeyboardEvent("keydown", {
      key,
      isComposing,
      bubbles: true,
      cancelable: true,
    });
    act(() => {
      input.dispatchEvent(event);
    });
    return event;
  };
  const searchCalls = () => calls.filter((call) => call.url.searchParams.has("search"));
  const latestSearch = () => searchCalls().at(-1)!;
  const activeName = () =>
    document.getElementById(input.getAttribute("aria-activedescendant")!)?.textContent;
  const remove = (name: string) => {
    const button = [...host!.querySelectorAll<HTMLButtonElement>("button")].find(
      (item) =>
        document
          .getElementById(item.getAttribute("aria-describedby")!)
          ?.querySelector('[aria-hidden="true"]')?.textContent === name,
    )!;
    expect(button.getAttribute("aria-label")).toBe("移除项目");
    act(() => button.click());
  };

  expect(host.querySelector("label")?.htmlFor).toBe(input.id);
  expect(tokens()).toEqual(["新闻", "#99", "旧标签", "missing"]);
  expect(host.querySelector(".npe-query-terms__name .npe-sb-visually-hidden")?.textContent).toBe(
    "新闻（1，共4）",
  );
  expect(changes).toEqual([]);
  expect(calls.filter((call) => call.url.pathname.endsWith("/1"))).toHaveLength(1);
  expect(
    calls.find((call) => call.url.searchParams.has("slug"))?.url.searchParams.get("slug"),
  ).toBe("old,missing,news");
  const initialRequests = calls.length;
  for (let index = 0; index < 3; index++) {
    act(draw);
    await tick();
  }
  expect(calls).toHaveLength(initialRequests);

  act(() => input.focus());
  await tick(299);
  expect(searchCalls()).toHaveLength(0);
  await tick(1);
  expect(latestSearch().url.pathname).toBe("/api/v1/terms/category");
  expect(latestSearch().url.search).toBe("?search=&pageSize=20");
  expect(latestSearch().init?.credentials).toBe("same-origin");
  expect(latestSearch().init?.headers).toMatchObject({ "X-Csrf": "test" });
  expect(latestSearch().init?.signal).toBeInstanceOf(AbortSignal);
  expect(optionNames()).toEqual(["技术", "技术周刊"]);
  expect(
    host.querySelector(".npe-query-terms__box")?.contains(host.querySelector("[role=listbox]")),
  ).toBe(true);
  expect(input.getAttribute("aria-expanded")).toBe("true");

  type("技");
  await tick(150);
  type("技术");
  await tick(299);
  expect(searchCalls()).toHaveLength(1);
  await tick(1);
  expect(latestSearch().url.searchParams.get("search")).toBe("技术");
  expect(options()[0]?.querySelector("strong")?.textContent).toBe("技术");
  key("ArrowDown");
  expect(activeName()).toBe("技术");
  key("ArrowDown");
  expect(activeName()).toBe("技术周刊");
  key("ArrowUp");
  expect(activeName()).toBe("技术");
  expect(host.querySelector('[aria-selected="true"]')?.textContent).toBe("技术");
  expect(key("Enter", true).defaultPrevented).toBe(false);
  act(() => {
    input.dispatchEvent(new CompositionEvent("compositionstart", { bubbles: true }));
  });
  expect(key("Enter").defaultPrevented).toBe(false);
  act(() => {
    input.dispatchEvent(new CompositionEvent("compositionend", { bubbles: true }));
  });
  expect(changes).toEqual([]);
  key("Enter");
  expect(value).toEqual({ ids: [1, 99, 4, 2], slugs: ["missing"] });
  expect(changes).toHaveLength(1);
  expect(input.value).toBe("");
  expect(document.activeElement).toBe(input);
  await tick(300);
  expect(optionNames()).toEqual(["技术周刊"]);
  act(() => options()[0]!.click());
  expect(value).toEqual({ ids: [1, 99, 4, 2, 3], slugs: ["missing"] });
  expect(tokens()).toEqual(["新闻", "#99", "旧标签", "技术", "技术周刊", "missing"]);
  expect(options()).toHaveLength(0);
  expect(host.textContent).toContain("未找到项目");
  key("Backspace");
  expect(value.slugs).toEqual([]);
  remove("#99");
  expect(value.ids).toEqual([1, 4, 2, 3]);
  remove("技术");
  await tick(300);
  expect(optionNames()).toContain("技术");

  type("无此术语");
  await tick(300);
  const beforeMissing = changes.length;
  key("Enter");
  expect(changes).toHaveLength(beforeMissing);
  expect(host.textContent).toContain("未找到项目");

  // 接口忽略 abort 并迟到，也不能覆盖后来的搜索结果。
  type("延迟旧搜索");
  await tick(300);
  const staleSearch = latestSearch();
  type("延迟旧搜索");
  expect(staleSearch.init?.signal?.aborted).toBe(false);
  type("技术");
  expect(staleSearch.init?.signal?.aborted).toBe(true);
  await tick(300);
  await act(async () => staleSearch.reply({ items: [{ ...terms[0], id: 80, name: "过期候选" }] }));
  expect(optionNames()).toEqual(["技术"]);

  type("延迟取消");
  await tick(300);
  const cancelled = latestSearch();
  key("Escape");
  expect(cancelled.init?.signal?.aborted).toBe(true);
  expect(input.getAttribute("aria-expanded")).toBe("false");
  expect(input.hasAttribute("aria-activedescendant")).toBe(false);
  await act(async () => cancelled.reply({ items: [{ ...terms[0], name: "取消结果" }] }));
  expect(host.querySelector("[role=listbox]")).toBeNull();

  type("失败");
  await tick(300);
  expect(host.textContent).toContain("无法加载项目。");
  expect(tokens()).toEqual(["新闻", "旧标签", "技术周刊"]);
  type("技术");
  await tick(300);
  expect(optionNames()).toEqual(["技术"]);
  expect(host.textContent).not.toContain("无法加载项目。");
  act(() => input.blur());
  expect(input.getAttribute("aria-expanded")).toBe("false");

  // 同一挂载实例切换分类法，旧名称与搜索请求同时迟到。
  holdNames = true;
  value = { ids: [77], slugs: ["delayed-slug"] };
  act(draw);
  await tick();
  const oldNames = calls.filter(
    (call) =>
      call.url.pathname.endsWith("/77") || call.url.searchParams.get("slug") === "delayed-slug",
  );
  type("延迟分类法");
  await tick(300);
  const oldTaxonomySearch = latestSearch();
  taxonomy = "tag";
  value = { ids: [], slugs: [] };
  const beforeSwitch = changes.length;
  act(draw);
  await tick();
  expect(host.querySelector("input")).toBe(input);
  expect(tokens()).toEqual([]);
  expect(input.value).toBe("");
  expect(oldTaxonomySearch.init?.signal?.aborted).toBe(true);
  expect(oldNames).toHaveLength(2);
  expect(oldNames.every((call) => call.init?.signal?.aborted)).toBe(true);
  await act(async () => {
    oldNames[0]!.reply({ id: 77, name: "旧分类法名称", slug: "old-name", parentId: null });
    oldNames[1]!.reply({
      items: [{ id: 78, name: "旧分类法缩略名", slug: "delayed-slug", parentId: null }],
    });
    oldTaxonomySearch.reply({ items: [{ ...terms[0], name: "旧分类法候选" }] });
  });
  expect(host.textContent).not.toContain("旧分类法");
  expect(changes).toHaveLength(beforeSwitch);
  holdNames = false;
  type("");
  await tick(300);
  expect(latestSearch().url.pathname).toBe("/api/v1/terms/tag");
  expect(optionNames()).toEqual(terms.map((term) => term.name));
  key("ArrowUp");
  expect(activeName()).toBe("旧标签");
  key("Enter");
  expect(value).toEqual({ ids: [4], slugs: [] });
  key("Backspace");
  expect(value).toEqual({ ids: [], slugs: [] });

  // 缺少宿主上下文仍能移除旧值，输入不能创建术语。
  mountContext = undefined;
  value = { ids: [101], slugs: ["offline"] };
  act(draw);
  await tick();
  expect(tokens()).toEqual(["#101", "offline"]);
  const beforeOffline = calls.length;
  type("离线输入");
  await tick(300);
  key("Enter");
  expect(calls).toHaveLength(beforeOffline);
  remove("offline");
  remove("#101");
  expect(value).toEqual({ ids: [], slugs: [] });

  mountContext = context;
  act(draw);
  await tick();
  type("延迟卸载");
  await tick(300);
  const unmounted = latestSearch();
  const beforeUnmount = changes.length;
  act(() => render(null, host!));
  expect(unmounted.init?.signal?.aborted).toBe(true);
  await act(async () => unmounted.reply({ items: terms }));
  expect(host.textContent).toBe("");
  expect(changes).toHaveLength(beforeUnmount);
  expect(calls.every((call) => call.init?.method === "GET")).toBe(true);
});

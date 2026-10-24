import type { VNode } from "preact";
import { render } from "preact";
import { act } from "preact/test-utils";
import { afterEach, describe, expect, it } from "vitest";
import { RefControl } from "@netpress/editor-sdk";

const hosts: HTMLElement[] = [];

/** 防抖 250ms，等够再看结果。 */
const WAIT = 340;

interface Call {
  readonly url: string;
  readonly init: RequestInit | undefined;
}

function mount(ui: VNode): HTMLElement {
  const host = document.createElement("div");
  document.body.append(host);
  hosts.push(host);
  act(() => {
    render(ui, host);
  });
  return host;
}

/** 假 fetch：记下请求，回一页结果。 */
function stub(items: readonly unknown[], calls: Call[]): typeof fetch {
  return (input, init) => {
    calls.push({ url: String(input), init });
    const body = { items, page: 1, pageSize: 10, total: items.length };
    return Promise.resolve({
      ok: true,
      status: 200,
      json: () => Promise.resolve(body),
    } as unknown as Response);
  };
}

function button(host: HTMLElement, text: string): HTMLButtonElement {
  const found = [...host.querySelectorAll<HTMLButtonElement>("button")].find(
    (element) => element.textContent === text,
  );
  if (!found) throw new Error(`界面上没有「${text}」`);
  return found;
}

function click(element: HTMLElement): void {
  act(() => {
    element.dispatchEvent(new MouseEvent("click", { bubbles: true }));
  });
}

function search(host: HTMLElement): HTMLInputElement {
  const element = host.querySelector<HTMLInputElement>("input[type=search]");
  if (!element) throw new Error("没有搜索框");
  return element;
}

async function settle(): Promise<void> {
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, WAIT));
  });
}

afterEach(() => {
  while (hosts.length > 0) render(null, hosts.pop()!);
  document.body.innerHTML = "";
});

describe("引用控件", () => {
  it("画当前引用与「选择」，有值时多一个「清除」", () => {
    const seen: (number | null)[] = [];
    const host = mount(
      <RefControl
        id="h-ref"
        label="活动"
        to="content:event"
        apiBase="/api/v1"
        value={3}
        title="秦岭秋季徒步"
        onChange={(v) => seen.push(v)}
        fetcher={stub([], [])}
      />,
    );
    expect(host.querySelector(".npe-pick__name")?.textContent).toBe("秦岭秋季徒步");
    click(button(host, "清除"));
    expect(seen).toEqual([null]);
  });

  it("展开搜索后按 to 取内容列表，点一项就提交", async () => {
    const calls: Call[] = [];
    const seen: (number | null)[] = [];
    const host = mount(
      <RefControl
        id="h-ref"
        label="活动"
        to="content:event"
        apiBase="/api/v1/"
        value={null}
        onChange={(v) => seen.push(v)}
        fetcher={stub(
          [
            { id: 3, title: "秦岭秋季徒步", status: "published" },
            { id: 4, title: "太白山露营", status: "draft" },
          ],
          calls,
        )}
      />,
    );
    click(button(host, "选择"));
    expect(search(host)).not.toBeNull();
    act(() => {
      search(host).value = "秦岭";
      search(host).dispatchEvent(new Event("input", { bubbles: true }));
    });
    await settle();
    expect(calls.at(-1)?.url).toBe(
      `/api/v1/content/event?search=${encodeURIComponent("秦岭")}&pageSize=10`,
    );
    expect(calls.at(-1)?.init?.credentials).toBe("same-origin");
    expect((calls.at(-1)?.init?.headers as Record<string, string>).Accept).toBe("application/json");
    const list = host.querySelector("[role=listbox]");
    expect(list).not.toBeNull();
    const items = host.querySelectorAll<HTMLElement>("[role=option]");
    expect(items.length).toBe(2);
    expect(items[0]?.textContent).toContain("秦岭秋季徒步");
    expect(items[1]?.textContent).toContain("draft");
    act(() => {
      items[1]!.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, cancelable: true }));
    });
    expect(seen).toEqual([4]);
    expect(host.querySelector("[role=listbox]")).toBeNull();
  });

  it("↑↓ 走、回车选", async () => {
    const seen: (number | null)[] = [];
    const host = mount(
      <RefControl
        id="h-ref"
        label="标签"
        to="term:post_tag"
        apiBase="/api/v1"
        value={null}
        onChange={(v) => seen.push(v)}
        fetcher={stub(
          [
            { id: 11, name: "秦岭" },
            { id: 12, name: "露营" },
          ],
          [],
        )}
      />,
    );
    click(button(host, "选择"));
    await settle();
    const items = host.querySelectorAll<HTMLElement>("[role=option]");
    expect(items[0]?.getAttribute("aria-selected")).toBe("true");
    expect(items[0]?.textContent).toBe("秦岭");
    act(() => {
      search(host).dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
    });
    expect(host.querySelectorAll("[role=option]")[1]?.getAttribute("aria-selected")).toBe("true");
    act(() => {
      search(host).dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true }));
    });
    expect(seen).toEqual([12]);
  });

  it("to=user 取用户，显示名来自 displayName", async () => {
    const calls: Call[] = [];
    const host = mount(
      <RefControl
        id="h-user"
        label="作者"
        to="user"
        apiBase="/api/v1"
        value={null}
        onChange={() => {}}
        fetcher={stub([{ id: 2, displayName: "红药" }], calls)}
      />,
    );
    click(button(host, "选择"));
    await settle();
    expect(calls.at(-1)?.url).toBe("/api/v1/users?search=&pageSize=10");
    expect(host.querySelector("[role=option]")?.textContent).toBe("红药");
  });

  it("没有 apiBase 时退化成 ID 输入框", () => {
    const seen: (number | null)[] = [];
    const host = mount(
      <RefControl
        id="h-ref"
        label="活动"
        to="content:event"
        value={null}
        onChange={(v) => seen.push(v)}
      />,
    );
    expect(host.querySelector(".npe-pick")).toBeNull();
    const element = host.querySelector<HTMLInputElement>("input[type=number]")!;
    act(() => {
      element.value = "8";
      element.dispatchEvent(new Event("input", { bubbles: true }));
    });
    expect(seen).toEqual([8]);
  });
});

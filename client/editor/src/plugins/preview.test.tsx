import {
  ServerPreview,
  createPreviewClient,
  previewKey,
  useServerPreview,
  type PreviewClient,
} from "@netpress/editor-sdk";
import { render } from "preact";
import { afterEach, describe, expect, it } from "vitest";

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let hosts: HTMLElement[] = [];

afterEach(() => {
  for (const host of hosts) {
    render(null, host);
    host.remove();
  }
  hosts = [];
});

function host(): HTMLElement {
  const el = document.createElement("div");
  document.body.appendChild(el);
  hosts.push(el);
  return el;
}

function fakeFetch(handler: (body: unknown, init: RequestInit) => Response | Promise<Response>) {
  const calls: unknown[] = [];
  const fetcher: typeof fetch = (_input, init) => {
    const body = JSON.parse(String(init?.body)) as unknown;
    calls.push(body);
    return Promise.resolve(handler(body, init ?? {}));
  };
  return { fetcher, calls };
}

const CSRF = { header: "X-CSRF-Token", token: "t" };

describe("服务端预览客户端", () => {
  it("POST /blocks/render 带防伪头与内容上下文；同样的块只发一次", async () => {
    const { fetcher, calls } = fakeFetch(
      () => new Response(JSON.stringify({ html: "<p>x</p>", cacheTags: ["content:1"] })),
    );
    const client = createPreviewClient({
      apiBase: "/api/v1",
      csrf: CSRF,
      contentId: 7,
      contentType: "post",
      fetcher,
    });
    const block = { id: "a", type: "acme/card", attrs: { event: 1 } };
    const first = await client.render(block);
    const second = await client.render({ ...block, id: "b" });
    expect(first).toEqual({ html: "<p>x</p>", cacheTags: ["content:1"] });
    expect(second).toBe(first);
    expect(calls).toHaveLength(1);
    expect(calls[0]).toEqual({ block, context: { contentId: 7, contentType: "post" } });
    expect(previewKey(block)).toBe(previewKey({ ...block, id: "zzz" }));
    expect(previewKey(block)).not.toBe(previewKey({ ...block, attrs: { event: 2 } }));
    expect(previewKey(block)).not.toBe(
      previewKey({
        ...block,
        bindings: { event: { source: "core/field", args: { key: "event" } } },
      }),
    );
    expect(previewKey(block)).not.toBe(
      previewKey({ ...block, ignoredHookedBlocks: ["acme/banner"] }),
    );
  });

  it("出错不缓存，下次再发", async () => {
    let fail = true;
    const { fetcher, calls } = fakeFetch(() =>
      fail ? new Response("", { status: 500 }) : new Response(JSON.stringify({ html: "ok" })),
    );
    const client = createPreviewClient({ apiBase: "/api/v1", csrf: CSRF, fetcher });
    const block = { id: "a", type: "acme/card" };
    await expect(client.render(block)).rejects.toThrow("HTTP 500");
    fail = false;
    expect((await client.render(block)).html).toBe("ok");
    expect(calls).toHaveLength(2);
  });
});

describe("useServerPreview + ServerPreview", () => {
  function Harness(props: {
    readonly client: PreviewClient;
    readonly attrs: Record<string, unknown>;
  }) {
    const state = useServerPreview(
      props.client,
      { id: "a", type: "acme/card", attrs: props.attrs },
      10,
    );
    return <ServerPreview state={state} title="卡片" />;
  }

  it("第一次立刻渲染；空结果给提示；改属性后防抖重渲染", async () => {
    const seen: unknown[] = [];
    const client: PreviewClient = {
      render: (block) => {
        seen.push(block.attrs);
        const html = (block.attrs as { event?: number }).event ? "<b>活动</b>" : "";
        return Promise.resolve({ html, cacheTags: [] });
      },
    };
    const el = host();
    render(<Harness client={client} attrs={{}} />, el);
    expect(el.textContent).toContain("正在渲染预览");
    await flush();
    expect(el.textContent).toContain("卡片还没有内容");
    render(<Harness client={client} attrs={{ event: 3 }} />, el);
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(el.querySelector("b")?.textContent).toBe("活动");
    expect(seen).toEqual([{}, { event: 3 }]);
  });

  it("出错给提示与重试", async () => {
    let fail = true;
    const client: PreviewClient = {
      render: () =>
        fail
          ? Promise.reject(new Error("预览出错（HTTP 500）"))
          : Promise.resolve({ html: "<i>好</i>", cacheTags: [] }),
    };
    const el = host();
    render(<Harness client={client} attrs={{}} />, el);
    await flush();
    expect(el.querySelector("[role=alert]")?.textContent).toContain("预览出错");
    fail = false;
    el.querySelector("button")!.click();
    // 重试走防抖（测试里 10 ms）
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(el.querySelector("i")?.textContent).toBe("好");
  });
});

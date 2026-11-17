import {
  ServerPreview,
  createPreviewClient,
  previewKey,
  useServerPreview,
  type PreviewClient,
} from "@netpress/editor-sdk";
import { render } from "preact";
import { afterEach, describe, expect, it, vi } from "vitest";
import { createPatternService } from "../patterns/service";
import { PreviewFrame } from "../inserter/PreviewFrame";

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
  it("相同区块独立取消，文章上下文更新后不复用旧结果", async () => {
    const pending: { resolve: (response: Response) => void; reject: (error: Error) => void }[] = [];
    const { fetcher, calls } = fakeFetch(
      (_body, init) =>
        new Promise<Response>((resolve, reject) => {
          pending.push({ resolve, reject });
          init.signal?.addEventListener(
            "abort",
            () => reject(new DOMException("Aborted", "AbortError")),
            { once: true },
          );
        }),
    );
    const client = createPreviewClient({ apiBase: "/api/v1", csrf: CSRF, fetcher });
    const block = {
      id: "a",
      type: "core/paragraph",
      bindings: { text: { source: "core/content", args: { key: "title" } } },
    };
    const canceled = new AbortController();
    const first = client.render(block, canceled.signal);
    const second = client.render({ ...block, id: "b" }, new AbortController().signal);
    canceled.abort();
    await expect(first).rejects.toThrow("Aborted");
    pending[1]!.resolve(new Response(JSON.stringify({ html: "原标题" })));
    expect((await second).html).toBe("原标题");
    expect((await client.render({ ...block, id: "b" })).html).toBe("原标题");
    expect(calls).toHaveLength(2);

    let changed = 0;
    const unsubscribe = client.subscribe!(() => changed++);
    client.setContext!({
      contentId: 4,
      contentType: "post",
      draft: { title: "新标题", excerpt: null, fields: {}, authorId: 29 },
    });
    const third = client.render(block);
    expect(calls).toHaveLength(3);
    pending[2]!.resolve(new Response(JSON.stringify({ html: "新标题" })));
    expect((await third).html).toBe("新标题");
    expect(changed).toBe(1);
    expect(calls[2]).toMatchObject({ context: { contentId: 4, draft: { title: "新标题", authorId: 29 } } });

    // 保存版本只使客户端缓存失效，不会进入服务端上下文或替代草稿字段。
    client.setContext!({ ...client.getContext!(), contentVersion: 2 });
    const previousVersion = client.render(block);
    client.setContext!({ ...client.getContext!(), contentVersion: 3 });
    const saved = client.render(block);
    const bindingValues = [{ blockId: "a", contentId: 4, termId: null, values: { text: "已保存标题" } }];
    pending[4]!.resolve(Response.json({ html: "已保存标题", bindingValues }));
    expect(await saved).toMatchObject({ html: "已保存标题", bindingValues });
    pending[3]!.resolve(Response.json({ html: "迟到的旧版本" }));
    await previousVersion;
    expect((await client.render(block)).html).toBe("已保存标题");
    expect(calls).toHaveLength(5);
    expect((calls[4] as { context: object }).context).not.toHaveProperty("contentVersion");
    expect(changed).toBe(3);
    expect(previewKey(block)).not.toBe(previewKey({ ...block, id: "b" }));
    const other = client.render({ ...block, id: "b" });
    pending[5]!.resolve(Response.json({ html: "", bindingValues: [{ ...bindingValues[0], blockId: "b" }] }));
    expect((await other).bindingValues?.[0]?.blockId).toBe("b");
    expect(calls).toHaveLength(6);
    // 媒体库改变而文章上下文相同：新结果先返回，旧请求不得重新填入缓存。
    client.setContext!({ ...client.getContext!(), draft: { title: "新标题", excerpt: null, fields: {}, featuredMediaId: 9 } });
    const staleMedia = client.render(block);
    client.invalidate!();
    const freshMedia = client.render(block);
    pending[7]!.resolve(Response.json({ html: "最新附件" }));
    expect((await freshMedia).html).toBe("最新附件");
    pending[6]!.resolve(Response.json({ html: "旧附件" }));
    await staleMedia;
    expect((await client.render(block)).html).toBe("最新附件");
    expect(calls).toHaveLength(8);
    expect(calls[7]).toMatchObject({ context: { draft: { featuredMediaId: 9 } } });
    expect(changed).toBe(5);
    unsubscribe();
  });

  it("POST /blocks/render 带防伪头与内容上下文；同样的块只发一次", async () => {
    const { fetcher, calls } = fakeFetch(
      () =>
        new Response(JSON.stringify({ html: "<p>x</p>", cacheTags: ["content:1"], styles: [] })),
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
    client.setContext!({ contentId: 7, contentType: "post", draft: { title: "", excerpt: null, fields: {}, authorId: null } });
    await client.render(block);
    expect(calls).toHaveLength(2);
    expect(calls[1]).toMatchObject({ context: { draft: { authorId: null } } });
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

  it("共享部件的空草稿和保存版本分别刷新对应预览", async () => {
    let html = "已发布";
    const { fetcher, calls } = fakeFetch(() => Response.json({ html }));
    const client = createPreviewClient({ apiBase: "/api/v1", csrf: CSRF, fetcher });
    const part = { id: "header-ref", type: "core/template-part", attrs: { slug: "header" } };
    const other = { id: "paragraph", type: "core/paragraph", attrs: { text: "独立预览" } };
    await client.render(part);
    const independent = await client.render(other);

    html = "空草稿";
    const draft = { v: 1 as const, blocks: [] };
    expect((await client.render(part, undefined, undefined, { slug: "header", revision: 1, body: draft })).html).toBe(html);
    expect(calls[2]).toMatchObject({ context: { templatePartDraft: { slug: "header", body: draft } } });

    html = "新发布版本";
    const published = { slug: "header", revision: 2 };
    expect((await client.render(part, undefined, undefined, published)).html).toBe(html);
    expect((calls[3] as { context: object }).context).not.toHaveProperty("templatePartDraft");
    expect((await client.render(part, undefined, undefined, published)).html).toBe(html);
    expect(await client.render(other)).toBe(independent);
    expect(calls).toHaveLength(4);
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

  it("缓存样式随 HTML 切换，等待与过期响应不拆散结果，旧响应清样式且卸载不残留", async () => {
    const pending: Array<(response: Response) => void> = [];
    const { fetcher, calls } = fakeFetch(
      () => new Promise<Response>((resolve) => pending.push(resolve)),
    );
    const client = createPreviewClient({ apiBase: "/api/v1", csrf: CSRF, fetcher });
    const el = host();
    const show = (event: number) => render(<Harness client={client} attrs={{ event }} />, el);
    const resolve = (index: number, label: string, styles?: string[]) =>
      pending[index]!(new Response(JSON.stringify({ html: `<b>${label}</b>`, styles })));
    const css = () => el.querySelector("style")?.textContent;
    show(1);
    resolve(0, "一", [".one{display:grid}"]);
    await vi.waitFor(() => expect(css()).toBe(".one{display:grid}"));
    show(2);
    await vi.waitFor(() => expect(pending).toHaveLength(2));
    expect(el.querySelector("b")?.textContent).toBe("一");
    expect(css()).toBe(".one{display:grid}");
    show(3);
    await vi.waitFor(() => expect(pending).toHaveLength(3));
    resolve(2, "三", [".three{display:flex}"]);
    await vi.waitFor(() => expect(css()).toBe(".three{display:flex}"));
    resolve(1, "过期", [".stale{display:none}"]);
    await flush();
    expect(el.querySelector("b")?.textContent).toBe("三");
    expect(css()).toBe(".three{display:flex}");
    show(1);
    await vi.waitFor(() => expect(el.querySelector("b")?.textContent).toBe("一"));
    expect(css()).toBe(".one{display:grid}");
    expect(calls).toHaveLength(3);
    show(4);
    await vi.waitFor(() => expect(pending).toHaveLength(4));
    resolve(3, "旧版");
    await vi.waitFor(() => expect(el.querySelector("b")?.textContent).toBe("旧版"));
    expect(css()).toBeUndefined();
    show(1);
    await vi.waitFor(() => expect(css()).toBe(".one{display:grid}"));
    const style = el.querySelector("style")!;
    render(null, el);
    expect(style.isConnected).toBe(false);
    expect(document.head.querySelector("[data-np-preview-styles]")).toBeNull();
    await expect(
      client.render({ id: "a", type: "acme/card", attrs: { event: 4 } }),
    ).resolves.toEqual({
      html: "<b>旧版</b>",
      cacheTags: [],
    });
  });

  it("样板整树缓存携带 CSS，缩略图替换与卸载清理样式且转义结束标签", async () => {
    const fetcher = vi.fn<typeof fetch>().mockResolvedValue(
      new Response(
        JSON.stringify({
          html: "<p>样板</p>",
          styles: ["p{display:grid}", 'p::after{content:"</STYLE>"}'],
        }),
      ),
    );
    const service = createPatternService(
      {
        apiBase: "/api/v1",
        csrf: CSRF,
        locale: "zh-CN",
        user: { id: 1, name: "编辑", capabilities: [] },
        page: { url: "/edit", title: "编辑", pluginId: "netpress" },
      },
      { fetcher },
    );
    const tree = { v: 1 as const, blocks: [{ id: "pattern", type: "core/paragraph" }] };
    const html = await service.preview(tree);
    expect(await service.preview(tree)).toBe(html);
    expect(fetcher).toHaveBeenCalledTimes(1);
    expect(JSON.parse(String(fetcher.mock.calls[0]?.[1]?.body)).tree).toEqual(tree);
    const el = host();
    render(<PreviewFrame html={html} width={200} viewport={500} />, el);
    expect(el.querySelectorAll("style")).toHaveLength(1);
    expect(el.querySelector("style")?.textContent).toBe(
      'p{display:grid}\np::after{content:"<\\/style>"}',
    );
    expect(el.querySelector("p")?.textContent).toBe("样板");
    expect(document.head.innerHTML).not.toContain("p{display:grid}");
    render(<PreviewFrame html="<p>本地</p>" width={200} viewport={500} />, el);
    expect(el.querySelector("style")).toBeNull();
    render(<PreviewFrame html={html} width={200} viewport={500} />, el);
    const style = el.querySelector("style")!;
    render(null, el);
    expect(style.isConnected).toBe(false);
  });

  it("全高样板独立测量视口和缩放盒，尺寸通知不会把边框重复计入视口", () => {
    const el = host();
    const unit = "--npe-preview-viewport-height-unit";
    let outerWidth = 300;
    let contentHeight = 300;
    let notify = () => {};
    let pending: FrameRequestCallback | undefined;
    const disconnect = vi.fn();
    const cancelFrame = vi.fn();
    vi.stubGlobal(
      "ResizeObserver",
      class {
        constructor(callback: () => void) {
          notify = callback;
        }
        observe = vi.fn();
        disconnect = disconnect;
      },
    );
    vi.stubGlobal("requestAnimationFrame", (callback: FrameRequestCallback) => {
      pending = callback;
      return 1;
    });
    vi.stubGlobal("cancelAnimationFrame", cancelFrame);
    vi.spyOn(Element.prototype, "clientWidth", "get").mockImplementation(function (this: Element) {
      return this.classList.contains("npe-ins-frame") ? outerWidth : 0;
    });
    vi.spyOn(HTMLElement.prototype, "offsetHeight", "get").mockImplementation(function (
      this: HTMLElement,
    ) {
      if (!this.classList.contains("npe-ins-frame__content")) return 0;
      const viewportHeight = (parseFloat(this.style.getPropertyValue(unit)) || 0) * 100;
      return Math.max(
        parseFloat(this.style.minHeight) || 0,
        Math.max(contentHeight, viewportHeight) + 2,
      );
    });
    const runFrame = () => {
      const callback = pending;
      pending = undefined;
      expect(callback).toBeDefined();
      callback!(0);
    };
    try {
      const html =
        '<style>.sample{min-height:100vh}</style><img class="sample" style="width:50vw">';
      render(<PreviewFrame html={html} viewport={1200} width={250} minHeight={50} />, el);
      const outer = el.querySelector<HTMLDivElement>(".npe-ins-frame")!;
      const content = outer.querySelector<HTMLDivElement>(".npe-ins-frame__content")!;
      const image = content.querySelector("img")!;
      expect(content.querySelector("style")?.textContent).toContain(`var(${unit},1vh)`);
      expect(image.getAttribute("style")).toContain("var(--npe-preview-viewport-unit,1vw)");
      expect(content.style.width).toBe("1200px");
      expect(content.style.minHeight).toBe("200px");
      expect(content.style.getPropertyValue(unit)).toBe("3.02px");
      expect(outer.style.height).toBe("76px");

      for (let i = 0; i < 3; i++) {
        notify();
        const scheduled = pending;
        notify();
        expect(pending).toBe(scheduled);
        expect(outer.style.height).toBe("76px");
        runFrame();
        expect(content.style.getPropertyValue(unit)).toBe("3.02px");
        expect(outer.style.height).toBe("76px");
      }

      // 图片变矮时，旧的 100vh 会遮住变化，不能只等尺寸通知。
      contentHeight = 250;
      image.dispatchEvent(new Event("load"));
      runFrame();
      expect(content.style.getPropertyValue(unit)).toBe("2.52px");
      expect(outer.style.height).toBe("63.5px");

      outerWidth = 600;
      notify();
      runFrame();
      expect(content.style.transform).toBe("scale(0.5)");
      expect(content.style.minHeight).toBe("100px");
      expect(outer.style.height).toBe("127px");

      contentHeight = 2300;
      notify();
      runFrame();
      expect(content.style.getPropertyValue(unit)).toBe("20px");
      expect(outer.style.height).toBe("1000px");

      notify();
      render(null, el);
      expect(disconnect).toHaveBeenCalledOnce();
      expect(cancelFrame).toHaveBeenCalledWith(1);
    } finally {
      render(null, el);
      vi.restoreAllMocks();
      vi.unstubAllGlobals();
    }
  });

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

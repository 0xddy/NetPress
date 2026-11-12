import { render } from "preact";
import { expect, it, vi } from "vitest";
import type { AppServices } from "../app/services";
import { CORE_BLOCKS, indexDefinitions, type BlockDefinition } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { createCodec } from "../serialize/json";
import { diffTrees } from "./diff";
import { VisualRevisionCanvas } from "./VisualRevisionCanvas";
import type { VisualRevisionCanvasProps, VisualRevisionSnapshot } from "./visual-model";

it("只读修订保留格式、嵌套、媒体和删除块，外置导轨随布局定位且历史 HTML 无父页副作用", async () => {
  const resized = new Set<() => void>();
  const visibility = new Set<{ callback: IntersectionObserverCallback; elements: Set<Element> }>();
  vi.stubGlobal(
    "IntersectionObserver",
    class {
      readonly elements = new Set<Element>();
      constructor(readonly callback: IntersectionObserverCallback) {
        visibility.add(this);
      }
      observe(element: Element) {
        this.elements.add(element);
        this.callback(
          [{ target: element, isIntersecting: true } as IntersectionObserverEntry],
          this as unknown as IntersectionObserver,
        );
      }
      disconnect() {
        visibility.delete(this);
      }
    },
  );
  vi.stubGlobal(
    "ResizeObserver",
    class {
      private readonly callback: () => void;
      constructor(callback: () => void) {
        this.callback = callback;
        resized.add(callback);
      }
      observe() {}
      disconnect() {
        resized.delete(this.callback);
      }
    },
  );
  const registered: BlockDefinition = {
    name: "plugin/rendered",
    title: "Rendered plugin",
    category: "widgets",
    icon: "block",
    attributes: {},
    content: { kind: "none" },
    render: "renderer",
  };
  const blocks = [...CORE_BLOCKS, registered];
  const definitions = indexDefinitions(blocks);
  const codec = createCodec(buildSchema(blocks), definitions);
  const calls: {
    id: string;
    title: string;
    fields: Record<string, unknown>;
    signal: AbortSignal;
  }[] = [];
  const resolveLate: ((response: Response) => void)[] = [];
  vi.stubGlobal(
    "fetch",
    vi.fn((_url: string, init: RequestInit) => {
      const request = JSON.parse(String(init.body)) as {
        block: { id: string };
        context: { draft: { title: string; fields: Record<string, unknown> } };
      };
      calls.push({
        id: request.block.id,
        title: request.context.draft.title,
        fields: request.context.draft.fields,
        signal: init.signal as AbortSignal,
      });
      if (request.context.draft.title === "迟到版本")
        return new Promise<Response>((resolve) => {
          resolveLate.push(resolve);
        });
      if (request.block.id === "failed-plugin")
        return Promise.resolve(new Response("", { status: 500 }));
      return Promise.resolve(
        new Response(
          JSON.stringify({
            html: `<article><h2>${String(request.context.draft.fields.history)}</h2><p>真实插件：${request.context.draft.title}</p><script>parent.document.body.remove()</script><style>body{display:none}</style><button class="npe-revision-rail" data-revision-rail-block="forged" onclick="alert(1)">按钮</button></article>`,
            styles: ["body{display:none}"],
            cacheTags: [],
          }),
        ),
      );
    }),
  );
  const app = {
    store: { canvas: { codec } },
    context: { locale: "zh-CN", apiBase: "/api/v1", csrf: { header: "X-CSRF", token: "test" } },
    post: {
      get: () => ({
        record: { id: 42, type: "post", title: "当前未保存草稿", fields: { history: "不应读取" } },
      }),
    },
  } as unknown as AppServices;
  const previous: VisualRevisionSnapshot = {
    title: "原始文章",
    fields: { history: "历史旧字段" },
    excerpt: null,
    body: {
      v: 1,
      blocks: [
        {
          id: "group",
          type: "core/group",
          children: [
            {
              id: "text",
              type: "core/paragraph",
              attrs: { text: "<strong>Hello old</strong> world" },
            },
            { id: "removed", type: "core/paragraph", attrs: { text: "Deleted paragraph" } },
          ],
        },
        { id: "removed-plugin", type: "plugin/rendered" },
      ],
    },
  };
  const snapshot: VisualRevisionSnapshot = {
    title: "真实文章",
    fields: { history: "历史选中字段" },
    excerpt: null,
    body: {
      v: 1,
      blocks: [
        {
          id: "group",
          type: "core/group",
          children: [
            {
              id: "text",
              type: "core/paragraph",
              attrs: { text: "<strong>Hello new</strong> <em>world</em>" },
            },
            {
              id: "image",
              type: "core/image",
              attrs: {
                src: "https://example.test/photo.png",
                alt: "历史图片",
                caption: "照片说明",
              },
            },
          ],
        },
        {
          id: "html",
          type: "core/html",
          attrs: {
            html: '<script>parent.document.body.dataset.compromised="yes"</script><style>body{display:none}</style><meta http-equiv="refresh" content="0;url=https://example.test"><a href="javascript:alert(1)" onclick="parent.document.body.remove()" target="_top">历史链接</a><form action="/danger"><input autofocus name="victim"><button formaction="/danger">提交</button></form><img src="x" onerror="parent.document.body.remove()"><iframe srcdoc="danger"></iframe><p data-revision-block="forged" style="position:fixed;background-image:url(https://example.test/track)">真实 HTML 内容</p>',
          },
        },
        { id: "plugin", type: "plugin/card", attrs: { text: "plugin data" } },
        { id: "rendered-plugin", type: "plugin/rendered" },
        { id: "failed-plugin", type: "plugin/rendered", attrs: { fail: true } },
      ],
    },
  };
  const onSelectBlock = vi.fn();
  const props: VisualRevisionCanvasProps = {
    app,
    snapshot,
    previous,
    rows: diffTrees(previous.body, snapshot.body, definitions).rows,
    showChanges: true,
    contentTitle: "当前文章标题",
    selectedBlockId: null,
    onSelectBlock,
  };
  const host = document.createElement("div");
  document.body.append(host);
  try {
    render(<VisualRevisionCanvas {...props} />, host);
    const frame = host.querySelector("iframe")!;
    // jsdom 不加载 srcdoc，使用同一个 onLoad 入口检查父页生成的文档。
    frame.dispatchEvent(new Event("load"));
    await new Promise((resolve) => setTimeout(resolve, 30));
    const doc = frame.contentDocument!;
    expect(frame.getAttribute("sandbox")).toBe("allow-same-origin");
    expect(frame.style.borderRadius).toBe("0px");
    expect(doc.querySelector("main.npe-revision-content")).not.toBeNull();
    expect(doc.querySelector("h1")?.textContent).toBe("当前文章标题");
    expect(doc.querySelector('[data-revision-block="rendered-plugin"]')?.textContent).toContain(
      "历史选中字段",
    );
    expect(doc.querySelector('[data-revision-block="removed-plugin"]')?.textContent).toContain(
      "历史旧字段",
    );
    expect(
      doc.querySelector('[data-revision-block="failed-plugin"] .npe-revision-unavailable'),
    ).not.toBeNull();
    expect(
      doc.querySelector('[data-revision-block="rendered-plugin"] .npe-revision-unavailable'),
    ).toBeNull();
    const selectedPreview = calls.find((call) => call.id === "rendered-plugin");
    const removedPreview = calls.find((call) => call.id === "removed-plugin");
    expect(selectedPreview?.title).toBe(snapshot.title);
    expect(selectedPreview?.fields).toEqual({ history: "历史选中字段" });
    expect(removedPreview?.title).toBe(previous.title);
    expect(removedPreview?.fields).toEqual({ history: "历史旧字段" });
    expect(
      doc.querySelector('[data-revision-block="group"] [data-revision-block="text"] strong'),
    ).not.toBeNull();
    expect(doc.querySelector('[data-revision-block="text"] ins')?.textContent).toBe("new");
    expect(doc.querySelector('[data-revision-block="text"] del')?.textContent).toBe("old");
    const formatMarker = doc.querySelector(
      '[data-revision-block="text"] [data-revision-format="added"]',
    );
    expect(formatMarker?.textContent).toBe("world");
    expect(
      doc.getElementById(formatMarker?.getAttribute("aria-describedby") ?? "")?.textContent,
    ).toBeTruthy();
    expect(doc.querySelector('[data-revision-block="removed"]')?.textContent).toContain(
      "Deleted paragraph",
    );
    expect(doc.querySelector('[data-revision-block="image"] img')?.getAttribute("src")).toBe(
      "https://example.test/photo.png",
    );
    expect(doc.querySelector('[data-revision-block="image"] figcaption')?.textContent).toContain(
      "照片说明",
    );
    expect(
      doc.querySelector('[data-revision-block="plugin"] .npe-revision-unavailable'),
    ).not.toBeNull();
    expect(doc.querySelector('[data-revision-block="html"]')?.textContent).toContain(
      "真实 HTML 内容",
    );
    expect(
      doc.body.querySelector(
        "script, style, meta, iframe, [onclick], [onerror], [autofocus], [href], [action], [formaction], [data-revision-block=forged]",
      ),
    ).toBeNull();
    expect(doc.querySelector('[data-revision-block="html"] input')?.hasAttribute("disabled")).toBe(
      true,
    );
    expect(
      doc.querySelector('[data-revision-block="html"] p')?.getAttribute("style") ?? "",
    ).not.toMatch(/url|fixed/);
    const link = doc.querySelector('[data-revision-block="html"] a')!;
    expect(link.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }))).toBe(
      false,
    );
    expect(onSelectBlock).toHaveBeenLastCalledWith("html");
    const form = doc.querySelector("form")!;
    expect(form.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }))).toBe(
      false,
    );
    expect(document.body.dataset.compromised).toBeUndefined();
    const target = doc.querySelector<HTMLElement>('[data-revision-block="image"]')!;
    target.scrollIntoView = vi.fn();
    const rail = host.querySelector<HTMLElement>("nav.npe-revision-rail")!;
    expect(rail.parentElement).toBe(frame.parentElement);
    expect(rail.hidden).toBe(false);
    expect(rail.getAttribute("aria-label")).toBeTruthy();
    expect(doc.querySelector(".npe-revision-rail, [data-revision-rail-block]")).toBeNull();
    const marker = rail.querySelector<HTMLButtonElement>('[data-revision-rail-block="image"]')!;
    expect(marker.type).toBe("button");
    expect(marker.getAttribute("aria-label")).toBeTruthy();
    Object.defineProperty(doc.documentElement, "clientHeight", { configurable: true, value: 800 });
    Object.defineProperty(doc.documentElement, "scrollHeight", { configurable: true, value: 1600 });
    Object.defineProperty(doc.body, "scrollHeight", { configurable: true, value: 1600 });
    vi.spyOn(target, "getBoundingClientRect").mockReturnValue({ top: 320, height: 80 } as DOMRect);
    doc.defaultView!.dispatchEvent(new Event("resize"));
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(marker.style.top).toBe("20%");
    expect(marker.style.height).toBe("5%");
    // 滚动后以文档坐标计算，导轨保持整篇文章中的位置。
    Object.defineProperty(doc.defaultView!, "scrollY", { configurable: true, value: 200 });
    vi.mocked(target.getBoundingClientRect).mockReturnValue({ top: 120, height: 80 } as DOMRect);
    doc.defaultView!.dispatchEvent(new Event("scroll"));
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(marker.style.top).toBe("20%");
    // 图片、字体或响应式布局重排后，ResizeObserver 重新量真实区块。
    vi.mocked(target.getBoundingClientRect).mockReturnValue({ top: 280, height: 120 } as DOMRect);
    for (const resize of resized) resize();
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(marker.style.top).toBe("30%");
    expect(marker.style.height).toBe("7.5%");
    // 外部更新选中区块时保留用户当前的焦点和阅读位置。
    doc.documentElement.scrollTop = 200;
    marker.focus();
    expect(document.activeElement).toBe(marker);
    render(<VisualRevisionCanvas {...props} selectedBlockId="image" />, host);
    expect(target.classList.contains("is-selected")).toBe(true);
    expect(target.scrollIntoView).not.toHaveBeenCalled();
    expect(doc.documentElement.scrollTop).toBe(200);
    expect(document.activeElement).toBe(marker);
    expect(marker.getAttribute("aria-current")).toBe("true");
    marker.click();
    expect(doc.activeElement).toBe(target);
    expect(onSelectBlock).toHaveBeenLastCalledWith("image");
    const renderedCalls = calls.filter((call) => call.id === "rendered-plugin").length;
    render(<VisualRevisionCanvas {...props} showChanges={false} />, host);
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(doc.querySelector('[data-revision-block="removed"]')).toBeNull();
    expect(doc.querySelector("ins,del")).toBeNull();
    expect(doc.querySelector("[data-revision-format]")).toBeNull();
    expect(doc.querySelector('[data-revision-block="text"] em')?.textContent).toBe("world");
    expect(rail.hidden).toBe(true);
    expect(rail.querySelector("button")).toBeNull();
    expect(resized.size).toBe(0);
    expect(calls.filter((call) => call.id === "rendered-plugin")).toHaveLength(renderedCalls);
    const lateSnapshot = { ...snapshot, title: "迟到版本" };
    render(<VisualRevisionCanvas {...props} snapshot={lateSnapshot} showChanges={false} />, host);
    expect(calls.filter((call) => call.title === "迟到版本").length).toBeGreaterThan(0);
    const lateBlock = doc.querySelector('[data-revision-block="rendered-plugin"]')!;
    for (const observer of visibility) {
      observer.callback(
        [{ target: lateBlock, isIntersecting: false } as IntersectionObserverEntry],
        observer as unknown as IntersectionObserver,
      );
    }
    expect(
      calls
        .filter((call) => call.id === "rendered-plugin" && call.title === "迟到版本")
        .every((call) => call.signal.aborted),
    ).toBe(true);
    render(<VisualRevisionCanvas {...props} showChanges={false} />, host);
    expect(
      calls.filter((call) => call.title === "迟到版本").every((call) => call.signal.aborted),
    ).toBe(true);
    for (const resolve of resolveLate)
      resolve(new Response(JSON.stringify({ html: "<p>迟到覆盖</p>", cacheTags: [] })));
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(doc.body.textContent).not.toContain("迟到覆盖");
    expect(doc.querySelector('[data-revision-block="rendered-plugin"]')?.textContent).toContain(
      "历史选中字段",
    );
  } finally {
    render(null, host);
    host.remove();
    vi.unstubAllGlobals();
  }
});

it("站点设计修订直接显示已保存的区块，导航保留所选标签和只读区块锚点", () => {
  const definitions = indexDefinitions(CORE_BLOCKS);
  const codec = createCodec(buildSchema(CORE_BLOCKS), definitions);
  const app = {
    store: { canvas: { codec } },
    context: { locale: "zh-CN" },
  } as unknown as AppServices;
  const snapshot: VisualRevisionSnapshot = {
    title: "站点设计名称",
    fields: {},
    excerpt: null,
    body: {
      v: 1,
      blocks: [{ id: "heading", type: "core/heading", attrs: { level: 2, text: "区块标题" } }],
    },
  };
  const menuLink = {
    id: "menu-link",
    type: "core/navigation-link",
    attrs: { label: "所选菜单标签", url: "/contact", anchor: "contact-link" },
  };
  const menu: VisualRevisionSnapshot = {
    ...snapshot,
    title: "主导航",
    body: { v: 1, blocks: [menuLink] },
  };
  const previous: VisualRevisionSnapshot = {
    ...menu,
    body: { v: 1, blocks: [{ ...menuLink, attrs: { ...menuLink.attrs, label: "旧菜单标签" } }] },
  };
  const onSelectBlock = vi.fn();
  const props: VisualRevisionCanvasProps = {
    app,
    snapshot,
    previous: null,
    rows: [],
    showChanges: true,
    selectedBlockId: null,
    onSelectBlock,
  };
  const host = document.createElement("div");
  document.body.append(host);
  try {
    for (const design of ["template", "part", "pattern"] as const) {
      render(<VisualRevisionCanvas {...props} design={design} />, host);
      const frame = host.querySelector("iframe")!;
      frame.dispatchEvent(new Event("load"));
      const doc = frame.contentDocument!;
      expect(doc.querySelector("h1")).toBeNull();
      const heading = doc.querySelector('main.npe-revision-design h2[data-revision-block="heading"]');
      expect(heading?.textContent).toBe("区块标题");
    }

    render(
      <VisualRevisionCanvas
        {...props}
        design="navigation"
        snapshot={menu}
        previous={previous}
        rows={diffTrees(previous.body, menu.body, definitions).rows}
      />,
      host,
    );
    const doc = host.querySelector("iframe")!.contentDocument!;
    expect(doc.querySelector("h1")).toBeNull();
    const nav = doc.querySelector('nav[aria-label="主导航"]');
    const link = nav?.querySelector('a#contact-link[data-revision-block="menu-link"]');
    expect(link?.textContent).toBe("所选菜单标签");
    expect(link?.getAttribute("data-revision-change")).toBe("changed");
    expect(link?.hasAttribute("href")).toBe(false);
    const click = new MouseEvent("click", { bubbles: true, cancelable: true });
    expect(link?.dispatchEvent(click)).toBe(false);
    expect(onSelectBlock).toHaveBeenCalledWith("menu-link");
  } finally {
    render(null, host);
    host.remove();
  }
});

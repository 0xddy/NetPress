import { render } from "preact";
import { expect, it, vi } from "vitest";
import type { AppServices } from "../app/services";
import { CORE_BLOCKS, indexDefinitions } from "../schema/definitions";
import { buildSchema } from "../schema/schema";
import { createCodec } from "../serialize/json";
import { diffTrees } from "./diff";
import { VisualRevisionCanvas } from "./VisualRevisionCanvas";
import type { VisualRevisionCanvasProps, VisualRevisionSnapshot } from "./visual-model";

it("只读修订保留嵌套、媒体和删除块，导轨随布局定位且历史 HTML 无父页副作用", async () => {
  const resized = new Set<() => void>();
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
  const definitions = indexDefinitions(CORE_BLOCKS);
  const codec = createCodec(buildSchema(CORE_BLOCKS), definitions);
  const app = {
    store: { canvas: { codec } },
    context: { locale: "zh-CN" },
  } as unknown as AppServices;
  const previous: VisualRevisionSnapshot = {
    title: "原始文章",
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
      ],
    },
  };
  const snapshot: VisualRevisionSnapshot = {
    title: "真实文章",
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
              attrs: { text: "<strong>Hello new</strong> world" },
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
    expect(doc.querySelector("h1")?.textContent).toBe("真实文章");
    expect(
      doc.querySelector('[data-revision-block="group"] [data-revision-block="text"] strong'),
    ).not.toBeNull();
    expect(doc.querySelector('[data-revision-block="text"] ins')?.textContent).toBe("new");
    expect(doc.querySelector('[data-revision-block="text"] del')?.textContent).toBe("old");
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
    const marker = doc.querySelector<HTMLButtonElement>('[data-revision-rail-block="image"]')!;
    expect(marker.type).toBe("button");
    expect(marker.getAttribute("aria-label")).toBeTruthy();
    Object.defineProperty(doc.documentElement, "clientHeight", { configurable: true, value: 800 });
    Object.defineProperty(doc.documentElement, "scrollHeight", { configurable: true, value: 1600 });
    Object.defineProperty(doc.body, "scrollHeight", { configurable: true, value: 1600 });
    vi.spyOn(target, "getBoundingClientRect").mockReturnValue({ top: 320, height: 80 } as DOMRect);
    doc.defaultView!.dispatchEvent(new Event("resize"));
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(marker.style.top).toBe("160px");
    expect(marker.style.height).toBe("40px");
    // 滚动后以文档坐标计算，导轨保持整篇文章中的位置。
    Object.defineProperty(doc.defaultView!, "scrollY", { configurable: true, value: 200 });
    vi.mocked(target.getBoundingClientRect).mockReturnValue({ top: 120, height: 80 } as DOMRect);
    doc.defaultView!.dispatchEvent(new Event("scroll"));
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(marker.style.top).toBe("160px");
    // 图片、字体或响应式布局重排后，ResizeObserver 重新量真实区块。
    vi.mocked(target.getBoundingClientRect).mockReturnValue({ top: 280, height: 120 } as DOMRect);
    for (const resize of resized) resize();
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(marker.style.top).toBe("240px");
    expect(marker.style.height).toBe("60px");
    expect(
      marker.dispatchEvent(
        new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true }),
      ),
    ).toBe(false);
    expect(target.scrollIntoView).toHaveBeenCalled();
    expect(doc.activeElement).toBe(target);
    expect(onSelectBlock).toHaveBeenLastCalledWith("image");
    target.scrollIntoView = vi.fn();
    marker.click();
    expect(target.scrollIntoView).toHaveBeenCalled();
    expect(onSelectBlock).toHaveBeenLastCalledWith("image");
    render(<VisualRevisionCanvas {...props} selectedBlockId="image" />, host);
    expect(target.classList.contains("is-selected")).toBe(true);
    expect(target.scrollIntoView).toHaveBeenCalled();
    expect(doc.activeElement).toBe(target);
    expect(marker.getAttribute("aria-current")).toBe("true");
    render(<VisualRevisionCanvas {...props} showChanges={false} />, host);
    expect(doc.querySelector('[data-revision-block="removed"]')).toBeNull();
    expect(doc.querySelector("ins,del")).toBeNull();
    expect(doc.querySelector(".npe-revision-rail")).toBeNull();
    expect(resized.size).toBe(0);
  } finally {
    render(null, host);
    host.remove();
    vi.unstubAllGlobals();
  }
});

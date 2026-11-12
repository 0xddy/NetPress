import { NodeSelection, TextSelection } from "prosemirror-state";
import { redo, undo, undoDepth } from "prosemirror-history";
import { __ } from "@netpress/editor-sdk";
import { afterEach, describe, expect, it, vi } from "vitest";
import { fakeMediaService, mediaInfo, type FakeMediaOptions } from "../../media/testing";
import { CORE_BLOCKS } from "../../schema/definitions";
import { findById } from "../../serialize/ids";
import { docToTree, treeToDoc } from "../../serialize/json";
import { createCanvas } from "../create";
import { toggleImageCaption } from "../image-caption";

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let hosts: HTMLElement[] = [];

function setup(attrs: Record<string, unknown>, media: FakeMediaOptions = {}) {
  const host = document.createElement("div");
  document.body.appendChild(host);
  hosts.push(host);
  const said: string[] = [];
  const service = fakeMediaService(media);
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    media: service,
    announce: (text) => said.push(text),
    tree: {
      v: 1,
      blocks: [
        { id: "img", type: "core/image", attrs },
        { id: "p", type: "core/paragraph", attrs: { text: "后" } },
      ],
    },
  });
  const figure = host.querySelector<HTMLElement>("figure.npe-image")!;
  return { canvas, view: canvas.view, figure, said, service, host };
}

function click(root: ParentNode, text: string) {
  const button = [...root.querySelectorAll("button")].find((b) => b.textContent === text);
  if (!button) throw new Error(`没有「${text}」`);
  button.dispatchEvent(new MouseEvent("click", { bubbles: true }));
}

afterEach(() => {
  for (const host of hosts) host.remove();
  hosts = [];
});

describe("图片节点视图", () => {
  it("一个站点的 RTL 图片初始化、782px 断点往返与拖动中缩屏保持方向和撤销边界", async () => {
    const viewport = Object.assign(new EventTarget(), { matches: true });
    vi.stubGlobal("matchMedia", () => viewport);
    const style = document.createElement("style");
    style.textContent =
      "[data-resize-rtl] .npe-doc, [data-resize-rtl] .npe-image__body { direction: rtl; }";
    document.head.append(style);
    const host = document.createElement("div");
    host.dataset.resizeRtl = "true";
    document.body.append(host);
    hosts.push(host);
    const samples = [
      { id: "default", align: null, sides: ["left", "bottom"] },
      { id: "left", align: "left", sides: ["right", "bottom"] },
      { id: "right", align: "right", sides: ["left", "bottom"] },
      { id: "center", align: "center", sides: ["left", "right", "bottom"] },
    ];
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: {
        v: 1,
        blocks: samples.map(({ id, align }) => ({
          id,
          type: "core/image",
          attrs: { src: "/a.png", align, width: "240px", height: "150px" },
        })),
      },
    });
    const { view } = canvas;
    const pointer = (target: EventTarget, type: string, x: number) => {
      const event = new Event(type, { bubbles: true, cancelable: true });
      Object.assign(event, { pointerId: 1, button: 0, clientX: x, clientY: 100 });
      target.dispatchEvent(event);
    };
    try {
      await flush();
      for (const sample of samples) {
        const figure = view.nodeDOM(findById(view.state.doc, sample.id)!.pos) as HTMLElement;
        const img = figure.querySelector("img")!;
        Object.defineProperties(img, {
          naturalWidth: { value: 640 },
          naturalHeight: { value: 480 },
        });
        img.getBoundingClientRect = () => ({ left: 0, top: 0, width: 240, height: 150 }) as DOMRect;
        Object.defineProperty(figure.querySelector(".npe-image__body")!, "clientWidth", {
          value: 1000,
        });
        img.dispatchEvent(new Event("load"));
        expect(
          [...figure.querySelectorAll<HTMLElement>("[data-side]")].map((e) => e.dataset.side),
        ).toEqual(sample.sides);
      }
      const first = view.nodeDOM(findById(view.state.doc, "default")!.pos) as HTMLElement;
      const img = first.querySelector("img")!;
      const handle = first.querySelector<HTMLElement>('[data-side="left"]')!;
      const overlays = [...host.querySelectorAll<HTMLElement>(".npe-image-resize")];
      let captured = false;
      Object.assign(handle, {
        setPointerCapture() {
          captured = true;
        },
        hasPointerCapture() {
          return captured;
        },
        releasePointerCapture() {
          captured = false;
        },
      });
      const before = canvas.getTree(),
        initialStyle = img.getAttribute("style");
      const depth = undoDepth(view.state);
      expect(overlays.every((overlay) => !overlay.hidden)).toBe(true);
      pointer(handle, "pointerdown", 100);
      pointer(window, "pointermove", 70);
      expect(img.style.width).toBe("270px");
      viewport.matches = false;
      viewport.dispatchEvent(new Event("change"));
      expect(captured).toBe(false);
      expect(overlays.every((overlay) => overlay.hidden)).toBe(true);
      expect(img.getAttribute("style")).toBe(initialStyle);
      pointer(window, "pointerup", 70);
      pointer(handle, "pointerdown", 100);
      handle.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowRight", bubbles: true }));
      expect(captured).toBe(false);
      expect(canvas.getTree()).toEqual(before);
      expect(undoDepth(view.state)).toBe(depth);
      viewport.matches = true;
      viewport.dispatchEvent(new Event("change"));
      expect(overlays.every((overlay) => !overlay.hidden)).toBe(true);
      pointer(handle, "pointerdown", 100);
      pointer(window, "pointerup", 70);
      expect(findById(view.state.doc, "default")!.node.attrs.width).toBe("270px");
      expect(undoDepth(view.state)).toBe(depth + 1);
      expect(undo(view.state, view.dispatch)).toBe(true);
      expect(canvas.getTree()).toEqual(before);
    } finally {
      canvas.destroy();
      viewport.dispatchEvent(new Event("change"));
      style.remove();
      vi.unstubAllGlobals();
    }
  });

  it("一个站点的图片手柄遵循 WordPress 对齐倍率，拖动仅预览、取消不保存、完成单步撤销并往返保存", () => {
    // 来自 image-layout-reference/layout-proof.json 的 240×150 实测结果。
    const cases = [
      { id: "plain", align: null, side: "bottom", dx: 0, dy: 30, width: "288px", height: "180px" },
      {
        id: "center-bottom",
        align: "center",
        side: "bottom",
        dx: 0,
        dy: 30,
        width: "336px",
        height: "210px",
      },
      {
        id: "center-right",
        align: "center",
        side: "right",
        dx: 30,
        dy: 0,
        width: "300px",
        height: "187.5px",
      },
      {
        id: "right",
        align: "right",
        side: "left",
        dx: -30,
        dy: 0,
        width: "270px",
        height: "168.75px",
      },
      ...["50%", "20em", "calc(50% - 10px)", "var(--qa-Image-Width, 240px)"].map((initialWidth) => ({
        id: `unit-${initialWidth}`,
        initialWidth,
        align: null,
        side: "right",
        dx: 30,
        dy: 0,
        width: "270px",
        height: "168.75px",
      })),
    ];
    const host = document.createElement("div");
    document.body.append(host);
    hosts.push(host);
    const canvas = createCanvas(host, {
      definitions: CORE_BLOCKS,
      tree: {
        v: 1,
        blocks: cases.map((sample) => ({
          id: sample.id,
          type: "core/image",
          attrs: {
            src: "/a.png",
            align: sample.align,
            width: "initialWidth" in sample ? sample.initialWidth : "240px",
            height: "initialWidth" in sample ? "auto" : "150px",
          },
        })),
      },
    });
    const { view } = canvas;
    const pointer = (target: EventTarget, type: string, x: number, y: number) => {
      const event = new Event(type, { bubbles: true, cancelable: true });
      Object.assign(event, { pointerId: 1, button: 0, clientX: x, clientY: y });
      target.dispatchEvent(event);
    };
    try {
      for (const sample of cases) {
        const figure = view.nodeDOM(findById(view.state.doc, sample.id)!.pos) as HTMLElement;
        const img = figure.querySelector("img")!;
        // 布局比例不同于自然比例，确认提交会保留作者看到的 1.6 比例。
        Object.defineProperties(img, {
          naturalWidth: { value: 640 },
          naturalHeight: { value: 480 },
        });
        img.getBoundingClientRect = () => ({ left: 0, top: 0, width: 240, height: 150 }) as DOMRect;
        Object.defineProperty(figure.querySelector(".npe-image__body")!, "clientWidth", {
          value: 1000,
        });
        const handle = figure.querySelector<HTMLElement>(`[data-side="${sample.side}"]`)!;
        let captured = false;
        Object.assign(handle, {
          setPointerCapture() {
            captured = true;
          },
          hasPointerCapture() {
            return captured;
          },
          releasePointerCapture() {
            captured = false;
          },
        });
        const before = canvas.getTree();
        const style = img.getAttribute("style");
        const depth = undoDepth(view.state);
        const start = () => {
          pointer(handle, "pointerdown", 100, 100);
          expect(captured).toBe(true);
          pointer(window, "pointermove", 100 + sample.dx / 2, 100 + sample.dy / 2);
          pointer(window, "pointermove", 100 + sample.dx, 100 + sample.dy);
          expect(img.style.width).toBe(sample.width);
          expect(img.style.height).toBe(sample.height);
          expect(canvas.getTree()).toEqual(before);
          expect(undoDepth(view.state)).toBe(depth);
        };
        if (sample.id === "center-bottom") {
          start();
          pointer(window, "pointercancel", 100 + sample.dx, 100 + sample.dy);
          pointer(window, "pointerup", 100 + sample.dx, 100 + sample.dy);
          expect(captured).toBe(false);
          expect(img.getAttribute("style")).toBe(style);
          expect(canvas.getTree()).toEqual(before);
          expect(undoDepth(view.state)).toBe(depth);
        }
        start();
        pointer(window, "pointerup", 100 + sample.dx, 100 + sample.dy);
        expect(captured).toBe(false);
        expect(undoDepth(view.state)).toBe(depth + 1);
        const saved = canvas.getTree();
        expect(saved.blocks.find(({ id }) => id === sample.id)!.attrs).toMatchObject({
          width: sample.width,
          height: "auto",
          aspectRatio: "1.6",
        });
        expect(undo(view.state, view.dispatch)).toBe(true);
        expect(canvas.getTree()).toEqual(before);
        expect(undoDepth(view.state)).toBe(depth);
        expect(redo(view.state, view.dispatch)).toBe(true);
        expect(canvas.getTree()).toEqual(saved);
      }
      const saved = JSON.parse(JSON.stringify(canvas.getTree()));
      expect(docToTree(canvas.codec, treeToDoc(canvas.codec, saved))).toEqual(saved);
    } finally {
      canvas.destroy();
    }
  });

  it("空图按实际可用宽度切换灰图与可操作卡片，恢复宽度不丢上传入口", () => {
    const observers: MockResizeObserver[] = [];
    class MockResizeObserver {
      readonly targets = new Set<Element>();
      disconnected = false;

      constructor(readonly callback: ResizeObserverCallback) {
        observers.push(this);
      }

      observe(target: Element) {
        this.disconnected = false;
        this.targets.add(target);
      }

      disconnect() {
        this.disconnected = true;
        this.targets.clear();
      }
    }
    vi.stubGlobal("ResizeObserver", MockResizeObserver);
    const { figure, canvas } = setup({ height: 77 });
    // 只通知当前图片节点的活跃观察器，避免命中其他节点或已销毁的旧视图。
    const resize = () => {
      const body = figure.querySelector(".npe-image__body")!;
      const active = observers.filter((observer) => !observer.disconnected && observer.targets.has(body));
      expect(active).toHaveLength(1);
      const observer = active[0]!;
      observer.callback([], observer as unknown as ResizeObserver);
    };
    let width = 120;
    vi.spyOn(
      figure.querySelector<HTMLElement>(".npe-image__body")!,
      "getBoundingClientRect",
    ).mockImplementation(() => ({ width }) as DOMRect);
    try {
      resize();
      expect(figure.hasAttribute("data-empty-compact")).toBe(true);
      expect(figure.dataset.emptySize).toBe("small");
      expect(figure.querySelector(".npe-image-empty-placeholder")).not.toBeNull();
      width = 400;
      resize();
      expect(figure.hasAttribute("data-empty-compact")).toBe(false);
      expect(figure.querySelector(".npe-ph")?.textContent).toContain(
        __("ImagePlaceholder.MediaLibrary"),
      );
      expect(figure.querySelector(".npe-ph")?.textContent).toContain("上传");
      const card = figure.querySelector<HTMLElement>(".npe-image-empty-card")!;
      expect(card.style.height).toBe("77px");
      for (const [nextWidth, expected] of [
        [160, "medium"],
        [479, "medium"],
        [480, "large"],
      ] as const) {
        width = nextWidth;
        resize();
        expect(figure.dataset.emptySize).toBe(expected);
        // 中、大尺寸切换只改布局，不重建正在输入 URL 的卡片。
        expect(figure.querySelector(".npe-image-empty-card")).toBe(card);
      }
    } finally {
      canvas.destroy();
      vi.restoreAllMocks();
      vi.unstubAllGlobals();
    }
  });
  it("空态卡片有上传、媒体库和URL入口，媒体库失败保留空态并播报错误", async () => {
    const { figure, service, said } = setup({});
    expect(figure.dataset.state).toBe("empty");
    const box = figure.querySelector(".npe-ph")!;
    expect(box.textContent).toContain("图片");
    expect([...box.querySelectorAll(".npe-ph__actions button")].map((b) => b.textContent)).toEqual([
      __("ImageReplace.Upload"),
      __("ImagePlaceholder.MediaLibrary"),
      __("ImagePlaceholder.InsertURL"),
    ]);
    expect(figure.querySelector("input[type=file]")).not.toBeNull();
    const pick = vi.spyOn(service, "pick").mockRejectedValue(new Error("媒体库不可用"));
    try {
      click(figure, __("ImagePlaceholder.MediaLibrary"));
      await flush();
      expect(figure.dataset.state).toBe("empty");
      expect(said).toEqual(["媒体库不可用"]);
    } finally {
      pick.mockRestore();
    }
  });

  it("没有选择器也不能上传：提示去检查器填地址", () => {
    const { figure } = setup({}, { canPick: false, canUpload: false });
    expect(figure.querySelectorAll(".npe-ph__actions button")).toHaveLength(1);
    click(figure, __("ImagePlaceholder.InsertURL"));
    expect(figure.querySelector<HTMLFormElement>("form")!.hidden).toBe(false);
    expect(figure.querySelector('[role="combobox"]')).not.toBeNull();
  });

  it("正常图片的外框跟随作者设置，画布链接可见且阻止导航", () => {
    const { figure, view } = setup({
      src: "/a.png",
      alt: "山",
      title: "山的标题",
      caption: "秦岭",
      link: "https://x",
      className: "photo-witness np-image",
      anchor: "mountain",
      width: "180px",
      customMarginTop: "26px",
    });
    expect(figure.dataset.state).toBe("ready");
    const img = figure.querySelector("img")!;
    expect(img.getAttribute("src")).toBe("/a.png");
    expect(img.alt).toBe("山");
    expect(img.title).toBe("山的标题");
    expect(figure.querySelector("img")!.getAttribute("title")).toBe("山的标题");
    expect(figure.querySelector("figcaption")!.textContent).toBe("秦岭");
    const preview = img.closest("a")!;
    expect(preview.getAttribute("href")).toBe("https://x");
    expect(preview.getAttribute("aria-disabled")).toBe("true");
    expect(preview.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }))).toBe(false);
    expect(figure.id).toBe("mountain");
    expect(figure.classList.contains("photo-witness")).toBe(true);
    expect(figure.classList.contains("is-resized")).toBe(true);
    expect(figure.style.marginTop).toBe("26px");
    view.dispatch(view.state.tr.setNodeMarkup(0, undefined, {
      ...view.state.doc.firstChild!.attrs, className: "changed-photo", anchor: null, width: null,
      customMarginTop: null, link: null,
    }));
    expect(figure.id).toBe("");
    expect(figure.classList.contains("photo-witness")).toBe(false);
    expect(figure.classList.contains("changed-photo")).toBe(true);
    expect(figure.classList.contains("np-image")).toBe(true);
    expect(figure.classList.contains("is-resized")).toBe(false);
    expect(figure.style.marginTop).toBe("");
    expect(figure.querySelector("a")).toBeNull();
    const old = { url: "/legacy.png", alt: "旧图", caption: "旧说明", pluginHint: "保留" };
    const legacy = setup(old);
    expect(legacy.figure.dataset.state).toBe("ready");
    expect(legacy.figure.querySelector("img")!.getAttribute("src")).toBe(old.url);
    expect(legacy.canvas.getTree().blocks[0]!.attrs).toEqual(old);
    const both = setup({ ...old, src: "/new.png" });
    expect(both.figure.querySelector("img")!.getAttribute("src")).toBe("/new.png");
  });

  it("选择图片：写进媒体 ID、地址和替代文本，不把固有尺寸当作作者布局", async () => {
    const item = mediaInfo(7, {
      alt: "七", width: 1200, height: 900,
      variants: { small: { url: "/media/7-small.png", width: 320, height: 240 } },
    });
    const { canvas, figure, view, said, service } = setup({}, { picks: [[item]] });
    click(figure, __("ImagePlaceholder.MediaLibrary"));
    await flush();
    const node = view.state.doc.child(0);
    expect(node.attrs.media).toBe(7);
    expect(node.attrs.src).toBe("/media/7.png");
    expect(node.attrs.alt).toBe("七");
    expect(node.attrs.width).toBeNull();
    expect(node.attrs.height).toBeNull();
    expect(said).toContain("已选择 图 7");
    expect(view.dom.querySelector("figure.npe-image")!.getAttribute("data-state")).toBe("ready");
    const img = () => figure.querySelector("img")!;
    expect(img().getAttribute("width")).toBe("1200");
    expect(img().getAttribute("height")).toBe("900");
    // 无效负 CSS 宽度回退到自然 HTML 宽度；非像素不能截取数字误作像素。
    for (const [width, size, htmlWidth, cssWidth] of [
      ["-20px", "full", "1200", ""],
      ["50%", "full", "1200", "50%"],
      ["20PX", "full", "20", "20px"],
      ["-20px", "small", "320", ""],
      ["-20px", "full", "1200", ""],
    ]) {
      view.dispatch(view.state.tr.setNodeMarkup(0, undefined, {
        ...view.state.doc.firstChild!.attrs, width, height: "120px", size,
      }));
      const authored = canvas.getTree();
      await flush();
      expect(img().getAttribute("width")).toBe(htmlWidth);
      expect(img().getAttribute("height")).toBe("120");
      expect(img().style.width).toBe(cssWidth);
      expect(img().style.height).toBe("120px");
      expect(canvas.getTree()).toEqual(authored);
      expect(view.state.doc.firstChild!.attrs).toMatchObject({ width, height: "120px", size });
    }
    // 连续换媒体时，旧请求迟到不得覆盖新项的自然尺寸，也不能改作者布局。
    let finishOld!: (value: ReturnType<typeof mediaInfo>) => void;
    vi.spyOn(service, "get").mockImplementation((id) => id === 8
      ? new Promise((resolve) => { finishOld = resolve; })
      : Promise.resolve(mediaInfo(9, { width: 1600, height: 1000 })));
    view.dispatch(view.state.tr.setNodeMarkup(0, undefined, {
      ...view.state.doc.firstChild!.attrs, media: 8, src: "/media/8.png",
    }));
    view.dispatch(view.state.tr.setNodeMarkup(0, undefined, {
      ...view.state.doc.firstChild!.attrs, media: 9, src: "/media/9.png",
    }));
    const latest = canvas.getTree();
    await flush();
    expect(img().getAttribute("width")).toBe("1600");
    expect(img().getAttribute("height")).toBe("120");
    finishOld(mediaInfo(8, { width: 800, height: 500 }));
    await flush();
    expect(img().getAttribute("src")).toBe("/media/9.png");
    expect(img().getAttribute("width")).toBe("1600");
    expect(img().getAttribute("height")).toBe("120");
    expect(img().style.width).toBe("");
    expect(img().style.height).toBe("120px");
    expect(canvas.getTree()).toEqual(latest);
    canvas.destroy();
  });

  it("有媒体 ID 但媒体库查不到：进「找不到」态，能更换或删除区块", async () => {
    const { view, said, service } = setup({ media: 5, src: "/old.png" }, { items: {} });
    await flush();
    const figure = view.dom.querySelector<HTMLElement>("figure.npe-image")!;
    expect(service.calls).toContain("get:5");
    expect(figure.dataset.state).toBe("missing");
    expect(figure.textContent).toContain("图片找不到了，媒体库里已经删除。");
    click(figure, "删除区块");
    expect(view.state.doc.childCount).toBe(1);
    expect(said).toContain("已删除图片");
  });

  it("有媒体 ID 没有地址：从媒体库补地址而不把自然尺寸写成作者布局", async () => {
    const { view } = setup(
      { media: 9 },
      { items: { 9: mediaInfo(9, { width: 300, height: 200 }) } },
    );
    await flush();
    const node = view.state.doc.child(0);
    expect(node.attrs.src).toBe("/media/9.png");
    expect(node.attrs.width).toBeNull();
    expect(node.attrs.height).toBeNull();
    expect(view.dom.querySelector("figure.npe-image")!.getAttribute("data-state")).toBe("ready");
  });

  it("主动添加空说明后显示占位，回车从说明跳到后面新段落", () => {
    const { view, figure } = setup({ src: "/a.png" });
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect(figure.classList.contains("npe-empty")).toBe(true);
    expect(figure.getAttribute("data-placeholder")).toBe("添加说明文字");
    expect(figure.querySelector("figcaption")!.getAttribute("data-placeholder")).toBe(
      "添加说明文字",
    );
    expect(figure.classList.contains("npe-editing-image-caption")).toBe(false);
    expect(toggleImageCaption("img")(view.state, view.dispatch)).toBe(true);
    expect(figure.classList.contains("npe-editing-image-caption")).toBe(true);
    view.dispatch(view.state.tr.insertText("说明"));
    expect(undo(view.state, view.dispatch)).toBe(true);
    expect(view.state.doc.firstChild!.content.size).toBe(0);
    expect(figure.classList.contains("npe-editing-image-caption")).toBe(true);
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    expect(figure.classList.contains("npe-editing-image-caption")).toBe(true);
    expect(toggleImageCaption("img")(view.state, view.dispatch)).toBe(true);
    expect(figure.classList.contains("npe-editing-image-caption")).toBe(false);
    toggleImageCaption("img")(view.state, view.dispatch);
    view.dispatch(
      view.state.tr.setSelection(
        TextSelection.create(view.state.doc, view.state.doc.firstChild!.nodeSize + 1),
      ),
    );
    expect(figure.classList.contains("npe-editing-image-caption")).toBe(false);
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    expect(figure.classList.contains("npe-editing-image-caption")).toBe(false);
    toggleImageCaption("img")(view.state, view.dispatch);
    view.someProp("handleKeyDown", (f) =>
      f(view, new KeyboardEvent("keydown", { key: "Enter", bubbles: true })),
    );
    expect(view.state.doc.childCount).toBe(3);
    expect(view.state.doc.child(1).type.name).toBe("core_paragraph");
    expect(view.state.doc.child(1).textContent).toBe("");
    expect(view.state.selection.$from.parent).toBe(view.state.doc.child(1));
  });

  it("编辑已有说明时点图会选中整块", () => {
    const { view, figure } = setup({ src: "/a.png", caption: "图注" });
    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    figure
      .querySelector("img")!
      .dispatchEvent(new MouseEvent("mousedown", { bubbles: true, button: 0 }));
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect(view.state.selection.from).toBe(0);
  });
});

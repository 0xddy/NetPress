import { NodeSelection, TextSelection } from "prosemirror-state";
import { undo } from "prosemirror-history";
import { __ } from "@netpress/editor-sdk";
import { afterEach, describe, expect, it, vi } from "vitest";
import { fakeMediaService, mediaInfo, type FakeMediaOptions } from "../../media/testing";
import { CORE_BLOCKS } from "../../schema/definitions";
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
  it("空图按实际可用宽度切换灰图与可操作卡片，恢复宽度不丢上传入口", () => {
    let resize!: ResizeObserverCallback;
    vi.stubGlobal(
      "ResizeObserver",
      class {
        constructor(callback: ResizeObserverCallback) {
          resize = callback;
        }
        observe() {}
        disconnect() {}
      },
    );
    const { figure, canvas } = setup({ height: 77 });
    let width = 120;
    vi.spyOn(
      figure.querySelector<HTMLElement>(".npe-image__body")!,
      "getBoundingClientRect",
    ).mockImplementation(() => ({ width }) as DOMRect);
    try {
      resize([], {} as ResizeObserver);
      expect(figure.hasAttribute("data-empty-compact")).toBe(true);
      expect(figure.dataset.emptySize).toBe("small");
      expect(figure.querySelector(".npe-image-empty-placeholder")).not.toBeNull();
      width = 400;
      resize([], {} as ResizeObserver);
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
        resize([], {} as ResizeObserver);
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

  it("正常态：图 + 说明；有链接时右上角有角标", () => {
    const { figure } = setup({
      src: "/a.png",
      alt: "山",
      title: "山的标题",
      caption: "秦岭",
      link: "https://x",
    });
    expect(figure.dataset.state).toBe("ready");
    const img = figure.querySelector("img")!;
    expect(img.getAttribute("src")).toBe("/a.png");
    expect(img.alt).toBe("山");
    expect(img.title).toBe("山的标题");
    expect(figure.querySelector("img")!.getAttribute("title")).toBe("山的标题");
    expect(figure.querySelector("figcaption")!.textContent).toBe("秦岭");
    expect(figure.querySelector(".npe-image__link")!.getAttribute("title")).toBe("https://x");
    const old = { url: "/legacy.png", alt: "旧图", caption: "旧说明", pluginHint: "保留" };
    const legacy = setup(old);
    expect(legacy.figure.dataset.state).toBe("ready");
    expect(legacy.figure.querySelector("img")!.getAttribute("src")).toBe(old.url);
    expect(legacy.canvas.getTree().blocks[0]!.attrs).toEqual(old);
    const both = setup({ ...old, src: "/new.png" });
    expect(both.figure.querySelector("img")!.getAttribute("src")).toBe("/new.png");
  });

  it("选择图片：写进媒体 ID、地址和替代文本，不把固有尺寸当作作者布局", async () => {
    const { figure, view, said } = setup(
      {},
      { picks: [[mediaInfo(7, { alt: "七", width: 640, height: 480 })]] },
    );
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

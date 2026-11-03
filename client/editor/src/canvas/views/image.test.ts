import { NodeSelection, TextSelection } from "prosemirror-state";
import { afterEach, describe, expect, it } from "vitest";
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
  it("空态：虚线框里有「选择图片」与「上传」，没有说明", () => {
    const { figure } = setup({});
    expect(figure.dataset.state).toBe("empty");
    const box = figure.querySelector(".npe-ph")!;
    expect(box.textContent).toContain("图片");
    expect([...box.querySelectorAll("button")].map((b) => b.textContent)).toEqual([
      "选择图片",
      "上传",
    ]);
    expect(box.textContent).toContain("也可以把图片拖进来");
    expect(figure.querySelector("input[type=file]")).not.toBeNull();
  });

  it("没有选择器也不能上传：提示去检查器填地址", () => {
    const { figure } = setup({}, { canPick: false, canUpload: false });
    expect(figure.querySelectorAll(".npe-ph button")).toHaveLength(0);
    expect(figure.textContent).toContain("在右侧检查器里填图片地址");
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

  it("选择图片：选完写进媒体 ID、地址、尺寸，替代文本沿用媒体库的", async () => {
    const { figure, view, said } = setup(
      {},
      { picks: [[mediaInfo(7, { alt: "七", width: 640, height: 480 })]] },
    );
    click(figure, "选择图片");
    await flush();
    const node = view.state.doc.child(0);
    expect(node.attrs.media).toBe(7);
    expect(node.attrs.src).toBe("/media/7.png");
    expect(node.attrs.alt).toBe("七");
    expect(node.attrs.width).toBe(640);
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

  it("有媒体 ID 没有地址：从媒体库补上地址与尺寸", async () => {
    const { view } = setup(
      { media: 9 },
      { items: { 9: mediaInfo(9, { width: 300, height: 200 }) } },
    );
    await flush();
    const node = view.state.doc.child(0);
    expect(node.attrs.src).toBe("/media/9.png");
    expect(node.attrs.width).toBe(300);
    expect(view.dom.querySelector("figure.npe-image")!.getAttribute("data-state")).toBe("ready");
  });

  it("主动添加空说明后显示占位，回车从说明跳到后面新段落", () => {
    const { view, figure } = setup({ src: "/a.png" });
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    expect(figure.classList.contains("npe-empty")).toBe(true);
    expect(figure.getAttribute("data-placeholder")).toBe("写一句说明…");
    expect(figure.classList.contains("npe-editing-image-caption")).toBe(false);
    expect(toggleImageCaption("img")(view.state, view.dispatch)).toBe(true);
    expect(figure.classList.contains("npe-editing-image-caption")).toBe(true);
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

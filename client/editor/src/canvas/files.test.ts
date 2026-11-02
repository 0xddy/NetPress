import { NodeSelection, TextSelection } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { afterEach, describe, expect, it } from "vitest";
import { fakeMediaService } from "../media/testing";
import { CORE_BLOCKS } from "../schema/definitions";
import { nodeName } from "../schema/schema";
import { createCanvas } from "./create";
import { fileKind, filesPlugin, insertUploads, isEmptyMedia, uploadInto } from "./files";

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let hosts: HTMLElement[] = [];

function setup(media = fakeMediaService(), tree?: Parameters<typeof createCanvas>[1]["tree"]) {
  const host = document.createElement("div");
  document.body.appendChild(host);
  hosts.push(host);
  const said: string[] = [];
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    media,
    announce: (text) => said.push(text),
    tree: tree ?? { v: 1, blocks: [{ id: "p", type: "core/paragraph", attrs: { text: "文" } }] },
  });
  return { canvas, view: canvas.view, media, said };
}

afterEach(() => {
  for (const host of hosts) host.remove();
  hosts = [];
});

function png(name = "a.png") {
  return new File([new Uint8Array([1, 2, 3])], name, { type: "image/png" });
}

describe("文件拖入 / 粘贴上传", () => {
  it("引用内部不准新增图片时不启动上传，解除限制后仍在精确位置插入", async () => {
    const { canvas, view, media } = setup(fakeMediaService(), {
      v: 1,
      blocks: [
        {
          id: "quote",
          type: "core/quote",
          attrs: { allowedBlocks: ["core/paragraph"] },
          children: [{ id: "p", type: "core/paragraph", attrs: { text: "原文" } }],
        },
      ],
    });
    const before = view.state.doc;
    expect(insertUploads(view, [png()], 1, { media })).toBe(true);
    expect(view.state.doc).toBe(before);
    expect(media.calls).toEqual([]);
    view.dispatch(view.state.tr.setNodeAttribute(0, "allowedBlocks", null));
    expect(insertUploads(view, [png()], 1, { media })).toBe(true);
    await flush();
    expect(canvas.getTree().blocks[0]!.children!.map((block) => block.type)).toEqual([
      "core/image",
      "core/paragraph",
    ]);
    expect(media.calls).toContain("upload:a.png");
    canvas.destroy();
  });

  it("按 MIME 分图片 / 视频，其他不管", () => {
    expect(fileKind(png())).toBe("image");
    expect(fileKind(new File([], "v.mp4", { type: "video/mp4" }))).toBe("video");
    expect(fileKind(new File([], "d.pdf", { type: "application/pdf" }))).toBeNull();
  });

  it("插入新图片块并上传：成功后写进媒体 ID、地址与尺寸", async () => {
    const { view, said, media } = setup();
    expect(insertUploads(view, [png()], undefined, { media, announce: (t) => said.push(t) })).toBe(
      true,
    );
    const image = view.state.doc.child(1);
    expect(image.type.name).toBe(nodeName("core/image"));
    expect(view.state.selection).toBeInstanceOf(NodeSelection);
    await flush();
    const done = view.state.doc.child(1);
    expect(done.attrs.media).toBe(1001);
    expect(done.attrs.src).toBe("/media/a.png");
    expect(done.attrs.width).toBe(800);
    expect(said).toContain("正在上传…");
    expect(said).toContain("已上传 a.png");
  });

  it("上传失败：恢复空态并播报原因", async () => {
    const media = fakeMediaService({ upload: () => Promise.reject(new Error("太大了")) });
    const { view, said } = setup(media);
    insertUploads(view, [png()], undefined, { media, announce: (t) => said.push(t) });
    await flush();
    const image = view.state.doc.child(1);
    expect(image.attrs.media).toBeNull();
    expect(image.attrs.src).toBe("");
    expect(isEmptyMedia(image)).toBe(true);
    expect(said).toContain("太大了");
  });

  it("没有上传权限：不插块，只提示", () => {
    const media = fakeMediaService({ canUpload: false });
    const { view, said } = setup(media);
    expect(insertUploads(view, [png()], undefined, { media, announce: (t) => said.push(t) })).toBe(
      true,
    );
    expect(view.state.doc.childCount).toBe(1);
    expect(said).toEqual(["你没有上传媒体的权限"]);
  });

  it("上传进一个空图片块；视频文件不能进图片块", async () => {
    const media = fakeMediaService();
    const { view, said } = setup(media, {
      v: 1,
      blocks: [{ id: "img", type: "core/image" }],
    });
    expect(uploadInto(view, 0, new File([], "v.mp4", { type: "video/mp4" }), { media })).toBe(
      false,
    );
    expect(uploadInto(view, 0, png("b.png"), { media, announce: (t) => said.push(t) })).toBe(true);
    await flush();
    expect(view.state.doc.child(0).attrs.src).toBe("/media/b.png");
    expect(view.state.doc.child(0).attrs.id).toBe("img");
  });

  it("粘贴剪贴板里的图片文件：当前是空图片块就填进去，否则在后面插", async () => {
    const media = fakeMediaService();
    const { view, said } = setup(media, {
      v: 1,
      blocks: [{ id: "img", type: "core/image" }],
    });
    const plugin = filesPlugin({ media, announce: (t) => said.push(t) });
    const handlePaste = plugin.props.handlePaste!;
    const paste = (v: EditorView) =>
      handlePaste.call(
        plugin,
        v,
        {
          clipboardData: { files: [png("c.png")] },
          preventDefault() {},
        } as unknown as ClipboardEvent,
        null as never,
      );
    view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, 0)));
    expect(paste(view)).toBe(true);
    await flush();
    expect(view.state.doc.childCount).toBe(1);
    expect(view.state.doc.child(0).attrs.src).toBe("/media/c.png");

    view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, 1)));
    expect(paste(view)).toBe(true);
    await flush();
    expect(view.state.doc.childCount).toBe(2);
    expect(view.state.doc.child(1).attrs.src).toBe("/media/c.png");
  });

  it("剪贴板里没有媒体文件：交给别的粘贴处理", () => {
    const media = fakeMediaService();
    const { view } = setup(media);
    const plugin = filesPlugin({ media });
    expect(
      plugin.props.handlePaste!.call(
        plugin,
        view,
        { clipboardData: { files: [] } } as unknown as ClipboardEvent,
        null as never,
      ),
    ).toBe(false);
  });
});

// 从媒体窗口选图时把「附件显示设置」写进 core/image 的属性：
// 尺寸 → src / width / height / size，对齐 → align，链接到 → link。
import { afterEach, describe, expect, it } from "vitest";
import { fakeMediaService, mediaInfo, type FakeMediaOptions } from "../../media/testing";
import { imageAttrsFrom } from "../../media/service";
import { __ } from "@netpress/editor-sdk";
import { CORE_BLOCKS } from "../../schema/definitions";
import { createCanvas } from "../create";

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
let hosts: HTMLElement[] = [];

const PICKED = mediaInfo(7, {
  url: "/media/cover.webp",
  fileName: "cover.webp",
  mimeType: "image/webp",
  alt: "云海",
  width: 1600,
  height: 900,
  variants: {
    thumbnail: { url: "/media/cover-150x150.webp", width: 150, height: 150 },
    medium: { url: "/media/cover-300x169.webp", width: 300, height: 169 },
  },
  display: { align: "left", link: "file", linkUrl: "", size: "medium" },
});

function setup(media: FakeMediaOptions) {
  const host = document.createElement("div");
  document.body.appendChild(host);
  hosts.push(host);
  const canvas = createCanvas(host, {
    definitions: CORE_BLOCKS,
    media: fakeMediaService(media),
    announce: () => {},
    tree: { v: 1, blocks: [{ id: "img", type: "core/image", attrs: {} }] },
  });
  return { canvas, host };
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

describe("core/image 的 size 属性", () => {
  it("定义里有 size，缺省是 full", () => {
    const image = CORE_BLOCKS.find((definition) => definition.name === "core/image")!;
    expect(image.attributes["size"]).toEqual({
      type: "enum",
      title: "尺寸",
      values: ["thumbnail", "medium", "large", "full"],
      default: "full",
    });
  });
});

describe("imageAttrsFrom", () => {
  it("尺寸那一档的地址与宽高，对齐与链接到照面板", () => {
    expect(imageAttrsFrom(PICKED)).toEqual({
      media: 7,
      src: "/media/cover-300x169.webp",
      width: 300,
      height: 169,
      size: "medium",
      align: "left",
      link: "/media/cover.webp",
    });
  });

  it("自定义 URL 就是填的那个，全尺寸用原件", () => {
    expect(
      imageAttrsFrom({
        ...PICKED,
        display: { align: "none", link: "custom", linkUrl: "https://example.com/a", size: "full" },
      }),
    ).toEqual({
      media: 7,
      src: "/media/cover.webp",
      width: 1600,
      height: 900,
      size: "full",
      align: "none",
      link: "https://example.com/a",
    });
  });

  it("链接到「无」时 link 是空的", () => {
    const patch = imageAttrsFrom({
      ...PICKED,
      display: { align: "right", link: "none", linkUrl: "", size: "thumbnail" },
    });
    expect(patch).toMatchObject({ src: "/media/cover-150x150.webp", align: "right", link: "" });
  });

  it("没有「附件显示设置」（旧宿主）就只填地址与宽高", () => {
    const bare = { ...PICKED, display: undefined };
    expect(imageAttrsFrom(bare)).toEqual({
      media: 7,
      src: "/media/cover.webp",
      width: 1600,
      height: 900,
    });
  });
});

describe("图片节点视图选图", () => {
  it("「选择图片」后属性里有派生档地址、对齐与链接", async () => {
    const { canvas, host } = setup({ picks: [[PICKED]] });
    click(host, __("ImagePlaceholder.MediaLibrary"));
    await flush();

    const block = canvas.getTree().blocks[0]!;
    expect(block.attrs).toMatchObject({
      media: 7,
      src: "/media/cover-300x169.webp",
      size: "medium",
      align: "left",
      link: "/media/cover.webp",
      alt: "云海",
    });
    expect(canvas.view.state.doc.firstChild!.attrs.width).toBeNull();
    expect(canvas.view.state.doc.firstChild!.attrs.height).toBeNull();
  });
});

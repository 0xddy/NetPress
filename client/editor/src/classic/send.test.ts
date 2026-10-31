// 媒体窗口「插入至文章」的 HTML（照 WordPress 的 get_image_send_to_editor / get_image_tag / img_caption_shortcode）：
// 无链接无说明 / 有链接 / 有说明 / 有链接有说明四种，加上派生尺寸与非图片。
import { describe, expect, it } from "vitest";
import type { MediaChoice } from "@netpress/editor-sdk";
import { sendToEditor } from "./main";

const IMAGE: MediaChoice = {
  id: 7,
  url: "/media/2026/10/cover.webp",
  title: "云海",
  alt: "山顶的云海",
  caption: "",
  fileName: "cover.webp",
  mimeType: "image/webp",
  width: 1600,
  height: 900,
  variants: {
    thumbnail: { url: "/media/2026/10/cover-150x150.webp", width: 150, height: 150 },
    medium: { url: "/media/2026/10/cover-300x169.webp", width: 300, height: 169 },
  },
  align: "none",
  link: "none",
  linkUrl: "",
  size: "full",
};

describe("sendToEditor", () => {
  it("无链接无说明：img 带 alignnone size-full wp-image-{id}", () => {
    expect(sendToEditor(IMAGE)).toBe(
      '<img src="/media/2026/10/cover.webp" alt="山顶的云海" width="1600" height="900" class="alignnone size-full wp-image-7" />',
    );
  });

  it("尺寸选了派生档：地址与宽高都是那一档的，class 里是 size-{档名}", () => {
    expect(sendToEditor({ ...IMAGE, size: "medium", align: "left" })).toBe(
      '<img src="/media/2026/10/cover-300x169.webp" alt="山顶的云海" width="300" height="169" class="alignleft size-medium wp-image-7" />',
    );
  });

  it("记住的档这张图没有：退回原件", () => {
    expect(sendToEditor({ ...IMAGE, size: "large" })).toContain('src="/media/2026/10/cover.webp"');
  });

  it("链接到媒体文件：整体包 a，href 是原件地址（不是派生档）", () => {
    expect(sendToEditor({ ...IMAGE, size: "thumbnail", link: "file" })).toBe(
      '<a href="/media/2026/10/cover.webp"><img src="/media/2026/10/cover-150x150.webp" alt="山顶的云海" width="150" height="150" class="alignnone size-thumbnail wp-image-7" /></a>',
    );
  });

  it("链接到自定义 URL：href 是填的那个", () => {
    expect(
      sendToEditor({ ...IMAGE, link: "custom", linkUrl: "https://example.com/a?b=1&c=2" }),
    ).toContain('<a href="https://example.com/a?b=1&amp;c=2">');
    // 附件页面（post）：地址在 linkUrl 里
    expect(sendToEditor({ ...IMAGE, link: "post", linkUrl: "/attachment/cover" })).toContain(
      '<a href="/attachment/cover"><img ',
    );
  });

  it("有说明：figure 上带 wp-caption 与对齐，img 的 class 里没有对齐", () => {
    expect(sendToEditor({ ...IMAGE, align: "center", caption: "山顶的云海" })).toBe(
      '<figure id="attachment_7" aria-describedby="caption-attachment-7" style="width: 1600px" class="wp-caption aligncenter">' +
        '<img src="/media/2026/10/cover.webp" alt="山顶的云海" width="1600" height="900" class="size-full wp-image-7" />' +
        '<figcaption id="caption-attachment-7" class="wp-caption-text">山顶的云海</figcaption>' +
        "</figure>",
    );
  });

  it("有链接有说明：a 在 figure 里面包着 img", () => {
    const html = sendToEditor({ ...IMAGE, align: "right", caption: "云海", link: "file" });
    expect(html).toBe(
      '<figure id="attachment_7" aria-describedby="caption-attachment-7" style="width: 1600px" class="wp-caption alignright">' +
        '<a href="/media/2026/10/cover.webp"><img src="/media/2026/10/cover.webp" alt="山顶的云海" width="1600" height="900" class="size-full wp-image-7" /></a>' +
        '<figcaption id="caption-attachment-7" class="wp-caption-text">云海</figcaption>' +
        "</figure>",
    );
  });

  it("非图片：标题的链接", () => {
    expect(
      sendToEditor({
        id: 9,
        url: "/media/2026/10/note.pdf",
        title: "说明 <书>",
        mimeType: "application/pdf",
      }),
    ).toBe('<a href="/media/2026/10/note.pdf">说明 &lt;书&gt;</a>');
  });
});

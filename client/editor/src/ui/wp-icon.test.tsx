import { render } from "preact";
import { expect, it } from "vitest";
import { WpIcon } from "@netpress/editor-sdk";

it("WordPress 图标保留 SVG 填充规则，空心轮廓使用 evenodd", () => {
  const host = document.createElement("div");
  render(<WpIcon name="drafts" />, host);
  const path = host.querySelector("path")!;
  expect(path.getAttribute("fill-rule")).toBe("evenodd");
  expect(path.getAttribute("clip-rule")).toBe("evenodd");
  render(null, host);
});

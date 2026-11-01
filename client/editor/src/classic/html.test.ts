import { describe, expect, it } from "vitest";
import { autop, countWords, parseHtml, serializeHtml } from "./html";

describe("经典编辑器的 HTML 转换", () => {
  it("autop：空行分段、单换行成 br，块级元素原样", () => {
    expect(autop("第一段\n第二行\n\n第二段")).toBe("<p>第一段<br>\n第二行</p>\n<p>第二段</p>\n");
    expect(autop("前面<blockquote>引用\n\n两段</blockquote>后面")).toBe(
      "<p>前面</p>\n<blockquote>引用\n\n两段</blockquote>\n<p>后面</p>\n",
    );
  });

  it("代码视图的纯文字进可视化再回来不变", () => {
    const html = "第一段，<strong>加粗</strong>。\n\n第二段";
    expect(serializeHtml(parseHtml(html))).toBe(html);
  });

  it("标题、列表、对齐、更多标签往返", () => {
    const html =
      '<h2 class="has-text-align-center">标题</h2>\n\n<ul>\n<li>一</li>\n<li>二</li>\n</ul>\n\n<!--more-->\n\n<p class="has-text-align-right">靠右</p>';
    expect(serializeHtml(parseHtml(html))).toBe(html);
  });

  it("认不出的块（表格）原样保留", () => {
    const html = "<table><tbody><tr><td>格</td></tr></tbody></table>\n\n段落";
    expect(serializeHtml(parseHtml(html))).toBe(html);
  });

  it("段落内的阅读更多标记保留光标两侧的文字，原样 HTML 块内的注释也不丢失", () => {
    const html = '前文<!--more-->后文\n\n<div>原样<!--more-->内容</div>';
    const doc = parseHtml(html);
    expect(doc.firstChild?.child(1).type.name).toBe("more");
    expect(serializeHtml(doc)).toBe(html);
  });

  it("字数统计：去掉标签与空白后的字符数", () => {
    expect(countWords("<p>你好 world</p>\n<!--more-->")).toBe(7);
  });
});

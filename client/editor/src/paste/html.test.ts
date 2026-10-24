import { describe, expect, it } from "vitest";
import { cleanPastedHtml } from "./html";

// Word 粘出来的样子：head 里一堆私有 CSS，正文全是 MsoNormal / o:p / 行内 style，列表是带符号的段落
const WORD = `<html xmlns:o="urn:schemas-microsoft-com:office:office"><head><meta charset=windows-1252>
<style><!-- p.MsoNormal {margin:0cm} --></style></head><body lang=ZH-CN link=blue>
<div class=WordSection1><p class=MsoNormal style='text-align:justify'><span style='font-family:宋体'>第一段<o:p></o:p></span></p><p class=MsoNormal><b style='mso-bidi-font-weight:normal'><span>加粗</span></b><i>斜体</i><o:p></o:p></p><p class=MsoListParagraphCxSpFirst style='text-indent:-18.0pt;mso-list:l0 level1 lfo1'><span style='font-family:Symbol'>&#183;<span style='font:7.0pt "Times New Roman"'>&nbsp;&nbsp;&nbsp;&nbsp;</span></span>一项</p><p class=MsoListParagraphCxSpLast style='mso-list:l0 level1 lfo1'><span style='font-family:Symbol'>&#183;<span>&nbsp;&nbsp;</span></span>二项</p><p class=MsoNormal><o:p>&nbsp;</o:p></p></div></body></html>`;

// Google 文档粘出来的样子：外面一层 font-weight:normal 的 b，粗斜体全写在 span 的 style 里
const GOOGLE = `<meta charset="utf-8"><b style="font-weight:normal;" id="docs-internal-guid-abc"><p dir="ltr" style="line-height:1.38;margin-top:0pt"><span style="font-size:11pt;font-family:Arial;font-weight:700;">粗</span><span style="font-style:italic;">斜</span><span style="text-decoration:underline;">下划</span><span style="font-weight:400;">正常</span></p><ul style="margin-top:0"><li dir="ltr" style="list-style-type:disc"><p dir="ltr" style="line-height:1.38"><span style="font-weight:700">项</span></p></li></ul></b>`;

// 网页粘出来的样子：div / span 当排版壳子，坏链，&nbsp; 串，结尾的 <br>
const PAGE = `<div class="post"><div class="row"><span class="t">文字 <b>粗</b></span></div><div><p id="x" lang="en">段落 <a href="javascript:alert(1)">坏链</a> <a href="/good" class="u" title="去">好链</a></p></div><p>a&nbsp;&nbsp;&nbsp;b</p><p>行<br><br></p><!-- 注释 --><script>bad()</script></div>`;

describe("清洗粘贴来的 HTML", () => {
  it("Word：抹掉 Mso 类名、o:p 与行内 style，b / i 变语义标签，空段落删掉", () => {
    const html = cleanPastedHtml(WORD);
    expect(html).toContain("<p>第一段</p>");
    expect(html).toContain("<p><strong>加粗</strong><em>斜体</em></p>");
    expect(html).not.toContain("Mso");
    expect(html).not.toContain("o:p");
    expect(html).not.toContain("style=");
    expect(html).not.toContain("class=");
    expect(html).not.toContain("<p></p>");
    expect(html).not.toContain("MsoNormal");
  });

  it("Word：带符号的列表段落变成真列表，符号本身不留在文字里", () => {
    const html = cleanPastedHtml(WORD);
    expect(html).toContain("<ul><li>一项</li><li>二项</li></ul>");
    expect(html).not.toContain("·");
  });

  it("Word：编号段落变成 ol，起始号码留在 start 上", () => {
    const html = cleanPastedHtml(
      `<p class=MsoListParagraph style='mso-list:l0 level1 lfo1'><span>3.<span>&nbsp;</span></span>丙</p>` +
        `<p class=MsoListParagraph style='mso-list:l0 level1 lfo1'><span>4.<span>&nbsp;</span></span>丁</p>`,
    );
    expect(html).toBe(`<ol start="3"><li>丙</li><li>丁</li></ol>`);
  });

  it("Google 文档：外层 font-weight:normal 的 b 只是壳子，style 里的粗斜体变标记标签", () => {
    const html = cleanPastedHtml(GOOGLE);
    expect(html).toContain("<strong>粗</strong>");
    expect(html).toContain("<em>斜</em>");
    expect(html).toContain("<u>下划</u>");
    expect(html).toContain("正常");
    expect(html).not.toContain("<strong>正常</strong>");
    expect(html).not.toMatch(/^<strong>/);
    // 列表项里的段落拍平
    expect(html).toContain("<ul><li><strong>项</strong></li></ul>");
  });

  it("网页：无语义的壳子剥掉，只装行内的 div 当段落", () => {
    expect(cleanPastedHtml(PAGE)).toBe(
      `<p>文字 <strong>粗</strong></p><p>段落 <a>坏链</a> <a href="/good" title="去">好链</a></p><p>a b</p><p>行</p>`,
    );
  });

  it("只留 a 的 href / title、img 的 src / alt，危险协议的地址删掉", () => {
    expect(cleanPastedHtml(`<p><img src="/a.png" alt="图" width="20" class="c"></p>`)).toBe(
      `<p><img src="/a.png" alt="图"></p>`,
    );
    expect(cleanPastedHtml(`<p><img src="vbscript:x" alt=""></p>`)).toBe(`<p><img alt=""></p>`);
    expect(cleanPastedHtml(`<p><a href="https://x.test/a?b=1&amp;c=2">x</a></p>`)).toBe(
      `<p><a href="https://x.test/a?b=1&amp;c=2">x</a></p>`,
    );
  });

  it("b / i / strike 换成 strong / em / s", () => {
    expect(cleanPastedHtml("<p><b>粗</b><i>斜</i><strike>删</strike></p>")).toBe(
      "<p><strong>粗</strong><em>斜</em><s>删</s></p>",
    );
  });

  it("&nbsp; 串收成空格，单个 nbsp 留着", () => {
    expect(cleanPastedHtml("<p>a&nbsp;&nbsp;b&nbsp;c</p>")).toBe("<p>a b&nbsp;c</p>");
  });

  it("列表项里的多个段落拍平成一行，中间补 br", () => {
    expect(cleanPastedHtml("<ul><li><p>一</p><p>二</p></li></ul>")).toBe(
      "<ul><li>一<br>二</li></ul>",
    );
  });

  it("空列表与空输入", () => {
    expect(cleanPastedHtml("<ul>\n</ul>")).toBe("");
    expect(cleanPastedHtml("")).toBe("");
    expect(cleanPastedHtml("   ")).toBe("");
  });

  it("注释、script、style 不留", () => {
    expect(
      cleanPastedHtml("<p>x<!-- c --></p><style>p{color:red}</style><script>x()</script>"),
    ).toBe("<p>x</p>");
  });
});

// 行内 HTML 清洗的测试（jsdom）。
import { describe, expect, it } from "vitest";

import { sanitizeInline, textToInline } from "./sanitize";

describe("sanitizeInline", () => {
  it("留下 strong / em / a / code / br", () => {
    expect(sanitizeInline('<strong>粗</strong><em>斜</em><code>码</code><br><a href="/a">链</a>')).toBe(
      '<strong>粗</strong><em>斜</em><code>码</code><br><a href="/a">链</a>',
    );
  });

  it("别的标签脱壳，只留文字", () => {
    expect(sanitizeInline('<span class="x">文</span>')).toBe("文");
    expect(sanitizeInline("<b>粗</b><i>斜</i>")).toBe("粗斜");
    expect(sanitizeInline("<h2>标题</h2><p>段</p>")).toBe("标题 段");
    expect(sanitizeInline("<div>一<span>二<strong>三</strong></span></div>")).toBe("一二<strong>三</strong>");
  });

  it("script / style 连里面的东西一起扔", () => {
    expect(sanitizeInline("前<script>alert(1)</script>后")).toBe("前后");
    expect(sanitizeInline("前<style>.a{color:red}</style>后")).toBe("前后");
    expect(sanitizeInline("<iframe src='x'></iframe>只剩这句")).toBe("只剩这句");
  });

  it("留下的标签不带属性", () => {
    expect(sanitizeInline('<strong class="x" style="color:red" onclick="x()">粗</strong>')).toBe("<strong>粗</strong>");
  });

  it("a 只留 href 与 title，协议受限", () => {
    expect(sanitizeInline('<a href="https://例子.test/a" title="说明" target="_blank" rel="x">链</a>')).toBe(
      '<a href="https://例子.test/a" title="说明">链</a>',
    );
    expect(sanitizeInline('<a href="/posts/1">内链</a>')).toBe('<a href="/posts/1">内链</a>');
    expect(sanitizeInline('<a href="mailto:a@b.test">信</a>')).toBe('<a href="mailto:a@b.test">信</a>');
    expect(sanitizeInline('<a href="javascript:alert(1)">坏</a>')).toBe("<a>坏</a>");
    expect(sanitizeInline('<a href="data:text/html,x">坏</a>')).toBe("<a>坏</a>");
  });

  it("注释扔掉，换行与连续空白并成一个空格", () => {
    expect(sanitizeInline("前<!-- 注释 -->后")).toBe("前后");
    expect(sanitizeInline("一\n\n二   三")).toBe("一 二 三");
  });

  it("空输入给空串", () => {
    expect(sanitizeInline("")).toBe("");
    expect(sanitizeInline("   ")).toBe("");
  });
});

describe("textToInline", () => {
  it("转义，换行并成空格", () => {
    expect(textToInline("a < b & c > d")).toBe("a &lt; b &amp; c &gt; d");
    expect(textToInline("一\n二")).toBe("一 二");
  });
});

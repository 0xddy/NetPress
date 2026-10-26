using NetPress.Theming.Liquid;

namespace NetPress.Content.Tests;

/// <summary>画布样式表的选择器改写（38 决定 4）：根元素换成作用域、复合根选择器、@ 规则、注释与括号里的逗号、字符串里的花括号。</summary>
public sealed class CssScopeTests
{
    [Fact]
    public void 选择器改写到作用域之下()
    {
        // —— 步骤：根元素换成作用域，其他做后代 ——
        var css = "body{color:red}\nh1,h2{margin:0}\n.has-x-color{color:var(--np-color-x)}\n:root{--np-a:1}\nhtml body p{font-size:1rem}\n*{box-sizing:border-box}";
        Assert.Equal(
            ".npe-canvas{color:red}\n.npe-canvas h1,.npe-canvas h2{margin:0}\n.npe-canvas .has-x-color{color:var(--np-color-x)}\n.npe-canvas{--np-a:1}\n.npe-canvas p{font-size:1rem}\n.npe-canvas *{box-sizing:border-box}\n",
            CssScope.Scope(css, ".npe-canvas"));

        // —— 步骤：复合根选择器保留后面的部分 ——
        Assert.Equal(".npe-canvas.dark a{color:#fff}\n", CssScope.Scope("body.dark a{color:#fff}", ".npe-canvas"));
        Assert.Equal(".npe-canvas>p{margin:0}\n", CssScope.Scope("body>p{margin:0}", ".npe-canvas"));
        Assert.Equal(".npe-canvas .body-copy{margin:0}\n", CssScope.Scope(".body-copy{margin:0}", ".npe-canvas"));

        // —— 步骤：@media 递归改写，字体与动画原样 ——
        var atRules = "@media (min-width:600px){p{margin:0}body{padding:1rem}}\n@font-face{font-family:X;src:url(a.woff2)}\n@keyframes spin{from{opacity:0}to{opacity:1}}\n@import url(x.css);";
        var scoped = CssScope.Scope(atRules, ".s");
        Assert.Contains("@media (min-width:600px){\n.s p{margin:0}\n.s{padding:1rem}\n}\n", scoped, StringComparison.Ordinal);
        Assert.Contains("@font-face{font-family:X;src:url(a.woff2)}\n", scoped, StringComparison.Ordinal);
        Assert.Contains("@keyframes spin{from{opacity:0}to{opacity:1}}\n", scoped, StringComparison.Ordinal);
        Assert.Contains("@import url(x.css);\n", scoped, StringComparison.Ordinal);

        // —— 步骤：注释去掉，括号里的逗号不拆 ——
        Assert.Equal(".s a:is(.x, .y),.s b{color:red}\n", CssScope.Scope("/* 说明 */ a:is(.x, .y), b{color:red}", ".s"));

        // —— 步骤：字符串里的花括号不算 ——
        Assert.Equal(".s p::before{content:\"{\"}\n.s q{x:1}\n", CssScope.Scope("p::before{content:\"{\"}q{x:1}", ".s"));
    }
}

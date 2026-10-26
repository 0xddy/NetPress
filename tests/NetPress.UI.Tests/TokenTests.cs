namespace NetPress.UI.Tests;

/// <summary>设计令牌的查询入口（NpTokens）：名字来自 semantic.css 顶层 :root 并按源文件顺序，值逐层展开到色板，媒体查询里的覆盖不算，不存在的令牌给空。</summary>
public sealed class TokenTests
{
    [Fact]
    public void 名字写法与解析后的值()
    {
        // —— 步骤：名字是语义令牌按源文件顺序 ——
        Assert.Contains("--npa-accent", NpTokens.Names);
        Assert.Contains("--npa-text-body", NpTokens.Names);
        Assert.DoesNotContain("--npa-gray-700", NpTokens.Names);
        Assert.Equal("--npa-bg", NpTokens.Names[0]);
        Assert.Equal(NpTokens.Names.Count, NpTokens.Names.Distinct(StringComparer.Ordinal).Count());

        // —— 步骤：写法与解析后的值 ——
        Assert.Equal("var(--npa-gray-700)", NpTokens.Find("--npa-text-body"));
        Assert.Equal("#3C434A", NpTokens.Resolve("--npa-text-body"));
        Assert.Equal("#3858E9", NpTokens.Resolve("--npa-accent"));
        Assert.Equal("#3858E9", NpTokens.Find("--npa-blue-500"));
        Assert.Equal("13px", NpTokens.Resolve("--npa-fs-md"));
        Assert.Equal("0 0 0 1.5px #3858E9", NpTokens.Resolve("--npa-focus-shadow"));

        // —— 步骤：媒体查询里的覆盖与不存在的令牌 ——
        Assert.Equal("32px", NpTokens.Resolve("--npa-adminbar-h"));
        Assert.Equal("32px", NpTokens.Resolve("--npa-topbar-h"));
        Assert.Null(NpTokens.Resolve("--npa-no-such-token"));
        Assert.Null(NpTokens.Find(null));
    }
}

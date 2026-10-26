using NetPress.Plugins;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Plugins;

/// <summary>版本约束：常见写法翻译成 NuGet 区间后按预期匹配、不支持的写法被拒绝、翻译结果就是 NuGet 区间、清单校验约束写法。</summary>
public sealed class VersionConstraintTests
{
    [Theory]
    [InlineData("*", "0.0.1", true)]
    [InlineData("", "9.9.9", true)]
    [InlineData("^1.2.3", "1.2.3", true)]
    [InlineData("^1.2.3", "1.9.0", true)]
    [InlineData("^1.2.3", "2.0.0", false)]
    [InlineData("^1.2.3", "1.2.2", false)]
    [InlineData("^0.2.3", "0.2.9", true)]
    [InlineData("^0.2.3", "0.3.0", false)]
    [InlineData("^0.0.3", "0.0.3", true)]
    [InlineData("^0.0.3", "0.0.4", false)]
    [InlineData("^1", "1.5.0", true)]
    [InlineData("^1", "2.0.0", false)]
    [InlineData("~1.2.3", "1.2.9", true)]
    [InlineData("~1.2.3", "1.3.0", false)]
    [InlineData("~1.2", "1.2.0", true)]
    [InlineData("~1", "1.9.9", true)]
    [InlineData("~1", "2.0.0", false)]
    [InlineData("1.x", "1.7.0", true)]
    [InlineData("1.x", "2.0.0", false)]
    [InlineData("1.2.x", "1.2.5", true)]
    [InlineData("1.2.x", "1.3.0", false)]
    [InlineData(">=1.0.0 <2.0.0", "1.0.0", true)]
    [InlineData(">=1.0.0 <2.0.0", "1.99.0", true)]
    [InlineData(">=1.0.0 <2.0.0", "2.0.0", false)]
    [InlineData(">=1.0.0 <2.0.0", "0.9.0", false)]
    [InlineData(">1.0.0", "1.0.0", false)]
    [InlineData(">1.0.0", "1.0.1", true)]
    [InlineData("<=1.0.0", "1.0.0", true)]
    [InlineData("<=1.0.0", "1.0.1", false)]
    [InlineData("1.2.0", "1.2.0", true)]
    [InlineData("1.2.0", "1.2.1", false)]
    [InlineData("=1.2.0", "1.2.0", true)]
    [InlineData("[1.0,2.0)", "1.5.0", true)]
    [InlineData("[1.0,2.0)", "2.0.0", false)]
    [InlineData(">=0.1.0", "0.1.0", true)]
    [InlineData(">=0.1.0", "0.1.0-preview.0.5", true)]
    [InlineData("^0.1.0", "0.1.0-preview.0.5", true)]
    [InlineData("<2.0.0", "2.0.0-preview.1", false)]
    [InlineData(">=1.0.0 <2.0.0", "1.5.0-rc.1", true)]
    [InlineData(">=1.0.0-beta.1", "1.0.0-beta.2", true)]
    [InlineData(">=1.0.0-beta.1", "1.0.0-alpha.1", false)]
    [InlineData("[1.0.0-beta, 2.0.0)", "1.0.0-alpha", false)]
    public void 常见写法翻译成区间后按预期匹配(string constraint, string version, bool expected)
    {
        var range = VersionConstraint.Parse(constraint);

        Assert.Equal(expected, VersionConstraint.Satisfies(range, SemanticVersion.Parse(version)));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData(">=")]
    [InlineData("1.2.3.4")]
    [InlineData(">=2.0.0 <1.0.0")]
    [InlineData("^1 || ^2")]
    [InlineData("1.x.3")]
    public void 不支持的写法被拒绝(string constraint)
    {
        Assert.False(VersionConstraint.TryParse(constraint, out _));
        Assert.Throws<FormatException>(() => VersionConstraint.Parse(constraint));
    }

    [Fact]
    public void 翻译结果是NuGet区间且清单校验约束写法()
    {
        // —— 步骤：翻译结果是 NuGet 区间 ——
        var range = VersionConstraint.Parse("^1.2.3");

        Assert.Equal("[1.2.3, 2.0.0)", range.ToString());
        Assert.Equal("[1.2.3, 1.3.0)", VersionConstraint.Parse("~1.2.3").ToString());
        Assert.Equal("[1.0.0, 2.0.0)", VersionConstraint.Parse(">=1.0.0 <2.0.0").ToString());
        Assert.Equal("[1.2.0, 1.2.0]", VersionConstraint.Parse("1.2.0").ToString());

        // —— 步骤：清单校验约束写法 ——
        var ex = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""
            { "id": "acme.sample", "name": "x", "version": "1.0.0", "assembly": "x.dll", "requires": { "netpress": "latest" }, "dependencies": { "acme.other": "^^1" } }
            """));

        Assert.Equal(2, ex.Errors.Count);
        Assert.All(ex.Errors, static e => Assert.Contains("版本约束", e, StringComparison.Ordinal));
    }
}

using NetPress.Shells;
using NetPress.Testing;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>站点描述的值类型：插件引用的字符串形式、描述是不可变记录；测试夹具提供可控时钟。</summary>
public sealed class ShellDescriptorTests
{
    [Fact]
    public async Task 插件引用的字符串形式_描述是不可变记录_夹具提供可控时钟()
    {
        // —— 步骤：插件引用的字符串形式 ——
        var reference = new PluginRef("acme.events", SemanticVersion.Parse("1.2.0"));

        Assert.Equal("acme.events@1.2.0", reference.ToString());

        // —— 步骤：描述是不可变记录 ——
        var descriptor = new ShellDescriptor
        {
            Version = 7,
            Plugins = [new("netpress.posts", SemanticVersion.Parse("0.1.0"))],
            Theme = "aurora",
        };

        var next = descriptor with { Version = 8 };

        Assert.Equal(7, descriptor.Version);
        Assert.Equal(8, next.Version);
        Assert.Same(descriptor.Plugins, next.Plugins);

        // —— 步骤：测试夹具提供可控时钟 ——
        await using var fixture = new ShellFixture();

        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), fixture.Clock.GetUtcNow());

        fixture.Clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.Zero), fixture.Clock.GetUtcNow());
    }
}

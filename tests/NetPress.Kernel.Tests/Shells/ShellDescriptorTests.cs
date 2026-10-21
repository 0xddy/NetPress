using NetPress.Shells;
using NetPress.Testing;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Shells;

public sealed class ShellDescriptorTests
{
    [Fact]
    public void 插件引用的字符串形式()
    {
        var reference = new PluginRef("acme.events", SemanticVersion.Parse("1.2.0"));

        Assert.Equal("acme.events@1.2.0", reference.ToString());
    }

    [Fact]
    public void 描述是不可变记录()
    {
        var descriptor = new ShellDescriptor
        {
            SiteId = 1,
            Version = 7,
            Plugins = [new("netpress.posts", SemanticVersion.Parse("0.1.0"))],
            Theme = "aurora",
        };

        var next = descriptor with { Version = 8 };

        Assert.Equal(7, descriptor.Version);
        Assert.Equal(8, next.Version);
        Assert.Same(descriptor.Plugins, next.Plugins);
    }

    [Fact]
    public async Task 测试夹具提供可控时钟()
    {
        await using var fixture = new ShellFixture();

        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), fixture.Clock.GetUtcNow());

        fixture.Clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.Zero), fixture.Clock.GetUtcNow());
    }
}

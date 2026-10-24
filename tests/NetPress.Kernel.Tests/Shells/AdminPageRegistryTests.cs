using NetPress.Admin;
using NetPress.Kernel.Admin;
using NetPress.Kernel.Shells;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>JS 应用页注册表（<c>shell.Admin.Pages</c>）：地址校验、唯一、末尾斜杠归一、按插件记名、冻结后只读。</summary>
public sealed class AdminPageRegistryTests
{
    private static AdminModulePage Page(string url) => new() { Url = url, Title = "看板", Module = "admin/board.js" };

    [Fact]
    public void 按地址查找忽略大小写与末尾斜杠()
    {
        var registry = new AdminPageRegistry();

        registry.Module("/admin/acme/board/", "看板", "admin/board.js");

        Assert.Equal("/admin/acme/board", registry.All[0].Url);
        Assert.NotNull(registry.Find("/admin/acme/board"));
        Assert.NotNull(registry.Find("/admin/acme/board/"));
        Assert.NotNull(registry.Find("/ADMIN/acme/board"));
        Assert.Null(registry.Find("/admin/acme/boards"));
    }

    [Fact]
    public void 同一个地址登记两次报错()
    {
        var registry = new AdminPageRegistry();
        registry.Module(Page("/admin/acme/board"));

        var error = Assert.Throws<InvalidOperationException>(() => registry.Module(Page("/admin/acme/board")));

        Assert.Contains("netpress", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/acme/board")]
    [InlineData("/admin")]
    [InlineData("/admin/Acme/Board")]
    [InlineData("/admin/acme board")]
    [InlineData("")]
    public void 地址不在admin下或有大写时报错(string url)
    {
        var registry = new AdminPageRegistry();

        Assert.Throws<ArgumentException>(() => registry.Module(Page(url)));
    }

    [Fact]
    public void 没有模块地址或标题时报错()
    {
        var registry = new AdminPageRegistry();

        Assert.Throws<ArgumentException>(() => registry.Module(new AdminModulePage { Url = "/admin/acme/board", Title = "看板", Module = " " }));
        Assert.Throws<ArgumentException>(() => registry.Module(new AdminModulePage { Url = "/admin/acme/board", Title = "", Module = "admin/board.js" }));
    }

    [Fact]
    public void 插件视角登记的页面记在插件名下()
    {
        var registry = new AdminPageRegistry();
        var plugin = new PluginContext("acme.events", SemanticVersion.Parse("1.2.0"), "/plugins/acme.events", IsBuiltIn: false);

        var view = (IAdminPageRegistry)registry.ForPlugin(plugin);
        view.Module("/admin/acme/board", "看板", "admin/board.js", capability: "site:settings");
        registry.Module("/admin/core/board", "核心看板", "/_content/NetPress.Admin/board.js");

        Assert.Equal("acme.events", registry.Find("/admin/acme/board")!.PluginId);
        Assert.Equal(["site:settings"], registry.Find("/admin/acme/board")!.Capabilities);
        Assert.Equal(RegistrySet.CorePluginId, registry.Find("/admin/core/board")!.PluginId);
        Assert.Equal(2, registry.All.Count);
    }

    [Fact]
    public void 冻结后不能再登记()
    {
        var registry = new AdminPageRegistry();
        registry.Module(Page("/admin/acme/board"));
        registry.Freeze();

        Assert.True(registry.IsFrozen);
        Assert.Throws<InvalidOperationException>(() => registry.Module(Page("/admin/acme/other")));
    }
}

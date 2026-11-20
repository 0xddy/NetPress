using NetPress.Admin;
using NetPress.Kernel.Admin;
using NetPress.Kernel.Shells;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>JS 应用页注册表（<c>shell.Admin.Pages</c>）：按地址查找忽略大小写与末尾斜杠、同一地址登记两次报错、缺模块地址或标题报错、按插件记名、冻结后只读；地址校验。</summary>
public sealed class AdminPageRegistryTests
{
    private static AdminModulePage Page(string url) => new() { Url = url, Title = "看板", Module = "admin/board.js" };

    [Fact]
    public void 登记查找唯一按插件记名与冻结()
    {
        // —— 步骤：按地址查找忽略大小写与末尾斜杠 ——
        var registry = new AdminPageRegistry();

        registry.Module("/admin/acme/board/", "看板", "admin/board.js");

        Assert.Equal("/admin/acme/board", registry.All[0].Url);
        Assert.NotNull(registry.Find("/admin/acme/board"));
        Assert.NotNull(registry.Find("/admin/acme/board/"));
        Assert.NotNull(registry.Find("/ADMIN/acme/board"));
        Assert.Null(registry.Find("/admin/acme/boards"));

        // —— 步骤：同一个地址登记两次报错 ——
        var error = Assert.Throws<InvalidOperationException>(() => registry.Module(Page("/admin/acme/board")));

        Assert.Contains("netpress", error.Message, StringComparison.Ordinal);

        // —— 步骤：没有模块地址或标题时报错 ——
        Assert.Throws<ArgumentException>(() => registry.Module(new AdminModulePage { Url = "/admin/acme/other", Title = "看板", Module = " " }));
        Assert.Throws<ArgumentException>(() => registry.Module(new AdminModulePage { Url = "/admin/acme/other", Title = "", Module = "admin/board.js" }));

        // —— 步骤：插件视角登记的页面记在插件名下，核心的记在核心名下 ——
        var scoped = new AdminPageRegistry();
        var plugin = new PluginContext("acme.events", SemanticVersion.Parse("1.2.0"), "/plugins/acme.events", IsBuiltIn: false);

        var view = (IAdminPageRegistry)scoped.ForPlugin(plugin);
        view.Module("/admin/acme/board", "看板", "admin/board.js", capability: "site:settings");
        scoped.Module("/admin/core/board", "核心看板", "/_content/NetPress.Admin/board.js");

        Assert.Equal("acme.events", scoped.Find("/admin/acme/board")!.PluginId);
        Assert.Equal(["site:settings"], scoped.Find("/admin/acme/board")!.Capabilities);
        Assert.Equal(RegistrySet.CorePluginId, scoped.Find("/admin/core/board")!.PluginId);
        Assert.Equal(2, scoped.All.Count);

        // —— 步骤：冻结后不能再登记 ——
        scoped.Freeze();

        Assert.True(scoped.IsFrozen);
        Assert.Throws<InvalidOperationException>(() => scoped.Module(Page("/admin/acme/other")));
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
    public void 别名只指向规范页面且不能占用分组入口()
    {
        var registry = new AdminPageRegistry();
        var group = new AdminSettingsGroup("/admin/shared", "共享设置");
        registry.Module(Page(group.Url + "/first") with { SettingsGroup = group, Aliases = ["/admin/legacy"] });
        Assert.Same(Assert.Single(registry.All), registry.Find("/admin/legacy/"));
        Assert.Throws<InvalidOperationException>(() => registry.Module(Page("/admin/second") with { Aliases = ["/admin/unused", "/admin/legacy"] }));
        Assert.Null(registry.Find("/admin/unused"));
        Assert.Throws<InvalidOperationException>(() => registry.Module(Page(group.Url)));
        Assert.Throws<ArgumentException>(() => registry.Module(Page("/admin/other") with { SettingsGroup = group }));
    }
}

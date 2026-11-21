using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Tests.Shells;

namespace NetPress.Kernel.Tests.Plugins;

/// <summary>
/// 插件目录：类型插件的合成清单、没有嵌入清单的程序集不是内置模块；开发目录可以是插件目录也可以是父目录、问题不阻止其他插件、
/// 开发副本优先于内置模块；共享程序集白名单。
/// </summary>
public sealed class PluginCatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "netpress-tests", Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void 类型插件的合成清单_没有嵌入清单的程序集不是内置模块()
    {
        // —— 步骤：类型插件的合成清单 ——
        var descriptor = TypePluginSource.Describe(typeof(AlphaPlugin));

        Assert.Equal("netpress.tests.alpha-plugin", descriptor.Id);
        Assert.Equal(PluginOrigin.BuiltIn, descriptor.Origin);
        Assert.Same(typeof(AlphaPlugin), descriptor.EntryType);
        Assert.Same(typeof(AlphaPlugin).Assembly, descriptor.Assembly);
        Assert.Equal("NetPress.Kernel.Tests.dll", descriptor.Manifest.Assembly);

        // —— 步骤：没有嵌入清单的程序集不是内置模块 ——
        var ex = Assert.Throws<PluginLoadException>(() => AssemblyPluginSource.Describe(typeof(PluginCatalogTests).Assembly));

        Assert.Contains("没有嵌入 plugin.json", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 开发目录的问题不阻止其他插件_开发副本优先于内置模块()
    {
        // —— 步骤：开发目录可以是插件目录也可以是父目录，问题不阻止其他插件 ——
        var parent = Path.Combine(_root, "plugins");
        var good = Path.Combine(parent, "acme.good");
        var unbuilt = Path.Combine(parent, "acme.unbuilt");
        var broken = Path.Combine(parent, "acme.broken");
        Directory.CreateDirectory(good);
        Directory.CreateDirectory(unbuilt);
        Directory.CreateDirectory(broken);
        await File.WriteAllTextAsync(Path.Combine(good, "plugin.json"), """{ "id": "acme.good", "name": "好", "version": "1.2.0", "assembly": "Acme.Good.dll" }""", Ct);
        await File.WriteAllBytesAsync(Path.Combine(good, "Acme.Good.dll"), [0], Ct);
        await File.WriteAllTextAsync(Path.Combine(unbuilt, "plugin.json"), """{ "id": "acme.unbuilt", "name": "x", "version": "1.0.0", "assembly": "Acme.Unbuilt.dll" }""", Ct);
        await File.WriteAllTextAsync(Path.Combine(broken, "plugin.json"), """{ "id": "Bad Id" }""", Ct);

        var options = Options.Create(new PluginOptions());
        options.Value.DevPaths.Add(parent);
        options.Value.DevPaths.Add(good);
        options.Value.DevPaths.Add(Path.Combine(_root, "missing"));
        using var catalog = new PluginCatalog([new DirectoryPluginSource(options, NullLogger<DirectoryPluginSource>.Instance)], NullLogger<PluginCatalog>.Instance);

        await catalog.RefreshAsync(Ct);

        Assert.Equal(["acme.good", "acme.good"], catalog.Plugins.Select(static p => p.Id));
        Assert.Equal(3, catalog.Problems.Count);
        Assert.Contains(catalog.Problems, static p => p.Message.Contains("可能还没有编译", StringComparison.Ordinal));
        Assert.Contains(catalog.Problems, static p => p.Path.EndsWith("acme.broken", StringComparison.Ordinal));
        Assert.Contains(catalog.Problems, static p => p.Message == "开发目录不存在");
        var found = Assert.Single(catalog.Find("acme.good").DistinctBy(static p => p.Directory));
        Assert.Equal(PluginOrigin.Development, found.Origin);
        Assert.Empty(catalog.Find("acme.unbuilt"));

        // —— 步骤：开发副本优先于内置模块 ——
        var dev = Path.Combine(_root, "dev");
        Directory.CreateDirectory(dev);
        await File.WriteAllTextAsync(Path.Combine(dev, "plugin.json"), """{ "id": "netpress.tests.alpha-plugin", "name": "开发副本", "version": "1.0.0", "assembly": "Alpha.dll" }""", Ct);
        await File.WriteAllBytesAsync(Path.Combine(dev, "Alpha.dll"), [0], Ct);
        var shadowing = Options.Create(new PluginOptions());
        shadowing.Value.DevPaths.Add(dev);
        using var mixed = new PluginCatalog(
            [new TypePluginSource([typeof(AlphaPlugin)]), new DirectoryPluginSource(shadowing, NullLogger<DirectoryPluginSource>.Instance)],
            NullLogger<PluginCatalog>.Instance);

        await mixed.RefreshAsync(Ct);

        var candidates = mixed.Find("netpress.tests.alpha-plugin");
        Assert.Equal([PluginOrigin.Development, PluginOrigin.BuiltIn], candidates.Select(static c => c.Origin));
    }

    [Theory]
    [InlineData("NetPress.Sdk", true)]
    [InlineData("NetPress.Sdk.Data", true)]
    [InlineData("NetPress.Kernel", false)]
    [InlineData("Microsoft.AspNetCore.Components", true)]
    [InlineData("Microsoft.AspNetCore.OutputCaching", true)]
    [InlineData("Microsoft.AspNetCore.OutputCaching.StackExchangeRedis", false)]
    [InlineData("Microsoft.Extensions.Caching.Abstractions", true)]
    [InlineData("Microsoft.Extensions.Caching.Hybrid", true)]
    [InlineData("Microsoft.Extensions.Caching.StackExchangeRedis", false)]
    [InlineData("Microsoft.EntityFrameworkCore.Sqlite", true)]
    [InlineData("SQLitePCLRaw.core", true)]
    [InlineData("Npgsql", true)]
    [InlineData("System.Text.Json", true)]
    [InlineData("System.IO.Hashing", false)]
    [InlineData("System.ClientModel", false)]
    [InlineData("Fluid.ViewEngine", true)]
    [InlineData("Newtonsoft.Json", false)]
    [InlineData("Ical.Net", false)]
    [InlineData("SystemX", false)]
    public void 共享程序集白名单(string name, bool shared)
    {
        Assert.Equal(shared, SharedAssemblies.IsShared(name));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}

using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Plugins;
using NetPress.Shells;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Shells;

public sealed class PluginDependencyResolverTests
{
    private static readonly SemanticVersion Host = SemanticVersion.Parse("1.0.0");

    [Fact]
    public void 内置模块在前同层按ID排序依赖在前()
    {
        var catalog = new FakeCatalog(
            Plugin("zeta.plugin", "1.0.0", PluginOrigin.Development),
            Plugin("acme.plugin", "1.0.0", PluginOrigin.Development, dependencies: new() { ["zeta.plugin"] = "^1.0.0" }),
            Plugin("netpress.seo", "1.0.0", PluginOrigin.BuiltIn),
            Plugin("netpress.posts", "1.0.0", PluginOrigin.BuiltIn));
        var warnings = new List<string>();

        var order = PluginDependencyResolver.Resolve(Descriptor("acme.plugin", "zeta.plugin", "netpress.seo", "netpress.posts"), catalog, Host, warnings);

        Assert.Equal(["netpress.posts", "netpress.seo", "zeta.plugin", "acme.plugin"], order.Select(static p => p.Descriptor.Id));
        Assert.Equal(["zeta.plugin"], order[3].Dependencies.Select(static d => d.Descriptor.Id));
        Assert.Empty(warnings);
    }

    [Fact]
    public void 可选依赖存在时排在其后不存在也能启用()
    {
        var catalog = new FakeCatalog(
            Plugin("acme.events", "1.0.0", PluginOrigin.Development, optional: new() { ["netpress.search"] = "^1.0.0", ["acme.missing"] = "*" }),
            Plugin("netpress.search", "1.0.0", PluginOrigin.Development));

        var order = PluginDependencyResolver.Resolve(Descriptor("acme.events", "netpress.search"), catalog, Host, []);

        Assert.Equal(["netpress.search", "acme.events"], order.Select(static p => p.Descriptor.Id));
        Assert.Equal(["netpress.search"], order[1].Dependencies.Select(static d => d.Descriptor.Id));
    }

    [Fact]
    public void 可选依赖版本不满足时按不存在处理并告警()
    {
        var catalog = new FakeCatalog(
            Plugin("acme.events", "1.0.0", PluginOrigin.Development, optional: new() { ["netpress.search"] = "^2.0.0" }),
            Plugin("netpress.search", "1.0.0", PluginOrigin.Development));
        var warnings = new List<string>();

        var order = PluginDependencyResolver.Resolve(Descriptor("acme.events", "netpress.search"), catalog, Host, warnings);

        Assert.Empty(order.Single(static p => p.Descriptor.Id == "acme.events").Dependencies);
        Assert.Single(warnings, static w => w.Contains("可选依赖", StringComparison.Ordinal));
    }

    [Fact]
    public void 必需依赖未启用时失败并指出插件()
    {
        var catalog = new FakeCatalog(
            Plugin("acme.events", "1.0.0", PluginOrigin.Development, dependencies: new() { ["netpress.seo"] = "^1.0.0" }),
            Plugin("netpress.seo", "1.0.0", PluginOrigin.BuiltIn));

        var ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.events"), catalog, Host, []));

        Assert.Equal(ShellBuildStep.Resolve, ex.Step);
        Assert.Equal("acme.events", ex.PluginId);
        Assert.Contains("没有启用", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 必需依赖版本不满足时失败()
    {
        var catalog = new FakeCatalog(
            Plugin("acme.events", "1.0.0", PluginOrigin.Development, dependencies: new() { ["netpress.seo"] = "^2.0.0" }),
            Plugin("netpress.seo", "1.0.0", PluginOrigin.BuiltIn));

        var ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.events", "netpress.seo"), catalog, Host, []));

        Assert.Equal("acme.events", ex.PluginId);
        Assert.Contains("已启用的是 1.0.0", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 冲突的插件不能同时启用()
    {
        var catalog = new FakeCatalog(
            Plugin("acme.events", "1.0.0", PluginOrigin.Development, conflicts: new() { ["other.events"] = "*" }),
            Plugin("other.events", "3.0.0", PluginOrigin.Development));

        var ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.events", "other.events"), catalog, Host, []));

        Assert.Equal("acme.events", ex.PluginId);
        Assert.Contains("冲突", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 冲突声明的版本不匹配时可以共存()
    {
        var catalog = new FakeCatalog(
            Plugin("acme.events", "1.0.0", PluginOrigin.Development, conflicts: new() { ["other.events"] = "<2.0.0" }),
            Plugin("other.events", "3.0.0", PluginOrigin.Development));

        var order = PluginDependencyResolver.Resolve(Descriptor("acme.events", "other.events"), catalog, Host, []);

        Assert.Equal(2, order.Count);
    }

    [Fact]
    public void 依赖成环时失败并列出环()
    {
        var catalog = new FakeCatalog(
            Plugin("acme.a", "1.0.0", PluginOrigin.Development, dependencies: new() { ["acme.b"] = "*" }),
            Plugin("acme.b", "1.0.0", PluginOrigin.Development, dependencies: new() { ["acme.a"] = "*" }));

        var ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.a", "acme.b"), catalog, Host, []));

        Assert.Contains("成环", ex.Message, StringComparison.Ordinal);
        Assert.Contains("acme.a", ex.Message, StringComparison.Ordinal);
        Assert.Contains("acme.b", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 宿主版本不满足要求时失败()
    {
        var catalog = new FakeCatalog(Plugin("acme.events", "1.0.0", PluginOrigin.Development, requires: ">=2.0.0"));

        var ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.events"), catalog, Host, []));

        Assert.Contains("要求 NetPress >=2.0.0", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 未安装的插件失败并带上发现时的问题()
    {
        var catalog = new FakeCatalog([], [new PluginDiscoveryProblem("G:/dev/acme.events", "插件 acme.events 的主程序集 Acme.Events.dll 不在 G:/dev/acme.events，可能还没有编译")]);

        var ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.events"), catalog, Host, []));

        Assert.Equal("acme.events", ex.PluginId);
        Assert.Contains("没有安装", ex.Message, StringComparison.Ordinal);
        Assert.Contains("可能还没有编译", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 只有一个版本时描述里的版本号过时也照常加载并告警()
    {
        var catalog = new FakeCatalog(Plugin("netpress.posts", "0.2.0", PluginOrigin.BuiltIn));
        var warnings = new List<string>();

        var order = PluginDependencyResolver.Resolve(Descriptor(("netpress.posts", "0.1.0")), catalog, Host, warnings);

        Assert.Equal(SemanticVersion.Parse("0.2.0"), order[0].Descriptor.Version);
        Assert.Single(warnings, static w => w.Contains("实际加载的是 0.2.0", StringComparison.Ordinal));
    }

    [Fact]
    public void 多个版本时必须精确匹配()
    {
        var catalog = new FakeCatalog(Plugin("acme.events", "1.0.0", PluginOrigin.Installed), Plugin("acme.events", "1.1.0", PluginOrigin.Installed));

        var order = PluginDependencyResolver.Resolve(Descriptor(("acme.events", "1.1.0")), catalog, Host, []);
        var ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor(("acme.events", "1.2.0")), catalog, Host, []));

        Assert.Equal(SemanticVersion.Parse("1.1.0"), order[0].Descriptor.Version);
        Assert.Contains("可用的版本是：1.1.0、1.0.0", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 描述里重复的插件失败()
    {
        var catalog = new FakeCatalog(Plugin("acme.events", "1.0.0", PluginOrigin.Development));

        var ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.events", "acme.events"), catalog, Host, []));

        Assert.Contains("出现了两次", ex.Message, StringComparison.Ordinal);
    }

    private static ShellDescriptor Descriptor(params string[] ids) => Descriptor([.. ids.Select(static id => (id, "1.0.0"))]);

    private static ShellDescriptor Descriptor(params (string Id, string Version)[] refs) => new()
    {
        Version = 1,
        Plugins = [.. refs.Select(static r => new PluginRef(r.Id, SemanticVersion.Parse(r.Version)))],
    };

    private static PluginDescriptor Plugin(
        string id,
        string version,
        PluginOrigin origin,
        Dictionary<string, string>? dependencies = null,
        Dictionary<string, string>? optional = null,
        Dictionary<string, string>? conflicts = null,
        string? requires = null)
    {
        var manifest = new PluginManifest
        {
            Id = id,
            Name = id,
            Version = version,
            Assembly = id + ".dll",
            Dependencies = dependencies ?? [],
            OptionalDependencies = optional ?? [],
            Conflicts = conflicts ?? [],
            Requires = requires is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["netpress"] = requires },
        };
        manifest.Validate();
        return new PluginDescriptor
        {
            Manifest = manifest,
            Version = SemanticVersion.Parse(version),
            Origin = origin,
            Directory = "",
            AssemblyPath = id + ".dll",
        };
    }

    private sealed class FakeCatalog(IReadOnlyList<PluginDescriptor> plugins, IReadOnlyList<PluginDiscoveryProblem>? problems = null) : IPluginCatalog
    {
        public FakeCatalog(params PluginDescriptor[] plugins)
            : this((IReadOnlyList<PluginDescriptor>)plugins)
        {
        }

        public IReadOnlyList<PluginDescriptor> Plugins => plugins;

        public IReadOnlyList<PluginDiscoveryProblem> Problems => problems ?? [];

        public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public IReadOnlyList<PluginDescriptor> Find(string id) => [.. plugins.Where(p => p.Id == id).OrderByDescending(static p => p.Version)];
    }
}

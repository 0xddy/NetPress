using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Plugins;
using NetPress.Shells;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>
/// 插件依赖解析：内置模块在前、同层按 ID 排序、依赖在前；可选依赖存在时排在其后、不存在也能启用、版本不满足按不存在处理并告警；
/// 必需依赖未启用或版本不满足失败并指出插件、冲突的插件不能同时启用（冲突声明的版本不匹配时可以共存）、依赖成环失败并列出环；
/// 宿主版本不满足、未安装（带发现时的问题）、只有一个版本时描述里的版本号过时照常加载并告警、多个版本必须精确匹配、描述里重复的插件失败。
/// </summary>
public sealed class PluginDependencyResolverTests
{
    private static readonly SemanticVersion Host = SemanticVersion.Parse("1.0.0");

    [Fact]
    public void 内置模块在前依赖在前且可选依赖按存在与否处理()
    {
        // —— 步骤：内置模块在前，同层按 ID 排序，依赖在前 ——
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

        // —— 步骤：可选依赖存在时排在其后，不存在也能启用 ——
        var optional = new FakeCatalog(
            Plugin("acme.events", "1.0.0", PluginOrigin.Development, optional: new() { ["netpress.search"] = "^1.0.0", ["acme.missing"] = "*" }),
            Plugin("netpress.search", "1.0.0", PluginOrigin.Development));

        order = PluginDependencyResolver.Resolve(Descriptor("acme.events", "netpress.search"), optional, Host, []);

        Assert.Equal(["netpress.search", "acme.events"], order.Select(static p => p.Descriptor.Id));
        Assert.Equal(["netpress.search"], order[1].Dependencies.Select(static d => d.Descriptor.Id));

        // —— 步骤：可选依赖版本不满足时按不存在处理并告警 ——
        var tooOld = new FakeCatalog(
            Plugin("acme.events", "1.0.0", PluginOrigin.Development, optional: new() { ["netpress.search"] = "^2.0.0" }),
            Plugin("netpress.search", "1.0.0", PluginOrigin.Development));
        warnings = [];

        order = PluginDependencyResolver.Resolve(Descriptor("acme.events", "netpress.search"), tooOld, Host, warnings);

        Assert.Empty(order.Single(static p => p.Descriptor.Id == "acme.events").Dependencies);
        Assert.Single(warnings, static w => w.Contains("可选依赖", StringComparison.Ordinal));
    }

    [Fact]
    public void 必需依赖冲突与成环的失败()
    {
        // —— 步骤：必需依赖未启用时失败并指出插件 ——
        var catalog = new FakeCatalog(
            Plugin("acme.events", "1.0.0", PluginOrigin.Development, dependencies: new() { ["netpress.seo"] = "^1.0.0" }),
            Plugin("netpress.seo", "1.0.0", PluginOrigin.BuiltIn));

        var ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.events"), catalog, Host, []));

        Assert.Equal(ShellBuildStep.Resolve, ex.Step);
        Assert.Equal("acme.events", ex.PluginId);
        Assert.Contains("没有启用", ex.Message, StringComparison.Ordinal);

        // —— 步骤：必需依赖版本不满足时失败 ——
        var tooOld = new FakeCatalog(
            Plugin("acme.events", "1.0.0", PluginOrigin.Development, dependencies: new() { ["netpress.seo"] = "^2.0.0" }),
            Plugin("netpress.seo", "1.0.0", PluginOrigin.BuiltIn));

        ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.events", "netpress.seo"), tooOld, Host, []));

        Assert.Equal("acme.events", ex.PluginId);
        Assert.Contains("已启用的是 1.0.0", ex.Message, StringComparison.Ordinal);

        // —— 步骤：冲突的插件不能同时启用 ——
        var conflicting = new FakeCatalog(
            Plugin("acme.events", "1.0.0", PluginOrigin.Development, conflicts: new() { ["other.events"] = "*" }),
            Plugin("other.events", "3.0.0", PluginOrigin.Development));

        ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.events", "other.events"), conflicting, Host, []));

        Assert.Equal("acme.events", ex.PluginId);
        Assert.Contains("冲突", ex.Message, StringComparison.Ordinal);

        // —— 步骤：冲突声明的版本不匹配时可以共存 ——
        var coexisting = new FakeCatalog(
            Plugin("acme.events", "1.0.0", PluginOrigin.Development, conflicts: new() { ["other.events"] = "<2.0.0" }),
            Plugin("other.events", "3.0.0", PluginOrigin.Development));

        Assert.Equal(2, PluginDependencyResolver.Resolve(Descriptor("acme.events", "other.events"), coexisting, Host, []).Count);

        // —— 步骤：依赖成环时失败并列出环 ——
        var cyclic = new FakeCatalog(
            Plugin("acme.a", "1.0.0", PluginOrigin.Development, dependencies: new() { ["acme.b"] = "*" }),
            Plugin("acme.b", "1.0.0", PluginOrigin.Development, dependencies: new() { ["acme.a"] = "*" }));

        ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.a", "acme.b"), cyclic, Host, []));

        Assert.Contains("成环", ex.Message, StringComparison.Ordinal);
        Assert.Contains("acme.a", ex.Message, StringComparison.Ordinal);
        Assert.Contains("acme.b", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 宿主版本未安装版本匹配与重复的失败与告警()
    {
        // —— 步骤：宿主版本不满足要求时失败 ——
        var future = new FakeCatalog(Plugin("acme.events", "1.0.0", PluginOrigin.Development, requires: ">=2.0.0"));

        var ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.events"), future, Host, []));

        Assert.Contains("要求 NetPress >=2.0.0", ex.Message, StringComparison.Ordinal);

        // —— 步骤：未安装的插件失败并带上发现时的问题 ——
        var missing = new FakeCatalog([], [new PluginDiscoveryProblem("G:/dev/acme.events", "插件 acme.events 的主程序集 Acme.Events.dll 不在 G:/dev/acme.events，可能还没有编译")]);

        ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.events"), missing, Host, []));

        Assert.Equal("acme.events", ex.PluginId);
        Assert.Contains("没有安装", ex.Message, StringComparison.Ordinal);
        Assert.Contains("可能还没有编译", ex.Message, StringComparison.Ordinal);

        // —— 步骤：只有一个版本时描述里的版本号过时也照常加载并告警 ——
        var single = new FakeCatalog(Plugin("netpress.posts", "0.2.0", PluginOrigin.BuiltIn));
        var warnings = new List<string>();

        var order = PluginDependencyResolver.Resolve(Descriptor(("netpress.posts", "0.1.0")), single, Host, warnings);

        Assert.Equal(SemanticVersion.Parse("0.2.0"), order[0].Descriptor.Version);
        Assert.Single(warnings, static w => w.Contains("实际加载的是 0.2.0", StringComparison.Ordinal));

        // —— 步骤：多个版本时必须精确匹配 ——
        var multiple = new FakeCatalog(Plugin("acme.events", "1.0.0", PluginOrigin.Installed), Plugin("acme.events", "1.1.0", PluginOrigin.Installed));

        order = PluginDependencyResolver.Resolve(Descriptor(("acme.events", "1.1.0")), multiple, Host, []);
        ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor(("acme.events", "1.2.0")), multiple, Host, []));

        Assert.Equal(SemanticVersion.Parse("1.1.0"), order[0].Descriptor.Version);
        Assert.Contains("可用的版本是：1.1.0、1.0.0", ex.Message, StringComparison.Ordinal);

        // —— 步骤：描述里重复的插件失败 ——
        var duplicate = new FakeCatalog(Plugin("acme.events", "1.0.0", PluginOrigin.Development));

        ex = Assert.Throws<ShellBuildException>(() => PluginDependencyResolver.Resolve(Descriptor("acme.events", "acme.events"), duplicate, Host, []));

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

using NetPress.Kernel.Plugins;
using NetPress.Plugins;
using NetPress.Shells;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>停用前的依赖提示：谁（间接地）必需依赖着某个插件；可选依赖与没启用的依赖者都不算。</summary>
public sealed class PluginDependentsTests
{
    [Fact]
    public void 间接依赖者也算直接依赖者在前()
    {
        // A ← B ← C：停用 A 会连带 B 与 C
        var catalog = new FakeCatalog(
            Plugin("acme.a"),
            Plugin("acme.b", dependencies: new() { ["acme.a"] = "^1.0.0" }),
            Plugin("acme.c", dependencies: new() { ["acme.b"] = "^1.0.0" }));

        var dependents = PluginDependents.Of(catalog, Descriptor("acme.a", "acme.b", "acme.c"), "acme.a");

        Assert.Equal(["acme.b", "acme.c"], dependents);
        Assert.Equal(["acme.c"], PluginDependents.Of(catalog, Descriptor("acme.a", "acme.b", "acme.c"), "acme.b"));
        Assert.Empty(PluginDependents.Of(catalog, Descriptor("acme.a", "acme.b", "acme.c"), "acme.c"));
    }

    [Fact]
    public void 可选依赖不算依赖者()
    {
        var catalog = new FakeCatalog(
            Plugin("acme.a"),
            Plugin("acme.optional", optional: new() { ["acme.a"] = "^1.0.0" }));

        Assert.Empty(PluginDependents.Of(catalog, Descriptor("acme.a", "acme.optional"), "acme.a"));
    }

    [Fact]
    public void 没启用的依赖者不算()
    {
        var catalog = new FakeCatalog(
            Plugin("acme.a"),
            Plugin("acme.enabled", dependencies: new() { ["acme.a"] = "^1.0.0" }),
            Plugin("acme.disabled", dependencies: new() { ["acme.a"] = "^1.0.0" }));

        var dependents = PluginDependents.Of(catalog, Descriptor("acme.a", "acme.enabled"), "acme.a");

        Assert.Equal(["acme.enabled"], dependents);
    }

    private static ShellDescriptor Descriptor(params string[] ids) => new()
    {
        Version = 1,
        Plugins = [.. ids.Select(static id => new PluginRef(id, SemanticVersion.Parse("1.0.0")))],
    };

    private static PluginDescriptor Plugin(string id, Dictionary<string, string>? dependencies = null, Dictionary<string, string>? optional = null)
    {
        var manifest = new PluginManifest
        {
            Id = id,
            Name = id,
            Version = "1.0.0",
            Assembly = id + ".dll",
            Dependencies = dependencies ?? [],
            OptionalDependencies = optional ?? [],
        };
        manifest.Validate();
        return new PluginDescriptor
        {
            Manifest = manifest,
            Version = SemanticVersion.Parse("1.0.0"),
            Origin = PluginOrigin.Installed,
            Directory = "",
            AssemblyPath = id + ".dll",
        };
    }

    private sealed class FakeCatalog(params PluginDescriptor[] plugins) : IPluginCatalog
    {
        public IReadOnlyList<PluginDescriptor> Plugins => plugins;

        public IReadOnlyList<PluginDiscoveryProblem> Problems => [];

        public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public IReadOnlyList<PluginDescriptor> Find(string id) => [.. plugins.Where(p => p.Id == id)];
    }
}

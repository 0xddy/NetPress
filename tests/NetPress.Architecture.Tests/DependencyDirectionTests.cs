using System.Reflection;
using NetPress.Plugins;

namespace NetPress.Architecture.Tests;

/// <summary>
/// 依赖规则（docs/design/12-foundation.html「依赖规则」）：
/// Sdk 只引用框架；Kernel 只引用 Sdk；Data 引用 Sdk 与 Kernel（实现内核定义的持久化接口）；子系统之间只通过 Sdk 交流；插件与内置模块可引用 Sdk 和插件契约程序集。
/// </summary>
public sealed class DependencyDirectionTests
{
    public static TheoryData<string> Subsystems => new(Catalog.Subsystems);

    public static TheoryData<string> Modules => new(Catalog.Modules);

    [Fact]
    public void SDK只引用框架程序集()
    {
        Assert.Empty(Catalog.NetPressReferences("NetPress.Sdk"));
    }

    [Fact]
    public void 数据SDK只引用SDK()
    {
        AssertReferencesWithin("NetPress.Sdk.Data", ["NetPress.Sdk"]);
    }

    [Fact]
    public void 内核只引用SDK()
    {
        AssertReferencesWithin("NetPress.Kernel", Catalog.SdkAssemblies);
    }

    [Fact]
    public void 数据层只引用SDK与内核()
    {
        AssertReferencesWithin("NetPress.Data", [.. Catalog.SdkAssemblies, "NetPress.Kernel"]);
        AssertReferencesWithin("NetPress.Data.PostgreSql", [.. Catalog.SdkAssemblies, "NetPress.Data"]);
        AssertReferencesWithin("NetPress.Data.Sqlite", [.. Catalog.SdkAssemblies, "NetPress.Data"]);
        AssertReferencesWithin("NetPress.Data.MySql", [.. Catalog.SdkAssemblies, "NetPress.Data"]);
    }

    [Fact]
    public void 测试夹具只引用SDK内核数据层与子系统()
    {
        // 测试夹具是插件作者的宿主：可以组合全部子系统，但子系统不能反过来引用它
        AssertReferencesWithin("NetPress.Testing", [.. Catalog.SdkAssemblies, "NetPress.Kernel", "NetPress.Data", "NetPress.Data.Sqlite", .. Catalog.Subsystems]);
    }

    [Fact]
    public void 后台组件库只引用框架程序集()
    {
        // NP/UI 是共享程序集：插件的 Razor 页面与后台共用一份，所以它和 SDK 一样不能引用内部程序集
        Assert.Empty(Catalog.NetPressReferences(Catalog.UiAssembly));
    }

    [Theory]
    [MemberData(nameof(Subsystems))]
    public void 子系统只引用SDK内核与数据层且互不引用(string subsystem)
    {
        // 后台子系统另外可以引用组件库
        AssertReferencesWithin(subsystem, subsystem == "NetPress.Admin" ? [.. Catalog.SdkAssemblies, "NetPress.Kernel", "NetPress.Data", Catalog.UiAssembly] : [.. Catalog.SdkAssemblies, "NetPress.Kernel", "NetPress.Data"]);
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void 内置模块与示例插件只引用SDK与插件契约(string module)
    {
        var references = Catalog.NetPressReferences(module);
        var illegal = references.Where(static r => !Catalog.SdkAssemblies.Contains(r, StringComparer.Ordinal) && !r.EndsWith(".Contracts", StringComparison.Ordinal)).ToArray();
        Assert.True(illegal.Length == 0, $"{module} 引用了内部程序集：{string.Join(", ", illegal)}。插件只能引用 NetPress.Sdk、NetPress.Sdk.Data 和 .Contracts 程序集。");
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void 内置模块与示例插件带有源生成的入口特性(string module)
    {
        var assembly = Catalog.Get(module);
        var entry = assembly.GetCustomAttribute<PluginEntryAttribute>();
        Assert.NotNull(entry);
        Assert.True(entry.PluginType.IsSubclassOf(typeof(Plugin)), $"{entry.PluginType} 不是 Plugin 的子类");
        Assert.False(entry.PluginType.IsAbstract);
        Assert.Same(assembly, entry.PluginType.Assembly);
    }

    private static void AssertReferencesWithin(string assembly, IReadOnlyCollection<string> allowed)
    {
        var references = Catalog.NetPressReferences(assembly);
        var illegal = references.Where(r => !allowed.Contains(r, StringComparer.Ordinal)).ToArray();
        Assert.True(illegal.Length == 0, $"{assembly} 不该引用：{string.Join(", ", illegal)}（允许：{string.Join(", ", allowed)}）");
    }
}

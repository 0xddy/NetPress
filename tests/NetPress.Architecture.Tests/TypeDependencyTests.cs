using ArchUnitNET.Loader;
using ArchUnitNET.xUnitV3;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using ArchModel = ArchUnitNET.Domain.Architecture;

namespace NetPress.Architecture.Tests;

/// <summary>类型级别的依赖规则（ArchUnitNET）：补充程序集引用检查，防止 SDK 泄漏内部类型。</summary>
public sealed class TypeDependencyTests
{
    private static readonly ArchModel Model = new ArchLoader()
        .LoadAssemblies(
            Catalog.Get("NetPress.Sdk"),
            Catalog.Get("NetPress.Sdk.Data"),
            Catalog.Get("NetPress.Kernel"),
            Catalog.Get("NetPress.Data"),
            Catalog.Get("NetPress.Modules.Posts"),
            Catalog.Get("NetPress.Samples.HelloHooks"))
        .Build();

    [Fact]
    public void SDK类型不依赖内核与数据层()
    {
        Types().That().ResideInAssembly(Catalog.Get("NetPress.Sdk"))
            .Should().NotDependOnAny(Types().That().ResideInAssembly(Catalog.Get("NetPress.Kernel")))
            .AndShould().NotDependOnAny(Types().That().ResideInAssembly(Catalog.Get("NetPress.Data")))
            .Because("SDK 是公开契约，不能泄漏内部实现")
            .Check(Model);
    }

    [Fact]
    public void 插件类型不依赖内核与数据层()
    {
        Types().That().ResideInAssembly(Catalog.Get("NetPress.Modules.Posts"), Catalog.Get("NetPress.Samples.HelloHooks"))
            .Should().NotDependOnAny(Types().That().ResideInAssembly(Catalog.Get("NetPress.Kernel")))
            .AndShould().NotDependOnAny(Types().That().ResideInAssembly(Catalog.Get("NetPress.Data")))
            .Because("内置模块与第三方插件一样，只能使用公开 SDK")
            .Check(Model);
    }

    [Fact]
    public void 插件入口类必须是密封的()
    {
        Classes().That().AreAssignableTo(typeof(Plugin)).And().AreNotAbstract()
            .Should().BeSealed()
            .Because("入口类不是扩展点，密封便于内核直接实例化与分析器判断")
            .Check(Model);
    }
}

using Microsoft.CodeAnalysis;

namespace NetPress.Generators;

internal static class Descriptors
{
    private const string Category = "NetPress";
    private const string HelpBase = "https://github.com/netpress/netpress/blob/main/docs/design/15-plugins.html";

    public static readonly DiagnosticDescriptor ForbiddenReference = new(
        id: "NP0001",
        title: "插件引用了 NetPress 内部程序集",
        messageFormat: "插件只能引用 NetPress.Sdk 与 NetPress.Sdk.Data；「{0}」是内部程序集，请改用 SDK 里的接口",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "插件和内置模块只能使用公开 SDK。引用内核或子系统程序集会绑死内部实现，也让 SDK 的能力缺口无法被发现。",
        helpLinkUri: HelpBase,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor MutableStaticState = new(
        id: "NP0002",
        title: "插件里有可变静态状态",
        messageFormat: "「{0}」是可变的静态成员；插件的状态应通过 DI 以宿主、Shell 或请求作用域持有，否则停用后无法回收",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "可变静态字段和可写静态属性会在插件停用后继续持有对象，阻止程序集卸载，也让多站点之间互相干扰。",
        helpLinkUri: HelpBase);

    public static readonly DiagnosticDescriptor MultiplePluginEntries = new(
        id: "NP0003",
        title: "插件程序集里有多个入口类",
        messageFormat: "一个插件程序集只能有一个 Plugin 子类，现在有：{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "内核通过程序集级 PluginEntry 特性找到入口类，不做反射扫描；多个入口无法判断加载哪一个。",
        helpLinkUri: HelpBase);
}

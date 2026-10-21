namespace NetPress.Plugins;

/// <summary>
/// 程序集级特性，指向插件的入口类（<see cref="Plugin"/> 的唯一非抽象子类）。
/// 由 SDK 自带的源生成器自动生成，不需要手写；内核加载时直接读取它，不做反射扫描。
/// </summary>
/// <param name="pluginType">入口类。</param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
public sealed class PluginEntryAttribute(Type pluginType) : Attribute
{
    /// <summary>入口类。</summary>
    public Type PluginType { get; } = pluginType;
}

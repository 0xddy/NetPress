using System.Text.Json;
using System.Text.Json.Serialization;
using NetPress.Icons;
using NetPress.Kernel.Shells;

namespace NetPress.Blocks.Icons;

/// <summary>随程序集分发的原生核心图标库；从只读资源登记，不在运行期读取站点路径。</summary>
internal static class CoreIcons
{
    private static readonly Lazy<CoreIconJson[]> Items = new(() =>
    {
        using var stream = typeof(CoreIcons).Assembly.GetManifestResourceStream("NetPress.Blocks.CoreIcons.json")!;
        return JsonSerializer.Deserialize(stream, CoreIconsJsonContext.Default.CoreIconJsonArray)!;
    });

    internal static IIconRegistry Default { get; } = CreateDefault();

    internal static IconRegistry Create()
    {
        var registry = new IconRegistry();
        registry.AddCollection(new IconCollectionDefinition("core", NetPress.Localization.I18n.Mark("IconLibrary.Core"), NetPress.Localization.I18n.Mark("IconLibrary.Description")));
        foreach (var item in Items.Value)
            registry.Add(new IconDefinition(item.Name, item.Label, item.Content));
        return registry;
    }

    private static IconRegistry CreateDefault()
    {
        var registry = Create();
        registry.Freeze();
        return registry;
    }
}

internal sealed class CoreIconJson
{
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";
    public string Content { get; set; } = "";
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(CoreIconJson[]))]
internal sealed partial class CoreIconsJsonContext : JsonSerializerContext;

internal sealed class IconRegistryContributor : IShellRegistryContributor
{
    public void AddRegistries(RegistrySet registries, ShellBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(registries);
        ArgumentNullException.ThrowIfNull(context);
        registries.Add(typeof(IIconRegistry), CoreIcons.Create(), RegistrySet.CorePluginId);
    }
}

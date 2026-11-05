using System.Text.Json;
using NetPress.Contents.Taxonomies;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Shells;

namespace NetPress.Blocks;

/// <summary>分类法由插件登记完成后，为文章术语建立可发现的原生变体。</summary>
internal sealed class PostTermsVariations : IShellThemeContributor
{
    public void ConfigureTheme(ShellBuildContext context, HookTableBuilder hooks, RegistrySet registries)
    {
        ArgumentNullException.ThrowIfNull(registries);
        IBlockRegistry blocks;
        ITaxonomyRegistry taxonomies;
        try
        {
            blocks = registries.Get<IBlockRegistry>();
            taxonomies = registries.Get<ITaxonomyRegistry>();
        }
        catch (KeyNotFoundException)
        {
            return;
        }
        if (blocks is not BlockRegistry registry || blocks.Find("core/post-terms") is not { PluginId: "netpress" } definition || definition.Render.RendererType != typeof(PostTermsBlock))
            return;
        var variations = taxonomies.All.Where(static taxonomy => taxonomy.IsPublic)
            .OrderBy(static taxonomy => taxonomy.Name == "category" ? 0 : taxonomy.Name == "tag" ? 1 : 2)
            .Select(static taxonomy => new BlockVariation(taxonomy.Name, taxonomy.Label, JsonSerializer.SerializeToElement(new { term = taxonomy.Name }),
                taxonomy.Name == "tag" ? "post-terms" : "post-categories")
            { IsDefault = taxonomy.Name == "category" }).ToArray();
        registry.SetVariations(definition.Name, variations);
    }
}

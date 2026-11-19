using System.Text.Json;
using NetPress.Blocks;
using NetPress.Themes;

namespace NetPress.Admin.Services;

/// <summary>「外观 → 区域」列表里的一行。</summary>
/// <param name="Name">区域名（主题清单 <c>regions</c> 的键）。</param>
/// <param name="Label">显示名。</param>
/// <param name="Blocks">后台存过的区块数；没存过为 <see langword="null"/>。</param>
/// <param name="UpdatedAt">上次保存；没存过为 <see langword="null"/>。</param>
/// <param name="HasDefault">主题给了缺省内容（<c>regionDefaults</c>）。</param>
public sealed record RegionRow(string Name, string Label, int? Blocks, DateTimeOffset? UpdatedAt, bool HasDefault)
{
    /// <summary>后台存过。</summary>
    public bool Saved => Blocks is not null;
}

/// <summary>区域编辑页的数据。</summary>
/// <param name="ThemeId">主题 ID。</param>
/// <param name="ThemeName">主题名。</param>
/// <param name="Region">区域名。</param>
/// <param name="Label">显示名。</param>
/// <param name="Saved">后台存过的内容；没存过为 <see langword="null"/>。</param>
/// <param name="Default">主题给的缺省内容；没有为 <see langword="null"/>。</param>
public sealed record RegionEditModel(string ThemeId, string ThemeName, string Region, string Label, RegionContent? Saved, BlockTree? Default);

/// <summary>
/// 区域的后台（42 第 4 周）：列出主题（含父主题）声明的区域与各自的状态，给区域编辑页准备数据。
/// 区域没在后台存过时用主题清单 <c>regionDefaults</c> 指的样板（同 WordPress 主题的 <c>parts/*.html</c>）。请求作用域。
/// </summary>
public sealed class RegionAdminService(IThemeCatalog themes, IThemeFileCatalog files, IRegionStore regions)
{
    internal static Task<string?> RenderPreviewAsync(RegionEditModel? model, IBlockRenderer renderer, CancellationToken ct) =>
        RenderBodyPreviewAsync(model?.Saved?.Body ?? model?.Default, renderer, ct);

    internal static async Task<string?> RenderBodyPreviewAsync(BlockTree? body, IBlockRenderer renderer, CancellationToken ct)
    {
        if (body is not { IsEmpty: false })
        {
            return null;
        }
        var preview = await renderer.RenderDocumentAsync(body, new BlockRenderOptions { Preview = true, ProcessShortcodes = false }, ct);
        var styles = string.Join('\n', preview.Styles).Replace("</style", "<\\/style", StringComparison.OrdinalIgnoreCase);
        return "<!doctype html><meta charset=\"utf-8\"><base href=\"/\">" +
            $"<link rel=\"stylesheet\" href=\"{AdminImportMap.CanvasStyle}\">" +
            $"<style>body{{margin:0}}{styles}</style><div class=\"npe-canvas\" inert>{preview.Html.Value}</div>";
    }

    /// <summary>主题链（自己在前，父主题在后）。</summary>
    private List<ThemeManifest> Chain(string themeId)
    {
        var chain = new List<ThemeManifest>();
        var current = themes.Find(themeId);
        while (current is not null && chain.All(t => t.Id != current.Id))
        {
            chain.Add(current);
            current = current.Parent is { } parent ? themes.Find(parent) : null;
        }

        return chain;
    }

    /// <summary>主题链里声明的区域（子主题的显示名优先），按名字排序。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <returns>区域名 → 显示名。</returns>
    public IReadOnlyList<(string Name, string Label)> Declared(string themeId)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var theme in Chain(themeId))
        {
            foreach (var (name, label) in theme.Regions)
            {
                labels.TryAdd(name, label);
            }
        }

        return [.. labels.OrderBy(static r => r.Key, StringComparer.Ordinal).Select(static r => (r.Key, r.Value))];
    }

    /// <summary>列表页。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>各区域；主题不存在为 <see langword="null"/>。</returns>
    public async Task<IReadOnlyList<RegionRow>?> ListAsync(string themeId, CancellationToken cancellationToken = default)
    {
        if (themes.Find(themeId) is null)
        {
            return null;
        }

        var saved = (await regions.ListAsync(themeId, cancellationToken)).ToDictionary(static r => r.Region, StringComparer.Ordinal);
        var chain = Chain(themeId);
        return [.. Declared(themeId).Select(r => new RegionRow(
            r.Name,
            r.Label,
            saved.TryGetValue(r.Name, out var content) ? content.Body.Flatten().Count() : null,
            saved.TryGetValue(r.Name, out var dated) ? dated.UpdatedAt : null,
            chain.Any(t => t.RegionDefaults.ContainsKey(r.Name))))];
    }

    /// <summary>区域编辑页。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="region">区域名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>数据；主题不存在或没声明这个区域为 <see langword="null"/>。</returns>
    public async Task<RegionEditModel?> LoadAsync(string themeId, string region, CancellationToken cancellationToken = default)
    {
        if (themes.Find(themeId) is not { } manifest || Declared(themeId).FirstOrDefault(r => r.Name == region) is not { Name: not null } declared)
        {
            return null;
        }

        var saved = await regions.GetAsync(themeId, region, cancellationToken);
        return new RegionEditModel(themeId, manifest.Name, region, declared.Label, saved, await DefaultAsync(themeId, region, cancellationToken));
    }

    /// <summary>主题给区域的缺省内容（<c>regionDefaults</c> 指的 <c>patterns/{名字}.json</c>，子主题优先）；没有或读不出为 <see langword="null"/>。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="region">区域名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>区块树。</returns>
    public async Task<BlockTree?> DefaultAsync(string themeId, string region, CancellationToken cancellationToken = default)
    {
        foreach (var theme in Chain(themeId))
        {
            if (!theme.RegionDefaults.TryGetValue(region, out var pattern))
            {
                continue;
            }

            var json = await files.ReadAsync(themeId, $"patterns/{pattern.Trim('/')}.json", cancellationToken);
            if (json is null)
            {
                continue;
            }

            try
            {
                return BlockTree.Parse(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }
}

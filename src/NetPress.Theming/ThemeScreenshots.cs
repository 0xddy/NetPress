using NetPress.Themes;

namespace NetPress.Theming;

/// <summary>
/// 按主题目录 <c>assets/</c> 下的 <c>screenshot.*</c> 文件拼地址：与 <see cref="ServiceCollectionExtensions"/> 里
/// <c>ThemeAssetsPipeline</c> 的静态资源映射一致（<c>/_themes/{id}/{version}/…</c> 只出 <c>assets/</c> 目录下的文件），
/// 所以截图也只认这里；放在主题根目录的图不会被暴露，视为没有截图。
/// </summary>
/// <param name="directory">主题目录。</param>
public sealed class ThemeScreenshots(ThemeDirectory directory) : IThemeScreenshots
{
    private static readonly string[] FileNames = ["screenshot.png", "screenshot.jpg", "screenshot.jpeg", "screenshot.webp"];

    /// <inheritdoc />
    public string? Url(string themeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        if (directory.Find(themeId) is not { } theme)
        {
            return null;
        }

        var assets = theme.Path("assets");
        foreach (var name in FileNames)
        {
            if (File.Exists(Path.Combine(assets, name)))
            {
                return $"/_themes/{theme.Id}/{theme.Manifest.Version}/{name}";
            }
        }

        return null;
    }
}

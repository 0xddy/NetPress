using Microsoft.AspNetCore.Http;
using NetPress.Themes;

namespace NetPress.Admin.Services;

/// <summary>主题页（35 P16）的数据：主题目录快照 + 截图地址 + 当前主题 / 正在预览的主题；当前主题置顶。请求作用域。</summary>
public sealed class ThemeListService(IThemeCatalog catalog, IThemeScreenshots screenshots, IThemePreview preview, AdminContext admin)
{
    /// <summary>读一页。</summary>
    /// <param name="http">当前请求（预览判定要看它的 cookie）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public async Task<ThemesPageModel> GetAsync(HttpContext http, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var current = admin.Descriptor.Theme;
        var previewing = await preview.ResolveAsync(http, cancellationToken);
        var all = catalog.List();
        var ids = new HashSet<string>(all.Select(static t => t.Id), StringComparer.Ordinal);
        var rows = all
            .Select(t => new ThemeRow(
                t.Id,
                t.Name,
                t.Version,
                t.Description,
                t.Parent,
                t.Parent is { } parent && !ids.Contains(parent),
                t.Assembly is not null,
                screenshots.Url(t.Id),
                t.Id == current,
                t.Id == previewing))
            .OrderByDescending(static r => r.IsActive)
            .ThenBy(static r => r.Name, StringComparer.Ordinal)
            .ToList();
        return new ThemesPageModel(rows, previewing);
    }
}

/// <summary>卡片网格里的一张主题。</summary>
/// <param name="Id">主题 ID。</param>
/// <param name="Name">显示名。</param>
/// <param name="Version">版本。</param>
/// <param name="Description">一句说明。</param>
/// <param name="Parent">父主题 ID；没有为 <see langword="null"/>。</param>
/// <param name="ParentMissing">声明了父主题但目录里找不到：不能预览或启用。</param>
/// <param name="HasAssembly">带程序集：启用会重建站点运行时，需要确认。</param>
/// <param name="Screenshot">截图地址；没有为 <see langword="null"/>（画占位）。</param>
/// <param name="IsActive">是当前站点在用的主题。</param>
/// <param name="IsPreviewing">当前用户正在预览这个主题。</param>
public sealed record ThemeRow(
    string Id,
    string Name,
    string Version,
    string? Description,
    string? Parent,
    bool ParentMissing,
    bool HasAssembly,
    string? Screenshot,
    bool IsActive,
    bool IsPreviewing);

/// <summary>主题页的数据。</summary>
/// <param name="Themes">卡片，当前主题已置顶。</param>
/// <param name="Previewing">正在预览的主题 ID；没有为 <see langword="null"/>。</param>
public sealed record ThemesPageModel(IReadOnlyList<ThemeRow> Themes, string? Previewing);

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Kernel.Themes;

namespace NetPress.Theming.Packages;

/// <summary>
/// 删主题并选择删除数据时清掉它名下的行：设置 <c>netpress.theme.{id}</c>（<see cref="ThemeSettingsStore.KeyOf"/>）、模板覆盖 <c>theme_templates</c>、
/// 区域 <c>theme_regions</c>。宿主单例，自己开作用域取 <see cref="NetPressDbContext"/>（同插件的删数据）；宿主里没有数据层时什么都不做。
/// </summary>
/// <param name="scopes">宿主容器的作用域工厂。</param>
public sealed class ThemeDataEraser(IServiceScopeFactory scopes) : IThemeDataEraser
{
    /// <inheritdoc />
    public async Task EraseAsync(string themeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<NetPressDbContext>() is not { } db)
        {
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var key = ThemeSettingsStore.KeyOf(themeId);
        var templateIds = await db.ThemeTemplates.Where(t => t.ThemeId == themeId).Select(static t => t.Id).ToListAsync(cancellationToken);
        var regionIds = await db.ThemeRegions.Where(r => r.ThemeId == themeId).Select(static r => r.Id).ToListAsync(cancellationToken);
        var histories = templateIds.Select(TemplateOverrideStore.HistoryKey)
            .Concat(regionIds.Select(RegionStore.HistoryKey))
            .ToArray();
        await db.Settings.Where(s => s.Key == key || histories.Contains(s.Key)).ExecuteDeleteAsync(cancellationToken);
        await db.ThemeTemplates.Where(t => t.ThemeId == themeId).ExecuteDeleteAsync(cancellationToken);
        await db.ThemeRegions.Where(r => r.ThemeId == themeId).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}

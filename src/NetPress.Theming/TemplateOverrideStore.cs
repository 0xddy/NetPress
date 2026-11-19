using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Themes;
using NetPress.Theming.Liquid;

namespace NetPress.Theming;

/// <summary><see cref="ITemplateOverrideStore"/> 的 EF 实现：保存前校验；保存与删除后重载当前主题链的数据库层并让模板缓存失效。</summary>
public sealed partial class TemplateOverrideStore : ITemplateOverrideStore
{
    private readonly NetPressDbContext _db;
    private readonly ThemeRuntime _runtime;
    private readonly ITemplateValidator _validator;
    private readonly ILogger<TemplateOverrideStore> _logger;

    /// <summary>创建存储。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="runtime">主题运行时。</param>
    /// <param name="validator">模板校验。</param>
    /// <param name="logger">日志。</param>
    public TemplateOverrideStore(NetPressDbContext db, ThemeRuntime runtime, ITemplateValidator validator, ILogger<TemplateOverrideStore> logger)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(logger);
        _db = db;
        _runtime = runtime;
        _validator = validator;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TemplateOverride>> ListAsync(string themeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        var rows = await _db.ThemeTemplates.AsNoTracking().Where(t => t.ThemeId == themeId).OrderBy(static t => t.Path).ToListAsync(cancellationToken);
        return [.. rows.Select(Map)];
    }

    /// <inheritdoc />
    public async Task<TemplateOverride?> GetAsync(string themeId, string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        var normalized = LayeredFileProvider.Normalize(path ?? "");
        var row = await _db.ThemeTemplates.AsNoTracking().SingleOrDefaultAsync(t => t.ThemeId == themeId && t.Path == normalized, cancellationToken);
        return row is null ? null : Map(row);
    }

    /// <inheritdoc />
    public async Task<TemplateSaveResult> SaveAsync(string themeId, string path, string content, CancellationToken cancellationToken = default)
    {
        return (await SaveCoreAsync(themeId, path, content, null, false, cancellationToken))!;
    }

    /// <inheritdoc />
    public Task<TemplateSaveResult?> TrySaveAsync(string themeId, string path, string content, int? expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedVersion.GetValueOrDefault());
        return SaveCoreAsync(themeId, path, content, expectedVersion, true, cancellationToken);
    }

    internal Task<TemplateSaveResult?> SaveVisualAsync(string themeId, string path, string content, VisualEntityVersion? expected, CancellationToken cancellationToken) =>
        SaveCoreAsync(themeId, path, content, expected?.Version, true, cancellationToken, expected?.Id);

    private async Task<TemplateSaveResult?> SaveCoreAsync(string themeId, string path, string content, int? expectedVersion, bool checkVersion, CancellationToken cancellationToken, long? expectedId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        ArgumentNullException.ThrowIfNull(content);
        var normalized = LayeredFileProvider.Normalize(path ?? "");
        var validation = _validator.Validate(normalized, content);
        if (!validation.IsValid)
        {
            return TemplateSaveResult.Rejected(validation.Errors);
        }

        var row = await _db.ThemeTemplates.SingleOrDefaultAsync(t => t.ThemeId == themeId && t.Path == normalized, cancellationToken);
        if (checkVersion && (expectedVersion != row?.Version || expectedId is not null && expectedId != row?.Id))
        {
            if (row is not null)
                _db.Entry(row).State = EntityState.Detached;
            return null;
        }

        var creating = row is null;
        SettingRecord? history = null;
        if (row is null)
        {
            row = new ThemeTemplateRecord { ThemeId = themeId, Path = normalized, Content = content };
            _db.ThemeTemplates.Add(row);
        }
        else
        {
            if (!string.Equals(row.Content, content, StringComparison.Ordinal) && IsVisualPath(normalized))
                history = await StagePreviousAsync(row, cancellationToken);
            row.Content = content;
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException) when (checkVersion)
        {
            return null;
        }
        catch (DbUpdateException) when (checkVersion && (creating || history is not null))
        {
            // 首次覆盖与首条历史都可能碰到唯一键竞争。
            var saved = await _db.ThemeTemplates.AsNoTracking().SingleOrDefaultAsync(t => t.ThemeId == themeId && t.Path == normalized, cancellationToken);
            if (saved?.Version != expectedVersion || expectedId is not null && saved?.Id != expectedId)
                return null;
            throw;
        }
        finally
        {
            _db.Entry(row).State = EntityState.Detached;
            if (history is not null)
                _db.Entry(history).State = EntityState.Detached;
        }
        await _db.AfterSaveAsync(token => RefreshRuntimeAsync(themeId, token), cancellationToken);
        ThemingLog.TemplateOverrideSaved(_logger, themeId, normalized);
        return TemplateSaveResult.Saved(Map(row), validation.Warnings);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string themeId, string path, CancellationToken cancellationToken = default) =>
        DeleteCoreAsync(themeId, path, null, cancellationToken);

    internal async Task<bool> DeleteCoreAsync(string themeId, string path, VisualEntityVersion? expected, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        var normalized = LayeredFileProvider.Normalize(path ?? "");
        var row = await _db.ThemeTemplates.AsNoTracking().SingleOrDefaultAsync(t => t.ThemeId == themeId && t.Path == normalized, cancellationToken);
        if (row is null || expected is not null && expected != new VisualEntityVersion(row.Id, row.Version))
            return false;

        _db.ThemeTemplates.Remove(row);
        var history = IsVisualPath(normalized) ? await _db.Settings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == HistoryKey(row.Id), cancellationToken) : null;
        if (history is not null)
            _db.Settings.Remove(history);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
        finally
        {
            _db.Entry(row).State = EntityState.Detached;
            if (history is not null)
                _db.Entry(history).State = EntityState.Detached;
        }

        await RefreshRuntimeAsync(themeId, cancellationToken);
        ThemingLog.TemplateOverrideDeleted(_logger, themeId, normalized);
        return true;
    }

    /// <summary>把主题链上全部覆盖装进运行时的数据库层（子主题优先）；Shell 构建时用（同步，库还没迁移时忽略）。</summary>
    /// <param name="shell">Shell 容器。</param>
    /// <param name="runtime">运行时。</param>
    public static void LoadIntoRuntime(IServiceProvider shell, ThemeRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(runtime);
        if (runtime.Chain.Count == 0)
        {
            return;
        }

        try
        {
            using var scope = shell.GetRequiredService<IServiceScopeFactory>().CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            var ids = runtime.Chain.Select(static t => t.Id).ToList();
            var rows = db.ThemeTemplates.AsNoTracking().Where(t => ids.Contains(t.ThemeId)).ToList();
            runtime.Overrides.Reload(Order(rows, ids));
            runtime.Invalidate();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException)
        {
            // 还没迁移（没有表）：没有覆盖
        }
    }

    internal async Task RefreshRuntimeAsync(string themeId, CancellationToken cancellationToken)
    {
        var ids = _runtime.Chain.Select(static t => t.Id).ToList();
        if (!ids.Contains(themeId, StringComparer.Ordinal))
        {
            return;
        }

        // 站内保存与其他节点的刷新可以同时到达；较早的读取不能覆盖后一次加载的模板。
        await _runtime.TemplateRefresh.WaitAsync(cancellationToken);
        try
        {
            var rows = await _db.ThemeTemplates.AsNoTracking().Where(t => ids.Contains(t.ThemeId)).ToListAsync(cancellationToken);
            _runtime.Overrides.Reload(Order(rows, ids));
            _runtime.Invalidate();
        }
        finally
        {
            _runtime.TemplateRefresh.Release();
        }
    }

    private static IEnumerable<(string Path, string Content, DateTimeOffset Stamp)> Order(List<ThemeTemplateRecord> rows, List<string> chain) =>
        rows.OrderBy(r => chain.IndexOf(r.ThemeId)).Select(static r => (r.Path, r.Content, new DateTimeOffset(DateTime.SpecifyKind(r.UpdatedAt, DateTimeKind.Utc))));

    private static TemplateOverride Map(ThemeTemplateRecord row) =>
        new(row.Id, row.ThemeId, row.Path, row.Content, Utc(row.CreatedAt), Utc(row.UpdatedAt), row.Version);

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Settings;

namespace NetPress.Data;

/// <summary><see cref="ISettingStore"/> 的 EF 实现：一键一行 JSON；保存与删除后触发 <c>Settings.Changed.For(key)</c>。</summary>
public sealed partial class SettingStore : ISettingStore, ISettingBatch
{
    private readonly NetPressDbContext _db;
    private readonly IHooks _hooks;
    private List<SettingChanged>? _changes;

    /// <summary>创建存储。</summary>
    /// <param name="db">核心数据库上下文。</param>
    /// <param name="hooks">钩子。</param>
    public SettingStore(NetPressDbContext db, IHooks hooks)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(hooks);
        _db = db;
        _hooks = hooks;
    }

    /// <summary>设置键是否合法。</summary>
    /// <param name="key">键。</param>
    /// <returns>合法为 <see langword="true"/>。</returns>
    public static bool IsValidKey(string? key) => key is not null && key.Length <= 200 && KeyPattern().IsMatch(key);

    /// <inheritdoc />
    public async Task<JsonElement?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var value = await _db.Settings.AsNoTracking().Where(s => s.Key == key).Select(static s => s.Value).SingleOrDefaultAsync(cancellationToken);
        return value is null ? null : Parse(value);
    }

    /// <inheritdoc />
    public async Task<T?> GetAsync<T>(string key, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        var element = await GetAsync(key, cancellationToken);
        return element is { } value ? JsonSerializer.Deserialize(value, typeInfo) : null;
    }

    /// <inheritdoc />
    public async Task SaveAsync(string key, JsonElement value, string? owner = null, CancellationToken cancellationToken = default)
    {
        if (!IsValidKey(key))
        {
            throw new ArgumentException($"设置键「{key}」不合法：小写字母开头，只能含字母、数字、点、连字符、下划线", nameof(key));
        }

        var json = value.ValueKind == JsonValueKind.Undefined ? "null" : value.GetRawText();
        var row = await _db.Settings.SingleOrDefaultAsync(s => s.Key == key, cancellationToken);
        JsonElement? before = null;
        if (row is null)
        {
            row = new SettingRecord { Key = key, Value = json, Owner = owner };
            _db.Settings.Add(row);
        }
        else
        {
            before = Parse(row.Value);
            row.Value = json;
            row.Owner = owner;
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _db.Entry(row).State = EntityState.Detached;
        }
        await ChangedAsync(new SettingChanged(key, before, Parse(json)), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var row = await _db.Settings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == key, cancellationToken);
        if (row is null)
        {
            return false;
        }

        await _db.Settings.Where(s => s.Key == key).ExecuteDeleteAsync(cancellationToken);
        await ChangedAsync(new SettingChanged(key, Parse(row.Value), null), cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(Func<CancellationToken, Task> write, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (_changes is not null || _db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("不能在已有事务中开启另一批设置写入。");

        var changes = new List<SettingChanged>();
        await using (var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken))
        {
            _changes = changes;
            try
            {
                await write(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            finally
            {
                _changes = null;
            }
        }
        foreach (var change in changes)
            await ChangedAsync(change, CancellationToken.None);
    }

    private async Task ChangedAsync(SettingChanged change, CancellationToken cancellationToken)
    {
        if (_changes is not null)
            _changes.Add(change);
        else
            await _hooks.DoAsync(SettingsHooks.Changed.For(change.Key), change, cancellationToken);
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [GeneratedRegex("^[a-z][a-z0-9._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
}

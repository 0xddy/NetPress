using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using NetPress.Hooks;

namespace NetPress.Settings;

/// <summary>
/// 设置的存储（表 <c>settings</c>：键、JSON 值、归属插件）。每组设置一行 JSON，按键读写；类型化的 <c>[SiteSettings]</c> 记录与自动设置页随后台加入（13「设置」）。请求作用域。
/// </summary>
public interface ISettingStore
{
    /// <summary>读原始 JSON。</summary>
    /// <param name="key">设置键，如 <c>netpress.theme.aurora</c>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>值；没有为 <see langword="null"/>。</returns>
    Task<JsonElement?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>读并反序列化。</summary>
    /// <typeparam name="T">设置类型。</typeparam>
    /// <param name="key">设置键。</param>
    /// <param name="typeInfo">源生成的类型信息。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>值；没有为 <see langword="null"/>。</returns>
    Task<T?> GetAsync<T>(string key, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken = default)
        where T : class;

    /// <summary>保存（新建或替换），触发 <c>Settings.Changed.For(key)</c>。</summary>
    /// <param name="key">设置键：小写字母开头，可含字母、数字、点、连字符、下划线。</param>
    /// <param name="value">JSON 值。</param>
    /// <param name="owner">归属插件；核心为 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    Task SaveAsync(string key, JsonElement value, string? owner = null, CancellationToken cancellationToken = default);

    /// <summary>删除。</summary>
    /// <param name="key">设置键。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否存在并已删除。</returns>
    Task<bool> DeleteAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary><c>Settings.Changed</c> 的参数。</summary>
/// <param name="Key">设置键。</param>
/// <param name="Before">改前的值；新建为 <see langword="null"/>。</param>
/// <param name="After">改后的值；删除为 <see langword="null"/>。</param>
public sealed record SettingChanged(string Key, JsonElement? Before, JsonElement? After);

/// <summary>在同一请求作用域内原子地保存多项设置，全部提交之后才发送变更钩子。</summary>
public interface ISettingBatch
{
    /// <summary>执行设置写入。操作失败时回滚，订阅方不会看到被撤销的变更。</summary>
    Task ExecuteAsync(Func<CancellationToken, Task> write, CancellationToken cancellationToken = default);
}

/// <summary>设置钩子。</summary>
public static class SettingsHooks
{
    /// <summary>某组设置保存或删除之后，以设置键为键。相当于 WordPress 的 <c>update_option_{option}</c>。</summary>
    public static readonly KeyedActionHook<SettingChanged> Changed = new("settings.changed");
}

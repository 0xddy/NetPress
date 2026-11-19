using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using NetPress.Settings;

namespace NetPress.Admin.Services;

/// <summary>
/// 声明式设置页（35 P23）的数据：按声明从通用设置存储读一行 JSON 对象拆成字段值，保存时把表单读成的值合回去
/// （没声明的属性原样保留，这样模块自己写进去的东西不会被页面抹掉）。内容字段 / 术语字段共用的字段编辑器注册表在这里同样适用。请求作用域。
/// </summary>
public sealed class AdminSettingsService(ISettingStore store, IAdminFieldEditorRegistry editors, IServiceProvider services)
{
    /// <summary>读当前值：JSON 对象的每个属性一项；没存过为空字典（字段的缺省值由编辑器按声明显示）。</summary>
    /// <param name="page">设置页。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>字段名 → 值。</returns>
    public async Task<IReadOnlyDictionary<string, JsonElement>> LoadAsync(AdminSettingsPage page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (await store.GetAsync(page.Key, cancellationToken) is { ValueKind: JsonValueKind.Object } stored)
        {
            foreach (var property in stored.EnumerateObject())
            {
                values[property.Name] = property.Value.Clone();
            }
        }

        // 没存过的字段显示声明的缺省值
        foreach (var field in page.Fields)
        {
            if (!values.ContainsKey(field.Name) && field.Default is { } fallback)
            {
                values[field.Name] = fallback;
            }
        }

        return values;
    }

    /// <summary>读表单（经字段编辑器注册表）。</summary>
    /// <param name="page">设置页。</param>
    /// <param name="form">提交的表单。</param>
    /// <param name="existing">当前值（没渲染的字段保留）。</param>
    /// <returns>值与逐字段错误。</returns>
    public AdminFieldFormResult Parse(AdminSettingsPage page, IFormCollection form, IReadOnlyDictionary<string, JsonElement>? existing)
    {
        ArgumentNullException.ThrowIfNull(page);
        return AdminFieldForm.Read(page.Fields, form, services, editors, existing, page.PluginId);
    }

    /// <summary>保存：声明的字段按新值写（没有值的去掉），没声明的属性原样保留。</summary>
    /// <param name="page">设置页。</param>
    /// <param name="values">表单读成的值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    public async Task SaveAsync(AdminSettingsPage page, IReadOnlyDictionary<string, JsonElement> values, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(values);
        var stored = await store.GetAsync(page.Key, cancellationToken);
        var merged = stored is { ValueKind: JsonValueKind.Object } ? (JsonNode.Parse(stored.Value.GetRawText()) as JsonObject ?? []) : [];
        foreach (var field in page.Fields)
        {
            if (values.TryGetValue(field.Name, out var value))
            {
                merged[field.Name] = JsonNode.Parse(value.GetRawText());
            }
            else
            {
                merged.Remove(field.Name);
            }
        }

        using var document = JsonDocument.Parse(merged.ToJsonString());
        await store.SaveAsync(page.Key, document.RootElement.Clone(), string.IsNullOrEmpty(page.PluginId) ? null : page.PluginId, cancellationToken);
    }
}

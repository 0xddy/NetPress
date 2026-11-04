using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Contents.Fields;

namespace NetPress.Admin.Services;

/// <summary>读表单得到的字段值与逐字段的错误。</summary>
/// <param name="Values">字段名 → 值（没有值的字段不在里面）。</param>
/// <param name="Errors">字段名 → 错误（完整一句）。</param>
public sealed record AdminFieldFormResult(IReadOnlyDictionary<string, JsonElement> Values, IReadOnlyDictionary<string, string> Errors)
{
    /// <summary>有没有错误。</summary>
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// 按字段定义读表单：每个字段交给注册表里对应类型的编辑器去读；必填没填给错误；没有编辑器的类型跳过（保留原值）。
/// 内容编辑页、术语页、设置页共用。
/// </summary>
public static class AdminFieldForm
{
    /// <summary>表单控件名的前缀。</summary>
    public const string Prefix = "field.";

    /// <summary>读一组字段。</summary>
    /// <param name="fields">字段定义。</param>
    /// <param name="form">提交的表单。</param>
    /// <param name="services">请求作用域的服务。</param>
    /// <param name="editors">编辑器注册表。</param>
    /// <param name="existing">原值（没有编辑器或表单里没渲染的字段保留它）。</param>
    /// <param name="pluginId">字段父声明所属模块。</param>
    /// <returns>值与错误。</returns>
    public static AdminFieldFormResult Read(
        IReadOnlyList<FieldDefinition> fields,
        IFormCollection form,
        IServiceProvider services,
        IAdminFieldEditorRegistry editors,
        IReadOnlyDictionary<string, JsonElement>? existing = null,
        string? pluginId = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(editors);
        var translator = services.GetRequiredService<IStringLocalizer>();
        var metadata = pluginId is null ? translator : services.GetRequiredService<IStringLocalizerFactory>().Create(pluginId, string.Empty);
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var name = Prefix + field.Name;
            var editor = editors.Find(field.Type);
            // 没有编辑器，或表单里根本没渲染这个控件（布尔字段除外：没勾就是没这一项）：保留原值
            if (editor is null || (!form.ContainsKey(name) && field.Type != FieldTypes.Boolean && !form.ContainsKey(name + ".present")))
            {
                if (existing is not null && existing.TryGetValue(field.Name, out var kept))
                {
                    values[field.Name] = kept;
                }

                continue;
            }

            var read = editor.Read(new AdminFieldPost(field with { Label = metadata[field.Label].Value }, name, form, services));
            if (read.Error is not null)
            {
                errors[field.Name] = read.Error;
                continue;
            }

            if (read.Value is { } value)
            {
                values[field.Name] = value;
            }
            else if (field.Required)
            {
                errors[field.Name] = translator["AdminFieldForm.IsRequired", metadata[field.Label].Value].Value;
            }
        }

        return new AdminFieldFormResult(values, errors);
    }

    /// <summary>表单控件名。</summary>
    /// <param name="field">字段。</param>
    /// <returns>控件名。</returns>
    public static string NameOf(FieldDefinition field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return Prefix + field.Name;
    }

    /// <summary>DOM id。</summary>
    /// <param name="field">字段。</param>
    /// <returns>id。</returns>
    public static string IdOf(FieldDefinition field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return "np-field-" + field.Name.Replace('_', '-');
    }
}

/// <summary>核心字段类型的读表单方法。</summary>
public static class AdminFieldReaders
{
    /// <summary>绑定文本允许显式空串；普通空表单仍按没有值处理，必填校验不变。</summary>
    /// <param name="post">表单。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue BindingText(AdminFieldPost post)
    {
        ArgumentNullException.ThrowIfNull(post);
        return !post.Field.Required && post.Form[post.Name + ".binding-empty"] == "1"
            && post.Form.TryGetValue(post.Name, out var values) && values.Count > 0 && values[^1] == string.Empty
            ? AdminFieldValue.Of(string.Empty)
            : AdminFieldValue.Text(post);
    }

    /// <summary>请求里的翻译器（校验错误按当前语言出）。</summary>
    private static IStringLocalizer Translator(AdminFieldPost post) => post.Services.GetRequiredService<IStringLocalizer>();

    /// <summary>站点时区里的本地时间（<c>datetime-local</c> 的 <c>yyyy-MM-ddTHH:mm</c>）→ ISO 8601。</summary>
    /// <param name="post">表单。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue DateTime(AdminFieldPost post)
    {
        ArgumentNullException.ThrowIfNull(post);
        var translator = Translator(post);
        if (post.Text() is not { } text)
        {
            return AdminFieldValue.None;
        }

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var withOffset) && (text.EndsWith('Z') || text.Contains('+', StringComparison.Ordinal) || text.LastIndexOf('-') > 10))
        {
            return AdminFieldValue.Of(withOffset.ToString("O", CultureInfo.InvariantCulture));
        }

        if (System.DateTime.TryParseExact(text, AdminClock.LocalFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            var zone = post.Services.GetService(typeof(AdminClock)) is AdminClock clock ? clock.Zone : TimeZoneInfo.Utc;
            var value = new DateTimeOffset(local, zone.GetUtcOffset(local));
            return AdminFieldValue.Of(value.ToString("O", CultureInfo.InvariantCulture));
        }

        return AdminFieldValue.Invalid(translator["AdminFieldForm.IsNotAValidTime", post.Field.Label].Value);
    }

    /// <summary>日期 <c>yyyy-MM-dd</c>。</summary>
    /// <param name="post">表单。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue Date(AdminFieldPost post)
    {
        ArgumentNullException.ThrowIfNull(post);
        var translator = Translator(post);
        return post.Text() is { } text
            ? DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? AdminFieldValue.Of(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : AdminFieldValue.Invalid(translator["AdminFieldForm.IsNotAValidDate", post.Field.Label].Value)
            : AdminFieldValue.None;
    }

    /// <summary>布尔：勾了为真，没勾为假（表单里没这一项也算假）。</summary>
    /// <param name="post">表单。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue Flag(AdminFieldPost post)
    {
        ArgumentNullException.ThrowIfNull(post);
        return AdminFieldValue.Of(post.Checked());
    }

    /// <summary>选项：单选一个字符串，多选一组字符串；必须在可选值里。</summary>
    /// <param name="post">表单。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue Choice(AdminFieldPost post)
    {
        ArgumentNullException.ThrowIfNull(post);
        var translator = Translator(post);
        var settings = Settings(post.Field);
        var options = settings?.Options ?? [];
        if (settings?.Multiple == true)
        {
            var chosen = post.Values();
            var bad = chosen.FirstOrDefault(c => !options.Contains(c, StringComparer.Ordinal));
            return bad is not null ? AdminFieldValue.Invalid(translator["AdminFieldForm.HasNoOptionNamed", post.Field.Label, bad].Value)
                : chosen.Count == 0 ? AdminFieldValue.None
                : AdminFieldValue.Of(chosen);
        }

        return post.Text() is { } one
            ? options.Contains(one, StringComparer.Ordinal) ? AdminFieldValue.Of(one) : AdminFieldValue.Invalid(translator["AdminFieldForm.HasNoOptionNamed", post.Field.Label, one].Value)
            : AdminFieldValue.None;
    }

    /// <summary>媒体：正整数 ID。</summary>
    /// <param name="post">表单。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue MediaId(AdminFieldPost post)
    {
        ArgumentNullException.ThrowIfNull(post);
        var translator = Translator(post);
        return post.Text() is { } text
            ? long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0 ? AdminFieldValue.Of(id) : AdminFieldValue.Invalid(translator["AdminFieldForm.RequiresAMediaItem", post.Field.Label].Value)
            : AdminFieldValue.None;
    }

    /// <summary>关联：<c>type:id</c> 或（设置了目标类型时）只填 <c>id</c>；多个用逗号、换行分隔。存成 <c>{ type, id }</c> 对象（多个为数组）。</summary>
    /// <param name="post">表单。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue Link(AdminFieldPost post)
    {
        ArgumentNullException.ThrowIfNull(post);
        var translator = Translator(post);
        var settings = post.Field.Settings is { } element ? JsonSerializer.Deserialize(element, FieldJsonContext.Default.RelationSettings) : null;
        var raw = post.Text();
        if (raw is null)
        {
            return AdminFieldValue.None;
        }

        var links = new List<ContentLink>();
        foreach (var part in raw.Split([',', '\n', '，', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) // i18n: ignore（全角逗号是分隔符，不是文案）
        {
            var colon = part.LastIndexOf(':');
            var type = colon > 0 ? part[..colon] : settings?.Target;
            var idText = colon > 0 ? part[(colon + 1)..] : part;
            if (type is null || !long.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                return AdminFieldValue.Invalid(translator["AdminFieldForm.MustBeAContentID", post.Field.Label, settings?.Target is null ? translator["AdminFieldForm.TypeID"].Value : translator["AdminFieldForm.Number"].Value].Value);
            }

            links.Add(new ContentLink { Type = type, Id = id });
        }

        if (links.Count == 0)
        {
            return AdminFieldValue.None;
        }

        return settings?.Multiple == true
            ? AdminFieldValue.Of(JsonSerializer.SerializeToElement(links.ToArray(), FieldJsonContext.Default.ContentLinkArray))
            : AdminFieldValue.Of(JsonSerializer.SerializeToElement(links[0], FieldJsonContext.Default.ContentLink));
    }

    /// <summary>选项字段的设置。</summary>
    /// <param name="field">字段。</param>
    /// <returns>设置；没有为 <see langword="null"/>。</returns>
    public static SelectSettings? Settings(FieldDefinition field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return field.Settings is { } element ? JsonSerializer.Deserialize(element, FieldJsonContext.Default.SelectSettings) : null;
    }
}

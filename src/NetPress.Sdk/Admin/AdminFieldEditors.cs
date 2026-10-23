using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using NetPress.Contents.Fields;

namespace NetPress.Admin;

/// <summary>
/// 后台表单里渲染一个字段时的上下文：字段定义、表单控件名、DOM id、当前值（存储形状）、上一次提交的错误。
/// 内容字段、术语字段、主题选项与设置页共用同一套编辑组件，所以这里不带「属于哪条内容」。
/// </summary>
/// <param name="Field">字段定义。</param>
/// <param name="Name">表单控件名（<c>field.{名}</c>；多值控件同名多个）。</param>
/// <param name="Id">DOM id（标签 <c>for</c> 用）。</param>
/// <param name="Value">当前值（存储形状）；没有为 <see langword="null"/>。</param>
/// <param name="Error">上一次提交这个字段的错误；没有为 <see langword="null"/>。</param>
/// <param name="Disabled">是否禁用（没有编辑权限时整表单只读）。</param>
public sealed record AdminFieldContext(FieldDefinition Field, string Name, string Id, JsonElement? Value, string? Error, bool Disabled)
{
    /// <summary>当前值作为字符串：字符串原样，数字 / 布尔取原文，其它为 <see langword="null"/>。</summary>
    public string? Text => Value switch
    {
        { ValueKind: JsonValueKind.String } element => element.GetString(),
        { ValueKind: JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False } element => element.GetRawText(),
        _ => null,
    };

    /// <summary>当前值作为字符串列表（数组的每个字符串项；单个字符串算一项）。</summary>
    public IReadOnlyList<string> Texts => Value switch
    {
        { ValueKind: JsonValueKind.Array } array => [.. array.EnumerateArray().Where(static e => e.ValueKind == JsonValueKind.String).Select(static e => e.GetString()!)],
        { ValueKind: JsonValueKind.String } element => [element.GetString()!],
        _ => [],
    };

    /// <summary>当前值是否为真（布尔字段）。</summary>
    public bool IsTrue => Value is { ValueKind: JsonValueKind.True };
}

/// <summary>读表单时的上下文：字段定义、控件名、整张表单、请求作用域的服务（时区、媒体库之类）。</summary>
/// <param name="Field">字段定义。</param>
/// <param name="Name">表单控件名。</param>
/// <param name="Form">提交的表单。</param>
/// <param name="Services">请求作用域的服务。</param>
public sealed record AdminFieldPost(FieldDefinition Field, string Name, IFormCollection Form, IServiceProvider Services)
{
    /// <summary>控件的值（去掉首尾空白）；没有或为空为 <see langword="null"/>。多个同名取最后一个。</summary>
    public string? Text() => Form.TryGetValue(Name, out var values) && values.Count > 0 && values[^1] is { } last && last.Trim() is { Length: > 0 } text ? text : null;

    /// <summary>控件的全部值（去掉空的）。</summary>
    public IReadOnlyList<string> Values() => Form.TryGetValue(Name, out var values) ? [.. values.Where(static v => !string.IsNullOrWhiteSpace(v)).Select(static v => v!.Trim())] : [];

    /// <summary>复选框是否勾上（表单里有这一项且不是 <c>false</c> / <c>0</c>）。</summary>
    public bool Checked() => Form.TryGetValue(Name, out var values) && values.Count > 0 && values[^1] is not ("false" or "0" or "");

    /// <summary>表单里有没有这个控件（没渲染出来的字段不该被清空）。</summary>
    public bool Present => Form.ContainsKey(Name);
}

/// <summary>读表单得到的字段值：<see cref="Value"/> 为 <see langword="null"/> 表示没有值（从字段集合里去掉）；<see cref="Error"/> 不为空表示没读成。</summary>
/// <param name="Value">值（存储形状）。</param>
/// <param name="Error">错误（完整一句，含字段名）。</param>
public readonly record struct AdminFieldValue(JsonElement? Value, string? Error)
{
    /// <summary>没有值。</summary>
    public static AdminFieldValue None => default;

    /// <summary>一个字符串。</summary>
    /// <param name="text">字符串。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue Of(string text) => new(JsonSerializer.SerializeToElement(text, FieldJsonContext.Default.String), null);

    /// <summary>一个整数。</summary>
    /// <param name="number">整数。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue Of(long number) => new(JsonSerializer.SerializeToElement(number, FieldJsonContext.Default.Int64), null);

    /// <summary>一个小数。</summary>
    /// <param name="number">小数。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue Of(decimal number) => new(JsonSerializer.SerializeToElement(number, FieldJsonContext.Default.Decimal), null);

    /// <summary>一个布尔。</summary>
    /// <param name="flag">布尔。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue Of(bool flag) => new(JsonSerializer.SerializeToElement(flag, FieldJsonContext.Default.Boolean), null);

    /// <summary>一组字符串。</summary>
    /// <param name="texts">字符串。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue Of(IReadOnlyList<string> texts) => new(JsonSerializer.SerializeToElement([.. texts], FieldJsonContext.Default.StringArray), null);

    /// <summary>任意 JSON。</summary>
    /// <param name="element">JSON。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue Of(JsonElement element) => new(element, null);

    /// <summary>没读成。</summary>
    /// <param name="error">错误（完整一句，含字段名）。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue Invalid(string error) => new(null, error);

    /// <summary>把文本按整数解析；解析不了给错误。</summary>
    /// <param name="post">表单。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue WholeNumber(AdminFieldPost post)
    {
        ArgumentNullException.ThrowIfNull(post);
        return post.Text() is { } text
            ? long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? Of(number) : Invalid($"「{post.Field.Label}」要填整数。")
            : None;
    }

    /// <summary>把文本按小数解析；解析不了给错误。</summary>
    /// <param name="post">表单。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue Number(AdminFieldPost post)
    {
        ArgumentNullException.ThrowIfNull(post);
        return post.Text() is { } text
            ? decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) ? Of(number) : Invalid($"「{post.Field.Label}」要填数字。")
            : None;
    }

    /// <summary>文本原样（空为没有值）。</summary>
    /// <param name="post">表单。</param>
    /// <returns>值。</returns>
    public static AdminFieldValue Text(AdminFieldPost post)
    {
        ArgumentNullException.ThrowIfNull(post);
        return post.Text() is { } text ? Of(text) : None;
    }
}

/// <summary>
/// 一种字段类型在后台怎么编辑：渲染用的 Blazor 组件（参数 <c>Field</c> 收 <see cref="AdminFieldContext"/>）与读表单的方法。
/// 核心类型（文本、数字、布尔、日期、选项、媒体、关联……）由后台子系统登记；插件给自己的字段类型登记，也可以替换核心类型的编辑器。
/// </summary>
public sealed record AdminFieldEditor
{
    /// <summary>字段类型名（<see cref="FieldTypes"/>）。</summary>
    public required string FieldType { get; init; }

    /// <summary>渲染组件：带 <c>[Parameter] AdminFieldContext Field</c> 的组件。</summary>
    public required Type Component { get; init; }

    /// <summary>读表单：把控件的值变成存储形状。</summary>
    public required Func<AdminFieldPost, AdminFieldValue> Read { get; init; }

    /// <summary>登记它的插件 ID（核心为空）。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>
/// 字段编辑器注册表：字段类型 → 编辑组件 + 读表单，只登记一次，内容字段、术语字段、主题选项与设置页共用。
/// 同一类型后登记的覆盖先登记的（插件可以换掉核心编辑器）。冻结后只读。
/// </summary>
public interface IAdminFieldEditorRegistry : IRegistry
{
    /// <summary>全部编辑器。</summary>
    IReadOnlyList<AdminFieldEditor> All { get; }

    /// <summary>某种字段类型的编辑器；没有为 <see langword="null"/>。</summary>
    /// <param name="fieldType">字段类型名。</param>
    /// <returns>编辑器。</returns>
    AdminFieldEditor? Find(string fieldType);

    /// <summary>登记（同名覆盖）。</summary>
    /// <param name="editor">编辑器。</param>
    void Add(AdminFieldEditor editor);
}

/// <summary><see cref="IAdminFieldEditorRegistry"/> 的便捷方法。</summary>
public static class AdminFieldEditorRegistryExtensions
{
    /// <summary>登记一种字段类型的编辑器。</summary>
    /// <typeparam name="TComponent">渲染组件（带 <c>[Parameter] AdminFieldContext Field</c>）。</typeparam>
    /// <param name="registry">注册表。</param>
    /// <param name="fieldType">字段类型名。</param>
    /// <param name="read">读表单。</param>
    public static void Add<TComponent>(this IAdminFieldEditorRegistry registry, string fieldType, Func<AdminFieldPost, AdminFieldValue> read)
        where TComponent : IComponent
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Add(new AdminFieldEditor { FieldType = fieldType, Component = typeof(TComponent), Read = read });
    }
}

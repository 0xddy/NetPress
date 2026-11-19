using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetPress.Themes;

/// <summary>主题选项的类型（16「theme.json」：与设置页同一套）。</summary>
public static class ThemeOptionTypes
{
    /// <summary>开关。</summary>
    public const string Boolean = "boolean";

    /// <summary>单行文本。</summary>
    public const string Text = "text";

    /// <summary>数字。</summary>
    public const string Number = "number";

    /// <summary>从 <see cref="ThemeOptionDeclaration.Options"/> 里选一个。</summary>
    public const string Select = "select";

    /// <summary>颜色（<c>#rgb</c> / <c>#rrggbb</c> / <c>#rrggbbaa</c>）。</summary>
    public const string Color = "color";

    /// <summary>媒体 ID。</summary>
    public const string Media = "media";

    /// <summary>菜单 ID。</summary>
    public const string Menu = "menu";

    /// <summary>内容 ID。</summary>
    public const string Content = "content";

    /// <summary>HTML 片段（按当前用户的能力清洗）。</summary>
    public const string Html = "html";

    /// <summary>可重复的一组子选项（<see cref="ThemeOptionDeclaration.Item"/>）。</summary>
    public const string List = "list";

    /// <summary>全部类型。</summary>
    public static IReadOnlyList<string> All { get; } = [Boolean, Text, Number, Select, Color, Media, Menu, Content, Html, List];
}

/// <summary>主题清单里声明的一个选项。后台按它生成表单，模板里 <c>theme.options.{name}</c> 读值。</summary>
/// <param name="Name">名字（清单 <c>options</c> 里的键）。</param>
/// <param name="Type">类型，见 <see cref="ThemeOptionTypes"/>。</param>
/// <param name="Label">标签。</param>
public sealed record ThemeOptionDeclaration(string Name, string Type, string Label)
{
    /// <summary>分组（标签页）。</summary>
    public string? Group { get; init; }

    /// <summary>说明。</summary>
    public string? Description { get; init; }

    /// <summary>默认值。</summary>
    public JsonElement? Default { get; init; }

    /// <summary><see cref="ThemeOptionTypes.Select"/> 的可选值。</summary>
    public IReadOnlyList<string> Options { get; init; } = [];

    /// <summary><see cref="ThemeOptionTypes.List"/> 每一项的子选项。</summary>
    public IReadOnlyList<ThemeOptionDeclaration> Item { get; init; } = [];

    /// <summary>从清单的 <c>options</c> 对象解析；类型不认识的条目跳过，缺 <c>type</c> 按文本。</summary>
    /// <param name="options">清单里的 <c>options</c>。</param>
    /// <returns>声明，按清单顺序。</returns>
    public static IReadOnlyList<ThemeOptionDeclaration> Parse(JsonElement? options)
    {
        if (options is not { ValueKind: JsonValueKind.Object } root)
        {
            return [];
        }

        var result = new List<ThemeOptionDeclaration>();
        foreach (var property in root.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(property.Name))
            {
                continue;
            }

            var declaration = ParseOne(property.Name, property.Value);
            if (declaration is not null)
            {
                result.Add(declaration);
            }
        }

        return result;
    }

    private static ThemeOptionDeclaration? ParseOne(string name, JsonElement element)
    {
        var type = element.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : ThemeOptionTypes.Text;
        if (!ThemeOptionTypes.All.Contains(type, StringComparer.Ordinal))
        {
            return null;
        }

        var label = element.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString()! : name;
        var choices = new List<string>();
        if (element.TryGetProperty("options", out var o) && o.ValueKind == JsonValueKind.Array)
        {
            foreach (var choice in o.EnumerateArray())
            {
                if (choice.ValueKind == JsonValueKind.String && choice.GetString() is { Length: > 0 } value)
                {
                    choices.Add(value);
                }
            }
        }

        var item = new List<ThemeOptionDeclaration>();
        if (type == ThemeOptionTypes.List && element.TryGetProperty("item", out var i) && i.ValueKind == JsonValueKind.Object)
        {
            foreach (var sub in i.EnumerateObject())
            {
                if (sub.Value.ValueKind == JsonValueKind.Object && ParseOne(sub.Name, sub.Value) is { } parsed && parsed.Type != ThemeOptionTypes.List)
                {
                    item.Add(parsed);
                }
            }
        }

        return new ThemeOptionDeclaration(name, type, label)
        {
            Group = element.TryGetProperty("group", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString() : null,
            Description = element.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null,
            Default = element.TryGetProperty("default", out var def) ? def.Clone() : null,
            Options = choices,
            Item = item,
        };
    }
}

/// <summary>一个风格变体（主题包 <c>styles/{id}.json</c>）：一份覆盖在主题之上的 <c>settings</c> 与 <c>styles</c>。</summary>
/// <param name="Id">文件名（不含扩展名）。</param>
/// <param name="Title">显示名。</param>
/// <param name="Settings">设计令牌覆盖。</param>
/// <param name="Styles">默认样式覆盖。</param>
public sealed record StyleVariation(string Id, string Title, JsonElement? Settings, JsonElement? Styles);

/// <summary>按主题 ID 存储的用户设置：选中的风格变体、选项值、用户全局样式。换主题再换回来还在。</summary>
public sealed record ThemeSettings
{
    /// <summary>空设置。</summary>
    public static ThemeSettings Empty { get; } = new();

    /// <summary>选中的风格变体 ID；<see langword="null"/> 用主题默认。</summary>
    [JsonPropertyName("variation")]
    public string? Variation { get; init; }

    /// <summary>选项值（名 → 值），没存的用清单默认值。</summary>
    [JsonPropertyName("options")]
    public JsonElement? Options { get; init; }

    /// <summary>用户全局样式：<c>{ "settings": {…}, "styles": {…} }</c>，叠在变体之上。</summary>
    [JsonPropertyName("styles")]
    public JsonElement? Styles { get; init; }
}

/// <summary>保存主题设置的结果。</summary>
public sealed record ThemeSettingsSaveResult
{
    private ThemeSettingsSaveResult()
    {
    }

    /// <summary>是否被拒绝。</summary>
    public bool Vetoed => Settings is null;

    /// <summary>保存后的设置（选项值已归一化、HTML 已清洗）。</summary>
    public ThemeSettings? Settings { get; private init; }

    /// <summary>错误。</summary>
    public IReadOnlyList<string> Messages { get; private init; } = [];

    /// <summary>成功。</summary>
    /// <param name="settings">设置。</param>
    /// <returns>结果。</returns>
    public static ThemeSettingsSaveResult Saved(ThemeSettings settings) => new() { Settings = settings };

    /// <summary>拒绝。</summary>
    /// <param name="messages">错误。</param>
    /// <returns>结果。</returns>
    public static ThemeSettingsSaveResult Rejected(IReadOnlyList<string> messages) => new() { Messages = messages };
}

/// <summary>主题设置的读写与主题的可选项（声明、变体）。保存会校验并让当前主题链的样式重算。请求作用域。</summary>
public interface IThemeSettingsStore
{
    /// <summary>读某个主题存的设置；没存过是 <see cref="ThemeSettings.Empty"/>。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>设置。</returns>
    Task<ThemeSettings> GetAsync(string themeId, CancellationToken cancellationToken = default);

    /// <summary>保存：变体必须存在，选项按声明校验（未声明的名字、类型不对、select 不在可选值里都拒绝），HTML 按能力清洗。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="settings">设置。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    Task<ThemeSettingsSaveResult> SaveAsync(string themeId, ThemeSettings settings, CancellationToken cancellationToken = default);

    /// <summary>某个主题可选的风格变体（含父主题的，子主题同名覆盖）。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <returns>变体。</returns>
    IReadOnlyList<StyleVariation> Variations(string themeId);

    /// <summary>某个主题声明的选项（含父主题的，子主题同名覆盖）。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <returns>声明。</returns>
    IReadOnlyList<ThemeOptionDeclaration> Declarations(string themeId);
}

/// <summary>在已授权的单个请求里预览当前主题的设置草稿。</summary>
public interface IThemeSettingsPreview
{
    /// <summary>校验草稿并在当前请求中使用它。持久化设置和其他请求的渲染不受影响。</summary>
    /// <param name="http">已授权的预览请求。</param>
    /// <param name="themeId">当前主题 ID。</param>
    /// <param name="settings">预览用设置。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>草稿的校验结果。</returns>
    Task<ThemeSettingsSaveResult> ApplyAsync(Microsoft.AspNetCore.Http.HttpContext http, string themeId, ThemeSettings settings, CancellationToken cancellationToken = default);
}

/// <summary>主题设置的 JSON 上下文（存进 <c>settings</c> 表）。</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ThemeSettings))]
public sealed partial class ThemeSettingsJsonContext : JsonSerializerContext;

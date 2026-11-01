using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using NetPress.Abilities;

namespace NetPress.Api.Models;

/// <summary>当前身份可调用的操作列表。</summary>
public sealed class AbilitiesResponse
{
    /// <summary>可见的操作定义。</summary>
    public IReadOnlyList<AbilityResponse> Items { get; set; } = [];
}

/// <summary>供客户端发现操作的描述数据。</summary>
public sealed class AbilityResponse
{
    /// <summary>操作的唯一名称。</summary>
    public string Name { get; set; } = "";

    /// <summary>显示名称。</summary>
    public string Title { get; set; } = "";

    /// <summary>操作说明。</summary>
    public string Description { get; set; } = "";

    /// <summary>根类型为对象的输入 JSON Schema。</summary>
    public JsonElement InputSchema { get; set; }

    /// <summary>根类型为对象的输出 JSON Schema。</summary>
    public JsonElement OutputSchema { get; set; }

    /// <summary>发现和调用操作所需的全部权限字符串。</summary>
    public IReadOnlyList<string> RequiredCapabilities { get; set; } = [];

    /// <summary>操作是否只读。</summary>
    public bool ReadOnly { get; set; }

    /// <summary>操作是否幂等。</summary>
    public bool Idempotent { get; set; }

    /// <summary>登记操作的插件 ID。</summary>
    public string PluginId { get; set; } = "";

    /// <summary>提取操作定义中供客户端展示的描述字段。</summary>
    /// <param name="definition">操作定义。</param>
    /// <param name="translator">当前请求翻译器。</param>
    /// <returns>操作描述。</returns>
    internal static AbilityResponse From(AbilityDefinition definition, IStringLocalizer translator) => new()
    {
        Name = definition.Name,
        Title = ApiText.Translate(translator, definition.Title),
        Description = ApiText.Translate(translator, definition.Description),
        InputSchema = ApiText.Schema(definition.InputSchema, translator),
        OutputSchema = ApiText.Schema(definition.OutputSchema, translator),
        RequiredCapabilities = definition.RequiredCapabilities,
        ReadOnly = definition.ReadOnly,
        Idempotent = definition.Idempotent,
        PluginId = definition.PluginId,
    };
}

/// <summary>操作端点专用的源生成 JSON 元数据。</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(AbilitiesResponse))]
[JsonSerializable(typeof(AbilityResponse))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(ProblemDetails))]
[JsonSerializable(typeof(string))]
internal sealed partial class AbilityJsonContext : JsonSerializerContext;

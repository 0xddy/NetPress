using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.Unicode;

namespace NetPress.Admin.Services;

/// <summary>JS 应用页的 <c>ctx</c>（19「JS 应用页」）：挂载点里那段 <c>application/json</c>，<c>mount(el, ctx)</c> 的第二个参数。</summary>
public sealed class AdminModuleContext
{
    /// <summary>REST 基址。</summary>
    public string ApiBase { get; set; } = "/api/v1";

    /// <summary>防伪令牌（cookie 登录调 REST 写接口时带）。</summary>
    public AdminModuleCsrf Csrf { get; set; } = new();

    /// <summary>当前用户。</summary>
    public AdminModuleUser User { get; set; } = new();

    /// <summary>界面语言。</summary>
    public string Locale { get; set; } = "zh-CN";

    /// <summary>编辑器的外部图片来源；没有正数上限时不显示。</summary>
    public long OpenverseMaxBytes { get; set; }

    /// <summary>这一页。</summary>
    public AdminModulePageInfo Page { get; set; } = new();

    /// <summary>宿主组件传给本次模块挂载的配置。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Data { get; set; }
}

/// <summary>防伪令牌与它的头名。</summary>
public sealed class AdminModuleCsrf
{
    /// <summary>头名。</summary>
    public string Header { get; set; } = "X-CSRF-Token";

    /// <summary>令牌。</summary>
    public string Token { get; set; } = "";
}

/// <summary>当前用户的身份与能力。</summary>
public sealed class AdminModuleUser
{
    /// <summary>用户 ID。</summary>
    public long Id { get; set; }

    /// <summary>显示名。</summary>
    public string Name { get; set; } = "";

    /// <summary>拥有的能力（已排序）。</summary>
    public IReadOnlyList<string> Capabilities { get; set; } = [];

    /// <summary>当前用户是否能新建用户样板，含站点内容授权规则。</summary>
    public bool CanCreatePatterns { get; set; }
}

/// <summary>这一页的地址、标题与登记它的插件。</summary>
public sealed class AdminModulePageInfo
{
    /// <summary>页面地址。</summary>
    public string Url { get; set; } = "";

    /// <summary>标题。</summary>
    public string Title { get; set; } = "";

    /// <summary>登记它的插件；核心为 <c>netpress</c>。</summary>
    public string PluginId { get; set; } = "";
}

/// <summary>把 <see cref="AdminModuleContext"/> 写成嵌在页面里的 JSON。</summary>
public static class AdminModuleJson
{
    // 放行全部 Unicode（中文不变 \uXXXX），HTML 敏感字符照旧转义：'<' 出来是 <，所以 "</script" 不可能出现在里面
    private static readonly JsonTypeInfo<AdminModuleContext> TypeInfo =
        (JsonTypeInfo<AdminModuleContext>)new JsonSerializerOptions(AdminModuleJsonContext.Default.Options) { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) }
            .GetTypeInfo(typeof(AdminModuleContext));

    /// <summary>序列化成一行 JSON。</summary>
    /// <param name="context">上下文。</param>
    /// <returns>JSON。</returns>
    public static string Write(AdminModuleContext context) => JsonSerializer.Serialize(context, TypeInfo);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AdminModuleContext))]
internal sealed partial class AdminModuleJsonContext : JsonSerializerContext
{
}

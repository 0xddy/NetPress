using System.Security.Claims;
using System.Text.Json;
using NetPress.Hooks;

namespace NetPress.Abilities;

/// <summary>可发现、可调用的操作。权限仍由用户能力与资源授权决定。</summary>
public sealed record AbilityDefinition
{
    /// <summary>唯一名称，使用字母、数字、点、下划线或连字符，如 <c>core.post.create-draft</c>。</summary>
    public required string Name { get; init; }

    /// <summary>显示名称。</summary>
    public required string Title { get; init; }

    /// <summary>操作说明，供客户端展示。</summary>
    public required string Description { get; init; }

    /// <summary>输入的 JSON Schema，根类型为对象。</summary>
    public required JsonElement InputSchema { get; init; }

    /// <summary>输出的 JSON Schema，根类型为对象。</summary>
    public required JsonElement OutputSchema { get; init; }

    /// <summary>发现与调用时必须全部具备的权限，令牌范围也参与检查。</summary>
    public IReadOnlyList<string> RequiredCapabilities { get; init; } = [];

    /// <summary>是否只读，供客户端展示操作性质。</summary>
    public bool ReadOnly { get; init; }

    /// <summary>重复执行是否产生相同结果，供客户端展示操作性质。</summary>
    public bool Idempotent { get; init; }

    /// <summary>逻辑分类，如 <c>site</c>、<c>content</c>、<c>taxonomy</c>；空串表示未分类。</summary>
    public string Category { get; init; } = "";

    /// <summary>非只读操作是否具有破坏性（如删除或不可逆覆写）；未指定时对只读操作视为 <see langword="false"/>、非只读操作视为 <see langword="true"/>。</summary>
    public bool? Destructive { get; init; }

    /// <summary>是否与站点外部的开放世界实体交互（如外部网络或第三方 API）；默认为 <see langword="false"/>。</summary>
    public bool OpenWorld { get; init; }

    /// <summary>是否允许通过 MCP 协议对外暴露；默认为 <see langword="true"/>。</summary>
    public bool ExposeToMcp { get; init; } = true;

    /// <summary>执行器。访问具体内容时仍须调用资源授权服务。</summary>
    public required Func<AbilityExecutionContext, ValueTask<JsonElement>> Execute { get; init; }

    /// <summary>登记者的插件 ID，由注册表填写。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>一次操作调用的身份、输入及请求作用域。</summary>
/// <param name="User">已认证身份。</param>
/// <param name="Input">通过输入 schema 校验的参数。</param>
/// <param name="Services">当前 Shell 的请求作用域服务。</param>
/// <param name="CancellationToken">请求取消令牌。</param>
public sealed record AbilityExecutionContext(ClaimsPrincipal User, JsonElement Input, IServiceProvider Services, CancellationToken CancellationToken);

/// <summary>只读资源读取返回的内容项（文本或二进制）。</summary>
public sealed record AbilityResourceContent
{
    /// <summary>资源规范 URI。</summary>
    public required string Uri { get; init; }

    /// <summary>媒体类型，默认 <c>application/json</c>。</summary>
    public string MimeType { get; init; } = "application/json";

    /// <summary>文本内容；与 <see cref="Data"/> 二选一。</summary>
    public string? Text { get; init; }

    /// <summary>二进制内容；与 <see cref="Text"/> 二选一。</summary>
    public ReadOnlyMemory<byte>? Data { get; init; }
}

/// <summary>一次只读资源读取的身份、URI、模板参数与请求作用域。</summary>
/// <param name="User">已认证身份。</param>
/// <param name="Uri">实际请求的规范资源 URI。</param>
/// <param name="Parameters">从 URI 模板提取的命名参数；静态资源为空字典。</param>
/// <param name="Services">当前 Shell 的请求作用域服务。</param>
/// <param name="CancellationToken">请求取消令牌。</param>
public sealed record AbilityResourceReadContext(
    ClaimsPrincipal User,
    string Uri,
    IReadOnlyDictionary<string, string> Parameters,
    IServiceProvider Services,
    CancellationToken CancellationToken);

/// <summary>静态只读资源定义（固定 URI，如 <c>netpress://site/info</c>），供 MCP 与自动化客户端直接读取站点上下文。</summary>
public sealed record AbilityResourceDefinition
{
    /// <summary>唯一规范绝对 URI，如 <c>netpress://site/info</c>。</summary>
    public required string Uri { get; init; }

    /// <summary>唯一名称，遵循操作命名规范。</summary>
    public required string Name { get; init; }

    /// <summary>显示标题。</summary>
    public required string Title { get; init; }

    /// <summary>资源说明。</summary>
    public required string Description { get; init; }

    /// <summary>媒体类型，默认 <c>application/json</c>。</summary>
    public string MimeType { get; init; } = "application/json";

    /// <summary>逻辑分类。</summary>
    public string Category { get; init; } = "";

    /// <summary>发现与读取时必须全部具备的权限，令牌范围也参与检查。</summary>
    public IReadOnlyList<string> RequiredCapabilities { get; init; } = [];

    /// <summary>是否允许通过 MCP 协议对外暴露；默认为 <see langword="true"/>。</summary>
    public bool ExposeToMcp { get; init; } = true;

    /// <summary>读取器。涉及具体内容时仍须调用资源授权服务。</summary>
    public required Func<AbilityResourceReadContext, ValueTask<AbilityResourceContent>> Read { get; init; }

    /// <summary>登记者的插件 ID，由注册表填写。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>URI 模板只读资源定义（RFC 6570 简单变量模板，如 <c>netpress://content/{type}/{id}</c>）。</summary>
public sealed record AbilityResourceTemplateDefinition
{
    /// <summary>唯一 URI 模板，至少包含一个 <c>{name}</c> 占位符。</summary>
    public required string UriTemplate { get; init; }

    /// <summary>唯一名称，遵循操作命名规范。</summary>
    public required string Name { get; init; }

    /// <summary>显示标题。</summary>
    public required string Title { get; init; }

    /// <summary>资源模板说明。</summary>
    public required string Description { get; init; }

    /// <summary>媒体类型，默认 <c>application/json</c>。</summary>
    public string MimeType { get; init; } = "application/json";

    /// <summary>逻辑分类。</summary>
    public string Category { get; init; } = "";

    /// <summary>发现与读取时必须全部具备的权限，令牌范围也参与检查。</summary>
    public IReadOnlyList<string> RequiredCapabilities { get; init; } = [];

    /// <summary>是否允许通过 MCP 协议对外暴露；默认为 <see langword="true"/>。</summary>
    public bool ExposeToMcp { get; init; } = true;

    /// <summary>读取器。涉及具体内容时仍须调用资源授权服务。</summary>
    public required Func<AbilityResourceReadContext, ValueTask<AbilityResourceContent>> Read { get; init; }

    /// <summary>登记者的插件 ID，由注册表填写。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>提示词消息角色。</summary>
public enum AbilityPromptRole
{
    /// <summary>用户消息。</summary>
    User,

    /// <summary>助手消息。</summary>
    Assistant,
}

/// <summary>提示词模板的参数定义。</summary>
public sealed record AbilityPromptArgument
{
    /// <summary>参数名。</summary>
    public required string Name { get; init; }

    /// <summary>显示标题；可选。</summary>
    public string? Title { get; init; }

    /// <summary>参数说明。</summary>
    public required string Description { get; init; }

    /// <summary>是否必填。</summary>
    public bool Required { get; init; }
}

/// <summary>提示词模板渲染出的单条文本消息。</summary>
/// <param name="Role">消息角色。</param>
/// <param name="Text">消息正文。</param>
public sealed record AbilityPromptMessage(AbilityPromptRole Role, string Text);

/// <summary>提示词模板的渲染结果。</summary>
/// <param name="Description">本次渲染结果的简要说明；可选。</param>
/// <param name="Messages">有序消息列表。</param>
public sealed record AbilityPromptResult(string? Description, IReadOnlyList<AbilityPromptMessage> Messages);

/// <summary>一次提示词获取的身份、参数与请求作用域。</summary>
/// <param name="User">已认证身份。</param>
/// <param name="Arguments">调用方传入的字符串参数字典。</param>
/// <param name="Services">当前 Shell 的请求作用域服务。</param>
/// <param name="CancellationToken">请求取消令牌。</param>
public sealed record AbilityPromptContext(
    ClaimsPrincipal User,
    IReadOnlyDictionary<string, string> Arguments,
    IServiceProvider Services,
    CancellationToken CancellationToken);

/// <summary>可发现、可渲染的提示词模板定义。</summary>
public sealed record AbilityPromptDefinition
{
    /// <summary>唯一名称，遵循操作命名规范，如 <c>core.post.draft-review</c>。</summary>
    public required string Name { get; init; }

    /// <summary>显示标题。</summary>
    public required string Title { get; init; }

    /// <summary>提示词说明。</summary>
    public required string Description { get; init; }

    /// <summary>逻辑分类。</summary>
    public string Category { get; init; } = "";

    /// <summary>参数定义列表。</summary>
    public IReadOnlyList<AbilityPromptArgument> Arguments { get; init; } = [];

    /// <summary>发现与获取时必须全部具备的权限，令牌范围也参与检查。</summary>
    public IReadOnlyList<string> RequiredCapabilities { get; init; } = [];

    /// <summary>是否允许通过 MCP 协议对外暴露；默认为 <see langword="true"/>。</summary>
    public bool ExposeToMcp { get; init; } = true;

    /// <summary>提示词渲染器。涉及具体内容时仍须调用资源授权服务。</summary>
    public required Func<AbilityPromptContext, ValueTask<AbilityPromptResult>> Render { get; init; }

    /// <summary>登记者的插件 ID，由注册表填写。</summary>
    public string PluginId { get; init; } = "";
}

/// <summary>能力或 MCP 原语调用的种类。</summary>
public enum AbilityInvocationKind
{
    /// <summary>可调用操作（MCP Tool）。</summary>
    Tool,

    /// <summary>只读资源（MCP Resource 或 Resource Template）。</summary>
    Resource,

    /// <summary>提示词模板（MCP Prompt）。</summary>
    Prompt,
}

/// <summary>操作、资源或提示词执行前事件，可否决。</summary>
/// <param name="Kind">调用种类。</param>
/// <param name="Target">操作名、资源 URI 或提示词名。</param>
/// <param name="PluginId">定义归属插件 ID。</param>
/// <param name="User">当前调用者身份。</param>
public sealed record AbilityExecutingArgs(AbilityInvocationKind Kind, string Target, string PluginId, ClaimsPrincipal User) : VetoableArgs;

/// <summary>操作、资源或提示词执行后事件，供审计与观测插件订阅。</summary>
/// <param name="Kind">调用种类。</param>
/// <param name="Target">操作名、资源 URI 或提示词名。</param>
/// <param name="PluginId">定义归属插件 ID。</param>
/// <param name="User">当前调用者身份。</param>
/// <param name="Succeeded">是否成功。</param>
/// <param name="ErrorCode">失败时的稳定错误码；成功时为 <see langword="null"/>。</param>
/// <param name="Elapsed">执行耗时。</param>
public sealed record AbilityExecutedArgs(
    AbilityInvocationKind Kind,
    string Target,
    string PluginId,
    ClaimsPrincipal User,
    bool Succeeded,
    string? ErrorCode,
    TimeSpan Elapsed);

/// <summary>可调用操作、只读资源与提示词的执行钩子。</summary>
public static class AbilityHooks
{
    /// <summary>通过权限与输入校验后、实际执行前触发，处理器可调用 <see cref="VetoableArgs.Veto"/> 拦截调用。</summary>
    public static readonly ActionHook<AbilityExecutingArgs> Executing = new("ability.executing");

    /// <summary>执行完成后触发（含成功、业务失败、被否决与异常）。</summary>
    public static readonly ActionHook<AbilityExecutedArgs> Executed = new("ability.executed");
}

/// <summary>操作、只读资源与提示词注册表。插件在构建期通过 <c>shell.Abilities</c> 登记，Shell 冻结后只读。</summary>
public interface IAbilityRegistry : IRegistry
{
    /// <summary>全部操作定义，按登记顺序。</summary>
    IReadOnlyList<AbilityDefinition> All { get; }

    /// <summary>全部静态只读资源定义，按登记顺序。</summary>
    IReadOnlyList<AbilityResourceDefinition> Resources { get; }

    /// <summary>全部 URI 模板资源定义，按登记顺序。</summary>
    IReadOnlyList<AbilityResourceTemplateDefinition> ResourceTemplates { get; }

    /// <summary>全部提示词模板定义，按登记顺序。</summary>
    IReadOnlyList<AbilityPromptDefinition> Prompts { get; }

    /// <summary>按名称查找操作。</summary>
    /// <param name="name">名称。</param>
    /// <returns>定义，不存在时为空。</returns>
    AbilityDefinition? Find(string name);

    /// <summary>登记操作。同名冲突或无效 schema 会导致构建失败。</summary>
    /// <param name="definition">定义。</param>
    void Add(AbilityDefinition definition);

    /// <summary>移除操作。</summary>
    /// <param name="name">名称。</param>
    /// <returns>是否移除。</returns>
    bool Remove(string name);

    /// <summary>按规范 URI 查找静态资源。</summary>
    /// <param name="uri">资源 URI。</param>
    /// <returns>定义，不存在时为空。</returns>
    AbilityResourceDefinition? FindResource(string uri);

    /// <summary>登记静态只读资源。URI 冲突或无效会导致构建失败。</summary>
    /// <param name="definition">定义。</param>
    void AddResource(AbilityResourceDefinition definition);

    /// <summary>按规范 URI 移除静态资源。</summary>
    /// <param name="uri">资源 URI。</param>
    /// <returns>是否移除。</returns>
    bool RemoveResource(string uri);

    /// <summary>按模板字符串查找 URI 模板资源。</summary>
    /// <param name="uriTemplate">URI 模板。</param>
    /// <returns>定义，不存在时为空。</returns>
    AbilityResourceTemplateDefinition? FindResourceTemplate(string uriTemplate);

    /// <summary>按实际 URI 匹配首个命中的 URI 模板资源。</summary>
    /// <param name="uri">实际资源 URI。</param>
    /// <returns>命中的模板定义，未命中时为空。</returns>
    AbilityResourceTemplateDefinition? MatchResourceTemplate(string uri);

    /// <summary>登记 URI 模板只读资源。模板冲突或语法无效会导致构建失败。</summary>
    /// <param name="definition">定义。</param>
    void AddResourceTemplate(AbilityResourceTemplateDefinition definition);

    /// <summary>按模板字符串移除 URI 模板资源。</summary>
    /// <param name="uriTemplate">URI 模板。</param>
    /// <returns>是否移除。</returns>
    bool RemoveResourceTemplate(string uriTemplate);

    /// <summary>按名称查找提示词模板。</summary>
    /// <param name="name">名称。</param>
    /// <returns>定义，不存在时为空。</returns>
    AbilityPromptDefinition? FindPrompt(string name);

    /// <summary>登记提示词模板。同名冲突或参数定义无效会导致构建失败。</summary>
    /// <param name="definition">定义。</param>
    void AddPrompt(AbilityPromptDefinition definition);

    /// <summary>按名称移除提示词模板。</summary>
    /// <param name="name">名称。</param>
    /// <returns>是否移除。</returns>
    bool RemovePrompt(string name);
}

/// <summary>按当前身份发现和执行操作、只读资源及提示词的统一入口。</summary>
public interface IAbilityService
{
    /// <summary>列出当前用户可调用的操作。匿名身份返回空列表。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可见操作（展示文本与 schema 注解已按当前请求语言本地化）。</returns>
    ValueTask<IReadOnlyList<AbilityDefinition>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>验证权限和输入，再执行并校验输出。</summary>
    /// <param name="name">操作名。</param>
    /// <param name="input">输入对象。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>输出对象。</returns>
    /// <exception cref="AbilityException">操作不存在、无权限、输入或输出无效、或被钩子否决。</exception>
    ValueTask<JsonElement> ExecuteAsync(string name, JsonElement input, CancellationToken cancellationToken = default);

    /// <summary>列出当前用户可见的静态只读资源。匿名身份返回空列表。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可见资源。</returns>
    ValueTask<IReadOnlyList<AbilityResourceDefinition>> ListResourcesAsync(CancellationToken cancellationToken = default);

    /// <summary>列出当前用户可见的 URI 模板资源。匿名身份返回空列表。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可见资源模板。</returns>
    ValueTask<IReadOnlyList<AbilityResourceTemplateDefinition>> ListResourceTemplatesAsync(CancellationToken cancellationToken = default);

    /// <summary>按 URI 读取只读资源（优先精确匹配静态资源，其次按登记顺序匹配 URI 模板）。</summary>
    /// <param name="uri">资源 URI。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>资源内容。</returns>
    /// <exception cref="AbilityException">未认证、资源不存在、无权限或被钩子否决。</exception>
    ValueTask<AbilityResourceContent> ReadResourceAsync(string uri, CancellationToken cancellationToken = default);

    /// <summary>列出当前用户可见的提示词模板。匿名身份返回空列表。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可见提示词模板。</returns>
    ValueTask<IReadOnlyList<AbilityPromptDefinition>> ListPromptsAsync(CancellationToken cancellationToken = default);

    /// <summary>验证权限和必填参数后渲染提示词模板。</summary>
    /// <param name="name">提示词名。</param>
    /// <param name="arguments">调用方参数；可为空。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>渲染结果。</returns>
    /// <exception cref="AbilityException">未认证、提示词不存在、无权限、参数无效或被钩子否决。</exception>
    ValueTask<AbilityPromptResult> GetPromptAsync(string name, IReadOnlyDictionary<string, string>? arguments = null, CancellationToken cancellationToken = default);
}

/// <summary>操作、资源或提示词发现与执行失败，保留适合 REST 与 MCP 映射的错误码。</summary>
public sealed class AbilityException : Exception
{
    /// <summary>创建操作错误。</summary>
    /// <param name="code">稳定错误码。</param>
    /// <param name="message">说明。</param>
    public AbilityException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>稳定错误码。</summary>
    public string Code { get; }
}

using System.Security.Claims;
using System.Text.Json;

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

/// <summary>操作注册表。插件在构建期通过 <c>shell.Abilities</c> 登记，Shell 冻结后只读。</summary>
public interface IAbilityRegistry : IRegistry
{
    /// <summary>全部定义，按登记顺序。</summary>
    IReadOnlyList<AbilityDefinition> All { get; }

    /// <summary>按名称查找。</summary>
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
}

/// <summary>按当前身份发现和执行操作的统一入口。</summary>
public interface IAbilityService
{
    /// <summary>列出当前用户可调用的操作。匿名身份返回空列表。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可见操作。</returns>
    ValueTask<IReadOnlyList<AbilityDefinition>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>验证权限和输入，再执行并校验输出。</summary>
    /// <param name="name">操作名。</param>
    /// <param name="input">输入对象。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>输出对象。</returns>
    /// <exception cref="AbilityException">操作不存在、无权限、输入或输出无效。</exception>
    ValueTask<JsonElement> ExecuteAsync(string name, JsonElement input, CancellationToken cancellationToken = default);
}

/// <summary>操作发现或执行失败，保留适合 REST 与 MCP 映射的错误码。</summary>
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

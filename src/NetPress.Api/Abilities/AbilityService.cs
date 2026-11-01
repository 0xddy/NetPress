using System.Text.Json;
using NetPress.Abilities;
using NetPress.Localization;
using NetPress.Users;

namespace NetPress.Api.Abilities;

/// <summary>REST 与 MCP 共用的权限检查、schema 校验和执行入口。</summary>
internal sealed class AbilityService(AbilityRegistry registry, ICurrentUser user, ICapabilityChecker checker, IServiceProvider services, ITranslator translator) : IAbilityService
{
    public async ValueTask<IReadOnlyList<AbilityDefinition>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (!user.IsAuthenticated)
        {
            return [];
        }

        var visible = new List<AbilityDefinition>();
        foreach (var definition in registry.All)
        {
            if (await checker.HasAllAsync(user.Principal, definition.RequiredCapabilities, cancellationToken))
            {
                visible.Add(definition with { Title = translator[definition.Title], Description = translator[definition.Description] });
            }
        }

        return visible;
    }

    public async ValueTask<JsonElement> ExecuteAsync(string name, JsonElement input, CancellationToken cancellationToken = default)
    {
        if (!user.IsAuthenticated)
        {
            throw new AbilityException("unauthenticated", translator["请先登录"]);
        }

        var ability = registry.Get(name) ?? throw new AbilityException("not_found", translator["操作不存在"]);
        if (!await checker.HasAllAsync(user.Principal, ability.Definition.RequiredCapabilities, cancellationToken))
        {
            throw new AbilityException("forbidden", translator["没有执行此操作的权限"]);
        }

        if (input.ValueKind != JsonValueKind.Object || !ability.Input.Evaluate(input).IsValid)
        {
            throw new AbilityException("invalid_input", translator["输入不符合操作的 schema"]);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var output = await ability.Definition.Execute(new AbilityExecutionContext(user.Principal, input, services, cancellationToken));
        if (output.ValueKind != JsonValueKind.Object || !ability.Output.Evaluate(output).IsValid)
        {
            throw new AbilityException("invalid_output", translator["操作返回的数据不符合输出 schema"]);
        }

        return output;
    }
}

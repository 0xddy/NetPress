using System.Text.Json;
using Microsoft.Extensions.Localization;
using NetPress.Abilities;
using NetPress.Users;

namespace NetPress.Api.Abilities;

/// <summary>REST 与 MCP 共用的权限检查、schema 校验和执行入口。</summary>
internal sealed class AbilityService(AbilityRegistry registry, ICurrentUser user, ICapabilityChecker checker, IServiceProvider services, IStringLocalizer translator, IStringLocalizerFactory localizers) : IAbilityService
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
                var localizer = string.IsNullOrEmpty(definition.PluginId) ? translator : localizers.Create(definition.PluginId, string.Empty);
                visible.Add(definition with { Title = localizer[definition.Title], Description = localizer[definition.Description] });
            }
        }

        return visible;
    }

    public async ValueTask<JsonElement> ExecuteAsync(string name, JsonElement input, CancellationToken cancellationToken = default)
    {
        if (!user.IsAuthenticated)
        {
            throw new AbilityException("unauthenticated", translator["Ability.PleaseLogIn"]);
        }

        var ability = registry.Get(name) ?? throw new AbilityException("not_found", translator["Ability.AbilityNotFound"]);
        if (!await checker.HasAllAsync(user.Principal, ability.Definition.RequiredCapabilities, cancellationToken))
        {
            throw new AbilityException("forbidden", translator["Ability.YouDoNotHavePermissionToExecuteThisAbility"]);
        }

        if (input.ValueKind != JsonValueKind.Object || !ability.Input.Evaluate(input).IsValid)
        {
            throw new AbilityException("invalid_input", translator["Ability.TheInputDoesNotMatchTheOperationSSchema"]);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var output = await ability.Definition.Execute(new AbilityExecutionContext(user.Principal, input, services, cancellationToken));
        if (output.ValueKind != JsonValueKind.Object || !ability.Output.Evaluate(output).IsValid)
        {
            throw new AbilityException("invalid_output", translator["Ability.TheDataReturnedByTheAbilityDoesNotMatchThe"]);
        }

        return output;
    }
}

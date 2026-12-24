using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Json.Schema;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NetPress.Abilities;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Localization;
using NetPress.Users;

namespace NetPress.Api.Abilities;

/// <summary>REST 与 MCP 共用的权限检查、schema 校验、生命周期钩子和执行入口。</summary>
internal sealed class AbilityService(
    AbilityRegistry registry,
    ICurrentUser user,
    ICapabilityChecker checker,
    IServiceProvider services,
    IHooks hooks,
    IStringLocalizer translator,
    IStringLocalizerFactory localizers,
    ILogger<AbilityService> logger) : IAbilityService
{
    private static readonly IReadOnlyDictionary<string, string> EmptyDictionary = new Dictionary<string, string>(StringComparer.Ordinal);
    private static readonly EvaluationOptions SchemaValidationOptions = new()
    {
        OutputFormat = OutputFormat.List,
        IncludeApplicatorErrors = false,
    };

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
                var localizer = LocalizerFor(definition.PluginId);
                visible.Add(definition with
                {
                    Title = ApiText.Translate(localizer, definition.Title),
                    Description = ApiText.Translate(localizer, definition.Description),
                    InputSchema = ApiText.Schema(definition.InputSchema, localizer),
                    OutputSchema = ApiText.Schema(definition.OutputSchema, localizer),
                });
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

        if (input.ValueKind != JsonValueKind.Object)
        {
            throw new AbilityException("invalid_input", translator["Ability.TheInputDoesNotMatchTheOperationSSchema"]);
        }

        var inputEvaluation = ability.Input.Evaluate(input, SchemaValidationOptions);
        if (!inputEvaluation.IsValid)
        {
            throw new AbilityException("invalid_input", FormatValidationError(translator["Ability.TheInputDoesNotMatchTheOperationSSchema"].Value, inputEvaluation));
        }

        return await InvokeWithHooksAsync(
            AbilityInvocationKind.Tool,
            ability.Definition.Name,
            ability.Definition.PluginId,
            async () =>
            {
                var output = await ability.Definition.Execute(new AbilityExecutionContext(user.Principal, input, services, cancellationToken));
                if (output.ValueKind != JsonValueKind.Object)
                {
                    logger.LogError("操作 {AbilityName}（插件 {PluginId}）返回了非对象 JSON 值：{ValueKind}", ability.Definition.Name, ability.Definition.PluginId, output.ValueKind); // i18n: ignore — 开发者诊断。
                    throw new AbilityException("invalid_output", translator["Ability.TheDataReturnedByTheAbilityDoesNotMatchThe"]);
                }

                var outputEvaluation = ability.Output.Evaluate(output, SchemaValidationOptions);
                if (!outputEvaluation.IsValid)
                {
                    var summary = SummarizeErrors(outputEvaluation);
                    logger.LogError("操作 {AbilityName}（插件 {PluginId}）输出不符合其声明的 OutputSchema：{Details}", ability.Definition.Name, ability.Definition.PluginId, summary); // i18n: ignore — 开发者诊断。
                    throw new AbilityException("invalid_output", translator["Ability.TheDataReturnedByTheAbilityDoesNotMatchThe"]);
                }

                return output;
            },
            cancellationToken);
    }

    public async ValueTask<IReadOnlyList<AbilityResourceDefinition>> ListResourcesAsync(CancellationToken cancellationToken = default)
    {
        if (!user.IsAuthenticated)
        {
            return [];
        }

        var visible = new List<AbilityResourceDefinition>();
        foreach (var definition in registry.Resources)
        {
            if (await checker.HasAllAsync(user.Principal, definition.RequiredCapabilities, cancellationToken))
            {
                var localizer = LocalizerFor(definition.PluginId);
                visible.Add(definition with
                {
                    Title = ApiText.Translate(localizer, definition.Title),
                    Description = ApiText.Translate(localizer, definition.Description),
                });
            }
        }

        return visible;
    }

    public async ValueTask<IReadOnlyList<AbilityResourceTemplateDefinition>> ListResourceTemplatesAsync(CancellationToken cancellationToken = default)
    {
        if (!user.IsAuthenticated)
        {
            return [];
        }

        var visible = new List<AbilityResourceTemplateDefinition>();
        foreach (var definition in registry.ResourceTemplates)
        {
            if (await checker.HasAllAsync(user.Principal, definition.RequiredCapabilities, cancellationToken))
            {
                var localizer = LocalizerFor(definition.PluginId);
                visible.Add(definition with
                {
                    Title = ApiText.Translate(localizer, definition.Title),
                    Description = ApiText.Translate(localizer, definition.Description),
                });
            }
        }

        return visible;
    }

    public async ValueTask<AbilityResourceContent> ReadResourceAsync(string uri, CancellationToken cancellationToken = default)
    {
        if (!user.IsAuthenticated)
        {
            throw new AbilityException("unauthenticated", translator["Ability.PleaseLogIn"]);
        }

        if (string.IsNullOrWhiteSpace(uri))
        {
            throw new AbilityException("resource_not_found", translator[I18n.Mark("Ability.ResourceNotFound")]);
        }

        string pluginId;
        IReadOnlyList<string> requiredCapabilities;
        Func<AbilityResourceReadContext, ValueTask<AbilityResourceContent>> reader;
        IReadOnlyDictionary<string, string> parameters;

        if (registry.FindResource(uri) is { } staticResource)
        {
            pluginId = staticResource.PluginId;
            requiredCapabilities = staticResource.RequiredCapabilities;
            reader = staticResource.Read;
            parameters = EmptyDictionary;
        }
        else if (registry.TryMatchResourceTemplate(uri, out var template, out var matchedParameters) && template is not null)
        {
            pluginId = template.PluginId;
            requiredCapabilities = template.RequiredCapabilities;
            reader = template.Read;
            parameters = matchedParameters;
        }
        else
        {
            throw new AbilityException("resource_not_found", translator[I18n.Mark("Ability.ResourceNotFound")]);
        }

        if (!await checker.HasAllAsync(user.Principal, requiredCapabilities, cancellationToken))
        {
            throw new AbilityException("forbidden", translator["Ability.YouDoNotHavePermissionToExecuteThisAbility"]);
        }

        return await InvokeWithHooksAsync(
            AbilityInvocationKind.Resource,
            uri,
            pluginId,
            async () =>
            {
                var content = await reader(new AbilityResourceReadContext(user.Principal, uri, parameters, services, cancellationToken));
                if (content is null || string.IsNullOrWhiteSpace(content.Uri) || (content.Text is null) == (content.Data is null))
                {
                    logger.LogError("资源 {ResourceUri}（插件 {PluginId}）返回了无效内容（须提供 Uri 且 Text 与 Data 二选一）", uri, pluginId); // i18n: ignore — 开发者诊断。
                    throw new AbilityException("invalid_output", translator["Ability.TheDataReturnedByTheAbilityDoesNotMatchThe"]);
                }

                return content;
            },
            cancellationToken);
    }

    public async ValueTask<IReadOnlyList<AbilityPromptDefinition>> ListPromptsAsync(CancellationToken cancellationToken = default)
    {
        if (!user.IsAuthenticated)
        {
            return [];
        }

        var visible = new List<AbilityPromptDefinition>();
        foreach (var definition in registry.Prompts)
        {
            if (await checker.HasAllAsync(user.Principal, definition.RequiredCapabilities, cancellationToken))
            {
                var localizer = LocalizerFor(definition.PluginId);
                visible.Add(definition with
                {
                    Title = ApiText.Translate(localizer, definition.Title),
                    Description = ApiText.Translate(localizer, definition.Description),
                    Arguments =
                    [
                        .. definition.Arguments.Select(arg => arg with
                        {
                            Title = string.IsNullOrEmpty(arg.Title) ? arg.Title : ApiText.Translate(localizer, arg.Title),
                            Description = ApiText.Translate(localizer, arg.Description),
                        }),
                    ],
                });
            }
        }

        return visible;
    }

    public async ValueTask<AbilityPromptResult> GetPromptAsync(string name, IReadOnlyDictionary<string, string>? arguments = null, CancellationToken cancellationToken = default)
    {
        if (!user.IsAuthenticated)
        {
            throw new AbilityException("unauthenticated", translator["Ability.PleaseLogIn"]);
        }

        var prompt = registry.FindPrompt(name) ?? throw new AbilityException("prompt_not_found", translator[I18n.Mark("Ability.PromptNotFound")]);
        if (!await checker.HasAllAsync(user.Principal, prompt.RequiredCapabilities, cancellationToken))
        {
            throw new AbilityException("forbidden", translator["Ability.YouDoNotHavePermissionToExecuteThisAbility"]);
        }

        var args = arguments ?? EmptyDictionary;
        foreach (var argument in prompt.Arguments)
        {
            if (argument.Required && (!args.TryGetValue(argument.Name, out var value) || string.IsNullOrWhiteSpace(value)))
            {
                throw new AbilityException("invalid_input", translator[I18n.Mark("Ability.MissingRequiredPromptArgument"), argument.Name]);
            }
        }

        return await InvokeWithHooksAsync(
            AbilityInvocationKind.Prompt,
            prompt.Name,
            prompt.PluginId,
            async () =>
            {
                var result = await prompt.Render(new AbilityPromptContext(user.Principal, args, services, cancellationToken));
                if (result is null || result.Messages is null || result.Messages.Count == 0)
                {
                    logger.LogError("提示词 {PromptName}（插件 {PluginId}）返回了空消息列表", prompt.Name, prompt.PluginId); // i18n: ignore — 开发者诊断。
                    throw new AbilityException("invalid_output", translator["Ability.TheDataReturnedByTheAbilityDoesNotMatchThe"]);
                }

                return result;
            },
            cancellationToken);
    }

    private IStringLocalizer LocalizerFor(string pluginId) =>
        string.IsNullOrEmpty(pluginId) ? translator : localizers.Create(pluginId, string.Empty);

    private async ValueTask<T> InvokeWithHooksAsync<T>(
        AbilityInvocationKind kind,
        string target,
        string pluginId,
        Func<ValueTask<T>> action,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var started = Stopwatch.GetTimestamp();
        var succeeded = false;
        string? errorCode = null;
        T result = default!;
        Exception? failure = null;

        try
        {
            var executing = new AbilityExecutingArgs(kind, target, pluginId, user.Principal);
            await hooks.DoAsync(AbilityHooks.Executing, executing, cancellationToken);
            if (executing.IsVetoed)
            {
                throw new AbilityException("rejected", string.Join("; ", executing.VetoReasons));
            }

            result = await action();
            succeeded = true;
        }
        catch (OperationCanceledException ex)
        {
            errorCode = "cancelled";
            failure = ex;
        }
        catch (Exception ex)
        {
            errorCode = ErrorCodeOf(ex);
            failure = ex;
        }

        try
        {
            // 完成观测钩子独立于业务 try/catch 并使用 CancellationToken.None：
            // 保证每次调用（含 Executing 抛异常与取消）恰好通知一次，且观测异常不会破坏已完成的业务结果或引发二次失败通知。
            await hooks.DoAsync(
                AbilityHooks.Executed,
                new AbilityExecutedArgs(kind, target, pluginId, user.Principal, succeeded, errorCode, Stopwatch.GetElapsedTime(started)),
                CancellationToken.None);
        }
        catch (Exception hookException)
        {
            logger.LogError(hookException, "能力完成钩子执行失败：{Kind} {Target}（插件 {PluginId}）", kind, target, pluginId); // i18n: ignore — 开发者诊断。
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return result;
    }

    private static string ErrorCodeOf(Exception exception) => exception switch
    {
        AbilityException ability => ability.Code,
        ContentNotFoundException => "not_found",
        ContentConflictException => "conflict",
        ContentException => "content_error",
        UserNotFoundException => "not_found",
        UserConflictException => "conflict",
        UserException => "user_error",
        _ => "failed",
    };

    private static string FormatValidationError(string baseMessage, EvaluationResults results)
    {
        var details = SummarizeErrors(results);
        return string.IsNullOrEmpty(details) ? baseMessage : $"{baseMessage}: {details}";
    }

    private static string SummarizeErrors(EvaluationResults results)
    {
        var messages = new List<string>(5);
        CollectErrors(results, messages);
        return string.Join("; ", messages);
    }

    private static void CollectErrors(EvaluationResults node, List<string> messages)
    {
        if (messages.Count >= 5)
        {
            return;
        }

        if (node.Errors is { Count: > 0 })
        {
            var location = node.InstanceLocation.ToString();
            var prefix = string.IsNullOrEmpty(location) ? "$" : location;
            foreach (var (keyword, error) in node.Errors)
            {
                if (messages.Count >= 5)
                {
                    return;
                }

                var formatted = string.IsNullOrWhiteSpace(error) ? $"{prefix} ({keyword})" : $"{prefix}: {error}";
                if (!messages.Contains(formatted, StringComparer.Ordinal))
                {
                    messages.Add(formatted);
                }
            }
        }

        if (node.Details is { Count: > 0 })
        {
            foreach (var child in node.Details)
            {
                if (messages.Count >= 5)
                {
                    return;
                }

                CollectErrors(child, messages);
            }
        }
    }
}

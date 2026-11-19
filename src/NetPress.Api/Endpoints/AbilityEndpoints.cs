using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Abilities;
using NetPress.Api.Models;
using NetPress.Localization;

namespace NetPress.Api.Endpoints;

/// <summary>操作发现、详情与执行的 REST 端点。</summary>
public static class AbilityEndpoints
{
    /// <summary>映射需要登录的操作端点。</summary>
    /// <param name="api">API 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/abilities")
            .RequireAuthorization()
            .AddEndpointFilter(HandleAbilityExceptionAsync)
            .WithTags(I18n.Mark("PostSummary.Actions"));
        group.MapGet("/", ListAsync).WithName("ListAbilities").WithSummary(I18n.Mark("Ability.ListAbilitiesAvailableToTheCurrentUser"));
        group.MapGet("/{name}", GetAsync).WithName("GetAbility").WithSummary(I18n.Mark("Ability.ReadAnAbilityDefinitionAvailableToTheCurrentUser"));
        group.MapPost("/{name}/run", RunAsync).WithName("RunAbility").WithSummary(I18n.Mark("Ability.ExecuteAnAbilityAndReturnTheOutputObject"));
    }

    private static async Task<IResult> ListAsync(IAbilityService abilities, IStringLocalizer translator, IStringLocalizerFactory factory, CancellationToken cancellationToken)
    {
        var definitions = await abilities.ListAsync(cancellationToken);
        var response = new AbilitiesResponse { Items = [.. definitions.Select(definition => AbilityResponse.From(definition, factory.Create(definition.PluginId, string.Empty)))] };
        return Results.Json(response, AbilityJsonContext.Default.AbilitiesResponse);
    }

    private static async Task<IResult> GetAsync(string name, IAbilityService abilities, IStringLocalizer translator, IStringLocalizerFactory factory, CancellationToken cancellationToken)
    {
        var definitions = await abilities.ListAsync(cancellationToken);
        var definition = definitions.FirstOrDefault(ability => ability.Name == name);
        return definition is null
            ? Problems.Problem(StatusCodes.Status404NotFound, "Ability.AbilityNotFound", "Ability.AbilityNotFound", code: "not_found")
            : Results.Json(AbilityResponse.From(definition, factory.Create(definition.PluginId, string.Empty)), AbilityJsonContext.Default.AbilityResponse);
    }

    private static async Task<IResult> RunAsync(string name, [FromBody] JsonElement body, IAbilityService abilities, CancellationToken cancellationToken)
    {
        var output = await abilities.ExecuteAsync(name, body, cancellationToken);
        return Results.Json(output, AbilityJsonContext.Default.JsonElement);
    }

    private static async ValueTask<object?> HandleAbilityExceptionAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (AbilityException ex)
        {
            return Problem(ex.Code, ex.Message);
        }
    }

    private static IResult Problem(string code, string detail)
    {
        var (status, title) = code switch
        {
            "unauthenticated" => (StatusCodes.Status401Unauthorized, "Ability.PleaseLogIn"),
            "forbidden" => (StatusCodes.Status403Forbidden, "Ability.NoPermission"),
            "not_found" => (StatusCodes.Status404NotFound, "Ability.AbilityNotFound"),
            "invalid_input" => (StatusCodes.Status400BadRequest, I18n.Mark("Ability.InvalidInput")),
            "rejected" => (StatusCodes.Status422UnprocessableEntity, I18n.Mark("Ability.OperationDenied")),
            "invalid_output" => (StatusCodes.Status500InternalServerError, I18n.Mark("Ability.InvalidOutput")),
            _ => (StatusCodes.Status500InternalServerError, I18n.Mark("Ability.OperationFailed")),
        };
        // 未知插件错误码收敛为固定值，避免把动态文本暴露为协议错误码。
        var stableCode = code is "unauthenticated" or "forbidden" or "not_found" or "invalid_input" or "rejected" or "invalid_output" ? code : "failed";
        return Problems.Detail(status, title, detail, stableCode);
    }
}

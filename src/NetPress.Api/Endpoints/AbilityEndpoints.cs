using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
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
            .WithTags(I18n.Mark("操作"));
        group.MapGet("/", ListAsync).WithName("ListAbilities").WithSummary(I18n.Mark("列出当前身份可调用的操作"));
        group.MapGet("/{name}", GetAsync).WithName("GetAbility").WithSummary(I18n.Mark("读取当前身份可见的操作定义"));
        group.MapPost("/{name}/run", RunAsync).WithName("RunAbility").WithSummary(I18n.Mark("执行操作并返回输出对象"));
    }

    private static async Task<IResult> ListAsync(IAbilityService abilities, CancellationToken cancellationToken)
    {
        var definitions = await abilities.ListAsync(cancellationToken);
        var response = new AbilitiesResponse { Items = [.. definitions.Select(AbilityResponse.From)] };
        return Results.Json(response, AbilityJsonContext.Default.AbilitiesResponse);
    }

    private static async Task<IResult> GetAsync(string name, IAbilityService abilities, ITranslator translator, CancellationToken cancellationToken)
    {
        var definitions = await abilities.ListAsync(cancellationToken);
        var definition = definitions.FirstOrDefault(ability => ability.Name == name);
        return definition is null
            ? Problem(translator, "not_found", translator["操作不存在"])
            : Results.Json(AbilityResponse.From(definition), AbilityJsonContext.Default.AbilityResponse);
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
            return Problem(context.HttpContext.RequestServices.GetRequiredService<ITranslator>(), ex.Code, ex.Message);
        }
    }

    private static IResult Problem(ITranslator translator, string code, string detail)
    {
        var (status, title) = code switch
        {
            "unauthenticated" => (StatusCodes.Status401Unauthorized, translator["请先登录"]),
            "forbidden" => (StatusCodes.Status403Forbidden, translator["没有权限"]),
            "not_found" => (StatusCodes.Status404NotFound, translator["操作不存在"]),
            "invalid_input" => (StatusCodes.Status400BadRequest, translator["输入不合法"]),
            "rejected" => (StatusCodes.Status422UnprocessableEntity, translator["操作被拒绝"]),
            "invalid_output" => (StatusCodes.Status500InternalServerError, translator["输出不合法"]),
            _ => (StatusCodes.Status500InternalServerError, translator["操作失败"]),
        };
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Extensions = new Dictionary<string, object?> { ["code"] = code },
        };
        return Results.Json(problem, AbilityJsonContext.Default.ProblemDetails, statusCode: status, contentType: "application/problem+json");
    }
}

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Data;

namespace NetPress.Api.Endpoints;

/// <summary>
/// <c>/api/v1/setup</c>（安装向导 35 P27 的接口）：未安装时匿名可用，装好之后两个端点都消失（GET 404、POST 409）。
/// 校验与写入都在 <see cref="SiteInstaller"/> 里，与 <c>netpress install</c> 和向导页面同一套。
/// </summary>
public static class SetupEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var setup = api.MapGroup("/setup").WithTags("安装");  // i18n: ignore
        setup.MapGet("/", CheckAsync).WithName("GetSetup").WithSummary("未安装时给出安装前检查（数据库、目录可写、检测到的时区与语言）；已安装 404");  // i18n: ignore
        setup.MapPost("/", InstallAsync).WithName("Install").WithSummary("未安装时执行安装，201 给出各步结果；已安装 409；填的内容不对 422");  // i18n: ignore
    }

    private static async Task<IResult> CheckAsync(SiteInstaller installer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (await installer.IsInstalledAsync(cancellationToken))
        {
            return Problems.NotFound("Setup.TheSiteIsAlreadyInstalledTheSetupAPIIsClosed");
        }

        var check = await installer.CheckAsync(cancellationToken);
        return Results.Ok(new SetupCheckResponse(
            check.IsInstalled,
            check.Database,
            check.DatabaseLocation,
            check.PendingMigrations,
            check.TimeZone,
            check.Locale,
            check.CanInstall,
            [.. check.Items.Select(static item => new SetupCheckItemResponse(item.Key, item.Label, item.Detail, item.Ok, item.Required))]));
    }

    private static async Task<IResult> InstallAsync(HttpContext http, SetupRequest body, SiteInstaller installer, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (await installer.IsInstalledAsync(cancellationToken))
        {
            return Problems.Conflict("Setup.TheSiteIsAlreadyInstalledItCannotBeInstalledAgain");
        }

        LongOperationHeaders.Mark(http.Response);
        var result = await installer.InstallAsync(new SiteInstallRequest
        {
            Name = body.Name ?? "",
            Description = body.Description,
            Url = body.Url ?? "",
            Locale = string.IsNullOrWhiteSpace(body.Locale) ? "zh-CN" : body.Locale,
            TimeZone = string.IsNullOrWhiteSpace(body.TimeZone) ? SiteInstaller.LocalTimeZone() : body.TimeZone,
            AdminUserName = body.UserName ?? "",
            AdminEmail = body.Email ?? "",
            AdminPassword = body.Password ?? "",
        }, cancellationToken);

        return result.Outcome switch
        {
            SiteInstallOutcome.Installed => Results.Created("/api/v1/settings/site", Response(result)),
            SiteInstallOutcome.AlreadyInstalled => Problems.Conflict("Setup.TheSiteIsAlreadyInstalledItCannotBeInstalledAgain"),
            SiteInstallOutcome.Invalid => Problems.Rejected([.. result.FieldErrors.Values]),
            _ => Results.Json(Response(result), statusCode: StatusCodes.Status500InternalServerError),
        };
    }

    private static SetupResultResponse Response(SiteInstallResult result) => new(
        result.Succeeded,
        result.Site?.Name ?? "",
        result.Site?.PrimaryUrl ?? "",
        result.Descriptor?.Theme,
        result.Descriptor?.Version ?? 0,
        result.Admin?.UserName,
        result.Roles,
        result.Elapsed.TotalMilliseconds,
        [.. result.Steps.Select(static step => new SetupStepResponse(step.Key, step.Label, step.Detail, step.Ok, step.Error, step.Elapsed.TotalMilliseconds))]);
}

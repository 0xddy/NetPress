using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Localization;
using NetPress.Kernel.Shells;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>应用管理页的数据，包括已登记应用与当前用户的授权。</summary>
public sealed class ApplicationAdminModel
{
    /// <summary>当前用户是否具有管理全站应用的能力。</summary>
    public bool CanManageApplications { get; set; }

    /// <summary>已登记的公共客户端。</summary>
    public IReadOnlyList<OAuthApplication> Applications { get; set; } = [];

    /// <summary>当前用户仍有效的授权。</summary>
    public IReadOnlyList<OAuthGrant> Grants { get; set; } = [];

    /// <summary>可供应用申请的已注册能力。</summary>
    public IReadOnlyList<CapabilityDefinition> Capabilities { get; set; } = [];
}

/// <summary>通过 SDK 组装应用管理页，并执行创建、删除和撤销授权的表单动作。</summary>
public sealed class ApplicationAdminService(
    IOAuthApplicationService applications,
    ICapabilityRegistry capabilities,
    ICurrentUser user,
    ICapabilityChecker checker,
    IStringLocalizer translator)
{
    /// <summary>应用管理页地址。</summary>
    public const string PagePath = "/admin/applications";

    /// <summary>应用管理表单动作地址。</summary>
    public const string ActionPath = "/admin/_actions/applications";

    /// <summary>读取应用、当前用户授权与能力选项。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public async Task<ApplicationAdminModel> LoadAsync(CancellationToken cancellationToken = default)
    {
        var canManage = await checker.HasAsync(user.Principal, Users.Capabilities.SiteSettings, cancellationToken);
        return new ApplicationAdminModel
        {
            CanManageApplications = canManage,
            Applications = canManage ? await applications.ListAsync(cancellationToken) : [],
            Grants = await applications.ListGrantsAsync(cancellationToken),
            Capabilities = canManage ? [.. capabilities.All.OrderBy(static capability => capability.Name, StringComparer.Ordinal)] : [],
        };
    }

    /// <summary>执行已经过身份、能力与防伪校验的表单动作。</summary>
    /// <param name="form">表单字段。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>操作结果提示。</returns>
    public async Task<string> ExecuteAsync(IFormCollection form, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(form);
        switch (form["action"].ToString())
        {
            case "create":
                return await CreateAsync(form, cancellationToken);
            case "delete":
                return await applications.DeleteAsync(form["clientId"].ToString(), cancellationToken)
                    ? translator["ApplicationAdmin.ApplicationDeleted"].Value
                    : throw new UserException(translator["ApplicationAdmin.ApplicationNotFound"].Value);
            case "revoke":
                return await applications.RevokeGrantAsync(form["grantId"].ToString(), cancellationToken)
                    ? translator["ApplicationAdmin.AuthorizationRevoked"].Value
                    : throw new UserException(translator["ApplicationAdmin.TheGrantDoesNotExistOrDoesNotBelongTo"].Value);
            default:
                throw new UserException(translator["AccountAction.UnrecognizedAction"].Value);
        }
    }

    /// <summary>登记公共客户端。调用方先验证当前用户的管理权限。</summary>
    internal async Task<string> CreateAsync(IFormCollection form, CancellationToken cancellationToken)
    {
        var scopes = form["scopes"].OfType<string>().ToList();
        if (form["offlineAccess"].Any(static value => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)))
        {
            scopes.Add("offline_access");
        }

        await applications.CreateAsync(new OAuthApplicationDraft
        {
            Name = form["name"].ToString().Trim(),
            RedirectUris = form["redirectUris"].ToString().Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            Scopes = [.. scopes.Distinct(StringComparer.Ordinal)],
        }, cancellationToken);
        return translator["ApplicationAdmin.ApplicationAdded"].Value;
    }
}

/// <summary>应用管理的静态表单端点，沿用后台防伪校验、闪存提示与回跳方式。</summary>
internal sealed class ApplicationAdminEndpoints : IShellEndpointContributor
{
    public int Order => 100;

    public void Map(IEndpointRouteBuilder endpoints, ShellBuildContext context) =>
        endpoints.MapPost(ApplicationAdminService.ActionPath, SubmitAsync).DisableAntiforgery().ExcludeFromDescription();

    private static async Task SubmitAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        ICapabilityChecker checker,
        ApplicationAdminService service,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        try
        {
            await antiforgery.ValidateRequestAsync(http);
            var form = await http.Request.ReadFormAsync(cancellationToken);
            if (form["action"].ToString() is "create" or "delete"
                && !await checker.HasAsync(http.User, Capabilities.SiteSettings, cancellationToken))
            {
                throw new UnauthorizedAccessException(translator["ApplicationAdmin.YouDoNotHavePermissionToManageApplications"].Value);
            }

            AdminFlash.Success(http.Response, await service.ExecuteAsync(form, cancellationToken));
        }
        catch (AntiforgeryValidationException)
        {
            AdminFlash.Error(http.Response, translator["AdminAction.TheFormHasExpiredPleaseTryAgain"].Value);
        }
        catch (UserException exception)
        {
            AdminFlash.Error(http.Response, exception.Message);
        }
        catch (UnauthorizedAccessException exception)
        {
            AdminFlash.Error(http.Response, exception.Message);
        }

        http.Response.Redirect(ApplicationAdminService.PagePath);
    }
}

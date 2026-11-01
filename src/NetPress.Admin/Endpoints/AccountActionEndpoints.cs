using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NetPress.Admin.Components.Shared;
using NetPress.Admin.Services;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 个人资料页（35 P15）与编辑用户页里的纯动作：<c>POST /admin/_actions/account</c>。
/// 字段：<c>action</c>——<c>revoke:{令牌 ID}</c>（吊销自己的一个令牌）、<c>revoke-all</c>（吊销自己的全部令牌）、
/// <c>destroy-sessions</c>（注销登录：不带 <c>userId</c> 是自己、保留当前浏览器；带 <c>userId</c> 是别人，要 <c>users:edit</c>）、
/// <c>create-token</c>（只给脚本：字段同新建令牌表单）；<c>returnUrl</c>、防伪令牌。
/// 表单提交：做完写闪存 cookie、302 回 <c>returnUrl</c>。带 <c>ajax=1</c>（npui.js behaviors/account.ts 就地完成，照 WordPress 的
/// application-passwords.js 与 user-profile.js 的 destroy-sessions）：回 JSON <see cref="AccountActionResponse"/>。
/// 资料与改密码是页面上的命名表单（失败要带回用户填的值），不走这里。
/// </summary>
public static class AccountActionEndpoints
{
    /// <summary>动作端点的地址。</summary>
    public const string Path = "/admin/_actions/account";

    /// <summary>吊销动作的前缀：<c>revoke:{令牌 ID}</c>。</summary>
    public const string Revoke = "revoke:";

    /// <summary>吊销全部令牌。</summary>
    public const string RevokeAll = "revoke-all";

    /// <summary>注销登录（WordPress 的「注销除此之外的所有会话」/「注销所有会话」）。</summary>
    public const string DestroySessions = "destroy-sessions";

    /// <summary>就地新建令牌（只给脚本）。</summary>
    public const string CreateToken = "create-token";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(Path, PostAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task PostAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        IAccessTokenService tokens,
        ICurrentUser current,
        ICapabilityChecker checker,
        IUserDirectory users,
        AccountService account,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true || current.Id is not { } userId)
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        var ajax = form["ajax"].ToString() == "1";
        var returnUrl = AdminPaths.Local(form["returnUrl"].ToString()) ?? AdminPaths.Account;
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            await DoneAsync(http, ajax, returnUrl, Fail(translator["AccountAction.TheFormHasExpiredPleaseRefreshThePage"].Value), translator, cancellationToken);
            return;
        }

        var action = form["action"].ToString();
        AccountActionResponse result;
        if (action.StartsWith(Revoke, StringComparison.Ordinal))
        {
            result = long.TryParse(action[Revoke.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0
                ? await tokens.RevokeAsync(id, userId, cancellationToken) ? Ok(translator["Account.TokenRevoked"].Value) : Fail(translator["AccountAction.ThisTokenNoLongerExists"].Value)
                : Fail(translator["AccountAction.NoItemsSelected"].Value);
        }
        else if (action == RevokeAll)
        {
            var count = 0;
            foreach (var token in await tokens.ListAsync(userId, cancellationToken))
            {
                if (token.RevokedAt is null && await tokens.RevokeAsync(token.Id, userId, cancellationToken))
                {
                    count++;
                }
            }

            result = count > 0 ? Ok(translator["Account.AllTokensRevoked"].Value) : Fail(translator["AccountAction.NoTokensToRevoke"].Value);
        }
        else if (action == DestroySessions)
        {
            result = await SessionsAsync(http, form, checker, users, userId, translator, cancellationToken);
        }
        else if (action == CreateToken && ajax)
        {
            result = await CreateAsync(http, form, account, translator, cancellationToken);
        }
        else
        {
            result = Fail(translator["AccountAction.UnrecognizedAction"].Value);
        }

        await DoneAsync(http, ajax, returnUrl, result, translator, cancellationToken);
    }

    /// <summary>注销登录：自己——换安全戳、保留当前浏览器（「您已成功注销除此之外的所有会话。」）；别人——要 <c>users:edit</c>（「已成功注销 某某 的会话。」）。</summary>
    private static async Task<AccountActionResponse> SessionsAsync(HttpContext http, IFormCollection form, ICapabilityChecker checker, IUserDirectory users, long userId, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var target = long.TryParse(form["userId"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var other) && other > 0 ? other : userId;
        if (target != userId && !await checker.HasAsync(http.User, Capabilities.UsersEdit, cancellationToken))
        {
            return Fail(translator["AccountAction.YouDoNotHavePermission"].Value);
        }

        var user = await users.GetAsync(target, cancellationToken);
        if (user is null || !await AdminSessions.DestroyAsync(http, target))
        {
            return Fail(translator["AccountAction.ThisUserNoLongerExists"].Value);
        }

        return Ok(target == userId ? translator["AccountAction.YouHaveSuccessfullySignedOutOfAllSessionsExceptThis"].Value : translator["AccountAction.SignedOutTheSessionsFor", user.DisplayName].Value);
    }

    /// <summary>就地新建令牌：校验同页面表单；成了回明文与画好的那一行。</summary>
    private static async Task<AccountActionResponse> CreateAsync(HttpContext http, IFormCollection form, AccountService account, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var outcome = await account.CreateTokenAsync(AccountService.ParseToken(form), cancellationToken);
        if (outcome is not AccountOutcome.TokenCreated created)
        {
            return Fail(outcome is AccountOutcome.Invalid { Errors.Count: > 0 } invalid ? invalid.Errors[0] : translator["Account.ItWasNotCreated"].Value);
        }

        var row = (await account.TokenRowsAsync(cancellationToken)).FirstOrDefault(r => r.Token.Id == created.Created.Token.Id);
        string? html = null;
        if (row is not null)
        {
            await using var renderer = new HtmlRenderer(http.RequestServices, http.RequestServices.GetRequiredService<ILoggerFactory>());
            html = await renderer.Dispatcher.InvokeAsync(async () =>
                (await renderer.RenderComponentAsync<TokenRow>(ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(TokenRow.Row)] = row }))).ToHtmlString());
        }

        return new AccountActionResponse { Ok = true, Name = created.Created.Token.Name, Secret = created.Created.Secret, Row = html };
    }

    private static async Task DoneAsync(HttpContext http, bool ajax, string returnUrl, AccountActionResponse result, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (ajax)
        {
            // 没做成也回 200：脚本按 ok 判断（WordPress 的 admin-ajax 同样回 200）
            http.Response.StatusCode = StatusCodes.Status200OK;
            http.Response.Headers.CacheControl = "no-store";
            await http.Response.WriteAsJsonAsync(result, AccountActionJsonContext.Default.AccountActionResponse, cancellationToken: cancellationToken);
            return;
        }

        if (result.Ok)
        {
            AdminFlash.Success(http.Response, result.Message ?? translator["AccountAction.Completed"].Value);
        }
        else
        {
            AdminFlash.Error(http.Response, result.Error ?? translator["Comments.ThatDidNotWork"].Value);
        }

        http.Response.Redirect(returnUrl);
    }

    private static AccountActionResponse Ok(string message) => new() { Ok = true, Message = message };

    private static AccountActionResponse Fail(string error) => new() { Ok = false, Error = error };
}

/// <summary>就地完成一个账户动作的结果。</summary>
public sealed record AccountActionResponse
{
    /// <summary>做成了没有。</summary>
    public bool Ok { get; init; }

    /// <summary>做成后的一句（出在页面上的提示）。</summary>
    public string? Message { get; init; }

    /// <summary>没做成的原因。</summary>
    public string? Error { get; init; }

    /// <summary>新建的令牌名。</summary>
    public string? Name { get; init; }

    /// <summary>新建的令牌明文（只在这一次的响应里）。</summary>
    public string? Secret { get; init; }

    /// <summary>新建的令牌在表格里的那一行。</summary>
    public string? Row { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AccountActionResponse))]
internal sealed partial class AccountActionJsonContext : JsonSerializerContext;

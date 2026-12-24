using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Api.Models;
using NetPress.Contents;
using NetPress.Routing;
using NetPress.Users;

namespace NetPress.Api.Endpoints;

/// <summary><c>/api/v1/users</c>、<c>/api/v1/me</c>（当前用户、改密码、个人访问令牌）、<c>/api/v1/account</c>（cookie 登录 / 登出 / 防伪令牌）。</summary>
public static class UserEndpoints
{
    /// <summary>映射。</summary>
    /// <param name="api">v1 分组。</param>
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var users = api.MapGroup("/users").WithTags("用户");  // i18n: ignore
        users.MapGet("/authors", AuthorsAsync).WithName("ListAuthorOptions").RequireAuthorization();
        users.MapGet("/", ListAsync).WithName("ListUsers").RequireCapability(Capabilities.UsersList);
        users.MapPost("/", CreateAsync).WithName("CreateUser").RequireCapability(Capabilities.UsersCreate);
        users.MapGet("/{id:long}", GetAsync).WithName("GetUser");
        users.MapPut("/{id:long}", UpdateAsync).WithName("UpdateUser");
        users.MapDelete("/{id:long}", DeleteAsync).WithName("DeleteUser").RequireCapability(Capabilities.UsersDelete);
        users.MapPost("/{id:long}/unlock", UnlockAsync).WithName("UnlockUser").WithSummary("解锁：清掉锁定与登录失败计数").RequireCapability(Capabilities.UsersEdit);  // i18n: ignore
        users.MapPost("/{id:long}/password", ResetPasswordAsync).WithName("ResetUserPassword").WithSummary("管理员重置别人的密码（不要当前密码）；改自己的走 POST /me/password").RequireCapability(Capabilities.UsersEdit);  // i18n: ignore

        var me = api.MapGroup("/me").WithTags("当前用户");  // i18n: ignore
        me.MapGet("/", MeAsync).WithName("GetMe").WithSummary("当前用户：用户字段加上他拥有的全部能力（capabilities）");  // i18n: ignore
        me.MapPut("/", UpdateMeAsync).WithName("UpdateMe");
        me.MapPost("/password", ChangePasswordAsync).WithName("ChangePassword").WithSummary("改密码（要当前密码）");  // i18n: ignore
        me.MapGet("/tokens", ListTokensAsync).WithName("ListTokens");
        me.MapPost("/tokens", CreateTokenAsync).WithName("CreateToken").WithSummary("创建个人访问令牌：明文只返回这一次；令牌登录的请求不能再创建令牌");  // i18n: ignore
        me.MapDelete("/tokens/{id:long}", RevokeTokenAsync).WithName("RevokeToken");

        var account = api.MapGroup("/account").WithTags("账户");  // i18n: ignore
        account.MapPost("/login", LoginAsync).WithName("Login").WithSummary("cookie 登录");  // i18n: ignore
        account.MapPost("/logout", (Delegate)LogoutAsync).WithName("Logout");
        account.MapGet("/csrf", CsrfAsync).WithName("Csrf").WithSummary("取防伪令牌：cookie 登录的写请求把它放在响应里说的头");  // i18n: ignore
    }

    private static async Task<IResult> AuthorsAsync(HttpContext http, IUserDirectory users, IRoleDirectory roles, IContentTypeRegistry types,
        ICapabilityChecker checker, ApiOptions options, CancellationToken cancellationToken)
    {
        var authorCapabilities = types.All.Where(static type => type.Supports.HasFlag(ContentFeature.Author))
            .SelectMany(static type => new[] { Capabilities.Content(type.EffectiveCapabilityType, Capabilities.Create), Capabilities.Content(type.EffectiveCapabilityType, Capabilities.Edit) })
            .ToHashSet(StringComparer.Ordinal);
        var granted = await checker.CapabilitiesAsync(http.User, cancellationToken);
        if (!granted.Contains(Capabilities.UsersList) && !authorCapabilities.Any(granted.Contains))
            return CapabilityEndpointExtensions.Forbidden([.. authorCapabilities.Order(StringComparer.Ordinal)]);
        var eligibleRoles = (await roles.AllAsync(cancellationToken))
            .Where(role => role.Name == CoreRoles.Administrator || role.Capabilities.Any(authorCapabilities.Contains))
            .Select(static role => role.Name).ToArray();
        var (page, size) = Paging.Read(http, 100, Math.Min(100, options.MaxPageSize));
        var result = eligibleRoles.Length == 0 ? new UserPage([], page, size, 0) : await users.QueryAsync(new UserQuery
        {
            DisplayNameSearch = ContentEndpoints.Value(http.Request.Query["search"]),
            Roles = eligibleRoles,
            Page = page,
            PageSize = size,
        }, cancellationToken);
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        return Results.Ok(new PageResponse<AuthorOptionResponse>([.. result.Items.Select(static user => new AuthorOptionResponse { Id = user.Id, Name = user.DisplayName })], result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> ListAsync(HttpContext http, IUserDirectory users, IPermalinkRouter router, ApiOptions options, CancellationToken cancellationToken)
    {
        var q = http.Request.Query;
        var (page, size) = Paging.Read(http, UserQuery.DefaultPageSize, options.MaxPageSize);
        var result = await users.QueryAsync(new UserQuery
        {
            Search = ContentEndpoints.Value(q["search"]) ?? ContentEndpoints.Value(q["q"]),
            Role = ContentEndpoints.Value(q["role"]),
            Page = page,
            PageSize = size,
        }, cancellationToken);
        Paging.WriteHeaders(http, result.Page, result.PageSize, result.Total);
        return Results.Ok(new PageResponse<UserResponse>([.. result.Items.Select(u => Mappers.ToResponse(u, router, includeEmail: true))], result.Page, result.PageSize, result.Total));
    }

    private static async Task<IResult> GetAsync(HttpContext http, long id, IUserDirectory users, ICapabilityChecker checker, IPermalinkRouter router, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var user = await users.GetAsync(id, cancellationToken);
        if (user is null)
        {
            return Problems.NotFound("User.UserDoesNotExist", id);
        }

        var self = http.User.GetUserId() == id;
        var privileged = self || await checker.HasAsync(http.User, Capabilities.UsersList, cancellationToken);
        return Results.Ok(Mappers.ToResponse(user, router, includeEmail: privileged));
    }

    private static async Task<IResult> CreateAsync(HttpContext http, UserWriteRequest body, IUserDirectory users, ICapabilityChecker checker, IPermalinkRouter router, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (body.Roles is { Length: > 0 } && !await checker.HasAsync(http.User, Capabilities.UsersPromote, cancellationToken))
        {
            return CapabilityEndpointExtensions.Forbidden([Capabilities.UsersPromote]);
        }

        var result = await users.SaveAsync(Apply(new UserDraft(), body), body.Password, cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        return Results.Created($"/api/v1/users/{result.User!.Id.ToString(CultureInfo.InvariantCulture)}", Mappers.ToResponse(result.User, router, includeEmail: true));
    }

    private static async Task<IResult> UpdateAsync(HttpContext http, long id, UserWriteRequest body, IUserDirectory users, ICapabilityChecker checker, IPermalinkRouter router, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (!RequestIdentity.IsAuthenticated(http.User))
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        var existing = await users.GetAsync(id, cancellationToken);
        if (existing is null)
        {
            return Problems.NotFound("User.UserDoesNotExist", id);
        }

        var self = http.User.GetUserId() == id;
        // OAuth 委托身份默认仅获告知读取基础账号资料，修改本人资料也须显式获批 users:edit 能力。
        if ((!self || IsOAuthDelegated(http.User)) && !await checker.HasAsync(http.User, Capabilities.UsersEdit, cancellationToken))
        {
            return CapabilityEndpointExtensions.Forbidden([Capabilities.UsersEdit]);
        }

        if (self && body.Password is { Length: > 0 })
        {
            return Problems.BadRequest("User.UsePOSTApiV1MePasswordToChangeYourOwn");
        }

        if (body.Roles is not null && !await checker.HasAsync(http.User, Capabilities.UsersPromote, cancellationToken))
        {
            return CapabilityEndpointExtensions.Forbidden([Capabilities.UsersPromote]);
        }

        var emailChanged = Kernel.Users.UserSecurityPolicy.EmailChanged(existing.Email, body.Email);
        if (!self && (body.Password is { Length: > 0 } || emailChanged) &&
            await Kernel.Users.UserSecurityPolicy.RequiresPromoteForCredentialChangeAsync(http.User, existing, users, checker, cancellationToken))
        {
            return CapabilityEndpointExtensions.Forbidden([Capabilities.UsersPromote]);
        }

        if (self && emailChanged)
        {
            if (Kernel.Users.UserSecurityPolicy.IsTokenAuthenticated(http.User, http.Request))
            {
                return Problems.Problem(StatusCodes.Status403Forbidden, "Ability.NoPermission", "User.EmailChangeRequiresDirectLogin");
            }

            if (string.IsNullOrEmpty(body.CurrentPassword) || await users.CheckPasswordAsync(existing.UserName, body.CurrentPassword, cancellationToken) is null)
            {
                return Problems.BadRequest("User.TheCurrentPasswordIsWrong", ["currentPassword"]);
            }
        }

        if (self && body.UserName is { } userName && userName != existing.UserName && !await checker.HasAsync(http.User, Capabilities.UsersEdit, cancellationToken))
        {
            return CapabilityEndpointExtensions.Forbidden([Capabilities.UsersEdit]);
        }

        if (Etags.PreconditionFails(http, existing.Version))
        {
            return Problems.PreconditionFailed();
        }

        var draft = Apply(existing.ToDraft(), body) with { Version = body.Version ?? existing.Version };
        var result = await users.SaveAsync(draft, null, cancellationToken);
        if (result.Vetoed)
        {
            return Problems.Rejected(result.Messages);
        }

        if (body.Password is { Length: > 0 } password)
        {
            var changed = await users.SetPasswordAsync(id, password, cancellationToken);
            if (changed.Vetoed)
            {
                return Problems.Rejected(changed.Messages);
            }
        }

        return Results.Ok(Mappers.ToResponse(result.User!, router, includeEmail: true));
    }

    private static async Task<IResult> DeleteAsync(HttpContext http, long id, IUserDirectory users, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (http.User.GetUserId() == id)
        {
            return Problems.BadRequest("User.YouCannotDeleteYourself");
        }

        var reassign = ContentEndpoints.Long(http.Request.Query["reassignTo"]);
        return await users.DeleteAsync(id, reassign, cancellationToken) ? Results.NoContent() : Problems.NotFound("User.UserDoesNotExist", id);
    }

    private static async Task<IResult> UnlockAsync(long id, IUserDirectory users, IStringLocalizer translator, CancellationToken cancellationToken) =>
        await users.UnlockAsync(id, cancellationToken) ? Results.NoContent() : Problems.NotFound("User.UserDoesNotExist", id);

    private static async Task<IResult> ResetPasswordAsync(HttpContext http, long id, PasswordResetRequest body, IUserDirectory users, ICapabilityChecker checker, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (http.User.GetUserId() == id)
        {
            return Problems.BadRequest("User.UsePOSTApiV1MePasswordToChangeYourOwn");
        }

        if (await users.GetAsync(id, cancellationToken) is not { } existing)
        {
            return Problems.NotFound("User.UserDoesNotExist", id);
        }

        if (await Kernel.Users.UserSecurityPolicy.RequiresPromoteForCredentialChangeAsync(http.User, existing, users, checker, cancellationToken))
        {
            return CapabilityEndpointExtensions.Forbidden([Capabilities.UsersPromote]);
        }

        var result = await users.SetPasswordAsync(id, body.Password, cancellationToken);
        return result.Vetoed ? Problems.Rejected(result.Messages) : Results.NoContent();
    }

    private static async Task<IResult> MeAsync(HttpContext http, ICurrentUser current, ICapabilityChecker checker, IPermalinkRouter router, CancellationToken cancellationToken)
    {
        if (!current.IsAuthenticated)
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        var user = await current.GetUserAsync(cancellationToken);
        if (user is null)
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        // 后台按能力列表决定菜单项与按钮是否出现，所以当前用户的响应连能力一起给
        var capabilities = await checker.CapabilitiesAsync(http.User, cancellationToken);
        return Results.Ok(MeResponse.From(Mappers.ToResponse(user, router, includeEmail: true), [.. capabilities.Order(StringComparer.Ordinal)]));
    }

    private static async Task<IResult> UpdateMeAsync(HttpContext http, UserWriteRequest body, ICurrentUser current, IUserDirectory users, ICapabilityChecker checker, IPermalinkRouter router, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (current.Id is not { } id)
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        return await UpdateAsync(http, id, body, users, checker, router, translator, cancellationToken);
    }

    private static async Task<IResult> ChangePasswordAsync(HttpContext http, PasswordChangeRequest body, ICurrentUser current, IUserDirectory users, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (current.Id is not { } id)
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        if (IsOAuthDelegated(http.User))
        {
            return Problems.Problem(StatusCodes.Status403Forbidden, "Ability.NoPermission", "OAuth.DirectSignInRequiredForAccountCredentials");
        }

        var user = await current.GetUserAsync(cancellationToken);
        if (user is null || await users.CheckPasswordAsync(user.UserName, body.CurrentPassword, cancellationToken) is null)
        {
            return Problems.BadRequest("User.TheCurrentPasswordIsWrong");
        }

        var result = await users.SetPasswordAsync(id, body.NewPassword, cancellationToken);
        return result.Vetoed ? Problems.Rejected(result.Messages) : Results.NoContent();
    }

    private static async Task<IResult> ListTokensAsync(HttpContext http, ICurrentUser current, IAccessTokenService tokens, CancellationToken cancellationToken)
    {
        if (current.Id is not { } id)
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        if (IsOAuthDelegated(http.User))
        {
            return Problems.Problem(StatusCodes.Status403Forbidden, "Ability.NoPermission", "OAuth.DirectSignInRequiredForAccountCredentials");
        }

        return Results.Ok((await tokens.ListAsync(id, cancellationToken)).Select(Mappers.ToResponse).ToArray());
    }

    private static async Task<IResult> CreateTokenAsync(HttpContext http, TokenCreateRequest body, ICurrentUser current, IAccessTokenService tokens, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (current.Id is not { } id)
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        if (Kernel.Users.UserSecurityPolicy.IsTokenAuthenticated(http.User, http.Request))
        {
            return Problems.Problem(StatusCodes.Status403Forbidden, "Ability.NoPermission", "User.ARequestAuthenticatedWithAPersonalAccessTokenCannotCreate");
        }

        if (string.IsNullOrWhiteSpace(body.Name))
        {
            return Problems.BadRequest("User.TheTokenMustHaveAName", ["name"]);
        }

        var created = await tokens.CreateAsync(id, body.Name, body.Scopes, body.ExpiresAt, cancellationToken);
        return Results.Created($"/api/v1/me/tokens/{created.Token.Id.ToString(CultureInfo.InvariantCulture)}", new TokenCreatedResponse(Mappers.ToResponse(created.Token), created.Secret));
    }

    private static async Task<IResult> RevokeTokenAsync(HttpContext http, long id, ICurrentUser current, IAccessTokenService tokens, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (current.Id is not { } userId)
        {
            return CapabilityEndpointExtensions.Unauthenticated();
        }

        if (IsOAuthDelegated(http.User))
        {
            return Problems.Problem(StatusCodes.Status403Forbidden, "Ability.NoPermission", "OAuth.DirectSignInRequiredForAccountCredentials");
        }

        return await tokens.RevokeAsync(id, userId, cancellationToken) ? Results.NoContent() : Problems.NotFound("User.TokenDoesNotExistOrHasBeenRevoked", id);
    }

    private static bool IsOAuthDelegated(System.Security.Claims.ClaimsPrincipal principal) =>
        principal.HasClaim(static claim => claim.Type == NetPressClaims.OAuthClientId);

    private static async Task<IResult> LoginAsync(HttpContext http, LoginRequest body, IUserDirectory users, AccountThrottle throttle, IPermalinkRouter router, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.UserName) || string.IsNullOrEmpty(body.Password))
        {
            return Problems.BadRequest("User.AUsernameAndPasswordAreRequired");
        }

        if (!throttle.TryLogin(http.Connection.RemoteIpAddress, body.UserName))
        {
            return Problems.Problem(StatusCodes.Status429TooManyRequests, "AccountPages.TooManyRequestsPleaseTryAgainInAMoment", "AccountPages.TooManyRequestsPleaseTryAgainInAMoment");
        }

        var user = await users.CheckPasswordAsync(body.UserName, body.Password, cancellationToken);
        if (user is null)
        {
            return Problems.Problem(StatusCodes.Status401Unauthorized, "User.LoginFailed", "AccountPages.TheUsernameOrPasswordIsWrongOrTheAccountIs");
        }

        await SignInAsync(http, user, body.Remember);
        return Results.Ok(Mappers.ToResponse(user, router, includeEmail: true));
    }

    private static async Task<IResult> LogoutAsync(HttpContext http)
    {
        await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.NoContent();
    }

    private static IResult CsrfAsync(HttpContext http, IAntiforgery antiforgery, ApiOptions options)
    {
        var tokens = antiforgery.GetAndStoreTokens(http);
        return Results.Ok(new CsrfResponse(tokens.RequestToken ?? "", options.CsrfHeaderName));
    }

    /// <summary>发 cookie：身份只带用户 ID 与登录名，角色每个请求从库里读。签完票据记录最后登录并触发 <c>User.SignedIn</c>（审计日志记登录）。</summary>
    /// <param name="http">请求。</param>
    /// <param name="user">用户。</param>
    /// <param name="persistent">是否持久 cookie。</param>
    /// <returns>完成。</returns>
    public static Task SignInAsync(HttpContext http, User user, bool persistent)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(user);
        return http.RequestServices.GetRequiredService<IUserSignInService>()
            .SignInAsync(http, user, persistent, SignInMethods.Cookie, http.RequestAborted);
    }

    private static UserDraft Apply(UserDraft draft, UserWriteRequest body) => draft with
    {
        UserName = body.UserName ?? draft.UserName,
        Email = body.Email ?? draft.Email,
        DisplayName = body.DisplayName ?? draft.DisplayName,
        Slug = body.Slug ?? draft.Slug,
        Bio = body.Bio ?? draft.Bio,
        Website = body.Website ?? draft.Website,
        AvatarMediaId = body.AvatarMediaId ?? draft.AvatarMediaId,
        Fields = body.Fields is { } fields ? JsonFields.ToDictionary(fields) : draft.Fields,
        Roles = body.Roles,
    };
}

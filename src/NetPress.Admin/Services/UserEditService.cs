using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Kernel.Users;
using NetPress.Mail;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>用户编辑页表单里的值（字符串形态）：从用户生成用来回填，从表单解析用来保存；保存没通过时原样回到页面。密码不在里面（不回显）。</summary>
public sealed record UserEditInput
{
    /// <summary>登录名（编辑时只读，取原值）。</summary>
    public string UserName { get; init; } = "";

    /// <summary>邮箱。</summary>
    public string Email { get; init; } = "";

    /// <summary>显示名；空的取登录名。</summary>
    public string? DisplayName { get; init; }

    /// <summary>slug；空的由存储按显示名生成。</summary>
    public string? Slug { get; init; }

    /// <summary>简介。</summary>
    public string? Bio { get; init; }

    /// <summary>站点（个人网址）。</summary>
    public string? Website { get; init; }

    /// <summary>头像媒体 ID。</summary>
    public long? AvatarMediaId { get; init; }

    /// <summary>勾选的角色；<see langword="null"/> 表示页面没渲染角色（没有 <c>users:promote</c>，或在编辑自己），不改。</summary>
    public IReadOnlyList<string>? Roles { get; init; }

    /// <summary>新建时是否给新用户发一封「你的账户」邮件（同 WordPress user-new.php 的 send_user_notification，缺省勾上）。</summary>
    public bool NotifyUser { get; init; } = true;

    /// <summary>打开时的资料版本号（并发检查）。</summary>
    public int Version { get; init; }
}

/// <summary>用户编辑 / 新建页（35 P13）的数据。</summary>
public sealed record UserEditModel
{
    /// <summary>正在编辑的用户；新建为 <see langword="null"/>。</summary>
    public User? Existing { get; init; }

    /// <summary>表单值。</summary>
    public required UserEditInput Input { get; init; }

    /// <summary>新建。</summary>
    public bool IsNew => Existing is null;

    /// <summary>编辑的是自己。</summary>
    public bool IsSelf { get; init; }

    /// <summary>能改角色（<c>users:promote</c> 且不是自己）；否则角色只读。</summary>
    public bool CanEditRoles { get; init; }

    /// <summary>能删这个用户（<c>users:delete</c> 且不是自己）。</summary>
    public bool CanDelete { get; init; }

    /// <summary>能重置这个用户的密码（<c>users:edit</c> 且不是自己）。</summary>
    public bool CanResetPassword { get; init; }

    /// <summary>是否允许查看最后登录 IP（需 <c>site:diagnostics</c> 能力）。</summary>
    public bool CanViewLoginIp { get; init; }

    /// <summary>全部角色（核心的在前）。</summary>
    public IReadOnlyList<Role> Roles { get; init; } = [];

    /// <summary>头像：地址与名字。</summary>
    public (string? Url, string Name)? Avatar { get; init; }

    /// <summary>新用户默认角色（常规选项）：新建页缺省勾它，不能改角色时写它的显示名。</summary>
    public string DefaultRole { get; init; } = CoreRoles.Subscriber;

    /// <summary>作者归档地址（已有用户）。</summary>
    public string? AuthorUrl { get; init; }

    /// <summary>作者归档地址里 slug 之前的部分（放在 slug 输入框前面）。</summary>
    public string? SlugPrefix { get; init; }

    /// <summary>汇总错误。</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>逐字段错误（表单字段名 → 一句话）。</summary>
    public IReadOnlyDictionary<string, string> FieldErrors { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>没有权限时需要的能力；有权限为 <see langword="null"/>。</summary>
    public IReadOnlyList<string>? Denied { get; init; }
}

/// <summary>保存的结果。</summary>
public abstract record UserEditOutcome
{
    /// <summary>做成了：写闪存并跳到这个用户的编辑页。</summary>
    /// <param name="User">保存后的用户。</param>
    /// <param name="Message">闪存文字。</param>
    public sealed record Saved(User User, string Message) : UserEditOutcome;

    /// <summary>没通过：回到页面列出原因。</summary>
    /// <param name="Errors">汇总错误。</param>
    /// <param name="FieldErrors">逐字段错误。</param>
    public sealed record Invalid(IReadOnlyList<string> Errors, IReadOnlyDictionary<string, string> FieldErrors) : UserEditOutcome;

    /// <summary>没有权限。</summary>
    /// <param name="Required">需要的能力。</param>
    public sealed record Denied(IReadOnlyList<string> Required) : UserEditOutcome;
}

/// <summary>
/// 组装用户编辑页（35 P13）：读用户或表单得到 <see cref="UserEditInput"/>，补齐角色、头像与作者归档地址；
/// 保存时把表单变成 <see cref="UserDraft"/>，角色单独走 <see cref="IUserDirectory.SetRolesAsync"/>（要 <c>users:promote</c>，改自己的不行），
/// 另有「重置密码」与「解锁」两个动作。校验不过、被否决、版本冲突都带着用户填的值回到页面。请求作用域。
/// </summary>
/// <param name="users">用户目录。</param>
/// <param name="roles">角色目录。</param>
/// <param name="capabilities">能力判定。</param>
/// <param name="media">媒体库（头像缩略）。</param>
/// <param name="permalinks">永久链接（作者归档地址）。</param>
/// <param name="site">站点信息。</param>
/// <param name="mailer">发信（新用户的「你的账户」邮件）。</param>
/// <param name="general">常规选项（新用户默认角色）。</param>
/// <param name="translator">翻译器。</param>
public sealed class UserEditService(
    IUserDirectory users,
    IRoleDirectory roles,
    ICapabilityChecker capabilities,
    IMediaLibrary media,
    IPermalinkRouter permalinks,
    ISiteInfo site,
    IMailer mailer,
    IGeneralSettings general,
    IStringLocalizer translator)
{
    private GeneralSettings? _general;

    /// <summary>「向新用户发送关于账户的电子邮件」复选框的字段名（同 WordPress user-new.php）。</summary>
    public const string NotifyField = "send_user_notification";

    /// <summary>表单里的动作。</summary>
    public static class Actions
    {
        /// <summary>保存资料（新建 / 修改）。</summary>
        public const string Save = "save";

        /// <summary>重置密码。</summary>
        public const string Password = "password";

        /// <summary>解锁。</summary>
        public const string Unlock = "unlock";
    }

    private const string SlugPlaceholder = "__slug__";

    /// <summary>打开页面：读用户（或准备新建），组装页面数据。</summary>
    /// <param name="id">用户 ID；新建为 <see langword="null"/>。</param>
    /// <param name="principal">当前用户。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据；用户不存在为 <see langword="null"/>。</returns>
    public async Task<UserEditModel?> LoadAsync(long? id, ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        User? existing = null;
        if (id is { } userId)
        {
            existing = await users.GetAsync(userId, cancellationToken);
            if (existing is null)
            {
                return null;
            }
        }

        // 新建：角色缺省勾上常规选项里的「新用户默认角色」（同 WordPress user-new.php 的 default_role）
        var input = existing is null
            ? new UserEditInput { Roles = [(await GeneralAsync(cancellationToken)).DefaultRole] }
            : FromUser(existing);
        return await BuildAsync(existing, input, principal, [], Empty, null, cancellationToken);
    }

    /// <summary>保存失败后：用用户填的值重新组装页面。</summary>
    /// <param name="existing">正在编辑的用户。</param>
    /// <param name="input">表单值。</param>
    /// <param name="principal">当前用户。</param>
    /// <param name="outcome">保存的结果。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public Task<UserEditModel> RebuildAsync(User? existing, UserEditInput input, ClaimsPrincipal principal, UserEditOutcome outcome, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return outcome switch
        {
            UserEditOutcome.Invalid invalid => BuildAsync(existing, input, principal, invalid.Errors, invalid.FieldErrors, null, cancellationToken),
            UserEditOutcome.Denied denied => BuildAsync(existing, input, principal, [], Empty, denied.Required, cancellationToken),
            _ => BuildAsync(existing, input, principal, [], Empty, null, cancellationToken),
        };
    }

    /// <summary>解析表单。</summary>
    /// <param name="form">提交的表单。</param>
    /// <param name="existing">正在编辑的用户（登录名只读，取原值）。</param>
    /// <returns>表单值。</returns>
    public static UserEditInput Parse(IFormCollection form, User? existing)
    {
        ArgumentNullException.ThrowIfNull(form);
        return new UserEditInput
        {
            UserName = existing?.UserName ?? Text(form, "userName") ?? "",
            Email = Text(form, "email") ?? "",
            DisplayName = Text(form, "displayName"),
            Slug = Text(form, "slug"),
            Bio = Text(form, "bio"),
            Website = Text(form, "website"),
            AvatarMediaId = Long(form, "avatarMediaId"),
            Roles = form.ContainsKey("roles.present") ? [.. form["roles"].Where(static r => !string.IsNullOrEmpty(r)).Select(static r => r!)] : null,
            NotifyUser = existing is null && form.ContainsKey(NotifyField),
            Version = int.TryParse(Text(form, "version"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) ? version : 0,
        };
    }

    /// <summary>保存资料：新建时连密码一起，修改时带版本号；角色变了且有 <c>users:promote</c> 再单独设置。</summary>
    /// <param name="existing">正在编辑的用户；新建为 <see langword="null"/>。</param>
    /// <param name="input">表单值。</param>
    /// <param name="form">提交的表单（新建时从里面取密码）。</param>
    /// <param name="principal">当前用户。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<UserEditOutcome> SaveAsync(User? existing, UserEditInput input, IFormCollection form, ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(principal);
        var errors = new List<string>();
        var fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (existing is null && input.UserName.Length == 0)
        {
            fieldErrors["userName"] = translator["UserEdit.EnterAUsername"].Value;
        }

        if (input.Email.Length == 0)
        {
            fieldErrors["email"] = translator["CommentEdit.EnterAnEmailAddress"].Value;
        }

        string? password = null;
        if (existing is null)
        {
            password = Text(form, "password");
            var confirm = Text(form, "passwordConfirm");
            if (password is null)
            {
                fieldErrors["password"] = translator["UserEdit.SetAPassword"].Value;
            }
            else if (password != confirm)
            {
                fieldErrors["passwordConfirm"] = translator["Setup.TheTwoEntriesDoNotMatch"].Value;
            }
        }

        if (fieldErrors.Count > 0)
        {
            return new UserEditOutcome.Invalid(errors, fieldErrors);
        }

        var canPromote = await capabilities.HasAsync(principal, Capabilities.UsersPromote, cancellationToken);
        var isSelf = existing is not null && principal.GetUserId() == existing.Id;
        var emailChanged = existing is not null && UserSecurityPolicy.EmailChanged(existing.Email, input.Email);
        if (existing is not null && !isSelf && emailChanged &&
            await UserSecurityPolicy.RequiresPromoteForCredentialChangeAsync(principal, existing, users, capabilities, cancellationToken))
        {
            return new UserEditOutcome.Denied([Capabilities.UsersPromote]);
        }

        if (existing is not null && isSelf && emailChanged)
        {
            if (UserSecurityPolicy.IsTokenAuthenticated(principal))
            {
                return new UserEditOutcome.Invalid([translator["User.EmailChangeRequiresDirectLogin"].Value], fieldErrors);
            }

            var currentPassword = Text(form, "currentPassword");
            if (string.IsNullOrEmpty(currentPassword))
            {
                fieldErrors["currentPassword"] = translator["Account.EnterYourCurrentPassword"].Value;
                return new UserEditOutcome.Invalid(errors, fieldErrors);
            }

            if (await users.CheckPasswordAsync(existing.UserName, currentPassword, cancellationToken) is null)
            {
                fieldErrors["currentPassword"] = translator["Account.TheCurrentPasswordIsIncorrect"].Value;
                return new UserEditOutcome.Invalid(errors, fieldErrors);
            }
        }

        // 角色只在有 users:promote 且不是改自己时才算；页面没渲染时 Roles 为 null，伪造的 roles 字段一样被丢掉
        var wanted = canPromote && !isSelf ? input.Roles : null;
        var draft = (existing?.ToDraft() ?? new UserDraft()) with
        {
            UserName = input.UserName,
            Email = input.Email,
            DisplayName = input.DisplayName,
            Slug = input.Slug,
            Bio = input.Bio,
            Website = input.Website ?? "",
            AvatarMediaId = input.AvatarMediaId,
            Roles = existing is null ? wanted : null,
            Version = existing is null ? 0 : input.Version,
        };

        try
        {
            var result = await users.SaveAsync(draft, password, cancellationToken);
            if (result.Vetoed || result.User is null)
            {
                return new UserEditOutcome.Invalid(result.Messages.Count > 0 ? result.Messages : [translator["Comments.NothingWasSaved"].Value], fieldErrors);
            }

            var saved = result.User;
            if (existing is not null && wanted is not null && !wanted.OrderBy(static r => r, StringComparer.Ordinal).SequenceEqual(saved.Roles.OrderBy(static r => r, StringComparer.Ordinal), StringComparer.Ordinal))
            {
                var changed = await users.SetRolesAsync(saved.Id, wanted, cancellationToken);
                if (changed.Vetoed || changed.User is null)
                {
                    return new UserEditOutcome.Invalid(changed.Messages.Count > 0 ? changed.Messages : [translator["UserAction.TheseRolesWereNotApplied"].Value], fieldErrors);
                }

                saved = changed.User;
            }

            if (existing is null && input.NotifyUser)
            {
                await NotifyNewUserAsync(saved, cancellationToken);
            }

            return new UserEditOutcome.Saved(saved, existing is null ? translator["UserEdit.Added"].Value : translator["Mediapicker.Saved"].Value);
        }
        catch (UserConflictException)
        {
            return new UserEditOutcome.Invalid([translator["UserEdit.ThisUserWasJustChangedBySomeoneElseReopenIt"].Value], fieldErrors);
        }
        catch (UserNotFoundException)
        {
            return new UserEditOutcome.Invalid([translator["AccountAction.ThisUserNoLongerExists"].Value], fieldErrors);
        }
        catch (UserException exception)
        {
            return new UserEditOutcome.Invalid([exception.Message], fieldErrors);
        }
    }

    /// <summary>重置密码：要 <c>users:edit</c>，不能用来改自己的（自己走「我的账户」）。</summary>
    /// <param name="existing">目标用户。</param>
    /// <param name="form">提交的表单（<c>newPassword</c> 与 <c>newPasswordConfirm</c>）。</param>
    /// <param name="principal">当前用户。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<UserEditOutcome> ResetPasswordAsync(User existing, IFormCollection form, ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(principal);
        if (!await capabilities.HasAsync(principal, Capabilities.UsersEdit, cancellationToken))
        {
            return new UserEditOutcome.Denied([Capabilities.UsersEdit]);
        }

        if (principal.GetUserId() == existing.Id)
        {
            return new UserEditOutcome.Invalid([translator["UserEdit.ToChangeYourOwnPasswordGoToMyAccount"].Value], Empty);
        }

        if (await UserSecurityPolicy.RequiresPromoteForCredentialChangeAsync(principal, existing, users, capabilities, cancellationToken))
        {
            return new UserEditOutcome.Denied([Capabilities.UsersPromote]);
        }

        var fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        var password = Text(form, "newPassword");
        if (password is null)
        {
            fieldErrors["newPassword"] = translator["UserEdit.EnterANewPassword"].Value;
        }
        else if (password != Text(form, "newPasswordConfirm"))
        {
            fieldErrors["newPasswordConfirm"] = translator["Setup.TheTwoEntriesDoNotMatch"].Value;
        }

        if (fieldErrors.Count > 0)
        {
            return new UserEditOutcome.Invalid([], fieldErrors);
        }

        var result = await users.SetPasswordAsync(existing.Id, password!, cancellationToken);
        return result.Vetoed || result.User is null
            ? new UserEditOutcome.Invalid(result.Messages.Count > 0 ? result.Messages : [translator["UserEdit.ThePasswordWasNotChanged"].Value], fieldErrors)
            : new UserEditOutcome.Saved(result.User, translator["UserEdit.PasswordReset"].Value);
    }

    /// <summary>解锁：要 <c>users:edit</c>。</summary>
    /// <param name="existing">目标用户。</param>
    /// <param name="principal">当前用户。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<UserEditOutcome> UnlockAsync(User existing, ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(principal);
        if (!await capabilities.HasAsync(principal, Capabilities.UsersEdit, cancellationToken))
        {
            return new UserEditOutcome.Denied([Capabilities.UsersEdit]);
        }

        if (!await users.UnlockAsync(existing.Id, cancellationToken))
        {
            return new UserEditOutcome.Invalid([translator["AccountAction.ThisUserNoLongerExists"].Value], Empty);
        }

        return new UserEditOutcome.Saved(await users.GetAsync(existing.Id, cancellationToken) ?? existing, translator["UserEdit.Unlocked"].Value);
    }

    /// <summary>
    /// 新用户的「你的账户」邮件（同 WordPress <c>wp_new_user_notification</c>）：签一个找回密码的令牌，让新用户自己设密码。
    /// 没有邮箱就不发；发信本身只是排进任务队列。
    /// </summary>
    private async Task NotifyNewUserAsync(User user, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(user.Email)
            || await users.CreatePasswordResetTokenAsync(user.Id, cancellationToken) is not { Length: > 0 } token)
        {
            return;
        }

        var current = site.Current;
        var link = current.Absolute($"/admin/reset-password?uid={user.Id.ToString(CultureInfo.InvariantCulture)}&token={Uri.EscapeDataString(token)}");
        await mailer.SendAsync(AccountMail.NewUser(translator, current, user, link), cancellationToken);
    }

    /// <summary>常规选项（一次请求读一遍就够）。</summary>
    private async ValueTask<GeneralSettings> GeneralAsync(CancellationToken cancellationToken) =>
        _general ??= await general.GetAsync(cancellationToken);

    private static IReadOnlyDictionary<string, string> Empty => new Dictionary<string, string>(StringComparer.Ordinal);

    private static string? Text(IFormCollection form, string key) =>
        form.TryGetValue(key, out var values) && values.Count > 0 && values[^1] is { } last && last.Trim() is { Length: > 0 } text ? text : null;

    private static long? Long(IFormCollection form, string key) =>
        long.TryParse(Text(form, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

    private static UserEditInput FromUser(User user) => new()
    {
        UserName = user.UserName,
        Email = user.Email,
        DisplayName = user.DisplayName,
        Slug = user.Slug,
        Bio = user.Bio,
        Website = user.Website,
        AvatarMediaId = user.AvatarMediaId,
        Roles = user.Roles,
        Version = user.Version,
    };

    private async Task<UserEditModel> BuildAsync(
        User? existing,
        UserEditInput input,
        ClaimsPrincipal principal,
        IReadOnlyList<string> errors,
        IReadOnlyDictionary<string, string> fieldErrors,
        IReadOnlyList<string>? denied,
        CancellationToken cancellationToken)
    {
        var isSelf = existing is not null && principal.GetUserId() == existing.Id;
        var canPromote = await capabilities.HasAsync(principal, Capabilities.UsersPromote, cancellationToken);
        var canEdit = await capabilities.HasAsync(principal, Capabilities.UsersEdit, cancellationToken);
        var canDelete = await capabilities.HasAsync(principal, Capabilities.UsersDelete, cancellationToken);
        var canViewLoginIp = await capabilities.HasAsync(principal, Capabilities.SiteDiagnostics, cancellationToken);
        var canResetPassword = canEdit && !isSelf && existing is not null
            && !await UserSecurityPolicy.RequiresPromoteForCredentialChangeAsync(principal, existing, users, capabilities, cancellationToken);
        var visibleExisting = existing is not null && !canViewLoginIp && existing.LastLoginIp is not null
            ? existing with { LastLoginIp = null }
            : existing;

        (string?, string)? avatar = null;
        if (input.AvatarMediaId is { } mediaId && await media.GetAsync(mediaId, cancellationToken) is { } item)
        {
            avatar = (media.UrlFor(item), string.IsNullOrEmpty(item.Title) ? item.FileName : item.Title);
        }

        var baseUrl = site.Current.Url.TrimEnd('/');
        var sample = permalinks.AuthorArchiveFor(SlugPlaceholder);
        var cut = sample.IndexOf(SlugPlaceholder, StringComparison.Ordinal);
        return new UserEditModel
        {
            Existing = visibleExisting,
            Input = input,
            IsSelf = isSelf,
            CanEditRoles = canPromote && !isSelf,
            CanDelete = canDelete && !isSelf && visibleExisting is not null,
            CanResetPassword = canResetPassword,
            CanViewLoginIp = canViewLoginIp,
            Roles = await roles.AllAsync(cancellationToken),
            Avatar = avatar,
            DefaultRole = (await GeneralAsync(cancellationToken)).DefaultRole,
            AuthorUrl = visibleExisting is null ? null : baseUrl + permalinks.AuthorArchiveFor(visibleExisting.Slug),
            SlugPrefix = baseUrl + (cut >= 0 ? sample[..cut] : sample),
            Errors = errors,
            FieldErrors = fieldErrors,
            Denied = denied,
        };
    }
}

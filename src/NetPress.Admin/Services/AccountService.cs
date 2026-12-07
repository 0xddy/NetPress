using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Kernel.Users;
using NetPress.Media;
using NetPress.UI;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>资料表单里的值（字符串形态）：读用户生成用来回填，读表单用来保存；没存成时原样回到页面。</summary>
public sealed record AccountProfileInput
{
    /// <summary>读到的资料版本号。</summary>
    public int Version { get; init; }

    /// <summary>显示名。</summary>
    public string DisplayName { get; init; } = "";

    /// <summary>slug（作者归档地址）。</summary>
    public string? Slug { get; init; }

    /// <summary>简介。</summary>
    public string? Bio { get; init; }

    /// <summary>头像媒体 ID。</summary>
    public long? AvatarMediaId { get; init; }

    /// <summary>邮箱。</summary>
    public string Email { get; init; } = "";

    /// <summary>站点（个人网址）。</summary>
    public string? Website { get; init; }

    /// <summary>当前密码（修改邮箱时用于再次核验身份）。</summary>
    public string CurrentPassword { get; init; } = "";
}

/// <summary>改密码表单里的值。</summary>
public sealed record AccountPasswordInput
{
    /// <summary>当前密码。</summary>
    public string Current { get; init; } = "";

    /// <summary>新密码。</summary>
    public string Fresh { get; init; } = "";

    /// <summary>确认新密码。</summary>
    public string Confirm { get; init; } = "";
}

/// <summary>新建令牌表单里的值。</summary>
public sealed record AccountTokenInput
{
    /// <summary>名字。</summary>
    public string Name { get; init; } = "";

    /// <summary>范围选择：<c>same</c> 与我相同 / <c>pick</c> 指定能力。</summary>
    public string Scope { get; init; } = AccountService.ScopeChoices.Same;

    /// <summary>勾选的能力（<c>pick</c> 时有效）。</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>有效期选择：<c>never</c> / <c>30</c> / <c>90</c> / <c>custom</c>。</summary>
    public string Expires { get; init; } = AccountService.Expiries.Days90;

    /// <summary>自定义过期日期（<c>yyyy-MM-dd</c>）。</summary>
    public string? ExpiresAt { get; init; }
}

/// <summary>令牌表格的一行。</summary>
/// <param name="Token">令牌。</param>
/// <param name="Expired">是否已过期。</param>
/// <param name="Scopes">范围；空表示与本人相同。</param>
/// <param name="ExpiresLabel">过期列的文字。</param>
public sealed record AccountTokenRow(AccessToken Token, bool Expired, IReadOnlyList<string> Scopes, string ExpiresLabel);

/// <summary>密码强度：0–4 分与一个字。</summary>
/// <param name="Score">0–4。</param>
/// <param name="Label">弱 / 中 / 强。</param>
public sealed record AccountStrength(int Score, string Label)
{
    /// <summary>进度条的百分比。</summary>
    public int Percent => Score * 25;

    /// <summary>进度条的色调。</summary>
    public NpTone Tone => Score switch
    {
        <= 1 => NpTone.Danger,
        >= 4 => NpTone.Success,
        _ => NpTone.Warning,
    };
}

/// <summary>我的账户页（35 P15）的全部数据：三个表单的值、只读信息、令牌列表、各表单的错误，以及刚建好的令牌明文。</summary>
public sealed record AccountModel
{
    /// <summary>当前用户。</summary>
    public required User User { get; init; }

    /// <summary>资料表单。</summary>
    public required AccountProfileInput Profile { get; init; }

    /// <summary>密码表单。</summary>
    public AccountPasswordInput Password { get; init; } = new();

    /// <summary>新建令牌表单。</summary>
    public AccountTokenInput Token { get; init; } = new();

    /// <summary>头像的地址；没设头像为 <see langword="null"/>。</summary>
    public string? AvatarUrl { get; init; }

    /// <summary>头像的文件名。</summary>
    public string? AvatarName { get; init; }

    /// <summary>角色显示名（只读）。</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>没吊销的令牌，新的在前。</summary>
    public IReadOnlyList<AccountTokenRow> Tokens { get; init; } = [];

    /// <summary>可选的能力（本人拥有的那些）。</summary>
    public IReadOnlyList<NpOption> Capabilities { get; init; } = [];

    /// <summary>这次是不是用个人访问令牌登录的（那就不能再建令牌）。</summary>
    public bool TokenSession { get; init; }

    /// <summary>资料表单的错误汇总。</summary>
    public IReadOnlyList<string> ProfileErrors { get; init; } = [];

    /// <summary>密码表单的错误汇总。</summary>
    public IReadOnlyList<string> PasswordErrors { get; init; } = [];

    /// <summary>「当前密码」的行内错误。</summary>
    public string? CurrentError { get; init; }

    /// <summary>「确认新密码」的行内错误。</summary>
    public string? ConfirmError { get; init; }

    /// <summary>新密码的强度；没填为 <see langword="null"/>。</summary>
    public AccountStrength? Strength { get; init; }

    /// <summary>新建令牌表单的错误汇总。</summary>
    public IReadOnlyList<string> TokenErrors { get; init; } = [];

    /// <summary>令牌「名称」的行内错误。</summary>
    public string? TokenNameError { get; init; }

    /// <summary>刚建好的令牌：明文只在这一次的响应里渲染（不进闪存 cookie、不进地址）。</summary>
    public AccessTokenCreated? Created { get; init; }
}

/// <summary>三个表单的提交结果。</summary>
public abstract record AccountOutcome
{
    /// <summary>存成了。</summary>
    /// <param name="Message">闪存文字。</param>
    public sealed record Saved(string Message) : AccountOutcome;

    /// <summary>没通过：回到页面列出原因。</summary>
    /// <param name="Errors">错误汇总。</param>
    /// <param name="Field">定位到的字段（<see cref="AccountService.Fields"/>）；定位不到为 <see langword="null"/>。</param>
    public sealed record Invalid(IReadOnlyList<string> Errors, string? Field = null) : AccountOutcome;

    /// <summary>令牌建好了。</summary>
    /// <param name="Created">令牌与明文。</param>
    public sealed record TokenCreated(AccessTokenCreated Created) : AccountOutcome;
}

/// <summary>
/// 组装我的账户页（35 P15）并处理它的三个命名表单：资料（<see cref="IUserDirectory.SaveAsync"/>，角色不动）、
/// 密码（先按 <see cref="IUserDirectory.CheckPasswordAsync"/> 核对当前密码）、个人访问令牌（列出 / 新建 / 吊销）。
/// 令牌范围只能是本人拥有的能力的子集；用令牌登录的请求不能再建令牌。请求作用域。
/// </summary>
public sealed class AccountService(
    AdminContext admin,
    IUserDirectory users,
    IAccessTokenService tokens,
    IRoleDirectory roles,
    ICapabilityRegistry capabilities,
    IMediaLibrary media,
    AdminClock clock,
    IStringLocalizer translator)
{
    /// <summary>页面上三个命名表单的名字。</summary>
    public static class Forms
    {
        /// <summary>资料。</summary>
        public const string Profile = "profile";

        /// <summary>改密码。</summary>
        public const string Password = "password";

        /// <summary>新建令牌。</summary>
        public const string Token = "token";
    }

    /// <summary>令牌范围的两种选择。</summary>
    public static class ScopeChoices
    {
        /// <summary>与本人相同（不限）。</summary>
        public const string Same = "same";

        /// <summary>指定能力。</summary>
        public const string Pick = "pick";
    }

    /// <summary>令牌有效期的四种选择。</summary>
    public static class Expiries
    {
        /// <summary>永不过期。</summary>
        public const string Never = "never";

        /// <summary>30 天。</summary>
        public const string Days30 = "30";

        /// <summary>90 天。</summary>
        public const string Days90 = "90";

        /// <summary>自定义日期。</summary>
        public const string Custom = "custom";
    }

    /// <summary>行内错误定位到的字段名。</summary>
    public static class Fields
    {
        /// <summary>当前密码。</summary>
        public const string Current = "current";

        /// <summary>确认新密码。</summary>
        public const string Confirm = "confirm";

        /// <summary>令牌名称。</summary>
        public const string Name = "name";
    }

    /// <summary>新密码的最短长度（Identity 的规则更严时以它为准，这里只做提示与早退）。</summary>
    public const int MinPasswordLength = 8;

    /// <summary>打开页面：读本人资料、角色、令牌与可选能力。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据；当前身份没有对应用户为 <see langword="null"/>。</returns>
    public async Task<AccountModel?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (await admin.GetUserAsync(cancellationToken) is not { } user)
        {
            return null;
        }

        var (url, name) = await AvatarAsync(user.AvatarMediaId, cancellationToken);
        var all = await roles.AllAsync(cancellationToken);
        var owned = await admin.GetCapabilitiesAsync(cancellationToken);
        return new AccountModel
        {
            User = user,
            Profile = Describe(user),
            AvatarUrl = url,
            AvatarName = name,
            Roles = [.. user.Roles.Select(r => all.FirstOrDefault(role => string.Equals(role.Name, r, StringComparison.Ordinal))?.Label is { Length: > 0 } label ? label : r)],
            Tokens = await RowsAsync(user.Id, cancellationToken),
            Capabilities = [.. capabilities.All.Where(c => owned.Contains(c.Name)).OrderBy(c => c.Name, StringComparer.Ordinal).Select(c => new NpOption(c.Name, c.Name) { Description = admin.DescribeCapability(capabilities, c.Name, translator) })],
            TokenSession = UserSecurityPolicy.IsTokenAuthenticated(admin.Principal),
        };
    }

    /// <summary>用户资料 → 资料表单的值。</summary>
    /// <param name="user">用户。</param>
    /// <returns>表单值。</returns>
    public static AccountProfileInput Describe(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new AccountProfileInput
        {
            Version = user.Version,
            DisplayName = user.DisplayName,
            Slug = user.Slug,
            Bio = user.Bio,
            AvatarMediaId = user.AvatarMediaId,
            Email = user.Email,
            Website = user.Website,
        };
    }

    /// <summary>读资料表单。</summary>
    /// <param name="form">提交的表单。</param>
    /// <param name="user">当前用户（版本号读不到时取它的）。</param>
    /// <returns>表单值。</returns>
    public static AccountProfileInput ParseProfile(IFormCollection form, User user)
    {
        ArgumentNullException.ThrowIfNull(form);
        ArgumentNullException.ThrowIfNull(user);
        return new AccountProfileInput
        {
            Version = Int(form, "version") ?? user.Version,
            DisplayName = Raw(form, "displayName") ?? "",
            Slug = Text(form, "slug"),
            Bio = Text(form, "bio"),
            AvatarMediaId = Long(form, "avatarMediaId"),
            Email = Raw(form, "email") ?? "",
            Website = Text(form, "website"),
            CurrentPassword = Raw(form, "currentPassword") ?? "",
        };
    }

    /// <summary>读改密码表单。</summary>
    /// <param name="form">提交的表单。</param>
    /// <returns>表单值。</returns>
    public static AccountPasswordInput ParsePassword(IFormCollection form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return new AccountPasswordInput
        {
            Current = Raw(form, "currentPassword") ?? "",
            Fresh = Raw(form, "newPassword") ?? "",
            Confirm = Raw(form, "confirmPassword") ?? "",
        };
    }

    /// <summary>读新建令牌表单。</summary>
    /// <param name="form">提交的表单。</param>
    /// <returns>表单值。</returns>
    public static AccountTokenInput ParseToken(IFormCollection form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return new AccountTokenInput
        {
            Name = Raw(form, "tokenName")?.Trim() ?? "",
            Scope = Text(form, "scope") is ScopeChoices.Pick ? ScopeChoices.Pick : ScopeChoices.Same,
            Capabilities = [.. form["caps"].Where(static v => !string.IsNullOrWhiteSpace(v)).Select(static v => v!)],
            Expires = Text(form, "expires") switch
            {
                Expiries.Never => Expiries.Never,
                Expiries.Days30 => Expiries.Days30,
                Expiries.Custom => Expiries.Custom,
                _ => Expiries.Days90,
            },
            ExpiresAt = Text(form, "expiresAt"),
        };
    }

    /// <summary>保存资料：角色与登录名不动，只写显示名、slug、简介、头像、邮箱；修改邮箱需直接登录并核验当前密码。</summary>
    /// <param name="input">表单值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public Task<AccountOutcome> SaveProfileAsync(AccountProfileInput input, CancellationToken cancellationToken = default) =>
        SaveProfileAsync(input, passwordVerified: false, cancellationToken);

    /// <summary>保存资料：角色与登录名不动，只写显示名、slug、简介、头像、邮箱；同次请求已核验过密码时可跳过重复密码校验。</summary>
    /// <param name="input">表单值。</param>
    /// <param name="passwordVerified">同次提交中是否已核验过当前密码（例如同时改密时）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<AccountOutcome> SaveProfileAsync(AccountProfileInput input, bool passwordVerified, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await admin.GetUserAsync(cancellationToken) is not { } user)
        {
            return new AccountOutcome.Invalid([translator["Account.PleaseLogInAgain"].Value]);
        }

        if (UserSecurityPolicy.EmailChanged(user.Email, input.Email))
        {
            if (UserSecurityPolicy.IsTokenAuthenticated(admin.Principal))
            {
                return new AccountOutcome.Invalid([translator["User.EmailChangeRequiresDirectLogin"].Value]);
            }

            if (!passwordVerified)
            {
                if (input.CurrentPassword.Length == 0)
                {
                    return new AccountOutcome.Invalid([translator["Account.EnterYourCurrentPassword"].Value], Fields.Current);
                }

                if (await users.CheckPasswordAsync(user.UserName, input.CurrentPassword, cancellationToken) is null)
                {
                    return new AccountOutcome.Invalid([translator["Account.TheCurrentPasswordIsIncorrect"].Value], Fields.Current);
                }
            }
        }

        var draft = user.ToDraft() with
        {
            Version = input.Version,
            DisplayName = input.DisplayName,
            Slug = input.Slug,
            Bio = input.Bio,
            AvatarMediaId = input.AvatarMediaId,
            Email = input.Email,
            Website = input.Website ?? "",
            Roles = null,
        };

        UserSaveResult result;
        try
        {
            result = await users.SaveAsync(draft, null, cancellationToken);
        }
        catch (UserException ex)
        {
            return new AccountOutcome.Invalid([ex.Message]);
        }

        return result.Vetoed ? new AccountOutcome.Invalid(result.Messages) : new AccountOutcome.Saved(translator["Mediapicker.Saved"].Value);
    }

    /// <summary>改密码：先核对当前密码，再按 Identity 的规则设新密码。</summary>
    /// <param name="input">表单值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<AccountOutcome> ChangePasswordAsync(AccountPasswordInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await admin.GetUserAsync(cancellationToken) is not { } user)
        {
            return new AccountOutcome.Invalid([translator["Account.PleaseLogInAgain"].Value]);
        }

        if (input.Current.Length == 0)
        {
            return new AccountOutcome.Invalid([translator["Account.EnterYourCurrentPassword"].Value], Fields.Current);
        }

        if (await users.CheckPasswordAsync(user.UserName, input.Current, cancellationToken) is null)
        {
            return new AccountOutcome.Invalid([translator["Account.TheCurrentPasswordIsIncorrect"].Value], Fields.Current);
        }

        if (input.Fresh.Length < MinPasswordLength)
        {
            return new AccountOutcome.Invalid([translator["Account.TheNewPasswordMustBeAtLeastCharacters", MinPasswordLength].Value]);
        }

        if (!string.Equals(input.Fresh, input.Confirm, StringComparison.Ordinal))
        {
            return new AccountOutcome.Invalid([translator["Account.ThePasswordsDoNotMatch"].Value], Fields.Confirm);
        }

        var result = await users.SetPasswordAsync(user.Id, input.Fresh, cancellationToken);
        return result.Vetoed ? new AccountOutcome.Invalid(result.Messages) : new AccountOutcome.Saved(translator["AccountPage.PasswordChanged"].Value);
    }

    /// <summary>建令牌：范围取本人能力的交集，过期按选择算；明文只在返回值里出现这一次。</summary>
    /// <param name="input">表单值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<AccountOutcome> CreateTokenAsync(AccountTokenInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (admin.UserId is not { } userId)
        {
            return new AccountOutcome.Invalid([translator["Account.PleaseLogInAgain"].Value]);
        }

        if (UserSecurityPolicy.IsTokenAuthenticated(admin.Principal))
        {
            return new AccountOutcome.Invalid([translator["AccountPage.YouCannotCreateATokenWhileSignedInWithA"].Value]);
        }

        if (input.Name.Length == 0)
        {
            return new AccountOutcome.Invalid([translator["Account.TheTokenNeedsAName"].Value], Fields.Name);
        }

        IReadOnlyList<string>? scopes = null;
        if (input.Scope == ScopeChoices.Pick)
        {
            var owned = await admin.GetCapabilitiesAsync(cancellationToken);
            scopes = [.. input.Capabilities.Where(owned.Contains).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            if (scopes.Count == 0)
            {
                return new AccountOutcome.Invalid([translator["Account.SelectAtLeastOneCapability"].Value]);
            }
        }

        DateTimeOffset? expiresAt;
        switch (input.Expires)
        {
            case Expiries.Never:
                expiresAt = null;
                break;
            case Expiries.Custom:
                if (!DateOnly.TryParseExact(input.ExpiresAt, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    return new AccountOutcome.Invalid([translator["Account.EnterAnExpiryDate"].Value]);
                }

                expiresAt = EndOfDay(date);
                if (expiresAt <= clock.Now)
                {
                    return new AccountOutcome.Invalid([translator["Account.TheExpirationDateMustBeAfterToday"].Value]);
                }

                break;
            default:
                expiresAt = EndOfDay(DateOnly.FromDateTime(clock.Now.AddDays(input.Expires == Expiries.Days30 ? 30 : 90).DateTime));
                break;
        }

        var created = await tokens.CreateAsync(userId, input.Name, scopes, expiresAt, cancellationToken);
        return new AccountOutcome.TokenCreated(created);
    }

    /// <summary>算密码强度：长度、大小写、数字、符号各占一分，满分 4。</summary>
    /// <param name="translator">翻译器。</param>
    /// <param name="password">密码。</param>
    /// <returns>强度；空密码为 <see langword="null"/>。</returns>
    public static AccountStrength? Measure(IStringLocalizer translator, string? password)
    {
        ArgumentNullException.ThrowIfNull(translator);
        if (string.IsNullOrEmpty(password))
        {
            return null;
        }

        var score = 0;
        if (password.Length >= MinPasswordLength)
        {
            score++;
        }

        if (password.Length >= 12)
        {
            score++;
        }

        if (password.Any(char.IsAsciiLetterLower) && password.Any(char.IsAsciiLetterUpper))
        {
            score++;
        }

        if (password.Any(char.IsAsciiDigit) && password.Any(static c => !char.IsAsciiLetterOrDigit(c)))
        {
            score++;
        }

        return new AccountStrength(score, score switch { <= 1 => translator["Passwordfield.Weak"].Value, >= 4 => translator["Passwordfield.Strong"].Value, _ => translator["Labels.Middle"].Value });
    }

    /// <summary>当前用户没吊销的令牌（表格行，新的在前）；就地新建令牌后端点用它画那一行。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表格行；没登录为空。</returns>
    public async Task<IReadOnlyList<AccountTokenRow>> TokenRowsAsync(CancellationToken cancellationToken = default) =>
        admin.UserId is { } userId ? await RowsAsync(userId, cancellationToken) : [];

    /// <summary>没吊销的令牌，新的在前。</summary>
    /// <param name="userId">用户。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表格行。</returns>
    private async Task<IReadOnlyList<AccountTokenRow>> RowsAsync(long userId, CancellationToken cancellationToken)
    {
        var now = clock.Now;
        var rows = new List<AccountTokenRow>();
        foreach (var token in await tokens.ListAsync(userId, cancellationToken))
        {
            if (token.RevokedAt is not null)
            {
                continue;
            }

            var expired = token.ExpiresAt is { } at && at <= now;
            var label = token.ExpiresAt is { } when
                ? clock.Local(when).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + (expired ? " " + translator["Account.Expired"].Value : "")
                : translator["AccountPage.NeverExpires"].Value;
            rows.Add(new AccountTokenRow(token, expired, token.Scopes ?? [], label));
        }

        return rows;
    }

    private async Task<(string? Url, string? Name)> AvatarAsync(long? mediaId, CancellationToken cancellationToken)
    {
        if (mediaId is not { } id || await media.GetAsync(id, cancellationToken) is not { } item)
        {
            return (null, null);
        }

        return (media.UrlFor(item), string.IsNullOrEmpty(item.Title) ? item.FileName : item.Title);
    }

    private DateTimeOffset EndOfDay(DateOnly date)
    {
        var local = date.ToDateTime(new TimeOnly(23, 59, 0));
        return new DateTimeOffset(local, clock.Zone.GetUtcOffset(local));
    }

    private static string? Raw(IFormCollection form, string key) =>
        form.TryGetValue(key, out var values) && values.Count > 0 ? values[^1] : null;

    private static string? Text(IFormCollection form, string key) =>
        Raw(form, key)?.Trim() is { Length: > 0 } text ? text : null;

    private static long? Long(IFormCollection form, string key) =>
        long.TryParse(Text(form, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

    private static int? Int(IFormCollection form, string key) =>
        int.TryParse(Text(form, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}

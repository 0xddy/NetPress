using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Theming.Preview;

/// <summary>
/// 主题预览（请求作用域）：签名 cookie 绑定主题、用户与过期时间；预览请求由当前 Shell 认证、鉴权后交给预览 Shell 的管线。
/// 预览前核对主题的 <c>requires.*</c>（<see cref="ThemeRequirementResolver"/>）：没满足就不预览；要的插件装着而没启用的，预览 Shell 里一并启用（同启用主题）。
/// </summary>
public sealed class ThemePreviewService(
    IDataProtectionProvider dataProtection,
    ICurrentUser currentUser,
    ICapabilityChecker capabilities,
    ThemeDirectory directory,
    ShellHost shells,
    IOptions<ThemingOptions> options,
    TimeProvider time,
    ILogger<ThemePreviewService> logger,
    ShellBuildContext context) : IThemePreview
{
    /// <summary>cookie 名。</summary>
    public const string CookieName = "np_theme_preview";

    /// <summary>数据保护的用途（测试构造 cookie 用）。</summary>
    public const string Purpose = "NetPress.ThemePreview";

    /// <inheritdoc />
    public async Task<DateTimeOffset> StartAsync(HttpContext http, string themeId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        if (currentUser.Id is not { } userId)
        {
            throw new InvalidOperationException("预览需要登录用户");
        }

        if (context.IsSafeMode)
        {
            throw new InvalidOperationException("安全模式下无法启动主题预览。");
        }

        if (directory.Find(themeId) is not { } theme)
        {
            throw new KeyNotFoundException($"主题 {themeId} 不存在");
        }

        var catalog = context.HostServices.GetRequiredService<IPluginCatalog>();
        await catalog.RefreshAsync(cancellationToken);

        // 预览 Shell 里一并启用的插件也会执行代码（启动、端点、钩子）：没有管理插件的权限就不替他启用，算没满足
        var enablePlugins = await capabilities.HasAllAsync(currentUser.Principal, [Capabilities.SitePlugins], cancellationToken);
        var resolution = ThemeRequirementResolver.Resolve(shells.Current.Descriptor, themeId, directory, catalog, enablePlugins);
        if (!resolution.Satisfied)
        {
            var name = string.IsNullOrWhiteSpace(theme.Manifest.Name) ? themeId : theme.Manifest.Name;
            throw new InvalidOperationException($"无法预览主题「{name}」：{string.Concat(resolution.Missing.Select(static m => m.Message))}");
        }

        try
        {
            http.Items.Remove(ShellHost.PreviewBuiltOrAwaitedItemKey);
            var (_, builtOrAwaited) = await shells.GetPreviewWithStatusAsync(themeId, resolution.AutoEnabled, cancellationToken);   // 立刻构建：有问题现在就报
            http.Items[ShellHost.PreviewBuiltOrAwaitedItemKey] = builtOrAwaited;
        }
        catch (ShellBuildException ex)
        {
            ThemingLog.PreviewBuildFailed(logger, themeId, ex.Message);
            throw new InvalidOperationException($"主题 {themeId} 无法构建：{ex.Message}", ex);
        }

        var expires = time.GetUtcNow().Add(options.Value.PreviewLifetime);
        var payload = string.Join('|', themeId, userId.ToString(CultureInfo.InvariantCulture), expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        http.Response.Cookies.Append(CookieName, dataProtection.CreateProtector(Purpose).Protect(payload), new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = expires,
            IsEssential = true,
        });
        ThemingLog.PreviewStarted(logger, themeId, userId);
        return expires;
    }

    /// <inheritdoc />
    public void Stop(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        http.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });
    }

    /// <inheritdoc />
    public async ValueTask<string?> ResolveAsync(HttpContext http, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (context.IsSafeMode || !http.Request.Cookies.TryGetValue(CookieName, out var raw) || string.IsNullOrEmpty(raw))
        {
            return null;
        }

        string payload;
        try
        {
            payload = dataProtection.CreateProtector(Purpose).Unprotect(raw);
        }
        catch (CryptographicException)
        {
            Reject(http, "签名无效");
            return null;
        }

        var parts = payload.Split('|');
        if (parts.Length != 3 || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var userId) || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var expiresUnix))
        {
            Reject(http, "内容无效");
            return null;
        }

        if (DateTimeOffset.FromUnixTimeSeconds(expiresUnix) <= time.GetUtcNow())
        {
            Reject(http, "已过期");
            return null;
        }

        if (!currentUser.IsAuthenticated || currentUser.Id != userId)
        {
            return null;   // 别人的 cookie（或没登录）：不预览，也不删——可能是同一浏览器换了账号
        }

        if (!await capabilities.HasAllAsync(currentUser.Principal, [Capabilities.SiteThemes], cancellationToken))
        {
            Reject(http, "用户已没有 site:themes 能力");
            return null;
        }

        var themeId = parts[0];
        if (directory.Find(themeId) is null)
        {
            Reject(http, $"主题 {themeId} 已不存在");
            return null;
        }

        return themeId;
    }

    private void Reject(HttpContext http, string reason)
    {
        ThemingLog.PreviewRejected(logger, reason);
        Stop(http);
    }
}

/// <summary>
/// 预览分发：认证之后（Order -900），带预览 cookie 的请求在当前 Shell 里校验，通过就交给预览 Shell 的管线（请求作用域换成预览 Shell 的容器）。
/// <c>/api</c> 不分发（管理接口始终看真实站点）；预览 Shell 自己的管线里主题就是候选主题，不会再分发。
/// </summary>
public sealed class ThemePreviewPipeline : IShellPipelineContributor
{
    /// <inheritdoc />
    public int Order => -900;

    /// <inheritdoc />
    public void Configure(IApplicationBuilder app, ShellBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsSafeMode)
        {
            return;
        }
        var shells = context.HostServices.GetRequiredService<ShellHost>();
        var directory = context.HostServices.GetRequiredService<ThemeDirectory>();
        var catalog = context.HostServices.GetRequiredService<IPluginCatalog>();
        var logger = context.HostServices.GetRequiredService<ILoggerFactory>().CreateLogger("NetPress.Theming");
        app.Use(async (http, next) =>
        {
            var path = http.Request.Path;
            if (!http.Request.Cookies.ContainsKey(ThemePreviewService.CookieName)
                || path.StartsWithSegments("/api")
                || path.StartsWithSegments("/admin")
                || path.StartsWithSegments("/account")
                || path.StartsWithSegments("/_np"))
            {
                await next(http);
                return;
            }

            var themeId = await http.RequestServices.GetRequiredService<IThemePreview>().ResolveAsync(http, http.RequestAborted);
            if (themeId is null || themeId == context.Descriptor.Theme)
            {
                await next(http);
                return;
            }

            // 与开始预览时同样核对要求（插件目录用开始时刷新过的快照）：一并启用的插件相同，命中同一个预览 Shell；现在不满足了就不预览。
            // 要一并启用插件时还得有 site:plugins（同开始预览；权限可能在这之后被收回）
            var resolution = ThemeRequirementResolver.Resolve(shells.Current.Descriptor, themeId, directory, catalog);
            if (!resolution.Satisfied || (resolution.AutoEnabled.Count > 0 && !await http.RequestServices.GetRequiredService<ICapabilityChecker>().HasAsync(http.User, Capabilities.SitePlugins, http.RequestAborted)))
            {
                await next(http);
                return;
            }

            ShellContext preview;
            try
            {
                preview = await shells.GetPreviewAsync(themeId, resolution.AutoEnabled, http.RequestAborted);
            }
            catch (ShellBuildException ex)
            {
                ThemingLog.PreviewBuildFailed(logger, themeId, ex.Message);
                await next(http);
                return;
            }

            if (!preview.TryEnter())
            {
                await next(http);
                return;
            }

            try
            {
                var original = http.RequestServices;
                await using var scope = preview.CreateScope();
                http.RequestServices = scope.ServiceProvider;
                try
                {
                    await preview.Pipeline(http);
                }
                finally
                {
                    http.RequestServices = original;
                }
            }
            finally
            {
                preview.Exit();
            }
        });
    }
}

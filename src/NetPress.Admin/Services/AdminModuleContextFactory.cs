using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>
/// 给 JS 应用页（<see cref="Components.Pages.ModulePage"/>）与内嵌的编辑器（内容编辑页）拼 <c>mount(el, ctx)</c> 的上下文 JSON：
/// 防伪令牌、当前用户与能力、语言、页面信息。两处用同一份，模块里看到的形状一致。
/// </summary>
/// <param name="antiforgery">防伪。</param>
/// <param name="options">后台媒体来源选项。</param>
public sealed class AdminModuleContextFactory(IAntiforgery antiforgery, AdminOptions options)
{
    /// <summary>拼上下文并序列化（已处理 <c>&lt;</c>，可直接放进 <c>&lt;script type="application/json"&gt;</c>）。</summary>
    /// <param name="admin">当前后台会话（页面基类的 <c>Admin</c>）。</param>
    /// <param name="http">当前请求；没有时令牌为空。</param>
    /// <param name="url">页面地址。</param>
    /// <param name="title">页面标题。</param>
    /// <param name="pluginId">页面归属的插件；核心为 <c>netpress</c>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="data">可选的模块配置。</param>
    /// <returns>JSON。</returns>
    public async ValueTask<string> WriteAsync(AdminContext admin, HttpContext? http, string url, string title, string pluginId,
        CancellationToken cancellationToken, JsonElement? data = null)
    {
        ArgumentNullException.ThrowIfNull(admin);
        var user = await admin.GetUserAsync(cancellationToken);
        var capabilities = await admin.GetCapabilitiesAsync(cancellationToken);
        var services = http?.RequestServices;
        var canCreatePatterns = services?.GetService<IContentTypeRegistry>()?.Find(PatternContent.Type) is not null &&
            services.GetService<IContentAuthorizer>() is { } authorizer &&
            await authorizer.CanCreateAsync(admin.Principal, PatternContent.Type, cancellationToken);
        var csrfTokens = http is null ? null : antiforgery.GetAndStoreTokens(http);
        return AdminModuleJson.Write(new AdminModuleContext
        {
            Csrf = new AdminModuleCsrf
            {
                Header = csrfTokens?.HeaderName is { Length: > 0 } header ? header : "X-CSRF-Token",
                Token = csrfTokens?.RequestToken ?? "",
            },
            User = new AdminModuleUser
            {
                Id = admin.UserId ?? 0,
                Name = user?.DisplayName ?? user?.UserName ?? "",
                Capabilities = [.. capabilities.Order(StringComparer.Ordinal)],
                CanCreatePatterns = canCreatePatterns,
            },
            Locale = CultureInfo.CurrentUICulture.Name is { Length: > 0 } locale ? locale : string.IsNullOrEmpty(admin.Site.Locale) ? "zh-CN" : admin.Site.Locale,
            OpenverseMaxBytes = options.OpenverseMaxBytes,
            Page = new AdminModulePageInfo { Url = url, Title = title, PluginId = pluginId },
            Data = data,
        });
    }
}

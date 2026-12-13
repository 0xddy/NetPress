namespace NetPress.Admin;

/// <summary>后台的宿主级选项。</summary>
public sealed class AdminOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Admin";

    /// <summary>后台地址前缀（固定 <c>/admin</c>；页面路由在组件上写死，这里只给外壳拼链接用）。</summary>
    public string BasePath { get; } = "/admin";

    /// <summary>是否提供规范页 <c>/admin/ui</c>（NP/UI 的活规范：令牌、组件与页面范式，用真组件渲染；需要 <c>site:diagnostics</c>）。</summary>
    public bool UiBoard { get; set; } = true;

    /// <summary>Openverse 单张图片的下载上限（字节）；零关闭这个媒体来源。</summary>
    public long OpenverseMaxBytes { get; set; } = 20 * 1024 * 1024;

    /// <summary>
    /// <c>/admin</c> 下响应的 <c>Content-Security-Policy</c> 头，<c>{nonce}</c> 换成本次请求的随机数（页面上每个 <c>&lt;script&gt;</c> 都带它）。
    /// 默认空：不发（Blazor 自己那条 <c>frame-ancestors 'self'</c> 照旧）。配了就作为另一条同名头追加，浏览器按两条策略的交集执行。
    /// 例：<c>default-src 'self'; script-src 'self' 'nonce-{nonce}'; style-src 'self' 'unsafe-inline'; img-src * data:; object-src 'none'; base-uri 'self'</c>。
    /// </summary>
    public string? ContentSecurityPolicy { get; set; }
}

/// <summary>后台路径的常量与拼接。</summary>
public static class AdminPaths
{
    /// <summary>后台根。</summary>
    public const string Root = "/admin";

    /// <summary>登录页。</summary>
    public const string Login = "/admin/login";

    /// <summary>安装向导（站点未安装时的唯一入口，不在 <c>/admin</c> 下）。</summary>
    public const string Setup = "/setup";

    /// <summary>站点健康。</summary>
    public const string Diagnostics = "/admin/diagnostics";

    /// <summary>媒体库。</summary>
    public const string Media = "/admin/media";

    /// <summary>某条媒体的「编辑图片」页（照 WordPress image-edit.php）。</summary>
    /// <param name="id">媒体 ID。</param>
    /// <returns>路径。</returns>
    public static string MediaEditImage(long id) => $"/admin/media/{id}/edit-image";

    /// <summary>菜单页。</summary>
    public const string Menus = "/admin/menus";

    /// <summary>审计日志。</summary>
    public const string Audit = "/admin/audit";

    /// <summary>工具 → 导入（导入器列表）。</summary>
    public const string Import = "/admin/import";

    /// <summary>WordPress 导入器（WXR）。</summary>
    public const string ImportWordPress = "/admin/import/wordpress";

    /// <summary>工具 → 导出。</summary>
    public const string Export = "/admin/export";

    /// <summary>某内容类型的列表。</summary>
    /// <param name="type">类型名。</param>
    /// <returns>路径。</returns>
    public static string ContentList(string type) => type switch
    {
        "post" => "/admin/posts",
        "page" => "/admin/pages",
        NetPress.Blocks.PatternContent.Type => "/admin/patterns/manage",
        _ => $"/admin/content/{type}",
    };

    /// <summary>某内容类型的新建页。</summary>
    /// <param name="type">类型名。</param>
    /// <returns>路径。</returns>
    public static string ContentNew(string type) => ContentPrefix(type) + "/new";

    /// <summary>某条内容的编辑页。</summary>
    /// <param name="type">类型名。</param>
    /// <param name="id">内容 ID。</param>
    /// <returns>路径。</returns>
    public static string ContentEdit(string type, long id) => $"{ContentPrefix(type)}/{id}";

    /// <summary>某条内容的修订对比页（P06 / E8）。</summary>
    /// <param name="type">类型名。</param>
    /// <param name="id">内容 ID。</param>
    /// <returns>路径。</returns>
    public static string ContentRevisions(string type, long id) => $"{ContentPrefix(type)}/{id}/revisions";

    private static string ContentPrefix(string type) => type switch
    {
        "post" => "/admin/posts",
        "page" => "/admin/pages",
        NetPress.Blocks.PatternContent.Type => "/admin/patterns",
        _ => $"/admin/content/{type}",
    };

    /// <summary>某分类法的术语页。</summary>
    /// <param name="taxonomy">分类法名。</param>
    /// <returns>路径。</returns>
    public static string Terms(string taxonomy) => taxonomy switch
    {
        "category" => "/admin/categories",
        "tag" => "/admin/tags",
        _ => $"/admin/terms/{taxonomy}",
    };

    /// <summary>某个主题的模板覆盖编辑器（<c>current</c> 是当前启用的主题）。</summary>
    /// <param name="id">主题 ID。</param>
    /// <returns>路径。</returns>
    public static string ThemeTemplates(string id) => $"/admin/themes/{id}/templates";

    /// <summary>主题的页面模板目录和预览工作区。</summary>
    /// <param name="id">主题 ID，或当前主题的别名。</param>
    /// <returns>地址。</returns>
    public static string ThemeTemplateWorkspace(string id) =>
        string.Equals(id, "current", StringComparison.Ordinal) ? "/admin/templates" : $"/admin/themes/{id}/design/templates";

    /// <summary>外观下的样板目录。</summary>
    public const string PatternWorkspace = "/admin/patterns";

    /// <summary>「外观 → 区域」：主题声明的区域列表（<c>current</c> 是当前启用的主题）。</summary>
    /// <param name="id">主题 ID。</param>
    /// <returns>地址。</returns>
    public static string Regions(string id) =>
        string.Equals(id, "current", StringComparison.Ordinal) ? "/admin/regions" : $"/admin/themes/{id}/regions";

    /// <summary>区域编辑页（区块编辑器外壳）。</summary>
    /// <param name="id">主题 ID。</param>
    /// <param name="region">区域名。</param>
    /// <returns>地址。</returns>
    public static string RegionEdit(string id, string region) => Regions(id) + "/" + Uri.EscapeDataString(region);

    /// <summary>新建用户页。</summary>
    public const string UserNew = "/admin/users/new";

    /// <summary>某个用户的编辑页。</summary>
    /// <param name="id">用户 ID。</param>
    /// <returns>路径。</returns>
    public static string UserEdit(long id) => $"/admin/users/{id}";

    /// <summary>单条评论的编辑页（WordPress 的 <c>comment.php?action=editcomment</c>）。</summary>
    /// <param name="id">评论 ID。</param>
    /// <returns>路径。</returns>
    public static string CommentEdit(long id) => $"/admin/comments/{id}";

    /// <summary>单条评论的审核确认页（WordPress 的 <c>comment.php?action=approve|trash|spam|delete&amp;c=ID</c>，审核通知邮件里的链接）。</summary>
    /// <param name="id">评论 ID。</param>
    /// <param name="action"><c>approve</c> / <c>trash</c> / <c>spam</c> / <c>delete</c>。</param>
    /// <returns>路径。</returns>
    public static string CommentModerate(long id, string action) => $"/admin/comments/{id}/moderate?action={Uri.EscapeDataString(action)}";

    /// <summary>角色与能力。</summary>
    public const string Roles = "/admin/roles";

    /// <summary>我的账户。</summary>
    public const string Account = "/admin/account";

    /// <summary>站点设置（常规）。</summary>
    public const string Settings = "/admin/settings";

    /// <summary>设置 → 固定链接。</summary>
    public const string PermalinkSettings = "/admin/settings/permalinks";

    /// <summary>撰写设置（默认文章分类）。</summary>
    public const string WritingSettings = "/admin/settings/writing";

    /// <summary>设置 → 阅读。</summary>
    public const string ReadingSettings = "/admin/settings/reading";

    /// <summary>设置 → 讨论。</summary>
    public const string DiscussionSettings = "/admin/settings/discussion";

    /// <summary>设置 → 媒体。</summary>
    public const string MediaSettings = "/admin/settings/media";

    /// <summary>设置 → 隐私。</summary>
    public const string PrivacySettings = "/admin/settings/privacy";

    /// <summary>某个声明式设置页。</summary>
    /// <param name="key">设置键。</param>
    /// <returns>地址。</returns>
    public static string SettingsPage(string key) => "/admin/settings/" + key;

    /// <summary>插件列表。</summary>
    public const string Plugins = "/admin/plugins";

    /// <summary>添加插件。</summary>
    public const string PluginsAdd = "/admin/plugins/add";

    /// <summary>插件列表的「有更新」标签页。</summary>
    public const string PluginUpdates = "/admin/plugins?filter=updates";

    /// <summary>插件详情。</summary>
    /// <param name="id">插件 ID。</param>
    /// <returns>地址。</returns>
    public static string PluginDetail(string id) => "/admin/plugins/" + id;

    /// <summary>应用市场插件详情（未安装插件独立只读详情与厚窗）。</summary>
    /// <param name="source">插件源名。</param>
    /// <param name="id">插件 ID。</param>
    /// <param name="version">可选目标版本。</param>
    /// <returns>地址。</returns>
    public static string PluginMarketplaceDetail(string source, string id, string? version = null)
    {
        var path = $"/admin/plugins/marketplace/{Uri.EscapeDataString(source)}/{Uri.EscapeDataString(id)}";
        return string.IsNullOrWhiteSpace(version) ? path : path + "?version=" + Uri.EscapeDataString(version);
    }

    /// <summary>主题列表。</summary>
    public const string Themes = "/admin/themes";

    internal const string SiteEditor = "/admin/site-editor";
    internal const string SiteEditorPages = SiteEditor + "/pages";
    internal const string SiteEditorIdentity = SiteEditor + "/identity";
    internal const string SiteEditorNavigation = SiteEditor + "/navigation";
    internal const string SiteEditorTemplates = SiteEditor + "/templates";
    internal const string SiteEditorStyles = SiteEditor + "/styles";
    internal const string SiteEditorPatterns = SiteEditor + "/patterns";
    internal const string SiteEditorPatternParts = SiteEditorPatterns + "/parts";

    internal static string? SiteEditorReturn(string? value) =>
        Local(value) is { } local && local.Split('?', 2)[0] is SiteEditor or SiteEditorPages ? local : null;

    internal static string SiteEditorPageEdit(long? id, string back) =>
        Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(
            (id is { } page ? ContentEdit("page", page) : ContentNew("page")) + "?editor=block", "siteEditorBack", back);

    internal static string? PatternWorkspaceReturn(string? value) =>
        Local(value) is { } local && local.Split('?', 2)[0] == SiteEditorPatterns ? local : null;

    internal static string StyleSection(string? value) => value is "variations" or "typography" or "colors" or "background" or "shadows" or "layout" or "blocks" or "css" or "history" ? value : "overview";

    internal static string StyleWorkspace(string? section)
    {
        var key = StyleSection(section);
        return key == "overview" ? SiteEditorStyles : SiteEditorStyles + "?section=" + key;
    }

    /// <summary>检查并批量升级主题。</summary>
    public const string ThemeUpdates = "/admin/themes/updates";

    /// <summary>某个主题的设置页。</summary>
    /// <param name="id">主题 ID。</param>
    /// <returns>地址。</returns>
    public static string ThemeSettings(string id) =>
        string.Equals(id, "current", StringComparison.Ordinal) ? "/admin/themes/settings" : $"/admin/themes/{id}/settings";

    internal static bool IsSiteEditorPath(string uri)
    {
        var path = new Uri(uri).AbsolutePath;
        return path.Equals(SiteEditor, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(SiteEditor + "/", StringComparison.OrdinalIgnoreCase);
    }

    internal static string ResolveContentType(string? routeType, string uri)
    {
        if (!string.IsNullOrEmpty(routeType))
        {
            return routeType;
        }

        var path = new Uri(uri).AbsolutePath;
        if (path.Equals("/admin/posts", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/admin/posts/", StringComparison.OrdinalIgnoreCase))
        {
            return "post";
        }

        if (path.Equals("/admin/pages", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/admin/pages/", StringComparison.OrdinalIgnoreCase))
        {
            return "page";
        }

        if (path.Equals("/admin/patterns", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/admin/patterns/", StringComparison.OrdinalIgnoreCase))
        {
            return NetPress.Blocks.PatternContent.Type;
        }

        return "";
    }

    internal static string ResolveTaxonomy(string? routeTaxonomy, string uri)
    {
        if (!string.IsNullOrEmpty(routeTaxonomy))
        {
            return routeTaxonomy;
        }

        var path = new Uri(uri).AbsolutePath.TrimEnd('/');
        if (path.Equals("/admin/categories", StringComparison.OrdinalIgnoreCase))
        {
            return "category";
        }

        if (path.Equals("/admin/tags", StringComparison.OrdinalIgnoreCase))
        {
            return "tag";
        }

        return "";
    }

    /// <summary>只接受站内路径（防开放跳转）。</summary>
    /// <param name="value">候选值。</param>
    /// <returns>站内路径；不合法为 <see langword="null"/>。</returns>
    public static string? Local(string? value) => NetPress.Kernel.Http.UrlSafety.TryLocal(value);

    /// <summary>只接受安全的后台站内链接：必须以 <c>/admin/</c> 开头，拒绝协议相对地址、控制字符、反斜杠及路径穿越（含编码点段）。</summary>
    /// <param name="value">候选链接。</param>
    /// <returns>校验通过的站内链接（保留合法查询串与片段）；不合法为 <see langword="null"/>。</returns>
    internal static string? TryAdminLink(string? value)
    {
        var trimmed = value?.Trim();
        if (Local(trimmed) is not { } local)
        {
            return null;
        }

        var path = local.Split(['?', '#'], 2)[0];
        if (!path.StartsWith(Root + "/", StringComparison.Ordinal) || HasUnsafePathSegment(path))
        {
            return null;
        }

        if (!Uri.TryCreate(new Uri("https://netpress.local"), path, out var resolved)
            || !resolved.AbsolutePath.StartsWith(Root + "/", StringComparison.Ordinal))
        {
            return null;
        }

        return local;
    }

    /// <summary>按浏览器 URL 路径规则校验各段：拒绝字面点段、百分号编码点段（如 <c>%2e%2e</c>）及编码斜杠/反斜杠。</summary>
    internal static bool HasUnsafePathSegment(string path)
    {
        foreach (var rawSegment in path.Split('/'))
        {
            if (rawSegment is "." or "..")
            {
                return true;
            }

            if (rawSegment.Contains('%', StringComparison.Ordinal))
            {
                string decoded;
                try
                {
                    decoded = Uri.UnescapeDataString(rawSegment);
                }
                catch (UriFormatException)
                {
                    return true;
                }

                if (decoded is "." or ".."
                    || decoded.Contains('/', StringComparison.Ordinal)
                    || decoded.Contains('\\', StringComparison.Ordinal)
                    || decoded.Any(char.IsControl))
                {
                    return true;
                }

                // 防双重编码（如 %252e%252e）。
                if (decoded.Contains('%', StringComparison.Ordinal))
                {
                    try
                    {
                        var twice = Uri.UnescapeDataString(decoded);
                        if (twice is "." or ".."
                            || twice.Contains('/', StringComparison.Ordinal)
                            || twice.Contains('\\', StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }
                    catch (UriFormatException)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }
}

using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

namespace NetPress.Admin.Services;

/// <summary>一张列表的「显示选项」（WordPress 的 screen options）：每页条数与隐藏的列。</summary>
/// <param name="PerPage">每页条数；没设为 <see langword="null"/>（用缺省 20）。</param>
/// <param name="Hidden">隐藏的列 ID。</param>
public sealed record AdminScreenPreferences(int? PerPage, IReadOnlySet<string> Hidden)
{
    /// <summary>编辑页的布局栏数（WordPress 显示选项里的「布局：1 栏 / 2 栏」）；没设为 <see langword="null"/>（两栏）。</summary>
    public int? Columns { get; init; }

    /// <summary>什么都没设。</summary>
    public static AdminScreenPreferences None { get; } = new(null, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>浏览器里有没有存过这张列表 / 编辑页的设置（没存过时用页面自己的缺省隐藏项）。</summary>
    public bool IsSaved => !ReferenceEquals(this, None);
}

/// <summary>
/// 「显示选项」存在浏览器里：每张列表一个 cookie <c>np_screen_{列表}</c>（<c>per=50&amp;hide=author,tags</c>），
/// 由 <c>POST /admin/_actions/screen-options</c> 写，列表页渲染时读。
/// </summary>
public static class AdminScreenOptions
{
    /// <summary>cookie 名前缀。</summary>
    public const string CookiePrefix = "np_screen_";

    /// <summary>每页条数的上限。</summary>
    public const int MaxPerPage = 200;

    /// <summary>读某张列表的设置。</summary>
    /// <param name="http">当前请求；没有（测试、命令行）就当没设。</param>
    /// <param name="list">列表键（<c>content.post</c>、<c>comments</c>…）。</param>
    /// <returns>设置。</returns>
    public static AdminScreenPreferences Read(HttpContext? http, string list)
    {
        if (http is null || !http.Request.Cookies.TryGetValue(CookieName(list), out var raw) || string.IsNullOrEmpty(raw))
        {
            return AdminScreenPreferences.None;
        }

        var values = QueryHelpers.ParseQuery("?" + raw);
        int? per = values.TryGetValue("per", out var p) && int.TryParse(p.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0 ? Math.Min(n, MaxPerPage) : null;
        var hidden = values.TryGetValue("hide", out var h)
            ? h.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal)
            : [];
        int? columns = values.TryGetValue("cols", out var c) && int.TryParse(c.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cols) && cols is 1 or 2 ? cols : null;
        return new AdminScreenPreferences(per, hidden) { Columns = columns };
    }

    /// <summary>写某张列表的设置（一年，只在 /admin 下发送）。</summary>
    /// <param name="response">响应。</param>
    /// <param name="list">列表键。</param>
    /// <param name="preferences">设置。</param>
    public static void Write(HttpResponse response, string list, AdminScreenPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(preferences);
        var parts = new List<string>(2);
        if (preferences.PerPage is { } per)
        {
            parts.Add("per=" + per.ToString(CultureInfo.InvariantCulture));
        }

        if (preferences.Hidden.Count > 0)
        {
            parts.Add("hide=" + Uri.EscapeDataString(string.Join(',', preferences.Hidden.Order(StringComparer.Ordinal))));
        }

        if (preferences.Columns is { } columns)
        {
            parts.Add("cols=" + columns.ToString(CultureInfo.InvariantCulture));
        }

        if (parts.Count == 0)
        {
            // 什么都不藏也要写个值：空 cookie 读回来是「没存过」，页面会退回自己的缺省隐藏项（菜单页的高级属性缺省全藏）
            parts.Add("hide=");
        }

        response.Cookies.Append(CookieName(list), string.Join('&', parts), new CookieOptions
        {
            Path = "/admin",
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            MaxAge = TimeSpan.FromDays(365),
        });
    }

    /// <summary>列表键能不能用作 cookie 名的一部分（字母数字、点、连字符、下划线）。</summary>
    /// <param name="list">列表键。</param>
    /// <returns>能用为 <see langword="true"/>。</returns>
    public static bool IsValidKey(string? list) =>
        !string.IsNullOrEmpty(list) && list.Length <= 64 && list.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    private static string CookieName(string list) => CookiePrefix + list.Replace('.', '_');
}

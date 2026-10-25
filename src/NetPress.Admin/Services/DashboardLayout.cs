using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

namespace NetPress.Admin.Services;

/// <summary>
/// 仪表盘小工具的排布（WordPress 存在用户选项 <c>meta-box-order_dashboard</c> 与 <c>closedpostboxes_dashboard</c> 里）：
/// 四列各放哪些小工具、哪些收起。NetPress 记在浏览器的 cookie <c>np_dashboard</c>（<c>1=health,glance&amp;2=quick-draft&amp;3=&amp;4=&amp;closed=glance</c>），
/// 由 <c>POST /admin/_actions/dashboard</c> 写，仪表盘渲染时读。显隐另走「显示选项」（<see cref="AdminScreenOptions"/>，列表键 <c>dashboard</c>）。
/// </summary>
/// <param name="Columns">四列，各列小工具的键，从上到下。</param>
/// <param name="Closed">收起的小工具。</param>
public sealed record DashboardLayout(IReadOnlyList<IReadOnlyList<string>> Columns, IReadOnlySet<string> Closed)
{
    /// <summary>cookie 名。</summary>
    public const string CookieName = "np_dashboard";

    /// <summary>「显示选项」的列表键（隐藏的小工具）。</summary>
    public const string ScreenKey = "dashboard";

    /// <summary>列数（同 WordPress：normal、side、column3、column4）。</summary>
    public const int ColumnCount = 4;

    /// <summary>小工具的键与缺省所在列（从 0 数），顺序即缺省的上下顺序（同 WordPress index.php）。</summary>
    public static IReadOnlyList<(string Key, int Column)> Widgets { get; } =
    [
        ("health", 0), ("glance", 0), ("activity", 0), ("quick-draft", 1),
    ];

    /// <summary>缺省排布。</summary>
    public static DashboardLayout Default { get; } = Arrange([], []);

    /// <summary>读当前请求的排布；没存过或格式不对就用缺省。认不得的键丢掉，没提到的小工具补回缺省列的末尾。</summary>
    /// <param name="http">当前请求。</param>
    /// <returns>排布。</returns>
    public static DashboardLayout Read(HttpContext? http)
    {
        if (http is null || !http.Request.Cookies.TryGetValue(CookieName, out var raw) || string.IsNullOrEmpty(raw))
        {
            return Default;
        }

        return Parse(raw);
    }

    /// <summary>从 cookie 值（或同样格式的表单）解析。</summary>
    /// <param name="raw">值。</param>
    /// <returns>排布。</returns>
    public static DashboardLayout Parse(string raw)
    {
        var values = QueryHelpers.ParseQuery("?" + raw);
        var columns = new List<IReadOnlyList<string>>(ColumnCount);
        for (var i = 1; i <= ColumnCount; i++)
        {
            columns.Add(values.TryGetValue(i.ToString(System.Globalization.CultureInfo.InvariantCulture), out var list) ? Split(list.ToString()) : []);
        }

        var closed = values.TryGetValue("closed", out var c) ? Split(c.ToString()) : [];
        return Arrange(columns, closed);
    }

    /// <summary>按给定的列与收起项拼出排布（去重、去掉认不得的键、补齐缺的）。</summary>
    /// <param name="columns">各列的键。</param>
    /// <param name="closed">收起的键。</param>
    /// <returns>排布。</returns>
    public static DashboardLayout Arrange(IReadOnlyList<IReadOnlyList<string>> columns, IEnumerable<string> closed)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(closed);
        var known = Widgets.Select(static w => w.Key).ToHashSet(StringComparer.Ordinal);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<List<string>>(ColumnCount);
        for (var i = 0; i < ColumnCount; i++)
        {
            var column = new List<string>();
            if (i < columns.Count)
            {
                foreach (var key in columns[i])
                {
                    if (known.Contains(key) && placed.Add(key))
                    {
                        column.Add(key);
                    }
                }
            }

            result.Add(column);
        }

        foreach (var (key, column) in Widgets)
        {
            if (placed.Add(key))
            {
                result[column].Add(key);
            }
        }

        return new DashboardLayout([.. result], closed.Where(known.Contains).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>写进 cookie（一年，只在 /admin 下发送）。</summary>
    /// <param name="response">响应。</param>
    public void Write(HttpResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.Cookies.Append(CookieName, ToString(), new CookieOptions
        {
            Path = "/admin",
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            MaxAge = TimeSpan.FromDays(365),
        });
    }

    /// <summary>cookie 值。</summary>
    /// <returns>值。</returns>
    public override string ToString()
    {
        var parts = Columns.Select(static (column, i) => (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "=" + Uri.EscapeDataString(string.Join(',', column))).ToList();
        parts.Add("closed=" + Uri.EscapeDataString(string.Join(',', Closed.Order(StringComparer.Ordinal))));
        return string.Join('&', parts);
    }

    private static string[] Split(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

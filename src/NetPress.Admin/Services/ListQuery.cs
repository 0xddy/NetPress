using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;

namespace NetPress.Admin.Services;

/// <summary>
/// 列表页的地址状态（35 G2）：全部筛选、排序、分页都在查询串里，静态页靠链接与 GET 表单改它。
/// 读：<see cref="Parse"/>；写：<see cref="With"/> 改一个参数生成新地址（翻页、切标签、加减筛选芯片）。
/// </summary>
public sealed class ListQuery
{
    private readonly Dictionary<string, StringValues> _values;

    private ListQuery(string path, Dictionary<string, StringValues> values)
    {
        Path = path;
        _values = values;
    }

    /// <summary>路径（不含查询串）。</summary>
    public string Path { get; }

    /// <summary>页码（从 1 起）。</summary>
    public int Page => Number("page") is { } page && page > 0 ? page : 1;

    /// <summary>每页条数（20 / 50 / 100，其它值按最近的一档）。</summary>
    public int PageSize => Number("pageSize") switch
    {
        null => 20,
        <= 20 => 20,
        <= 50 => 50,
        _ => 100,
    };

    /// <summary>搜索词。</summary>
    public string? Search => Text("q");

    /// <summary>状态标签页：空为「全部」。</summary>
    public string? Status => Text("status");

    /// <summary>排序键：<c>published</c>（缺省）、<c>updated</c>、<c>title</c>、<c>field:{名}</c>；前面带 <c>-</c> 为倒序。</summary>
    public string? Order => Text("order");

    /// <summary>作者 ID。</summary>
    public long? Author => long.TryParse(Text("author"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;

    /// <summary>选中的开关式筛选 ID。</summary>
    public IReadOnlyList<string> Filters => _values.TryGetValue("filter", out var values) ? [.. values.Where(static v => !string.IsNullOrWhiteSpace(v))!] : [];

    /// <summary>某个分类法选中的术语 slug（查询串 <c>term.{分类法}</c>）。</summary>
    /// <param name="taxonomy">分类法名。</param>
    /// <returns>slug；没选为 <see langword="null"/>。</returns>
    public string? Term(string taxonomy) => Text("term." + taxonomy);

    /// <summary>读一个参数的文字；空白当没有。</summary>
    /// <param name="key">参数名。</param>
    /// <returns>值。</returns>
    public string? Text(string key) => _values.TryGetValue(key, out var values) && values.Count > 0 && !string.IsNullOrWhiteSpace(values[^1]) ? values[^1]!.Trim() : null;

    /// <summary>读一个整数参数。</summary>
    /// <param name="key">参数名。</param>
    /// <returns>值；不是整数为 <see langword="null"/>。</returns>
    public int? Number(string key) => int.TryParse(Text(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>从「路径?查询串」解析。</summary>
    /// <param name="pathAndQuery">当前地址的路径与查询串。</param>
    /// <returns>查询状态。</returns>
    public static ListQuery Parse(string pathAndQuery)
    {
        ArgumentNullException.ThrowIfNull(pathAndQuery);
        var i = pathAndQuery.IndexOf('?', StringComparison.Ordinal);
        var path = i < 0 ? pathAndQuery : pathAndQuery[..i];
        var query = i < 0 ? "" : pathAndQuery[i..];
        return new ListQuery(path, new Dictionary<string, StringValues>(QueryHelpers.ParseQuery(query), StringComparer.Ordinal));
    }

    /// <summary>当前地址（路径 + 查询串）。</summary>
    /// <returns>地址。</returns>
    public override string ToString() => Build(Path, _values);

    /// <summary>改一个参数生成新地址：值为 <see langword="null"/> 就去掉；改筛选条件时页码回到第一页（<paramref name="resetPage"/>）。</summary>
    /// <param name="key">参数名。</param>
    /// <param name="value">新值。</param>
    /// <param name="resetPage">是否回到第一页。</param>
    /// <returns>新地址。</returns>
    public string With(string key, string? value, bool resetPage = true)
    {
        var copy = new Dictionary<string, StringValues>(_values, StringComparer.Ordinal);
        if (value is null)
        {
            copy.Remove(key);
        }
        else
        {
            copy[key] = value;
        }

        if (resetPage && key != "page")
        {
            copy.Remove("page");
        }

        return Build(Path, copy);
    }

    /// <summary>去掉一组参数（清除全部筛选）。</summary>
    /// <param name="keys">参数名。</param>
    /// <returns>新地址。</returns>
    public string Without(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var copy = new Dictionary<string, StringValues>(_values, StringComparer.Ordinal);
        foreach (var key in keys)
        {
            copy.Remove(key);
        }

        copy.Remove("page");
        return Build(Path, copy);
    }

    /// <summary>除了翻页与每页条数之外的全部参数（GET 表单要原样带上的隐藏字段）。</summary>
    public IEnumerable<KeyValuePair<string, string>> Hidden()
    {
        foreach (var (key, values) in _values)
        {
            if (key is "page" or "pageSize" or "q")
            {
                continue;
            }

            foreach (var value in values)
            {
                if (value is not null)
                {
                    yield return new KeyValuePair<string, string>(key, value);
                }
            }
        }
    }

    private static string Build(string path, Dictionary<string, StringValues> values)
    {
        var builder = new System.Text.StringBuilder(path);
        var first = true;
        foreach (var (key, list) in values.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
        {
            foreach (var value in list)
            {
                if (string.IsNullOrEmpty(value))
                {
                    continue;
                }

                builder.Append(first ? '?' : '&').Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
                first = false;
            }
        }

        return builder.ToString();
    }
}
